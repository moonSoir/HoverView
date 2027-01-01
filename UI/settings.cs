using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PeekScope;

public enum FullScreenCheckMode
{
    OnlyExclusive = 0, // Только эксклюзивный полный экран (QUNS_RUNNING_D3D_FULL_SCREEN)
    AllFullScreen = 1  // Все программы, считающиеся полноэкранными (включая QUNS_BUSY)
}

public enum AppTheme
{
    System = 0,
    Dark = 1,
    Light = 2
}

public class AppSettings
{
    public double WindowWidth { get; set; } = 600;
    public double WindowHeight { get; set; } = 600;
    public bool AutoStart { get; set; } = false;

    // Закрепление окна предпросмотра
    public string PinHotkey { get; set; } = HotkeyGesture.DefaultString;
    public bool PinAlwaysOnTop { get; set; } = false;

    public bool AutoSizeToContent { get; set; } = false;
    public bool UseMinimalFrame { get; set; } = false;
    public AppTheme Theme { get; set; } = AppTheme.System;
    public bool WordWrapText { get; set; } = true;
    public bool LogErrorsToFile { get; set; } = true;
    public bool PreviewDesktop { get; set; } = false;

    public string Language { get; set; } = "en"; // "ru" или "en"

    // Кэш
    public int MaxCacheSize { get; set; } = 50;
    public int MaxCacheSizeMb { get; set; } = 200;

    // Задержки
    public int HoverDelayMs { get; set; } = 300;
    public int HideDelayMs { get; set; } = 500;

    // Полноэкранные приложения
    public bool PauseOnFullScreenApp { get; set; } = true;
    public FullScreenCheckMode FullScreenMode { get; set; } = FullScreenCheckMode.AllFullScreen;

    // Лимиты
    public int MaxArchiveEntries { get; set; } = 500; // 0 = без ограничений
    public int MaxTextLines { get; set; } = 500;      // 0 = без ограничений

    // Архивы
    public bool ExpandArchiveTree { get; set; } = true;

    public List<string> ImageFormats { get; set; } = new() 
    { 
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico"
#if EXTENDED
        , ".webp", ".avif", ".heic", ".heif", ".svg", ".psd", ".jfif", ".tga", ".jxl"
#endif
    };
    public List<string> VideoFormats { get; set; } = new() 
    { 
        ".mp4", ".avi", ".mkv", ".mov", ".wmv"
#if EXTENDED
        , ".webm", ".flv", ".m4v", ".mpg", ".mpeg", ".ts", ".m2ts", ".ogv", ".3gp", ".vob"
#endif
    };
    public List<string> AudioFormats { get; set; } = new() 
    { 
        ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma"
#if EXTENDED
        , ".opus", ".ape", ".alac", ".mka", ".aiff", ".aif", ".amr", ".mid", ".midi"
#endif
    };
    public List<string> TextFormats { get; set; } = new() 
    { 
        ".txt", ".log", ".json", ".xml", ".csv", ".md", ".markdown", ".ini", ".config", 
        ".cs", ".cpp", ".h", ".py", ".pyw", ".rpy", ".js", ".html", ".htm", ".xhtml", ".css",
        ".ts", ".tsx", ".go", ".rs", ".rb", ".sh", ".bash", ".kt", ".kts", ".swift", ".lua",
        ".yaml", ".yml", ".toml", ".dockerfile", ".scala", ".dart", ".pl", ".pm", ".hs",
        ".groovy", ".gradle", ".bat", ".cmd", ".vue", ".svelte",
        ".srt", ".vtt", ".ass", ".ssa", ".nfo", ".properties", ".env", ".editorconfig",
        ".gitignore", ".gitattributes", ".conf", ".cfg", ".sql", ".ps1", ".psm1", ".java"
    };
    public List<string> DocumentFormats { get; set; } = new()
    {
        ".rtf", ".epub"
#if EXTENDED
        , ".pdf", ".docx", ".xlsx", ".pptx", ".doc", ".xls", ".ppt"
#endif
    };
    public bool UseOfficeForDocuments { get; set; } = false;
    public bool EnableMarkdownRendering { get; set; } = true;
    public bool EnableSyntaxHighlighting { get; set; } = true;
    public List<string> ArchiveFormats { get; set; } = new() 
    { 
        ".zip", ".7z", ".rar", ".tar", ".gz", ".bz2", ".xz" 
    };

    public int MaxFileSizeMb { get; set; } = 1000;
    public int ArchivePreviewMaxSizeMb { get; set; } = 100;
    public int AudioVolume { get; set; } = 50;
    public int VideoVolume { get; set; } = 50;

    public List<string> FontFormats { get; set; } = new()
    {
        ".ttf", ".otf", ".ttc", ".otc"
    };

    public string Author { get; set; } = "zes";
    public string GitHubUrl { get; set; } = "https://github.com/moonSoir/PeekScope";

    /// <summary>Версия схемы настроек — используется для мягкой миграции новых форматов по умолчанию.</summary>
    public int SchemaVersion { get; set; } = 0;
    
    private string _version = "2.0.0";
    public string Version 
    { 
        get => _version;
        set
        {
            if (Regex.IsMatch(value, @"^\d+\.\d+\.\d+$"))
                _version = value;
            else
                _version = "2.0.0";
        }
    }
}

