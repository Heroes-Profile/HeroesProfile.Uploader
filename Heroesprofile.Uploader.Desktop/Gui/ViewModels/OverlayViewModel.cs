using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui.ViewModels
{
    /// <summary>
    /// The in-game overlay's panel (Gui/Views/OverlayPanel), as the Figma design (page App) lays it out: five stage
    /// tabs - Menu, Draft, Loading, In match, After - that follow the game, a status footer, and what the draft reader
    /// and the site (uploader/overlay/*) have for each stage. The same panel is shown docked beside the game or over
    /// it (OverlayHost).
    /// </summary>
    public partial class OverlayViewModel : ObservableObject
    {
        public enum Stage { Menu, Draft, Loading, InMatch, After }

        /// <summary>The footer dot: all's well (green), waiting on something (grey), something's wrong (yellow).</summary>
        public enum StatusTone { Good, Idle, Warning }

        /// <summary>A hero in a list: the site's short name (its portrait), its name, a line under it, and the figures on the right.</summary>
        public sealed record HeroRow(string Short, string Hero, string Sub, string Figure, string Note = null, double? WinRate = null)
        {
            /// <summary>The win rate bar's fill: 0 at 40%, full at 70%, as the design's bars read.</summary>
            public double Bar => WinRate is double rate ? System.Math.Clamp((rate - 40) / 30, 0, 1) : 0;

            public bool HasBar => WinRate != null;
            public bool Good => IsGood(WinRate);
            public bool Bad => IsBad(WinRate);
        }

        /// <summary>A chip's colour and icon: a plain reason, your own record, what a team has, lacks, or should watch for.</summary>
        public enum ChipKind { Plain, You, Good, Warning, Bad }

        public sealed record ChipView(string Text, ChipKind Kind = ChipKind.Plain)
        {
            public bool IsYou => Kind == ChipKind.You;
            public bool IsGood => Kind == ChipKind.Good;
            public bool IsWarning => Kind == ChipKind.Warning;
            public bool IsBad => Kind == ChipKind.Bad;
        }

        /// <summary>
        /// A suggested pick or ban. Value: its HP Draft Value, which the suggestions are ranked by (the best hero for the
        /// step is 100). Label: what that is, on the first row only.
        /// </summary>
        public sealed record SuggestionView(string Short, string Hero, string Role, int Value, string Label, IReadOnlyList<ChipView> Chips)
        {
            public bool HasLabel => !string.IsNullOrEmpty(Label);

            /// <summary>The one reason there's room for over the game.</summary>
            public string Reason => Chips.Count > 0 ? Chips[0].Text : Role;
        }

        /// <summary>A ban or pick on the draft board. Taken with no hero: no ban, or one that wasn't read.</summary>
        public sealed record DraftSlotView(string Hero, bool Yours, bool Taken, bool Picking = false)
        {
            private static readonly IBrush YourRing = new SolidColorBrush(Color.Parse("#008b8b"));
            private static readonly IBrush EnemyRing = new SolidColorBrush(Color.Parse("#e5461d"));

            public bool Empty => !Taken && !Picking;
            public IBrush Ring => Empty ? null : Yours ? YourRing : EnemyRing;
        }

        /// <summary>One side of the draft board: three bans and five picks.</summary>
        public sealed record DraftSideView(IReadOnlyList<DraftSlotView> Bans, IReadOnlyList<DraftSlotView> Picks);

        /// <summary>One player on the Loading and In match tabs.</summary>
        public sealed record PlayerRow(string Player, string Rank, string Mmr, double? WinRate, string Games, IReadOnlyList<string> TopHeroes, bool You)
        {
            /// <summary>The site's colour for the party they've been playing in lately; null when none.</summary>
            public string Party { get; init; }

            /// <summary>Recent games they and you played in one party.</summary>
            public int Together { get; init; }

            public bool HasParty => !string.IsNullOrEmpty(Party);
            public bool HasTogether => Together > 0;
            /// <summary>"D3", over the game.</summary>
            public string TinyRank => OverlayResult.TinyRank(Rank);
            public bool NoData => !HasData;
            public string TogetherText => Together == 1 ? T("1 game together") : string.Format(T("{0} games together"), Together);
            public bool HasData => WinRate != null;
            public string WinRateText => WinRate is double rate ? $"{rate:0.0}%" : "—";
            public bool Good => IsGood(WinRate);
            public bool Bad => IsBad(WinRate);
            public bool HasRank => !string.IsNullOrEmpty(Rank);
            public IBrush RankBrush => TierText(Rank);
            public string RankName => TierName(Rank);
            public string RankLine => string.IsNullOrEmpty(Mmr) ? "" : $" · {Mmr}";
        }

        /// <summary>A team's heading: yours or the enemy's; which is yours can be unknown (no player is you).</summary>
        public abstract class TeamHead
        {
            protected TeamHead(bool? ally, int number)
            {
                Ally = ally;
                Title = ally switch { true => T("Your team"), false => T("Enemy"), _ => string.Format(T("Team {0}"), number + 1) };
            }

            public bool? Ally { get; }
            public string Title { get; }
            public bool IsAlly => Ally == true;
            public bool IsEnemy => Ally == false;
            public bool IsUnknown => Ally == null;
        }

        /// <summary>One team on the Loading tab. Picks: the heroes the draft reader saw it pick.</summary>
        public sealed class TeamView : TeamHead
        {
            public TeamView(bool? ally, int number, string summary, IEnumerable<PlayerRow> players, IEnumerable<string> picks = null) : base(ally, number)
            {
                Summary = summary;
                Players = new List<PlayerRow>(players);
                Picks = new List<string>(picks ?? System.Array.Empty<string>());
            }

            public string Summary { get; }
            public List<PlayerRow> Players { get; }
            public List<string> Picks { get; }
            public bool HasPicks => Picks.Count > 0;
        }

        /// <summary>
        /// One player on the In match tab: their hero over their name and rank, with their games on that hero. Before the
        /// heroes are known (HeroKnown false) Title is the player, and the win rate their overall one.
        /// </summary>
        public sealed record MatchRow(string Short, string Title, string Player, string Rank, double? WinRate, int Games, bool You)
        {
            public bool HeroKnown { get; init; }

            /// <summary>As on the Loading tab: the site's colour for the party they've been playing in lately; null when none.</summary>
            public string Party { get; init; }

            public bool HasParty => !string.IsNullOrEmpty(Party);

            /// <summary>What stands out about them on this hero (the site decides): new to it, or it's their main. Null for the rest.</summary>
            public string Level { get; init; }

            public bool IsNew => Level == "new";
            public bool IsMain => Level == "main";
            public bool HasLevel => LevelText != null;
            public string LevelText => Level switch {
                "new" => T("New on hero"),
                "main" => T("Main"),
                _ => null,
            };

            public bool HeroUnknown => !HeroKnown;
            public bool Marked => You && HeroKnown;
            public bool HasWinRate => WinRate != null;
            public string WinRateText => $"{WinRate:0.0}%";
            public bool Good => IsGood(WinRate);
            public bool Bad => IsBad(WinRate);
            public string GamesText => Games == 1 ? T("1 game") : string.Format(T("{0:N0} games"), Games);
            public bool HasRank => !string.IsNullOrEmpty(Rank);
            public IBrush RankBrush => TierText(Rank);
            public string RankName => TierName(Rank);
            public string PlayerText => HeroKnown && HasRank && !string.IsNullOrEmpty(Player) ? $"{Player} · " : Player;

            /// <summary>Their games on the hero are being asked for.</summary>
            public bool StatsLoading { get; init; }

            /// <summary>The site didn't say (or wasn't asked), which isn't the same as them having no games on it.</summary>
            public bool StatsMissing { get; init; }

            public bool ShowGames => HeroKnown && !StatsLoading && !StatsMissing;
            public bool NoDataOnHero => ShowGames && !HasWinRate;
            public bool NoData => !HeroKnown && !HasWinRate;
            public bool ShowDash => NoData || StatsMissing;
        }

        /// <summary>One team on the In match tab.</summary>
        public sealed class MatchTeamView : TeamHead
        {
            public MatchTeamView(bool? ally, int number, IEnumerable<MatchRow> players) : base(ally, number)
            {
                Players = new List<MatchRow>(players);
            }

            public List<MatchRow> Players { get; }

            /// <summary>The heading over the game, where one team shows at a time.</summary>
            public string CompactTitle => IsEnemy && Players.Exists(p => p.HeroKnown) ? T("Enemy on their hero") : Title;
        }

        /// <summary>A talent in a build: the level it unlocks at, the site's icon file, and its tooltip.</summary>
        public sealed record TalentView(int Level, string Name, string Icon, string Cooldown, string Description)
        {
            public string LevelText => string.Format(T("(Level {0})"), Level);
            public bool HasCooldown => !string.IsNullOrWhiteSpace(Cooldown) && Cooldown.Trim() != "0";
            public string CooldownText => string.Format(T("Cooldown: {0}"), double.TryParse(Cooldown, out _) ? Cooldown.Trim() + "s" : Cooldown);
        }

        /// <summary>The build for your hero: its in-game code, how it does, and its seven talents.</summary>
        public sealed record BuildView(string Code, double WinRate, string Games, IReadOnlyList<TalentView> Talents)
        {
            public string WinRateText => $"{WinRate:0.0}%";
            public string GamesText => $"· {Games}";
            public string Record => $"{WinRateText} {GamesText}";
            public bool Good => IsGood(WinRate);
            public bool Bad => IsBad(WinRate);
        }

        /// <summary>You in the picked mode: rating and rank, all your games in it, and your last ten.</summary>
        public sealed record SummaryView
        {
            public string Mmr { get; init; }
            public string Place { get; init; } = "";
            public string Rank { get; init; } = "";
            public double? WinRate { get; init; }
            public string Games { get; init; } = "";
            public IReadOnlyList<FormView> Form { get; init; }
            public string Change { get; init; } = "";
            public string ChangeGames { get; init; } = "";
            public bool Gained { get; init; }
            public bool Lost { get; init; }

            public bool HasPlace => Place != "";
            public bool HasRank => Rank != "";
            public string RankName => TierName(Rank);
            public IBrush RankFill => TierPill(Rank).Fill;
            public IBrush RankText => TierPill(Rank).Text;
            public bool HasWinRate => WinRate != null;
            public string WinRateText => $"{WinRate:0.0}%";
            public bool Good => IsGood(WinRate);
            public bool Bad => IsBad(WinRate);
            public bool HasForm => Form.Count > 0;
            public string FormTitle => string.Format(T("Last {0}"), Form.Count);
            public bool HasChange => Change != "";
        }

        /// <summary>One of your last games: won or lost.</summary>
        public sealed record FormView(bool Won)
        {
            public bool Lost => !Won;
            public string Letter => Won ? T("W") : T("L");
        }

        /// <summary>One of your last matches on the Menu tab.</summary>
        public sealed record RecentMatchView
        {
            public int ReplayId { get; init; }
            public string Short { get; init; }
            public string Hero { get; init; }
            public string Where { get; init; }
            public string Change { get; init; }
            public bool Gained { get; init; }
            public bool Lost { get; init; }
            public string Result { get; init; }

            public bool HasChange => Change != "";
            public bool Even => !Gained && !Lost;
        }

        /// <summary>The MMR part of the result: the change and the way to the next rank, or why there's none (Note).</summary>
        public sealed record RatingView
        {
            public string Note { get; init; }
            public string Change { get; init; } = "";
            public bool Gained { get; init; }
            public bool Lost { get; init; }
            public string Mmr { get; init; } = "";
            public string Rank { get; init; } = "";
            public double? Progress { get; init; }
            public string ToNext { get; init; } = "";

            public bool Known => Note == null;
            public bool HasNote => Note != null;
            public string ChangeText => Known ? string.Format(T("{0} MMR"), Change) : "";
            public IBrush RankBrush => TierText(Rank);
            public string RankName => TierName(Rank);
            public IBrush ChangeBrush => Gained ? GreenText : Lost ? RedText : Brushes.White;
            public bool HasProgress => Progress != null;
            public double ProgressValue => Progress ?? 0;
        }

        /// <summary>
        /// One stat of yours in the match beside your usual for a game that long, the difference in percent. Typical: no
        /// further from it than your games normally are, so neither good nor bad.
        /// </summary>
        public sealed record UsualRow(string Label, string Match, string Usual, int Difference, bool LessIsBetter, bool Typical = false)
        {
            public bool HasDifference => Difference != 0;
            public string Figures => string.Format(T("{0} · avg {1}"), Match, Usual);
            public string Arrow => Difference > 0 ? "\u25b2" : Difference < 0 ? "\u25bc" : "";
            public string DifferenceText => HasDifference ? $"{System.Math.Abs(Difference)}%" : "\u2014";
            public bool Neutral => Typical || !HasDifference;
            public bool Good => !Neutral && Difference > 0 != LessIsBetter;
            public bool Bad => !Neutral && !Good;
        }

        public sealed record TotalRow(string Label, string Yours, string Theirs)
        {
            public string Figures => $"{Yours} / {Theirs}";
        }

        /// <summary>A chip under Standouts. Kind: mvp, damage, best or deaths, for its icon.</summary>
        public sealed record StandoutView(string Kind, string Text)
        {
            public bool IsMvp => Kind == "mvp";
            public bool IsDamage => Kind == "damage";
            public bool IsBest => Kind == "best";
            public bool IsDeaths => Kind == "deaths";
        }

        public sealed record ScoreRow(string Short, string Hero, int Kills, int Assists, int Deaths, bool You);

        public sealed class ScoreTeamView : TeamHead
        {
            public ScoreTeamView(bool? ally, int number, IEnumerable<ScoreRow> players) : base(ally, number)
            {
                Players = new List<ScoreRow>(players);
            }

            public List<ScoreRow> Players { get; }
        }

        /// <summary>The After tab's result.</summary>
        public sealed record ResultView
        {
            /// <summary>Null when none of the players is you.</summary>
            public bool? Won { get; init; }
            public int WinnerNumber { get; init; }
            public string Match { get; init; }
            public string Length { get; init; } = "";
            public RatingView Rating { get; init; }
            public string HeroTitle { get; init; }
            public IReadOnlyList<UsualRow> Usual { get; init; }
            public IReadOnlyList<TotalRow> Totals { get; init; }
            public bool YourTeamKnown { get; init; }
            public IReadOnlyList<TalentView> Talents { get; init; }
            public IReadOnlyList<StandoutView> Standouts { get; init; }
            public IReadOnlyList<ScoreTeamView> Scoreboard { get; init; }

            public string Title => Won switch { true => T("Victory"), false => T("Defeat"), _ => string.Format(T("Team {0} won"), WinnerNumber) };
            public bool IsVictory => Won == true;
            public bool IsDefeat => Won == false;
            public string UsualTitle => string.Format(T("You vs your usual · {0}"), HeroTitle);
            public string TalentsTitle => string.Format(T("Your talents · {0}"), HeroTitle);
            public string TotalsNote => YourTeamKnown ? T("Your team / enemy") : T("Team 1 / team 2");
            public bool HasUsual => Usual.Count > 0;

            /// <summary>Two stats over the game: the first and the last, hero damage and deaths.</summary>
            public IReadOnlyList<UsualRow> TwoUsual => Usual.Count < 3 ? Usual : new[] { Usual[0], Usual[Usual.Count - 1] };
            public IReadOnlyList<TotalRow> TwoTotals => Totals.Count < 3 ? Totals : new[] { Totals[0], Totals[2] };
            /// <summary>Signed out, or too few games on the hero to have a usual.</summary>
            public bool ShowsTotals => !HasUsual;
            public bool HasTalents => Talents.Count > 0;
            public bool HasStandouts => Standouts.Count > 0;
        }

        private static readonly IBrush GreenText = new SolidColorBrush(Color.Parse("#8cd9b8"));
        private static readonly IBrush RedText = new SolidColorBrush(Color.Parse("#e5461d"));

        // The design's colours: green from 52%, red under 48%, white between
        private static bool IsGood(double? rate) => rate >= 52;
        private static bool IsBad(double? rate) => rate < 48;

        // The design's tier text colours: the site's RankTierPill colours, lightened (Diamond #3668ad -> #7c9dca)
        private static readonly (string Tier, IBrush Brush)[] TierBrushes = {
            (N("Bronze"), new SolidColorBrush(Color.Parse("#b17f67"))),
            (N("Silver"), new SolidColorBrush(Color.Parse("#b3b7c8"))),
            (N("Gold"), new SolidColorBrush(Color.Parse("#e4c78d"))),
            (N("Platinum"), new SolidColorBrush(Color.Parse("#c48dcd"))),
            (N("Diamond"), new SolidColorBrush(Color.Parse("#7c9dca"))),
            (N("Master"), new SolidColorBrush(Color.Parse("#a48fdb"))),
        };

        // The site's rank pills (RankTierPill.vue)
        private static readonly (string Tier, IBrush Fill, IBrush Text)[] TierPills = System.Array.ConvertAll(new[] {
            ("Bronze", "#a3684c", "#fff5e9"), ("Silver", "#8a91ab", "#fcfbff"), ("Gold", "#d5a94f", "#fef9e9"),
            ("Platinum", "#ba79c4", "#fff2f7"), ("Diamond", "#3668ad", "#def5ff"), ("Master", "#7352c7", "#fff0ff"),
        }, p => (p.Item1, (IBrush)new SolidColorBrush(Color.Parse(p.Item2)), (IBrush)new SolidColorBrush(Color.Parse(p.Item3))));

        private static (IBrush Fill, IBrush Text) TierPill(string rank)
        {
            foreach (var (tier, fill, text) in TierPills) {
                if (rank?.Contains(tier) == true) {
                    return (fill, text);
                }
            }
            return (new SolidColorBrush(Color.Parse("#393e4d")), new SolidColorBrush(Color.Parse("#a1a9b5")));
        }

        /// <summary>"Diamond 4" in the uploader's language. The site sends ranks in English, which the colours go by.</summary>
        public static string TierName(string rank)
        {
            var parts = (rank ?? "").Split(' ', 2);
            return parts[0] == "" ? "" : parts.Length == 2 ? $"{T(parts[0])} {parts[1]}" : T(parts[0]);
        }

        public static IBrush TierText(string rank)
        {
            foreach (var (tier, brush) in TierBrushes) {
                if (rank?.Contains(tier) == true) {
                    return brush;
                }
            }
            return new SolidColorBrush(Color.Parse("#a1a9b5"));
        }

        // The stage the game is at, and the tab shown (the player can look back at another)
        [ObservableProperty]
        private Stage _currentStage = Stage.Menu;

        [ObservableProperty]
        private Stage _shownStage = Stage.Menu;

        public bool OnMenu => ShownStage == Stage.Menu;
        public bool OnDraft => ShownStage == Stage.Draft;
        public bool OnLoading => ShownStage == Stage.Loading;
        public bool OnInMatch => ShownStage == Stage.InMatch;
        public bool OnAfter => ShownStage == Stage.After;

        /// <summary>Loading and In match both show the ten players.</summary>
        public bool OnPlayers => OnLoading || OnInMatch;

        /// <summary>The title bar's chip: the play mode picked in the game's menu.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TitleChip))]
        private string _modeLabel = T("Storm League");

        /// <summary>The mode has a draft; without one (Quick Match, ARAM) the Draft tab is dimmed.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CompactNote), nameof(HasCompactNote))]
        private bool _hasDraft = true;

        /// <summary>Pinned: the panel stays where it is (its header doesn't drag it).</summary>
        [ObservableProperty]
        private bool _pinned;

        // Where it is: docked it's the full panel, over the game a small card for the stage, or just its pill

        /// <summary>What the overlay shows and how, shared with the main window's Settings.</summary>
        public OverlaySettings Settings { get; }

        [ObservableProperty]
        private bool _overGame;

        /// <summary>Over the game, hidden to its pill.</summary>
        [ObservableProperty]
        private bool _collapsed;

        /// <summary>The gear: the overlay's Settings in place of the tabs - over the game too, as the full panel.</summary>
        [ObservableProperty]
        private bool _settingsOpen;

        public bool ShowsPill => OverGame && Collapsed;
        public bool ShowsCompact => OverGame && !Collapsed && !SettingsOpen;
        public bool ShowsFull => !OverGame || (SettingsOpen && !Collapsed);
        public double CardOpacity => OverGame ? Settings.OpacityPercent / 100 : 1;

        /// <summary>What the game's window lets the overlay do: all of it, or nothing to read as it isn't up or is in exclusive fullscreen.</summary>
        public enum GameState { Ready, NotFound, Fullscreen }

        [ObservableProperty]
        private GameState _game = GameState.Ready;

        /// <summary>Heroes Profile keeps stats for the picked mode; for a Brawl or Versus A.I. it doesn't.</summary>
        [ObservableProperty]
        private bool _modeTracked = true;

        /// <summary>The picked mode is Versus A.I.: why there's nothing to show differs from a Brawl's.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(UntrackedText))]
        private bool _versusAi;

        /// <summary>The picked mode is Custom Games, which has its own reason too.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(UntrackedText))]
        private bool _customGame;

        // Scouting, the result and the rest come from the game's files, so without a screen to read those tabs still work
        private bool ReadsScreen => OnMenu || OnDraft;
        public bool SaysNotFound => ReadsScreen && Game == GameState.NotFound;
        public bool SaysFullscreen => ReadsScreen && Game == GameState.Fullscreen;
        public bool SaysUntracked => !ModeTracked && (OnPlayers || (OnMenu && Game == GameState.Ready));
        public bool HasNotice => SaysNotFound || SaysFullscreen || SaysUntracked;
        public string UntrackedTitle => string.Format(T("Not available in {0}"), MenuMode);
        public string UntrackedText => VersusAi
            ? T("Heroes Profile doesn't track games against the A.I., so there are no stats to show. Everything comes back in Quick Match, ARAM and Storm League.")
            : CustomGame ? T("Heroes Profile doesn't track custom games, so there are no stats to show. Everything comes back in Quick Match, ARAM and Storm League.")
            : T("Brawls change heroes and rules every week, so there are no stats to show. Everything comes back in Quick Match, ARAM and Storm League.");

        public bool ShowsSettings => SettingsOpen && !Minimized;
        public bool ShowsTabs => !SettingsOpen && !Minimized;
        public bool ShowsNotice => ShowsTabs && HasNotice;
        public bool ShowsBody => ShowsTabs && !HasNotice;

        /// <summary>The title bar's chip.</summary>
        public string TitleChip => SettingsOpen ? T("Settings") : SaysNotFound || SaysFullscreen ? T("Menu") : ModeLabel;

        public string FooterStatus => SaysNotFound ? T("Waiting for the game") : SaysFullscreen ? T("Game found · can't read screen") : Status;

        // The compact card: the stage, a line where it has nothing to show yet, and the hint under it
        public string StageName => ShownStage switch {
            Stage.Draft => T("Draft"),
            Stage.Loading => T("Loading"),
            Stage.InMatch => T("In match"),
            Stage.After => T("After"),
            _ => T("Menu"),
        };

        public string CompactNote => ShownStage switch {
            Stage.Menu => SaysUntracked ? UntrackedTitle : Status,
            Stage.Draft => !HasDraft ? T("No draft in this mode") : DraftStarted ? "" : T("Waiting for the first ban"),
            Stage.Loading or Stage.InMatch when SaysUntracked => UntrackedTitle,
            Stage.Loading => !Settings.ShowScouting ? T("Player scouting is turned off") : Teams.Count > 0 ? "" : Status,
            Stage.InMatch => MatchTeams.Count > 0 ? "" : Status,
            _ => HasResult ? "" : NoResultYet ? T("No match yet") : Status,
        };

        public bool HasCompactNote => CompactNote != "";

        /// <summary>Something's wrong, else what to expect at this stage.</summary>
        public string CompactHint => Tone == StatusTone.Warning && CompactNote != Status ? Status : ShownStage switch {
            Stage.Draft when DraftStarted => T("Updates 1–2 s after the game"),
            Stage.Loading when CompactTeamsShown => T("Heroes and map appear about 2 min into the match"),
            Stage.After when HasResult => "",
            _ => HotkeyHint,
        };

        public bool HasCompactHint => CompactHint != "";
        public bool CompactDraft => OnDraft && DraftStarted;
        public bool CompactTeamsShown => OnLoading && !SaysUntracked && Settings.ShowScouting && Teams.Count > 0;
        public bool CompactMatchShown => OnInMatch && !SaysUntracked && MatchTeams.Count > 0;
        public bool CompactBuildShown => ShowsBuild && HasBuild;
        public bool CompactResult => OnAfter && HasResult;

        /// <summary>The enemy on their heroes; both teams while it's unknown which one is yours.</summary>
        public IReadOnlyList<MatchTeamView> CompactMatchTeams =>
            MatchTeams.Where(t => CanSwapTeams && CompactYourTeam ? t.IsAlly : !t.IsAlly).ToList();

        /// <summary>The In match card has your team rather than the enemy; kept from match to match.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CompactMatchTeams))]
        private bool _compactYourTeam;

        /// <summary>Both sides are there and known; not telling which is yours, the card has the two of them.</summary>
        public bool CanSwapTeams => MatchTeams.Any(t => t.IsAlly) && MatchTeams.Any(t => t.IsEnemy);
        public bool ShowsTeamSwitch => CompactMatchShown && CanSwapTeams;

        private string HotkeyHint => Settings.ActiveHotkey == "" ? "" : string.Format(T("{0} hides or shows the overlay"), Settings.ActiveHotkey);
        public string PillText => Settings.ActiveHotkey == "" ? T("Hidden · click to show") : string.Format(T("Hidden · {0}"), Settings.ActiveHotkey);

        /// <summary>Collapsed to its title bar (the minimize button); the window shrinks with it.</summary>
        [ObservableProperty]
        private bool _minimized;

        /// <summary>Signed out, the "you" parts ask to sign in instead, and the footer offers it.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Account))]
        private bool _signedIn;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Account))]
        private string _battleTag;

        public string Account => SignedIn ? BattleTag ?? "" : "";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(FooterStatus), nameof(CompactNote), nameof(HasCompactNote), nameof(CompactHint), nameof(HasCompactHint))]
        private string _status = T("Waiting for a match");

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(StatusBrush), nameof(CompactHint), nameof(HasCompactHint))]
        private StatusTone _tone = StatusTone.Good;

        public IBrush StatusBrush => (SaysNotFound ? StatusTone.Idle : SaysFullscreen ? StatusTone.Warning : Tone) switch {
            StatusTone.Warning => new SolidColorBrush(Color.Parse("#e4b800")),
            StatusTone.Idle => new SolidColorBrush(Color.Parse("#a1a9b5")),
            _ => new SolidColorBrush(Color.Parse("#8cd9b8")),
        };

        // Menu: you in the picked mode, and the patch's heroes in it
        /// <summary>The mode the tab's figures are for, its name in the headings.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TopHeroesTitle), nameof(UntrackedTitle), nameof(CompactNote))]
        private string _menuMode = T("Storm League");

        /// <summary>The mode was read off the game's menu, not assumed.</summary>
        [ObservableProperty]
        private bool _selectedInGame;

        /// <summary>Signed in, your stats are being fetched: skeleton rows.</summary>
        [ObservableProperty]
        private bool _menuLoading;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasSummary))]
        private SummaryView _summary;

        /// <summary>Why there's nothing of yours to show: no games in the mode, no stats for it, or no answer.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasMenuEmpty))]
        private string _menuEmptyTitle = "";

        [ObservableProperty]
        private string _menuEmptyText = "";

        /// <summary>The patch in the meta card's heading: "2.55.17".</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(MetaTitle))]
        private string _patch = "";

        /// <summary>The picked view of the patch's heroes: win_rate, picked or banned, as the site's answer names them.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(MetaByWinRate), nameof(MetaByPicked), nameof(MetaByBanned))]
        private string _metaBy = "win_rate";

        /// <summary>The mode has bans, so there's a most banned.</summary>
        [ObservableProperty]
        private bool _metaHasBans;

        public string TopHeroesTitle => string.Format(T("Your best heroes in {0}"), MenuMode);
        public string MetaTitle => string.Format(T("Patch meta · {0}"), Patch);
        public bool HasSummary => Summary != null;
        public bool HasMenuEmpty => !string.IsNullOrEmpty(MenuEmptyTitle);
        public bool HasMeta => MetaHeroes.Count > 0;
        public bool HasRecentMatches => RecentMatches.Count > 0;
        public bool MetaByWinRate => MetaBy == "win_rate";
        public bool MetaByPicked => MetaBy == "picked";
        public bool MetaByBanned => MetaBy == "banned";

        // The widths of the skeleton rows' first lines
        public IReadOnlyList<double> SkeletonsShort { get; } = new double[] { 120, 157 };
        public IReadOnlyList<double> SkeletonsLong { get; } = new double[] { 120, 157, 134, 171 };

        // Draft
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(BestOnMapTitle))]
        private string _mapName = "";

        /// <summary>A draft is being read; until then the tab says what it's waiting for.</summary>
        [ObservableProperty]
        private bool _draftStarted;

        public bool WaitingForDraft => !DraftStarted;

        /// <summary>Beside the map: your record on it, or where the map came from.</summary>
        [ObservableProperty]
        private string _mapNote = "";

        /// <summary>The step's banner: "Your team picks 2 heroes", and how far in it is.</summary>
        [ObservableProperty]
        private string _stepTitle = "";

        [ObservableProperty]
        private string _stepCount = "";

        /// <summary>Every ban and pick is made: what's still free to pick no longer matters.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowsBestOnMap), nameof(ShowsSuggestions))]
        private bool _draftComplete;

        [ObservableProperty]
        private DraftSideView _yourDraft;

        [ObservableProperty]
        private DraftSideView _enemyDraft;

        /// <summary>Your team's next picks and bans; the card shows one of the two.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Suggestions), nameof(HasSuggestions), nameof(HasBothSuggestions), nameof(ShowsSuggestions))]
        private IReadOnlyList<SuggestionView> _pickSuggestions = System.Array.Empty<SuggestionView>();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Suggestions), nameof(HasSuggestions), nameof(HasBothSuggestions), nameof(ShowsSuggestions))]
        private IReadOnlyList<SuggestionView> _banSuggestions = System.Array.Empty<SuggestionView>();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Suggestions), nameof(HasSuggestions), nameof(ShowsSuggestions), nameof(SuggestionsTitle))]
        private bool _showBans;

        private bool? _banStep;
        // What the step or the player asked for; ShowBans differs only while that's empty
        private bool _wantsBans;

        public IReadOnlyList<SuggestionView> Suggestions => ShowBans ? BanSuggestions : PickSuggestions;
        public bool HasSuggestions => Suggestions.Count > 0;
        public bool ShowsSuggestions => DraftStarted && !DraftComplete && HasSuggestions && Settings.ShowSuggestions;
        public bool HasBothSuggestions => PickSuggestions.Count > 0 && BanSuggestions.Count > 0;
        public string SuggestionsTitle => ShowBans ? T("Suggested bans") : T("Suggested picks");

        /// <summary>
        /// A step's suggestions. The card turns to bans when bans start and to picks when picks do; between those it stays on
        /// what the player chose, as long as there's anything in it.
        /// </summary>
        public void SetSuggestions(IReadOnlyList<SuggestionView> picks, IReadOnlyList<SuggestionView> bans, bool banStep)
        {
            PickSuggestions = picks;
            BanSuggestions = bans;
            TurnSuggestions(banStep);
        }

        /// <summary>Turns the card with the step's banner, without waiting for the step's own suggestions.</summary>
        public void TurnSuggestions(bool banStep)
        {
            if (_banStep != banStep) {
                _wantsBans = banStep;
            }
            _banStep = banStep;
            ShowBans = _wantsBans;
            if (!HasSuggestions && (PickSuggestions.Count > 0 || BanSuggestions.Count > 0)) {
                ShowBans = !ShowBans;
            }
        }

        public void ClearDraft()
        {
            DraftStarted = DraftComplete = false;
            YourDraft = EnemyDraft = null;
            SetSuggestions(System.Array.Empty<SuggestionView>(), System.Array.Empty<SuggestionView>(), false);
            _banStep = null;
            Composition.Clear();
            BestOnMap.Clear();
        }

        public bool HasComposition => Composition.Count > 0;
        public bool HasBestOnMap => BestOnMap.Count > 0;
        public bool ShowsBestOnMap => DraftStarted && !DraftComplete && HasBestOnMap && Settings.ShowSuggestions;
        public string BestOnMapTitle => string.Format(T("Best on {0}"), MapName);

        // Loading and In match
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(NoPlayersYet), nameof(FetchingRows))]
        private bool _fetchingPlayers;

        /// <summary>The match's first save is read: who plays which hero, on which map.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowsBuild), nameof(ShowsHeroesNote), nameof(CompactBuildShown))]
        private bool _heroesKnown;

        /// <summary>"Heroes and map are added about 2 min into the match": players are up, their heroes not yet.</summary>
        public bool ShowsHeroesNote => !HeroesKnown && MatchTeams.Count > 0;

        // In match the players stay, on their heroes: the setting is the loading screen's
        private bool PlayersOff => OnLoading && !Settings.ShowScouting;
        public bool ShowsTeams => OnLoading && Settings.ShowScouting;
        public bool ShowsScoutingOff => PlayersOff;

        private bool HasShownPlayers => OnInMatch ? MatchTeams.Count > 0 : Teams.Count > 0;
        public bool FetchingRows => OnPlayers && !PlayersOff && FetchingPlayers && !HasShownPlayers;
        public bool NoPlayersYet => OnPlayers && !PlayersOff && !FetchingPlayers && !HasShownPlayers;

        /// <summary>The skeleton rows' name widths while the players are fetched, as the design draws them.</summary>
        public static IReadOnlyList<double> SkeletonRows { get; } = new double[] { 120, 157, 134, 171, 148 };

        /// <summary>The build card shows from when the heroes are known.</summary>
        public bool ShowsBuild => OnInMatch && HeroesKnown && Settings.ShowBuilds;

        [ObservableProperty]
        private string _buildTitle = T("Build for your hero");

        /// <summary>Over the game: "Abathur build".</summary>
        [ObservableProperty]
        private string _shortBuildTitle = "";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasBuild), nameof(CompactBuildShown))]
        private BuildView _build;

        public bool HasBuild => Build != null;

        /// <summary>Said instead of a build: sign in, being fetched, or none for this hero here.</summary>
        [ObservableProperty]
        private string _buildNote = "";

        /// <summary>The code was just copied: the copy icon is a tick for a moment.</summary>
        [ObservableProperty]
        private bool _codeCopied;

        /// <summary>"Ctrl+Shift+O to hide": where there's a hotkey (Windows).</summary>
        public string HideHint => Settings.ActiveHotkey == "" ? "" : string.Format(T("{0} to hide"), Settings.ActiveHotkey);

        // After
        /// <summary>The match is over and its replay isn't read yet: the After tab's "Game over" card.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(NoResultYet), nameof(CompactNote), nameof(HasCompactNote))]
        private bool _waitingForResult;

        /// <summary>The match is over but its replay never came, or couldn't be read.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(NoResultYet), nameof(CompactNote), nameof(HasCompactNote))]
        private bool _resultMissing;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasResult), nameof(NoResultYet), nameof(CompactNote), nameof(HasCompactNote), nameof(CompactHint), nameof(HasCompactHint), nameof(CompactResult))]
        private ResultView _result;

        public bool HasResult => Result != null;
        public bool NoResultYet => !HasResult && !WaitingForResult && !ResultMissing;

        /// <summary>The Draft tab: what your team has and lacks, and the map's best heroes still free.</summary>
        public ObservableCollection<ChipView> Composition { get; } = new ObservableCollection<ChipView>();
        public ObservableCollection<HeroRow> BestOnMap { get; } = new ObservableCollection<HeroRow>();

        public ObservableCollection<TeamView> Teams { get; } = new ObservableCollection<TeamView>();
        public ObservableCollection<MatchTeamView> MatchTeams { get; } = new ObservableCollection<MatchTeamView>();

        /// <summary>Signed in: your most played heroes in the picked mode, shown on the Menu tab.</summary>
        public ObservableCollection<HeroRow> YourTopHeroes { get; } = new ObservableCollection<HeroRow>();

        public bool HasTopHeroes => YourTopHeroes.Count > 0;

        /// <summary>The Menu tab: your last matches in the mode, and the patch's heroes in the picked view.</summary>
        public ObservableCollection<RecentMatchView> RecentMatches { get; } = new ObservableCollection<RecentMatchView>();
        public ObservableCollection<HeroRow> MetaHeroes { get; } = new ObservableCollection<HeroRow>();

        public OverlayViewModel() : this(new OverlaySettings(new AppConfig(), null))
        {
        }

        public OverlayViewModel(OverlaySettings settings)
        {
            Settings = settings;
            // Rarely changed, and most of what's shown goes by them
            Settings.PropertyChanged += Settings_Changed;
            Composition.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasComposition));
            BestOnMap.CollectionChanged += (_, _) => {
                OnPropertyChanged(nameof(HasBestOnMap));
                OnPropertyChanged(nameof(ShowsBestOnMap));
            };
            Teams.CollectionChanged += (_, _) => PlayersChanged();
            MatchTeams.CollectionChanged += (_, _) => PlayersChanged();
            RecentMatches.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRecentMatches));
            MetaHeroes.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMeta));
            YourTopHeroes.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTopHeroes));
        }

        private void Settings_Changed(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(OverlaySettings.OpacityPercent)) {
                OnPropertyChanged(nameof(CardOpacity));
            } else {
                OnPropertyChanged("");
            }
        }

        /// <summary>What most of the panel goes by: when one of these changes, everything is looked at again.</summary>
        private static readonly HashSet<string> Everywhere = new HashSet<string> {
            nameof(ShownStage), nameof(OverGame), nameof(Collapsed), nameof(SettingsOpen), nameof(Minimized), nameof(Game), nameof(ModeTracked), nameof(DraftStarted),
        };

        protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.PropertyName != null && Everywhere.Contains(e.PropertyName)) {
                OnPropertyChanged("");
            }
        }

        /// <summary>Done with: the settings outlive the overlay.</summary>
        public void Detach() => Settings.PropertyChanged -= Settings_Changed;

        private void PlayersChanged()
        {
            OnPropertyChanged(nameof(CompactNote));
            OnPropertyChanged(nameof(HasCompactNote));
            OnPropertyChanged(nameof(CompactHint));
            OnPropertyChanged(nameof(HasCompactHint));
            OnPropertyChanged(nameof(CompactTeamsShown));
            OnPropertyChanged(nameof(CompactMatchShown));
            OnPropertyChanged(nameof(CompactMatchTeams));
            OnPropertyChanged(nameof(ShowsTeamSwitch));
            OnPropertyChanged(nameof(ShowsHeroesNote));
            OnPropertyChanged(nameof(NoPlayersYet));
            OnPropertyChanged(nameof(FetchingRows));
        }

        /// <summary>Asked to hide by the player (the close button); the host hides the window.</summary>
        public event System.EventHandler HideRequested;

        /// <summary>The compact card's eye: hidden to its pill. And the pill's click: back.</summary>
        public event System.EventHandler CollapseRequested;
        public event System.EventHandler ExpandRequested;

        /// <summary>Open your match history on Heroes Profile.</summary>
        public event System.EventHandler OpenHistoryRequested;

        /// <summary>Another view of the patch's heroes was picked.</summary>
        public event System.EventHandler MetaByChanged;

        /// <summary>Open the match shown on Heroes Profile.</summary>
        public event System.EventHandler OpenMatchRequested;

        /// <summary>The pin was switched; the host keeps it in the settings.</summary>
        public event System.EventHandler PinnedChanged;

        // A new stage shows its tab
        partial void OnCurrentStageChanged(Stage value)
        {
            SettingsOpen = false;
            ShownStage = value;
        }

        // Without tabs over the game, it's always at the game's own stage
        partial void OnOverGameChanged(bool value)
        {
            if (value) {
                ShownStage = CurrentStage;
                Minimized = false;
            }
        }

        partial void OnCollapsedChanged(bool value)
        {
            if (value) {
                SettingsOpen = false;
            }
        }

        partial void OnMetaByChanged(string value) => MetaByChanged?.Invoke(this, System.EventArgs.Empty);

        partial void OnPinnedChanged(bool value) => PinnedChanged?.Invoke(this, System.EventArgs.Empty);

        [RelayCommand]
        private void ShowStage(Stage stage) => ShownStage = stage;

        [RelayCommand]
        private void Hide() => HideRequested?.Invoke(this, System.EventArgs.Empty);

        [RelayCommand]
        private void ToggleMinimized() => Minimized = !Minimized;

        [RelayCommand]
        private void TogglePinned() => Pinned = !Pinned;

        [RelayCommand]
        private void ToggleSettings()
        {
            SettingsOpen = !ShowsSettings;
            Minimized = false;
        }

        [RelayCommand]
        private void Collapse() => CollapseRequested?.Invoke(this, System.EventArgs.Empty);

        [RelayCommand]
        private void Expand() => ExpandRequested?.Invoke(this, System.EventArgs.Empty);

        [RelayCommand]
        private void OpenHistory() => OpenHistoryRequested?.Invoke(this, System.EventArgs.Empty);

        [RelayCommand]
        private void PickMeta(string by) => MetaBy = by;

        [RelayCommand]
        private void PickSuggestionKind(string kind) => ShowBans = _wantsBans = kind == "ban";

        [RelayCommand]
        private void PickCompactTeam(string team) => CompactYourTeam = team == "yours";

        [RelayCommand]
        private void OpenMatch() => OpenMatchRequested?.Invoke(this, System.EventArgs.Empty);
    }
}
