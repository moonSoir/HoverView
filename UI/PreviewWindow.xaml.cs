using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Highlighting;
using SharpCompress.Readers;

#if EXTENDED
using LibVLCSharp.Shared;
using LibVLC = LibVLCSharp.Shared.LibVLC;
using Media = LibVLCSharp.Shared.Media;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;
#endif

namespace PeekScope.UI;

public partial class PreviewWindow : Window
{
    private bool _isAudioPlaying = false;
    private bool _playWhenOpened = false;
    private string _currentAudioPath = "";
    private string _currentVideoPath = "";
    
    private double _baseWindowWidth = 600;
    private double _baseWindowHeight = 600;
    private const double FramePadding = 10.0;

    // --- Кэш изображений ---
    private static readonly Dictionary<string, BitmapSource> _imageCache = new();
    private static readonly LinkedList<string> _cacheLru = new();
    private static long _currentCacheBytes = 0;
    private static int MaxCacheSize => SettingsManager.Current.MaxCacheSize;
    private static long MaxCacheBytes => SettingsManager.Current.MaxCacheSizeMb * 1024L * 1024L;

    // Токен отмены для асинхронной загрузки
    private CancellationTokenSource? _loadCts;

    private RenPyKeywordTransformer? _renPyTransformer;

    // Закрепление окна
    private const double PinnedTitleBarHeight = 28;
    private const double VideoControlsHeight = 32;
    private bool _isPinned;
    private IntPtr _pinnedBaselineForeground;
    public bool IsPinned => _isPinned;
    public event EventHandler? UnpinRequested;

    // Предпросмотр папки
    private const int MaxFolderEntries = 2000;
    private bool _isFolderContent;
    private bool _isArchiveContent;
    private readonly List<string> _folderHistory = new();
    private string? _currentFolderPath;
    private List<FolderEntry> _folderAllEntries = new();
    private bool _folderTruncated;
    private int _folderTotalSeen;
    private int _folderSortMode; // 0 = name, 1 = modified, 2 = size
    private bool _folderSortAscending = true;
    private bool _isUpdatingFolderView;
    private TreeViewItem? _hoveredArchiveItem;
    private static readonly SolidColorBrush ArchiveHoverBrush =
        CreateFrozenBrush(0x55, 0x3B, 0x82, 0xF6);

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
    public bool IsFolderContent => _isFolderContent;
    public bool IsArchiveContent => _isArchiveContent;
    public string? DisplayFileName { get; set; }
    public string? OwnedTempDirectory { get; set; }

    // Масштабирование и GIF
    private bool _isGifContent;
    private bool _gifPaused;
    private double _imageZoom = 1.0;
    private double _docZoom = 1.0;
    private static double _rememberedDocZoom = 1.0;
    private static int _docFitMode = 0; // 0 = fit page, 1 = fit width
    private List<BitmapSource> _docPages = new();
    private int _docPageIndex = 0;
    private bool _isDocumentPageContent;

    // Управление видео
    private bool _isVideoContent;
    private bool _videoIsPlaying;
    private bool _isSeeking;
    private bool _videoMuted;
    private double _videoSpeed = 1.0;
    private static readonly double[] VideoSpeeds = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 };
    private DispatcherTimer? _videoPositionTimer;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
    private const uint GA_ROOT = 2;

#if EXTENDED
    private static LibVLC? _sharedLibVlc;
    private static readonly object _vlcInitLock = new();
    private MediaPlayer? _vlcPlayer;
    private Media? _vlcMedia;
    private LibVLCSharp.WPF.VideoView? _vlcVideoView;
    private bool _vlcPlayPending;
    private int _vlcVideoWidth;
    private int _vlcVideoHeight;
    private bool _vlcEnded;
    private string? _vlcInitError;
    private DispatcherTimer? _vlcVolumeTimer;
    private Task _vlcStopTask = Task.CompletedTask;
#endif

    public string? CurrentFilePath { get; private set; }

    // --- Win32 ---
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    public PreviewWindow()
    {
        InitializeComponent();
        // Создаём HWND заранее, чтобы позиционирование в физических пикселях работало с первого показа.
        var hwnd = new WindowInteropHelper(this).EnsureHandle();

        // Известная проблема WPF MediaElement: на вторичном мониторе видео может
        // «замирать» на несколько секунд (чёрный кадр, а позиция продолжает идти).
        // Программный режим отрисовки окна предпросмотра устраняет это.
        var source = HwndSource.FromHwnd(hwnd);
        if (source?.CompositionTarget != null)
            source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        source?.AddHook(PreviewWndProc);
        DocPageScroll.SizeChanged += (_, _) =>
        {
            if (_isDocumentPageContent) ApplyDocPageFit();
        };
        ApplyThemeResources();
        ThemeManager.ThemeChanged += OnThemeChanged;

#if EXTENDED
        InitVlc();
#else
        PreviewVideo.MediaEnded += OnAudioMediaEnded;
        PreviewVideo.MediaFailed += OnMediaFailed;
        PreviewVideo.MediaOpened += OnMediaOpened;
#endif
    }

#if !EXTENDED
    protected override void OnClosed(EventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        CleanupOwnedTempDirectory();
        StopVideoPositionTimer();
        _videoPositionTimer = null;
        try
        {
            PreviewVideo.Stop();
            PreviewVideo.Close();
        }
        catch { }
        base.OnClosed(e);
    }
