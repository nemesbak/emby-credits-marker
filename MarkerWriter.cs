// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;

namespace Emby.CreditsMarker
{
    /// <summary>
    /// Reads and writes the credits marker. Emby replaces an item's whole chapter list on save,
    /// so this rebuilds it keeping everything that isn't ours (intro markers, the file's chapters).
    /// </summary>
    internal sealed class MarkerWriter
    {
        public const string MarkerName = "Credits";
        // a "Credits" chapter this close to our target is ours (or a duplicate); further away it's the release's own
        private const long OwnMarkerToleranceTicks = 30 * Library.TicksPerSecond;

        private readonly IItemRepository _repo;
        private readonly ILogger _log;

        public MarkerWriter(IItemRepository repo, ILogger log)
        {
            _repo = repo;
            _log = log;
        }

        public List<ChapterInfo> Chapters(BaseItem item) => _repo.GetChapters(item) ?? new List<ChapterInfo>();

        /// <summary>
        /// Saved credits position in seconds, or null. Episodes need a real CreditsStart marker (that's
        /// what drives "Up Next" and auto-skip). Movies never get one, so a late "Credits" chapter counts.
        /// </summary>
        public static double? Existing(BaseItem item, IReadOnlyList<ChapterInfo> chapters)
        {
            var marker = chapters.FirstOrDefault(c => c.MarkerType == MarkerType.CreditsStart);
            if (marker != null) return marker.StartPositionTicks / (double)Library.TicksPerSecond;
            if (item is Episode) return null;

            long rt = item.RunTimeTicks ?? 0;
            var chapter = chapters.FirstOrDefault(c => c.MarkerType == MarkerType.Chapter
                && string.Equals(c.Name, MarkerName, StringComparison.Ordinal)
                && (rt <= 0 || c.StartPositionTicks >= (long)(rt * 0.55)));
            return chapter == null ? (double?)null : chapter.StartPositionTicks / (double)Library.TicksPerSecond;
        }

        /// <summary>The file's own end-credits chapter (seconds), if it has one.</summary>
        public static double? Embedded(BaseItem item, IReadOnlyList<ChapterInfo> chapters)
            => Core.ChapterNames.EmbeddedCredits(
                chapters.Where(c => c.MarkerType == MarkerType.Chapter)
                        .Select(c => new KeyValuePair<string, double>(c.Name, c.StartPositionTicks / (double)Library.TicksPerSecond)),
                Library.Runtime(item));

        /// <summary>
        /// Episodes get a hidden CreditsStart marker (plus a visible "Credits" chapter if wanted);
        /// movies get only the visible chapter, since Emby's "Up Next" doesn't apply to them.
        /// </summary>
        public void Save(BaseItem item, double seconds, bool visibleChapter, IReadOnlyList<ChapterInfo> chapters = null)
        {
            var original = chapters ?? Chapters(item);
            bool isEpisode = item is Episode;
            long ticks = (long)Math.Round(seconds * Library.TicksPerSecond);

            var keep = original
                .Where(c => c.MarkerType != MarkerType.CreditsStart
                            && !(c.MarkerType == MarkerType.Chapter
                                 && string.Equals(c.Name, MarkerName, StringComparison.Ordinal)
                                 && Math.Abs(c.StartPositionTicks - ticks) <= OwnMarkerToleranceTicks))
                .ToList();

            var list = new List<ChapterInfo>(keep);
            if (isEpisode)
                list.Add(new ChapterInfo { StartPositionTicks = ticks, MarkerType = MarkerType.CreditsStart, Name = MarkerName });

            // a visible tick on the seek bar, unless a credits-ish chapter is already there
            bool tickNearby = keep.Any(c => c.MarkerType == MarkerType.Chapter
                                            && Core.ChapterNames.LooksLikeEndCredits(c.Name)
                                            && Math.Abs(c.StartPositionTicks - ticks) <= OwnMarkerToleranceTicks);
            if ((visibleChapter || !isEpisode) && !tickNearby)
                list.Add(new ChapterInfo { StartPositionTicks = ticks, MarkerType = MarkerType.Chapter, Name = MarkerName });

            list = list.OrderBy(c => c.StartPositionTicks).ThenBy(c => (int)c.MarkerType).ToList();
            for (int i = 0; i < list.Count; i++) list[i].ChapterIndex = i;

            // Safety net: never write a list that lost something that was there before.
            foreach (var c in keep)
            {
                if (!list.Any(x => x.MarkerType == c.MarkerType && x.StartPositionTicks == c.StartPositionTicks
                                   && string.Equals(x.Name, c.Name, StringComparison.Ordinal)))
                {
                    _log.Error("CreditsMarker: '{0}' - write aborted, it would drop an existing marker ({1} @ {2} ticks).",
                        Library.Describe(item), c.MarkerType, c.StartPositionTicks);
                    return;
                }
            }
            _repo.SaveChapters(item.InternalId, list);
        }
    }
}
