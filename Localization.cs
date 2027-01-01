using System.Globalization;
using System.Resources;
using System.Threading;

namespace PeekScope;

public static class Localization
{
    private static ResourceManager? _resourceManager;

    public static void SetLanguage(string cultureName)
    {
        var culture = new CultureInfo(cultureName);
        Thread.CurrentThread.CurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;

        _resourceManager = new ResourceManager("PeekScope.Resources.Strings", typeof(Localization).Assembly);
    }

    public static string Get(string key)
    {
        if (_resourceManager == null)
        {
            _resourceManager = new ResourceManager("PeekScope.Resources.Strings", typeof(Localization).Assembly);
        }
        return _resourceManager.GetString(key) ?? key;
    }

    // Статические свойства для XAML
    public static string SettingsTitle => Get("SettingsTitle");
    public static string TabAppearance => Get("TabAppearance");
    public static string TabFormats => Get("TabFormats");
    public static string TabSound => Get("TabSound");
    public static string TabSystem => Get("TabSystem");
    public static string TabHotkeys => Get("TabHotkeys");
    public static string PinHotkey => Get("PinHotkey");
    public static string PinHotkeyHint => Get("PinHotkeyHint");
    public static string PinAlwaysOnTop => Get("PinAlwaysOnTop");
    public static string Reset => Get("Reset");
    public static string UnpinTooltip => Get("UnpinTooltip");
    public static string FolderBack => Get("FolderBack");
    public static string FolderUp => Get("FolderUp");
    public static string TabAbout => Get("TabAbout");
    public static string Close => Get("Close");
    public static string Save => Get("Save");
    public static string Cancel => Get("Cancel");
    public static string Version => Get("Version");
    public static string Author => Get("Author");
    public static string Language => Get("Language");
    
    // Дополнительные ключи для полей (можно добавить по мере необходимости)
    public static string WindowSizeLimit => Get("WindowSizeLimit");
    public static string Width => Get("Width");
    public static string Height => Get("Height");
    public static string DisplayMode => Get("DisplayMode");
    public static string AutoSizeToContent => Get("AutoSizeToContent");
    public static string UseMinimalFrame => Get("UseMinimalFrame");
    public static string Delays => Get("Delays");
    public static string HoverDelay => Get("HoverDelay");
    public static string HideDelay => Get("HideDelay");
    public static string ArchiveTree => Get("ArchiveTree");
    public static string ExpandArchiveTree => Get("ExpandArchiveTree");
    public static string Formats => Get("Formats");
    public static string Images => Get("Images");
    public static string Videos => Get("Videos");
    public static string Audio => Get("Audio");
    public static string Text => Get("Text");
    public static string Archives => Get("Archives");
    public static string Fonts => Get("Fonts");
    public static string Documents => Get("Documents");
    public static string UseOfficeForDocuments => Get("UseOfficeForDocuments");
    public static string EnableMarkdownRendering => Get("EnableMarkdownRendering");
    public static string EnableSyntaxHighlighting => Get("EnableSyntaxHighlighting");
    public static string MaxFileSize => Get("MaxFileSize");
    public static string MaxArchivePreviewSize => Get("MaxArchivePreviewSize");
    public static string MaxArchiveEntries => Get("MaxArchiveEntries");
    public static string MaxTextLines => Get("MaxTextLines");
    public static string CacheSizeCount => Get("CacheSizeCount");
    public static string CacheSizeMb => Get("CacheSizeMb");
    public static string AudioSettings => Get("AudioSettings");
    public static string Volume => Get("Volume");
    public static string VideoVolume => Get("VideoVolume");
    public static string VideoNoSound => Get("VideoNoSound");
    public static string Startup => Get("Startup");
    public static string AutoStart => Get("AutoStart");
    public static string ExplorerSection => Get("ExplorerSection");
    public static string ShowFileExtensions => Get("ShowFileExtensions");
    public static string FileExtensionsShown => Get("FileExtensionsShown");
    public static string FileExtensionsHidden => Get("FileExtensionsHidden");
    public static string FileExtensionsEnableFailed => Get("FileExtensionsEnableFailed");
    public static string FullScreenApps => Get("FullScreenApps");
    public static string PauseOnFullScreen => Get("PauseOnFullScreen");
    public static string Mode => Get("Mode");
    public static string OnlyExclusive => Get("OnlyExclusive");
    public static string AllFullScreen => Get("AllFullScreen");
    public static string About => Get("About");
    public static string Info => Get("Info");
    public static string InfoImage => Get("InfoImage");
    public static string InfoVideo => Get("InfoVideo");
    public static string InfoAudio => Get("InfoAudio");
    public static string InfoText => Get("InfoText");
    public static string InfoArchive => Get("InfoArchive");
    public static string InfoWeight => Get("InfoWeight");
    public static string InfoDuration => Get("InfoDuration");
    public static string InfoBitrate => Get("InfoBitrate");
    public static string InfoLoading => Get("InfoLoading");
    public static string InfoFiles => Get("InfoFiles");
    public static string SizeByte => Get("SizeByte");
    public static string SizeKb => Get("SizeKb");
    public static string SizeMb => Get("SizeMb");
    public static string SizeGb => Get("SizeGb");
    public static string SizeTb => Get("SizeTb");
    public static string AudioPlaying => Get("AudioPlaying");
    public static string AudioPaused => Get("AudioPaused");
    public static string ErrorTitle => Get("ErrorTitle");
    public static string ErrorWidth => Get("ErrorWidth");
    public static string ErrorHeight => Get("ErrorHeight");
    public static string ErrorHoverDelay => Get("ErrorHoverDelay");
    public static string ErrorHideDelay => Get("ErrorHideDelay");
    public static string ErrorMaxSize => Get("ErrorMaxSize");
    public static string ErrorMaxArchiveEntries => Get("ErrorMaxArchiveEntries");
    public static string ErrorMaxTextLines => Get("ErrorMaxTextLines");
    public static string ErrorMaxCacheSize => Get("ErrorMaxCacheSize");
    public static string ErrorMaxCacheSizeMb => Get("ErrorMaxCacheSizeMb");
    public static string ErrorAutoStartTitle => Get("ErrorAutoStartTitle");
    public static string ErrorAutoStartMessage => Get("ErrorAutoStartMessage");

