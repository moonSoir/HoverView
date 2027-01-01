using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PeekScope;

/// <summary>
/// Работа с настройками Проводника Windows, от которых зависит предпросмотр.
/// </summary>
public static class ExplorerSettings
{
    private const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    public static bool AreFileExtensionsShown()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AdvancedKey);
            var value = key?.GetValue("HideFileExt");
            if (value == null) return false;
            return Convert.ToInt32(value) == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool ShowFileExtensions()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AdvancedKey, writable: true);
            if (key == null) return false;

            key.SetValue("HideFileExt", 0, RegistryValueKind.DWord);
            NotifyExplorer();
            return true;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam,
        uint flags, uint timeout, out IntPtr result);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    private static void NotifyExplorer()
    {
        const uint WM_SETTINGCHANGE = 0x001A;
        const uint SMTO_ABORTIFHUNG = 0x0002;
        SendMessageTimeout(new IntPtr(0xffff), WM_SETTINGCHANGE, IntPtr.Zero, AdvancedKey,
            SMTO_ABORTIFHUNG, 1000, out _);

        // SHCNE_ASSOCCHANGED — заставляет Проводник перечитать настройки отображения.
        SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero);
    }
}
