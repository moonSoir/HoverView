using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Image = System.Windows.Controls.Image;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfBrush = System.Windows.Media.Brush;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using WpfTable = System.Windows.Documents.Table;
using WpfTableCell = System.Windows.Documents.TableCell;
using WpfTableRow = System.Windows.Documents.TableRow;
using WpfList = System.Windows.Documents.List;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using MdTableCell = Markdig.Extensions.Tables.TableCell;

namespace PeekScope.UI;

/// <summary>
/// Рендер Markdown (Markdig) в WPF FlowDocument в тёмной теме окна предпросмотра.
/// </summary>
public static class MarkdownRenderer
{
    private static readonly WpfBrush TextBrush = MakeBrush(0xD4, 0xD4, 0xD4);
    private static readonly WpfBrush MutedBrush = MakeBrush(0x90, 0x90, 0x90);
    private static readonly WpfBrush HeadingBrush = MakeBrush(0xE8, 0xE8, 0xE8);
    private static readonly WpfBrush CodeBg = MakeBrush(0x2A, 0x2A, 0x2E);
    private static readonly WpfBrush CodeFg = MakeBrush(0xE6, 0xC0, 0x7A);
    private static readonly WpfBrush InlineCodeBg = MakeBrush(0x33, 0x33, 0x38);
    private static readonly WpfBrush LinkBrush = MakeBrush(0x4F, 0x9C, 0xFF);
    private static readonly WpfBrush BorderBrush = MakeBrush(0x44, 0x44, 0x4A);

    private static WpfBrush MakeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    /// <summary>Парсит Markdown (можно вызывать в фоновом потоке).</summary>
    public static MarkdownDocument Parse(string markdown)
    {
        return Markdown.Parse(markdown, Pipeline);
    }

    /// <summary>Строит FlowDocument (только UI-поток).</summary>
    public static FlowDocument Render(MarkdownDocument document, string baseDirectory)
    {
        var flow = new FlowDocument
        {
            Background = MakeBrush(0x1E, 0x1E, 0x1E),
            Foreground = TextBrush,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            PagePadding = new Thickness(10),
            LineHeight = 19
        };

        foreach (var block in document)
            AddBlock(flow.Blocks, block, baseDirectory);

        return flow;
    }

