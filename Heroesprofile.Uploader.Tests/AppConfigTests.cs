using Heroesprofile.Uploader.Desktop;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

[Collection(StoredTwitchKey.Collection)]
public class AppConfigTests
{
    [Fact]
    public void Reads_the_Linux_apps_old_Prefix_setting_as_ReplayPath()
    {
        var config = AppConfig.FromJson("""{ "Prefix": "/home/me/Games/battlenet", "PreMatchPage": true }""");

        Assert.Equal("/home/me/Games/battlenet", config.ReplayPath);
        Assert.True(config.PreMatchPage);
    }

    [Theory]
    [InlineData("""{ "Prefix": "/old", "ReplayPath": "/new" }""")]
    [InlineData("""{ "ReplayPath": "/new", "Prefix": "/old" }""")]
    public void An_explicit_ReplayPath_wins_over_the_old_Prefix(string json)
    {
        Assert.Equal("/new", AppConfig.FromJson(json).ReplayPath);
    }

    [Fact]
    public void Saves_ReplayPath_and_never_writes_Prefix_back()
    {
        var json = AppConfig.FromJson("""{ "Prefix": "/home/me/prefix" }""").ToJson();

        Assert.Contains("\"ReplayPath\": \"/home/me/prefix\"", json);
        Assert.DoesNotContain("\"Prefix\"", json);
    }

    [Fact]
    public void A_save_that_fails_keeps_the_previous_settings()
    {
        var dir = Directory.CreateTempSubdirectory("hp-config-");
        try {
            var path = Path.Combine(dir.FullName, "config.json");
            new AppConfig { WebhookUrl = "https://example.com/first" }.SaveTo(path);

            // Stands in for a full disk or a crash: the new settings can't be written.
            Directory.CreateDirectory(path + ".tmp");
            Assert.ThrowsAny<Exception>(() => new AppConfig { WebhookUrl = "https://example.com/second" }.SaveTo(path));

            Assert.Equal("https://example.com/first", AppConfig.FromJson(File.ReadAllText(path)).WebhookUrl);
        }
        finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Saving_replaces_the_settings_and_leaves_nothing_else_behind()
    {
        var dir = Directory.CreateTempSubdirectory("hp-config-");
        try {
            var path = Path.Combine(dir.FullName, "config.json");
            File.WriteAllText(path, "{}"); // 0644 on Linux and macOS, as early versions made it
            // Left by a save that was cut short.
            File.WriteAllText(path + ".tmp", "{ \"WebhookUrl\": \"https://exam");

            new AppConfig { WebhookUrl = "https://example.com/hook" }.SaveTo(path);

            Assert.Equal("https://example.com/hook", AppConfig.FromJson(File.ReadAllText(path)).WebhookUrl);
            Assert.Equal(path, Assert.Single(Directory.GetFiles(dir.FullName)));
            if (!OperatingSystem.IsWindows()) {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }
        }
        finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Saving_through_a_link_keeps_the_link()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making links needs extra rights on Windows");
        var dir = Directory.CreateTempSubdirectory("hp-config-");
        try {
            var target = Path.Combine(dir.FullName, "dotfiles.json");
            var path = Path.Combine(dir.FullName, "config.json");
            File.WriteAllText(target, "{}");
            File.CreateSymbolicLink(path, target);

            new AppConfig { WebhookUrl = "https://example.com/hook" }.SaveTo(path);

            Assert.NotNull(new FileInfo(path).LinkTarget);
            Assert.Equal("https://example.com/hook", AppConfig.FromJson(File.ReadAllText(target)).WebhookUrl);
        }
        finally {
            dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("https://github.com/Heroes-Profile/HeroesProfile.Uploader", "Heroes-Profile/HeroesProfile.Uploader")] // how the WPF app stored it
    [InlineData("https://github.com/someone/fork/", "someone/fork")]
    [InlineData("github.com/someone/fork.git", "someone/fork")]
    [InlineData("someone/fork", "someone/fork")]
    [InlineData("", AppConfig.DefaultUpdateRepository)]
    [InlineData("not a repository", AppConfig.DefaultUpdateRepository)]
    public void Update_repository_is_always_owner_slash_repo(string stored, string expected)
    {
        Assert.Equal(expected, AppConfig.FromJson($$"""{ "UpdateRepository": "{{stored}}" }""").UpdateRepository);
    }
}
