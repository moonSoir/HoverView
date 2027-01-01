using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MessageBox = System.Windows.MessageBox;

namespace PeekScope.UI;

public partial class SettingsWindow : Window
{
    /// <summary>
    /// True, если после сохранения нужно открыть окно настроек заново (например, из-за смены языка).
    /// </summary>
    public bool ReopenRequested { get; private set; }

    public SettingsWindow()
    {
        InitializeComponent();
        LoadSettingsToUI();

        ChkAutoSizeToContent.Checked += (s, e) => ChkUseMinimalFrame.IsChecked = false;
        ChkUseMinimalFrame.Checked += (s, e) => ChkAutoSizeToContent.IsChecked = false;

        ChkPauseOnFullScreenApp.Checked += (s, e) => FullScreenModePanel.IsEnabled = true;
        ChkPauseOnFullScreenApp.Unchecked += (s, e) => FullScreenModePanel.IsEnabled = false;

        SldAudioVolume.ValueChanged += (s, e) =>
        {
            LblAudioVolume.Text = $"{(int)SldAudioVolume.Value}%";
        };

        SldVideoVolume.ValueChanged += (s, e) =>
        {
            LblVideoVolume.Text = $"{(int)SldVideoVolume.Value}%";
        };
    }

    private void LoadSettingsToUI()
    {
        var s = SettingsManager.Current;

        TxtWidth.Text = s.WindowWidth.ToString("0");
        TxtHeight.Text = s.WindowHeight.ToString("0");

        ChkAutoSizeToContent.IsChecked = s.AutoSizeToContent;
        ChkUseMinimalFrame.IsChecked = s.UseMinimalFrame;
        CmbTheme.SelectedIndex = (int)s.Theme;
        ChkWordWrapText.IsChecked = s.WordWrapText;
        ChkLogErrorsToFile.IsChecked = s.LogErrorsToFile;
        ChkPreviewDesktop.IsChecked = s.PreviewDesktop;

        TxtHoverDelay.Text = s.HoverDelayMs.ToString();
        TxtHideDelay.Text = s.HideDelayMs.ToString();

        ChkPauseOnFullScreenApp.IsChecked = s.PauseOnFullScreenApp;
        FullScreenModePanel.IsEnabled = s.PauseOnFullScreenApp;
        CmbFullScreenMode.SelectedIndex = (int)s.FullScreenMode;

        ChkExpandArchiveTree.IsChecked = s.ExpandArchiveTree;

        ChkAutoStart.IsChecked = s.AutoStart;

        RefreshFileExtensionsStatus();

        TxtImageFormats.Text = string.Join(", ", s.ImageFormats);
        TxtVideoFormats.Text = string.Join(", ", s.VideoFormats);
        TxtAudioFormats.Text = string.Join(", ", s.AudioFormats);
        TxtTextFormats.Text = string.Join(", ", s.TextFormats);
        TxtArchiveFormats.Text = string.Join(", ", s.ArchiveFormats);
        TxtFontFormats.Text = string.Join(", ", s.FontFormats);
        TxtDocumentFormats.Text = string.Join(", ", s.DocumentFormats);
        ChkUseOfficeForDocuments.IsChecked = s.UseOfficeForDocuments;
        ChkEnableMarkdownRendering.IsChecked = s.EnableMarkdownRendering;
        ChkEnableSyntaxHighlighting.IsChecked = s.EnableSyntaxHighlighting;

        TxtMaxSize.Text = s.MaxFileSizeMb.ToString();
        TxtArchivePreviewMaxSize.Text = s.ArchivePreviewMaxSizeMb.ToString();
        TxtMaxArchiveEntries.Text = s.MaxArchiveEntries.ToString();
        TxtMaxTextLines.Text = s.MaxTextLines.ToString();
        TxtMaxCacheSize.Text = s.MaxCacheSize.ToString();
        TxtMaxCacheSizeMb.Text = s.MaxCacheSizeMb.ToString();

        SldAudioVolume.Value = s.AudioVolume;
        LblAudioVolume.Text = $"{s.AudioVolume}%";

        SldVideoVolume.Value = s.VideoVolume;
        LblVideoVolume.Text = $"{s.VideoVolume}%";

        foreach (ComboBoxItem item in CmbLanguage.Items)
        {
            if ((string)item.Tag == s.Language)
            {
                CmbLanguage.SelectedItem = item;
                break;
            }
        }

        TxtVersion.Text = GetAppVersion();
        TxtAuthor.Text = string.Format(Localization.Get("Author"), s.Author);
        TxtGitHub.Text = s.GitHubUrl;

        TxtPinHotkey.Text = s.PinHotkey;
        ChkPinAlwaysOnTop.IsChecked = s.PinAlwaysOnTop;
    }

