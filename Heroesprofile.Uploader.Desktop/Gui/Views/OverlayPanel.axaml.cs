using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Heroesprofile.Uploader.Desktop.Localization;
using NLog;
using System;
using System.Linq;
using System.Threading.Tasks;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui.Views
{
    public partial class OverlayPanel : UserControl
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        public OverlayPanel()
        {
            InitializeComponent();
        }

        /// <summary>The header, for the window's dragging: its window (docked) or the panel in it (over the game).</summary>
        public Control HeaderControl => Header;

        /// <summary>No taller than this (a big size on a small screen): what doesn't fit scrolls.</summary>
        public void LimitHeight(double height) => Root.MaxHeight = height;

        // The site's languages and the computer's, as the main window's button has them
        private void Language_Click(object sender, RoutedEventArgs e)
        {
            if ((DataContext as OverlayViewModel)?.Settings is not OverlaySettings settings) {
                return;
            }
            var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            var picked = settings.Config.Language ?? "";
            foreach (var (code, name) in Languages.Supported.Select(l => (l.Code, l.Name)).Prepend(("", T("System language")))) {
                var item = new MenuItem {
                    Header = name,
                    ToggleType = MenuItemToggleType.Radio,
                    GroupName = "overlay-language",
                    IsChecked = string.Equals(code, picked, StringComparison.OrdinalIgnoreCase),
                };
                item.Click += async (_, _) => await (settings.PickLanguageWith?.Invoke(code) ?? Task.CompletedTask);
                flyout.Items.Add(item);
            }
            flyout.ShowAt((Control)sender);
        }

        // The build's code to the clipboard; the icon is a tick for two seconds
        private async void CopyCode_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not OverlayViewModel vm || vm.Build?.Code is not string code || TopLevel.GetTopLevel(this)?.Clipboard is not IClipboard clipboard) {
                return;
            }
            try {
                await clipboard.SetTextAsync(code);
                vm.CodeCopied = true;
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) {
                _log.Debug($"Overlay: couldn't copy the build's code: {ex.Message}");
            }
            vm.CodeCopied = false;
        }
    }
}