#endif

    private void OnThemeChanged()
    {
        Dispatcher.BeginInvoke(new Action(ApplyThemeResources));
    }

    private void ApplyThemeResources()
    {
        try
        {
            Resources["PsBackground"] = ThemeManager.BackgroundBrush;
            Resources["PsPanel"] = ThemeManager.PanelBrush;
            Resources["PsNav"] = ThemeManager.NavBrush;
            Resources["PsText"] = ThemeManager.TextBrush;
            Resources["PsMuted"] = ThemeManager.MutedBrush;
            Resources["PsInput"] = ThemeManager.InputBrush;
            Resources["PsBorder"] = ThemeManager.BorderBrush;
            Resources["PsHover"] = ThemeManager.HoverBrush;
            Resources["PsInfoBackground"] = ThemeManager.InfoBackgroundBrush;
            Resources["PsInfoForeground"] = ThemeManager.InfoForegroundBrush;
            CodeEditor.Background = ThemeManager.CodeBgBrush;
            CodeEditor.Foreground = ThemeManager.TextBrush;
            CodeEditor.LineNumbersForeground = ThemeManager.MutedBrush;
        }
        catch { }
    }

    public void ForceTopmost()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    public void SetBaseSize(double width, double height)
    {
        _baseWindowWidth = width;
        _baseWindowHeight = height;
        
        if (Visibility != Visibility.Visible)
        {
            Width = width;
            Height = height;
        }
    }

    /// <summary>
    /// Переводит окно в закреплённый режим: появляется заголовок с именем файла
    /// и кнопкой открепления, окно можно перетаскивать и оно не скрывается автоматически.
    /// </summary>
    public void SetPinned(bool pinned)
    {
        if (_isPinned == pinned) return;
        _isPinned = pinned;

        if (pinned)
        {
            ResizeMode = ResizeMode.CanResize;
            TitleText.Text = !string.IsNullOrEmpty(DisplayFileName)
                ? DisplayFileName
                : Path.GetFileName(CurrentFilePath ?? string.Empty);
            TitleBar.Visibility = Visibility.Visible;
            BtnGifPlayPause.Visibility = _isGifContent ? Visibility.Visible : Visibility.Collapsed;
            BtnGifPlayPause.Content = _gifPaused ? "▶" : "⏸";
            Height += PinnedTitleBarHeight;
            if (_isVideoContent)
            {
                VideoControls.Visibility = Visibility.Visible;
                Height += VideoControlsHeight;
                UpdateVideoPosition();
                StartVideoPositionTimer();
            }
            Topmost = true;
            _pinnedBaselineForeground = GetAncestor(GetForegroundWindow(), GA_ROOT);
            ForceTopmost();
        }
        else
        {
            ResizeMode = ResizeMode.NoResize;
            TitleBar.Visibility = Visibility.Collapsed;
            BtnGifPlayPause.Visibility = Visibility.Collapsed;
            double reduce = PinnedTitleBarHeight;
            if (VideoControls.Visibility == Visibility.Visible)
            {
                VideoControls.Visibility = Visibility.Collapsed;
                reduce += VideoControlsHeight;
            }
            StopVideoPositionTimer();
            Height = Math.Max(0, Height - reduce);
        }
    }

    private void StartVideoPositionTimer()
    {
        if (_videoPositionTimer == null)
        {
            _videoPositionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _videoPositionTimer.Tick += (_, _) => UpdateVideoPosition();
        }
        _videoPositionTimer.Start();
    }

    private void StopVideoPositionTimer()
    {
        _videoPositionTimer?.Stop();
    }

    private void UpdateVideoPlayButton()
    {
        if (BtnVideoPlayPause != null)
            BtnVideoPlayPause.Content = _videoIsPlaying ? "⏸" : "▶";
    }

    private void UpdateVideoPosition()
    {
        if (!_isVideoContent) return;

        double currentMs = 0;
        double totalMs = 0;

#if EXTENDED
        if (_vlcPlayer != null)
        {
            try
            {
                totalMs = Math.Max(0, _vlcPlayer.Length);
                currentMs = Math.Max(0, _vlcPlayer.Time);
                if (totalMs > 0) _videoIsPlaying = _vlcPlayer.IsPlaying;
            }
            catch { }
        }
#else
        try
        {
            if (PreviewVideo.NaturalDuration.HasTimeSpan)
                totalMs = PreviewVideo.NaturalDuration.TimeSpan.TotalMilliseconds;
            currentMs = PreviewVideo.Position.TotalMilliseconds;
        }
        catch { }
#endif

        double displayMs = _isSeeking ? SldVideoPosition.Value : currentMs;

        if (totalMs > 0)
        {
            if (Math.Abs(SldVideoPosition.Maximum - totalMs) > 1)
                SldVideoPosition.Maximum = totalMs;
            if (!_isSeeking)
                SldVideoPosition.Value = Math.Clamp(currentMs, 0, totalMs);
        }
        else if (!_isSeeking && SldVideoPosition.Maximum <= 1)
        {
            SldVideoPosition.Value = 0;
        }

        LblVideoTime.Text = $"{FormatDuration(TimeSpan.FromMilliseconds(displayMs))} / {FormatDuration(TimeSpan.FromMilliseconds(totalMs))}";
        UpdateVideoPlayButton();
    }

    private void SeekVideo(double ms)
    {
        if (ms < 0) ms = 0;
#if EXTENDED
        if (_vlcPlayer != null)
        {
            try
            {
                _vlcEnded = false;
                _vlcPlayer.SeekTo(TimeSpan.FromMilliseconds(ms));
            }
            catch { }
        }
#else
        try
        {
            PreviewVideo.Position = TimeSpan.FromMilliseconds(ms);
        }
        catch { }
#endif
        UpdateVideoPosition();
    }

    private void SldVideoPosition_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isSeeking = true;
    }

    private void SldVideoPosition_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        double target = SldVideoPosition.Value;
        _isSeeking = false;
        SeekVideo(target);
    }

    private void ApplyVideoSpeedAndMute()
    {
#if EXTENDED
        if (_vlcPlayer != null)
        {
            try
            {
                _vlcPlayer.SetRate((float)_videoSpeed);
                if (!string.IsNullOrEmpty(_currentVideoPath))
                    _vlcPlayer.Mute = _videoMuted;
            }
            catch { }
        }
#else
        try
        {
            if (!string.IsNullOrEmpty(_currentVideoPath))
            {
                PreviewVideo.SpeedRatio = _videoSpeed;
                PreviewVideo.IsMuted = _videoMuted;
            }
        }
        catch { }
#endif
        if (BtnVideoSpeed != null) BtnVideoSpeed.Content = $"{_videoSpeed:0.##}x";
        if (BtnVideoMute != null) BtnVideoMute.Content = _videoMuted ? "🔇" : "🔊";
    }

    private void BtnVideoSpeed_Click(object sender, RoutedEventArgs e)
    {
        int idx = Array.IndexOf(VideoSpeeds, _videoSpeed);
        idx = idx < 0 ? 2 : (idx + 1) % VideoSpeeds.Length;
        _videoSpeed = VideoSpeeds[idx];
        ApplyVideoSpeedAndMute();
    }

    private void BtnVideoMute_Click(object sender, RoutedEventArgs e)
    {
        _videoMuted = !_videoMuted;
        ApplyVideoSpeedAndMute();
    }

    private void BtnVideoPlayPause_Click(object sender, RoutedEventArgs e)
    {
#if EXTENDED
        if (_vlcPlayer == null || _vlcMedia == null) return;
        try
        {
            if (_vlcPlayer.IsPlaying)
            {
                _vlcPlayer.SetPause(true);
                _videoIsPlaying = false;
            }
            else
            {
                if (_vlcEnded)
                {
                    _vlcEnded = false;
                    _vlcPlayer.Play(_vlcMedia);
                }
                else
                {
                    _vlcPlayer.SetPause(false);
                }
                _videoIsPlaying = true;
            }
            UpdateVideoPlayButton();
        }
        catch { }
#else
        if (PreviewVideo.Source == null) return;
        try
        {
            if (_videoIsPlaying)
            {
                PreviewVideo.Pause();
                _videoIsPlaying = false;
            }
            else
            {
                if (PreviewVideo.NaturalDuration.HasTimeSpan &&
                    PreviewVideo.Position >= PreviewVideo.NaturalDuration.TimeSpan)
                {
                    PreviewVideo.Position = TimeSpan.Zero;
                }
                PreviewVideo.Play();
                _videoIsPlaying = true;
            }
            UpdateVideoPlayButton();
        }
        catch { }
#endif
    }

    public void UpdatePinnedTopmost(IntPtr foregroundRoot)
    {
        if (!_isPinned) return;

        if (SettingsManager.Current.PinAlwaysOnTop)
        {
            if (!Topmost) Topmost = true;
            return;
        }

        var ownHandle = new WindowInteropHelper(this).Handle;
        if (ownHandle == IntPtr.Zero) return;

        if (foregroundRoot == ownHandle)
        {
            if (!Topmost) Topmost = true;
            _pinnedBaselineForeground = ownHandle;
            return;
        }

        if (!Topmost) return;

        if (_pinnedBaselineForeground == IntPtr.Zero)
        {
            _pinnedBaselineForeground = foregroundRoot;
            return;
        }

        if (foregroundRoot != _pinnedBaselineForeground)
        {
            // Пользователь переключился на другое приложение — снимаем «поверх всех».
            Topmost = false;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        try
        {
            Activate();
            DragMove();
        }
        catch { }
    }

    private void BtnUnpin_Click(object sender, RoutedEventArgs e)
    {
        UnpinRequested?.Invoke(this, EventArgs.Empty);
    }

    private void BtnShowInExplorer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? path = CurrentFilePath;
            if (string.IsNullOrEmpty(path)) return;
            if (Directory.Exists(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = true
                });
            }
            else if (File.Exists(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{path}\"",
                    UseShellExecute = true
                });
            }
        }
        catch { }
    }

    private const int WM_NCHITTEST = 0x0084;
    private const int HTLEFT = 10;
    private const int HTRIGHT = 11;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTBOTTOM = 15;
    private const int HTBOTTOMLEFT = 16;
    private const int HTBOTTOMRIGHT = 17;

    private IntPtr PreviewWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_NCHITTEST && _isPinned && IsVisible)
        {
            try
            {
                long lp = lParam.ToInt64();
                int sx = (short)(lp & 0xFFFF);
                int sy = (short)((lp >> 16) & 0xFFFF);
                var pt = PointFromScreen(new System.Windows.Point(sx, sy));
                const double border = 6.0;
                bool left = pt.X <= border;
                bool right = pt.X >= ActualWidth - border;
                bool top = pt.Y <= border;
                bool bottom = pt.Y >= ActualHeight - border;
                if (left || right || top || bottom)
                {
                    int hit = top && left ? HTTOPLEFT
                        : top && right ? HTTOPRIGHT
                        : bottom && left ? HTBOTTOMLEFT
                        : bottom && right ? HTBOTTOMRIGHT
                        : left ? HTLEFT
                        : right ? HTRIGHT
                        : top ? HTTOP
                        : HTBOTTOM;
                    handled = true;
                    return new IntPtr(hit);
                }
            }
            catch { }
        }
        return IntPtr.Zero;
    }

    private void BtnGifPlayPause_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var controller = AnimatedImage.Wpf.ImageBehavior.GetAnimationController(PreviewImage);
            if (controller == null) return;
            if (controller.IsPaused)
            {
                controller.Play();
                _gifPaused = false;
            }
            else
            {
                controller.Pause();
                _gifPaused = true;
            }
            BtnGifPlayPause.Content = _gifPaused ? "▶" : "⏸";
        }
        catch { }
    }

    private void Window_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0) return;

        double factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
        if (DocPageScroll.Visibility == Visibility.Visible)
        {
            _docZoom = Math.Clamp(_docZoom * factor, 0.25, 4.0);
            _rememberedDocZoom = _docZoom;
            ApplyDocPageFit();
            e.Handled = true;
        }
        else if (MarkdownViewer.Visibility == Visibility.Visible)
        {
            _docZoom = Math.Clamp(_docZoom * factor, 0.5, 4.0);
            _rememberedDocZoom = _docZoom;
            MarkdownViewer.Zoom = _docZoom * 100.0;
            e.Handled = true;
        }
        else if (PreviewImage.Visibility == Visibility.Visible)
        {
            _imageZoom = Math.Clamp(_imageZoom * factor, 0.25, 8.0);
            ApplyImageZoom();
            e.Handled = true;
        }
    }

    private void ApplyImageZoom()
    {
        var scale = new ScaleTransform(_imageZoom, _imageZoom);
        PreviewImage.LayoutTransform = scale;
    }

    private void FitImageToViewport(BitmapSource bmp)
    {
        try
        {
            _imageZoom = 1.0;
            PreviewImage.LayoutTransform = Transform.Identity;
            double availW = ContentHost.ActualWidth > 10 ? ContentHost.ActualWidth : Math.Max(50, Width - 4);
            double availH = ContentHost.ActualHeight > 10 ? ContentHost.ActualHeight : Math.Max(50, Height - 48);
            if (bmp.PixelWidth <= 0 || bmp.PixelHeight <= 0) return;
            double scale = Math.Min(availW / bmp.PixelWidth, availH / bmp.PixelHeight);
            if (scale <= 0 || double.IsInfinity(scale)) scale = 1;
            PreviewImage.Width = Math.Max(1, bmp.PixelWidth * scale);
            PreviewImage.Height = Math.Max(1, bmp.PixelHeight * scale);
            ImageScroll.ScrollToHome();
        }
        catch { }
    }

    /// <summary>
    /// Показывает предпросмотр файла. Возвращает false, если показать содержимое невозможно
    /// (окно при этом скрывается).
    /// </summary>
    public bool ShowPreviewAtCursor(string filePath, int cursorX, int cursorY)
    {
        CurrentFilePath = filePath;
        DisplayFileName = null;

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;

        ClearPreviewContent();

        Width = _baseWindowWidth;
        Height = _baseWindowHeight;

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        _isGifContent = ext == ".gif";
        var settings = SettingsManager.Current;
        bool success = false;

        if (Directory.Exists(filePath))
        {
            _ = ShowFolderAsync(filePath, token);
            success = true;
        }
        else if (settings.ImageFormats.Contains(ext))
        {
            _ = LoadImageAsync(filePath, token);
            success = true;
        }
        else if (settings.FontFormats.Contains(ext))
        {
            _ = ShowFontPreviewAsync(filePath, token);
            success = true;
        }
        else if (settings.DocumentFormats.Contains(ext))
        {
            _ = ShowDocumentAsync(filePath, token);
            success = true;
        }
        else if (settings.VideoFormats.Contains(ext))
            success = TryShowVideo(filePath);
        else if (settings.AudioFormats.Contains(ext))
            success = TryShowAudio(filePath);
        else if (settings.TextFormats.Contains(ext))
        {
            if (IsMarkdownExtension(ext))
            {
                if (settings.EnableMarkdownRendering) _ = ShowMarkdownAsync(filePath, token);
                else _ = ShowTextAsync(filePath, token);
            }
            else if (CodeHighlighting.TryGetSyntaxName(ext, out _))
            {
                if (settings.EnableSyntaxHighlighting) _ = ShowCodeAsync(filePath, token);
                else _ = ShowTextAsync(filePath, token);
            }
            else
                _ = ShowTextAsync(filePath, token);
            success = true;
        }
        else if (settings.ArchiveFormats.Contains(ext))
        {
            _ = ShowArchiveAsync(filePath, token);
            success = true;
        }

        if (!success)
        {
            HidePreview();
            return false;
        }

        CalculatePosition(cursorX, cursorY);

        if (Visibility != Visibility.Visible)
            Visibility = Visibility.Visible;
        Topmost = true;

        ForceTopmost();

#if EXTENDED
        if (_vlcPlayPending)
        {
            _vlcPlayPending = false;
            Dispatcher.BeginInvoke(new Action(PlayVlcWhenReady), DispatcherPriority.Loaded);
        }
#endif
        return true;
    }

    private static bool IsMarkdownExtension(string ext) =>
        ext is ".md" or ".markdown" or ".mdown" or ".mkd";

    /// <summary>
    /// Показывает в окне предпросмотра сообщение об ошибке для файла
    /// (например, превышен лимит размера файла).
    /// </summary>
    public bool ShowErrorAtCursor(string filePath, string category, string details, int cursorX, int cursorY)
    {
        CurrentFilePath = filePath;

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();

        ClearPreviewContent();
        Width = _baseWindowWidth;
        Height = _baseWindowHeight;

        DisplayFileName = category;
        ShowError(category, details);

        CalculatePosition(cursorX, cursorY);
        if (Visibility != Visibility.Visible)
            Visibility = Visibility.Visible;
        Topmost = true;
        ForceTopmost();
        return true;
    }

    private void ClearPreviewContent()
    {
        _isAudioPlaying = false;
        _playWhenOpened = false;
        _isVideoContent = false;
        _isFolderContent = false;
        _isArchiveContent = false;
        _isGifContent = false;
        _gifPaused = false;
        _isDocumentPageContent = false;
        _docPages = new List<BitmapSource>();
        _docPageIndex = 0;
        _imageZoom = 1.0;
        _docZoom = _rememberedDocZoom;
        PreviewImage.LayoutTransform = Transform.Identity;
        MarkdownViewer.Zoom = _docZoom * 100.0;
        DocPageImage.Source = null;
        DocPageImage.LayoutTransform = Transform.Identity;
        DocPageScroll.Visibility = Visibility.Collapsed;
        DocNavBar.Visibility = Visibility.Collapsed;
        BtnGifPlayPause.Visibility = Visibility.Collapsed;
        _videoIsPlaying = false;
        _isSeeking = false;
        _videoMuted = false;
        _videoSpeed = 1.0;
        if (BtnVideoSpeed != null) BtnVideoSpeed.Content = "1x";
        if (BtnVideoMute != null) BtnVideoMute.Content = "🔊";
        StopVideoPositionTimer();
        VideoControls.Visibility = Visibility.Collapsed;
        SldVideoPosition.Value = 0;
        LblVideoTime.Text = string.Empty;
        _currentVideoPath = "";
        _currentAudioPath = "";

#if EXTENDED
        _vlcPlayPending = false;
        _vlcEnded = false;
        _vlcVolumeTimer?.Stop();
        var oldPlayer = _vlcPlayer;
        var oldMedia = _vlcMedia;
        _vlcMedia = null;
        ScheduleVlcStop(oldPlayer, oldMedia);
        if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#else
        PreviewVideo.Stop();
        PreviewVideo.Close();
        PreviewVideo.Source = null;
        PreviewVideo.Visibility = Visibility.Collapsed;
#endif

        PreviewImage.Source = null;
        PreviewImage.Tag = null;
        AnimatedImage.Wpf.ImageBehavior.SetAnimatedSource(PreviewImage, null!);
        PreviewImage.Visibility = Visibility.Collapsed;

        AudioPanel.Visibility = Visibility.Collapsed;
        AudioFileName.Text = string.Empty;
        AudioMeta.Text = string.Empty;
        AudioMeta.Visibility = Visibility.Collapsed;
        AudioCover.Source = null;
        AudioCover.Visibility = Visibility.Collapsed;
        AudioStatus.Text = string.Empty;

        TextScroll.Visibility = Visibility.Collapsed;
        PreviewText.Text = string.Empty;

        CodeEditor.Visibility = Visibility.Collapsed;
        CodeEditor.Text = string.Empty;

        MarkdownViewer.Visibility = Visibility.Collapsed;
        MarkdownViewer.Document = null;

        FontScroll.Visibility = Visibility.Collapsed;
        FontStack.Children.Clear();

        FolderList.ItemsSource = null;
        FolderList.Visibility = Visibility.Collapsed;
        FolderHeader.Visibility = Visibility.Collapsed;
        FolderEmptyText.Visibility = Visibility.Collapsed;
        _folderAllEntries = new List<FolderEntry>();
        _isUpdatingFolderView = true;
        TxtFolderFilter.Text = string.Empty;
        _isUpdatingFolderView = false;
        _folderHistory.Clear();
        _currentFolderPath = null;
        FolderNavBar.Visibility = Visibility.Collapsed;
        TxtFolderPath.Text = string.Empty;
        BtnFolderBack.IsEnabled = false;
        BtnFolderUp.IsEnabled = false;

        ArchiveTree.Items.Clear();
        ArchiveTree.Visibility = Visibility.Collapsed;
        _hoveredArchiveItem = null;

        FileInfoText.Text = string.Empty;
    }

    /// <summary>
    /// Показывает сообщение об ошибке прямо в окне предпросмотра.
    /// Должен вызываться из UI-потока.
    /// </summary>
    private void ShowError(string category, string? details)
    {
        PreviewImage.Source = null;
        PreviewImage.Tag = null;
        AnimatedImage.Wpf.ImageBehavior.SetAnimatedSource(PreviewImage, null!);
        PreviewImage.Visibility = Visibility.Collapsed;

#if EXTENDED
        _vlcPlayPending = false;
        _vlcVolumeTimer?.Stop();
        var oldPlayer = _vlcPlayer;
        var oldMedia = _vlcMedia;
        _vlcMedia = null;
        ScheduleVlcStop(oldPlayer, oldMedia);
        if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#else
        try
        {
            PreviewVideo.Stop();
            PreviewVideo.Close();
        }
        catch { }
        PreviewVideo.Source = null;
        PreviewVideo.Visibility = Visibility.Collapsed;
#endif

        CodeEditor.Visibility = Visibility.Collapsed;
        MarkdownViewer.Visibility = Visibility.Collapsed;
        FontScroll.Visibility = Visibility.Collapsed;
        FontStack.Children.Clear();

        AudioPanel.Visibility = Visibility.Collapsed;
        AudioMeta.Text = string.Empty;
        AudioMeta.Visibility = Visibility.Collapsed;
        AudioCover.Source = null;
        AudioCover.Visibility = Visibility.Collapsed;
        ArchiveTree.Items.Clear();
        ArchiveTree.Visibility = Visibility.Collapsed;

        _isAudioPlaying = false;
        _playWhenOpened = false;
        _isVideoContent = false;
        _isFolderContent = false;
        _isArchiveContent = false;
        _videoIsPlaying = false;
        StopVideoPositionTimer();
        VideoControls.Visibility = Visibility.Collapsed;
        FolderList.Visibility = Visibility.Collapsed;
        FolderHeader.Visibility = Visibility.Collapsed;
        FolderEmptyText.Visibility = Visibility.Collapsed;
        FolderNavBar.Visibility = Visibility.Collapsed;
        DocNavBar.Visibility = Visibility.Collapsed;
        DocPageScroll.Visibility = Visibility.Collapsed;
        _isDocumentPageContent = false;
        _currentVideoPath = "";
        _currentAudioPath = "";

        var title = Localization.Get("InfoErrorTitle");
        var msg = string.IsNullOrWhiteSpace(details)
            ? $"{title}: {category}"
            : $"{title}: {category}\n{details}";

        PreviewText.Text = msg;
        TextScroll.Visibility = Visibility.Visible;
        FileInfoText.Text = $"{title}: {category}";
    }

    private void ShowErrorDeferred(string category, string? details, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        AppLog.Error(category, message: details);
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested) return;
            ShowError(category, details);
        });
    }

    // --- Асинхронная загрузка изображений ---
    private static string BuildImageCacheKey(string path, DpiScale dpi)
    {
        var s = SettingsManager.Current;
        string stamp = "";
        try
        {
            var fi = new FileInfo(path);
            stamp = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}");
        }
        catch { }
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{path}|{stamp}|{s.WindowWidth}x{s.WindowHeight}|{dpi.ScaleX:0.###}x{dpi.ScaleY:0.###}|{s.AutoSizeToContent}|{s.UseMinimalFrame}");
    }

    private static BitmapSource ApplyExifOrientation(BitmapImage bmp, string path)
    {
        try
        {
            string ext = Path.GetExtension(path);
            if (!ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                return bmp;
            int orientation = 1;
            using (var fs = File.OpenRead(path))
            {
                var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (decoder.Frames.Count > 0 && decoder.Frames[0].Metadata is BitmapMetadata meta)
                {
                    var value = meta.GetQuery("/app1/ifd/{ushort=274}");
                    if (value != null) orientation = Convert.ToInt32(value);
                }
            }
            if (orientation <= 1 || orientation > 8) return bmp;
            Transform? transform = orientation switch
            {
                2 => new ScaleTransform(-1, 1),
                3 => new RotateTransform(180),
                4 => new ScaleTransform(1, -1),
                5 => new TransformGroup { Children = { new RotateTransform(90), new ScaleTransform(-1, 1) } },
                6 => new RotateTransform(90),
                7 => new TransformGroup { Children = { new RotateTransform(270), new ScaleTransform(-1, 1) } },
                8 => new RotateTransform(270),
                _ => null
            };
            if (transform == null) return bmp;
            var tb = new TransformedBitmap(bmp, transform);
            tb.Freeze();
            return tb;
        }
        catch { return bmp; }
    }

    private async Task LoadImageAsync(string path, CancellationToken token)
    {
        try
        {
            var dpi = GetCurrentDpi();
            var cacheKey = BuildImageCacheKey(path, dpi);

            BitmapSource? bmp = null;
            int origWidth = 0, origHeight = 0;

            if (_imageCache.TryGetValue(cacheKey, out var cachedBmp))
            {
                bmp = cachedBmp;
                _cacheLru.Remove(cacheKey);
                _cacheLru.AddLast(cacheKey);
                GetOriginalDimensions(path, out origWidth, out origHeight);
            }
            else
            {
                var decodeTask = Task.Run<(BitmapSource? Image, int OrigWidth, int OrigHeight)>(() =>
                {
                    if (token.IsCancellationRequested) return (null, 0, 0);

#if EXTENDED
                    if (ExtendedImageDecoder.ShouldUseMagick(path))
                    {
                        return ExtendedImageDecoder.Load(path, _baseWindowWidth, _baseWindowHeight, dpi.ScaleX, dpi.ScaleY, token);
                    }
#endif

                    GetOriginalDimensions(path, out int ow, out int oh);

                    ComputeDecodeSize(ow, oh, dpi, out int decodeWidth, out int decodeHeight);

                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.UriSource = new Uri(path, UriKind.Absolute);
                    if (decodeWidth > 0) image.DecodePixelWidth = decodeWidth;
                    if (decodeHeight > 0) image.DecodePixelHeight = decodeHeight;
                    image.EndInit();
                    image.Freeze();

                    BitmapSource oriented = ApplyExifOrientation(image, path);
                    return (oriented, ow, oh);
                }, token);

                // Быстрый предпросмотр из кэша миниатюр Windows для крупных изображений:
                // если миниатюра готова раньше полного декодирования, показываем её.
                string extLower = Path.GetExtension(path).ToLowerInvariant();
                bool largeImage = false;
                try { largeImage = new FileInfo(path).Length > 1024 * 1024; } catch { }
                if (largeImage && extLower != ".gif")
                {
                    var thumbTask = Task.Run(() => ShellIcons.GetThumbnail(path, 512), token);
                    var first = await Task.WhenAny(thumbTask, decodeTask);
                    if (first == thumbTask && !decodeTask.IsCompleted && !token.IsCancellationRequested)
                    {
                        BitmapSource? thumb = null;
                        try { thumb = await thumbTask; } catch { }
                        if (thumb != null && !token.IsCancellationRequested)
                        {
                            await Dispatcher.InvokeAsync(() =>
                            {
                                if (token.IsCancellationRequested) return;
                                AnimatedImage.Wpf.ImageBehavior.SetAnimatedSource(PreviewImage, null!);
                                PreviewImage.Source = thumb;
                                PreviewImage.Visibility = Visibility.Visible;
                                FitImageToViewport(thumb);
                            });
                        }
                    }
                }

                var result = await decodeTask;
                if (token.IsCancellationRequested || result.Image == null) return;

                bmp = result.Image;
                origWidth = result.OrigWidth;
                origHeight = result.OrigHeight;

                AddToCache(cacheKey, bmp);
            }

            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;

                PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
                if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
                AudioPanel.Visibility = Visibility.Collapsed;
                TextScroll.Visibility = Visibility.Collapsed;
                CodeEditor.Visibility = Visibility.Collapsed;
                MarkdownViewer.Visibility = Visibility.Collapsed;
                ArchiveTree.Visibility = Visibility.Collapsed;

                if (Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase))
                {
                    // Анимированные GIF через AnimatedImage.Wpf; для статичных форматов
                    // используем обычный Source (парсер AnimatedImage падает на некоторых indexed PNG).
                    PreviewImage.Source = null;
                    AnimatedImage.Wpf.ImageBehavior.SetAnimatedSource(PreviewImage, bmp);
                }
                else
                {
                    AnimatedImage.Wpf.ImageBehavior.SetAnimatedSource(PreviewImage, null!);
                    PreviewImage.Source = bmp;
                }
                PreviewImage.Visibility = Visibility.Visible;

                if (SettingsManager.Current.AutoSizeToContent)
                    AdjustWindowToContent(bmp.PixelWidth, bmp.PixelHeight);
                else if (SettingsManager.Current.UseMinimalFrame)
                    AdjustWindowToContentWithMinimalFrame(bmp.PixelWidth, bmp.PixelHeight);

                FitImageToViewport(bmp);

                var fi = new FileInfo(path);
                string dims = origWidth > 0 && origHeight > 0 ? $"{origWidth}x{origHeight}" : $"{bmp.PixelWidth}x{bmp.PixelHeight}";
                string modified = "";
                try { modified = $" | {Localization.Get("InfoModified")} {fi.LastWriteTime:dd.MM.yyyy HH:mm}"; } catch { }
                FileInfoText.Text = $"{Localization.Get("InfoImage")} {dims} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)}{modified}";

                var pos = System.Windows.Forms.Control.MousePosition;
                CalculatePosition(pos.X, pos.Y);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowErrorDeferred(Localization.Get("InfoImage"), ex.Message, token);
        }
    }

    private void ComputeDecodeSize(int origWidth, int origHeight, DpiScale dpi, out int decodeWidth, out int decodeHeight)
    {
        double maxDpiW = _baseWindowWidth * dpi.ScaleX;
        double maxDpiH = _baseWindowHeight * dpi.ScaleY;
        int maxW = (int)Math.Clamp(maxDpiW, 1, 4000);
        int maxH = (int)Math.Clamp(maxDpiH, 1, 4000);

        if (origWidth > 0 && origHeight > 0)
        {
            double scale = Math.Min(1.0, Math.Min(maxW / (double)origWidth, maxH / (double)origHeight));
            decodeWidth = Math.Max(1, (int)Math.Round(origWidth * scale));
            decodeHeight = Math.Max(1, (int)Math.Round(origHeight * scale));
        }
        else
        {
            decodeWidth = maxW;
            decodeHeight = 0; // высота подстроится пропорционально
        }
    }

    private struct DpiScale { public double ScaleX; public double ScaleY; }

    private DpiScale GetCurrentDpi()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        return new DpiScale { ScaleX = dpi.DpiScaleX, ScaleY = dpi.DpiScaleY };
    }

    private static void GetOriginalDimensions(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count > 0)
            {
                width = decoder.Frames[0].PixelWidth;
                height = decoder.Frames[0].PixelHeight;
            }
        }
        catch { }
    }

    // --- Кэш с двумя ограничениями ---
    private static void AddToCache(string key, BitmapSource bmp)
    {
        if (_imageCache.ContainsKey(key))
        {
            var oldBmp = _imageCache[key];
            _currentCacheBytes -= (long)oldBmp.PixelWidth * oldBmp.PixelHeight * 4;
            _imageCache[key] = bmp;
            _cacheLru.Remove(key);
            _cacheLru.AddLast(key);
            _currentCacheBytes += (long)bmp.PixelWidth * bmp.PixelHeight * 4;
            return;
        }

        long imageSize = (long)bmp.PixelWidth * bmp.PixelHeight * 4;

        while (_imageCache.Count >= MaxCacheSize || 
               (_currentCacheBytes + imageSize > MaxCacheBytes && _imageCache.Count > 0))
        {
            var oldest = _cacheLru.First?.Value;
            if (oldest == null) break;

            if (_imageCache.TryGetValue(oldest, out var oldBmp2))
            {
                long oldSize = (long)oldBmp2.PixelWidth * oldBmp2.PixelHeight * 4;
                _currentCacheBytes -= oldSize;
            }

            _imageCache.Remove(oldest);
            _cacheLru.RemoveFirst();
        }

        _imageCache[key] = bmp;
        _cacheLru.AddLast(key);
        _currentCacheBytes += imageSize;
    }

    // --- Видео ---
    private bool TryShowVideo(string path)
    {
#if EXTENDED
        return TryShowVideoVlc(path);
#else
        try
        {
            _currentVideoPath = path;
            _isVideoContent = true;
            _videoIsPlaying = false;
            _videoMuted = false;
            _videoSpeed = 1.0;
            ApplyVideoSpeedAndMute();
            PreviewVideo.Source = new Uri(path, UriKind.Absolute);
            PreviewVideo.Volume = SettingsManager.Current.VideoVolume / 100.0;
            PreviewVideo.Visibility = Visibility.Visible;
            
            var fi = new FileInfo(path);
            FileInfoText.Text = $"{Localization.Get("InfoVideo")} {Localization.Get("InfoLoading")} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)}";

            // При LoadedBehavior=Manual медиа не открывается без вызова Play().
            // Запускаем и сразу ставим на паузу, чтобы дождаться MediaOpened,
            // подогнать окно до начала воспроизведения и только потом играть.
            _playWhenOpened = true;
            PreviewVideo.Play();
            PreviewVideo.Pause();
            return true;
        }
        catch (Exception ex)
        {
            ShowError(Localization.Get("InfoVideo"), ex.Message);
            return true;
        }
#endif
    }

    // --- Аудио ---
    private sealed class AudioMetadataInfo
    {
        public string? Title;
        public string? Artist;
        public string? Album;
        public uint Year;
        public BitmapSource? Cover;
    }

    private static AudioMetadataInfo? ReadAudioMetadata(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path);
            var tag = file.Tag;
            var info = new AudioMetadataInfo
            {
                Title = string.IsNullOrWhiteSpace(tag.Title) ? null : tag.Title.Trim(),
                Artist = tag.Performers != null && tag.Performers.Length > 0 ? tag.Performers[0] : null,
                Album = string.IsNullOrWhiteSpace(tag.Album) ? null : tag.Album.Trim(),
                Year = tag.Year
            };
            if (tag.Pictures != null && tag.Pictures.Length > 0 && tag.Pictures[0].Data?.Data != null)
            {
                var data = tag.Pictures[0].Data.Data;
                if (data.Length > 0 && data.Length < 10 * 1024 * 1024)
                {
                    using var ms = new MemoryStream(data);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 320;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    info.Cover = bmp;
                }
            }
            return info;
        }
        catch { return null; }
    }

    private void StartAudioMetadataLoad(string path)
    {
        _ = Task.Run(() =>
        {
            var meta = ReadAudioMetadata(path);
            if (meta == null) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!string.Equals(_currentAudioPath, path, StringComparison.OrdinalIgnoreCase)) return;
                if (AudioPanel.Visibility != Visibility.Visible) return;
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(meta.Artist)) parts.Add(meta.Artist!.Trim());
                if (!string.IsNullOrWhiteSpace(meta.Album)) parts.Add(meta.Album!.Trim());
                if (meta.Year > 0) parts.Add(meta.Year.ToString());
                if (parts.Count > 0)
                {
                    AudioMeta.Text = string.Join(" • ", parts);
                    AudioMeta.Visibility = Visibility.Visible;
                }
                if (!string.IsNullOrWhiteSpace(meta.Title))
                    AudioFileName.Text = meta.Title!;
                if (meta.Cover != null)
                {
                    AudioCover.Source = meta.Cover;
                    AudioCover.Visibility = Visibility.Visible;
                }
            }));
        });
    }

    private bool TryShowAudio(string path)
    {
#if EXTENDED
        return TryShowAudioVlc(path);
#else
        try
        {
            _currentAudioPath = path;
            PreviewVideo.Volume = SettingsManager.Current.AudioVolume / 100.0;
            PreviewVideo.Source = new Uri(path, UriKind.Absolute);
            PreviewVideo.Visibility = Visibility.Collapsed;
            
            AudioFileName.Text = Path.GetFileName(path);
            AudioMeta.Text = string.Empty;
            AudioMeta.Visibility = Visibility.Collapsed;
            AudioCover.Source = null;
            AudioCover.Visibility = Visibility.Collapsed;
            AudioPanel.Visibility = Visibility.Visible;
            StartAudioMetadataLoad(path);
            
            var fi = new FileInfo(path);
            FileInfoText.Text = $"{Localization.Get("InfoAudio")} {Localization.Get("InfoLoading")} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)}";

            PreviewVideo.Play();
            _isAudioPlaying = true;
            UpdateAudioButton();
            return true;
        }
        catch (Exception ex)
        {
            ShowError(Localization.Get("InfoAudio"), ex.Message);
            return true;
        }
#endif
    }

