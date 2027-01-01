using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Forms;
using PeekScope.Core.FileResolver;
using PeekScope.UI;

#nullable enable

namespace PeekScope;

public partial class App : System.Windows.Application
{
    private DispatcherTimer? _timer;
    private readonly ExplorerFileResolver _resolver = new();
    private PreviewWindow? _previewWindow;
    private PreviewWindow? _childPreviewWindow;
    private string? _childShownKey;
    private string? _childPendingKey;
    private string? _childCurrentHoverKey;
    private ChildHoverTarget? _childPendingTarget;
    private ChildHoverTarget? _childShownTarget;
    private DateTime _childHoverStart = DateTime.MinValue;
    private DateTime _childLeaveStart = DateTime.MinValue;
    private string? _childTempDir;
    private CancellationTokenSource? _childLoadCts;
    private string? _childLoadingKey;

    private sealed class ChildHoverTarget
    {
        public string Key = "";
        public string? FilePath;
        public string? ArchivePath;
        public string? EntryKey;
        public bool IsDirectory;
        public string? DisplayName;
    }
    private readonly List<PreviewWindow> _pinnedWindows = new();
    private HwndSource? _hotkeySource;
    private bool _hotkeyRegistered;
    private const int HotkeyId = 0x504B; // 'PK'
    private NotifyIcon? _notifyIcon;
    private Mutex? _singleInstanceMutex;
    private bool _cleanedUp;

    private string? _lastFilePath;
    private string? _currentShownFilePath;
    private DateTime _hoverStartTime = DateTime.MinValue;
    private DateTime _leaveStartTime = DateTime.MinValue;
    private string? _pendingFilePath;

    // Адаптивный таймер
    private System.Drawing.Point _lastMousePos;
    private DateTime _lastMouseMoveTime = DateTime.MinValue;
    private const int FastInterval = 50;
    private const int MediumInterval = 150;
    private const int SlowInterval = 500;
    private const int VerySlowInterval = 1000;

    // Асинхронный опрос файла под курсором
    private bool _tickBusy;
    private CancellationTokenSource? _resolveCts;
    private bool _hasResolved;
    private System.Drawing.Point _lastResolvedPos;
    private string? _lastResolvedPath;

    // Кэш поддерживаемых расширений
    private HashSet<string> _supportedExtensions = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastCheckedFolder;
    private DateTime _lastFolderCheckTime = DateTime.MinValue;
    private bool? _lastFolderHasSupported;

    // Флаг для отслеживания нахождения курсора над окном предпросмотра (для текста и архивов)
    private bool _wasCursorInsidePreview = false;
    private bool _isPaused = false;

