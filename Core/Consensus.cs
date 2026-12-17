// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.CreditsMarker.Core
{
    /// <summary>
    /// Episodes of a series put their credits at roughly the same fraction of the runtime.
    /// These helpers find that shared fraction, so one odd episode can be corrected.
    /// </summary>
    public static class Consensus
    {
        /// <summary>Largest group of values that fits in a window of the given width (input order doesn't matter).</summary>
        public static List<double> DensestCluster(IEnumerable<double> values, double window)
        {
            var sorted = values.OrderBy(v => v).ToList();
            int bestStart = 0, bestLen = 0;
            for (int i = 0; i < sorted.Count; i++)
            {
                int j = i;
                while (j < sorted.Count && sorted[j] - sorted[i] <= window) j++;
                if (j - i > bestLen) { bestLen = j - i; bestStart = i; }
            }
            return sorted.GetRange(bestStart, bestLen);
        }

        /// <summary>
        /// Black-frame results of one series' episodes (as fractions; null = nothing found).
        /// If most of them agree within 3%, returns the agreeing range and its median.
        /// Needs at least 4 episodes and a 55% majority.
        /// </summary>
        public static (double Low, double High, double Median)? OfBlackResults(IList<double?> fractions)
        {
            var found = fractions.Where(f => f.HasValue).Select(f => f.Value).ToList();
            if (fractions.Count < 4 || found.Count < 2) return null;
            var group = DensestCluster(found, 0.03);
            if (group.Count < Math.Max(2, (int)Math.Ceiling(fractions.Count * 0.55))) return null;
            return (group[0], group[group.Count - 1], group[group.Count / 2]);
        }

        /// <summary>
        /// Markers already saved on a series' episodes (as fractions). If at least 3 exist and a 60%
        /// majority agrees within 1.5%, a new episode can simply reuse their median - no ffmpeg.
        /// </summary>
        public static double? OfSavedMarkers(IList<double> fractions)
        {
            if (fractions.Count < 3) return null;
            var group = DensestCluster(fractions, 0.015);
            if (group.Count < Math.Max(3, (int)Math.Ceiling(fractions.Count * 0.6))) return null;
            double median = group[group.Count / 2];
            return median < 0.75 || median > 0.995 ? (double?)null : median;
        }
    }
}
