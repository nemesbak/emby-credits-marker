// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace Emby.CreditsMarker.Core
{
    /// <summary>
    /// Method 2, for series whose credits roll over the show (anime and the like): the end theme
    /// is the same music every episode. Fingerprint the audio at the end of a few episodes with
    /// chromaprint, find the longest stretch they share, and where it starts is the credits.
    /// </summary>
    public static class Fingerprint
    {
        public sealed class Tail
        {
            public uint[] Prints;       // chromaprint sub-fingerprints, ~8 per second
            public double Start;        // where the tail starts in the episode (s)
            public double Runtime;      // episode length (s)
            public double PerSecond;    // measured, not assumed
        }

        private static int _available = -1;   // -1 unknown, 0 no, 1 yes

        /// <summary>Does this ffmpeg have the chromaprint muxer? Checked once.</summary>
        public static bool Available(string ffmpeg, CancellationToken ct)
        {
            if (_available >= 0) return _available == 1;
            try
            {
                // a short tone (silence would give no output)
                var o = Ffmpeg.Run(ffmpeg, new[]
                {
                    "-hide_banner", "-nostdin", "-f", "lavfi",
                    "-i", "sine=frequency=440:sample_rate=11025:duration=6",
                    "-ac", "1", "-f", "chromaprint", "-fp_format", "raw", "-"
                }, 20, ct);
                _available = o.ExitCode == 0 && o.Stdout.Length >= 8 ? 1 : 0;
            }
            catch (OperationCanceledException) { throw; }
            catch { _available = 0; }
            return _available == 1;
        }

        /// <summary>Fingerprint the last <paramref name="tailFraction"/> of an episode. Null if too little audio.</summary>
        public static Tail Extract(string ffmpeg, string file, double runtime, double tailFraction, int timeoutSeconds, CancellationToken ct)
        {
            double start = runtime * (1 - tailFraction);
            double length = runtime - start;
            var o = Ffmpeg.Run(ffmpeg, new[]
            {
                "-hide_banner", "-nostdin",
                "-ss", start.ToString("0.###", CultureInfo.InvariantCulture), "-i", file,
                "-t", (length + 5).ToString("0.###", CultureInfo.InvariantCulture),
                "-ac", "1", "-map", "0:a:0", "-f", "chromaprint", "-fp_format", "raw", "-"
            }, Math.Max(120, timeoutSeconds), ct);

            var prints = new uint[o.Stdout.Length / 4];
            for (int i = 0; i < prints.Length; i++) prints[i] = BitConverter.ToUInt32(o.Stdout, i * 4);
            if (prints.Length <= 200) return null;
            return new Tail { Prints = prints, Start = start, Runtime = runtime, PerSecond = prints.Length / Math.Max(1.0, length) };
        }

        /// <summary>
        /// Compare every pair of tails; each shared run of at least <paramref name="minRunSeconds"/> votes
        /// for "credits start at X% of the runtime" in both episodes. The densest group of votes wins.
        /// Null when there aren't enough agreeing votes, or they point somewhere implausible.
        /// </summary>
        public static double? OutroFraction(IList<Tail> tails, double minRunSeconds)
        {
            var votes = new List<double>();
            for (int i = 0; i < tails.Count; i++)
            for (int j = i + 1; j < tails.Count; j++)
            {
                var m = LongestCommonRun(tails[i].Prints, tails[j].Prints, 3);
                if (m.Length / tails[i].PerSecond < minRunSeconds) continue;
                votes.Add((tails[i].Start + m.OffsetA / tails[i].PerSecond) / tails[i].Runtime);
                votes.Add((tails[j].Start + m.OffsetB / tails[j].PerSecond) / tails[j].Runtime);
            }
            if (votes.Count < 3) return null;

            // one pair may match background music instead of the end theme - the majority decides
            var group = Consensus.DensestCluster(votes, 0.025);
            double median = group[group.Count / 2];
            if (group.Count < 3 || median < 0.78 || median > 0.995) return null;
            return median;
        }

        public struct Match
        {
            public int Length;   // frames
            public int OffsetA;  // start frame in a
            public int OffsetB;  // start frame in b
        }

        /// <summary>Longest run where a[oa+k] and b[ob+k] differ by at most maxErrBits bits.</summary>
        public static Match LongestCommonRun(uint[] a, uint[] b, int maxErrBits = 3)
        {
            var best = new Match();
            for (int shift = -(b.Length - 1); shift < a.Length; shift++)
            {
                int ia = shift > 0 ? shift : 0, ib = shift < 0 ? -shift : 0;
                int run = 0, runA = ia, runB = ib;
                for (; ia < a.Length && ib < b.Length; ia++, ib++)
                {
                    if (System.Numerics.BitOperations.PopCount(a[ia] ^ b[ib]) > maxErrBits) { run = 0; continue; }
                    if (run == 0) { runA = ia; runB = ib; }
                    if (++run > best.Length) best = new Match { Length = run, OffsetA = runA, OffsetB = runB };
                }
            }
            return best;
        }
    }
}