    // Win32
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE state);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private const uint GA_ROOT = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Защита от запуска нескольких экземпляров
        _singleInstanceMutex = new Mutex(true, "PeekScope.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        SettingsManager.Load();
        Localization.SetLanguage(SettingsManager.Current.Language);
        ThemeManager.Apply();
        UpdateSupportedExtensions();

        // Глобальные обработчики необработанных исключений — чтобы падения в любом месте попадали в лог.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            AppLog.Error("AppDomain.UnhandledException", args.ExceptionObject as Exception,
                args.ExceptionObject?.ToString());
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Error("DispatcherUnhandledException", args.Exception);
        };

        // Синхронизируем запись автозапуска с настройками (например, если exe был перемещён)
        AutoStartManager.Apply(SettingsManager.Current.AutoStart, silent: true);

        InitializeTrayIcon();
        InitializeHotkeySource();

        _previewWindow = new PreviewWindow();
        ApplyWindowSettings();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FastInterval) };
        _timer.Tick += OnTick;
        _timer.Start();

        _lastMousePos = Control.MousePosition;
    }

    private void UpdateSupportedExtensions()
    {
        _supportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ext in SettingsManager.Current.ImageFormats) _supportedExtensions.Add(ext);
        foreach (var ext in SettingsManager.Current.VideoFormats) _supportedExtensions.Add(ext);
        foreach (var ext in SettingsManager.Current.AudioFormats) _supportedExtensions.Add(ext);
        foreach (var ext in SettingsManager.Current.TextFormats) _supportedExtensions.Add(ext);
        foreach (var ext in SettingsManager.Current.ArchiveFormats) _supportedExtensions.Add(ext);
        foreach (var ext in SettingsManager.Current.FontFormats) _supportedExtensions.Add(ext);
        foreach (var ext in SettingsManager.Current.DocumentFormats) _supportedExtensions.Add(ext);

        // Сбрасываем кэш проверки папок, т.к. набор расширений мог измениться
        _lastCheckedFolder = null;
        _lastFolderHasSupported = null;
    }

    private void ApplyWindowSettings()
    {
        if (_previewWindow == null) return;
        _previewWindow.SetBaseSize(
            SettingsManager.Current.WindowWidth,
            SettingsManager.Current.WindowHeight);
    }

    private void InitializeTrayIcon()
    {
        _notifyIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Visible = true,
            Text = Localization.Get("TrayTooltip")
        };

        RefreshTrayMenu();

        _notifyIcon.DoubleClick += OnSettingsClicked;
    }

    /// <summary>
    /// Пересоздаёт контекстное меню трея с учётом текущего языка.
    /// Вызывается при старте и после смены языка в настройках.
    /// </summary>
    public void RefreshTrayMenu()
    {
        if (_notifyIcon == null) return;

        _notifyIcon.Text = _isPaused
            ? Localization.Get("TrayTooltip") + " — " + Localization.Get("TrayPaused")
            : Localization.Get("TrayTooltip");

        var contextMenu = new ContextMenuStrip();

        var pauseItem = new ToolStripMenuItem(_isPaused ? Localization.Get("TrayResume") : Localization.Get("TrayPause"))
        {
            Checked = _isPaused
        };
        pauseItem.Click += OnPauseClicked;
        contextMenu.Items.Add(pauseItem);

        var closeAllPinned = new ToolStripMenuItem(Localization.Get("CloseAllPinned"))
        {
            Enabled = _pinnedWindows.Count > 0
        };
        closeAllPinned.Click += OnCloseAllPinnedClicked;
        contextMenu.Items.Add(closeAllPinned);

        contextMenu.Items.Add(new ToolStripSeparator());

        var settingsItem = new ToolStripMenuItem(Localization.Get("TraySettings"));
        settingsItem.Click += OnSettingsClicked;
        contextMenu.Items.Add(settingsItem);

        contextMenu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem(Localization.Get("TrayExit"));
        exitItem.Click += OnExitClicked;
        contextMenu.Items.Add(exitItem);

        var oldMenu = _notifyIcon.ContextMenuStrip;
        _notifyIcon.ContextMenuStrip = contextMenu;
        oldMenu?.Dispose();
    }

    private void InitializeHotkeySource()
    {
        try
        {
            var parameters = new HwndSourceParameters("PeekScopeHotkeyWindow")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ExtendedWindowStyle = 0,
                ParentWindow = new IntPtr(-3) // HWND_MESSAGE
            };
            _hotkeySource = new HwndSource(parameters);
            _hotkeySource.AddHook(HotkeyWndProc);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[App] Hotkey source init error: {ex.Message}");
            _hotkeySource = null;
        }
    }

    private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam.ToInt32() == HotkeyId) // WM_HOTKEY
        {
            handled = true;
            PinCurrentPreview();
        }
        return IntPtr.Zero;
    }

    private void UpdateHotkeyRegistration()
    {
        if (_hotkeySource == null) return;

        bool need = _previewWindow != null &&
                    _previewWindow.Visibility == Visibility.Visible &&
                    _currentShownFilePath != null &&
                    HotkeyGesture.TryParse(SettingsManager.Current.PinHotkey, out var gesture) &&
                    gesture != null;

        if (!need)
        {
            UnregisterHotkey();
            return;
        }

        if (_hotkeyRegistered) return;

        if (HotkeyGesture.TryParse(SettingsManager.Current.PinHotkey, out var g) && g != null)
        {
            if (RegisterHotKey(_hotkeySource.Handle, HotkeyId, g.Win32Modifiers, g.VirtualKey))
            {
                _hotkeyRegistered = true;
            }
            else
            {
                Debug.WriteLine($"[App] RegisterHotKey failed for {SettingsManager.Current.PinHotkey}");
            }
        }
    }

    private void UnregisterHotkey()
    {
        if (_hotkeySource != null && _hotkeyRegistered)
        {
            try { UnregisterHotKey(_hotkeySource.Handle, HotkeyId); } catch { }
        }
        _hotkeyRegistered = false;
    }

    private PreviewWindow GetOrCreateTransientWindow()
    {
        if (_previewWindow == null)
        {
            _previewWindow = new PreviewWindow();
            ApplyWindowSettings();
        }
        return _previewWindow;
    }

    private void PinCurrentPreview()
    {
        // Если показано дочернее окно (из папки/архива) — закрепляем его.
        if (_childPreviewWindow != null && _childPreviewWindow.Visibility == Visibility.Visible && _childShownKey != null)
        {
            var childWin = _childPreviewWindow;
            CancelChildLoad();
            _childLoadingKey = null;
            _childPendingKey = null;
            _childPendingTarget = null;
            _childCurrentHoverKey = null;
            _childHoverStart = DateTime.MinValue;
            _childLeaveStart = DateTime.MinValue;
            _childPreviewWindow = null;
            _childShownKey = null;
            _childShownTarget = null;
            if (_childTempDir != null)
            {
                childWin.OwnedTempDirectory = _childTempDir;
                _childTempDir = null;
            }
            AttachPinnedWindow(childWin);
            return;
        }

        var win = _previewWindow;
        var path = _currentShownFilePath;
        if (win == null || string.IsNullOrEmpty(path) || !win.IsVisible) return;

        UnregisterHotkey();
        HideChildPreview();
        AttachPinnedWindow(win);

        // Отвязываем окно от transient-состояния наведения
        _previewWindow = null;
        _currentShownFilePath = null;
        _leaveStartTime = DateTime.MinValue;
        _pendingFilePath = null;
        _wasCursorInsidePreview = false;
        _lastFilePath = path;
    }

    private void AttachPinnedWindow(PreviewWindow win)
    {
        win.UnpinRequested += OnPinnedUnpinRequested;
        win.Closed += OnPinnedWindowClosed;
        win.SetPinned(true);
        _pinnedWindows.Add(win);
        RefreshTrayMenu();
    }

    private void OnPinnedUnpinRequested(object? sender, EventArgs e)
    {
        if (sender is not PreviewWindow win) return;
        win.UnpinRequested -= OnPinnedUnpinRequested;
        win.Closed -= OnPinnedWindowClosed;
        _pinnedWindows.Remove(win);
        try { win.HidePreview(); } catch { }
        try { win.Close(); } catch { }
        RefreshTrayMenu();
    }

    private void OnPinnedWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not PreviewWindow win) return;
        win.UnpinRequested -= OnPinnedUnpinRequested;
        win.Closed -= OnPinnedWindowClosed;
        _pinnedWindows.Remove(win);
        RefreshTrayMenu();
    }

    private PreviewWindow? GetTransientFolderWindowAtPoint(System.Drawing.Point pos)
    {
        var win = _previewWindow;
        if (win == null || !win.IsFolderContent || win.Visibility != Visibility.Visible) return null;
        return IsWindowAtPoint(win, pos) ? win : null;
    }

    private PreviewWindow? GetTransientArchiveWindowAtPoint(System.Drawing.Point pos)
    {
        var win = _previewWindow;
        if (win == null || !win.IsArchiveContent || win.Visibility != Visibility.Visible) return null;
        return IsWindowAtPoint(win, pos) ? win : null;
    }

    private static bool IsWindowAtPoint(PreviewWindow win, System.Drawing.Point pos)
    {
        var hwnd = WindowFromPoint(new POINT { X = pos.X, Y = pos.Y });
        if (hwnd == IntPtr.Zero) return false;
        var root = GetAncestor(hwnd, GA_ROOT);
        if (root == IntPtr.Zero) return false;
        return new WindowInteropHelper(win).Handle == root;
    }

    private PreviewWindow GetOrCreateChildPreviewWindow()
    {
        if (_childPreviewWindow == null)
        {
            _childPreviewWindow = new PreviewWindow();
            _childPreviewWindow.SetBaseSize(SettingsManager.Current.WindowWidth, SettingsManager.Current.WindowHeight);
        }
        return _childPreviewWindow;
    }

    private void CancelChildLoad()
    {
        try { _childLoadCts?.Cancel(); } catch { }
        _childLoadCts?.Dispose();
        _childLoadCts = null;
    }

    private void CleanupChildTemp()
    {
        var dir = _childTempDir;
        _childTempDir = null;
        if (!string.IsNullOrEmpty(dir))
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private void HideChildShown()
    {
        CancelChildLoad();
        _childLoadingKey = null;
        try { _childPreviewWindow?.HidePreview(); } catch { }
        CleanupChildTemp();
        _childShownKey = null;
        _childShownTarget = null;
        _childLeaveStart = DateTime.MinValue;
    }

    private void HideChildPreview()
    {
        CancelChildLoad();
        _childLoadingKey = null;
        _childPendingKey = null;
        _childPendingTarget = null;
        _childCurrentHoverKey = null;
        _childHoverStart = DateTime.MinValue;
        HideChildShown();
    }

    private bool ShowPathInWindow(PreviewWindow window, string path, int x, int y)
    {
        if (!Directory.Exists(path))
        {
            string? sizeError = null;
            try
            {
                var fi = new FileInfo(path);
                var maxBytes = SettingsManager.Current.MaxFileSizeMb * 1024L * 1024L;
                if (SettingsManager.Current.MaxFileSizeMb > 0 && fi.Length > maxBytes)
                {
                    sizeError = string.Format(Localization.Get("InfoFileTooLarge"),
                        fi.Length / (1024.0 * 1024.0), SettingsManager.Current.MaxFileSizeMb);
                }
            }
            catch
            {
                return false;
            }

            if (sizeError != null)
                return window.ShowErrorAtCursor(path, Path.GetFileName(path), sizeError, x, y);
        }

        bool shown = window.ShowPreviewAtCursor(path, x, y);
        if (shown)
        {
            var originalName = RecycleBinHelper.GetDisplayName(path);
            if (!string.IsNullOrEmpty(originalName))
                window.DisplayFileName = originalName;
        }
        return shown;
    }

    private static ChildHoverTarget CreatePhysicalTarget(string path) => new()
    {
        Key = "f:" + path,
        FilePath = path,
        DisplayName = Path.GetFileName(path)
    };

    private static ChildHoverTarget CreateArchiveTarget(string archivePath, ArchiveItemRef item) => new()
    {
        Key = "a:" + archivePath + "|" + item.FullKey + "|" + (item.IsDirectory ? "d" : "f"),
        ArchivePath = archivePath,
        EntryKey = item.FullKey,
        IsDirectory = item.IsDirectory,
        DisplayName = item.Name
    };

    private static string SanitizeEntryFileName(string? name)
    {
        string fileName = Path.GetFileName((name ?? "").Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "file";
        foreach (char c in Path.GetInvalidFileNameChars())
            fileName = fileName.Replace(c, '_');
        if (fileName.Length > 120)
        {
            string ext = Path.GetExtension(fileName);
            fileName = fileName.Substring(0, Math.Max(1, 120 - ext.Length)) + ext;
        }
        return fileName;
    }

    private void UpdateChildPreview(ChildHoverTarget? target, System.Drawing.Point pos, DateTime now)
    {
        _childCurrentHoverKey = target?.Key;

        if (target != null)
        {
            if (_childShownKey == target.Key)
            {
                _childLeaveStart = DateTime.MinValue;
                _childPendingKey = null;
                _childPendingTarget = null;
            }
            else
            {
                if (_childShownKey != null && _childLeaveStart == DateTime.MinValue)
                    _childLeaveStart = now;
                if (_childPendingKey != target.Key)
                {
                    CancelChildLoad();
                    _childLoadingKey = null;
                    _childPendingKey = target.Key;
                    _childPendingTarget = target;
                    _childHoverStart = now;
                }
            }
        }
        else
        {
            _childPendingKey = null;
            _childPendingTarget = null;
            if (_childLoadingKey != null)
            {
                CancelChildLoad();
                _childLoadingKey = null;
            }
            if (_childShownKey != null && _childLeaveStart == DateTime.MinValue)
                _childLeaveStart = now;
        }

        if (_childShownKey != null && _childLeaveStart != DateTime.MinValue &&
            (now - _childLeaveStart).TotalMilliseconds >= SettingsManager.Current.HideDelayMs)
        {
            HideChildShown();
        }

        if (_childShownKey == null && _childLoadingKey == null && _childPendingTarget != null &&
            target != null && _childPendingTarget.Key == target.Key &&
            (now - _childHoverStart).TotalMilliseconds >= SettingsManager.Current.HoverDelayMs)
        {
            var pending = _childPendingTarget;
            _childPendingKey = null;
            _childPendingTarget = null;
            _childLoadingKey = pending.Key;
            _ = ShowChildTargetAsync(pending, pos);
        }
    }

    private async Task ShowChildTargetAsync(ChildHoverTarget target, System.Drawing.Point pos)
    {
        var cts = new CancellationTokenSource();
        _childLoadCts?.Dispose();
        _childLoadCts = cts;
        var token = cts.Token;
        string? tempDir = null;

        try
        {
            if (target.ArchivePath != null && target.EntryKey != null)
            {
                if (token.IsCancellationRequested || _childCurrentHoverKey != target.Key) return;
                if (target.IsDirectory) return; // папки в архивах раскрываются в дереве, без отдельного предпросмотра

                tempDir = Path.Combine(Path.GetTempPath(), "PeekScope", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                string fileName = SanitizeEntryFileName(target.DisplayName ?? Path.GetFileName(target.EntryKey));
                string destPath = Path.Combine(tempDir, fileName);
                long maxBytes = SettingsManager.Current.ArchivePreviewMaxSizeMb * 1024L * 1024L;

                try
                {
                    await ArchiveEntryExtractor.ExtractEntryAsync(target.ArchivePath, target.EntryKey, destPath, maxBytes, token);
                }
                catch (ArchiveEntryTooLargeException ex)
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                    tempDir = null;
                    if (token.IsCancellationRequested || _childCurrentHoverKey != target.Key) return;

                    var errWindow = GetOrCreateChildPreviewWindow();
                    string msg = string.Format(Localization.Get("InfoArchiveEntryTooLarge"),
                        ex.SizeBytes / (1024.0 * 1024.0), SettingsManager.Current.ArchivePreviewMaxSizeMb);
                    bool errShown = errWindow.ShowErrorAtCursor(target.ArchivePath,
                        target.DisplayName ?? fileName, msg, pos.X, pos.Y);
                    if (errShown && !token.IsCancellationRequested && _childCurrentHoverKey == target.Key)
                    {
                        _childShownKey = target.Key;
                        _childShownTarget = target;
                        _childLeaveStart = DateTime.MinValue;
                    }
                    return;
                }
                catch (OperationCanceledException)
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                    return;
                }
                catch (Exception ex)
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                    tempDir = null;
                    if (token.IsCancellationRequested || _childCurrentHoverKey != target.Key) return;

                    var errWindow = GetOrCreateChildPreviewWindow();
                    bool errShown = errWindow.ShowErrorAtCursor(target.ArchivePath,
                        target.DisplayName ?? fileName, ex.Message, pos.X, pos.Y);
                    if (errShown && !token.IsCancellationRequested && _childCurrentHoverKey == target.Key)
                    {
                        _childShownKey = target.Key;
                        _childShownTarget = target;
                        _childLeaveStart = DateTime.MinValue;
                    }
                    return;
                }

                if (token.IsCancellationRequested || _childCurrentHoverKey != target.Key)
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                    return;
                }

                var previewChild = GetOrCreateChildPreviewWindow();
                bool fileShown = ShowPathInWindow(previewChild, destPath, pos.X, pos.Y);
                if (fileShown && !token.IsCancellationRequested && _childCurrentHoverKey == target.Key)
                {
                    CleanupChildTemp();
                    _childTempDir = tempDir;
                    tempDir = null;
                    _childShownKey = target.Key;
                    _childShownTarget = target;
                    _childLeaveStart = DateTime.MinValue;
                }
                else
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
            else if (target.FilePath != null)
            {
                if (token.IsCancellationRequested || _childCurrentHoverKey != target.Key) return;
                var child = GetOrCreateChildPreviewWindow();
                bool shown = ShowPathInWindow(child, target.FilePath, pos.X, pos.Y);
                if (shown && !token.IsCancellationRequested && _childCurrentHoverKey == target.Key)
                {
                    CleanupChildTemp();
                    _childShownKey = target.Key;
                    _childShownTarget = target;
                    _childLeaveStart = DateTime.MinValue;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (tempDir != null)
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
        finally
        {
            if (_childLoadingKey == target.Key) _childLoadingKey = null;
            if (ReferenceEquals(_childLoadCts, cts))
            {
                _childLoadCts = null;
                cts.Dispose();
            }
        }
    }

    private PreviewWindow? GetPinnedWindowAtPoint(System.Drawing.Point pos)
    {
        if (_pinnedWindows.Count == 0) return null;

        var hwnd = WindowFromPoint(new POINT { X = pos.X, Y = pos.Y });
        if (hwnd == IntPtr.Zero) return null;
        var root = GetAncestor(hwnd, GA_ROOT);
        if (root == IntPtr.Zero) return null;

        foreach (var win in _pinnedWindows)
        {
            if (new WindowInteropHelper(win).Handle == root)
                return win;
        }
        return null;
    }

    private void UpdatePinnedWindowsTopmost()
    {
        if (_pinnedWindows.Count == 0) return;
        IntPtr fgRoot;
        try { fgRoot = GetAncestor(GetForegroundWindow(), GA_ROOT); }
        catch { fgRoot = IntPtr.Zero; }

        foreach (var win in _pinnedWindows)
            win.UpdatePinnedTopmost(fgRoot);
    }

    private void ResetPreviewState()
    {
        _previewWindow?.HidePreview();
        HideChildPreview();
        UnregisterHotkey();
        _currentShownFilePath = null;
        _leaveStartTime = DateTime.MinValue;
        _pendingFilePath = null;
        _lastFilePath = null;
        _wasCursorInsidePreview = false;
        _hasResolved = false;
        _lastResolvedPath = null;
    }

    private void OnPauseClicked(object? sender, EventArgs e)
    {
        _isPaused = !_isPaused;
        if (_isPaused) ResetPreviewState();
        RefreshTrayMenu();
    }

    private void OnCloseAllPinnedClicked(object? sender, EventArgs e)
    {
        foreach (var pinned in _pinnedWindows.ToArray())
        {
            pinned.UnpinRequested -= OnPinnedUnpinRequested;
            pinned.Closed -= OnPinnedWindowClosed;
            try { pinned.HidePreview(); } catch { }
            try { pinned.Close(); } catch { }
        }
        _pinnedWindows.Clear();
        RefreshTrayMenu();
    }

    private void OnSettingsClicked(object? sender, EventArgs e)
    {
        ResetPreviewState();

        while (true)
        {
            var settingsWindow = new SettingsWindow();
            settingsWindow.ShowDialog();

            // Применяем настройки после закрытия диалога (сохранены они или нет — состояние одно и то же)
            UpdateSupportedExtensions();
            ApplyWindowSettings();
            ThemeManager.Apply();
            RefreshTrayMenu();

            if (settingsWindow.ReopenRequested)
                continue; // язык сменился — открываем окно настроек заново на новом языке

            break;
        }
    }

    private void OnExitClicked(object? sender, EventArgs e)
    {
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Cleanup();
        base.OnExit(e);
    }

    private void Cleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;

        if (_timer != null)
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
            _timer = null;
        }

        try { _resolveCts?.Cancel(); } catch { }
        _resolveCts?.Dispose();
        _resolveCts = null;

        UnregisterHotkey();
        if (_hotkeySource != null)
        {
            try { _hotkeySource.RemoveHook(HotkeyWndProc); } catch { }
            try { _hotkeySource.Dispose(); } catch { }
            _hotkeySource = null;
        }

        if (_previewWindow != null)
        {
            try { _previewWindow.HidePreview(); } catch { }
            try { _previewWindow.Close(); } catch { }
            _previewWindow = null;
        }

        if (_childPreviewWindow != null)
        {
            try { _childPreviewWindow.HidePreview(); } catch { }
            try { _childPreviewWindow.Close(); } catch { }
            _childPreviewWindow = null;
        }
        HideChildPreview();
        CleanupChildTemp();

        foreach (var pinned in _pinnedWindows.ToArray())
        {
            pinned.UnpinRequested -= OnPinnedUnpinRequested;
            pinned.Closed -= OnPinnedWindowClosed;
            try { pinned.HidePreview(); } catch { }
            try { pinned.Close(); } catch { }
        }
        _pinnedWindows.Clear();

        if (_notifyIcon != null)
        {
            var menu = _notifyIcon.ContextMenuStrip;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            menu?.Dispose();
            _notifyIcon = null;
        }

        _resolver.Dispose();

        if (_singleInstanceMutex != null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_tickBusy) return;
        _tickBusy = true;
        try
        {
            await ProcessTickAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[App] Tick error: {ex}");
            AppLog.Error("App.OnTick", ex);
        }
        finally
        {
            _tickBusy = false;
        }
    }

    private async Task ProcessTickAsync()
    {
        var pos = Control.MousePosition;
        var now = DateTime.UtcNow;

        bool mouseMoved = pos != _lastMousePos;
        if (mouseMoved)
        {
            _lastMousePos = pos;
            _lastMouseMoveTime = now;
        }

        UpdatePinnedWindowsTopmost();

        if (_isPaused)
        {
            if (_currentShownFilePath != null) ResetPreviewState();
            _timer!.Interval = TimeSpan.FromMilliseconds(VerySlowInterval);
            return;
        }

        var (interval, isExplorerForeground) = DetermineAdaptiveInterval(pos, mouseMoved, now);

        string? filePath = null;
        bool isHoverSource = false;
        ChildHoverTarget? hoverTarget = null;

        if (isExplorerForeground)
        {
            var (valid, resolved) = await ResolveFileUnderCursorAsync(pos, now);
            if (_cleanedUp || _timer == null) return;
            if (!valid)
            {
                // Курсор сдвинулся во время асинхронного определения — результат устарел.
                _timer.Interval = TimeSpan.FromMilliseconds(FastInterval);
                return;
            }
            filePath = resolved;
            isHoverSource = true;
        }
        else
        {
            var pinnedWindow = GetPinnedWindowAtPoint(pos);
            if (pinnedWindow != null)
            {
                interval = mouseMoved ? FastInterval : MediumInterval;
                if (pinnedWindow.IsFolderContent)
                {
                    filePath = pinnedWindow.GetFolderItemPathUnderCursor();
                    isHoverSource = filePath != null;
                }
                else if (pinnedWindow.IsArchiveContent && !string.IsNullOrEmpty(pinnedWindow.CurrentFilePath))
                {
                    var item = pinnedWindow.GetArchiveItemUnderCursor();
                    if (item != null && !item.IsDirectory)
                        hoverTarget = CreateArchiveTarget(pinnedWindow.CurrentFilePath!, item);
                }
            }
            else
            {
                var transientFolderWindow = GetTransientFolderWindowAtPoint(pos);
                if (transientFolderWindow != null)
                {
                    interval = mouseMoved ? FastInterval : MediumInterval;
                    var itemPath = transientFolderWindow.GetFolderItemPathUnderCursor();
                    if (itemPath != null) hoverTarget = CreatePhysicalTarget(itemPath);
                }
                else
                {
                    var transientArchive = GetTransientArchiveWindowAtPoint(pos);
                    if (transientArchive != null)
                    {
                        interval = mouseMoved ? FastInterval : MediumInterval;
                        if (!string.IsNullOrEmpty(transientArchive.CurrentFilePath))
                        {
                            var item = transientArchive.GetArchiveItemUnderCursor();
                            if (item != null && !item.IsDirectory)
                                hoverTarget = CreateArchiveTarget(transientArchive.CurrentFilePath!, item);
                        }
                    }
                }
            }
        }

        // Папку проверяем только если сам файл под курсором не поддерживается:
        // если поддерживаемый файл уже есть, папка заведомо «с поддерживаемыми файлами».
        if (isHoverSource && filePath != null &&
            !Directory.Exists(filePath) &&
            !_supportedExtensions.Contains(Path.GetExtension(filePath)) &&
            CheckFolderSupported(filePath) == false)
            interval = SlowInterval;

        _timer!.Interval = TimeSpan.FromMilliseconds(interval);

        if (isHoverSource)
        {
            if (filePath != _lastFilePath)
            {
                if (_lastFilePath != null)
                {
                    if (_currentShownFilePath == _lastFilePath)
                        _leaveStartTime = now;
                    if (_pendingFilePath == _lastFilePath)
                        _pendingFilePath = null;
                }

                _lastFilePath = filePath;

                if (filePath != null)
                {
                    if (filePath == _currentShownFilePath)
                        _leaveStartTime = DateTime.MinValue;
                    else
                    {
                        _hoverStartTime = now;
                        _pendingFilePath = filePath;
                    }
                }
                else
                {
                    _pendingFilePath = null;
                }
            }
        }
        else
        {
            if (_lastFilePath != null)
            {
                if (_currentShownFilePath == _lastFilePath)
                    _leaveStartTime = now;
                _lastFilePath = null;
                _pendingFilePath = null;
            }
        }

        // Удержание окна для текста и архивов
        if (_previewWindow != null && _previewWindow.IsVisible && _currentShownFilePath != null)
        {
            var ext = Path.GetExtension(_currentShownFilePath).ToLowerInvariant();
            bool isText = SettingsManager.Current.TextFormats.Contains(ext);
            bool isArchive = SettingsManager.Current.ArchiveFormats.Contains(ext);
            bool isDocument = SettingsManager.Current.DocumentFormats.Contains(ext);
            bool isFolder = _previewWindow.IsFolderContent;

            if (isText || isArchive || isDocument || isFolder)
            {
                var previewHwnd = new System.Windows.Interop.WindowInteropHelper(_previewWindow).Handle;
                if (previewHwnd != IntPtr.Zero && GetWindowRect(previewHwnd, out RECT previewRect))
                {
                    bool cursorInsidePreview = pos.X >= previewRect.Left && pos.X <= previewRect.Right &&
                                               pos.Y >= previewRect.Top && pos.Y <= previewRect.Bottom;

                    if (cursorInsidePreview)
                    {
                        _leaveStartTime = DateTime.MinValue;
                        _wasCursorInsidePreview = true;
                    }
                    else if (_wasCursorInsidePreview)
                    {
                        _wasCursorInsidePreview = false;

                        if (filePath != _currentShownFilePath)
                        {
                            _leaveStartTime = now;
                        }
                    }
                }
            }
            else
            {
                _wasCursorInsidePreview = false;
            }
        }
        else
        {
            _wasCursorInsidePreview = false;
        }

        // Таймер исчезновения
        if (_currentShownFilePath != null && _leaveStartTime != DateTime.MinValue)
        {
            if ((now - _leaveStartTime).TotalMilliseconds >= SettingsManager.Current.HideDelayMs)
            {
                _previewWindow?.HidePreview();
                UnregisterHotkey();
                _currentShownFilePath = null;
                _leaveStartTime = DateTime.MinValue;
                _wasCursorInsidePreview = false;
            }
        }

        // Таймер появления
        if (_currentShownFilePath == null && _pendingFilePath != null)
        {
            if (filePath == _pendingFilePath)
            {
                if ((now - _hoverStartTime).TotalMilliseconds >= SettingsManager.Current.HoverDelayMs)
                {
                    string path = _pendingFilePath;
                    var previewWindow = GetOrCreateTransientWindow();
                    bool shown = ShowPathInWindow(previewWindow, path, pos.X, pos.Y);
                    if (shown)
                    {
                        _currentShownFilePath = path;
                        _leaveStartTime = DateTime.MinValue;
                        UpdateHotkeyRegistration();
                    }
                    _pendingFilePath = null;
                }
            }
            else
            {
                _pendingFilePath = null;
            }
        }

        UpdateChildPreview(hoverTarget, pos, now);
    }

    private async Task<(bool Valid, string? Path)> ResolveFileUnderCursorAsync(System.Drawing.Point pos, DateTime now)
    {
        // Пока курсор стоит на месте, файл под ним не меняется — не дёргаем UIA/COM повторно.
        if (_hasResolved && pos == _lastResolvedPos)
        {
            return (true, _lastResolvedPath);
        }

        _resolveCts?.Cancel();
        _resolveCts?.Dispose();
        _resolveCts = new CancellationTokenSource();
        var token = _resolveCts.Token;

        string? resolved;
        try
        {
            resolved = await _resolver.ResolveFileAtPointAsync(pos.X, pos.Y, token);
        }
        catch (OperationCanceledException)
        {
            _hasResolved = false;
            return (false, null);
        }

        if (token.IsCancellationRequested)
        {
            _hasResolved = false;
            return (false, null);
        }

        if (Control.MousePosition != pos)
        {
            // Результат устарел, пока шёл UIA/COM-запрос.
            _hasResolved = false;
            return (false, null);
        }

        _hasResolved = true;
        _lastResolvedPos = pos;
        _lastResolvedPath = resolved;
        return (true, resolved);
    }

    private (int Interval, bool IsExplorerForeground) DetermineAdaptiveInterval(System.Drawing.Point pos, bool mouseMoved, DateTime now)
    {
        var foregroundHwnd = GetForegroundWindow();
        var className = GetWindowClass(foregroundHwnd);
        bool foregroundIsExplorer = className == "CabinetWClass" || className == "ExploreWClass" ||
                                    ((className == "Progman" || className == "WorkerW" || className == "SHELLDLL_DefView") && SettingsManager.Current.PreviewDesktop);

        if (SettingsManager.Current.PauseOnFullScreenApp &&
            !foregroundIsExplorer && IsTrueFullScreenApp())
            return (VerySlowInterval, false);

        var hwndUnderCursor = WindowFromPoint(new POINT { X = pos.X, Y = pos.Y });
        var rootUnderCursor = GetAncestor(hwndUnderCursor, GA_ROOT);
        var underClassName = GetWindowClass(rootUnderCursor);
        bool underExplorer = underClassName == "CabinetWClass" || underClassName == "ExploreWClass";
        bool underDesktop = SettingsManager.Current.PreviewDesktop &&
                            (underClassName == "Progman" || underClassName == "WorkerW" || underClassName == "SHELLDLL_DefView");

        if (!underExplorer && !underDesktop)
        {
            if (!IsExplorerRunning())
                return (VerySlowInterval, false);
            return (SlowInterval, false);
        }

        bool recentlyMoved = (now - _lastMouseMoveTime).TotalMilliseconds < 200;
        if (recentlyMoved || mouseMoved)
            return (FastInterval, true);

        return (MediumInterval, true);
    }

    private static bool IsTrueFullScreenApp()
    {
        try
        {
            int hr = SHQueryUserNotificationState(out var state);
            if (hr == 0)
            {
                var mode = SettingsManager.Current.FullScreenMode;
                
                if (mode == FullScreenCheckMode.OnlyExclusive)
                {
                    return state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN ||
                           state == QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
                }
                else
                {
                    return state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN ||
                           state == QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY ||
                           state == QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
                }
            }
        }
        catch { }
        return false;
    }

    private bool? CheckFolderSupported(string? filePath)
    {
        var now = DateTime.UtcNow;
        if (string.IsNullOrEmpty(filePath)) return null;

        var folder = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(folder)) return null;

        if (_lastCheckedFolder == folder && (now - _lastFolderCheckTime).TotalSeconds < 10)
            return _lastFolderHasSupported;

        var result = _resolver.FolderHasSupportedFiles(folder, new List<string>(_supportedExtensions));
        if (result.HasValue)
        {
            _lastCheckedFolder = folder;
            _lastFolderCheckTime = now;
            _lastFolderHasSupported = result;
            return result;
        }

        return null;
    }

    private static bool IsExplorerRunning()
    {
        var hwnd = FindWindow("CabinetWClass", null);
        if (hwnd != IntPtr.Zero) return true;
        hwnd = FindWindow("ExploreWClass", null);
        return hwnd != IntPtr.Zero;
    }

    private static string GetWindowClass(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }
}
