using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PeekScope.UI;

public sealed class DocBlock
{
    public string Kind = "p"; // h, p, table, image
    public int Level = 1;
    public string Text = "";
    public List<List<string>>? Table;
    public BitmapSource? Image;
}

public sealed class DocModel
{
    public List<DocBlock> Blocks = new();
    public List<BitmapSource> PageImages = new();
    public int Pages = 1;
    public string? Error;
    public object? Payload;
}

/// <summary>Построение FlowDocument из DocModel (чистый WPF, обе сборки).</summary>
internal static class DocumentRenderHelper
{
    public static FlowDocument BuildFlowDocument(DocModel model)
    {
        var flow = new FlowDocument
        {
            Background = ThemeManager.BackgroundBrush,
            Foreground = ThemeManager.TextBrush,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 13,
            PagePadding = new Thickness(10),
            LineHeight = 19
        };
        var border = ThemeManager.BorderBrush;

        foreach (var pageImage in model.PageImages)
        {
            flow.Blocks.Add(new BlockUIContainer(new System.Windows.Controls.Image
            {
                Source = pageImage,
                Stretch = Stretch.Uniform,
                Width = 520,
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            }));
        }

        foreach (var b in model.Blocks)
        {
            if (b.Kind == "image" && b.Image != null)
            {
                flow.Blocks.Add(new BlockUIContainer(new System.Windows.Controls.Image
                {
                    Source = b.Image,
                    Stretch = Stretch.Uniform,
                    MaxWidth = 480,
                    Margin = new Thickness(0, 4, 0, 6),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Left
                }));
            }
            else if (b.Kind == "h")
            {
                flow.Blocks.Add(new Paragraph(new Run(b.Text))
                {
                    FontSize = b.Level <= 1 ? 20 : b.Level == 2 ? 16 : 14,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeManager.HeadingBrush,
                    Margin = new Thickness(0, 8, 0, 3)
                });
            }
            else if (b.Kind == "table" && b.Table != null)
            {
                int cols = b.Table.Max(r => r.Count);
                if (cols <= 0) continue;
                var table = new Table { BorderBrush = border, BorderThickness = new Thickness(1), CellSpacing = 0, Margin = new Thickness(0, 4, 0, 8) };
                for (int i = 0; i < cols; i++) table.Columns.Add(new TableColumn());
                var group = new TableRowGroup();
                table.RowGroups.Add(group);
                foreach (var row in b.Table)
                {
                    var tr = new TableRow();
                    for (int i = 0; i < cols; i++)
                    {
                        var cell = new TableCell(new Paragraph(new Run(i < row.Count ? row[i] : "")))
                        {
                            BorderBrush = border,
                            BorderThickness = new Thickness(0, 0, 1, 1),
                            Padding = new Thickness(5, 2, 5, 2)
                        };
                        tr.Cells.Add(cell);
                    }
                    group.Rows.Add(tr);
                }
                flow.Blocks.Add(table);
            }
            else
            {
                flow.Blocks.Add(new Paragraph(new Run(b.Text)) { Margin = new Thickness(0, 2, 0, 6) });
            }
        }
        return flow;
    }

    private static SolidColorBrush Brush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