#if EXTENDED
    // --- Расширенный движок медиа: LibVLC ---
    private void InitVlc()
    {
        try
        {
            lock (_vlcInitLock)
            {
                if (_sharedLibVlc == null)
                {
                    LibVLCSharp.Shared.Core.Initialize();
                    _sharedLibVlc = new LibVLC("--no-video-title-show", "--quiet");
                }
            }

            _vlcPlayer = new MediaPlayer(_sharedLibVlc) { EnableHardwareDecoding = true };
            _vlcPlayer.EncounteredError += (_, _) => Dispatcher.BeginInvoke(new Action(OnVlcEncounteredError));
            _vlcPlayer.EndReached += (_, _) => Dispatcher.BeginInvoke(new Action(OnVlcEndReached));
            _vlcPlayer.LengthChanged += (_, e) =>
            {
                long len = e.Length;
                Dispatcher.BeginInvoke(new Action(() => OnVlcLengthChanged(len)));
            };
            _vlcPlayer.Playing += (_, _) => Dispatcher.BeginInvoke(new Action(OnVlcPlaying));

            _vlcVideoView = new LibVLCSharp.WPF.VideoView
            {
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
                VerticalAlignment = System.Windows.VerticalAlignment.Stretch
            };
            _vlcVideoView.MediaPlayer = _vlcPlayer;
            ContentHost.Children.Insert(0, _vlcVideoView);
        }
        catch (Exception ex)
        {
            _vlcInitError = ex.Message;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        CleanupOwnedTempDirectory();
        StopVideoPositionTimer();
        _videoPositionTimer = null;
        _vlcVolumeTimer?.Stop();
        _vlcVolumeTimer = null;

        var player = _vlcPlayer;
        var media = _vlcMedia;
        _vlcPlayer = null;
        _vlcMedia = null;

        try
        {
            if (_vlcVideoView != null)
            {
                _vlcVideoView.MediaPlayer = null;
                _vlcVideoView.Dispose();
            }
        }
        catch { }
        _vlcVideoView = null;

        // Stop/Dispose LibVLC — блокирующие операции, выполняем в фоне,
        // чтобы не подвесить UI-поток при закрытии окна.
        var previous = _vlcStopTask;
        _vlcStopTask = Task.Run(async () =>
        {
            try { await previous; } catch { }
            try { player?.Stop(); } catch { }
            try { media?.Dispose(); } catch { }
            try { player?.Dispose(); } catch { }
        });

        base.OnClosed(e);
    }

    /// <summary>
    /// Ставит остановку/освобождение LibVLC в фоновую очередь.
    /// MediaPlayer.Stop() синхронный и блокирует до остановки всех потоков VLC,
    /// поэтому вызывать его из UI-потока (тем более из событий VLC) нельзя — иначе зависание.
    /// </summary>
    private void ScheduleVlcStop(MediaPlayer? player, Media? media)
    {
        var previous = _vlcStopTask;
        _vlcStopTask = Task.Run(async () =>
        {
            try { await previous; } catch { }
            try { player?.Stop(); } catch { }
            try { media?.Dispose(); } catch { }
        });
    }

    private async void PlayVlcWhenReady()
    {
        var stopTask = _vlcStopTask;
        var player = _vlcPlayer;
        var media = _vlcMedia;
        try { await stopTask; } catch { }

        if (player == null || media == null || !ReferenceEquals(_vlcPlayer, player) || !ReferenceEquals(_vlcMedia, media))
            return;
        if (!IsVisible) return;
        if (string.IsNullOrEmpty(_currentVideoPath) && string.IsNullOrEmpty(_currentAudioPath)) return;

        try { player.Play(media); } catch { }
    }

    private Media? PrepareVlcMedia(string path)
    {
        if (_vlcPlayer == null || _sharedLibVlc == null)
            throw new InvalidOperationException(_vlcInitError ?? "LibVLC не инициализирован");

        _vlcMedia?.Dispose();
        _vlcMedia = new Media(_sharedLibVlc, new Uri(path));
        return _vlcMedia;
    }

    private bool TryShowVideoVlc(string path)
    {
        try
        {
            _currentVideoPath = path;
            _isVideoContent = true;
            _videoIsPlaying = false;
            _videoMuted = false;
            _videoSpeed = 1.0;
            ApplyVideoSpeedAndMute();
            PrepareVlcMedia(path);
            ApplyVlcVolume();
            _vlcVideoWidth = 0;
            _vlcVideoHeight = 0;
            _vlcEnded = false;
            PreviewVideo.Visibility = Visibility.Collapsed;
            if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Visible;

            var fi = new FileInfo(path);
            FileInfoText.Text = $"{Localization.Get("InfoVideo")} {Localization.Get("InfoLoading")} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)}";

            StartVlcVolumeEnforcement();
            _vlcPlayPending = true;
            return true;
        }
        catch (Exception ex)
        {
            ShowError(Localization.Get("InfoVideo"), ex.Message);
            return true;
        }
    }

    private bool TryShowAudioVlc(string path)
    {
        try
        {
            _currentAudioPath = path;
            PrepareVlcMedia(path);
            ApplyVlcVolume();
            _vlcEnded = false;
            if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;

            AudioFileName.Text = Path.GetFileName(path);
            AudioMeta.Text = string.Empty;
            AudioMeta.Visibility = Visibility.Collapsed;
            AudioCover.Source = null;
            AudioCover.Visibility = Visibility.Collapsed;
            AudioPanel.Visibility = Visibility.Visible;
            StartAudioMetadataLoad(path);

            var fi = new FileInfo(path);
            FileInfoText.Text = $"{Localization.Get("InfoAudio")} {Localization.Get("InfoLoading")} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)}";

            _isAudioPlaying = true;
            UpdateAudioButton();
            StartVlcVolumeEnforcement();
            _vlcPlayPending = true;
            return true;
        }
        catch (Exception ex)
        {
            ShowError(Localization.Get("InfoAudio"), ex.Message);
            return true;
        }
    }

    private void StartVlcVolumeEnforcement()
    {
        if (_vlcVolumeTimer == null)
        {
            _vlcVolumeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _vlcVolumeTimer.Tick += (_, _) => ApplyVlcVolume(force: false);
        }
        _vlcVolumeTimer.Start();
    }

    private void ApplyVlcVolume(bool force = true)
    {
        if (_vlcPlayer == null) return;
        try
        {
            int volume;
            if (!string.IsNullOrEmpty(_currentVideoPath))
                volume = SettingsManager.Current.VideoVolume;
            else if (!string.IsNullOrEmpty(_currentAudioPath))
                volume = SettingsManager.Current.AudioVolume;
            else
                return;

            volume = Math.Clamp(volume, 0, 100);

            // Пока аудиовыход не инициализирован, LibVLC игнорирует/сбрасывает громкость.
            // Проверяем наличие аудиодорожки и применяем громкость после старта.
            int audioTracks;
            try { audioTracks = _vlcPlayer.AudioTrackCount; } catch { audioTracks = -1; }
            if (audioTracks <= 0) return;

            bool wantMute = _videoMuted && !string.IsNullOrEmpty(_currentVideoPath);
            if (_vlcPlayer.Mute != wantMute)
                _vlcPlayer.Mute = wantMute;

            if (wantMute) return;

            if (force || _vlcPlayer.Volume != volume)
                _vlcPlayer.Volume = volume;
        }
        catch { }
    }

    private void OnVlcPlaying()
    {
        // LibVLC может сбросить громкость при инициализации аудиовыхода —
        // применяем настройку после старта воспроизведения.
        ApplyVlcVolume();

        if (!string.IsNullOrEmpty(_currentVideoPath))
        {
            _vlcEnded = false;
            _videoIsPlaying = true;
            ApplyVideoSpeedAndMute();
            UpdateVideoPlayButton();
            _vlcVideoWidth = 0;
            _vlcVideoHeight = 0;
            try
            {
                var tracks = _vlcMedia?.Tracks;
                if (tracks != null)
                {
                    foreach (var track in tracks)
                    {
                        if (track.TrackType == TrackType.Video && track.Data.Video.Width > 0 && track.Data.Video.Height > 0)
                        {
                            _vlcVideoWidth = (int)track.Data.Video.Width;
                            _vlcVideoHeight = (int)track.Data.Video.Height;
                            break;
                        }
                    }
                }
            }
            catch { }

            if (_vlcVideoWidth > 0 && _vlcVideoHeight > 0)
            {
                try
                {
                    if (SettingsManager.Current.AutoSizeToContent)
                        AdjustWindowToContent(_vlcVideoWidth, _vlcVideoHeight);
                    else if (SettingsManager.Current.UseMinimalFrame)
                        AdjustWindowToContentWithMinimalFrame(_vlcVideoWidth, _vlcVideoHeight);
                }
                catch { }
            }

            UpdateVlcVideoInfo();
        }
        else if (!string.IsNullOrEmpty(_currentAudioPath))
        {
            _vlcEnded = false;
            UpdateVlcAudioInfo();
        }
    }

    private void OnVlcLengthChanged(long lengthMs)
    {
        ApplyVlcVolume();
        if (lengthMs <= 0) return;
        if (!string.IsNullOrEmpty(_currentVideoPath)) UpdateVlcVideoInfo();
        else if (!string.IsNullOrEmpty(_currentAudioPath)) UpdateVlcAudioInfo();
    }

    private void UpdateVlcVideoInfo()
    {
        try
        {
            if (string.IsNullOrEmpty(_currentVideoPath)) return;
            var fi = new FileInfo(_currentVideoPath);
            string dims = _vlcVideoWidth > 0 && _vlcVideoHeight > 0 ? $"{_vlcVideoWidth}x{_vlcVideoHeight}" : "?";
            string info = $"{Localization.Get("InfoVideo")} {dims} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)}";
            long len = _vlcPlayer?.Length ?? 0;
            if (len > 0)
                info += $" | {Localization.Get("InfoDuration")} {FormatDuration(TimeSpan.FromMilliseconds(len))}";
            FileInfoText.Text = info;
        }
        catch { }
    }

    private void UpdateVlcAudioInfo()
    {
        try
        {
            if (string.IsNullOrEmpty(_currentAudioPath)) return;
            var fi = new FileInfo(_currentAudioPath);
            long len = _vlcPlayer?.Length ?? 0;
            if (len > 0)
            {
                var ts = TimeSpan.FromMilliseconds(len);
                double bitrate = ts.TotalSeconds > 0 ? (fi.Length * 8.0) / ts.TotalSeconds / 1000.0 : 0;
                FileInfoText.Text = $"{Localization.Get("InfoAudio")} {bitrate:0} {Localization.Get("InfoBitrate")} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)} | {Localization.Get("InfoDuration")} {FormatDuration(ts)}";
            }
            else
            {
                FileInfoText.Text = $"{Localization.Get("InfoAudio")} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)}";
            }
        }
        catch { }
    }

    private void OnVlcEncounteredError()
    {
        if (!string.IsNullOrEmpty(_currentVideoPath))
            ShowError(Localization.Get("InfoVideo"), "LibVLC: не удалось воспроизвести файл");
        else if (!string.IsNullOrEmpty(_currentAudioPath))
            ShowError(Localization.Get("InfoAudio"), "LibVLC: не удалось воспроизвести файл");
    }

    private void OnVlcEndReached()
    {
        _vlcEnded = true;
        if (!string.IsNullOrEmpty(_currentVideoPath))
        {
            _videoIsPlaying = false;
            UpdateVideoPlayButton();
            UpdateVideoPosition();
        }
        if (!string.IsNullOrEmpty(_currentAudioPath))
        {
            _isAudioPlaying = false;
            UpdateAudioButton();
        }
    }
#endif

    // --- Текст ---
    private async Task ShowTextAsync(string path, CancellationToken token)
    {
        try
        {
            var fi = new FileInfo(path);
            
            long maxTextSize = 1 * 1024 * 1024;
            if (fi.Length > maxTextSize)
            {
                PreviewText.Text = string.Format(Localization.Get("InfoTextTooLarge"), fi.Length / 1024, 1);
                TextScroll.Visibility = Visibility.Visible;
                FileInfoText.Text = $"{Localization.Get("InfoText")} {FormatFileSize(fi.Length)}";
                return;
            }

            int maxLines = SettingsManager.Current.MaxTextLines;
            string truncatedNotice = Localization.Get("InfoTextTruncated");

            string content = await Task.Run(() =>
            {
                using var reader = TextEncodingDetector.OpenReader(path);
                var sb = new StringBuilder();
                int lineCount = 0;

                while (!reader.EndOfStream && (maxLines == 0 || lineCount < maxLines) && !token.IsCancellationRequested)
                {
                    sb.AppendLine(reader.ReadLine());
                    lineCount++;
                }

                if (maxLines > 0 && lineCount >= maxLines)
                    sb.AppendLine("\n" + truncatedNotice);

                return sb.ToString();
            }, token);

            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;

                PreviewImage.Visibility = Visibility.Collapsed;
                PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
                if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
                AudioPanel.Visibility = Visibility.Collapsed;
                CodeEditor.Visibility = Visibility.Collapsed;
                MarkdownViewer.Visibility = Visibility.Collapsed;
                ArchiveTree.Visibility = Visibility.Collapsed;

                bool wrap = SettingsManager.Current.WordWrapText;
                PreviewText.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
                TextScroll.HorizontalScrollBarVisibility = wrap
                    ? ScrollBarVisibility.Disabled
                    : ScrollBarVisibility.Auto;
                TextScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                PreviewText.Text = content;
                TextScroll.Visibility = Visibility.Visible;
                TextScroll.ScrollToHome();
                FileInfoText.Text = $"{Localization.Get("InfoText")} {FormatFileSize(fi.Length)}";
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowErrorDeferred(Localization.Get("InfoText"), ex.Message, token);
        }
    }

    // --- Код с подсветкой синтаксиса (AvalonEdit) ---
    private async Task ShowCodeAsync(string path, CancellationToken token)
    {
        try
        {
            var fi = new FileInfo(path);
            var ext = Path.GetExtension(path).ToLowerInvariant();

            long maxTextSize = 1 * 1024 * 1024;
            if (fi.Length > maxTextSize)
            {
                PreviewText.Text = string.Format(Localization.Get("InfoTextTooLarge"), fi.Length / 1024, 1);
                TextScroll.Visibility = Visibility.Visible;
                FileInfoText.Text = $"{Localization.Get("InfoText")} {FormatFileSize(fi.Length)}";
                return;
            }

            int maxLines = SettingsManager.Current.MaxTextLines;
            string truncatedNotice = Localization.Get("InfoTextTruncated");

            string content = await Task.Run(() =>
            {
                using var reader = TextEncodingDetector.OpenReader(path);
                var sb = new StringBuilder();
                int lineCount = 0;

                while (!reader.EndOfStream && (maxLines == 0 || lineCount < maxLines) && !token.IsCancellationRequested)
                {
                    sb.AppendLine(reader.ReadLine());
                    lineCount++;
                }

                if (maxLines > 0 && lineCount >= maxLines)
                    sb.AppendLine("\n" + truncatedNotice);

                return sb.ToString();
            }, token);

            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;

                PreviewImage.Visibility = Visibility.Collapsed;
                PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
                if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
                AudioPanel.Visibility = Visibility.Collapsed;
                TextScroll.Visibility = Visibility.Collapsed;
                MarkdownViewer.Visibility = Visibility.Collapsed;
                ArchiveTree.Visibility = Visibility.Collapsed;

                if (_renPyTransformer != null)
                {
                    CodeEditor.TextArea.TextView.LineTransformers.Remove(_renPyTransformer);
                    _renPyTransformer = null;
                }

                IHighlightingDefinition? definition = CodeHighlighting.GetDefinition(ext);
                CodeEditor.SyntaxHighlighting = definition;

                if (CodeHighlighting.IsRenPy(ext))
                {
                    _renPyTransformer = new RenPyKeywordTransformer();
                    CodeEditor.TextArea.TextView.LineTransformers.Add(_renPyTransformer);
                }

                bool wrap = SettingsManager.Current.WordWrapText;
                CodeEditor.WordWrap = wrap;
                CodeEditor.HorizontalScrollBarVisibility = wrap
                    ? ScrollBarVisibility.Disabled
                    : ScrollBarVisibility.Auto;
                CodeEditor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                CodeEditor.Text = content;
                CodeEditor.ScrollToHome();
                CodeEditor.Visibility = Visibility.Visible;
                FileInfoText.Text = $"{Localization.Get("InfoText")} {FormatFileSize(fi.Length)}";
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowErrorDeferred(Localization.Get("InfoText"), ex.Message, token);
        }
    }

    // --- Отрендеренный Markdown ---
    private async Task ShowMarkdownAsync(string path, CancellationToken token)
    {
        try
        {
            var fi = new FileInfo(path);

            long maxTextSize = 1 * 1024 * 1024;
            if (fi.Length > maxTextSize)
            {
                PreviewText.Text = string.Format(Localization.Get("InfoTextTooLarge"), fi.Length / 1024, 1);
                TextScroll.Visibility = Visibility.Visible;
                FileInfoText.Text = $"{Localization.Get("InfoText")} {FormatFileSize(fi.Length)}";
                return;
            }

            int maxLines = SettingsManager.Current.MaxTextLines;
            string marker = "\n<!-- truncated -->";

            var parsed = await Task.Run(() =>
            {
                using var reader = TextEncodingDetector.OpenReader(path);
                var sb = new StringBuilder();
                int lineCount = 0;
                while (!reader.EndOfStream && (maxLines == 0 || lineCount < maxLines) && !token.IsCancellationRequested)
                {
                    string? line = reader.ReadLine();
                    if (line == null) break;
                    sb.AppendLine(line);
                    lineCount++;
                }
                if (maxLines > 0 && lineCount >= maxLines) sb.AppendLine(marker);
                return MarkdownRenderer.Parse(sb.ToString());
            }, token);

            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;

                PreviewImage.Visibility = Visibility.Collapsed;
                PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
                if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
                AudioPanel.Visibility = Visibility.Collapsed;
                TextScroll.Visibility = Visibility.Collapsed;
                CodeEditor.Visibility = Visibility.Collapsed;
                ArchiveTree.Visibility = Visibility.Collapsed;

                MarkdownViewer.Document = MarkdownRenderer.Render(parsed, Path.GetDirectoryName(path) ?? "");
                MarkdownViewer.Visibility = Visibility.Visible;
                FileInfoText.Text = $"{Localization.Get("InfoText")} {FormatFileSize(fi.Length)}";
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowErrorDeferred(Localization.Get("InfoText"), ex.Message, token);
        }
    }

    // --- Предпросмотр документов (RTF — везде; остальные — extended) ---
    private async Task ShowDocumentAsync(string path, CancellationToken token)
    {
        try
        {
            var fi = new FileInfo(path);
            string ext = Path.GetExtension(path).ToLowerInvariant();

            if (ext == ".rtf")
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested) return;
                    PreviewImage.Visibility = Visibility.Collapsed;
                    PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
                    if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
                    AudioPanel.Visibility = Visibility.Collapsed;
                    TextScroll.Visibility = Visibility.Collapsed;
                    CodeEditor.Visibility = Visibility.Collapsed;
                    FontScroll.Visibility = Visibility.Collapsed;
                    FolderList.Visibility = Visibility.Collapsed;
                    FolderEmptyText.Visibility = Visibility.Collapsed;
                    ArchiveTree.Visibility = Visibility.Collapsed;
                    _isFolderContent = false;
                    _isArchiveContent = false;

                    var doc = new FlowDocument
                    {
                        Background = System.Windows.Media.Brushes.White,
                        Foreground = System.Windows.Media.Brushes.Black,
                        PagePadding = new Thickness(12)
                    };
                    using (var fs = File.OpenRead(path))
                    {
                        var range = new TextRange(doc.ContentStart, doc.ContentEnd);
                        range.Load(fs, System.Windows.DataFormats.Rtf);
                    }
                    MarkdownViewer.Document = doc;
                    MarkdownViewer.Visibility = Visibility.Visible;
                    FileInfoText.Text = $"{Localization.Get("InfoDocument")} {FormatFileSize(fi.Length)}";
                });
                return;
            }

            if (ext == ".epub")
            {
                var epubModel = await EpubPreviewService.LoadAsync(path, token);
                if (token.IsCancellationRequested) return;
                if (!string.IsNullOrEmpty(epubModel.Error))
                {
                    ShowErrorDeferred(Localization.Get("InfoDocument"), epubModel.Error, token);
                    return;
                }
                await Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested) return;
                    DisplayDocumentModel(epubModel, fi);
                });
                return;
            }

