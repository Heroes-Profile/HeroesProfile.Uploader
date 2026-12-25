using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui.ViewModels
{
    /// <summary>
    /// The in-game overlay's panel (Gui/Views/OverlayPanel): the game's stage picks the tabs - the draft's Main and
    /// Drafter, then Scouting from the loading screen on, then the match result. The same panel is shown docked beside
    /// the game or over it (OverlayHost); what fills it comes from the draft reader and the site (uploader/overlay/*).
    /// </summary>
    public partial class OverlayViewModel : ObservableObject
    {
        public enum Stage { Draft, Scouting, PostMatch }

        public enum Tab { Main, Drafter, Scouting, PostMatch }

        /// <summary>One hero in a list: its name, and the figure shown beside it (HP Draft Value, win rate...).</summary>
        public sealed record HeroRow(string Hero, string Figure, string Detail = null);

        /// <summary>One player on the scouting tab.</summary>
        public sealed record PlayerRow(string Player, string Hero, string Rank, string Form, bool Ally);

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(InDraft), nameof(InScouting), nameof(InPostMatch))]
        private Stage _currentStage = Stage.Draft;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(OnMain), nameof(OnDrafter), nameof(OnScouting), nameof(OnPostMatch))]
        private Tab _currentTab = Tab.Main;

        public bool InDraft => CurrentStage == Stage.Draft;
        public bool InScouting => CurrentStage != Stage.Draft;
        public bool InPostMatch => CurrentStage == Stage.PostMatch;

        public bool OnMain => CurrentTab == Tab.Main;
        public bool OnDrafter => CurrentTab == Tab.Drafter;
        public bool OnScouting => CurrentTab == Tab.Scouting;
        public bool OnPostMatch => CurrentTab == Tab.PostMatch;

        /// <summary>The step: "Your team · Pick 2", or why there's nothing yet.</summary>
        [ObservableProperty]
        private string _stepLabel = T("Waiting for the draft...");

        /// <summary>What the reader has seen: the map and the draft so far, for the player to check.</summary>
        [ObservableProperty]
        private string _readSoFar = "";

        /// <summary>Signed out, the "you" parts ask to sign in instead.</summary>
        [ObservableProperty]
        private bool _signedIn;

        [ObservableProperty]
        private string _status = "";

        /// <summary>Collapsed to its header bar (the header's minimize button); the window shrinks with it.</summary>
        [ObservableProperty]
        private bool _minimized;

        /// <summary>Before a game: what's coming in the play mode picked in the menu.</summary>
        [ObservableProperty]
        private string _idleTitle = T("Waiting for the draft...");

        [ObservableProperty]
        private string _idleText = T("When a draft starts, the best bans and picks for each step show here. Scouting follows at the loading screen, and the match result once the replay is uploaded.");

        /// <summary>The heading over your top heroes: which mode they're for.</summary>
        [ObservableProperty]
        private string _topHeroesTitle = T("Your top heroes");

        /// <summary>The picked mode has no stats on Heroes Profile (Brawl): said instead of a list.</summary>
        [ObservableProperty]
        private string _topHeroesNote = "";

        /// <summary>No suggestions yet: the Draft tab shows what's coming and your top heroes instead.</summary>
        public bool WaitingForDraft => TopSuggestions.Count == 0;

        public ObservableCollection<HeroRow> TopSuggestions { get; } = new ObservableCollection<HeroRow>();
        public ObservableCollection<HeroRow> AllSuggestions { get; } = new ObservableCollection<HeroRow>();
        public ObservableCollection<HeroRow> YourHeroes { get; } = new ObservableCollection<HeroRow>();
        public ObservableCollection<HeroRow> TalentBuilds { get; } = new ObservableCollection<HeroRow>();
        public ObservableCollection<PlayerRow> Players { get; } = new ObservableCollection<PlayerRow>();
        public ObservableCollection<HeroRow> Result { get; } = new ObservableCollection<HeroRow>();

        /// <summary>Signed in: your most played Storm League heroes, shown before the draft.</summary>
        public ObservableCollection<HeroRow> YourTopHeroes { get; } = new ObservableCollection<HeroRow>();

        public OverlayViewModel()
        {
            TopSuggestions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(WaitingForDraft));
        }

        /// <summary>Asked to hide by the player (the panel's close button); the host hides the window.</summary>
        public event System.EventHandler HideRequested;

        partial void OnCurrentStageChanged(Stage value)
        {
            CurrentTab = value switch {
                Stage.Draft => Tab.Main,
                Stage.Scouting => Tab.Scouting,
                _ => Tab.PostMatch,
            };
        }

        [RelayCommand]
        private void ShowTab(Tab tab) => CurrentTab = tab;

        [RelayCommand]
        private void Hide() => HideRequested?.Invoke(this, System.EventArgs.Empty);

        [RelayCommand]
        private void ToggleMinimized() => Minimized = !Minimized;
    }
}
