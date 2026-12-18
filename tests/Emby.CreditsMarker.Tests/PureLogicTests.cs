// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Emby.CreditsMarker;
using Emby.CreditsMarker.Core;
using Xunit;

public class LooksLikeEndCreditsTests
{
    [Theory]
    [InlineData("Credits")]
    [InlineData("credits")]
    [InlineData("End Credits")]
    [InlineData("end credit")]
    [InlineData("Dub credits")]
    [InlineData("Closing Credits")]
    [InlineData("Credits Start")]
    [InlineData("Ending")]
    [InlineData("Outro")]
    [InlineData("Créditos")]
    [InlineData("23. End Credits")]
    [InlineData("ED")]
    [InlineData("ED 01 - \"Heroes\" by Brian The Sun")]
    public void Accepts_real_credits_labels(string name)
        => Assert.True(ChapterNames.LooksLikeEndCredits(name));

    [Theory]
    [InlineData("Opening Credits")]
    [InlineData("2. Opening Credits")]
    [InlineData("Matthews Takes the Credit")]
    [InlineData("Sheldon Watches Penny Struggle, Opening Credits")]
    [InlineData("Scene 1")]
    [InlineData("Recap")]
    [InlineData("Chapter 5")]
    [InlineData("Capítulo 10")]
    [InlineData("Credits End")]
    [InlineData("Escena Poscréditos")]
    [InlineData("")]
    [InlineData(null)]
    public void Rejects_non_credits_names(string name)
        => Assert.False(ChapterNames.LooksLikeEndCredits(name));
}

public class DensestClusterTests
{
    [Fact]
    public void Picks_the_tightest_run()
    {
        var xs = new List<double> { 0.10, 0.95, 0.96, 0.965, 0.97, 0.50 };
        xs.Sort();
        var cl = Consensus.DensestCluster(xs, 0.03);
        Assert.Equal(4, cl.Count);
        Assert.All(cl, v => Assert.InRange(v, 0.95, 0.97));
    }

    [Fact]
    public void Single_element_when_all_spread_out()
    {
        var xs = new List<double> { 0.1, 0.5, 0.9 };
        Assert.Single(Consensus.DensestCluster(xs, 0.03));
    }
}

public class LongestCommonRunTests
{
    [Fact]
    public void Finds_a_shared_run_at_an_offset()
    {
        // b == a shifted right by 3, with a matching 10-frame run in the middle
        var a = new uint[] { 1, 2, 3, 100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 9, 8 };
        var b = new uint[] { 7, 7, 7, 1, 2, 3, 100, 101, 102, 103, 104, 105, 106, 107, 108, 109 };
        var m = Fingerprint.LongestCommonRun(a, b, 0);
        Assert.True(m.Length >= 10);
    }
}

public class LocalizationTests
{
    private static void WithCulture(string name, System.Action body)
    {
        var prevUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
            body();
        }
        finally
        {
            CultureInfo.CurrentUICulture = prevUi;
        }
    }

    [Fact]
    public void Translates_a_known_string_for_spanish()
        => WithCulture("es", () => Assert.Equal("Procesar episodios", Localization.T("Process episodes")));

    [Fact]
    public void Regional_spanish_falls_back_to_neutral_table()
        => WithCulture("es-MX", () => Assert.Equal("Procesar episodios", Localization.T("Process episodes")));

    [Fact]
    public void Unknown_language_stays_english()
        => WithCulture("de", () => Assert.Equal("Process episodes", Localization.T("Process episodes")));

    [Fact]
    public void Unknown_key_is_returned_unchanged()
        => WithCulture("es", () => Assert.Equal("not a real label", Localization.T("not a real label")));

    [Fact]
    public void Format_helper_fills_placeholders_from_translated_string()
        => WithCulture("es", () => Assert.Equal("hace 5 min", Localization.TF("{0} min ago", 5)));

    [Fact]
    public void TFor_translates_for_an_explicit_locale_regardless_of_thread_culture()
        => WithCulture("en-US", () => Assert.Equal("Saltando créditos", Localization.TFor("es", "Skipping credits")));

    [Fact]
    public void TFor_regional_locale_falls_back_to_neutral()
        => WithCulture("en-US", () => Assert.Equal("Saltando créditos", Localization.TFor("es-ES", "Skipping credits")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("de")]
    [InlineData("not-a-locale")]
    public void TFor_unknown_or_missing_locale_stays_english(string locale)
        => Assert.Equal("Skipping credits", Localization.TFor(locale, "Skipping credits"));
}

