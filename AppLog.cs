using System;
using System.IO;
using System.Text;

namespace PeekScope;

/// <summary>
/// Минимальное логирование ошибок в %AppData%\PeekScope\logs\peekscope.log.
/// Ограничения для снижения износа SSD: не чаще одной записи в 5 минут и файл не больше 256 КБ.
/// Запись полностью отключается настройкой LogErrorsToFile.
/// </summary>
public static class AppLog
{
    private static readonly object Lock = new();
    private static DateTime _lastWriteUtc = DateTime.MinValue;
    private const long MaxLogBytes = 256 * 1024;
    private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(5);

    public static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PeekScope", "logs");
    private static string LogPath => Path.Combine(LogDirectory, "peekscope.log");

    public static bool IsEnabled
    {
        get
        {
            try { return SettingsManager.Current.LogErrorsToFile; }
            catch { return true; }
        }
    }

    public static void Error(string context, Exception? ex = null, string? message = null)
    {
        if (!IsEnabled) return;
        try
        {
            var now = DateTime.UtcNow;
            lock (Lock)
            {
                if (now - _lastWriteUtc < MinInterval) return;
                _lastWriteUtc = now;
                Directory.CreateDirectory(LogDirectory);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogBytes)
                {
                    string old = LogPath + ".old";
                    try { if (File.Exists(old)) File.Delete(old); File.Move(LogPath, old); } catch { }
                }
                var sb = new StringBuilder();
                sb.Append('[').Append(now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" UTC] ").Append(context);
                if (!string.IsNullOrEmpty(message)) sb.Append(": ").Append(message);
                if (ex != null)
                {
                    sb.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(ex.Message);
                    if (!string.IsNullOrEmpty(ex.StackTrace))
                    {
                        string st = ex.StackTrace!;
                        sb.Append(" | ").Append(st.Length > 1500 ? st.Substring(0, 1500) : st);
                    }
                }
                File.AppendAllText(LogPath, sb.ToString().Replace("\r", " ").Replace("\n", " ") + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { }
    }

    public static bool Clear()
    {
        try
        {
            lock (Lock)
            {
                if (File.Exists(LogPath)) File.Delete(LogPath);
                string old = LogPath + ".old";
                if (File.Exists(old)) File.Delete(old);
            }
            return true;
        }
        catch { return false; }
    }
}
