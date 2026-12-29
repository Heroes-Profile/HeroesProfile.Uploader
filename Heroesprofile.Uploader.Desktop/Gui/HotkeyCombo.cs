using Avalonia.Input;
using System;
using System.Collections.Generic;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// The overlay's show/hide keys, kept in the settings as text ("Ctrl+Shift+O"): a letter, digit or F key with at
    /// least Ctrl or Alt, so it never takes a key the game or a chat uses on its own.
    /// </summary>
    internal readonly record struct HotkeyCombo(KeyModifiers Modifiers, Key Key)
    {
        public static readonly HotkeyCombo Default = new HotkeyCombo(KeyModifiers.Control | KeyModifiers.Shift, Key.O);

        /// <summary>The keys as pressed; null when they can't be a hotkey (yet: only Ctrl is down, say).</summary>
        public static HotkeyCombo? From(KeyModifiers modifiers, Key key)
        {
            modifiers &= KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt;
            var usable = key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.F1 and <= Key.F12;
            return usable && (modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0 ? new HotkeyCombo(modifiers, key) : null;
        }

        /// <summary>The setting's text; the default for one that isn't a hotkey.</summary>
        public static HotkeyCombo Parse(string text)
        {
            var modifiers = KeyModifiers.None;
            var key = Key.None;
            foreach (var part in (text ?? "").Split('+', StringSplitOptions.TrimEntries)) {
                if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) {
                    modifiers |= KeyModifiers.Control;
                } else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)) {
                    modifiers |= KeyModifiers.Alt;
                } else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase)) {
                    modifiers |= KeyModifiers.Shift;
                } else if (key != Key.None || !Enum.TryParse(part.Length == 1 && char.IsAsciiDigit(part[0]) ? "D" + part : part, true, out key)) {
                    return Default;
                }
            }
            return From(modifiers, key) ?? Default;
        }

        public override string ToString()
        {
            var parts = new List<string>();
            if (Modifiers.HasFlag(KeyModifiers.Control)) {
                parts.Add("Ctrl");
            }
            if (Modifiers.HasFlag(KeyModifiers.Alt)) {
                parts.Add("Alt");
            }
            if (Modifiers.HasFlag(KeyModifiers.Shift)) {
                parts.Add("Shift");
            }
            parts.Add(Key is >= Key.D0 and <= Key.D9 ? $"{Key - Key.D0}" : Key.ToString());
            return string.Join("+", parts);
        }

        /// <summary>For RegisterHotKey: MOD_ALT 1, MOD_CONTROL 2, MOD_SHIFT 4, and the virtual key.</summary>
        public uint WindowsModifiers => (Modifiers.HasFlag(KeyModifiers.Alt) ? 1u : 0) | (Modifiers.HasFlag(KeyModifiers.Control) ? 2u : 0) | (Modifiers.HasFlag(KeyModifiers.Shift) ? 4u : 0);

        public uint WindowsKey => Key switch {
            >= Key.A and <= Key.Z => (uint)(0x41 + (Key - Key.A)),
            >= Key.D0 and <= Key.D9 => (uint)(0x30 + (Key - Key.D0)),
            _ => (uint)(0x70 + (Key - Key.F1)),
        };
    }
}