    private static void AddBlock(BlockCollection blocks, MdBlock block, string baseDir)
    {
        switch (block)
        {
            case HeadingBlock heading:
            {
                var p = new Paragraph
                {
                    Foreground = HeadingBrush,
                    FontWeight = FontWeights.Bold,
                    FontSize = heading.Level switch { 1 => 22, 2 => 18, 3 => 15.5, 4 => 14, _ => 13 },
                    Margin = new Thickness(0, heading.Level <= 2 ? 8 : 4, 0, 3)
                };
                if (heading.Inline != null) AddInlines(p.Inlines, heading.Inline, baseDir);
                blocks.Add(p);
                break;
            }
            case ParagraphBlock paragraph:
            {
                var p = new Paragraph { Margin = new Thickness(0, 2, 0, 6) };
                if (paragraph.Inline != null) AddInlines(p.Inlines, paragraph.Inline, baseDir);
                blocks.Add(p);
                break;
            }
            case Markdig.Syntax.CodeBlock code:
            {
                var p = new Paragraph
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    Foreground = CodeFg,
                    Background = CodeBg,
                    Margin = new Thickness(0, 4, 0, 6),
                    Padding = new Thickness(8),
                    BorderBrush = BorderBrush,
                    BorderThickness = new Thickness(1)
                };
                string text;
                try { text = code.Lines.ToString() ?? string.Empty; }
                catch { text = string.Empty; }
                p.Inlines.Add(new Run(text.TrimEnd('\r', '\n')));
                blocks.Add(p);
                break;
            }
            case ListBlock list:
            {
                var wpfList = new WpfList
                {
                    MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    Margin = new Thickness(0, 2, 0, 6),
                    Padding = new Thickness(18, 0, 0, 0)
                };
                if (list.IsOrdered && int.TryParse(list.OrderedStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) && start > 0)
                    wpfList.StartIndex = start;

                foreach (var child in list)
                {
                    if (child is ListItemBlock itemBlock)
                    {
                        var item = new ListItem();
                        foreach (var sub in itemBlock)
                            AddBlock(item.Blocks, sub, baseDir);
                        if (item.Blocks.Count == 0) item.Blocks.Add(new Paragraph());
                        wpfList.ListItems.Add(item);
                    }
                }
                blocks.Add(wpfList);
                break;
            }
            case QuoteBlock quote:
            {
                var section = new Section
                {
                    BorderBrush = BorderBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(8, 0, 0, 0),
                    Margin = new Thickness(0, 2, 0, 6),
                    Foreground = MutedBrush
                };
                foreach (var sub in quote)
                    AddBlock(section.Blocks, sub, baseDir);
                blocks.Add(section);
                break;
            }
            case ThematicBreakBlock:
            {
                blocks.Add(new Paragraph
                {
                    BorderBrush = BorderBrush,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Margin = new Thickness(0, 8, 0, 8)
                });
                break;
            }
            case HtmlBlock html:
            {
                string raw;
                try { raw = html.Lines.ToString() ?? string.Empty; }
                catch { raw = string.Empty; }
                blocks.Add(new Paragraph(new Run(raw.Trim()))
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    Foreground = MutedBrush,
                    Margin = new Thickness(0, 2, 0, 4)
                });
                break;
            }
            case MdTable table:
            {
                blocks.Add(BuildTable(table, baseDir));
                break;
            }
            case ContainerBlock container:
            {
                foreach (var sub in container)
                    AddBlock(blocks, sub, baseDir);
                break;
            }
            case LeafBlock leaf:
            {
                string raw = string.Empty;
                try { raw = leaf.Lines.ToString() ?? string.Empty; } catch { }
                if (!string.IsNullOrWhiteSpace(raw))
                    blocks.Add(new Paragraph(new Run(raw.Trim())));
                break;
            }
        }
    }

    private static WpfTable BuildTable(MdTable markdownTable, string baseDir)
    {
        var table = new WpfTable
        {
            CellSpacing = 0,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 4, 0, 8)
        };

        int columnCount = 0;
        foreach (var b in markdownTable)
            if (b is MdTableRow row) columnCount = Math.Max(columnCount, row.Count);
        if (columnCount == 0) columnCount = 1;

        for (int i = 0; i < columnCount; i++)
            table.Columns.Add(new TableColumn());

        var rowGroup = new TableRowGroup();
        table.RowGroups.Add(rowGroup);

        foreach (var b in markdownTable)
        {
            if (b is not MdTableRow mdRow) continue;
            var wpfRow = new WpfTableRow();
            if (mdRow.IsHeader) wpfRow.FontWeight = FontWeights.Bold;

            foreach (var cellObj in mdRow)
            {
                if (cellObj is not MdTableCell mdCell) continue;
                var wpfCell = new WpfTableCell
                {
                    BorderBrush = BorderBrush,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Padding = new Thickness(6, 3, 6, 3)
                };
                if (mdCell.ColumnSpan > 1) wpfCell.ColumnSpan = mdCell.ColumnSpan;
                foreach (var sub in mdCell)
                    AddBlock(wpfCell.Blocks, sub, baseDir);
                wpfRow.Cells.Add(wpfCell);
            }
            rowGroup.Rows.Add(wpfRow);
        }

        return table;
    }

    private static void AddInlines(InlineCollection target, MdInline inline, string baseDir)
    {
        for (var current = inline; current != null; current = current.NextSibling)
        {
            switch (current)
            {
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;

                case EmphasisInline emphasis:
                {
                    var span = new Span();
                    if (emphasis.DelimiterChar == '~' || emphasis.DelimiterCount >= 2)
                    {
                        if (emphasis.DelimiterChar == '~')
                            span.TextDecorations = TextDecorations.Strikethrough;
                        else
                            span.FontWeight = FontWeights.Bold;
                    }
                    else
                    {
                        span.FontStyle = FontStyles.Italic;
                    }
                    if (emphasis.FirstChild != null)
                        AddInlines(span.Inlines, emphasis.FirstChild, baseDir);
                    target.Add(span);
                    break;
                }

                case CodeInline code:
                {
                    var run = new Run(code.Content)
                    {
                        FontFamily = new FontFamily("Consolas"),
                        FontSize = 12,
                        Foreground = CodeFg,
                        Background = InlineCodeBg
                    };
                    target.Add(run);
                    break;
                }

                case LineBreakInline lineBreak:
                {
                    if (lineBreak.IsHard) target.Add(new LineBreak());
                    else target.Add(new Run(" "));
                    break;
                }

                case LinkInline link:
                {
                    if (link.IsImage)
                    {
                        var image = TryCreateImage(link, baseDir);
                        if (image != null)
                        {
                            var container = new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Bottom };
                            target.Add(container);
                        }
                        else
                        {
                            var alt = link.FirstChild != null ? GetPlainText(link) : (link.Url ?? "image");
                            target.Add(new Run($"[{alt}]") { Foreground = MutedBrush, FontStyle = FontStyles.Italic });
                        }
                        break;
                    }

                    var hyperlink = new Hyperlink
                    {
                        Foreground = LinkBrush,
                        TextDecorations = TextDecorations.Underline
                    };
                    string? url = link.Url;
                    if (link.FirstChild != null)
                        AddInlines(hyperlink.Inlines, link.FirstChild, baseDir);
                    else
                        hyperlink.Inlines.Add(new Run(url ?? string.Empty));

                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        hyperlink.ToolTip = url;
                        string targetUrl = url;
                        hyperlink.Click += (_, _) => OpenLink(targetUrl, baseDir);
                    }
                    target.Add(hyperlink);
                    break;
                }

                case AutolinkInline autolink:
                {
                    string url = autolink.Url;
                    var hyperlink = new Hyperlink(new Run(url))
                    {
                        Foreground = LinkBrush,
                        TextDecorations = TextDecorations.Underline,
                        ToolTip = url
                    };
                    string targetUrl = url;
                    hyperlink.Click += (_, _) => OpenLink(targetUrl, baseDir);
                    target.Add(hyperlink);
                    break;
                }

                case HtmlInline html:
                {
                    // Простые HTML-теги в Markdown не отображаем как сырой текст
                    string tag = html.Tag ?? string.Empty;
                    if (tag.Equals("<br>", StringComparison.OrdinalIgnoreCase) ||
                        tag.Equals("<br/>", StringComparison.OrdinalIgnoreCase) ||
                        tag.Equals("<br />", StringComparison.OrdinalIgnoreCase))
                        target.Add(new LineBreak());
                    break;
                }

                case ContainerInline container:
                {
                    var span = new Span();
                    if (container.FirstChild != null)
                        AddInlines(span.Inlines, container.FirstChild, baseDir);
                    target.Add(span);
                    break;
                }

                default:
                    target.Add(new Run(current.ToString() ?? string.Empty));
                    break;
            }
        }
    }

    private static string GetPlainText(ContainerInline container)
    {
        var sb = new StringBuilder();
        for (var c = container.FirstChild; c != null; c = c.NextSibling)
        {
            if (c is LiteralInline lit) sb.Append(lit.Content.ToString());
            else if (c is CodeInline code) sb.Append(code.Content);
            else if (c is ContainerInline inner) sb.Append(GetPlainText(inner));
        }
        return sb.ToString();
    }

    private static System.Windows.Controls.Image? TryCreateImage(LinkInline link, string baseDir)
    {
        try
        {
            string? url = link.Url;
            if (string.IsNullOrWhiteSpace(url)) return null;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return null;

            string decoded = Uri.UnescapeDataString(url);
            decoded = decoded.Replace('/', Path.DirectorySeparatorChar);
            string fullPath = Path.IsPathRooted(decoded) ? decoded : Path.GetFullPath(Path.Combine(baseDir, decoded));
            if (!File.Exists(fullPath)) return null;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
            bmp.DecodePixelWidth = 800;
            bmp.EndInit();
            bmp.Freeze();

            var image = new System.Windows.Controls.Image
            {
                Source = bmp,
                Stretch = Stretch.Uniform,
                MaxWidth = 380,
                MaxHeight = 280,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 4)
            };
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static void OpenLink(string url, string baseDir)
    {
        try
        {
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                return;
            }

            string decoded = Uri.UnescapeDataString(url);
            string fullPath = Path.IsPathRooted(decoded)
                ? decoded
                : Path.GetFullPath(Path.Combine(baseDir, decoded.Replace('/', Path.DirectorySeparatorChar)));
            if (File.Exists(fullPath) || Directory.Exists(fullPath))
                Process.Start(new ProcessStartInfo { FileName = fullPath, UseShellExecute = true });
        }
        catch { }
    }
}