public static class SettingsManager
{
    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), 
        "PeekScope");
    
    private static readonly string SettingsPath = Path.Combine(AppDataDir, "settings.json");

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                Current = Normalize(JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings());
            }
        }
        catch
        {
            Current = new AppSettings();
        }
    }

    /// <summary>
    /// Приводит загруженные настройки в корректное состояние:
    /// null-списки заменяются значениями по умолчанию, значения ограничиваются допустимыми диапазонами.
    /// </summary>
    private static AppSettings Normalize(AppSettings s)
    {
        var defaults = new AppSettings();

        s.ImageFormats = NormalizeList(s.ImageFormats, defaults.ImageFormats);
        s.VideoFormats = NormalizeList(s.VideoFormats, defaults.VideoFormats);
        s.AudioFormats = NormalizeList(s.AudioFormats, defaults.AudioFormats);
        s.TextFormats = NormalizeList(s.TextFormats, defaults.TextFormats);
        s.ArchiveFormats = NormalizeList(s.ArchiveFormats, defaults.ArchiveFormats);
        s.FontFormats = NormalizeList(s.FontFormats, defaults.FontFormats);
        s.DocumentFormats = NormalizeList(s.DocumentFormats, defaults.DocumentFormats);

        if (string.IsNullOrWhiteSpace(s.Language)) s.Language = defaults.Language;
        if (string.IsNullOrWhiteSpace(s.Author)) s.Author = defaults.Author;
        if (string.IsNullOrWhiteSpace(s.GitHubUrl)) s.GitHubUrl = defaults.GitHubUrl;
        if (!HotkeyGesture.TryParse(s.PinHotkey, out _)) s.PinHotkey = defaults.PinHotkey;

        if (double.IsNaN(s.WindowWidth) || s.WindowWidth < 100 || s.WindowWidth > 2000) s.WindowWidth = defaults.WindowWidth;
        if (double.IsNaN(s.WindowHeight) || s.WindowHeight < 100 || s.WindowHeight > 2000) s.WindowHeight = defaults.WindowHeight;
        if (s.HoverDelayMs < 0 || s.HoverDelayMs > 5000) s.HoverDelayMs = defaults.HoverDelayMs;
        if (s.HideDelayMs < 0 || s.HideDelayMs > 5000) s.HideDelayMs = defaults.HideDelayMs;
        if (s.MaxFileSizeMb < 0) s.MaxFileSizeMb = defaults.MaxFileSizeMb;
        if (s.ArchivePreviewMaxSizeMb < 0) s.ArchivePreviewMaxSizeMb = defaults.ArchivePreviewMaxSizeMb;
        if (s.MaxArchiveEntries < 0) s.MaxArchiveEntries = defaults.MaxArchiveEntries;
        if (s.MaxTextLines < 0) s.MaxTextLines = defaults.MaxTextLines;
        if (s.MaxCacheSize < 1) s.MaxCacheSize = defaults.MaxCacheSize;
        if (s.MaxCacheSizeMb < 1) s.MaxCacheSizeMb = defaults.MaxCacheSizeMb;
        if (s.AudioVolume < 0 || s.AudioVolume > 100) s.AudioVolume = defaults.AudioVolume;
        if (s.VideoVolume < 0 || s.VideoVolume > 100) s.VideoVolume = defaults.VideoVolume;
        if (!Enum.IsDefined(typeof(FullScreenCheckMode), s.FullScreenMode)) s.FullScreenMode = defaults.FullScreenMode;
        if (!Enum.IsDefined(typeof(AppTheme), s.Theme)) s.Theme = defaults.Theme;

        // Мягкая миграция: добавляем новые форматы по умолчанию, не удаляя пользовательские.
        const int currentSchemaVersion = 4;
        if (s.SchemaVersion < currentSchemaVersion)
        {
            MergeLists(s.ImageFormats, defaults.ImageFormats);
            MergeLists(s.VideoFormats, defaults.VideoFormats);
            MergeLists(s.AudioFormats, defaults.AudioFormats);
            MergeLists(s.TextFormats, defaults.TextFormats);
            MergeLists(s.ArchiveFormats, defaults.ArchiveFormats);
            MergeLists(s.FontFormats, defaults.FontFormats);
            MergeLists(s.DocumentFormats, defaults.DocumentFormats);
            s.SchemaVersion = currentSchemaVersion;
        }

        return s;
    }

    private static void MergeLists(List<string> target, List<string> additions)
    {
        foreach (var item in additions)
        {
            if (!target.Contains(item, StringComparer.OrdinalIgnoreCase))
                target.Add(item);
        }
    }

    private static List<string> NormalizeList(List<string>? list, List<string> fallback)
    {
        if (list == null) return new List<string>(fallback);
        var result = new List<string>();
        foreach (var item in list)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            var ext = item.Trim().ToLowerInvariant();
            if (!ext.StartsWith(".")) ext = "." + ext;
            if (!result.Contains(ext)) result.Add(ext);
        }
        return result;
    }

    public static void Save()
    {
        try
        {
            if (!Directory.Exists(AppDataDir))
                Directory.CreateDirectory(AppDataDir);

            var json = JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Ошибка сохранения настроек: {ex.Message}", "Ошибка", 
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }
}