public class LocalizedDescriptorTests
{
    private static readonly object Gate = new object();
    private static bool _registered;

    private static PropertyDescriptorCollection LocalisedProps()
    {
        lock (Gate)
        {
            if (!_registered)
            {
                // mirror what Plugin's constructor does
                TypeDescriptor.AddProvider(
                    new LocalizedTypeDescriptionProvider(TypeDescriptor.GetProvider(typeof(PluginOptions))),
                    typeof(PluginOptions));
                _registered = true;
            }
        }
        return TypeDescriptor.GetProperties(new PluginOptions());
    }

    [Fact]
    public void Descriptor_display_name_and_description_are_localised()
    {
        var prevUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es");
            var p = LocalisedProps()["ProcessEpisodes"];
            Assert.Equal("Procesar episodios", p.DisplayName);
            Assert.Equal("Analiza los episodios y marca dónde empiezan los créditos finales.", p.Description);

            // Emby reads the label off the attribute, not the descriptor
            var dn = p.Attributes.OfType<DisplayNameAttribute>().First();
            Assert.Equal("Procesar episodios", dn.DisplayName);
        }
        finally
        {
            CultureInfo.CurrentUICulture = prevUi;
        }
    }

    [Fact]
    public void Descriptor_stays_english_for_other_languages()
    {
        var prevUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr");
            var p = LocalisedProps()["ProcessEpisodes"];
            Assert.Equal("Process episodes", p.DisplayName);
        }
        finally
        {
            CultureInfo.CurrentUICulture = prevUi;
        }
    }
}

public class ConsensusTests
{
    [Fact]
    public void Known_tails_that_agree_are_reused()
        => Assert.Equal(62, Consensus.OfKnownTails(new[] { 61.0, 62, 63, 140 }).Value, 3);

    [Fact]
    public void Known_tails_need_three()
        => Assert.Null(Consensus.OfKnownTails(new[] { 60.0, 60 }));

    [Fact]
    public void Known_tails_without_majority_are_rejected()
        => Assert.Null(Consensus.OfKnownTails(new[] { 60.0, 61, 62, 100, 130, 160 }));

    [Fact]
    public void Plausible_credits_length()
    {
        Assert.True(Consensus.Plausible(90, 1400));
        Assert.False(Consensus.Plausible(5, 1400));
        Assert.False(Consensus.Plausible(500, 1400));
    }
}

public class FingerprintTests
{
    private static Fingerprint.Tail T(uint[] prints, double start) => new Fingerprint.Tail { Prints = prints, Start = start, Runtime = start + prints.Length, PerSecond = 1 };

    [Fact]
    public void Shared_theme_gives_each_episode_its_own_start()
    {
        var rnd = new System.Random(1);
        uint[] Noise(int n) { var a = new uint[n]; for (int i = 0; i < n; i++) a[i] = (uint)rnd.Next(); return a; }
        var theme = Noise(60);
        uint[] Ep(int before, int after) => Noise(before).Concat(theme).Concat(Noise(after)).ToArray();
        var starts = Fingerprint.Starts(new[] { T(Ep(100, 5), 1000), T(Ep(130, 5), 1000), T(Ep(80, 5), 1000) }, 20);
        Assert.Equal(1100, starts[0].Value, 3);
        Assert.Equal(1130, starts[1].Value, 3);
        Assert.Equal(1080, starts[2].Value, 3);
    }

    [Theory]
    [InlineData(2, true)]     // logos: the same until the end of the file
    [InlineData(40, false)]   // a theme with something different after it
    public void Tells_whether_the_shared_part_lasts_until_the_end(int after, bool expected)
    {
        var rnd = new System.Random(3);
        uint[] Noise(int n) { var a = new uint[n]; for (int i = 0; i < n; i++) a[i] = (uint)rnd.Next(); return a; }
        var theme = Noise(60);
        var eps = new[] { 100, 130, 80 }.Select(n => T(Noise(n).Concat(theme).Concat(Noise(after)).ToArray(), 1000)).ToArray();
        Fingerprint.Starts(eps, 20, out bool toTheEnd);
        Assert.Equal(expected, toTheEnd);
    }
}