    private void TxtPinHotkey_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        var gesture = HotkeyGesture.FromKeyEvent(key, Keyboard.Modifiers);
        if (gesture != null)
        {
            TxtPinHotkey.Text = gesture.ToString();
            e.Handled = true;
        }
        else if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                 or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System)
        {
            // Модификатор сам по себе — игнорируем, ждём основную клавишу.
            e.Handled = true;
        }
    }

    private void BtnResetHotkey_Click(object sender, RoutedEventArgs e)
    {
        TxtPinHotkey.Text = HotkeyGesture.DefaultString;
    }

    private static string GetAppVersion()
    {
        try
        {
            var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "1.5.0";
        }
        catch { return "2.0.1"; }
    }

    private void RefreshFileExtensionsStatus()
    {
        bool shown = ExplorerSettings.AreFileExtensionsShown();
        TxtExtensionsStatus.Text = shown
            ? Localization.Get("FileExtensionsShown")
            : Localization.Get("FileExtensionsHidden");
        BtnShowExtensions.IsEnabled = !shown;
    }

    private void BtnShowExtensions_Click(object sender, RoutedEventArgs e)
    {
        if (ExplorerSettings.ShowFileExtensions())
        {
            RefreshFileExtensionsStatus();
        }
        else
        {
            TxtExtensionsStatus.Text = Localization.Get("FileExtensionsEnableFailed");
        }
    }

    private void TxtGitHub_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        try
        {
            var url = SettingsManager.Current.GitHubUrl;
            if (!string.IsNullOrWhiteSpace(url))
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { }
    }

    private void BtnOpenLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);
            Process.Start(new ProcessStartInfo { FileName = AppLog.LogDirectory, UseShellExecute = true });
        }
        catch { }
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        bool ok = AppLog.Clear();
        TxtUpdateStatus.Text = string.Empty;
        MessageBox.Show(ok ? Localization.Get("LogCleared") : Localization.Get("ErrorTitle"),
            Localization.Get("LoggingSection"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdates.IsEnabled = false;
        TxtUpdateStatus.Text = Localization.Get("UpdateChecking");
        try
        {
            string current = GetAppVersion();
            string baseUrl = (SettingsManager.Current.GitHubUrl ?? "").Trim().TrimEnd('/');
            if (!baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                baseUrl = "https://" + baseUrl;
            string apiUrl = baseUrl + "/releases/latest";
            if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var repoUri) &&
                repoUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            {
                string repo = repoUri.AbsolutePath.Trim('/');
                if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];
                var parts = repo.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                    apiUrl = $"https://api.github.com/repos/{parts[0]}/{parts[1]}/releases/latest";
            }
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PeekScope/" + current);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            string json;
            try
            {
                json = await http.GetStringAsync(apiUrl);
            }
            catch (System.Net.Http.HttpRequestException httpEx) when (httpEx.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                TxtUpdateStatus.Text = string.Format(Localization.Get("UpdateError"), "404 — releases not found");
                return;
            }
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            string tag = doc.RootElement.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            string htmlUrl = doc.RootElement.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? "" : "";
            string latest = tag.TrimStart('v', 'V');
            if (!Version.TryParse(latest, out var latestVer) || !Version.TryParse(current, out var curVer))
            {
                TxtUpdateStatus.Text = string.Format(Localization.Get("UpdateError"), "invalid version");
                return;
            }
            if (latestVer > curVer)
            {
                TxtUpdateStatus.Text = string.Format(Localization.Get("UpdateAvailable"), latest, current);
                var res = MessageBox.Show(
                    string.Format(Localization.Get("UpdateAvailable"), latest, current),
                    Localization.Get("AboutUpdateTitle"), MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (res == MessageBoxResult.Yes && !string.IsNullOrWhiteSpace(htmlUrl))
                    Process.Start(new ProcessStartInfo { FileName = htmlUrl, UseShellExecute = true });
            }
            else
            {
                TxtUpdateStatus.Text = string.Format(Localization.Get("UpdateLatest"), current);
            }
        }
        catch (Exception ex)
        {
            TxtUpdateStatus.Text = string.Format(Localization.Get("UpdateError"), ex.Message);
        }
        finally
        {
            BtnCheckUpdates.IsEnabled = true;
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(TxtWidth.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) || w < 100 || w > 2000)
        {
            MessageBox.Show(Localization.Get("ErrorWidth"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!double.TryParse(TxtHeight.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double h) || h < 100 || h > 2000)
        {
            MessageBox.Show(Localization.Get("ErrorHeight"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtHoverDelay.Text, out int hoverDelay) || hoverDelay < 0 || hoverDelay > 5000)
        {
            MessageBox.Show(Localization.Get("ErrorHoverDelay"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtHideDelay.Text, out int hideDelay) || hideDelay < 0 || hideDelay > 5000)
        {
            MessageBox.Show(Localization.Get("ErrorHideDelay"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtMaxSize.Text, out int maxSize) || maxSize < 0)
        {
            MessageBox.Show(Localization.Get("ErrorMaxSize"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtArchivePreviewMaxSize.Text, out int archivePreviewMaxSize) || archivePreviewMaxSize < 0)
        {
            MessageBox.Show(Localization.Get("ErrorMaxSize"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtMaxArchiveEntries.Text, out int maxArchiveEntries) || maxArchiveEntries < 0)
        {
            MessageBox.Show(Localization.Get("ErrorMaxArchiveEntries"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtMaxTextLines.Text, out int maxTextLines) || maxTextLines < 0)
        {
            MessageBox.Show(Localization.Get("ErrorMaxTextLines"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtMaxCacheSize.Text, out int maxCache) || maxCache < 1 || maxCache > 1000)
        {
            MessageBox.Show(Localization.Get("ErrorMaxCacheSize"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtMaxCacheSizeMb.Text, out int maxCacheMb) || maxCacheMb < 1 || maxCacheMb > 10000)
        {
            MessageBox.Show(Localization.Get("ErrorMaxCacheSizeMb"), Localization.Get("ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var s = SettingsManager.Current;
        string oldLanguage = s.Language;

        s.WindowWidth = w;
        s.WindowHeight = h;
        s.AutoSizeToContent = ChkAutoSizeToContent.IsChecked ?? false;
        s.UseMinimalFrame = ChkUseMinimalFrame.IsChecked ?? false;
        s.Theme = (AppTheme)Math.Clamp(CmbTheme.SelectedIndex, 0, 2);
        s.WordWrapText = ChkWordWrapText.IsChecked ?? true;
        s.LogErrorsToFile = ChkLogErrorsToFile.IsChecked ?? true;
        s.PreviewDesktop = ChkPreviewDesktop.IsChecked ?? false;
        s.HoverDelayMs = hoverDelay;
        s.HideDelayMs = hideDelay;
        s.PauseOnFullScreenApp = ChkPauseOnFullScreenApp.IsChecked ?? true;
        s.FullScreenMode = (FullScreenCheckMode)CmbFullScreenMode.SelectedIndex;
        s.ExpandArchiveTree = ChkExpandArchiveTree.IsChecked ?? true;
        s.AutoStart = ChkAutoStart.IsChecked ?? false;
        s.PinHotkey = HotkeyGesture.TryParse(TxtPinHotkey.Text, out var pinGesture)
            ? pinGesture!.ToString()
            : HotkeyGesture.DefaultString;
        s.PinAlwaysOnTop = ChkPinAlwaysOnTop.IsChecked ?? false;
        s.MaxFileSizeMb = maxSize;
        s.ArchivePreviewMaxSizeMb = archivePreviewMaxSize;
        s.MaxArchiveEntries = maxArchiveEntries;
        s.MaxTextLines = maxTextLines;
        s.MaxCacheSize = maxCache;
        s.MaxCacheSizeMb = maxCacheMb;
        s.AudioVolume = (int)SldAudioVolume.Value;
        s.VideoVolume = (int)SldVideoVolume.Value;

        if (CmbLanguage.SelectedItem is ComboBoxItem langItem)
        {
            s.Language = (string)langItem.Tag;
        }

        s.ImageFormats = ParseFormats(TxtImageFormats.Text);
        s.VideoFormats = ParseFormats(TxtVideoFormats.Text);
        s.AudioFormats = ParseFormats(TxtAudioFormats.Text);
        s.TextFormats = ParseFormats(TxtTextFormats.Text);
        s.ArchiveFormats = ParseFormats(TxtArchiveFormats.Text);
        s.FontFormats = ParseFormats(TxtFontFormats.Text);
        s.DocumentFormats = ParseFormats(TxtDocumentFormats.Text);
        s.UseOfficeForDocuments = ChkUseOfficeForDocuments.IsChecked ?? false;
        s.EnableMarkdownRendering = ChkEnableMarkdownRendering.IsChecked ?? true;
        s.EnableSyntaxHighlighting = ChkEnableSyntaxHighlighting.IsChecked ?? true;

        SettingsManager.Save();
        AutoStartManager.Apply(s.AutoStart);

        Localization.SetLanguage(s.Language);

        if (oldLanguage != s.Language)
        {
            // Язык сменился: закрываем диалог с успехом, App пересоздаст окно настроек на новом языке.
            ReopenRequested = true;
            DialogResult = true;
            return;
        }

        DialogResult = true;
    }

    private List<string> ParseFormats(string input)
    {
        return input
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim().ToLowerInvariant())
            .Where(x => x.StartsWith("."))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
