// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;

namespace Emby.CreditsMarker.Core
{
    /// <summary>Recognises the file's own "Credits" chapter: free and more accurate than any analysis.</summary>
    public static class ChapterNames
    {
        private static readonly HashSet<string> EndCredits = new HashSet<string>(StringComparer.Ordinal)
        {
            "credits", "credit", "end credits", "endcredits", "end credit",
            "closing credits", "closing credit", "dub credits", "dub credit",
            "credits start", "credits roll", "credit roll", "credits roll credits",
            "créditos", "creditos", "ending", "ending credits", "end credits scene",
            "outro", "outro credits", "roll credits", "final credits"
        };

        /// <summary>
        /// Is this chapter name the START of the end credits? Strict on purpose: the name must
        /// essentially BE a credits label ("Opening Credits" or "Matthews Takes the Credit" are not).
        /// </summary>
        public static bool LooksLikeEndCredits(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var n = name.Trim().ToLowerInvariant();

            // drop a leading index: "12. ", "12) ", "12 - "
            int k = 0;
            while (k < n.Length && char.IsDigit(n[k])) k++;
            if (k > 0 && k < n.Length)
            {
                int j = k;
                while (j < n.Length && (n[j] == '.' || n[j] == ')' || n[j] == '-' || n[j] == '–' || n[j] == ' ')) j++;
                if (j > k) n = n.Substring(j).Trim();
            }

            // anime ending theme: "ED", "ED 01 - ...", "ED01"
            if (n == "ed" || n.StartsWith("ed ") || n.StartsWith("ed-")
                || n.StartsWith("ed0") || n.StartsWith("ed1") || n.StartsWith("ed2"))
                return true;

            return EndCredits.Contains(n);
        }

        /// <summary>
        /// Earliest credits-named chapter in the last part of the video (78%..108% - some containers
        /// time chapters past the stream end), clamped just inside the runtime. Null if none.
        /// </summary>
        public static double? EmbeddedCredits(IEnumerable<KeyValuePair<string, double>> chapters, double runtime)
        {
            if (chapters == null || runtime <= 0) return null;
            double? best = null;
            foreach (var c in chapters)
            {
                if (!LooksLikeEndCredits(c.Key)) continue;
                if (c.Value < runtime * 0.78 || c.Value > runtime * 1.08) continue;
                if (best == null || c.Value < best.Value) best = c.Value;
            }
            return best == null ? (double?)null : Math.Min(best.Value, runtime * 0.985);
        }
    }
}
