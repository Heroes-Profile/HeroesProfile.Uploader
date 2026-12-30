using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heroesprofile.Uploader.Common;
using Heroesprofile.Uploader.Desktop.Localization;
using System;
using System.Linq;
using System.Threading.Tasks;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui.ViewModels
{
    /// <summary>
    /// The in-game overlay's options, one set for both places they're changed: the overlay's own Settings (its gear) and
    /// the main window's. A change is saved as it's made, and shows in the other place too. Turning the overlay on is the
    /// main window's alone, as it asks about capturing the game first.
    /// </summary>
    public partial class OverlaySettings : ObservableObject
    {
        private readonly Action _save;

        public AppConfig Config { get; }

        // The main window's: the sign-in, and asking to restart for a new language
        internal Func<Task> SignInWith { get; set; }
        internal Func<Task> SignOutWith { get; set; }
        internal Func<string, Task> PickLanguageWith { get; set; }

        /// <summary>Makes these the overlay's keys (null: none for now); false when another program has them. Null before there's a window for it.</summary>
        internal Func<HotkeyCombo?, bool> UseHotkey { get; set; }

        public OverlaySettings(AppConfig config, Action save)
        {
            Config = config;
            _save = save ?? (() => { });
            _overGame = string.Equals(config.OverlayStyle, "Over", StringComparison.OrdinalIgnoreCase);
            _scale = config.OverlayScale;
            _hideInMatch = config.HideOverlayInMatch;
            _opacityPercent = Math.Clamp(Math.Round(config.OverlayOpacity * 100), MinOpacity, 100);
            _showSuggestions = config.OverlayShowSuggestions;
            _showScouting = config.OverlayShowScouting;
            _showBuilds = config.OverlayShowBuilds;
            _hotkey = HotkeyCombo.Parse(config.OverlayHotkey).ToString();
            _signedInAs = config.OverlayToken == null ? null : config.OverlayBattleTag;
        }

        /// <summary>"Compact": over the game (clicks pass through around it), rather than "Expanded", docked beside it.</summary>
        [ObservableProperty]
        private bool _overGame;

        partial void OnOverGameChanged(bool value)
        {
            Config.OverlayStyle = value ? "Over" : "Docked";
            _save();
        }

        [RelayCommand]
        private void PickPosition(string position) => OverGame = position == "over";

        /// <summary>The size everything on it is laid out and drawn at (one of <see cref="AppConfig.UiScales"/>).</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SelectedSize), nameof(IsScale05), nameof(IsScale075), nameof(IsScale1), nameof(IsScale15), nameof(IsScale2))]
        private double _scale;

        partial void OnScaleChanged(double value)
        {
            Config.OverlayScale = value;
            _save();
        }

        public bool IsScale05 => Scale == 0.5;
        public bool IsScale075 => Scale == 0.75;
        public bool IsScale1 => Scale == 1;
        public bool IsScale15 => Scale == 1.5;
        public bool IsScale2 => Scale == 2;

        [RelayCommand]
        private void PickSize(string size) => Scale = double.Parse(size, System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The same sizes, for the main window's list.</summary>
        public SettingsWindowViewModel.SizeChoice[] Sizes { get; } = SettingsWindowViewModel.SizeChoices();

        public SettingsWindowViewModel.SizeChoice SelectedSize
        {
            get => Array.Find(Sizes, z => z.Scale == Scale);
            set {
                if (value != null) {
                    Scale = value.Scale;
                }
            }
        }

        [ObservableProperty]
        private bool _hideInMatch;

        partial void OnHideInMatchChanged(bool value)
        {
            Config.HideOverlayInMatch = value;
            _save();
        }

        // Fainter than this the overlay couldn't be found again
        public double MinOpacity => 20;

        /// <summary>Over the game, in percent.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(OpacityText))]
        private double _opacityPercent;

        public string OpacityText => $"{OpacityPercent:0}%";

        partial void OnOpacityPercentChanged(double value)
        {
            Config.OverlayOpacity = Math.Round(value) / 100;
            _save();
        }

        [ObservableProperty]
        private bool _showSuggestions;

        partial void OnShowSuggestionsChanged(bool value)
        {
            Config.OverlayShowSuggestions = value;
            _save();
        }

        [ObservableProperty]
        private bool _showScouting;

        partial void OnShowScoutingChanged(bool value)
        {
            Config.OverlayShowScouting = value;
            _save();
        }

        [ObservableProperty]
        private bool _showBuilds;

        partial void OnShowBuildsChanged(bool value)
        {
            Config.OverlayShowBuilds = value;
            _save();
        }

        // The hotkey: Windows only. Pressing the button takes the next keys

        public bool SupportsHotkey { get; } = OperatingSystem.IsWindows();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HotkeyText), nameof(ActiveHotkey))]
        private string _hotkey;

        /// <summary>Another program has the keys, so they don't do anything here.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ActiveHotkey))]
        private bool _hotkeyTaken;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HotkeyText))]
        private bool _pickingHotkey;

        /// <summary>Why the keys aren't what was pressed, or don't work.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasHotkeyNote))]
        private string _hotkeyNote = "";

        public bool HasHotkeyNote => HotkeyNote != "";
        public string HotkeyText => PickingHotkey ? T("Press the keys...") : Hotkey;

        /// <summary>The keys that show and hide it, for the hints; empty where there are none.</summary>
        public string ActiveHotkey => SupportsHotkey && !HotkeyTaken ? Hotkey : "";

        /// <summary>Registers the saved keys, once there's a window to do it with.</summary>
        internal void StartHotkey(Func<HotkeyCombo?, bool> use)
        {
            UseHotkey = use;
            Restore();
        }

        internal void BeginHotkey()
        {
            HotkeyNote = "";
            PickingHotkey = true;
            // Else pressing today's keys would hide the overlay
            UseHotkey?.Invoke(null);
        }

        internal void CancelHotkey()
        {
            if (PickingHotkey) {
                PickingHotkey = false;
                Restore();
            }
        }

        internal void PickHotkey(HotkeyCombo keys)
        {
            PickingHotkey = false;
            if (UseHotkey?.Invoke(keys) == false) {
                Restore();
                HotkeyNote = Taken(keys.ToString());
                return;
            }
            HotkeyTaken = false;
            Hotkey = Config.OverlayHotkey = keys.ToString();
            _save();
        }

        private void Restore()
        {
            HotkeyTaken = UseHotkey?.Invoke(HotkeyCombo.Parse(Hotkey)) == false;
            HotkeyNote = HotkeyTaken ? Taken(Hotkey) : "";
        }

        private static string Taken(string keys) => string.Format(T("{0} is used by another program."), keys);

        // Account

        /// <summary>The Battle.net account the overlay's "you" parts are for; null signed out.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsSignedIn), nameof(SignedInText))]
        private string _signedInAs;

        public bool IsSignedIn => SignedInAs != null;

        public string SignedInText => SignedInAs == null ? "" : string.Format(T("Signed in as {0}"), SignedInAs);

        [ObservableProperty]
        private bool _signingIn;

        [RelayCommand]
        private async Task SignIn()
        {
            if (SigningIn || SignInWith == null) {
                return;
            }
            SigningIn = true;
            try {
                await SignInWith();
            }
            finally {
                SigningIn = false;
            }
        }

        [RelayCommand]
        private Task SignOut() => SignOutWith?.Invoke() ?? Task.CompletedTask;

        /// <summary>The language the uploader is in, by its own name.</summary>
        public string LanguageName => Languages.Supported.Where(l => l.Code == Loc.Language).Select(l => l.Name).FirstOrDefault() ?? Loc.Language;
    }
}
