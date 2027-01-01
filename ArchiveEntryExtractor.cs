using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Readers;

namespace PeekScope;

public sealed class ArchiveEntryTooLargeException : Exception
{
    public long SizeBytes { get; }
    public ArchiveEntryTooLargeException(long sizeBytes)
        : base("Archive entry is too large")
    {
        SizeBytes = sizeBytes;
    }
}

/// <summary>
/// Извлечение отдельной записи архива во временный файл (через SharpCompress ReaderFactory).
/// </summary>
public static class ArchiveEntryExtractor
{
    public static string NormalizeKey(string? key) =>
        (key ?? string.Empty).Replace('\\', '/').Trim('/');

    public static Task ExtractEntryAsync(string archivePath, string entryKey, string destPath,
        long maxBytes, CancellationToken ct)
    {
        string targetKey = NormalizeKey(entryKey);
        return Task.Run(() =>
        {
            using var stream = File.OpenRead(archivePath);
            using var reader = ReaderFactory.OpenReader(stream);
            while (reader.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                var entry = reader.Entry;
                if (entry.IsDirectory) continue;

                string key = NormalizeKey(entry.Key);
                if (!string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase)) continue;

                if (maxBytes > 0 && entry.Size > maxBytes)
                    throw new ArchiveEntryTooLargeException(entry.Size);

                using var entryStream = reader.OpenEntryStream();
                using var outStream = File.Create(destPath);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    total += read;
                    if (maxBytes > 0 && total > maxBytes)
                        throw new ArchiveEntryTooLargeException(total);
                    outStream.Write(buffer, 0, read);
                }
                return;
            }
            throw new FileNotFoundException("Entry not found in archive", entryKey);
        }, ct);
    }
}
