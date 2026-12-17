// SPDX-License-Identifier: MIT
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Logging;

namespace Emby.CreditsMarker
{
    /// <summary>
    /// Option "Analyse new episodes on the fly": a new episode gets its marker within minutes
    /// instead of waiting for the nightly task. Waits a while after the episode appears (so a whole
    /// season import settles), then handles a few per tick with the same <see cref="Core.Detector"/>:
    /// usually the series already agrees on a credits % and no ffmpeg is needed at all.
    /// </summary>
    public class NewItemMonitor : IServerEntryPoint, IDisposable
    {
        private const int TickSeconds = 300;
        private const int MaxPerTick = 12;

        private readonly ILibraryManager _libraries;
        private readonly IFfmpegManager _ffmpeg;
        private readonly ILogger _log;
        private readonly MarkerWriter _markers;
        private readonly ConcurrentDictionary<long, DateTime> _pending = new ConcurrentDictionary<long, DateTime>();
        private Timer _timer;
        private int _busy;

        public NewItemMonitor(ILibraryManager libraries, IItemRepository repo, IFfmpegManager ffmpeg, ILogManager logs)
        {
            _libraries = libraries;
            _ffmpeg = ffmpeg;
            _log = logs.GetLogger("CreditsMarker");
            _markers = new MarkerWriter(repo, _log);
        }

        public void Run()
        {
            _libraries.ItemAdded += OnItemAdded;
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(TickSeconds), TimeSpan.FromSeconds(TickSeconds));
        }

        public void Dispose()
        {
            try { _libraries.ItemAdded -= OnItemAdded; } catch { }
            _timer?.Dispose();
            _timer = null;
        }

        private void OnItemAdded(object sender, ItemChangeEventArgs e)
        {
            // keep only the id: at this point the episode often has no media info yet
            if (e.Item is Episode ep && ep.InternalId != 0 && _pending.Count < 5000)
                _pending[ep.InternalId] = DateTime.UtcNow;
        }

        private void Tick()
        {
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
            try
            {
                var o = Plugin.Instance?.GetConfiguredOptions() ?? new PluginOptions();
                if (!o.AnalyzeNewEpisodes || !o.ProcessEpisodes) { _pending.Clear(); return; }

                var cutoff = DateTime.UtcNow.AddMinutes(-Math.Max(2, o.NewEpisodeDelayMinutes));
                var due = _pending.Where(kv => kv.Value <= cutoff).OrderBy(kv => kv.Value).Take(MaxPerTick).Select(kv => kv.Key).ToList();
                if (due.Count == 0) return;

                var allowed = Library.AllowedPaths(_libraries, o.LibraryNames, _log);
                var detector = new Core.Detector(_ffmpeg.FfmpegConfiguration.EncoderPath, Library.ToSettings(o), msg => _log.Debug("CreditsMarker: " + msg));

                foreach (var id in due)
                {
                    _pending.TryRemove(id, out _);
                    var ep = _libraries.GetItemById(id) as Episode;      // fresh copy, now with media info
                    try { Handle(ep, allowed, detector, o); }
                    catch (Exception ex) { _log.ErrorException("CreditsMarker: new episode '{0}' failed", ex, ep == null ? "?" : Library.Describe(ep)); }
                    Thread.Sleep(500);   // gentle on a live server
                }
            }
            catch (Exception ex) { _log.ErrorException("CreditsMarker: new-episode monitor error", ex); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        private void Handle(Episode ep, List<string> allowed, Core.Detector detector, PluginOptions o)
        {
            if (!Library.Analysable(ep, allowed)) return;   // no media info yet -> the nightly task gets it
            var chapters = _markers.Chapters(ep);
            if (MarkerWriter.Existing(ep, chapters).HasValue) return;

            var video = new Core.Video { Path = ep.Path, Runtime = Library.Runtime(ep), Embedded = MarkerWriter.Embedded(ep, chapters) };
            var found = detector.Series(ep.SeriesName ?? "?", new[] { video }, KnownTails(ep), CancellationToken.None);
            if (found.TryGetValue(video, out var f))
            {
                _markers.Save(ep, f.Seconds, o.AlsoVisibleChapterOnEpisodes, chapters);
                _log.Info("CreditsMarker: new episode '{0}' -> {1} ({2}).", Library.Describe(ep), Library.Time(f.Seconds), f.How);
            }
        }

        /// <summary>Credits already saved on the other episodes of this series, as seconds before the end.</summary>
        private List<double> KnownTails(Episode ep)
        {
            var list = new List<double>();
            if (ep.SeriesId == 0) return list;
            foreach (var other in _libraries.GetItemList(new InternalItemsQuery { Recursive = true, IncludeItemTypes = new[] { "Episode" }, SeriesIds = new[] { ep.SeriesId } }))
            {
                double rt = Library.Runtime(other);
                if (rt <= 0 || other.InternalId == ep.InternalId) continue;
                var at = MarkerWriter.Existing(other, _markers.Chapters(other));
                if (at.HasValue) list.Add(rt - at.Value);
            }
            return list;
        }
    }
}
