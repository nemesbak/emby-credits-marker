// SPDX-License-Identifier: MIT
// probe <ffmpeg> <input.json> [--hide-embedded]
//
// input.json: { "series": [ { "name": "...", "episodes": [ {"id":1,"path":"...","runtime":1300.5,
//               "season":1,"episode":2,"chapters":[["Credits",1240.0]]} ] } ], "movies": [ {same fields} ] }
// Prints one JSON line per video: {"id":1,"seconds":1238.2,"how":"black","ms":5321}
// (seconds null = nothing found). --hide-embedded ignores the files' own credits chapters, to
// measure the analysis against them.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Emby.CreditsMarker.Core;

var ffmpeg = args[0];
var doc = JsonDocument.Parse(File.ReadAllText(args[1])).RootElement;
bool hide = args.Contains("--hide-embedded");
Ffmpeg.CacheDir = Environment.GetEnvironmentVariable("PROBE_CACHE");
var detector = new Detector(ffmpeg, new Settings(), msg => Console.Error.WriteLine(msg));

Video ToVideo(JsonElement e) => new Video
{
    Path = e.GetProperty("path").GetString(),
    Runtime = e.GetProperty("runtime").GetDouble(),
    Season = e.TryGetProperty("season", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : 0,
    Episode = e.TryGetProperty("episode", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0,
    Embedded = hide || !e.TryGetProperty("chapters", out var c) ? (double?)null
        : ChapterNames.EmbeddedCredits(c.EnumerateArray().Select(x => new System.Collections.Generic.KeyValuePair<string, double>(x[0].GetString(), x[1].GetDouble())),
                                       e.GetProperty("runtime").GetDouble()),
    Tag = e.GetProperty("id").GetInt64()
};

if (args.Contains("--dump-black"))
{
    // Raw material for tuning: every black block in the last 25% of each video.
    var wide = new Settings { TailFraction = 0.25 };
    var all = new System.Collections.Generic.List<JsonElement>();
    if (doc.TryGetProperty("series", out var ss)) foreach (var s in ss.EnumerateArray()) all.AddRange(s.GetProperty("episodes").EnumerateArray());
    if (doc.TryGetProperty("movies", out var ms)) all.AddRange(ms.EnumerateArray());
    foreach (var e in all)
    {
        var v = ToVideo(e);
        try
        {
            var b = BlackFrames.Blocks(ffmpeg, v.Path, v.Runtime, wide, CancellationToken.None);
            Console.WriteLine(JsonSerializer.Serialize(new { id = (long)v.Tag, blocks = b.Select(x => new[] { x.Start, x.End }) }));
        }
        catch (Exception ex) { Console.Error.WriteLine($"{v.Path}: {ex.Message}"); }
    }
    return;
}

void Print(Video v, Found f, long ms) => Console.WriteLine(JsonSerializer.Serialize(new
{
    id = (long)v.Tag, seconds = f?.Seconds, how = f?.How, ms
}));

if (doc.TryGetProperty("series", out var series))
    foreach (var s in series.EnumerateArray())
    {
        var eps = s.GetProperty("episodes").EnumerateArray().Select(ToVideo).ToList();
        var clock = Stopwatch.StartNew();
        var found = detector.Series(s.GetProperty("name").GetString(), eps, null, CancellationToken.None);
        long each = clock.ElapsedMilliseconds / Math.Max(1, eps.Count);
        foreach (var v in eps) Print(v, found.TryGetValue(v, out var f) ? f : null, each);
    }

if (doc.TryGetProperty("movies", out var movies))
    foreach (var m in movies.EnumerateArray())
    {
        var v = ToVideo(m);
        var clock = Stopwatch.StartNew();
        Print(v, detector.Movie(v, CancellationToken.None), clock.ElapsedMilliseconds);
    }
