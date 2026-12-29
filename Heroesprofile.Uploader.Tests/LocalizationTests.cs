using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Heroesprofile.Uploader.Common;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Heroesprofile.Uploader.Desktop.Localization;
using Newtonsoft.Json;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

/// <summary>Picking the language from what the computer uses, and the translation files that come with the app.</summary>
public class LanguageChoiceTests
{
    [Theory]
    [InlineData("de-DE", "de")]
    [InlineData("de_AT.UTF-8", "de")]
    [InlineData("fr-CA", "fr")]
    [InlineData("es-ES", "es")]
    [InlineData("es", "es")]
    [InlineData("es-MX", "es-MX")]
    [InlineData("es-419", "es-MX")]
    [InlineData("es_AR.UTF-8", "es-MX")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("pt_BR", "pt-BR")]
    [InlineData("zh-Hans-CN", "zh-CN")]
    [InlineData("zh_CN.UTF-8", "zh-CN")]
    [InlineData("zh-Hant-TW", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    [InlineData("ko-KR", "ko")]
    [InlineData("ja-JP", "en")]
    [InlineData("C", "en")]
    [InlineData("", "en")]
    public void The_computers_language_picks_the_closest_one_the_uploader_has(string system, string expected)
    {
        Assert.Equal(expected, Languages.Match(new[] { system }));
    }

    [Fact]
    public void The_first_language_the_uploader_has_wins_and_English_stops_the_search()
    {
        Assert.Equal("de", Languages.Match(new[] { "ja-JP", "de-DE", "fr-FR" }));
        Assert.Equal("en", Languages.Match(new[] { "ja-JP", "en-GB", "fr-FR" }));
    }

    public static TheoryData<string> Translated => new(Languages.Supported.Select(l => l.Code).Where(c => c != "en"));

    [Theory]
    [MemberData(nameof(Translated))]
    public void Every_text_the_uploader_shows_has_a_translation(string code)
    {
        // python tools/translate.py fills in whatever this lists
        var strings = Languages.Load(code);
        var missing = SourceText.All().Where(english => !strings.ContainsKey(english)).ToList();
        Assert.True(missing.Count == 0, $"{code}.json has no translation for:\n" + string.Join("\n", missing));
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void Translations_keep_every_placeholder(string code)
    {
        var broken = Languages.Load(code)
            .Where(e => !Placeholders(e.Key).SequenceEqual(Placeholders(e.Value)))
            .Select(e => $"{e.Key} -> {e.Value}")
            .ToList();
        Assert.True(broken.Count == 0, string.Join("\n", broken));
    }

    private static IEnumerable<string> Placeholders(string text) =>
        Regex.Matches(text, @"\{\d+\}").Select(m => m.Value).Order();
}

/// <summary>Changes the language shown, so it runs by itself.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class LanguageShownCollection
{
    public const string Name = "Language shown";
}

[Collection(LanguageShownCollection.Name)]
public class LanguageShownTests
{
    [Fact]
    public void Text_without_a_translation_shows_in_English()
    {
        try {
            Loc.Use("de", new Dictionary<string, string> { ["Settings"] = "Einstellungen" });

            Assert.Equal("Einstellungen", Loc.T("Settings"));
            Assert.Equal("Show log", Loc.T("Show log"));
        }
        finally {
            Loc.Use("en", null);
        }
    }

    [Fact]
    public void Values_go_into_the_translation_and_a_broken_one_falls_back_to_English()
    {
        try {
            Loc.Use("de", new Dictionary<string, string> {
                ["Found: {0}"] = "Gefunden: {0}",
                ["Connected to {0}."] = "Verbunden mit {1}.",
            });

            Assert.Equal("Gefunden: C:\\Replays", Loc.T("Found: {0}", "C:\\Replays"));
            Assert.Equal("Connected to zemill.", Loc.T("Connected to {0}.", "zemill"));
        }
        finally {
            Loc.Use("en", null);
        }
    }

    [Fact]
    public void Ranks_show_in_the_language_and_keep_their_division()
    {
        try {
            Languages.Apply("de");

            Assert.Equal("Diamant 4", OverlayViewModel.TierName("Diamond 4"));
            Assert.Equal("Meister", OverlayViewModel.TierName("Master"));
            Assert.Equal("", OverlayViewModel.TierName(null));
        }
        finally {
            Loc.Use("en", null);
        }
        Assert.Equal("Diamond 4", OverlayViewModel.TierName("Diamond 4"));
    }

    [Fact]
    public void A_set_language_wins_over_the_computers()
    {
        try {
            Languages.Apply("ko");
            Assert.Equal("ko", Loc.Language);

            Languages.Apply("nonsense");
            Assert.Equal(Languages.FromSystem(), Loc.Language);
        }
        finally {
            Loc.Use("en", null);
        }
    }
}

/// <summary>
/// The text the uploader shows, found in the code the way tools/translate.py finds it: T("...") and N("...") in the
/// C#, {gui:T '...'} in the layouts.
/// </summary>
internal static class SourceText
{
    private static readonly Regex CsCall = new(@"(?<![\w$@""])(?:Loc\.)?[TN]\(\s*""((?:[^""\\\n]|\\.)*)""");
    private static readonly Regex AxamlCall = new(@"\{gui:T\s+'((?:[^'\\]|\\.)*)'\}");
    private static readonly Regex XmlComment = new("<!--.*?-->", RegexOptions.Singleline);

    public static IReadOnlyCollection<string> All()
    {
        var root = RepositoryRoot();
        var found = new HashSet<string>();
        foreach (var project in new[] { "Heroesprofile.Uploader.Desktop", "Heroesprofile.Uploader.Common" }) {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, project), "*.*", SearchOption.AllDirectories)) {
                var relative = Path.GetRelativePath(Path.Combine(root, project), path).Split(Path.DirectorySeparatorChar);
                if (relative.Contains("bin") || relative.Contains("obj")) {
                    continue;
                }
                if (path.EndsWith(".cs")) {
                    var code = string.Join("\n", File.ReadLines(path).Where(l => !l.TrimStart().StartsWith("//")));
                    found.UnionWith(CsCall.Matches(code).Select(m => UnescapeCs(m.Groups[1].Value)));
                } else if (path.EndsWith(".axaml")) {
                    var xaml = XmlComment.Replace(File.ReadAllText(path), "");
                    found.UnionWith(AxamlCall.Matches(xaml).Select(m => WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1"))));
                }
            }
        }
        found.RemoveWhere(string.IsNullOrWhiteSpace);
        return found;
    }

    private static string UnescapeCs(string text) => Regex.Replace(text, @"\\(.)", m => m.Groups[1].Value switch {
        "n" => "\n",
        "t" => "\t",
        "r" => "\r",
        "0" => "\0",
        var c => c,
    });

    // Recorded by the build (the test project's RepositoryRoot metadata): this file's own path reads /_/... in CI's
    // deterministic builds, and the build output can be anywhere
    private static string RepositoryRoot()
    {
        var root = typeof(SourceText).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "RepositoryRoot")?.Value;
        if (root == null || !File.Exists(Path.Combine(root, "Heroesprofile.Uploader.slnx"))) {
            throw new DirectoryNotFoundException($"No repository at {root ?? "(not recorded)"}");
        }
        return root;
    }
}
