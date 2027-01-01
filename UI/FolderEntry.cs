using System.Windows.Media;

namespace PeekScope.UI;

/// <summary>Элемент списка в окне предпросмотра папки.</summary>
public sealed class ArchiveItemRef
{
    public string FullKey { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsDirectory { get; init; }
    public long Size { get; init; }
}

/// <summary>Элемент списка в окне предпросмотра папки.</summary>
public sealed class FolderEntry
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsDirectory { get; init; }
    public long Size { get; init; }
    public string DisplayName { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string ModifiedText { get; init; } = "";
    public DateTime Modified { get; init; }
    public string? ArchivePath { get; init; }
    public string? ArchiveEntryKey { get; init; }
    public ImageSource? Icon { get; init; }
}
