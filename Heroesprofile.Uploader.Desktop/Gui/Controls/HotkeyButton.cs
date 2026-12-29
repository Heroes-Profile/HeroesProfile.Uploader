using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using System;

namespace Heroesprofile.Uploader.Desktop.Gui.Controls
{
    /// <summary>
    /// The overlay's hotkey in Settings, its DataContext the <see cref="OverlaySettings"/>: pressed, it takes the next
    /// keys; Esc or clicking elsewhere leaves them as they were.
    /// </summary>
    public class HotkeyButton : Button
    {
        protected override Type StyleKeyOverride => typeof(Button);

        private OverlaySettings Settings => DataContext as OverlaySettings;

        protected override void OnClick()
        {
            base.OnClick();
            // Over the game the overlay's window never takes focus by a click, and without it there are no keys to read
            (TopLevel.GetTopLevel(this) as Window)?.Activate();
            Focus();
            Settings?.BeginHotkey();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Settings?.PickingHotkey != true) {
                base.OnKeyDown(e);
                return;
            }
            e.Handled = true;
            if (e.Key == Key.Escape) {
                Settings.CancelHotkey();
            } else if (HotkeyCombo.From(e.KeyModifiers, e.Key) is HotkeyCombo keys) {
                Settings.PickHotkey(keys);
            }
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (Settings?.PickingHotkey == true) {
                e.Handled = true;
                return;
            }
            base.OnKeyUp(e);
        }

        protected override void OnLostFocus(FocusChangedEventArgs e)
        {
            base.OnLostFocus(e);
            Settings?.CancelHotkey();
        }

        protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
        {
            Settings?.CancelHotkey();
            base.OnDetachedFromVisualTree(e);
        }
    }
}
