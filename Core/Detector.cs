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
        public string How;          // chapter | series | fingerprint(-series) | black(-series)
    }

    /// <summary>
    /// Decides where the credits start. The whole strategy lives here, Emby-free, so the plugin and
    /// the test tool run exactly the same code. Cheapest source first:
    ///   1. the file's own "Credits" chapter;
    ///   2. (episodes) the credits length the series already knows - no ffmpeg at all;
    ///   3. (episodes) the recurring end-theme music, found by audio fingerprint - moved back to the cut to
    ///      black before it when that music is only the closing dub credits and logos;
    ///   4. (episodes) a cut to black the same number of seconds before the end in most episodes;
    ///   movies: their chapter, else the longest cut to black near the end.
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
        /// The unmarked episodes of ONE series. <paramref name="knownTails"/> are the credits its other
        /// episodes already have, as seconds before the end. Episodes with no answer are left out:
        /// better no marker than one that cuts the episode short.
        /// </summary>
        public Dictionary<Video, Found> Series(string name, IList<Video> episodes, IList<double> knownTails, CancellationToken ct)
        {
            var result = new Dictionary<Video, Found>();
            var todo = new List<Video>();
            var known = new List<double>(knownTails ?? new double[0]);
            foreach (var v in episodes)
            {
                if (v.Embedded.HasValue)
                {
                    result[v] = new Found { Seconds = v.Embedded.Value, How = "chapter" };
                    known.Add(v.Runtime - v.Embedded.Value);
                }
                else todo.Add(v);
            }
            if (todo.Count == 0) return result;

            // 1. The series already knows how long its credits are.
            var tail = Consensus.OfKnownTails(known);
            if (tail.HasValue)
            {
                Apply(result, todo, tail.Value, "series");
                _log($"'{name}': {todo.Count} episode(s) get the series' {tail.Value:0}s of credits (no analysis).");
                return result;
            }
            if (todo.Count < 2) return result;   // one lone episode: nothing to compare it with

            var ordered = todo.OrderBy(v => v.Season).ThenBy(v => v.Episode).ToList();

            // 2. The end theme: the same music at the end of every episode.
            if (_s.Fingerprint && Fingerprint.Available(_ffmpeg, ct))
            {
                var tails = new List<(Video V, Fingerprint.Tail T)>();
                foreach (var v in ordered)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var t = Fingerprint.Extract(_ffmpeg, v.Path, v.Runtime, _s.FingerprintTailFraction, _s.TimeoutSeconds, ct);
                        if (t != null) tails.Add((v, t));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { _log($"fingerprint failed on '{v.Path}': {ex.Message}"); }
                }
                var starts = Fingerprint.Starts(tails.Select(x => x.T).ToList(), _s.FingerprintMinRunSeconds, out bool toTheEnd);
                var own = new Dictionary<Video, double>();
                for (int i = 0; i < tails.Count; i++)
                    if (starts[i].HasValue) own[tails[i].V] = tails[i].V.Runtime - starts[i].Value;
                if (Settle(name, "fingerprint", todo, own, tolerance: 5, majority: 0.5, result))
                {
                    if (toTheEnd) BeforeClosing(name, ordered, result, ct);
                    return result;
                }
            }

            // 3. A cut to black at the same distance from the end in most episodes.
            var candidates = BlackTails(ordered, ct);
            var vote = BlackVote(candidates, tolerance: 3);
            if (vote.HasValue && vote.Value.Votes >= Math.Max(3, Math.Ceiling(todo.Count * 0.75)) && Consensus.Plausible(vote.Value.Tail, todo[0].Runtime))
            {
                var own = new Dictionary<Video, double>();
                foreach (var kv in candidates)
                {
                    var near = kv.Value.Where(t => Math.Abs(t - vote.Value.Tail) <= 3).OrderBy(t => Math.Abs(t - vote.Value.Tail)).ToList();
                    if (near.Count > 0) own[kv.Key] = near[0];
                }
                if (Settle(name, "black", todo, own, tolerance: 3, majority: 0.75, result)) return result;
            }

            _log($"'{name}': no reliable credits signal - left unmarked.");
            return result;
        }

        /// <summary>Per episode, how long before the end (s) each long enough cut to black starts.</summary>
        private Dictionary<Video, List<double>> BlackTails(IEnumerable<Video> videos, CancellationToken ct)
        {
            var tails = new Dictionary<Video, List<double>>();
            foreach (var v in videos)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    tails[v] = BlackFrames.Blocks(_ffmpeg, v.Path, v.Runtime, _s, ct)
                        .Where(b => b.Start >= v.Runtime * _s.EarliestFraction && b.Start <= v.Runtime * _s.LatestFraction && b.End - b.Start >= _s.MinBlackSeconds)
                        .Select(b => v.Runtime - b.Start).ToList();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _log($"ffmpeg failed on '{v.Path}': {ex.Message}"); }
            }
            return tails;
        }

        /// <summary>
        /// The end theme found runs until the end of the file: often that is only the dub credits and logos, and
        /// the real credits (different music each time) start 1-3 minutes earlier. If at least 3 of 4 episodes
        /// cut to black at about the same distance before it, the credits start there.
        /// </summary>
        private void BeforeClosing(string name, IList<Video> episodes, Dictionary<Video, Found> result, CancellationToken ct)
        {
            var closing = Median(episodes.Select(v => v.Runtime - result[v].Seconds));
            var earlier = BeforeClosing(BlackTails(episodes, ct), closing, episodes.Count);
            if (earlier == null) return;
            var usual = Median(earlier.Values);
            foreach (var v in episodes)
            {
                bool mine = earlier.TryGetValue(v, out var t);
                result[v] = new Found { Seconds = v.Runtime - (mine ? t : usual), How = mine ? "black" : "black-series" };
            }
            _log($"'{name}': the shared ending ({closing:0}s) is only the closing part; credits last ~{usual:0}s ({earlier.Count}/{episodes.Count} episodes agree).");
        }

        /// <summary>The episodes' own cuts to black before the closing part, or null when they don't agree.</summary>
        public static Dictionary<T, double> BeforeClosing<T>(Dictionary<T, List<double>> blacks, double closing, int episodes)
        {
            const double tolerance = 8;
            var near = blacks.ToDictionary(kv => kv.Key, kv => kv.Value.Where(t => t >= closing + 10 && t <= closing + 240).ToList());
            double? best = null;
            int votes = 0;
            foreach (var t in near.Values.SelectMany(x => x).OrderBy(x => x))   // a tie goes to the latest point: safer
            {
                int n = near.Values.Count(list => list.Any(o => Math.Abs(o - t) <= tolerance));
                if (n > votes) { votes = n; best = t; }
            }
            if (best == null || votes < Math.Max(3, Math.Ceiling(episodes * 0.75))) return null;
            return near.Where(kv => kv.Value.Any(o => Math.Abs(o - best.Value) <= tolerance))
                       .ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(o => Math.Abs(o - best.Value)).First());
        }

        private static double Median(IEnumerable<double> values)
        {
            var s = values.OrderBy(x => x).ToList();
            return s[s.Count / 2];
        }

        /// <summary>
        /// Per-episode tails from one method. If most agree, those inside the group keep their own
        /// value and the rest get the group's median; otherwise nothing is decided.
        /// </summary>
        private bool Settle(string name, string how, IList<Video> todo, Dictionary<Video, double> own, double tolerance, double majority, Dictionary<Video, Found> result)
        {
            var agreed = Consensus.Agreed(own.Values.ToList(), tolerance, 0, 2);
            if (!agreed.HasValue) return false;
            int inside = own.Values.Count(t => Math.Abs(t - agreed.Value) <= tolerance);
            if (inside < Math.Max(2, Math.Ceiling(todo.Count * majority)) || !Consensus.Plausible(agreed.Value, todo.Min(v => v.Runtime))) return false;

            foreach (var v in todo)
            {
                bool mine = own.TryGetValue(v, out var t) && Math.Abs(t - agreed.Value) <= tolerance;
                result[v] = new Found { Seconds = v.Runtime - (mine ? t : agreed.Value), How = mine ? how : how + "-series" };
            }
            _log($"'{name}': {how}: credits last ~{agreed.Value:0}s ({inside}/{todo.Count} episodes agree).");
            return true;
        }

        /// <summary>The tail (s) that the most episodes have a black block at, within the tolerance.</summary>
        private static (double Tail, int Votes)? BlackVote(Dictionary<Video, List<double>> candidates, double tolerance)
        {
            (double Tail, int Votes)? best = null;
            foreach (var t in candidates.Values.SelectMany(x => x))
            {
                int votes = candidates.Values.Count(list => list.Any(o => Math.Abs(o - t) <= tolerance));
                if (best == null || votes > best.Value.Votes) best = (t, votes);
            }
            return best;
        }

        private static void Apply(Dictionary<Video, Found> result, IEnumerable<Video> todo, double tail, string how)
        {
            foreach (var v in todo)
                if (Consensus.Plausible(tail, v.Runtime)) result[v] = new Found { Seconds = v.Runtime - tail, How = how };
        }

        private Found Black(Video v, CancellationToken ct)
        {
            double? sec = null;
            try { sec = BlackFrames.Find(_ffmpeg, v.Path, v.Runtime, _s, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _log($"ffmpeg failed on '{v.Path}': {ex.Message}"); }

            if (sec.HasValue) return new Found { Seconds = sec.Value, How = "black" };
            return null;
        }
    }
}
