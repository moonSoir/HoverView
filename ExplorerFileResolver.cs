// Based on ExplorerFileResolver.cs from HoverPeek
// Copyright (c) 2026 kyosora, licensed under MIT.
// Modifications Copyright (c) 2026 zes / moonSoir.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

#nullable enable

namespace PeekScope.Core.FileResolver;

public sealed class ExplorerFileResolver : IDisposable
{
    // --- Выделенный STA-поток для UIA/COM ---
    // Все вызовы ResolveFileAtPoint выполняются последовательно на одном потоке,
    // поэтому кэш и COM-объекты не требуют дополнительной синхронизации.
    private readonly BlockingCollection<ResolveRequest> _queue = new();
    private readonly Thread _worker;
    private bool _disposed;

    private sealed class ResolveRequest
    {
        public int X;
        public int Y;
        public CancellationToken Token;
        public TaskCompletionSource<string?> Tcs = null!;
    }

    public ExplorerFileResolver()
    {
        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "PeekScope.FileResolver"
        };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();
    }

    private void WorkerLoop()
    {
        try
        {
            foreach (var req in _queue.GetConsumingEnumerable())
            {
                if (req.Token.IsCancellationRequested)
                {
                    req.Tcs.TrySetCanceled(req.Token);
                    continue;
                }

                string? result = null;
                try
                {
                    result = ResolveFileAtPoint(req.X, req.Y);
                }
                catch (Exception ex)
                {
                    Log($"Worker resolve exception: {ex.GetType().Name}: {ex.Message}");
                }
                req.Tcs.TrySetResult(result);
            }
        }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Асинхронно определяет файл под точкой. Выполняется на выделенном STA-потоке.
    /// </summary>
    public Task<string?> ResolveFileAtPointAsync(int screenX, int screenY, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromResult<string?>(null);
        if (_disposed) return Task.FromResult<string?>(null);

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var req = new ResolveRequest { X = screenX, Y = screenY, Token = ct, Tcs = tcs };
        try
        {
            _queue.Add(req, ct);
        }
        catch (Exception)
        {
            tcs.TrySetResult(null);
        }
        return tcs.Task;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _queue.CompleteAdding(); } catch { }
        _queue.Dispose();
    }

    private IntPtr _cachedTabHandle;
    private string? _cachedFolderPath;
    private DateTime _cachedAt;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(3);

    // Кэш проверки папок на наличие поддерживаемых файлов
    private static readonly Dictionary<string, (bool HasSupported, DateTime Timestamp)> _folderCache = new();
    private static readonly HashSet<string> _pendingFolders = new();
    private static readonly object _folderCacheLock = new();
    private static readonly TimeSpan FolderCacheTtl = TimeSpan.FromSeconds(10);

    // --- Win32 API ---

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    private const uint GA_ROOT = 2;
    private const uint GW_CHILD = 5;
    private const uint GW_HWNDNEXT = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    // --- COM interop для IShellBrowser ---

    [ComImport]
    [Guid("6d5140c1-7436-11ce-8034-00aa006009fa")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ComServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(ref Guid guidService, ref Guid riid);
    }

    [ComImport]
    [Guid("000214e2-0000-0000-c000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        IntPtr GetWindow();
    }

    // --- Логирование ---

    private static void Log(string msg)
    {
        Debug.WriteLine($"[ExplorerFileResolver] {msg}");
        Console.WriteLine($"[ExplorerFileResolver] {msg}");
    }

    // --- Основная логика ---

    private string? ResolveFileAtPoint(int screenX, int screenY)
    {
        Log($"=== ResolveFileAtPoint({screenX}, {screenY}) ===");
        try
        {
            var hwndUnderCursor = WindowFromPoint(new POINT { X = screenX, Y = screenY });
            Log($"WindowFromPoint -> HWND=0x{hwndUnderCursor.ToInt64():X}");
            if (hwndUnderCursor == IntPtr.Zero) { Log("FAIL: hwndUnderCursor == 0"); return null; }

            var rootHwnd = GetAncestor(hwndUnderCursor, GA_ROOT);
            Log($"GetAncestor(GA_ROOT) -> HWND=0x{rootHwnd.ToInt64():X}");

            var className = GetWindowClass(rootHwnd);
            Log($"Root class = '{className}'");

            bool isDesktop = IsDesktopWindow(rootHwnd);
            bool isExplorer = className == "CabinetWClass" || className == "ExploreWClass";
            if (!isExplorer && !(isDesktop && SettingsManager.Current.PreviewDesktop))
            {
                Log("FAIL: не Проводник и не рабочий стол (или предпросмотр рабочего стола выключен)");
                return null;
            }

            var activeTabHwnd = isDesktop ? rootHwnd : GetActiveTabHwnd(rootHwnd);
            Log($"ActiveTab HWND=0x{activeTabHwnd.ToInt64():X} (root=0x{rootHwnd.ToInt64():X}, desktop={isDesktop})");

            var point = new System.Windows.Point(screenX, screenY);
            var element = AutomationElement.FromPoint(point);
            if (element == null) { Log("FAIL: AutomationElement.FromPoint == null"); return null; }
            Log($"Element under point: Name='{element.Current.Name}', " +
                $"ControlType={element.Current.ControlType.ProgrammaticName}, " +
                $"ClassName='{element.Current.ClassName}', " +
                $"NativeWindowHandle=0x{element.Current.NativeWindowHandle:X}");

            var fileElement = FindFileListItem(element, activeTabHwnd, isDesktop);
            if (fileElement == null) { Log("FAIL: FindFileListItem == null"); return null; }

            var fileName = fileElement.Current.Name;
            Log($"FileName = '{fileName}'");
            if (string.IsNullOrWhiteSpace(fileName)) { Log("FAIL: fileName пустой"); return null; }

            if (isDesktop)
            {
                var desktopPath = ResolveDesktopPath(fileName);
                Log($"Desktop full path = '{desktopPath}'");
                return desktopPath;
            }

            var folderPath = GetCurrentExplorerFolderCached(rootHwnd, activeTabHwnd);
            Log($"FolderPath = '{folderPath}'");

            if (string.IsNullOrEmpty(folderPath))
            {
                // Виртуальные пространства (например, Корзина): пробуем найти реальный файл $R.
                var recycled = RecycleBinHelper.FindPhysicalPath(fileName);
                Log($"Recycle fallback (empty folder): '{recycled}'");
                return recycled;
            }

            var fullPath = Path.Combine(folderPath, fileName);
            bool exists = File.Exists(fullPath) || Directory.Exists(fullPath);
            if (!exists && RecycleBinHelper.IsRecycleBinPath(folderPath))
            {
                var recycled = RecycleBinHelper.FindPhysicalPath(fileName);
                Log($"Recycle fallback: '{recycled}'");
                if (recycled != null) return recycled;
            }
            Log($"FullPath = '{fullPath}', exists={exists}");
            return exists ? fullPath : null;
        }
        catch (ElementNotAvailableException ex) { Log($"ElementNotAvailableException: {ex.Message}"); return null; }
        catch (Exception ex) { Log($"Exception: {ex.GetType().Name}: {ex.Message}"); return null; }
    }

    /// <summary>
    /// Проверяет (с кэшем), есть ли в папке файлы с поддерживаемыми расширениями.
    /// Возвращает true/false, если результат известен, или null, если проверка ещё идёт.
    /// </summary>
    public bool? FolderHasSupportedFiles(string folderPath, List<string> supportedExtensions)
    {
        if (string.IsNullOrEmpty(folderPath)) return null;

        lock (_folderCacheLock)
        {
            if (_folderCache.TryGetValue(folderPath, out var cached) &&
                DateTime.UtcNow - cached.Timestamp < FolderCacheTtl)
            {
                return cached.HasSupported;
            }

            // Проверка этой папки уже идёт в фоне — не плодим задачи.
            if (_pendingFolders.Contains(folderPath))
                return null;
            _pendingFolders.Add(folderPath);
        }

        // Запускаем проверку в фоне
        _ = Task.Run(() =>
        {
            bool hasSupported = false;
            try
            {
                var exts = new HashSet<string>(supportedExtensions, StringComparer.OrdinalIgnoreCase);
                foreach (var file in Directory.EnumerateFiles(folderPath))
                {
                    var ext = Path.GetExtension(file);
                    if (exts.Contains(ext))
                    {
                        hasSupported = true;
                        break;
                    }
                }
            }
            catch { }

            lock (_folderCacheLock)
            {
                _folderCache[folderPath] = (hasSupported, DateTime.UtcNow);
                _pendingFolders.Remove(folderPath);
            }
        });

        return null;
    }

    // --- Вспомогательные методы ---

    private static string GetWindowClass(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static IntPtr GetActiveTabHwnd(IntPtr explorerHwnd)
    {
        Log($"  GetActiveTabHwnd: перебор дочерних окон 0x{explorerHwnd.ToInt64():X} в Z-порядке");
        var child = GetWindow(explorerHwnd, GW_CHILD);
        int idx = 0;
        while (child != IntPtr.Zero)
        {
            var cls = GetWindowClass(child);
            Log($"    child[{idx}] HWND=0x{child.ToInt64():X} class='{cls}'");
            if (cls == "ShellTabWindowClass")
            {
                Log($"    -> активная вкладка = 0x{child.ToInt64():X}");
                return child;
            }
            child = GetWindow(child, GW_HWNDNEXT);
            idx++;
        }
        Log("    -> ShellTabWindowClass не найден, возвращаем исходный HWND (Win10?)");
        return explorerHwnd;
    }

    private static bool IsDesktopWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var cls = GetWindowClass(hwnd);
        return cls == "Progman" || cls == "WorkerW" || cls == "SHELLDLL_DefView";
    }

    private static string? ResolveDesktopPath(string fileName)
    {
        var candidates = new List<string>();
        try
        {
            string p = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrWhiteSpace(p)) candidates.Add(p);
        }
        catch { }
        try
        {
            string p = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            if (!string.IsNullOrWhiteSpace(p)) candidates.Add(p);
        }
        catch { }

        foreach (var dir in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string full = Path.Combine(dir, fileName);
                if (File.Exists(full) || Directory.Exists(full)) return full;
            }
            catch { }
        }
        return null;
    }

    private static AutomationElement? FindFileListItem(AutomationElement element, IntPtr activeTabHwnd, bool isDesktop = false)
    {
        Log("  FindFileListItem: поднимаемся по дереву UIA");
        var walker = TreeWalker.ControlViewWalker;
        var current = element;

        for (int i = 0; i < 8 && current != null; i++)
        {
            var controlType = current.Current.ControlType;
            var name = current.Current.Name;
            var cls = current.Current.ClassName;
            int nativeHwndRaw = current.Current.NativeWindowHandle;
            Log($"    [{i}] type={controlType.ProgrammaticName}, name='{name}', class='{cls}', nativeHWND=0x{nativeHwndRaw:X}");

            if (controlType == ControlType.ListItem || controlType == ControlType.DataItem)
            {
                Log($"    [{i}] -> это ListItem/DataItem, проверяем принадлежность вкладке");
                if (nativeHwndRaw != 0)
                {
                    var elementHwnd = new IntPtr(nativeHwndRaw);
                    var elementRoot = GetAncestor(elementHwnd, GA_ROOT);
                    bool rootEqual = elementRoot == activeTabHwnd || (isDesktop && IsDesktopWindow(elementRoot));
                    Log($"      elementRoot=0x{elementRoot.ToInt64():X}, activeTab=0x{activeTabHwnd.ToInt64():X}, rootEqual={rootEqual}");
                    if (!rootEqual)
                    {
                        Log("      -> не наша вкладка, идём выше");
                        current = walker.GetParent(current);
                        continue;
                    }
                }
                else
                {
                    Log("      nativeHWND == 0, пропускаем проверку HWND");
                }

                var parent = walker.GetParent(current);
                int depth = 0;
                while (parent != null && depth < 5)
                {
                    var cn = parent.Current.ClassName;
                    Log($"      parent[{depth}] class='{cn}'");
                    if (cn == "UIItemsView" || cn == "DirectUIHWND" ||
                        cn == "ShellView" || cn == "SHELLDLL_DefView" ||
                        (isDesktop && (cn == "SysListView32" || cn == "Progman" || cn == "WorkerW")))
                    {
                        Log($"      -> найден родитель '{cn}', возвращаем ListItem");
                        return current;
                    }
                    parent = walker.GetParent(parent);
                    depth++;
                }
                Log("      -> ни один родитель не подошёл, идём выше");
            }
            current = walker.GetParent(current);
        }
        Log("  FindFileListItem: не нашли");
        return null;
    }

    private string? GetCurrentExplorerFolderCached(IntPtr explorerHwnd, IntPtr activeTabHwnd)
    {
        if (activeTabHwnd == _cachedTabHandle &&
            _cachedFolderPath != null &&
            DateTime.UtcNow - _cachedAt < CacheTtl)
        {
            Log($"  кэш попадание (tab=0x{activeTabHwnd.ToInt64():X}): '{_cachedFolderPath}'");
            return _cachedFolderPath;
        }

        Log($"  кэш промах (tab=0x{activeTabHwnd.ToInt64():X}, prev=0x{_cachedTabHandle.ToInt64():X})");
        string? folderPath = null;

        if (activeTabHwnd != IntPtr.Zero)
        {
            Log($"  пробуем COM через IShellBrowser (targetTab=0x{activeTabHwnd.ToInt64():X})");
            folderPath = GetFolderPathViaComByTabHwnd(activeTabHwnd);
            Log($"  COM via IShellBrowser -> '{folderPath}'");
        }

        if (folderPath == null && activeTabHwnd != explorerHwnd && activeTabHwnd != IntPtr.Zero)
        {
            Log($"  fallback: UIA от активной вкладки 0x{activeTabHwnd.ToInt64():X}");
            folderPath = GetFolderPathViaUIAFromTab(activeTabHwnd);
            Log($"  UIA from tab -> '{folderPath}'");
        }

        if (folderPath != null)
        {
            _cachedTabHandle = activeTabHwnd;
            _cachedFolderPath = folderPath;
            _cachedAt = DateTime.UtcNow;
        }
        return folderPath;
    }

    private static string? GetFolderPathViaComByTabHwnd(IntPtr targetTabHwnd)
    {
        var sidTopLevelBrowser = new Guid("4c96be40-915c-11cf-99d3-00aa004ae837");
        var iidShellBrowser = new Guid("000214e2-0000-0000-c000-000000000046");

        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) { Log("    COM: Shell.Application не найден"); return null; }
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) { Log("    COM: Activator вернул null"); return null; }

            var windows = shell.Windows();
            Log($"    COM: всего окон {windows.Count}");

            for (int i = 0; i < windows.Count; i++)
            {
                dynamic? window = windows.Item(i);
                if (window == null) continue;

                try
                {
                    IShellBrowser? shellBrowser = null;
                    try
                    {
                        var sp = (ComServiceProvider)window;
                        object sbObj = sp.QueryService(ref sidTopLevelBrowser, ref iidShellBrowser);
                        shellBrowser = sbObj as IShellBrowser;
                    }
                    catch (Exception ex)
                    {
                        Log($"    COM[{i}] QueryService failed: {ex.Message}");
                        continue;
                    }

                    if (shellBrowser == null)
                    {
                        Log($"    COM[{i}] shellBrowser == null");
                        continue;
                    }

                    IntPtr tabHwnd = shellBrowser.GetWindow();
                    Log($"    COM[{i}] tabHwnd=0x{tabHwnd.ToInt64():X}, target=0x{targetTabHwnd.ToInt64():X}");

                    if (tabHwnd == targetTabHwnd)
                    {
                        string url = window.LocationURL;
                        Log($"    COM[{i}] MATCH! LocationURL={url}");
                        if (url.StartsWith("file:///"))
                            return new Uri(url).LocalPath;
                        return window.Document?.Folder?.Self?.Path;
                    }
                }
                catch (Exception ex)
                {
                    Log($"    COM[{i}] err: {ex.Message}");
                    continue;
                }
            }

            Log("    COM: ни одно окно не совпало по HWND вкладки");
            return null;
        }
        catch (Exception ex)
        {
            Log($"    COM outer err: {ex.Message}");
            return null;
        }
    }

    private static string? GetFolderPathViaUIAFromTab(IntPtr tabHwnd)
    {
        try
        {
            var tabElement = AutomationElement.FromHandle(tabHwnd);
            if (tabElement == null) { Log("    UIA: FromHandle == null"); return null; }
            Log($"    UIA: tab element Name='{tabElement.Current.Name}', Class='{tabElement.Current.ClassName}'");

            var addressBar = tabElement.FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "1001"));

            if (addressBar == null) { Log("    UIA: адресная строка (AutomationId=1001) не найдена"); return null; }

                Log($"    UIA: addressBar Name='{addressBar.Current.Name}', Class='{addressBar.Current.ClassName}', " +
            $"Bounds={addressBar.Current.BoundingRectangle}");
            var valuePattern = addressBar.GetCurrentPattern(ValuePattern.Pattern) as ValuePattern;
            var path = valuePattern?.Current.Value;
            Log($"    UIA: ValuePattern.Value = '{path}'");
            return string.IsNullOrEmpty(path) ? null : path;
        }
        catch (Exception ex) { Log($"    UIA err: {ex.Message}"); return null; }
    }
}
