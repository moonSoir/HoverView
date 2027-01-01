using System;
using System.Windows.Media;
using Microsoft.Win32;

namespace PeekScope;

/// <summary>Светлая/тёмная тема окна предпросмотра (системная или принудительная).</summary>
public static class ThemeManager
{
    public static event Action? ThemeChanged;
    public static bool IsLight { get; private set; }

    public static SolidColorBrush BackgroundBrush { get; private set; } = Make(0x1E, 0x1E, 0x1E);
    public static SolidColorBrush PanelBrush { get; private set; } = Make(0x2D, 0x2D, 0x30);
    public static SolidColorBrush NavBrush { get; private set; } = Make(0x25, 0x25, 0x26);
    public static SolidColorBrush TextBrush { get; private set; } = Make(0xD4, 0xD4, 0xD4);
    public static SolidColorBrush HeadingBrush { get; private set; } = Make(0xE8, 0xE8, 0xE8);
    public static SolidColorBrush MutedBrush { get; private set; } = Make(0x90, 0x90, 0x90);
    public static SolidColorBrush InputBrush { get; private set; } = Make(0x2A, 0x2A, 0x2E);
    public static SolidColorBrush HoverBrush { get; private set; } = Make(0x2D, 0x2D, 0x35);
    public static SolidColorBrush BorderBrush { get; private set; } = Make(0x44, 0x44, 0x4A);
    public static SolidColorBrush CodeBgBrush { get; private set; } = Make(0x2A, 0x2A, 0x2E);
    public static SolidColorBrush CodeFgBrush { get; private set; } = Make(0xE6, 0xC0, 0x7A);
    public static SolidColorBrush InlineCodeBgBrush { get; private set; } = Make(0x33, 0x33, 0x38);
    public static SolidColorBrush LinkBrush { get; private set; } = Make(0x4F, 0x9C, 0xFF);
    public static SolidColorBrush InfoBackgroundBrush { get; private set; } = Make(0xAA, 0x00, 0x00, 0x00);
    public static SolidColorBrush InfoForegroundBrush { get; private set; } = Make(0xD3, 0xD3, 0xD3);

    public static bool SystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v != 0;
        }
        catch { }
        return false;
    }

    public static void Apply()
    {
        bool light;
        switch (SettingsManager.Current.Theme)
        {
            case AppTheme.Light: light = true; break;
            case AppTheme.Dark: light = false; break;
            default: light = SystemUsesLightTheme(); break;
        }
        IsLight = light;
        if (light)
        {
            BackgroundBrush = Make(0xF5, 0xF5, 0xF5);
            PanelBrush = Make(0xE8, 0xE8, 0xE8);
            NavBrush = Make(0xEC, 0xEC, 0xEC);
            TextBrush = Make(0x1E, 0x1E, 0x1E);
            HeadingBrush = Make(0x11, 0x11, 0x11);
            MutedBrush = Make(0x66, 0x66, 0x66);
            InputBrush = Make(0xFF, 0xFF, 0xFF);
            HoverBrush = Make(0xE0, 0xE0, 0xE0);
            BorderBrush = Make(0xC8, 0xC8, 0xC8);
            CodeBgBrush = Make(0xF0, 0xF0, 0xF0);
            CodeFgBrush = Make(0x9A, 0x4A, 0x00);
            InlineCodeBgBrush = Make(0xE4, 0xE4, 0xE4);
            LinkBrush = Make(0x00, 0x66, 0xCC);
            InfoBackgroundBrush = Make(0xCC, 0xF0, 0xF0, 0xF0);
            InfoForegroundBrush = Make(0x20, 0x20, 0x20);
        }
        else
        {
            BackgroundBrush = Make(0x1E, 0x1E, 0x1E);
            PanelBrush = Make(0x2D, 0x2D, 0x30);
            NavBrush = Make(0x25, 0x25, 0x26);
            TextBrush = Make(0xD4, 0xD4, 0xD4);
            HeadingBrush = Make(0xE8, 0xE8, 0xE8);
            MutedBrush = Make(0x90, 0x90, 0x90);
            InputBrush = Make(0x2A, 0x2A, 0x2E);
            HoverBrush = Make(0x2D, 0x2D, 0x35);
            BorderBrush = Make(0x44, 0x44, 0x4A);
            CodeBgBrush = Make(0x2A, 0x2A, 0x2E);
            CodeFgBrush = Make(0xE6, 0xC0, 0x7A);
            InlineCodeBgBrush = Make(0x33, 0x33, 0x38);
            LinkBrush = Make(0x4F, 0x9C, 0xFF);
            InfoBackgroundBrush = Make(0xAA, 0x00, 0x00, 0x00);
            InfoForegroundBrush = Make(0xD3, 0xD3, 0xD3);
        }
        ThemeChanged?.Invoke();
    }

    private static SolidColorBrush Make(byte r, byte g, byte b)
        => Make(0xFF, r, g, b);

    private static SolidColorBrush Make(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
