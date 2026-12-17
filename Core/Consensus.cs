// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.CreditsMarker.Core
{
    /// <summary>
    /// Within a series the credits last almost exactly the same number of SECONDS every episode
    /// (measured on 90 series: ~3 s spread), even when episode lengths differ. So everything here
    /// works on "tails" = seconds from the credits to the end of the file, not on percentages.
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
        /// The tail most of these agree on (within <paramref name="window"/> seconds), or null when
        /// fewer than <paramref name="minCount"/> values or less than <paramref name="majority"/> of them agree.
        /// </summary>
        public static double? Agreed(IList<double> tails, double window, double majority, int minCount)
        {
            if (tails.Count < minCount) return null;
            var group = DensestCluster(tails, window);
            if (group.Count < Math.Max(minCount, (int)Math.Ceiling(tails.Count * majority))) return null;
            return group[group.Count / 2];
        }

        /// <summary>Markers already known for a series (saved or from the files' own chapters): 3+ and a 60% majority within 4 s.</summary>
        public static double? OfKnownTails(IList<double> tails) => Agreed(tails, 4, 0.6, 3);

        /// <summary>A credits roll lasts between 10 s and a quarter of the video.</summary>
        public static bool Plausible(double tail, double runtime) => tail >= 10 && tail <= runtime * 0.25;
    }
}
