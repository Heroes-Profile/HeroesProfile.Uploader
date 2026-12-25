using Heroesprofile.Uploader.Common;
using Heroesprofile.Uploader.Desktop;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

public class ManagerSetupTests
{
    [Fact]
    public void The_Twitch_extension_follows_the_settings()
    {
        // `run` used to leave it off whatever config.json said.
        var on = ManagerSetup.Create(new AppConfig { TwitchExtension = true, TwitchUploaderKey = "test-key" });
        Assert.True(on.Twitch.Enabled);
        Assert.Equal("test-key", on.Twitch.Key);

        Assert.False(ManagerSetup.Create(new AppConfig()).Twitch.Enabled);
    }
}