public class BeforeClosingTests
{
    private static Dictionary<int, List<double>> Cuts(params double[][] tails) =>
        tails.Select((t, i) => (i, t)).ToDictionary(x => x.i, x => x.t.ToList());

    [Fact]
    public void Credits_start_at_the_cut_most_episodes_share()
    {
        // closing part 54 s; credits at ~177 s in 3 of 4, plus unrelated dark scenes
        var r = Detector.BeforeClosing(Cuts(new[] { 176.0, 230 }, new[] { 178.0 }, new[] { 181.0, 120 }, new[] { 90.0 }), 54, 4);
        Assert.Equal(new[] { 0, 1, 2 }, r.Keys.OrderBy(k => k));
        Assert.Equal(181, r[2], 3);
    }

    [Fact]
    public void Scattered_cuts_decide_nothing() =>
        Assert.Null(Detector.BeforeClosing(Cuts(new[] { 100.0 }, new[] { 150.0 }, new[] { 200.0 }, new[] { 250.0 }), 54, 4));

    [Fact]
    public void Cuts_inside_the_closing_part_or_too_far_back_do_not_count() =>
        Assert.Null(Detector.BeforeClosing(Cuts(new[] { 55.0, 400 }, new[] { 55.0, 400 }, new[] { 55.0, 400 }), 54, 3));
}

public class BlackFramesTests
{
    private static readonly Settings S = new Settings();

    [Fact]
    public void Parses_blackdetect_output_with_offset()
    {
        var b = BlackFrames.Parse("[blackdetect @ 0x1] black_start:10.5 black_end:14 black_duration:3.5\n", 100);
        Assert.Single(b);
        Assert.Equal(110.5, b[0].Start, 3);
        Assert.Equal(114, b[0].End, 3);
    }

    [Fact]
    public void Picks_longest_block_inside_window()
    {
        var at = BlackFrames.Pick(new[] { (900.0, 904.0), (950.0, 960.0), (700.0, 790.0) }, 1000, S);
        Assert.Equal(950, at.Value, 3);
    }

    [Fact]
    public void Ignores_short_or_early_blocks()
        => Assert.Null(BlackFrames.Pick(new[] { (500.0, 600.0), (900.0, 901.0) }, 1000, S));
}

public class EmbeddedChapterTests
{
    private static KeyValuePair<string, double> C(string n, double s) => new KeyValuePair<string, double>(n, s);

    [Fact]
    public void Takes_earliest_credits_chapter_near_the_end()
        => Assert.Equal(920, ChapterNames.EmbeddedCredits(new[] { C("Intro", 0), C("Credits", 920), C("Outro", 950) }, 1000).Value, 3);

    [Fact]
    public void Ignores_credits_chapter_in_the_middle()
        => Assert.Null(ChapterNames.EmbeddedCredits(new[] { C("Credits", 300) }, 1000));

    [Fact]
    public void Clamps_chapter_past_the_end()
        => Assert.Equal(985, ChapterNames.EmbeddedCredits(new[] { C("Credits", 1050) }, 1000).Value, 3);
}

public class DetectorTests
{
    // no ffmpeg needed: these paths never reach analysis
    private static readonly Detector D = new Detector("/nonexistent/ffmpeg", new Settings());

    [Fact]
    public void Embedded_chapters_win()
    {
        var v = new Video { Path = "x", Runtime = 1000, Embedded = 940 };
        var r = D.Series("s", new[] { v }, null, System.Threading.CancellationToken.None);
        Assert.Equal("chapter", r[v].How);
        Assert.Equal(940, r[v].Seconds, 3);
    }

    [Fact]
    public void Series_consensus_is_reused_without_analysis()
    {
        var v = new Video { Path = "x", Runtime = 2000 };
        var r = D.Series("s", new[] { v }, new[] { 100.0, 101, 99 }, System.Threading.CancellationToken.None);
        Assert.Equal("series", r[v].How);
        Assert.Equal(1900, r[v].Seconds, 0);
    }

    [Fact]
    public void Lone_episode_without_series_knowledge_is_left_alone()
    {
        var v = new Video { Path = "x", Runtime = 2000 };
        Assert.Empty(D.Series("s", new[] { v }, null, System.Threading.CancellationToken.None));
    }
}
