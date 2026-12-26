using Heroesprofile.Uploader.Desktop.Platform;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

public sealed class WinePrefixTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("hp-wineprefix-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Make(params string[] segments)
    {
        var path = Path.Combine(new[] { _root }.Concat(segments).ToArray());
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void Finds_accounts_under_a_plain_prefix()
    {
        var accounts = Make("drive_c", "users", "steamuser", "Documents", "Heroes of the Storm", "Accounts");
        Assert.Equal(accounts, WinePrefix.FindAccounts(_root));
    }

    [Fact]
    public void Finds_accounts_under_a_proton_compatdata_folder()
    {
        var accounts = Make("pfx", "drive_c", "users", "steamuser", "Documents", "Heroes of the Storm", "Accounts");
        Assert.Equal(accounts, WinePrefix.FindAccounts(_root));
    }

    [Fact]
    public void Accepts_the_accounts_folder_itself()
    {
        var accounts = Make("Accounts");
        Assert.Equal(accounts, WinePrefix.FindAccounts(accounts));
    }

    [Fact]
    public void Finds_the_prefix_temp_folder()
    {
        var temp = Make("drive_c", "users", "steamuser", "AppData", "Local", "Temp");
        Assert.Equal(temp, WinePrefix.FindTemp(_root));
    }

    [Fact]
    public void Finds_the_prefix_temp_folder_from_the_accounts_folder_inside_it()
    {
        // Picking the Accounts folder instead of the prefix must still find the battle lobby, or the
        // pre-match page and Twitch extension silently never fire.
        var accounts = Make("pfx", "drive_c", "users", "steamuser", "Documents", "Heroes of the Storm", "Accounts");
        var temp = Make("pfx", "drive_c", "users", "steamuser", "AppData", "Local", "Temp");

        Assert.Equal(temp, WinePrefix.FindTemp(accounts));
    }

    [Fact]
    public void Uses_TEMP_from_user_reg()
    {
        // Older prefixes set TEMP to C:\users\<user>\Temp and leave AppData\Local\Temp empty (#123)
        Make("drive_c", "users", "kuba", "AppData", "Local", "Temp");
        var temp = Make("drive_c", "users", "kuba", "Temp");
        File.WriteAllText(Path.Combine(_root, "user.reg"),
            "WINE REGISTRY Version 2\n\n[Environment] 1700000000\n#time=1da0000000000000\n" +
            "\"TEMP\"=\"C:\\\\users\\\\kuba\\\\Temp\"\n\"TMP\"=\"C:\\\\users\\\\kuba\\\\Temp\"\n");

        Assert.Equal(temp, WinePrefix.FindTemp(_root));
    }

    [Fact]
    public void Expands_USERPROFILE_in_TEMP_from_user_reg()
    {
        var accounts = Make("pfx", "drive_c", "users", "steamuser", "Documents", "Heroes of the Storm", "Accounts");
        var temp = Make("pfx", "drive_c", "users", "steamuser", "Local Temp");
        File.WriteAllText(Path.Combine(_root, "pfx", "user.reg"),
            "[Software\\\\Wine] 1700000000\n\"TEMP\"=\"C:\\\\wrong\"\n\n" +
            "[Environment] 1700000000\n\"TEMP\"=str(2):\"%USERPROFILE%\\\\Local Temp\"\n");

        Assert.Equal(temp, WinePrefix.FindTemp(accounts));
    }

    [Fact]
    public void Falls_back_to_AppData_when_TEMP_from_user_reg_is_missing_or_elsewhere()
    {
        var temp = Make("drive_c", "users", "steamuser", "AppData", "Local", "Temp");
        File.WriteAllText(Path.Combine(_root, "user.reg"),
            "[Environment] 1700000000\n\"TEMP\"=\"D:\\\\Temp\"\n");

        Assert.Equal(temp, WinePrefix.FindTemp(_root));
    }

    [Fact]
    public void Returns_null_when_nothing_matches()
    {
        Make("drive_c", "users", "steamuser", "Documents");
        Assert.Null(WinePrefix.FindAccounts(_root));
        Assert.Null(WinePrefix.FindTemp(_root));
        Assert.Null(WinePrefix.FindAccounts(Path.Combine(_root, "missing")));
    }
}
