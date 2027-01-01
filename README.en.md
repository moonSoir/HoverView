
# PeekScope

**PeekScope** is a lightweight utility for Windows 10/11 that shows file previews directly in Explorer when you hover over a file. No need to open a file to see what's inside — just hover your cursor over it.

![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-blue)
![.NET](https://img.shields.io/badge/.NET-8.0-purple)
![License](https://img.shields.io/badge/license-GPLv3-green)

[🇷🇺 Русская версия](README.md)

---

## ✨ Features

- **Images**: JPG, PNG, BMP, GIF (with animation support), TIFF, ICO. The extended build also supports WebP, AVIF, HEIC/HEIF, SVG, PSD, TGA, JXL, etc. (via Magick.NET).
- **Video**: MP4, AVI, MKV, MOV, WMV (with volume control). The extended build also supports WebM, FLV, M4V, MPG/MPEG, TS/M2TS, OGV, 3GP, VOB, etc. (via LibVLC).
- **Audio**: MP3, WAV, FLAC, AAC, OGG, M4A, WMA (with volume control and bitrate display). The extended build also supports OPUS, APE, ALAC, MKA, AIFF, AMR, MID, etc. (via LibVLC).
- **Text & Code**: TXT, LOG, JSON, XML, CSV, INI, CONFIG, and source code with syntax highlighting (Python, Ren'Py, HTML, CSS, JS/TS, JSON, C#, C++, Java, Go, Rust, Ruby, Bash, Kotlin, Swift, Lua, YAML, TOML, Dockerfile, Scala, Dart, Perl, Haskell, Groovy, Batch, PHP, PowerShell, XML, SQL, etc.); smart encoding detection (BOM → strict UTF-8 → system ANSI/CP1251). Markdown rendering and syntax highlighting can be toggled in settings.
- **Markdown**: `.md`/`.markdown` files are rendered (headings, lists, tables, quotes, code blocks, links, local images).
- **Fonts**: preview for TTF, OTF, TTC, OTC — family name, style, sample text at multiple sizes.
- **Archives**: ZIP, 7Z, RAR, TAR, GZ, BZ2, XZ — displayed as a tree of folders and files. Hovering a file or folder inside the archive window (pinned or hovered) opens a separate preview: files are extracted to a temporary file with a size limit (configurable, 100 MB by default), folders are shown as a virtual list of their contents (can be disabled in settings).
- **Recycle Bin**: preview deleted files and folders directly in Explorer's Recycle Bin (including nested preview of contents of deleted folders).
- **Documents**: RTF and EPUB (in both builds). The extended build also supports PDF (scrollable pages), DOCX, XLSX, PPTX — via built-in parsers (Open XML SDK / PDFium / HTML); DOCX/EPUB images are displayed. In settings you can enable rendering through installed Office/LibreOffice (PDF conversion); legacy `.doc/.xls/.ppt` are shown only when Office/LibreOffice rendering is enabled.
- **File Info**: the bottom panel shows resolution, size, duration, and bitrate (for audio), and the number of files in an archive.
- **Smart Positioning**: the window automatically fits within the monitor boundaries (multi-monitor and DPI aware).
- **Flexible Settings**:
  - Preview window size and content-fitting mode (with minimal frame or without).
  - Hover and hide delays (in milliseconds).
  - Supported formats configuration (images, video, audio, text, archives).
  - Maximum file size for preview.
  - Maximum archive entries and text lines (0 = unlimited).
  - Image cache size (by count and by weight in MB).
  - Audio volume control.
  - Auto-start with Windows.
  - Interface language selection (Russian / English).
  - Full-screen app behavior settings (for performance optimization).
- **Tray Icon** with quick access to settings and exit.
- **Window Hold** for text files and archives: hovering over the preview window keeps it visible, allowing you to scroll through text or the archive tree.
- **Pin preview** with a hotkey (default `Ctrl+Alt+P`, configurable on the Hotkeys tab): the window stops hiding automatically, gets a title bar with the file name, can be dragged by the title bar and closed with the Unpin button. "Always on top" behavior is configurable (default: until you switch to another application). Pinned videos get playback controls: Play/Pause, timecode and seeking.
- A button in settings (System tab → Explorer) to enable file extension display in Explorer.
- **Zoom** with `Shift` + mouse wheel for images and PDF/documents.
- **Folder navigation** inside the preview (Back / Up buttons with path); double-click a folder navigates into it, double-click a file opens it with the default app; double-click an archive entry extracts and opens it.
- **Pause preview** from the tray menu; pause/resume GIF animation in a pinned window; JPEG EXIF orientation; error log in `%AppData%\PeekScope\logs\`.
- **Folder preview**: folder contents are shown as a list with icons, sizes and sorting (folders first). The folder window can be pinned or simply hovered — hovering a file or nested folder inside it opens a separate preview window while the folder window stays. Double-clicking an item opens the file or folder with the default Windows application.

---

## 🚀 Installation & Usage

### Requirements
- Windows 10 or Windows 11 (x64).
- [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
- **File extensions must be visible in Explorer**, otherwise the program will not work!

### Build from Source
1. Clone the repository:
   ```bash
   git clone https://github.com/moonsoir/PeekScope.git
   cd PeekScope
   ```
2. Build the project (standard lightweight build):
   ```bash
   dotnet build -c Release
   ```
   Extended build (LibVLC + Magick.NET, more formats, larger size):
   ```bash
   dotnet build -c Release-Extended
   ```
3. Run the executable from `bin\Release\net8.0-windows\` (or `bin\Release-Extended\net8.0-windows\`).

### Pre-built Binaries
You can find ready-to-use `.exe` files in the [Releases](https://github.com/moonsoir/PeekScope/releases) section.

---

## 🛠 Usage

1. Launch `PeekScope.exe`. The program will minimize to the system tray (near the clock).
2. Open Windows Explorer and hover over a file.
3. After the configured delay (300 ms by default), the preview window will appear.
4. To change settings, right-click the tray icon and select **"Settings..."**.

### Settings
All parameters are saved in `%AppData%\PeekScope\settings.json` and applied automatically.

---

## 📄 License

This project is licensed under the **GNU General Public License v3.0 (GPLv3)**. 
See the [LICENSE](LICENSE) file for details.

---

If you'd like to contribute, please create an Issue or Pull Request.

---

## 💡 Acknowledgements

- [whistyun](https://github.com/whistyun) for the `AnimatedImage.Wpf` library.
- [adamhathcock](https://github.com/adamhathcock) for the `SharpCompress` library.
- [QtTabBar](https://github.com/indiff/qttabbar) — spiritual inspiration.
- [kyosora](https://github.com/kyosora) — the basis for the file-detection logic was taken from [HoverPeek](https://github.com/kyosora/HoverPeek).
- [AvalonEdit](https://github.com/icsharpcode/AvalonEdit) — syntax highlighting.
- [Markdig](https://github.com/xoofx/markdig) — Markdown parsing.
- [LibVLCSharp](https://github.com/videolan/libvlcsharp) / [LibVLC](https://www.videolan.org/vlc/) — media playback in the extended build.
- [Magick.NET](https://github.com/dlemstra/Magick.NET) — additional image format decoding in the extended build.

---
