// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Emby.CreditsMarker.Core
{
    /// <summary>A video to analyse. <see cref="Embedded"/> is the file's own credits chapter, if any.</summary>
    public sealed class Video
    {
        public string Path;
        public double Runtime;      // seconds
        public double? Embedded;    // seconds, from ChapterNames.EmbeddedCredits
        public int Season, Episode; // for ordering; 0 for movies
        public object Tag;          // whatever the caller needs to find the item again
    }

    public sealed class Found
    {
        public double Seconds;
        public string How;          // chapter | series | black | consensus | fingerprint | fixed
    }

    /// <summary>
    /// Decides where the credits start. The whole strategy lives here, Emby-free, so the plugin and
    /// the test tool run exactly the same code. Cheapest source first:
    ///   1. the file's own "Credits" chapter;
    ///   2. (episodes) the series' already-saved markers, if they agree - no ffmpeg at all;
    ///   3. a cut to black near the end (corrected by the series consensus when there is one);
    ///   4. (episodes) the recurring end-theme music, found by audio fingerprint.
    /// </summary>
    public sealed class Detector
    {
        private readonly string _ffmpeg;
        private readonly Settings _s;
        private readonly Action<string> _log;

        public Detector(string ffmpeg, Settings settings, Action<string> log = null)
        {
            _ffmpeg = ffmpeg;
            _s = settings;
            _log = log ?? (_ => { });
        }

        public Found Movie(Video v, CancellationToken ct)
        {
            if (v.Embedded.HasValue) return new Found { Seconds = v.Embedded.Value, How = "chapter" };
            return Black(v, ct);
        }

        /// <summary>
        /// The unmarked episodes of ONE series. <paramref name="savedFractions"/> are the markers its
        /// other episodes already have (credits / runtime). Episodes with no answer are left out.
        /// </summary>
        public Dictionary<Video, Found> Series(string name, IList<Video> episodes, IList<double> savedFractions, CancellationToken ct)
        {
            var result = new Dictionary<Video, Found>();
            var todo = new List<Video>();
            foreach (var v in episodes)
            {
                if (v.Embedded.HasValue) result[v] = new Found { Seconds = v.Embedded.Value, How = "chapter" };
                else todo.Add(v);
            }
            if (todo.Count == 0) return result;

            var saved = Consensus.OfSavedMarkers(savedFractions ?? new List<double>());
            if (saved.HasValue)
            {
                foreach (var v in todo) result[v] = new Found { Seconds = v.Runtime * saved.Value, How = "series" };
                _log($"'{name}': {todo.Count} episode(s) at {100 * saved.Value:0.0}% like the rest of the series (no analysis).");
                return result;
            }

            var black = new Dictionary<Video, Found>();
            foreach (var v in todo)
            {
                ct.ThrowIfCancellationRequested();
                var f = Black(v, ct);
                if (f != null) black[v] = f;
            }

            var agree = Consensus.OfBlackResults(todo.Select(v => black.TryGetValue(v, out var f) ? f.Seconds / v.Runtime : (double?)null).ToList());
            if (agree.HasValue)
            {
                var (low, high, median) = agree.Value;
                int corrected = 0;
                foreach (var v in todo)
                {
                    double? frac = black.TryGetValue(v, out var f) ? f.Seconds / v.Runtime : (double?)null;
                    bool inside = frac.HasValue && frac >= low - 1e-9 && frac <= high + 1e-9;
                    if (!inside) corrected++;
                    result[v] = inside ? black[v] : new Found { Seconds = v.Runtime * median, How = "consensus" };
                }
                _log($"'{name}': black frames agree at ~{100 * median:0.0}% ({todo.Count} episodes, {corrected} corrected).");
                return result;
            }

            // Black frames are unreliable for this series. Its end theme is the next best signal.
            if (_s.Fingerprint && todo.Count >= 3)
            {
                var outro = OutroOf(name, todo, ct);
                if (outro.HasValue)
                {
                    foreach (var v in todo) result[v] = new Found { Seconds = v.Runtime * outro.Value, How = "fingerprint" };
                    _log($"'{name}': end theme at {100 * outro.Value:0.0}% (fingerprint) -> {todo.Count} episode(s).");
                }
                return result;   // inconsistent black results are not trusted on their own
            }

            foreach (var kv in black) result[kv.Key] = kv.Value;   // small series: take what we have
            return result;
        }

        private Found Black(Video v, CancellationToken ct)
        {
            double? sec = null;
            try { sec = BlackFrames.Find(_ffmpeg, v.Path, v.Runtime, _s, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _log($"ffmpeg failed on '{v.Path}': {ex.Message}"); }

            if (sec.HasValue) return new Found { Seconds = sec.Value, How = "black" };
            if (_s.FixedFallbackFraction.HasValue) return new Found { Seconds = v.Runtime * _s.FixedFallbackFraction.Value, How = "fixed" };
            return null;
        }

        private double? OutroOf(string name, IList<Video> episodes, CancellationToken ct)
        {
            if (!Fingerprint.Available(_ffmpeg, ct))
            {
                _log("ffmpeg has no chromaprint - fingerprint detection is off.");
                return null;
            }
            var tails = new List<Fingerprint.Tail>();
            foreach (var v in episodes.OrderBy(e => e.Season).ThenBy(e => e.Episode).Take(3))
            {
                try
                {
                    var t = Fingerprint.Extract(_ffmpeg, v.Path, v.Runtime, _s.FingerprintTailFraction, _s.TimeoutSeconds, ct);
                    if (t != null) tails.Add(t);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _log($"fingerprint failed on '{v.Path}': {ex.Message}"); }
            }
            if (tails.Count < 2)
            {
                _log($"'{name}': could not fingerprint enough episodes ({tails.Count}).");
                return null;
            }
            var outro = Fingerprint.OutroFraction(tails, _s.FingerprintMinRunSeconds);
            if (!outro.HasValue) _log($"'{name}': no recurring end theme found.");
            return outro;
        }
    }
}
