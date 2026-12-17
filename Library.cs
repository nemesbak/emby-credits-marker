// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;

namespace Emby.CreditsMarker
{
    /// <summary>Small helpers shared by the nightly task and the new-episode monitor.</summary>
    internal static class Library
    {
        public const long TicksPerSecond = 10_000_000L;

        /// <summary>Disk folders of the libraries named in the settings. Empty list = every library.</summary>
        public static List<string> AllowedPaths(ILibraryManager libraries, string names, ILogger log)
        {
            var wanted = (names ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            var paths = new List<string>();
            if (wanted.Count == 0) return paths;
            try
            {
                // match by folder: more robust than CollectionFolders in mixed libraries
                foreach (var vf in libraries.GetVirtualFolders())
                    if (vf.Locations != null && wanted.Any(w => string.Equals(w, vf.Name, StringComparison.OrdinalIgnoreCase)))
                        paths.AddRange(vf.Locations.Where(l => !string.IsNullOrEmpty(l)));
            }
            catch (Exception ex) { log.ErrorException("CreditsMarker: could not resolve library names", ex); }
            return paths;
        }

        /// <summary>A real local file, longer than a minute, inside the allowed libraries.</summary>
        public static bool Analysable(BaseItem item, List<string> allowedPaths)
            => item != null && !item.IsVirtualItem && item.IsFileProtocol && !string.IsNullOrEmpty(item.Path)
               && (item.RunTimeTicks ?? 0) > 60 * TicksPerSecond
               && (allowedPaths.Count == 0 || allowedPaths.Any(p => item.Path.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

        public static double Runtime(BaseItem item) => (item.RunTimeTicks ?? 0) / (double)TicksPerSecond;

        public static Core.Settings ToSettings(PluginOptions o) => new Core.Settings
        {
            FastKeyframeScan = o.FastKeyframeScan,
            MinBlackSeconds = o.MinBlackSeconds > 0 ? o.MinBlackSeconds : 1.0,
            EarliestFraction = Core.Settings.Clamp(o.EarliestCreditsPercent, 50, 98) / 100.0,
            LatestFraction = Core.Settings.Clamp(o.LatestCreditsPercent, 60, 100) / 100.0,
            TailFraction = Core.Settings.Clamp(o.AnalyzeTailPercent, 5, 60) / 100.0,
            Fingerprint = o.EnableFingerprintFallback,
            FingerprintTailFraction = Core.Settings.Clamp(o.FingerprintTailPercent, 10, 45) / 100.0,
            FingerprintMinRunSeconds = Math.Max(8, o.FingerprintMinRunSeconds),
            FixedFallbackFraction = o.HeuristicFallback ? Core.Settings.Clamp(o.HeuristicPercent, 60, 99) / 100.0 : (double?)null,
            TimeoutSeconds = Math.Max(60, o.FfmpegTimeoutSeconds)
        };

        public static string Describe(BaseItem item)
        {
            var ep = item as Episode;
            return ep != null && !string.IsNullOrEmpty(ep.SeriesName) ? ep.SeriesName + " - " + item.Name : item.Name;
        }

        public static string Time(double seconds)
        {
            var t = TimeSpan.FromSeconds(seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0:0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds);
        }
    }
}
