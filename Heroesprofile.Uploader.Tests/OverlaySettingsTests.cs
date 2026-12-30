using Avalonia.Input;
using Heroesprofile.Uploader.Desktop;
using Heroesprofile.Uploader.Desktop.Gui;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

/// <summary>The overlay's options, one set behind its own Settings and the main window's.</summary>
public class OverlaySettingsTests
{
    [Theory]
    [InlineData("Ctrl+Shift+O", "Ctrl+Shift+O", 6u, 0x4Fu)]
    [InlineData("ctrl+alt+7", "Ctrl+Alt+7", 3u, 0x37u)]
    [InlineData("Alt+F10", "Alt+F10", 1u, 0x79u)]
    // Not a hotkey: the default
    [InlineData("O", "Ctrl+Shift+O", 6u, 0x4Fu)]
    [InlineData("Shift+O", "Ctrl+Shift+O", 6u, 0x4Fu)]
    [InlineData("Ctrl+A+B", "Ctrl+Shift+O", 6u, 0x4Fu)]
    [InlineData("Ctrl+", "Ctrl+Shift+O", 6u, 0x4Fu)]
    [InlineData(null, "Ctrl+Shift+O", 6u, 0x4Fu)]
    public void Hotkeys_are_kept_as_text(string? text, string expected, uint modifiers, uint key)
    {
        var keys = HotkeyCombo.Parse(text);
        Assert.Equal((expected, modifiers, key), (keys.ToString(), keys.WindowsModifiers, keys.WindowsKey));
    }

    [Fact]
    public void Only_whole_combinations_are_hotkeys()
    {
        Assert.Null(HotkeyCombo.From(KeyModifiers.Control, Key.LeftCtrl));
        Assert.Null(HotkeyCombo.From(KeyModifiers.None, Key.F5));
        Assert.Equal("Ctrl+H", HotkeyCombo.From(KeyModifiers.Control, Key.H).ToString());
    }

    [Fact]
    public void Changes_go_to_the_config_and_are_saved()
    {
        var config = new AppConfig();
        var saves = 0;
        var settings = new OverlaySettings(config, () => saves++);
        Assert.Equal((90, true, true, true, false), (settings.OpacityPercent, settings.ShowSuggestions, settings.ShowScouting, settings.ShowBuilds, settings.OverGame));

        settings.PickPositionCommand.Execute("over");
        settings.OpacityPercent = 64.6;
        settings.ShowBuilds = false;
        settings.HideInMatch = true;

        Assert.Equal(("Over", 0.65, false, true, 4), (config.OverlayStyle, config.OverlayOpacity, config.OverlayShowBuilds, config.HideOverlayInMatch, saves));
    }

    [Fact]
    public void Keys_another_program_has_are_not_taken_over()
    {
        var config = new AppConfig();
        var used = new List<string?>();
        var settings = new OverlaySettings(config, null);
        settings.StartHotkey(keys => {
            used.Add(keys?.ToString());
            return keys?.Key != Key.P;
        });

        settings.BeginHotkey();
        settings.PickHotkey(new HotkeyCombo(KeyModifiers.Control, Key.P));
        Assert.Equal(("Ctrl+Shift+O", "Ctrl+Shift+O", true, false), (settings.Hotkey, config.OverlayHotkey, settings.HasHotkeyNote, settings.HotkeyTaken));

        settings.BeginHotkey();
        settings.PickHotkey(new HotkeyCombo(KeyModifiers.Control, Key.H));
        Assert.Equal(("Ctrl+H", "Ctrl+H", false), (settings.Hotkey, config.OverlayHotkey, settings.HasHotkeyNote));
        // Off while picking, back to the old ones when the new ones are taken
        Assert.Equal(new[] { "Ctrl+Shift+O", null, "Ctrl+P", "Ctrl+Shift+O", null, "Ctrl+H" }, used);
    }

    [Fact]
    public void What_is_turned_off_does_not_show()
    {
        var settings = new OverlaySettings(new AppConfig(), null);
        var panel = new OverlayViewModel(settings) { CurrentStage = OverlayViewModel.Stage.InMatch, HeroesKnown = true };
        Assert.True(panel.ShowsBuild);
        settings.ShowBuilds = false;
        Assert.False(panel.ShowsBuild);

        panel.CurrentStage = OverlayViewModel.Stage.Loading;
        Assert.True(panel.ShowsTeams);
        settings.ShowScouting = false;
        Assert.Equal((false, true, false), (panel.ShowsTeams, panel.ShowsScoutingOff, panel.NoPlayersYet));
    }

    [Fact]
    public void Over_the_game_shows_a_card_the_pill_or_the_settings()
    {
        var panel = new OverlayViewModel();
        Assert.True(panel.ShowsFull);
        panel.OverGame = true;
        Assert.Equal((false, true, false), (panel.ShowsFull, panel.ShowsCompact, panel.ShowsPill));
        panel.ToggleSettingsCommand.Execute(null);
        Assert.Equal((true, false, false), (panel.ShowsFull, panel.ShowsCompact, panel.ShowsPill));
        panel.Collapsed = true;
        Assert.Equal((false, false, true), (panel.ShowsFull, panel.ShowsCompact, panel.ShowsPill));
    }

