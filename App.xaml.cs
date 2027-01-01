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
using System.Windows.Threading;
using System.Windows.Forms;
using HoverView.Core.FileResolver;
using HoverView.UI;

#nullable enable

namespace HoverView;

public partial class App : System.Windows.Application
{
    private DispatcherTimer? _timer;
    private readonly ExplorerFileResolver _resolver = new();
    private PreviewWindow? _previewWindow;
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

    // Win32
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE state);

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
        _singleInstanceMutex = new Mutex(true, "HoverView.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        SettingsManager.Load();
        Localization.SetLanguage(SettingsManager.Current.Language);
        UpdateSupportedExtensions();

        // Синхронизируем запись автозапуска с настройками (например, если exe был перемещён)
        AutoStartManager.Apply(SettingsManager.Current.AutoStart, silent: true);

        InitializeTrayIcon();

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

        _notifyIcon.Text = Localization.Get("TrayTooltip");

        var contextMenu = new ContextMenuStrip();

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

    private void ResetPreviewState()
    {
        _previewWindow?.HidePreview();
        _currentShownFilePath = null;
        _leaveStartTime = DateTime.MinValue;
        _pendingFilePath = null;
        _lastFilePath = null;
        _wasCursorInsidePreview = false;
        _hasResolved = false;
        _lastResolvedPath = null;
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

        if (_previewWindow != null)
        {
            try { _previewWindow.HidePreview(); } catch { }
            try { _previewWindow.Close(); } catch { }
            _previewWindow = null;
        }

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

        var (interval, isExplorerForeground) = DetermineAdaptiveInterval(pos, mouseMoved, now);

        string? filePath = null;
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

            // Папку проверяем только если сам файл под курсором не поддерживается:
            // если поддерживаемый файл уже есть, папка заведомо «с поддерживаемыми файлами».
            if (filePath != null &&
                !_supportedExtensions.Contains(Path.GetExtension(filePath)) &&
                CheckFolderSupported(filePath) == false)
                interval = SlowInterval;
        }

        _timer!.Interval = TimeSpan.FromMilliseconds(interval);

        if (isExplorerForeground)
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

            if (isText || isArchive)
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
                    try
                    {
                        var fi = new FileInfo(_pendingFilePath);
                        var maxBytes = SettingsManager.Current.MaxFileSizeMb * 1024L * 1024L;
                        if (SettingsManager.Current.MaxFileSizeMb > 0 && fi.Length > maxBytes)
                        {
                            _pendingFilePath = null;
                            return;
                        }
                    }
                    catch
                    {
                        _pendingFilePath = null;
                        return;
                    }

                    bool shown = _previewWindow!.ShowPreviewAtCursor(_pendingFilePath, pos.X, pos.Y);
                    if (shown)
                    {
                        _currentShownFilePath = _pendingFilePath;
                        _leaveStartTime = DateTime.MinValue;
                    }
                    _pendingFilePath = null;
                }
            }
            else
            {
                _pendingFilePath = null;
            }
        }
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

        if (SettingsManager.Current.PauseOnFullScreenApp &&
            className != "CabinetWClass" && className != "ExploreWClass" && IsTrueFullScreenApp())
            return (VerySlowInterval, false);

        if (!IsExplorerRunning())
            return (VerySlowInterval, false);

        var hwndUnderCursor = WindowFromPoint(new POINT { X = pos.X, Y = pos.Y });
        var rootUnderCursor = GetAncestor(hwndUnderCursor, GA_ROOT);
        var underClassName = GetWindowClass(rootUnderCursor);
        bool underExplorer = underClassName == "CabinetWClass" || underClassName == "ExploreWClass";

        if (!underExplorer)
            return (SlowInterval, false);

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
