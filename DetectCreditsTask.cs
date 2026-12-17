// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;

namespace Emby.CreditsMarker
{
    /// <summary>
    /// The nightly task. Goes through the library one series (or movie) at a time and SAVES as it
    /// goes, so an interrupted run (server restart, time cap) keeps everything it did; the next run
    /// simply skips what already has a marker. The detection itself is <see cref="Core.Detector"/>.
    /// </summary>
    public class DetectCreditsTask : IScheduledTask, IConfigurableScheduledTask
    {
        private readonly ILibraryManager _libraries;
        private readonly IFfmpegManager _ffmpeg;
        private readonly ILogger _log;
        private readonly MarkerWriter _markers;

        public DetectCreditsTask(ILibraryManager libraries, IItemRepository repo, IFfmpegManager ffmpeg, ILogManager logs)
        {
            _libraries = libraries;
            _ffmpeg = ffmpeg;
            _log = logs.GetLogger("CreditsMarker");
            _markers = new MarkerWriter(repo, _log);
        }

        public string Name => "Detect end credits";
        public string Key => "DetectEndCredits";
        public string Description => "Analyses video files for the start of the end credits and stores a CreditsStart marker.";
        public string Category => "Library";
        public bool IsHidden => false;
        public bool IsEnabled => true;
        public bool IsLogged => true;

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
        {
            new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerDaily, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks }
        };

        public Task Execute(CancellationToken ct, IProgress<double> progress) => Task.Run(() => Run(ct, progress), ct);

        private void Run(CancellationToken ct, IProgress<double> progress)
        {
            var o = Plugin.Instance?.GetConfiguredOptions() ?? new PluginOptions();
            var types = new List<string>();
            if (o.ProcessEpisodes) types.Add("Episode");
            if (o.ProcessMovies) types.Add("Movie");
            if (types.Count == 0) { progress.Report(100); return; }

            var allowed = Library.AllowedPaths(_libraries, o.LibraryNames, _log);
            var videos = _libraries.GetItemList(new InternalItemsQuery
            {
                Recursive = true,
                IncludeItemTypes = types.ToArray(),
                MediaTypes = new[] { "Video" }
            }).Where(i => Library.Analysable(i, allowed)).ToList();

            // one unit of work = one movie, or all the episodes of one series
            var units = videos.Where(v => !(v is Episode)).Select(v => new List<BaseItem> { v })
                .Concat(videos.OfType<Episode>().GroupBy(e => e.SeriesId != 0 ? "id:" + e.SeriesId : "name:" + e.SeriesName)
                              .Select(g => g.Cast<BaseItem>().ToList()))
                .ToList();
            _log.Info("CreditsMarker: {0} video(s) in {1} series/movies to check.", videos.Count, units.Count);

            var detector = new Core.Detector(_ffmpeg.FfmpegConfiguration.EncoderPath, Library.ToSettings(o), msg => _log.Info("CreditsMarker: " + msg));
            var attempts = new Attempts(Plugin.Instance?.DataFolder);
            var clock = Stopwatch.StartNew();
            var stats = new Stats();
            string outcome = "completed";

            try
            {
                foreach (var unit in units)
                {
                    ct.ThrowIfCancellationRequested();
                    if (o.MaxRunHours > 0 && clock.Elapsed.TotalHours >= o.MaxRunHours) { outcome = "stopped at the time cap"; break; }
                    if (o.MaxItemsPerRun > 0 && stats.Analysed >= o.MaxItemsPerRun) { outcome = "stopped at the per-run item cap"; break; }

                    try { Process(unit, detector, attempts, o, stats, ct); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { _log.ErrorException("CreditsMarker: failed on '{0}'", ex, Library.Describe(unit[0])); }

                    stats.Checked += unit.Count;
                    progress.Report(100.0 * stats.Checked / Math.Max(1, videos.Count));
                }
            }
            catch (OperationCanceledException) { outcome = "cancelled"; throw; }
            finally
            {
                attempts.Save();
                _log.Info("CreditsMarker: {0}. checked={1} already-marked={2} newly-marked={3} nothing-found={4} skipped-recently-tried={5} in {6:0.0} h",
                    outcome, stats.Checked, stats.HadMarker, stats.Marked, stats.NotFound, stats.SkippedTried, clock.Elapsed.TotalHours);
                ScanStats.Record(outcome, stats.Checked, stats.HadMarker + stats.Marked);
            }
            progress.Report(100);
        }

        private void Process(List<BaseItem> unit, Core.Detector detector, Attempts attempts, PluginOptions o, Stats stats, CancellationToken ct)
        {
            var saved = new List<double>();                     // the series' existing markers, as seconds before the end
            var todo = new List<(Core.Video Video, BaseItem Item, IReadOnlyList<MediaBrowser.Model.Entities.ChapterInfo> Chapters)>();

            foreach (var item in unit)
            {
                var chapters = _markers.Chapters(item);         // the only DB read per item
                var existing = MarkerWriter.Existing(item, chapters);
                if (existing.HasValue && !o.Redetect)
                {
                    stats.HadMarker++;
                    saved.Add(Library.Runtime(item) - existing.Value);
                    continue;
                }
                if (!o.Redetect && attempts.TriedRecently(item.InternalId)) { stats.SkippedTried++; continue; }

                var ep = item as Episode;
                todo.Add((new Core.Video
                {
                    Path = item.Path,
                    Runtime = Library.Runtime(item),
                    Embedded = MarkerWriter.Embedded(item, chapters),
                    Season = ep?.ParentIndexNumber ?? 0,
                    Episode = ep?.IndexNumber ?? 0
                }, item, chapters));
            }
            if (todo.Count == 0) return;
            stats.Analysed += todo.Count;

            Dictionary<Core.Video, Core.Found> found;
            if (todo[0].Item is Episode ep0)
                found = detector.Series(ep0.SeriesName ?? "?", todo.Select(t => t.Video).ToList(), saved, ct);
            else
            {
                found = new Dictionary<Core.Video, Core.Found>();
                var f = detector.Movie(todo[0].Video, ct);
                if (f != null) found[todo[0].Video] = f;
            }

            foreach (var t in todo)
            {
                if (found.TryGetValue(t.Video, out var f))
                {
                    _markers.Save(t.Item, f.Seconds, o.AlsoVisibleChapterOnEpisodes, t.Chapters);
                    attempts.Succeeded(t.Item.InternalId);
                    stats.Marked++;
                    if (!(t.Item is Episode))
                        _log.Info("CreditsMarker: '{0}' -> {1} ({2}).", Library.Describe(t.Item), Library.Time(f.Seconds), f.How);
                }
                else
                {
                    attempts.Failed(t.Item.InternalId);
                    stats.NotFound++;
                }
            }
        }

        private sealed class Stats
        {
            public int Checked, HadMarker, Marked, NotFound, SkippedTried, Analysed;
        }
    }
}