    [Fact]
    public void Without_a_screen_to_read_only_the_tabs_from_files_work()
    {
        var panel = new OverlayViewModel { Game = OverlayViewModel.GameState.Fullscreen };
        Assert.True(panel.ShowsNotice);
        panel.CurrentStage = OverlayViewModel.Stage.Loading;
        Assert.Equal((false, true), (panel.ShowsNotice, panel.ShowsBody));
    }

    [Fact]
    public void Versus_AI_stands_in_for_one_mode_at_a_time()
    {
        var main = (MainWindowViewModel)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MainWindowViewModel));
        var config = new AppConfig { AllowPreReleases = true, OverlayTestDraft = true };
        typeof(MainWindowViewModel).GetField("<Config>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(main, config);
        var settings = new SettingsWindowViewModel(main);
        Assert.True(config.OverlayTesting);

        settings.OverlayTestQuickMatch = true;
        Assert.Equal((false, true), (config.OverlayTestDraft, config.OverlayTestQuickMatch));
        settings.OverlayTestDraft = true;
        Assert.Equal((true, false), (config.OverlayTestDraft, config.OverlayTestQuickMatch));
        Assert.DoesNotContain("\"OverlayTesting\"", config.ToJson());
    }

    [Fact]
    public void A_mode_without_stats_shows_no_players()
    {
        var panel = new OverlayViewModel { CurrentStage = OverlayViewModel.Stage.InMatch, VersusAi = true, ModeTracked = false, MenuMode = "Versus A.I." };
        panel.MatchTeams.Add(new OverlayViewModel.MatchTeamView(true, 0, Array.Empty<OverlayViewModel.MatchRow>()));

        Assert.True(panel.SaysUntracked && panel.ShowsNotice && !panel.ShowsBody && !panel.CompactMatchShown);
        Assert.Equal(panel.UntrackedTitle, panel.CompactNote);
        // Game over has nothing to do with stats
        panel.CurrentStage = OverlayViewModel.Stage.After;
        Assert.False(panel.HasNotice);
        panel.CurrentStage = OverlayViewModel.Stage.InMatch;
        panel.ModeTracked = true;
        Assert.True(panel.ShowsBody && panel.CompactMatchShown);
    }

    [Fact]
    public void The_compact_card_swaps_between_the_enemy_and_your_team()
    {
        static OverlayViewModel.MatchTeamView Team(bool? ally, int number) => new(ally, number, Array.Empty<OverlayViewModel.MatchRow>());
        var panel = new OverlayViewModel { CurrentStage = OverlayViewModel.Stage.InMatch, ModeTracked = true };
        panel.MatchTeams.Add(Team(true, 0));
        panel.MatchTeams.Add(Team(false, 1));

        Assert.True(panel.ShowsTeamSwitch);
        Assert.True(Assert.Single(panel.CompactMatchTeams).IsEnemy);
        panel.PickCompactTeamCommand.Execute("yours");
        Assert.True(Assert.Single(panel.CompactMatchTeams).IsAlly);

        // Not known which is yours: both, whatever was picked, and nothing to swap
        panel.MatchTeams.Clear();
        panel.MatchTeams.Add(Team(null, 0));
        panel.MatchTeams.Add(Team(null, 1));
        Assert.False(panel.ShowsTeamSwitch);
        Assert.Equal(2, panel.CompactMatchTeams.Count);
    }

    [Fact]
    public void Settings_open_from_the_compact_card_and_close_back_to_it()
    {
        var panel = new OverlayViewModel { OverGame = true };

        Assert.True(panel.ShowsCompact && !panel.ShowsFull);
        panel.ToggleSettingsCommand.Execute(null);
        Assert.True(panel.ShowsFull && panel.ShowsSettings && !panel.ShowsCompact);
        panel.ToggleSettingsCommand.Execute(null);
        Assert.True(panel.ShowsCompact && !panel.ShowsFull);
    }

    [Fact]
    public void Each_mode_without_stats_says_why()
    {
        var panel = new OverlayViewModel { ModeTracked = false };
        var brawl = panel.UntrackedText;
        panel.CustomGame = true;
        var custom = panel.UntrackedText;
        panel.CustomGame = false;
        panel.VersusAi = true;

        Assert.Equal(3, new[] { brawl, custom, panel.UntrackedText }.Distinct().Count());
        Assert.Contains("custom games", custom);
    }

    [Theory]
    // A talent's column is about 45 wide: only where that's over 96 pixels on the screen is the icon held back
    [InlineData(1, 1.5, 64)]
    [InlineData(2, 1, 48)]
    [InlineData(2, 1.5, 32)]
    public void Talent_icons_stop_growing_at_96_pixels(double zoom, double display, double widest) =>
        Assert.Equal(widest, Heroesprofile.Uploader.Desktop.Gui.Controls.SiteImage.Widest(zoom, display), 3);

    [Fact]
    public void Its_size_is_one_of_the_uploaders_and_saved()
    {
        var config = new AppConfig();
        var saves = 0;
        var settings = new OverlaySettings(config, () => saves++);
        Assert.True(settings.IsScale1);

        settings.PickSizeCommand.Execute("0.75");
        Assert.Equal((0.75, "0.75x", 1), (config.OverlayScale, settings.SelectedSize.Label, saves));

        settings.SelectedSize = settings.Sizes[^1];
        Assert.Equal((2, true, 1), (config.OverlayScale, settings.IsScale2, config.UiScale));

        config.OverlayScale = 7;
        Assert.Equal(1, config.OverlayScale);
    }
}