    // 2.0
    public static string LoggingSection => Get("LoggingSection");
    public static string LogErrorsToFile => Get("LogErrorsToFile");
    public static string OpenLogsFolder => Get("OpenLogsFolder");
    public static string ClearLog => Get("ClearLog");
    public static string LogCleared => Get("LogCleared");
    public static string Theme => Get("Theme");
    public static string ThemeSystem => Get("ThemeSystem");
    public static string ThemeDark => Get("ThemeDark");
    public static string ThemeLight => Get("ThemeLight");
    public static string TextSection => Get("TextSection");
    public static string WordWrapText => Get("WordWrapText");
    public static string FolderSortName => Get("FolderSortName");
    public static string FolderSortModified => Get("FolderSortModified");
    public static string FolderSortSize => Get("FolderSortSize");
    public static string FolderFilterHint => Get("FolderFilterHint");
    public static string ShowInExplorer => Get("ShowInExplorer");
    public static string CloseAllPinned => Get("CloseAllPinned");
    public static string Extract => Get("Extract");
    public static string ExtractDialogTitle => Get("ExtractDialogTitle");
    public static string ExtractDone => Get("ExtractDone");
    public static string UpdateCheck => Get("UpdateCheck");
    public static string UpdateChecking => Get("UpdateChecking");
    public static string UpdateLatest => Get("UpdateLatest");
    public static string UpdateAvailable => Get("UpdateAvailable");
    public static string UpdateError => Get("UpdateError");
    public static string AboutUpdateTitle => Get("AboutUpdateTitle");
    public static string VideoSpeed => Get("VideoSpeed");
    public static string VideoMute => Get("VideoMute");
    public static string InfoModified => Get("InfoModified");
    public static string DocFitPage => Get("DocFitPage");
    public static string DocFitWidth => Get("DocFitWidth");
    public static string DocPrevPage => Get("DocPrevPage");
    public static string DocNextPage => Get("DocNextPage");
    public static string DocPageLabel => Get("DocPageLabel");
    public static string AudioUnknown => Get("AudioUnknown");
    public static string Open => Get("Open");
    public static string PreviewDesktop => Get("PreviewDesktop");
}