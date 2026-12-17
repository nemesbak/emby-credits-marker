// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Emby.CreditsMarker.Core
{
    /// <summary>
    /// Method 1: most shows cut to black right before the credits. Decode the tail of the file
    /// with ffmpeg's blackdetect and take the longest black block inside the credits window.
    /// </summary>
    public static class BlackFrames
    {
        private static readonly Regex BlackRx = new Regex(
            @"black_start:(?<s>[0-9.]+)[^\n]*?black_end:(?<e>[0-9.]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Where the credits start (seconds), or null if there is no usable black block.</summary>
        public static double? Find(string ffmpeg, string file, double runtime, Settings s, CancellationToken ct)
        {
            if (runtime <= 60 || string.IsNullOrEmpty(file)) return null;
            return Pick(Blocks(ffmpeg, file, runtime, s, ct), runtime, s);
        }

        /// <summary>Every black block (absolute seconds) in the last TailFraction of the file.</summary>
        public static List<(double Start, double End)> Blocks(string ffmpeg, string file, double runtime, Settings s, CancellationToken ct)
        {

            double from = runtime * (1 - s.TailFraction);
            // Keyframe-only decoding is ~10x faster; results land on the keyframe grid (a couple of
            // seconds), plenty for a 60-100 s credits roll.
            double detect = s.FastKeyframeScan ? 0.1 : s.MinBlackSeconds;
            var args = new List<string> { "-hide_banner", "-nostdin" };
            if (s.FastKeyframeScan) args.AddRange(new[] { "-skip_frame", "nokey" });
            args.AddRange(new[]
            {
                "-ss", Num(from), "-i", file,
                "-vf", "blackdetect=d=" + Num(detect) + ":pix_th=0.10",
                "-an", "-sn", "-f", "null", "-"
            });

            var output = Ffmpeg.Run(ffmpeg, args, Math.Max(60, s.TimeoutSeconds), ct);
            return Parse(output.Stderr, from);
        }

        /// <summary>blackdetect lines -> absolute (start, end) pairs.</summary>
        public static List<(double Start, double End)> Parse(string stderr, double offset)
        {
            var list = new List<(double, double)>();
            foreach (Match m in BlackRx.Matches(stderr ?? string.Empty))
                list.Add((offset + double.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture),
                          offset + double.Parse(m.Groups["e"].Value, CultureInfo.InvariantCulture)));
            return list;
        }

        /// <summary>The longest block that starts inside the credits window and is long enough.</summary>
        public static double? Pick(IEnumerable<(double Start, double End)> blocks, double runtime, Settings s)
        {
            var best = blocks
                .Where(b => b.Start >= runtime * s.EarliestFraction && b.Start <= runtime * s.LatestFraction
                            && b.End - b.Start >= s.MinBlackSeconds)
                .OrderByDescending(b => b.End - b.Start)
                .FirstOrDefault();
            return best.End > 0 ? best.Start : (double?)null;
        }

        private static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
