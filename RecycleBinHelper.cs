using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Principal;
using System.Text;

namespace PeekScope;

/// <summary>
/// Сопоставление элементов Корзины Windows с реальными файлами $R и метаданными $I.
/// Основной способ — shell-API (Shell.Application Namespace 10), fallback — разбор $I-файлов.
/// </summary>
public static class RecycleBinHelper
{
    private sealed class RecycleEntry
    {
        public string PhysicalPath = "";
        public string DisplayName = "";
        public string OriginalPath = "";
        public long Size;
        public DateTime DeletedAt;
    }

    private static readonly ConcurrentDictionary<string, RecycleEntry> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static bool IsRecycleBinPath(string? folderPath)
    {
        if (string.IsNullOrEmpty(folderPath)) return false;
        string lower = folderPath.ToLowerInvariant();
        return lower.Contains("recycle") || lower.Contains("корзин") ||
               lower.Contains("645ff040") || lower.StartsWith("shell:recyclebin");
    }

    public static string? FindPhysicalPath(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return null;

        // 1. Shell-API: Namespace(10) — Корзина.
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType != null)
            {
                dynamic? shell = Activator.CreateInstance(shellType);
                if (shell != null)
                {
                    dynamic? rb = shell.Namespace(10);
                    if (rb != null)
                    {
                        dynamic items = rb.Items();
                        int count = items.Count;
                        for (int i = 0; i < count; i++)
                        {
                            dynamic? item = items.Item(i);
                            if (item == null) continue;

                            string name = item.Name as string ?? "";
                            if (!string.Equals(name, displayName, StringComparison.OrdinalIgnoreCase))
                                continue;

                            string path = item.Path as string ?? "";
                            if (string.IsNullOrEmpty(path)) continue;
                            if (!File.Exists(path) && !Directory.Exists(path)) continue;

                            string deletedFrom = "";
                            try { deletedFrom = item.ExtendedProperty("System.Recycle.DeletedFrom") as string ?? ""; } catch { }

                            var entry = new RecycleEntry
                            {
                                PhysicalPath = path,
                                DisplayName = name,
                                OriginalPath = string.IsNullOrEmpty(deletedFrom) ? name : Path.Combine(deletedFrom, name)
                            };
                            Cache[path] = entry;
                            return path;
                        }
                    }
                }
            }
        }
        catch { }

        // 2. Fallback: разбор $I/$R в $Recycle.Bin\<SID>.
        try
        {
            RecycleEntry? best = null;
            foreach (var entry in EnumerateRecycleMetadata())
            {
                if (!string.Equals(entry.DisplayName, displayName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!File.Exists(entry.PhysicalPath) && !Directory.Exists(entry.PhysicalPath))
                    continue;
                if (best == null || entry.DeletedAt > best.DeletedAt) best = entry;
            }

            if (best != null)
            {
                Cache[best.PhysicalPath] = best;
                return best.PhysicalPath;
            }
        }
        catch { }

        return null;
    }

    public static string? GetDisplayName(string physicalPath)
    {
        if (string.IsNullOrEmpty(physicalPath)) return null;
        if (Cache.TryGetValue(physicalPath, out var cached))
            return cached.DisplayName;

        try
        {
            string? dir = Path.GetDirectoryName(physicalPath);
            string name = Path.GetFileName(physicalPath);
            if (string.IsNullOrEmpty(dir) || !name.StartsWith("$R", StringComparison.OrdinalIgnoreCase))
                return null;

            string iPath = Path.Combine(dir, "$I" + name.Substring(2));
            if (!File.Exists(iPath)) return null;

            var parsed = ParseIFile(iPath);
            if (parsed == null) return null;

            var entry = new RecycleEntry
            {
                PhysicalPath = physicalPath,
                DisplayName = parsed.Value.DisplayName,
                OriginalPath = parsed.Value.OriginalPath
            };
            Cache[physicalPath] = entry;
            return entry.DisplayName;
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<RecycleEntry> EnumerateRecycleMetadata()
    {
        string? sid = null;
        try { sid = WindowsIdentity.GetCurrent().User?.Value; } catch { }
        if (string.IsNullOrEmpty(sid)) yield break;

        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); } catch { yield break; }

        foreach (var drive in drives)
        {
            string root;
            try
            {
                if (!drive.IsReady) continue;
                if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) continue;
                root = drive.RootDirectory.FullName;
            }
            catch { continue; }

            string dir = Path.Combine(root, "$Recycle.Bin", sid);
            if (!Directory.Exists(dir)) continue;

            string[] iFiles;
            try { iFiles = Directory.GetFiles(dir, "$I*"); } catch { continue; }

            foreach (var iFile in iFiles)
            {
                var parsed = ParseIFile(iFile);
                if (parsed == null) continue;

                string suffix = Path.GetFileName(iFile).Substring(2);
                string physical = Path.Combine(dir, "$R" + suffix);

                yield return new RecycleEntry
                {
                    PhysicalPath = physical,
                    DisplayName = parsed.Value.DisplayName,
                    OriginalPath = parsed.Value.OriginalPath,
                    Size = parsed.Value.Size,
                    DeletedAt = parsed.Value.DeletedAt
                };
            }
        }
    }

    private static (string OriginalPath, string DisplayName, long Size, DateTime DeletedAt)? ParseIFile(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 28) return null;

            long version = BitConverter.ToInt64(bytes, 0);
            long size = BitConverter.ToInt64(bytes, 8);
            long fileTime = BitConverter.ToInt64(bytes, 16);
            DateTime deletedAt;
            try { deletedAt = DateTime.FromFileTimeUtc(fileTime); } catch { deletedAt = DateTime.MinValue; }

            string original;
            if (version >= 2)
            {
                int chars = BitConverter.ToInt32(bytes, 24);
                int maxChars = (bytes.Length - 28) / 2;
                if (chars <= 0 || chars > maxChars) chars = maxChars;
                original = Encoding.Unicode.GetString(bytes, 28, chars * 2);
            }
            else
            {
                int maxBytes = Math.Min(bytes.Length - 24, 260 * 2);
                original = Encoding.Unicode.GetString(bytes, 24, maxBytes);
            }

            original = original.TrimEnd('\0');
            if (string.IsNullOrWhiteSpace(original)) return null;

            string display = Path.GetFileName(original);
            if (string.IsNullOrEmpty(display)) return null;
            return (original, display, size, deletedAt);
        }
        catch
        {
            return null;
        }
    }
}
