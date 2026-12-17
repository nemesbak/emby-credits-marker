// SPDX-License-Identifier: MIT
using Emby.Web.GenericEdit;
using MediaBrowser.Model.LocalizationAttributes;

namespace Emby.CreditsMarker
{
    // The [DisplayNameL] / [DescriptionL] keys are the English strings themselves.
    // Translations live in strings/<locale>.json (embedded, see Plugin.GetTranslations);
    // with no translation the key is shown as-is, i.e. English.
    public class PluginOptions : EditableOptionsBase
    {
        public override string EditorTitle => "Credits Marker";

        private const string Blurb =
            "Marks where the end credits start so you can skip them - Emby has no built-in "
            + "end-credits detection.\n"
            + "A nightly task (\"Detect end credits\") works out the credits-start point of every "
            + "episode and movie and stores it. On episodes, Emby's player shows the \"Up Next\" "
            + "card exactly there (one click to the next episode). Turn on \"Auto-skip credits\" "
            + "and the server advances episodes by itself, on any client.";

        public override string EditorDescription
        {
            get
            {
                var blurb = Localization.T(Blurb);
                var status = ScanStats.Describe();
                return status == null ? blurb : blurb + "\n\n" + status;
            }
        }

        // ─────────────────────────────  What to scan  ─────────────────────────────

        [DisplayNameL("Process episodes")]
        [DescriptionL("Analyse episodes and mark where the end credits start.")]
        public bool ProcessEpisodes { get; set; } = true;

        [DisplayNameL("Process movies")]
        [DescriptionL("Add a visible \"Credits\" chapter to movies (Emby's \"Up Next\" card doesn't apply to films). Off by default.")]
        public bool ProcessMovies { get; set; } = false;

        [DisplayNameL("Libraries")]
        [DescriptionL("Comma-separated library names to limit the scan to. Empty = every video library.")]
        public string LibraryNames { get; set; } = "";

        // ─────────────────────────────  Markers  ─────────────────────────────

        [DisplayNameL("Visible chapter on the seek bar")]
        [DescriptionL("Besides the hidden marker, add a visible \"Credits\" tick on the progress bar. Works even if the viewer turned the \"next episode\" overlay off. Recommended.")]
        public bool AlsoVisibleChapterOnEpisodes { get; set; } = true;

        // ─────────────────────────────  Auto-skip  ─────────────────────────────

        [DisplayNameL("Auto-skip credits")]
        [DescriptionL("When an episode reaches the credits, the server tells the player to jump to the next episode. Works on every client, including iOS. Off by default.")]
        public bool AutoSkipCredits { get; set; } = false;

        [DisplayNameL("Auto-skip users")]
        [DescriptionL("Comma-separated usernames the auto-skip applies to. Empty = everyone.")]
        public string AutoSkipUsers { get; set; } = "";

        [DisplayNameL("On-screen notice when skipping")]
        [DescriptionL("Show a short message in the player just before the auto-skip, so it doesn't look like a glitch. Rendered the same way as Emby's own notices.")]
        public bool AutoSkipNotice { get; set; } = true;

        [DisplayNameL("Notice text")]
        [DescriptionL("The message shown when auto-skipping. Leave empty to use a built-in message in the server's language.")]
        public string AutoSkipNoticeText { get; set; } = "";

        // ─────────────────────────────  Scanning  ─────────────────────────────

        [DisplayNameL("Re-scan already-marked items")]
        [DescriptionL("Re-analyse items that already have a marker (e.g. after updating the plugin). Turn it off again afterwards.")]
        public bool Redetect { get; set; } = false;

        [DisplayNameL("Analyse new episodes on the fly")]
        [DescriptionL("When an episode is added, analyse it within minutes instead of waiting for the nightly task. If the series already has a consensus it's applied instantly, no ffmpeg. Off by default.")]
        public bool AnalyzeNewEpisodes { get; set; } = false;

        // The detection itself has no knobs: its values were measured on ~1,000 real episodes.

        [DisplayNameL("Max hours per run")]
        [DescriptionL("Stop the task after this many hours and resume next run (on top of Emby's own cap). 0 = unlimited.")]
        public double MaxRunHours { get; set; } = 10;

    }
}
