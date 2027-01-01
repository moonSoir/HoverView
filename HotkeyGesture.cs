using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace PeekScope;

/// <summary>
/// Сочетание клавиш для глобальной горячей клавиши (хранится строкой вида "Ctrl+Alt+P").
/// </summary>
public sealed class HotkeyGesture
{
    public const string DefaultString = "Ctrl+Alt+P";

    public ModifierKeys Modifiers { get; }
    public Key Key { get; }

    public HotkeyGesture(ModifierKeys modifiers, Key key)
    {
        Modifiers = modifiers;
        Key = key;
    }

    public bool IsValid =>
        (Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows)) != ModifierKeys.None &&
        Key != Key.None &&
        !IsModifierKey(Key);

    public uint Win32Modifiers
    {
        get
        {
            uint mods = 0;
            if ((Modifiers & ModifierKeys.Alt) != 0) mods |= 0x0001;     // MOD_ALT
            if ((Modifiers & ModifierKeys.Control) != 0) mods |= 0x0002; // MOD_CONTROL
            if ((Modifiers & ModifierKeys.Shift) != 0) mods |= 0x0004;   // MOD_SHIFT
            if ((Modifiers & ModifierKeys.Windows) != 0) mods |= 0x0008; // MOD_WIN
            return mods;
        }
    }

    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((Modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((Modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((Modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");
        parts.Add(FormatKey(Key));
        return string.Join("+", parts);
    }

    public static HotkeyGesture? FromKeyEvent(Key key, ModifierKeys modifiers)
    {
        if (key == Key.System) return null;
        var gesture = new HotkeyGesture(modifiers, key);
        return gesture.IsValid ? gesture : null;
    }

    public static bool TryParse(string? text, out HotkeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var mods = ModifierKeys.None;
        Key key = Key.None;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    mods |= ModifierKeys.Control;
                    continue;
                case "alt":
                    mods |= ModifierKeys.Alt;
                    continue;
                case "shift":
                    mods |= ModifierKeys.Shift;
                    continue;
                case "win":
                case "windows":
                    mods |= ModifierKeys.Windows;
                    continue;
            }

            if (key != Key.None) return false; // больше одной обычной клавиши
            if (!TryParseKey(part, out key)) return false;
        }

        var result = new HotkeyGesture(mods, key);
        if (!result.IsValid) return false;
        gesture = result;
        return true;
    }

    private static bool TryParseKey(string text, out Key key)
    {
        key = Key.None;
        if (text.Length == 1)
        {
            char c = char.ToUpperInvariant(text[0]);
            if (c >= 'A' && c <= 'Z' && Enum.TryParse(c.ToString(), out key)) return true;
            if (c >= '0' && c <= '9' && Enum.TryParse("D" + c, out key)) return true;
        }

        foreach (Key candidate in Enum.GetValues(typeof(Key)))
        {
            if (string.Equals(candidate.ToString(), text, StringComparison.OrdinalIgnoreCase) &&
                candidate != Key.None)
            {
                key = candidate;
                return true;
            }
        }
        return false;
    }

    private static string FormatKey(Key key)
    {
        if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key >= Key.A && key <= Key.Z) return key.ToString();
        return key.ToString();
    }

    private static bool IsModifierKey(Key key)
    {
        return key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;
    }
}