#if EXTENDED
            var model = await DocumentPreviewService.LoadAsync(path, token);
            if (token.IsCancellationRequested) return;
            if (!string.IsNullOrEmpty(model.Error))
            {
                ShowErrorDeferred(Localization.Get("InfoDocument"), model.Error, token);
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;
                if (model.Payload is PptxPresentationModel pptx)
                {
                    var pages = PptxSlideRenderer.Render(pptx);
                    if (pages.Count > 0)
                    {
                        model.PageImages = pages;
                        model.Blocks.Clear();
                        model.Pages = pages.Count;
                    }
                }
                DisplayDocumentModel(model, fi);
            });
#endif
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowErrorDeferred(Localization.Get("InfoDocument"), ex.Message, token);
        }
    }

    private void DisplayDocumentModel(DocModel model, FileInfo fi)
    {
        PreviewImage.Tag = null;
        AnimatedImage.Wpf.ImageBehavior.SetAnimatedSource(PreviewImage, null!);
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
        if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
        AudioPanel.Visibility = Visibility.Collapsed;
        TextScroll.Visibility = Visibility.Collapsed;
        CodeEditor.Visibility = Visibility.Collapsed;
        FontScroll.Visibility = Visibility.Collapsed;
        FolderList.Visibility = Visibility.Collapsed;
        FolderEmptyText.Visibility = Visibility.Collapsed;
        ArchiveTree.Visibility = Visibility.Collapsed;
        _isFolderContent = false;
        _isArchiveContent = false;

        string info = $"{Localization.Get("InfoDocument")} {FormatFileSize(fi.Length)}";
        if (model.Pages > 1)
            info += $" | {Localization.Get("InfoPages")} {model.Pages}";
        FileInfoText.Text = info;

        if (model.PageImages.Count > 0)
        {
            _docPages = model.PageImages;
            _docPageIndex = 0;
            _isDocumentPageContent = true;
            _docZoom = _rememberedDocZoom;
            MarkdownViewer.Visibility = Visibility.Collapsed;
            MarkdownViewer.Document = null;
            DocNavBar.Visibility = Visibility.Visible;
            DocPageScroll.Visibility = Visibility.Visible;
            RenderDocPage();
            return;
        }

        _isDocumentPageContent = false;
        _docPages = new List<BitmapSource>();
        DocNavBar.Visibility = Visibility.Collapsed;
        DocPageScroll.Visibility = Visibility.Collapsed;
        _docZoom = _rememberedDocZoom;
        MarkdownViewer.Zoom = _docZoom * 100.0;
        MarkdownViewer.Document = DocumentRenderHelper.BuildFlowDocument(model);
        MarkdownViewer.Visibility = Visibility.Visible;
    }

    private void RenderDocPage()
    {
        if (_docPages.Count == 0) return;
        _docPageIndex = Math.Clamp(_docPageIndex, 0, _docPages.Count - 1);
        DocPageImage.Source = _docPages[_docPageIndex];
        TxtDocPage.Text = string.Format(Localization.Get("DocPageLabel"), _docPageIndex + 1, _docPages.Count);
        BtnDocPrev.IsEnabled = _docPageIndex > 0;
        BtnDocNext.IsEnabled = _docPageIndex < _docPages.Count - 1;
        ApplyDocPageFit();
        DocPageScroll.ScrollToHome();
    }

    private void ApplyDocPageFit()
    {
        if (!_isDocumentPageContent || _docPages.Count == 0) return;
        var bmp = _docPages[Math.Clamp(_docPageIndex, 0, _docPages.Count - 1)];
        double availW = Math.Max(50, (DocPageScroll.ActualWidth > 20 ? DocPageScroll.ActualWidth : Width) - 16);
        double availH = Math.Max(50, (DocPageScroll.ActualHeight > 20 ? DocPageScroll.ActualHeight : Height - 80) - 16);
        double w = bmp.PixelWidth;
        double h = bmp.PixelHeight;
        if (w <= 0 || h <= 0) return;

        double scale;
        if (_docFitMode == 0)
            scale = Math.Min(availW / w, availH / h);
        else
            scale = availW / w;
        DocPageImage.Width = Math.Max(1, w * scale);
        DocPageImage.Height = Math.Max(1, h * scale);
        DocPageImage.LayoutTransform = new ScaleTransform(_docZoom, _docZoom);
    }

    private void BtnDocPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_docPageIndex <= 0) return;
        _docPageIndex--;
        RenderDocPage();
    }

    private void BtnDocNext_Click(object sender, RoutedEventArgs e)
    {
        if (_docPageIndex >= _docPages.Count - 1) return;
        _docPageIndex++;
        RenderDocPage();
    }

    private void BtnDocFitPage_Click(object sender, RoutedEventArgs e)
    {
        _docFitMode = 0;
        _docZoom = 1.0;
        _rememberedDocZoom = 1.0;
        ApplyDocPageFit();
    }

    private void BtnDocFitWidth_Click(object sender, RoutedEventArgs e)
    {
        _docFitMode = 1;
        _docZoom = 1.0;
        _rememberedDocZoom = 1.0;
        ApplyDocPageFit();
    }

    // --- Предпросмотр папки ---
    private sealed class FolderBuildResult
    {
        public List<FolderEntry> Entries = new();
        public int TotalSeen;
        public bool Truncated;
    }

    private static FolderBuildResult BuildFolderEntries(string path, CancellationToken token)
    {
        var result = new FolderBuildResult();
        try
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(SettingsManager.Current.Language);
            System.Threading.Thread.CurrentThread.CurrentUICulture = culture;
            System.Threading.Thread.CurrentThread.CurrentCulture = culture;
        }
        catch { }

        var dirs = new List<(string Full, string Name, DateTime Modified)>();
        var files = new List<(string Full, string Name, long Size, DateTime Modified)>();

        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                token.ThrowIfCancellationRequested();
                result.TotalSeen++;

                bool isDir;
                try { isDir = Directory.Exists(entry); } catch { isDir = false; }

                DateTime modified = DateTime.MinValue;
                try { modified = File.GetLastWriteTime(entry); } catch { }

                if (isDir)
                {
                    if (dirs.Count + files.Count < MaxFolderEntries)
                        dirs.Add((entry, Path.GetFileName(entry), modified));
                }
                else
                {
                    long size = 0;
                    try { size = new FileInfo(entry).Length; } catch { }
                    if (dirs.Count + files.Count < MaxFolderEntries)
                        files.Add((entry, Path.GetFileName(entry), size, modified));
                }

                if (dirs.Count + files.Count > MaxFolderEntries)
                    break;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        if (dirs.Count + files.Count > MaxFolderEntries)
        {
            result.Truncated = true;
            if (files.Count > 0) files.RemoveAt(files.Count - 1);
            else if (dirs.Count > 0) dirs.RemoveAt(dirs.Count - 1);
        }

        var comparer = StringComparer.CurrentCultureIgnoreCase;
        dirs.Sort((a, b) => comparer.Compare(a.Name, b.Name));
        files.Sort((a, b) => comparer.Compare(a.Name, b.Name));

        foreach (var d in dirs)
        {
            token.ThrowIfCancellationRequested();
            result.Entries.Add(new FolderEntry
            {
                Name = d.Name,
                DisplayName = d.Name + "/",
                FullPath = d.Full,
                IsDirectory = true,
                Modified = d.Modified,
                ModifiedText = d.Modified == DateTime.MinValue ? "" : d.Modified.ToString("dd.MM.yyyy HH:mm"),
                Icon = ShellIcons.GetIcon(d.Full, true)
            });
        }

        foreach (var f in files)
        {
            token.ThrowIfCancellationRequested();
            result.Entries.Add(new FolderEntry
            {
                Name = f.Name,
                DisplayName = f.Name,
                FullPath = f.Full,
                IsDirectory = false,
                Size = f.Size,
                SizeText = FormatFileSize(f.Size),
                Modified = f.Modified,
                ModifiedText = f.Modified == DateTime.MinValue ? "" : f.Modified.ToString("dd.MM.yyyy HH:mm"),
                Icon = ShellIcons.GetIcon(f.Full, false)
            });
        }

        result.TotalSeen = result.Truncated ? result.Entries.Count + 1 : result.Entries.Count;
        return result;
    }

    private async Task ShowFolderAsync(string path, CancellationToken token)
    {
        try
        {
            _isFolderContent = true;
            DocNavBar.Visibility = Visibility.Collapsed;
            DocPageScroll.Visibility = Visibility.Collapsed;
            _isDocumentPageContent = false;
            FolderList.ItemsSource = null;
            FolderList.Visibility = Visibility.Collapsed;
            FolderHeader.Visibility = Visibility.Collapsed;
            FolderEmptyText.Visibility = Visibility.Collapsed;
            UpdateFolderNavBar(path);
            FolderNavBar.Visibility = Visibility.Visible;
            _folderAllEntries = new List<FolderEntry>();
            _isUpdatingFolderView = true;
            TxtFolderFilter.Text = string.Empty;
            _isUpdatingFolderView = false;

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;
                PreviewImage.Visibility = Visibility.Collapsed;
                PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
                if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
                AudioPanel.Visibility = Visibility.Collapsed;
                TextScroll.Visibility = Visibility.Collapsed;
                CodeEditor.Visibility = Visibility.Collapsed;
                MarkdownViewer.Visibility = Visibility.Collapsed;
                FontScroll.Visibility = Visibility.Collapsed;
                ArchiveTree.Visibility = Visibility.Collapsed;
                FileInfoText.Text = $"{Localization.Get("InfoFolder")} {Localization.Get("InfoLoading")}";
            });

            var result = await Task.Run(() => BuildFolderEntries(path, token), token);
            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;

                _folderAllEntries = result.Entries;
                _folderTruncated = result.Truncated;
                _folderTotalSeen = result.TotalSeen;
                FolderHeader.Visibility = Visibility.Visible;
                ApplyFolderView();

                FileInfoText.Text = result.Truncated
                    ? string.Format(Localization.Get("InfoFolderTruncated"), result.TotalSeen, result.Entries.Count)
                    : $"{Localization.Get("InfoFolder")} {result.Entries.Count}";
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowErrorDeferred(Localization.Get("InfoFolder"), ex.Message, token);
        }
    }

    private void ApplyFolderView()
    {
        if (_isUpdatingFolderView) return;
        string filter = (TxtFolderFilter.Text ?? string.Empty).Trim();
        IEnumerable<FolderEntry> items = _folderAllEntries;
        if (filter.Length > 0)
            items = items.Where(e => e.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase));

        int mode = _folderSortMode;
        bool asc = _folderSortAscending;
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var sorted = items
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e =>
            {
                return mode switch
                {
                    1 => (object)e.Modified,
                    2 => (object)e.Size,
                    _ => (object)e.Name
                };
            }, Comparer<object>.Create((a, b) =>
            {
                int c;
                if (a is DateTime da && b is DateTime db) c = da.CompareTo(db);
                else if (a is long la && b is long lb) c = la.CompareTo(lb);
                else c = comparer.Compare(a?.ToString(), b?.ToString());
                return asc ? c : -c;
            }))
            .ToList();

        FolderList.ItemsSource = sorted;
        bool empty = sorted.Count == 0;
        FolderList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        FolderEmptyText.Text = Localization.Get("InfoFolderEmpty");
        FolderEmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;

        string arrow = _folderSortAscending ? " ▲" : " ▼";
        BtnSortName.Content = Localization.Get("FolderSortName") + (_folderSortMode == 0 ? arrow : "");
        BtnSortModified.Content = Localization.Get("FolderSortModified") + (_folderSortMode == 1 ? arrow : "");
        BtnSortSize.Content = Localization.Get("FolderSortSize") + (_folderSortMode == 2 ? arrow : "");
    }

    private void SetFolderSort(int mode)
    {
        if (_folderSortMode == mode) _folderSortAscending = !_folderSortAscending;
        else { _folderSortMode = mode; _folderSortAscending = true; }
        ApplyFolderView();
    }

    private void TxtFolderFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFolderView();
    }

    private void BtnSortName_Click(object sender, RoutedEventArgs e) => SetFolderSort(0);
    private void BtnSortModified_Click(object sender, RoutedEventArgs e) => SetFolderSort(1);
    private void BtnSortSize_Click(object sender, RoutedEventArgs e) => SetFolderSort(2);

    public string? GetFolderItemPathUnderCursor()
    {
        if (!_isFolderContent) return null;
        try
        {
            var pos = Mouse.GetPosition(FolderList);
            var element = FolderList.InputHitTest(pos) as DependencyObject;
            while (element != null && element is not ListBoxItem)
                element = VisualTreeHelper.GetParent(element);

            if (element is ListBoxItem item && item.DataContext is FolderEntry entry)
                return entry.FullPath;
        }
        catch { }
        return null;
    }

    private void UpdateFolderNavBar(string path)
    {
        _currentFolderPath = path;
        TxtFolderPath.Text = path;
        BtnFolderBack.IsEnabled = _folderHistory.Count > 0;
        try { BtnFolderUp.IsEnabled = Directory.GetParent(path) != null; }
        catch { BtnFolderUp.IsEnabled = false; }
    }

    private void NavigateToFolder(string path, bool pushCurrent)
    {
        if (pushCurrent && !string.IsNullOrEmpty(_currentFolderPath))
            _folderHistory.Add(_currentFolderPath!);
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        CurrentFilePath = path;
        DisplayFileName = null;
        if (_isPinned)
            TitleText.Text = Path.GetFileName(path);
        _ = ShowFolderAsync(path, _loadCts.Token);
    }

    private void BtnFolderBack_Click(object sender, RoutedEventArgs e)
    {
        if (_folderHistory.Count == 0) return;
        string prev = _folderHistory[_folderHistory.Count - 1];
        _folderHistory.RemoveAt(_folderHistory.Count - 1);
        NavigateToFolder(prev, false);
    }

    private void BtnFolderUp_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentFolderPath)) return;
        try
        {
            var parent = Directory.GetParent(_currentFolderPath);
            if (parent != null) NavigateToFolder(parent.FullName, true);
        }
        catch { }
    }

    private void FolderList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;

        try
        {
            var element = e.OriginalSource as DependencyObject;
            while (element != null && element is not ListBoxItem)
                element = VisualTreeHelper.GetParent(element);

            if (element is ListBoxItem item && item.DataContext is FolderEntry entry)
            {
                if (entry.IsDirectory && !string.IsNullOrEmpty(entry.FullPath))
                {
                    e.Handled = true;
                    NavigateToFolder(entry.FullPath, true);
                }
                else if (!string.IsNullOrEmpty(entry.FullPath))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = entry.FullPath,
                        UseShellExecute = true
                    });
                    e.Handled = true;
                }
                else if (!string.IsNullOrEmpty(entry.ArchivePath) && !string.IsNullOrEmpty(entry.ArchiveEntryKey))
                {
                    e.Handled = true;
                    _ = OpenArchiveEntryAsync(entry.ArchivePath!, entry.ArchiveEntryKey!, entry.DisplayName);
                }
            }
        }
        catch { }
    }

    // --- Предпросмотр шрифтов ---
    private sealed class FontPreviewInfo
    {
        public List<string> Families = new();
        public string? Style;
        public string? Weight;
        public long FileSize;
    }

    private static FontPreviewInfo ExtractFontInfo(string path)
    {
        var info = new FontPreviewInfo();
        try { info.FileSize = new FileInfo(path).Length; } catch { }

        try
        {
            using var pfc = new System.Drawing.Text.PrivateFontCollection();
            pfc.AddFontFile(path);
            foreach (var fam in pfc.Families)
            {
                if (!string.IsNullOrWhiteSpace(fam.Name) && !info.Families.Contains(fam.Name))
                    info.Families.Add(fam.Name);
            }
        }
        catch { }

        try
        {
            var glyph = new GlyphTypeface(new Uri(path));
            if (info.Families.Count == 0)
            {
                foreach (var name in glyph.FamilyNames.Values)
                {
                    if (!string.IsNullOrWhiteSpace(name) && !info.Families.Contains(name))
                        info.Families.Add(name);
                }
            }
            info.Style = glyph.Style.ToString();
            info.Weight = glyph.Weight.ToString();
        }
        catch { }

        if (info.Families.Count == 0)
            info.Families.Add(Path.GetFileNameWithoutExtension(path));

        return info;
    }

    private static System.Windows.Media.FontFamily ResolveFontFamily(string path, string familyName)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                var baseUri = new Uri(dir + Path.DirectorySeparatorChar);
                return new System.Windows.Media.FontFamily(baseUri, $"./#{familyName}");
            }
        }
        catch { }

        try { return new System.Windows.Media.FontFamily(familyName); }
        catch { return new System.Windows.Media.FontFamily("Segoe UI"); }
    }

    private async Task ShowFontPreviewAsync(string path, CancellationToken token)
    {
        try
        {
            var info = await Task.Run(() => ExtractFontInfo(path), token);
            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;

                PreviewImage.Visibility = Visibility.Collapsed;
                PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
                if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
                AudioPanel.Visibility = Visibility.Collapsed;
                TextScroll.Visibility = Visibility.Collapsed;
                CodeEditor.Visibility = Visibility.Collapsed;
                MarkdownViewer.Visibility = Visibility.Collapsed;
                ArchiveTree.Visibility = Visibility.Collapsed;

                FontStack.Children.Clear();
                var textBrush = ThemeManager.TextBrush;
                var mutedBrush = ThemeManager.MutedBrush;

                string primaryName = info.Families.Count > 0 ? info.Families[0] : Path.GetFileNameWithoutExtension(path);
                var wpfFamily = ResolveFontFamily(path, primaryName);

                var title = new TextBlock
                {
                    Text = string.Join(", ", info.Families),
                    Foreground = ThemeManager.HeadingBrush,
                    FontSize = 16,
                    FontWeight = FontWeights.Bold,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                FontStack.Children.Add(title);

                var metaParts = new List<string>();
                if (!string.IsNullOrEmpty(info.Style) && !string.Equals(info.Style, "Normal", StringComparison.OrdinalIgnoreCase))
                    metaParts.Add(info.Style);
                if (!string.IsNullOrEmpty(info.Weight) && !string.Equals(info.Weight, "Normal", StringComparison.OrdinalIgnoreCase))
                    metaParts.Add(info.Weight);
                metaParts.Add(FormatFileSize(info.FileSize));
                var meta = new TextBlock
                {
                    Text = string.Join(" | ", metaParts),
                    Foreground = mutedBrush,
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 0, 12)
                };
                FontStack.Children.Add(meta);

                string sample = SettingsManager.Current.Language == "ru"
                    ? "Съешь ещё этих мягких французских булок, да выпей же чаю. 0123456789"
                    : "The quick brown fox jumps over the lazy dog. 0123456789";

                foreach (double fontSize in new[] { 28.0, 20.0, 16.0, 12.0 })
                {
                    var sampleBlock = new TextBlock
                    {
                        Text = sample,
                        FontFamily = wpfFamily,
                        FontSize = fontSize,
                        Foreground = textBrush,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 12)
                    };
                    FontStack.Children.Add(sampleBlock);
                }

                var glyphBlock = new TextBlock
                {
                    Text = "ABCDEFGHIJKLMNOPQRSTUVWXYZ\nabcdefghijklmnopqrstuvwxyz\n1234567890 !@#$%^&*()[]{}<>?/\\|+-=_",
                    FontFamily = wpfFamily,
                    FontSize = 16,
                    Foreground = textBrush,
                    TextWrapping = TextWrapping.Wrap
                };
                FontStack.Children.Add(glyphBlock);

                FontScroll.Visibility = Visibility.Visible;
                FontScroll.ScrollToHome();
                FileInfoText.Text = $"{Localization.Get("InfoFont")} {primaryName} | {Localization.Get("InfoWeight")} {FormatFileSize(info.FileSize)}";
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowErrorDeferred(Localization.Get("InfoFont"), ex.Message, token);
        }
    }

    // --- Архив (дерево) ---
    private sealed class ArchiveNode
    {
        public string Name = "";
        public string FullKey = "";
        public long Size;
        public DateTime Modified;
        public bool IsDirectory;
        public bool IsRoot;
        public int TruncatedAfter; // > 0 — служебный узел "... показаны первые N записей"
        public List<ArchiveNode> Children = new();
    }

    private sealed class ArchiveBuildResult
    {
        public ArchiveNode Root = null!;
        public int FileCount;
        public long ArchiveSize;
    }

    private async Task ShowArchiveAsync(string path, CancellationToken token)
    {
        try
        {
            _isArchiveContent = true;
            var fi = new FileInfo(path);

            ArchiveTree.Items.Clear();
            ArchiveTree.Visibility = Visibility.Visible;
            TextScroll.Visibility = Visibility.Collapsed;
            PreviewText.Text = string.Empty;
            FileInfoText.Text = $"{Localization.Get("InfoArchive")} {Localization.Get("InfoLoading")} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)}";

            int maxEntries = SettingsManager.Current.MaxArchiveEntries;
            string archiveName = Path.GetFileName(path);
            long archiveLength = fi.Length;

            var result = await Task.Run(() => BuildArchiveTree(path, archiveName, archiveLength, maxEntries, token), token);

            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;

                PreviewImage.Visibility = Visibility.Collapsed;
                PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
                if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
                AudioPanel.Visibility = Visibility.Collapsed;
                TextScroll.Visibility = Visibility.Collapsed;
                CodeEditor.Visibility = Visibility.Collapsed;
                MarkdownViewer.Visibility = Visibility.Collapsed;

                ArchiveTree.Items.Clear();

                bool expand = SettingsManager.Current.ExpandArchiveTree;
                var rootItem = new TreeViewItem
                {
                        Header = CreateArchiveHeader(path, result.Root.Name, result.Root.Size, false, true, result.Root.Modified),
                    IsExpanded = expand
                };
                BuildArchiveItems(result.Root.Children, rootItem, expand);
                ArchiveTree.Items.Add(rootItem);

                ArchiveTree.Visibility = Visibility.Visible;
                FileInfoText.Text = $"{Localization.Get("InfoArchive")} {FormatFileSize(result.ArchiveSize)} | {Localization.Get("InfoFiles")} {result.FileCount}";
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowErrorDeferred(Localization.Get("InfoArchive"), ex.Message, token);
        }
    }

    private static UIElement CreateArchiveHeader(string iconSource, string name, long size, bool isDirectory, bool isRoot,
        DateTime modified = default)
    {
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var icon = ShellIcons.GetIcon(iconSource, isDirectory);
        if (icon != null)
        {
            panel.Children.Add(new System.Windows.Controls.Image
            {
                Source = icon,
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        panel.Children.Add(new TextBlock
        {
            Text = name,
            Foreground = ThemeManager.TextBrush,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = isDirectory ? FontWeights.SemiBold : FontWeights.Normal
        });

        if (!isDirectory)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"({FormatFileSize(size)})",
                Foreground = ThemeManager.MutedBrush,
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        if (modified != default && modified.Year > 1980)
        {
            panel.Children.Add(new TextBlock
            {
                Text = modified.ToString("dd.MM.yyyy HH:mm"),
                Foreground = ThemeManager.MutedBrush,
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        return panel;
    }

    private static void BuildArchiveItems(List<ArchiveNode> nodes, TreeViewItem parent, bool expand)
    {
        foreach (var node in nodes)
        {
            TreeViewItem item;
            if (node.TruncatedAfter > 0)
            {
                item = new TreeViewItem
                {
                    Header = new TextBlock
                    {
                        Text = string.Format(Localization.Get("InfoArchiveTruncated"), node.TruncatedAfter),
                        Foreground = ThemeManager.MutedBrush,
                        FontSize = 11,
                        FontStyle = FontStyles.Italic
                    }
                };
            }
            else if (node.IsDirectory)
            {
                item = new TreeViewItem
                {
                    Header = CreateArchiveHeader(node.Name, node.Name, node.Size, true, false, node.Modified),
                    IsExpanded = expand,
                    Tag = node
                };
                BuildArchiveItems(node.Children, item, expand);
            }
            else
            {
                item = new TreeViewItem
                {
                    Header = CreateArchiveHeader(node.Name, node.Name, node.Size, false, false, node.Modified),
                    Tag = node
                };
            }
            parent.Items.Add(item);
        }
    }

    private static ArchiveBuildResult BuildArchiveTree(string path, string archiveName, long archiveLength, int maxEntries, CancellationToken token)
    {
        var root = new ArchiveNode
        {
            IsRoot = true,
            IsDirectory = true,
            Name = archiveName,
            Size = archiveLength
        };

        var nodeMap = new Dictionary<string, ArchiveNode>(StringComparer.OrdinalIgnoreCase)
        {
            { "", root }
        };

        int count = 0;
        int fileCount = 0;

        using (var stream = File.OpenRead(path))
        using (var reader = ReaderFactory.OpenReader(stream))
        {
            while (reader.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();

                if (maxEntries > 0 && count >= maxEntries)
                {
                    root.Children.Add(new ArchiveNode { TruncatedAfter = maxEntries });
                    break;
                }

                var entry = reader.Entry;
                var rawKey = entry.Key ?? string.Empty;
                var fullKey = rawKey.Replace('\\', '/').Trim('/');
                if (string.IsNullOrEmpty(fullKey)) continue;

                var parts = fullKey.Split('/');
                string currentPath = "";
                ArchiveNode parentNode = root;

                for (int i = 0; i < parts.Length; i++)
                {
                    var part = parts[i];
                    if (string.IsNullOrEmpty(part)) continue;

                    var isLast = (i == parts.Length - 1);
                    var nodeKey = string.IsNullOrEmpty(currentPath) ? part : $"{currentPath}/{part}";

                    if (!nodeMap.TryGetValue(nodeKey, out var node))
                    {
                        node = new ArchiveNode { Name = part, FullKey = nodeKey };
                        if (isLast && !entry.IsDirectory)
                        {
                            node.IsDirectory = false;
                            node.Size = entry.Size;
                            try { node.Modified = entry.LastModifiedTime ?? default; } catch { }
                        }
                        else
                        {
                            node.IsDirectory = true;
                        }
                        parentNode.Children.Add(node);
                        nodeMap[nodeKey] = node;
                    }

                    parentNode = node;
                    currentPath = nodeKey;
                }

                count++;
                if (!entry.IsDirectory) fileCount++;
            }
        }

        return new ArchiveBuildResult
        {
            Root = root,
            FileCount = fileCount,
            ArchiveSize = archiveLength
        };
    }

    // --- Предпросмотр файлов внутри архива ---
    private static TreeViewItem? FindTreeViewItem(DependencyObject? source)
    {
        var element = source;
        while (element != null && element is not TreeViewItem)
            element = VisualTreeHelper.GetParent(element);
        return element as TreeViewItem;
    }

    private void ArchiveTree_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var item = FindTreeViewItem(e.OriginalSource as DependencyObject);
        if (ReferenceEquals(item, _hoveredArchiveItem)) return;

        if (_hoveredArchiveItem != null)
            _hoveredArchiveItem.ClearValue(BackgroundProperty);
        _hoveredArchiveItem = item;
        if (_hoveredArchiveItem != null)
            _hoveredArchiveItem.Background = ArchiveHoverBrush;
    }

    private void ArchiveTree_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_hoveredArchiveItem != null)
        {
            _hoveredArchiveItem.ClearValue(BackgroundProperty);
            _hoveredArchiveItem = null;
        }
    }

    private void ArchiveTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var item = FindTreeViewItem(e.OriginalSource as DependencyObject);
        if (item == null || item.Tag is not ArchiveNode node || string.IsNullOrEmpty(node.FullKey)) return;
        if (node.IsDirectory)
        {
            item.IsExpanded = !item.IsExpanded;
            e.Handled = true;
            return;
        }
        if (!string.IsNullOrEmpty(CurrentFilePath))
        {
            e.Handled = true;
            _ = OpenArchiveEntryAsync(CurrentFilePath, node.FullKey, node.Name);
        }
    }

    private void ArchiveTree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var item = FindTreeViewItem(e.OriginalSource as DependencyObject);
        if (item?.Tag is not ArchiveNode node || node.IsDirectory || string.IsNullOrEmpty(node.FullKey))
        {
            e.Handled = true;
            return;
        }
        if (string.IsNullOrEmpty(CurrentFilePath)) { e.Handled = true; return; }
        string archivePath = CurrentFilePath!;
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        var openItem = new MenuItem { Header = Localization.Get("Open") };
        openItem.Click += (_, _) => _ = OpenArchiveEntryAsync(archivePath, node.FullKey, node.Name);
        menu.Items.Add(openItem);
        var extractItem = new MenuItem { Header = Localization.Get("Extract") };
        extractItem.Click += (_, _) => _ = ExtractArchiveEntryWithDialogAsync(archivePath, node.FullKey, node.Name);
        menu.Items.Add(extractItem);
        menu.PlacementTarget = ArchiveTree;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void FolderList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element != null && element is not ListBoxItem)
            element = VisualTreeHelper.GetParent(element);
        if (element is not ListBoxItem item || item.DataContext is not FolderEntry entry ||
            string.IsNullOrEmpty(entry.ArchivePath) || string.IsNullOrEmpty(entry.ArchiveEntryKey))
        {
            e.Handled = true;
            return;
        }
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        var extractItem = new MenuItem { Header = Localization.Get("Extract") };
        extractItem.Click += (_, _) => _ = ExtractArchiveEntryWithDialogAsync(
            entry.ArchivePath!, entry.ArchiveEntryKey!, entry.DisplayName);
        menu.Items.Add(extractItem);
        menu.PlacementTarget = FolderList;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private async Task ExtractArchiveEntryWithDialogAsync(string archivePath, string entryKey, string displayName)
    {
        try
        {
            string fileName = Path.GetFileName((displayName ?? "").Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "file";
            foreach (char c in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Localization.Get("ExtractDialogTitle"),
                FileName = fileName,
                Filter = "All files (*.*)|*.*",
                OverwritePrompt = true
            };
            bool? ok = IsVisible ? dialog.ShowDialog(this) : dialog.ShowDialog();
            if (ok != true) return;
            await ArchiveEntryExtractor.ExtractEntryAsync(archivePath, entryKey, dialog.FileName, 0, CancellationToken.None);
            FileInfoText.Text = string.Format(Localization.Get("ExtractDone"), dialog.FileName);
        }
        catch (Exception ex)
        {
            AppLog.Error("ExtractArchiveEntry", ex);
            Dispatcher.Invoke(() => ShowError(Localization.Get("InfoArchive"), ex.Message));
        }
    }

    private async Task OpenArchiveEntryAsync(string archivePath, string entryKey, string displayName)
    {
        try
        {
            string fileName = System.IO.Path.GetFileName((displayName ?? "").Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "file";
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PeekScopeOpen", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string dest = System.IO.Path.Combine(tempDir, fileName);
            await ArchiveEntryExtractor.ExtractEntryAsync(archivePath, entryKey, dest, 0, CancellationToken.None);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dest,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("OpenArchiveEntry", ex);
            Dispatcher.Invoke(() => ShowError(Localization.Get("InfoArchive"), ex.Message));
        }
    }

    public ArchiveItemRef? GetArchiveItemUnderCursor()
    {
        if (!_isArchiveContent) return null;
        try
        {
            var pos = Mouse.GetPosition(ArchiveTree);
            var element = ArchiveTree.InputHitTest(pos) as DependencyObject;
            while (element != null && element is not TreeViewItem)
                element = VisualTreeHelper.GetParent(element);

            if (element is TreeViewItem item && item.Tag is ArchiveNode node && !string.IsNullOrEmpty(node.FullKey))
            {
                return new ArchiveItemRef
                {
                    FullKey = node.FullKey,
                    Name = node.Name,
                    IsDirectory = node.IsDirectory,
                    Size = node.Size
                };
            }
        }
        catch { }
        return null;
    }

    private sealed class ArchiveFolderBuildResult
    {
        public List<FolderEntry> Entries = new();
        public bool Truncated;
    }

    private static ArchiveFolderBuildResult BuildArchiveFolderEntries(string archivePath, string prefix, CancellationToken token)
    {
        var result = new ArchiveFolderBuildResult();
        try
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(SettingsManager.Current.Language);
            System.Threading.Thread.CurrentThread.CurrentUICulture = culture;
            System.Threading.Thread.CurrentThread.CurrentCulture = culture;
        }
        catch { }

        prefix = ArchiveEntryExtractor.NormalizeKey(prefix);
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<(string Name, long Size, DateTime Modified)>();

        try
        {
            using var stream = File.OpenRead(archivePath);
            using var reader = ReaderFactory.OpenReader(stream);
            while (reader.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();
                var entry = reader.Entry;
                string full = ArchiveEntryExtractor.NormalizeKey(entry.Key);
                if (full.Length == 0) continue;

                if (prefix.Length > 0)
                {
                    if (!full.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)) continue;
                    full = full.Substring(prefix.Length + 1);
                }
                if (full.Length == 0) continue;

                int slash = full.IndexOf('/');
                if (slash >= 0)
                {
                    if (dirs.Count + files.Count < MaxFolderEntries)
                        dirs.Add(full.Substring(0, slash));
                }
                else if (!entry.IsDirectory)
                {
                    if (dirs.Count + files.Count < MaxFolderEntries)
                    {
                        DateTime modified = default;
                        try { modified = entry.LastModifiedTime ?? default; } catch { }
                        files.Add((full, entry.Size, modified));
                    }
                }

                if (dirs.Count + files.Count > MaxFolderEntries)
                {
                    result.Truncated = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var sortedDirs = dirs.OrderBy(x => x, comparer).Take(MaxFolderEntries).ToList();
        files.Sort((a, b) => comparer.Compare(a.Name, b.Name));

        foreach (var d in sortedDirs)
        {
            token.ThrowIfCancellationRequested();
            result.Entries.Add(new FolderEntry
            {
                Name = d,
                DisplayName = d + "/",
                FullPath = "",
                IsDirectory = true,
                Icon = ShellIcons.GetIcon(d, true)
            });
        }

        foreach (var f in files)
        {
            if (result.Entries.Count >= MaxFolderEntries)
            {
                result.Truncated = true;
                break;
            }
            token.ThrowIfCancellationRequested();
            result.Entries.Add(new FolderEntry
            {
                Name = f.Name,
                DisplayName = f.Name,
                FullPath = "",
                IsDirectory = false,
                Size = f.Size,
                SizeText = FormatFileSize(f.Size),
                Modified = f.Modified,
                ModifiedText = f.Modified == default ? "" : f.Modified.ToString("dd.MM.yyyy HH:mm"),
                ArchivePath = archivePath,
                ArchiveEntryKey = string.IsNullOrEmpty(prefix) ? f.Name : prefix + "/" + f.Name,
                Icon = ShellIcons.GetIcon(f.Name, false)
            });
        }

        return result;
    }

    public bool ShowArchiveFolderAtCursor(string archivePath, string folderPrefix, string displayName, int cursorX, int cursorY)
    {
        CurrentFilePath = archivePath;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;

        ClearPreviewContent();
        DisplayFileName = displayName;
        Width = _baseWindowWidth;
        Height = _baseWindowHeight;

        _ = ShowArchiveFolderContentAsync(archivePath, folderPrefix, token);

        CalculatePosition(cursorX, cursorY);
        if (Visibility != Visibility.Visible)
            Visibility = Visibility.Visible;
        Topmost = true;
        ForceTopmost();
        return true;
    }

    private async Task ShowArchiveFolderContentAsync(string archivePath, string prefix, CancellationToken token)
    {
        try
        {
            _isArchiveContent = false;
            _isFolderContent = false;
            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;
                PreviewImage.Visibility = Visibility.Collapsed;
                PreviewVideo.Visibility = Visibility.Collapsed;
#if EXTENDED
                if (_vlcVideoView != null) _vlcVideoView.Visibility = Visibility.Collapsed;
#endif
                AudioPanel.Visibility = Visibility.Collapsed;
                TextScroll.Visibility = Visibility.Collapsed;
                CodeEditor.Visibility = Visibility.Collapsed;
                MarkdownViewer.Visibility = Visibility.Collapsed;
                FontScroll.Visibility = Visibility.Collapsed;
                ArchiveTree.Visibility = Visibility.Collapsed;
                FolderList.ItemsSource = null;
                FolderList.Visibility = Visibility.Collapsed;
                FolderHeader.Visibility = Visibility.Collapsed;
                FolderEmptyText.Visibility = Visibility.Collapsed;
                FileInfoText.Text = $"{Localization.Get("InfoArchive")} {Localization.Get("InfoLoading")}";
            });

            var result = await Task.Run(() => BuildArchiveFolderEntries(archivePath, prefix, token), token);
            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;
                _folderAllEntries = result.Entries;
                _isUpdatingFolderView = true;
                TxtFolderFilter.Text = string.Empty;
                _isUpdatingFolderView = false;
                FolderList.ItemsSource = result.Entries;
                bool empty = result.Entries.Count == 0;
                FolderList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
                FolderEmptyText.Text = Localization.Get("InfoFolderEmpty");
                FolderEmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
                FileInfoText.Text = result.Truncated
                    ? string.Format(Localization.Get("InfoFolderTruncated"), result.Entries.Count, result.Entries.Count)
                    : $"{Localization.Get("InfoArchive")} {result.Entries.Count}";
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowErrorDeferred(Localization.Get("InfoArchive"), ex.Message, token);
        }
    }

    private void CleanupOwnedTempDirectory()
    {
        var dir = OwnedTempDirectory;
        OwnedTempDirectory = null;
        if (!string.IsNullOrEmpty(dir))
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // --- Обработка открытия медиа: размер окна/информация/запуск воспроизведения ---
    private void OnMediaOpened(object? sender, RoutedEventArgs e)
    {
        if (PreviewVideo.Visibility == Visibility.Visible && !string.IsNullOrEmpty(_currentVideoPath))
        {
            // Подгоняем размер окна до запуска Play. Позицию окна здесь НЕ меняем:
            // любой SetWindowPos/перемещение после MediaOpened (даже до Play) вызывает
            // «замирание» видео на несколько секунд. Уменьшение размера с тем же
            // левым верхним углом не выводит окно за пределы экрана.
            try
            {
                if (PreviewVideo.NaturalVideoWidth > 0 && PreviewVideo.NaturalVideoHeight > 0 &&
                    (SettingsManager.Current.AutoSizeToContent || SettingsManager.Current.UseMinimalFrame))
                {
                    if (SettingsManager.Current.AutoSizeToContent)
                        AdjustWindowToContent(PreviewVideo.NaturalVideoWidth, PreviewVideo.NaturalVideoHeight);
                    else
                        AdjustWindowToContentWithMinimalFrame(PreviewVideo.NaturalVideoWidth, PreviewVideo.NaturalVideoHeight);
                }
            }
            catch { }

            try
            {
                var fi = new FileInfo(_currentVideoPath);
                string duration = FormatDuration(PreviewVideo.NaturalDuration.TimeSpan);
                FileInfoText.Text = $"{Localization.Get("InfoVideo")} {PreviewVideo.NaturalVideoWidth}x{PreviewVideo.NaturalVideoHeight} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)} | {Localization.Get("InfoDuration")} {duration}";
            }
            catch { }

            if (_playWhenOpened)
            {
                _playWhenOpened = false;
                PreviewVideo.IsMuted = _videoMuted;
                PreviewVideo.Volume = SettingsManager.Current.VideoVolume / 100.0;
                PreviewVideo.SpeedRatio = _videoSpeed;
                PreviewVideo.Play();
                _videoIsPlaying = true;
                UpdateVideoPlayButton();
            }
        }
        else if (AudioPanel.Visibility == Visibility.Visible && !string.IsNullOrEmpty(_currentAudioPath))
        {
            try
            {
                if (PreviewVideo.NaturalDuration.HasTimeSpan)
                {
                    var durationTs = PreviewVideo.NaturalDuration.TimeSpan;
                    var fi = new FileInfo(_currentAudioPath);
                    string duration = FormatDuration(durationTs);
                    double bitrate = durationTs.TotalSeconds > 0
                        ? (fi.Length * 8.0) / durationTs.TotalSeconds / 1000.0
                        : 0;
                    FileInfoText.Text = $"{Localization.Get("InfoAudio")} {bitrate:0} {Localization.Get("InfoBitrate")} | {Localization.Get("InfoWeight")} {FormatFileSize(fi.Length)} | {Localization.Get("InfoDuration")} {duration}";
                }
            }
            catch { }
        }
    }

    // --- Вспомогательные методы ---
    private static string FormatFileSize(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] suffixes = 
        { 
            Localization.Get("SizeByte"), 
            Localization.Get("SizeKb"), 
            Localization.Get("SizeMb"), 
            Localization.Get("SizeGb"), 
            Localization.Get("SizeTb") 
        };
        int counter = 0;
        double number = bytes;
        while (Math.Round(number / 1024) >= 1 && counter < suffixes.Length - 1)
        {
            number /= 1024;
            counter++;
        }
        return $"{number:0.##} {suffixes[counter]}";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        return $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}";
    }

    private void AdjustWindowToContent(double contentWidth, double contentHeight)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double contentDpiWidth = contentWidth / dpi.DpiScaleX;
        double contentDpiHeight = contentHeight / dpi.DpiScaleY;

        if (contentDpiWidth < _baseWindowWidth) Width = contentDpiWidth;
        if (contentDpiHeight < _baseWindowHeight) Height = contentDpiHeight;
    }

    private void AdjustWindowToContentWithMinimalFrame(double contentWidth, double contentHeight)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        
        double contentDpiWidth = contentWidth / dpi.DpiScaleX;
        double contentDpiHeight = contentHeight / dpi.DpiScaleY;

        double targetWidth = contentDpiWidth;
        double targetHeight = contentDpiHeight;

        if (contentDpiWidth > _baseWindowWidth || contentDpiHeight > _baseWindowHeight)
        {
            double scaleX = _baseWindowWidth / contentDpiWidth;
            double scaleY = _baseWindowHeight / contentDpiHeight;
            double scale = Math.Min(scaleX, scaleY);

            targetWidth = contentDpiWidth * scale;
            targetHeight = contentDpiHeight * scale;
        }

        Width = targetWidth + (FramePadding * 2);
        Height = targetHeight + (FramePadding * 2);
    }

    private void OnAudioMediaEnded(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_currentVideoPath))
        {
            _videoIsPlaying = false;
            UpdateVideoPlayButton();
            UpdateVideoPosition();
            return;
        }
        _isAudioPlaying = false;
        UpdateAudioButton();
    }

    private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        if (PreviewVideo.Source == null) return;
        _isAudioPlaying = false;
        _playWhenOpened = false;

        string? details = e.ErrorException?.Message;
        if (PreviewVideo.Visibility == Visibility.Visible && !string.IsNullOrEmpty(_currentVideoPath))
            ShowError(Localization.Get("InfoVideo"), details);
        else if (AudioPanel.Visibility == Visibility.Visible && !string.IsNullOrEmpty(_currentAudioPath))
            ShowError(Localization.Get("InfoAudio"), details);
    }

    private void BtnAudioPlayPause_Click(object sender, RoutedEventArgs e)
    {
#if EXTENDED
        if (_vlcPlayer == null || _vlcMedia == null || _vlcPlayPending) return;

        if (_isAudioPlaying)
        {
            _vlcPlayer.SetPause(true);
            _isAudioPlaying = false;
        }
        else
        {
            if (_vlcEnded)
            {
                _vlcEnded = false;
                _vlcPlayer.Play(_vlcMedia);
            }
            else
            {
                _vlcPlayer.SetPause(false);
            }
            _isAudioPlaying = true;
        }
        UpdateAudioButton();
#else
        if (PreviewVideo.Source == null) return;

        if (_isAudioPlaying)
        {
            PreviewVideo.Pause();
            _isAudioPlaying = false;
        }
        else
        {
            PreviewVideo.Play();
            _isAudioPlaying = true;
        }
        UpdateAudioButton();
#endif
    }

    private void UpdateAudioButton()
    {
        BtnAudioPlayPause.Content = _isAudioPlaying ? "⏸" : "▶";
        AudioStatus.Text = _isAudioPlaying ? Localization.Get("AudioPlaying") : Localization.Get("AudioPaused");
    }

    /// <summary>
    /// Позиционирует окно в физических пикселях экрана (корректно при PerMonitorV2 DPI).
    /// </summary>
    private void CalculatePosition(int physicalX, int physicalY)
    {
        var monitorDpi = GetDpiForPoint(physicalX, physicalY);

        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(physicalX, physicalY));
        var workArea = screen.WorkingArea;

        double windowPixelWidth = Width * monitorDpi.ScaleX;
        double windowPixelHeight = Height * monitorDpi.ScaleY;

        const double offsetDip = 20;
        double offsetX = offsetDip * monitorDpi.ScaleX;
        double offsetY = offsetDip * monitorDpi.ScaleY;

        double targetLeft = physicalX + offsetX;
        double targetTop = physicalY + offsetY;

        if (targetLeft + windowPixelWidth > workArea.Right) targetLeft = physicalX - windowPixelWidth - offsetX;
        if (targetTop + windowPixelHeight > workArea.Bottom) targetTop = physicalY - windowPixelHeight - offsetY;

        if (targetLeft < workArea.Left) targetLeft = workArea.Left;
        if (targetTop < workArea.Top) targetTop = workArea.Top;
        if (targetLeft + windowPixelWidth > workArea.Right) targetLeft = Math.Max(workArea.Left, workArea.Right - windowPixelWidth);
        if (targetTop + windowPixelHeight > workArea.Bottom) targetTop = Math.Max(workArea.Top, workArea.Bottom - windowPixelHeight);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(targetLeft), (int)Math.Round(targetTop), 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        else
        {
            Left = targetLeft / monitorDpi.ScaleX;
            Top = targetTop / monitorDpi.ScaleY;
        }
    }

    public void HidePreview()
    {
        _loadCts?.Cancel();
        CurrentFilePath = null;
        ClearPreviewContent();
        Visibility = Visibility.Collapsed;
    }

    private struct MonitorDpi { public double ScaleX; public double ScaleY; }

    private MonitorDpi GetDpiForPoint(int x, int y)
    {
        try
        {
            var point = new POINT { X = x, Y = y };
            var monitor = MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST);
            if (GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0)
                return new MonitorDpi { ScaleX = dpiX / 96.0, ScaleY = dpiY / 96.0 };
        }
        catch { }
        var dpi = VisualTreeHelper.GetDpi(this);
        return new MonitorDpi { ScaleX = dpi.DpiScaleX, ScaleY = dpi.DpiScaleY };
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("Shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }
}
