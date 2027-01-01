#if EXTENDED
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using FontFamily = System.Windows.Media.FontFamily;
using FlowDirection = System.Windows.FlowDirection;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace PeekScope.UI;

public sealed class PptxRun
{
    public string Text = "";
    public double FontPt = 18;
    public bool Bold;
    public bool Italic;
    public bool Caps;
    public string? ColorHex;
    public string? FontFamily;
}

public sealed class PptxTableCell
{
    public List<PptxParagraph> Paragraphs = new();
    public string? FillHex;
    public string? BorderHex;
}

public sealed class PptxTableRow
{
    public List<PptxTableCell> Cells = new();
    public double HeightEmu;
}

public sealed class PptxTableData
{
    public List<double> ColWidthsEmu = new();
    public List<PptxTableRow> Rows = new();
    public string? StyleId;
    public string? BorderHex;
    public string? WholeFillHex;
    public string? FirstRowFillHex;
    public string? Band1FillHex;
}

public sealed class PptxParagraph
{
    public List<PptxRun> Runs = new();
    public string Align = "l";
}

public sealed class PptxShape
{
    public double X, Y, W, H;
    public double RotDeg;
    public string? FillHex;
    public string? FillHex2;
    public double FillAngleDeg = 90;
    public string? LineHex;
    public string GeometryPreset = "rect";
    public List<List<Point>>? CustomPaths;
    public List<PptxParagraph> Paragraphs = new();
    public PptxTableData? Table;
    public byte[]? ImageBytes;
}

internal sealed class PptxTableStyleInfo
{
    public string? BorderHex;
    public string? WholeFillHex;
    public string? FirstRowFillHex;
    public string? Band1FillHex;
}

internal sealed class InheritanceContext
{
    public ZipArchive Zip = null!;
    public string? LayoutPath;
    public string? MasterPath;
    public XElement? LayoutSpTree;
    public XElement? MasterSpTree;
    public XElement? MasterTxStyles;
    public Dictionary<string, string> Theme = new();
    public Dictionary<string, PptxTableStyleInfo> TableStyles = new();
}

public sealed class PptxSlide
{
    public List<PptxShape> Shapes = new();
    public string? BackgroundHex;
    public string? BackgroundHex2;
    public double BackgroundAngleDeg = 90;
    public byte[]? BackgroundImageBytes;
}

public sealed class PptxPresentationModel
{
    public double SlideWidthEmu = 9144000;  // 10 in
    public double SlideHeightEmu = 6858000; // 7.5 in
    public List<PptxSlide> Slides = new();
}

/// <summary>Упрощённый визуальный рендер слайдов PPTX без Office/LibreOffice.</summary>
internal static class PptxSlideRenderer
{
    private const string P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static DocModel Load(string path, CancellationToken token)
    {
        var pres = new PptxPresentationModel();
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var themeColors = ReadThemeColors(zip);

            var presEntry = zip.GetEntry("ppt/presentation.xml");
            if (presEntry == null) throw new InvalidOperationException("PPTX: presentation.xml not found");
            XDocument presDoc;
            using (var s = presEntry.Open()) presDoc = XDocument.Load(s);

            var sldSz = presDoc.Descendants(XName.Get("sldSz", P)).FirstOrDefault();
            if (sldSz != null)
            {
                if (double.TryParse(sldSz.Attribute("cx")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double cx)) pres.SlideWidthEmu = cx;
                if (double.TryParse(sldSz.Attribute("cy")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double cy)) pres.SlideHeightEmu = cy;
            }

            var presRels = ReadRels(zip, "ppt/presentation.xml");
            foreach (var sldId in presDoc.Descendants(XName.Get("sldId", P)))
            {
                token.ThrowIfCancellationRequested();
                string rid = sldId.Attribute(XName.Get("id", R))?.Value ?? "";
                if (!presRels.TryGetValue(rid, out var target)) continue;
                string slidePath = ResolvePath("ppt/", target);
                var slideEntry = zip.GetEntry(slidePath);
                if (slideEntry == null) continue;
                XDocument slideDoc;
                using (var s = slideEntry.Open()) slideDoc = XDocument.Load(s);
                var slideRels = ReadRels(zip, slidePath);
                var slide = new PptxSlide();

                string? layoutPath = null, masterPath = null;
                string? layoutTarget = FindRelationTarget(zip, slidePath, "/slideLayout");
                if (layoutTarget != null) layoutPath = ResolvePath(GetPartDir(slidePath), layoutTarget);
                if (layoutPath != null)
                {
                    string? masterTarget = FindRelationTarget(zip, layoutPath, "/slideMaster");
                    if (masterTarget != null) masterPath = ResolvePath(GetPartDir(layoutPath), masterTarget);
                }
                var ctx = new InheritanceContext
                {
                    Zip = zip,
                    LayoutPath = layoutPath,
                    MasterPath = masterPath,
                    Theme = themeColors
                };
                ctx.LayoutSpTree = LoadSpTree(zip, layoutPath);
                ctx.MasterSpTree = LoadSpTree(zip, masterPath);
                ctx.MasterTxStyles = LoadMasterTxStyles(zip, masterPath);
                ctx.TableStyles = LoadTableStyles(zip, themeColors);

                // Сначала графика master/layout (кроме placeholder'ов), затем фигуры слайда.
                if (masterPath != null)
                {
                    var masterRels = ReadRels(zip, masterPath);
                    if (ctx.MasterSpTree != null)
                        foreach (var child in ctx.MasterSpTree.Elements())
                            ParseShapeTree(child, slide, zip, masterRels, themeColors, token, ctx, true, 1, 1, 0, 0, GetPartDir(masterPath));
                }
                if (layoutPath != null)
                {
                    var layoutRels = ReadRels(zip, layoutPath);
                    if (ctx.LayoutSpTree != null)
                        foreach (var child in ctx.LayoutSpTree.Elements())
                            ParseShapeTree(child, slide, zip, layoutRels, themeColors, token, ctx, true, 1, 1, 0, 0, GetPartDir(layoutPath));
                }

                var spTree = slideDoc.Descendants(XName.Get("spTree", P)).FirstOrDefault();
                if (spTree != null)
                {
                    foreach (var child in spTree.Elements())
                        ParseShapeTree(child, slide, zip, slideRels, themeColors, token, ctx, false, 1, 1, 0, 0, GetPartDir(slidePath));
                }
                ResolveSlideBackground(slide, zip, slidePath, slideRels, themeColors);
                pres.Slides.Add(slide);
                if (pres.Slides.Count >= 30) break;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new DocModel { Error = ex.Message };
        }

        return new DocModel { Payload = pres, Pages = pres.Slides.Count };
    }

    private static XElement? LoadSpTree(ZipArchive zip, string? partPath)
    {
        if (string.IsNullOrEmpty(partPath)) return null;
        try
        {
            var entry = zip.GetEntry(partPath);
            if (entry == null) return null;
            XDocument doc;
            using (var s = entry.Open()) doc = XDocument.Load(s);
            return doc.Descendants(XName.Get("spTree", P)).FirstOrDefault();
        }
        catch { return null; }
    }

    private static XElement? LoadMasterTxStyles(ZipArchive zip, string? partPath)
    {
        if (string.IsNullOrEmpty(partPath)) return null;
        try
        {
            var entry = zip.GetEntry(partPath);
            if (entry == null) return null;
            XDocument doc;
            using (var s = entry.Open()) doc = XDocument.Load(s);
            return doc.Descendants(XName.Get("txStyles", P)).FirstOrDefault();
        }
        catch { return null; }
    }

    private static XElement? FindPlaceholder(IEnumerable<XElement>? shapes, string? phType, string? phIdx)
    {
        if (shapes == null) return null;
        foreach (var sp in shapes)
        {
            if (sp.Name.LocalName != "sp") continue;
            var ph = sp.Descendants(XName.Get("ph", P)).FirstOrDefault();
            if (ph == null) continue;
            string t = ph.Attribute("type")?.Value ?? "obj";
            string i = ph.Attribute("idx")?.Value ?? "0";
            bool typeMatch = !string.IsNullOrEmpty(phType) && t == phType;
            bool idxMatch = phIdx != null && i == phIdx;
            if (typeMatch || idxMatch) return sp;
        }
        return null;
    }

    private static XElement? GetDefRPr(XElement? spOrStyle)
    {
        if (spOrStyle == null) return null;
        var lvl = spOrStyle.Descendants(XName.Get("lvl1pPr", A)).FirstOrDefault();
        var def = lvl?.Element(XName.Get("defRPr", A)) ?? spOrStyle.Descendants(XName.Get("defRPr", A)).FirstOrDefault();
        return def;
    }

    private static void ParseShapeTree(XElement el, PptxSlide slide, ZipArchive zip,
        Dictionary<string, string> rels, Dictionary<string, string> theme, CancellationToken token,
        InheritanceContext? ctx, bool skipPlaceholders, double sumSx, double sumSy, double sumTx, double sumTy,
        string baseDir = "ppt/slides")
    {
        token.ThrowIfCancellationRequested();
        string local = el.Name.LocalName;

        if (local == "grpSp")
        {
            double nsx = sumSx, nsy = sumSy, ntx = sumTx, nty = sumTy;
            var gx = el.Element(XName.Get("grpSpPr", P))?.Element(XName.Get("xfrm", A));
            if (gx != null)
            {
                double gox = ParseD(gx.Element(XName.Get("off", A))?.Attribute("x")?.Value);
                double goy = ParseD(gx.Element(XName.Get("off", A))?.Attribute("y")?.Value);
                double gex = ParseD(gx.Element(XName.Get("ext", A))?.Attribute("cx")?.Value);
                double gey = ParseD(gx.Element(XName.Get("ext", A))?.Attribute("cy")?.Value);
                double chx = ParseD(gx.Element(XName.Get("chOff", A))?.Attribute("x")?.Value);
                double chy = ParseD(gx.Element(XName.Get("chOff", A))?.Attribute("y")?.Value);
                double cex = ParseD(gx.Element(XName.Get("chExt", A))?.Attribute("cx")?.Value);
                double cey = ParseD(gx.Element(XName.Get("chExt", A))?.Attribute("cy")?.Value);
                double sx = cex > 0 ? gex / cex : 1;
                double sy = cey > 0 ? gey / cey : 1;
                nsx = sumSx * sx;
                nsy = sumSy * sy;
                ntx = sumSx * (gox - chx * sx) + sumTx;
                nty = sumSy * (goy - chy * sy) + sumTy;
            }
            foreach (var child in el.Elements())
                ParseShapeTree(child, slide, zip, rels, theme, token, ctx, skipPlaceholders, nsx, nsy, ntx, nty, baseDir);
            return;
        }
        if (local != "sp" && local != "pic" && local != "graphicFrame") return;

        var ph = el.Descendants(XName.Get("ph", P)).FirstOrDefault();
        if (skipPlaceholders && ph != null) return;

        var xfrm = el.Descendants(XName.Get("xfrm", A)).FirstOrDefault()
                   ?? el.Descendants(XName.Get("xfrm", P)).FirstOrDefault();
        XElement? layoutPh = null, masterPh = null;
        string phType = ph?.Attribute("type")?.Value ?? "";
        string? phIdx = ph?.Attribute("idx")?.Value;
        if (ph != null && ctx != null)
        {
            layoutPh = FindPlaceholder(ctx.LayoutSpTree?.Elements(), phType, phIdx);
            masterPh = FindPlaceholder(ctx.MasterSpTree?.Elements(), phType, phIdx);
            if (xfrm == null)
            {
                xfrm = layoutPh?.Descendants(XName.Get("xfrm", A)).FirstOrDefault()
                       ?? masterPh?.Descendants(XName.Get("xfrm", A)).FirstOrDefault();
            }
        }
        var off = xfrm?.Element(XName.Get("off", A));
        var ext = xfrm?.Element(XName.Get("ext", A));
        if (off == null || ext == null) return;
        if (!double.TryParse(off.Attribute("x")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double x)) return;
        if (!double.TryParse(off.Attribute("y")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double y)) return;
        if (!double.TryParse(ext.Attribute("cx")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double cx)) return;
        if (!double.TryParse(ext.Attribute("cy")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double cy)) return;

        var shape = new PptxShape
        {
            X = x * sumSx + sumTx,
            Y = y * sumSy + sumTy,
            W = cx * sumSx,
            H = cy * sumSy
        };
        if (double.TryParse(xfrm?.Attribute("rot")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double rot))
            shape.RotDeg = rot / 60000.0;

        // Заливка/линия/геометрия
        var spPr = el.Element(XName.Get("spPr", P));
        var style = el.Element(XName.Get("style", P));
        bool noFill = false;
        if (spPr != null)
        {
            var noFillEl = spPr.Element(XName.Get("noFill", A));
            if (noFillEl != null) noFill = true;
            var solid = spPr.Element(XName.Get("solidFill", A));
            if (solid != null) shape.FillHex = ReadColor(solid, theme);
            var grad = spPr.Element(XName.Get("gradFill", A));
            if (grad != null)
            {
                var stops = grad.Descendants(XName.Get("gs", A)).ToList();
                if (stops.Count > 0)
                {
                    shape.FillHex = ReadColor(stops[0], theme);
                    shape.FillHex2 = stops.Count > 1 ? ReadColor(stops[stops.Count - 1], theme) : shape.FillHex;
                    var lin = grad.Element(XName.Get("lin", A));
                    if (lin != null && double.TryParse(lin.Attribute("ang")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double ang))
                        shape.FillAngleDeg = ang / 60000.0;
                }
            }
            var ln = spPr.Element(XName.Get("ln", A));
            if (ln != null)
            {
                if (ln.Element(XName.Get("noFill", A)) == null)
                {
                    var lnFill = ln.Element(XName.Get("solidFill", A));
                    if (lnFill != null) shape.LineHex = ReadColor(lnFill, theme);
                }
            }
            var prst = spPr.Element(XName.Get("prstGeom", A))?.Attribute("prst")?.Value;
            if (!string.IsNullOrEmpty(prst)) shape.GeometryPreset = prst;
            var cust = spPr.Element(XName.Get("custGeom", A));
            if (cust != null)
            {
                shape.GeometryPreset = "custom";
                shape.CustomPaths = ParseCustomGeometry(cust);
            }
        }
        if (style != null)
        {
            if (!noFill && string.IsNullOrEmpty(shape.FillHex))
            {
                var fillRef = style.Element(XName.Get("fillRef", A));
                if (fillRef != null && (fillRef.Attribute("idx")?.Value ?? "0") != "0")
                    shape.FillHex = ReadColor(fillRef, theme);
            }
            if (string.IsNullOrEmpty(shape.LineHex))
            {
                var lnRef = style.Element(XName.Get("lnRef", A));
                if (lnRef != null && (lnRef.Attribute("idx")?.Value ?? "0") != "0")
                    shape.LineHex = ReadColor(lnRef, theme);
            }
        }

        if (local == "graphicFrame")
        {
            var tbl = el.Descendants(XName.Get("tbl", A)).FirstOrDefault();
            if (tbl != null)
            {
                shape.Table = ParseTable(tbl, theme, ctx);
                if (shape.Table != null) slide.Shapes.Add(shape);
            }
            return;
        }

        if (local == "pic")
        {
            var blip = el.Descendants(XName.Get("blip", A)).FirstOrDefault();
            string rid = blip?.Attribute(XName.Get("embed", R))?.Value ?? "";
            if (rels.TryGetValue(rid, out var target))
            {
                string mediaPath = ResolvePath(baseDir, target);
                var media = zip.GetEntry(mediaPath);
                if (media != null)
                {
                    using var ms = new MemoryStream();
                    using (var s = media.Open()) s.CopyTo(ms);
                    shape.ImageBytes = ms.ToArray();
                }
            }
        }

        // Наследуемые параметры текста: master txStyles -> master placeholder -> layout placeholder
        double inhSz = 18; bool inhBold = false, inhItalic = false, inhCaps = false;
        string? inhColor = null, inhAlign = "l";
        if (ph != null && ctx != null)
        {
            void ApplyDef(XElement? defRPr)
            {
                if (defRPr == null) return;
                if (double.TryParse(defRPr.Attribute("sz")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double sz))
                    inhSz = sz / 100.0;
                var b = defRPr.Attribute("b");
                if (b != null) inhBold = b.Value == "1" || b.Value == "true";
                var i = defRPr.Attribute("i");
                if (i != null) inhItalic = i.Value == "1" || i.Value == "true";
                var cap = defRPr.Attribute("cap");
                if (cap != null) inhCaps = cap.Value == "all";
                var fill = defRPr.Element(XName.Get("solidFill", A));
                if (fill != null)
                {
                    var c = ReadColor(fill, theme);
                    if (c != null) inhColor = c;
                }
            }

            if (ctx.MasterTxStyles != null)
            {
                string styleName = (phType is "title" or "ctrTitle") ? "titleStyle" : (phType is "body" or "subTitle" or "obj" or "") ? "bodyStyle" : "otherStyle";
                ApplyDef(GetDefRPr(ctx.MasterTxStyles.Element(XName.Get(styleName, P))));
            }
            ApplyDef(GetDefRPr(masterPh));
            ApplyDef(GetDefRPr(layoutPh));
            var lvlPPr = layoutPh?.Descendants(XName.Get("lvl1pPr", A)).FirstOrDefault()
                         ?? masterPh?.Descendants(XName.Get("lvl1pPr", A)).FirstOrDefault();
            inhAlign = lvlPPr?.Attribute("algn")?.Value ?? inhAlign;
        }
        string? inhFont = null;
        if (ph != null && ctx != null)
        {
            void ApplyFont(XElement? defRPr)
            {
                var latin = defRPr?.Element(XName.Get("latin", A));
                string? tf = latin?.Attribute("typeface")?.Value;
                if (!string.IsNullOrEmpty(tf) && !tf.StartsWith("+")) inhFont = tf;
            }
            ApplyFont(GetDefRPr(masterPh));
            ApplyFont(GetDefRPr(layoutPh));
        }

        // Текст
        var txBody = el.Element(XName.Get("txBody", P));
        if (txBody != null)
        {
            foreach (var para in txBody.Elements(XName.Get("p", A)))
            {
                var p = new PptxParagraph();
                var pPr = para.Element(XName.Get("pPr", A));
                p.Align = pPr?.Attribute("algn")?.Value ?? inhAlign;
                foreach (var r in para.Elements(XName.Get("r", A)))
                {
                    var t = r.Element(XName.Get("t", A));
                    if (t == null) continue;
                    var run = new PptxRun { Text = t.Value, FontPt = inhSz, Bold = inhBold, Italic = inhItalic, Caps = inhCaps, ColorHex = inhColor, FontFamily = inhFont };
                    var rPr = r.Element(XName.Get("rPr", A));
                    if (rPr != null)
                    {
                        if (double.TryParse(rPr.Attribute("sz")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double sz))
                            run.FontPt = sz / 100.0;
                        if (rPr.Attribute("b") != null) run.Bold = rPr.Attribute("b")?.Value == "1" || rPr.Attribute("b")?.Value == "true";
                        if (rPr.Attribute("i") != null) run.Italic = rPr.Attribute("i")?.Value == "1" || rPr.Attribute("i")?.Value == "true";
                        if (rPr.Attribute("cap") != null) run.Caps = rPr.Attribute("cap")?.Value == "all";
                        var fill = rPr.Element(XName.Get("solidFill", A));
                        if (fill != null) run.ColorHex = ReadColor(fill, theme);
                        var latin = rPr.Element(XName.Get("latin", A));
                        string? tf = latin?.Attribute("typeface")?.Value;
                        if (!string.IsNullOrEmpty(tf) && !tf.StartsWith("+")) run.FontFamily = tf;
                    }
                    p.Runs.Add(run);
                }
                // разрывы строк внутри абзаца
                if (para.Elements(XName.Get("br", A)).Any() && p.Runs.Count == 0)
                {
                    p.Runs.Add(new PptxRun { Text = "\n", FontPt = inhSz, ColorHex = inhColor, FontFamily = inhFont });
                }
                if (p.Runs.Count > 0) shape.Paragraphs.Add(p);
            }
        }

        slide.Shapes.Add(shape);
    }

    private static Dictionary<string, PptxTableStyleInfo> LoadTableStyles(ZipArchive zip, Dictionary<string, string> theme)
    {
        var map = new Dictionary<string, PptxTableStyleInfo>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var entry = zip.GetEntry("ppt/tableStyles.xml");
            if (entry == null) return map;
            XDocument doc;
            using (var s = entry.Open()) doc = XDocument.Load(s);
            string? ReadFill(XElement? parent)
            {
                var fill = parent?.Element(XName.Get("fill", A))?.Element(XName.Get("solidFill", A));
                return fill != null ? ReadColor(fill, theme) : null;
            }
            foreach (var st in doc.Descendants(XName.Get("tblStyle", A)))
            {
                string? id = st.Attribute("styleId")?.Value;
                if (string.IsNullOrEmpty(id)) continue;
                var info = new PptxTableStyleInfo();
                var whole = st.Element(XName.Get("wholeTbl", A));
                info.WholeFillHex = ReadFill(whole?.Element(XName.Get("tcStyle", A)));
                var first = st.Element(XName.Get("firstRow", A));
                info.FirstRowFillHex = ReadFill(first?.Element(XName.Get("tcStyle", A)));
                var band = st.Element(XName.Get("band1H", A));
                info.Band1FillHex = ReadFill(band?.Element(XName.Get("tcStyle", A)));
                var bdr = whole?.Element(XName.Get("tcStyle", A))?.Element(XName.Get("tcBdr", A));
                var edge = bdr?.Elements().FirstOrDefault(e => e.Name.LocalName is "left" or "insideH" or "top");
                var lnFill = edge?.Descendants(XName.Get("solidFill", A)).FirstOrDefault();
                if (lnFill != null) info.BorderHex = ReadColor(lnFill, theme);
                map[id] = info;
            }
        }
        catch { }
        return map;
    }

    private static PptxTableData? ParseTable(XElement tbl, Dictionary<string, string> theme, InheritanceContext? ctx)
    {
        try
        {
            var table = new PptxTableData();
            foreach (var col in tbl.Descendants(XName.Get("gridCol", A)))
                table.ColWidthsEmu.Add(ParseD(col.Attribute("w")?.Value));
            table.StyleId = tbl.Element(XName.Get("tblPr", A))?.Element(XName.Get("tableStyleId", A))?.Value;
            if (ctx != null && !string.IsNullOrEmpty(table.StyleId) &&
                ctx.TableStyles.TryGetValue(table.StyleId, out var style))
            {
                table.BorderHex = style.BorderHex;
                table.WholeFillHex = style.WholeFillHex;
                table.FirstRowFillHex = style.FirstRowFillHex;
                table.Band1FillHex = style.Band1FillHex;
            }

            var rows = tbl.Elements(XName.Get("tr", A)).ToList();
            int rowIndex = 0;
            foreach (var tr in rows)
            {
                var row = new PptxTableRow { HeightEmu = ParseD(tr.Attribute("h")?.Value) };
                foreach (var tc in tr.Elements(XName.Get("tc", A)))
                {
                    var cell = new PptxTableCell();
                    var tcPr = tc.Element(XName.Get("tcPr", A));
                    if (tcPr != null)
                    {
                        var fill = tcPr.Element(XName.Get("solidFill", A));
                        if (fill != null) cell.FillHex = ReadColor(fill, theme);
                        foreach (var edgeName in new[] { "lnL", "lnR", "lnT", "lnB" })
                        {
                            var edge = tcPr.Element(XName.Get(edgeName, A));
                            var edgeFill = edge?.Element(XName.Get("solidFill", A));
                            if (edgeFill != null)
                            {
                                cell.BorderHex = ReadColor(edgeFill, theme);
                                break;
                            }
                        }
                    }
                    var txBody = tc.Element(XName.Get("txBody", A));
                    if (txBody != null)
                    {
                        foreach (var para in txBody.Elements(XName.Get("p", A)))
                        {
                            var p = new PptxParagraph();
                            var pPr = para.Element(XName.Get("pPr", A));
                            p.Align = pPr?.Attribute("algn")?.Value ?? "l";
                            foreach (var r in para.Elements(XName.Get("r", A)))
                            {
                                var t = r.Element(XName.Get("t", A));
                                if (t == null) continue;
                                var run = new PptxRun { Text = t.Value, FontPt = 18 };
                                var rPr = r.Element(XName.Get("rPr", A));
                                if (rPr != null)
                                {
                                    if (double.TryParse(rPr.Attribute("sz")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double sz))
                                        run.FontPt = sz / 100.0;
                                    run.Bold = rPr.Attribute("b")?.Value == "1" || rPr.Attribute("b")?.Value == "true";
                                    run.Italic = rPr.Attribute("i")?.Value == "1" || rPr.Attribute("i")?.Value == "true";
                                    var fill = rPr.Element(XName.Get("solidFill", A));
                                    if (fill != null) run.ColorHex = ReadColor(fill, theme);
                                    var latin = rPr.Element(XName.Get("latin", A));
                                    string? tf = latin?.Attribute("typeface")?.Value;
                                    if (!string.IsNullOrEmpty(tf) && !tf.StartsWith("+")) run.FontFamily = tf;
                                }
                                p.Runs.Add(run);
                            }
                            if (p.Runs.Count > 0) cell.Paragraphs.Add(p);
                        }
                    }
                    row.Cells.Add(cell);
                }
                table.Rows.Add(row);
                rowIndex++;
            }
            return table;
        }
        catch { return null; }
    }

    private static void DrawTable(DrawingContext dc, PptxTableData table, Rect r, double scale)
    {
        int cols = Math.Max(1, table.ColWidthsEmu.Count);
        foreach (var row in table.Rows)
            cols = Math.Max(cols, row.Cells.Count);
        if (table.Rows.Count == 0) return;

        double totalW = table.ColWidthsEmu.Sum();
        if (totalW <= 0) totalW = cols;
        double totalH = table.Rows.Sum(x => x.HeightEmu);
        if (totalH <= 0) totalH = table.Rows.Count;

        double[] colW = new double[cols];
        for (int i = 0; i < cols; i++)
        {
            double frac = i < table.ColWidthsEmu.Count && totalW > 0 ? table.ColWidthsEmu[i] / totalW : 1.0 / cols;
            colW[i] = frac * r.Width;
        }
        var borderBrush = ParseBrush(table.BorderHex) ?? Brushes.Gray;
        var borderPen = new Pen(borderBrush, 1);

        double curY = r.Y;
        for (int ri = 0; ri < table.Rows.Count; ri++)
        {
            var row = table.Rows[ri];
            double rowH = totalH > 0 && row.HeightEmu > 0 ? row.HeightEmu / totalH * r.Height : r.Height / table.Rows.Count;
            double curX = r.X;
            for (int ci = 0; ci < cols; ci++)
            {
                double cw = colW[ci];
                var cellRect = new Rect(curX, curY, cw, rowH);
                var cell = ci < row.Cells.Count ? row.Cells[ci] : null;
                string? fillHex = cell?.FillHex
                                  ?? (ri == 0 ? table.FirstRowFillHex : null)
                                  ?? (ri % 2 == 1 ? table.Band1FillHex : table.WholeFillHex);
                var fill = ParseBrush(fillHex);
                dc.DrawRectangle(fill, borderPen, cellRect);
                if (cell != null && cell.Paragraphs.Count > 0)
                {
                    double ty = curY + 3;
                    foreach (var para in cell.Paragraphs)
                    {
                        string text = string.Concat(para.Runs.Select(x => x.Text));
                        if (string.IsNullOrEmpty(text)) continue;
                        var first = para.Runs[0];
                        if (first.Caps) text = text.ToUpperInvariant();
                        double fontDip = Math.Max(4.0, first.FontPt * scale);
                        var family = !string.IsNullOrEmpty(first.FontFamily) ? first.FontFamily! : "Segoe UI";
                        var typeface = new Typeface(new FontFamily(family),
                            first.Italic ? FontStyles.Italic : FontStyles.Normal,
                            first.Bold ? FontWeights.Bold : FontWeights.Normal,
                            FontStretches.Normal);
                        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            typeface, fontDip, ParseBrush(first.ColorHex) ?? Brushes.Black, 1.0)
                        {
                            MaxTextWidth = Math.Max(1, cw - 8),
                            TextAlignment = para.Align == "ctr" ? TextAlignment.Center : para.Align == "r" ? TextAlignment.Right : TextAlignment.Left
                        };
                        dc.DrawText(ft, new Point(curX + 4, ty));
                        ty += ft.Height + 1;
                    }
                }
                curX += cw;
            }
            curY += rowH;
        }
    }

    private static double ParseD(string? value) =>
        double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out double d) ? d : 0;

    private static List<List<Point>>? ParseCustomGeometry(XElement custGeom)
    {
        try
        {
            var paths = new List<List<Point>>();
            foreach (var path in custGeom.Descendants(XName.Get("path", A)))
            {
                double pw = ParseD(path.Attribute("w")?.Value);
                double ph = ParseD(path.Attribute("h")?.Value);
                if (pw <= 0 || ph <= 0) continue;
                var pts = new List<Point>();
                foreach (var cmd in path.Elements())
                {
                    foreach (var pt in cmd.Descendants(XName.Get("pt", A)))
                    {
                        double px = ParseD(pt.Attribute("x")?.Value);
                        double py = ParseD(pt.Attribute("y")?.Value);
                        pts.Add(new Point(px / pw, py / ph));
                    }
                }
                if (pts.Count >= 3) paths.Add(pts);
            }
            return paths.Count > 0 ? paths : null;
        }
        catch { return null; }
    }

    private static void ResolveSlideBackground(PptxSlide slide, ZipArchive zip, string slidePath,
        Dictionary<string, string> slideRels, Dictionary<string, string> theme)
    {
        // 1. Собственный фон слайда
        if (ApplyBackgroundFromPart(slide, zip, slidePath, slideRels, theme)) return;

        // 2. Фон layout-слайда
        string? layoutTarget = FindRelationTarget(zip, slidePath, "/slideLayout");
        if (layoutTarget != null)
        {
            string layoutPath = ResolvePath(GetPartDir(slidePath), layoutTarget);
            var layoutRels = ReadRels(zip, layoutPath);
            if (ApplyBackgroundFromPart(slide, zip, layoutPath, layoutRels, theme)) return;

            // 3. Фон master-слайда
            string? masterTarget = FindRelationTarget(zip, layoutPath, "/slideMaster");
            if (masterTarget != null)
            {
                string masterPath = ResolvePath(GetPartDir(layoutPath), masterTarget);
                var masterRels = ReadRels(zip, masterPath);
                ApplyBackgroundFromPart(slide, zip, masterPath, masterRels, theme);
            }
        }
    }

    private static string GetPartDir(string partPath)
    {
        string? dir = Path.GetDirectoryName(partPath)?.Replace('\\', '/');
        return dir ?? "";
    }

    private static bool ApplyBackgroundFromPart(PptxSlide slide, ZipArchive zip, string partPath,
        Dictionary<string, string> rels, Dictionary<string, string> theme)
    {
        try
        {
            var entry = zip.GetEntry(partPath);
            if (entry == null) return false;
            XDocument doc;
            using (var s = entry.Open()) doc = XDocument.Load(s);

            var cSld = doc.Descendants(XName.Get("cSld", P)).FirstOrDefault();
            var bg = cSld?.Element(XName.Get("bg", P));
            if (bg == null) return false;

            var bgPr = bg.Element(XName.Get("bgPr", P));
            if (bgPr != null)
            {
                var solid = bgPr.Element(XName.Get("solidFill", A));
                if (solid != null)
                {
                    string? hex = ReadColor(solid, theme);
                    if (hex != null) { slide.BackgroundHex = hex; return true; }
                }
                var grad = bgPr.Element(XName.Get("gradFill", A));
                if (grad != null)
                {
                    var stops = grad.Descendants(XName.Get("gs", A)).ToList();
                    if (stops.Count > 0)
                    {
                        slide.BackgroundHex = ReadColor(stops[0], theme);
                        slide.BackgroundHex2 = stops.Count > 1 ? ReadColor(stops[stops.Count - 1], theme) : slide.BackgroundHex;
                        var lin = grad.Element(XName.Get("lin", A));
                        if (lin != null && double.TryParse(lin.Attribute("ang")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double ang))
                            slide.BackgroundAngleDeg = ang / 60000.0;
                        if (slide.BackgroundHex != null) return true;
                    }
                }
                var blipFill = bgPr.Element(XName.Get("blipFill", A));
                if (blipFill != null)
                {
                    var blip = blipFill.Element(XName.Get("blip", A));
                    string rid = blip?.Attribute(XName.Get("embed", R))?.Value ?? "";
                    if (rels.TryGetValue(rid, out var target))
                    {
                        string mediaPath = ResolvePath(GetPartDir(partPath), target);
                        var media = zip.GetEntry(mediaPath);
                        if (media != null)
                        {
                            using var ms = new MemoryStream();
                            using (var s = media.Open()) s.CopyTo(ms);
                            slide.BackgroundImageBytes = ms.ToArray();
                            return true;
                        }
                    }
                }
            }

            var bgRef = bg.Element(XName.Get("bgRef", P));
            if (bgRef != null)
            {
                string? hex = ReadColor(bgRef, theme);
                if (hex != null) { slide.BackgroundHex = hex; return true; }
            }
        }
        catch { }
        return false;
    }

    private static string? FindRelationTarget(ZipArchive zip, string partPath, string typeSuffix)
    {
        try
        {
            string dir = GetPartDir(partPath);
            string file = Path.GetFileName(partPath);
            string relsPath = (dir.Length > 0 ? dir + "/" : "") + "_rels/" + file + ".rels";
            var entry = zip.GetEntry(relsPath);
            if (entry == null) return null;
            XDocument doc;
            using (var s = entry.Open()) doc = XDocument.Load(s);
            foreach (var rel in doc.Descendants(XName.Get("Relationship", "http://schemas.openxmlformats.org/package/2006/relationships")))
            {
                string type = rel.Attribute("Type")?.Value ?? "";
                if (type.EndsWith(typeSuffix, StringComparison.OrdinalIgnoreCase))
                    return rel.Attribute("Target")?.Value;
            }
        }
        catch { }
        return null;
    }

    private static string? ReadColor(XElement fill, Dictionary<string, string> theme)
    {
        var srgb = fill.Element(XName.Get("srgbClr", A));
        var scheme = fill.Element(XName.Get("schemeClr", A));
        XElement? colorElement = srgb ?? scheme;
        if (colorElement == null) return null;

        string? hex = null;
        if (srgb != null)
        {
            hex = srgb.Attribute("val")?.Value;
        }
        else if (scheme != null)
        {
            string val = scheme.Attribute("val")?.Value ?? "";
            string mapped = val switch
            {
                "tx1" or "dark1" => "dk1",
                "bg1" or "light1" => "lt1",
                "tx2" or "dark2" => "dk2",
                "bg2" or "light2" => "lt2",
                _ => val
            };
            if (!theme.TryGetValue(mapped, out hex)) theme.TryGetValue(val, out hex);
        }
        if (string.IsNullOrEmpty(hex)) return null;

        Color? c = ParseColor(hex);
        if (c == null) return hex;

        // Модификаторы яркости/насыщенности (tint, shade, lumMod, lumOff)
        double r = c.Value.R / 255.0, g = c.Value.G / 255.0, b = c.Value.B / 255.0;
        foreach (var mod in colorElement.Elements())
        {
            string name = mod.Name.LocalName;
            if (!double.TryParse(mod.Attribute("val")?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double val)) continue;
            double f = val / 100000.0;
            switch (name)
            {
                case "tint":
                    r = r * f + (1 - f);
                    g = g * f + (1 - f);
                    b = b * f + (1 - f);
                    break;
                case "shade":
                    r *= f; g *= f; b *= f;
                    break;
                case "lumMod":
                case "lumOff":
                {
                    // Перевод в HSL, изменение яркости, обратно
                    double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                    double l = (max + min) / 2.0;
                    double h = 0, s = 0;
                    if (max != min)
                    {
                        double d = max - min;
                        s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
                        if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
                        else if (max == g) h = (b - r) / d + 2;
                        else h = (r - g) / d + 4;
                        h /= 6;
                    }
                    l = name == "lumMod" ? l * f : l + (f - 0.5);
                    l = Math.Clamp(l, 0, 1);
                    double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
                    double p2 = 2 * l - q;
                    double Hue(double t) { if (t < 0) t += 1; if (t > 1) t -= 1; if (t < 1.0 / 6) return p2 + (q - p2) * 6 * t; if (t < 0.5) return q; if (t < 2.0 / 3) return p2 + (q - p2) * (2.0 / 3 - t) * 6; return p2; }
                    r = s == 0 ? l : Hue(h + 1.0 / 3);
                    g = s == 0 ? l : Hue(h);
                    b = s == 0 ? l : Hue(h - 1.0 / 3);
                    break;
                }
            }
        }
        r = Math.Clamp(r, 0, 1); g = Math.Clamp(g, 0, 1); b = Math.Clamp(b, 0, 1);
        return $"{(byte)Math.Round(r * 255):X2}{(byte)Math.Round(g * 255):X2}{(byte)Math.Round(b * 255):X2}";
    }

    private static Dictionary<string, string> ReadThemeColors(ZipArchive zip)
    {
        var map = new Dictionary<string, string>();
        try
        {
            var themeEntry = zip.GetEntry("ppt/theme/theme1.xml");
            if (themeEntry == null) return map;
            XDocument doc;
            using (var s = themeEntry.Open()) doc = XDocument.Load(s);
            var scheme = doc.Descendants(XName.Get("clrScheme", A)).FirstOrDefault();
            if (scheme == null) return map;
            foreach (var child in scheme.Elements())
            {
                var srgb = child.Element(XName.Get("srgbClr", A));
                var sys = child.Element(XName.Get("sysClr", A));
                string? val = srgb?.Attribute("val")?.Value ?? sys?.Attribute("lastClr")?.Value;
                if (!string.IsNullOrEmpty(val)) map[child.Name.LocalName] = val;
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<string, string> ReadRels(ZipArchive zip, string partPath)
    {
        var map = new Dictionary<string, string>();
        try
        {
            string dir = Path.GetDirectoryName(partPath)?.Replace('\\', '/') ?? "";
            string file = Path.GetFileName(partPath);
            string relsPath = (dir.Length > 0 ? dir + "/" : "") + "_rels/" + file + ".rels";
            var entry = zip.GetEntry(relsPath);
            if (entry == null) return map;
            XDocument doc;
            using (var s = entry.Open()) doc = XDocument.Load(s);
            foreach (var rel in doc.Descendants(XName.Get("Relationship", "http://schemas.openxmlformats.org/package/2006/relationships")))
            {
                string? id = rel.Attribute("Id")?.Value;
                string? target = rel.Attribute("Target")?.Value;
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                    map[id] = target;
            }
        }
        catch { }
        return map;
    }

    private static string ResolvePath(string baseDir, string target)
    {
        if (target.StartsWith("/")) return target.TrimStart('/');
        string combined = baseDir.TrimEnd('/') + "/" + target;
        var parts = new List<string>();
        foreach (var p in combined.Replace('\\', '/').Split('/'))
        {
            if (p == "" || p == ".") continue;
            if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else parts.Add(p);
        }
        return string.Join("/", parts);
    }

    public static List<BitmapSource> Render(PptxPresentationModel pres, double targetWidth = 540)
    {
        var result = new List<BitmapSource>();
        double slideWpt = pres.SlideWidthEmu / 12700.0;
        double slideHpt = pres.SlideHeightEmu / 12700.0;
        if (slideWpt <= 1 || slideHpt <= 1) return result;
        double scale = targetWidth / slideWpt;
        double width = targetWidth;
        double height = slideHpt * scale;

        foreach (var slide in pres.Slides)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var slideRect = new Rect(0, 0, width, height);
                if (slide.BackgroundImageBytes != null)
                {
                    dc.DrawRectangle(Brushes.White, null, slideRect);
                    try
                    {
                        using var ms = new MemoryStream(slide.BackgroundImageBytes);
                        var bgBmp = new BitmapImage();
                        bgBmp.BeginInit();
                        bgBmp.CacheOption = BitmapCacheOption.OnLoad;
                        bgBmp.StreamSource = ms;
                        bgBmp.EndInit();
                        bgBmp.Freeze();
                        dc.DrawImage(bgBmp, slideRect);
                    }
                    catch { }
                }
                else if (!string.IsNullOrEmpty(slide.BackgroundHex))
                {
                    var c1 = ParseColor(slide.BackgroundHex) ?? Colors.White;
                    if (!string.IsNullOrEmpty(slide.BackgroundHex2))
                    {
                        var c2 = ParseColor(slide.BackgroundHex2) ?? c1;
                        double rad = slide.BackgroundAngleDeg * Math.PI / 180.0;
                        var brush = new LinearGradientBrush(c1, c2,
                            new System.Windows.Point(0.5 - Math.Cos(rad) / 2, 0.5 - Math.Sin(rad) / 2),
                            new System.Windows.Point(0.5 + Math.Cos(rad) / 2, 0.5 + Math.Sin(rad) / 2));
                        brush.Freeze();
                        dc.DrawRectangle(brush, null, slideRect);
                    }
                    else
                    {
                        var bgBrush = new SolidColorBrush(c1);
                        bgBrush.Freeze();
                        dc.DrawRectangle(bgBrush, null, slideRect);
                    }
                }
                else
                {
                    dc.DrawRectangle(Brushes.White, null, slideRect);
                }

                foreach (var shape in slide.Shapes)
                {
                    double x = shape.X / 12700.0 * scale;
                    double y = shape.Y / 12700.0 * scale;
                    double w = Math.Max(1, shape.W / 12700.0 * scale);
                    double h = Math.Max(1, shape.H / 12700.0 * scale);
                    bool rotated = Math.Abs(shape.RotDeg) > 0.01;
                    if (rotated)
                        dc.PushTransform(new RotateTransform(shape.RotDeg, x + w / 2, y + h / 2));
                    try
                    {
                        var rect = new Rect(x, y, w, h);

                        if (shape.Table != null)
                        {
                            DrawTable(dc, shape.Table, rect, scale);
                            continue;
                        }

                        if (shape.GeometryPreset == "line")
                        {
                            var lineBrush = ParseBrush(shape.LineHex ?? shape.FillHex) ?? Brushes.Black;
                            dc.DrawLine(new Pen(lineBrush, 1.5), new Point(x, y), new Point(x + w, y + h));
                        }
                        else
                        {
                            var geom = CreateGeometry(shape, rect);
                            var fill = CreateShapeFill(shape);
                            Pen? pen = null;
                            if (!string.IsNullOrEmpty(shape.LineHex))
                                pen = new Pen(ParseBrush(shape.LineHex) ?? Brushes.Black, 1);
                            if (geom != null && (fill != null || pen != null))
                                dc.DrawGeometry(fill, pen, geom);
                        }

                        if (shape.ImageBytes != null)
                        {
                            try
                            {
                                using var ms = new MemoryStream(shape.ImageBytes);
                                var bmp = new BitmapImage();
                                bmp.BeginInit();
                                bmp.CacheOption = BitmapCacheOption.OnLoad;
                                bmp.StreamSource = ms;
                                bmp.EndInit();
                                bmp.Freeze();
                                dc.DrawImage(bmp, rect);
                            }
                            catch { }
                        }

                        if (shape.Paragraphs.Count > 0)
                        {
                            double curY = y + 2;
                            foreach (var para in shape.Paragraphs)
                            {
                                string text = string.Concat(para.Runs.Select(r => r.Text));
                                if (string.IsNullOrEmpty(text)) { curY += 4; continue; }
                                var first = para.Runs[0];
                                if (first.Caps) text = text.ToUpperInvariant();
                                double fontDip = Math.Max(4.0, first.FontPt * scale);
                                var color = ParseBrush(first.ColorHex) ?? Brushes.Black;
                                string family = !string.IsNullOrEmpty(first.FontFamily) ? first.FontFamily! : "Segoe UI";
                                var typeface = new Typeface(new FontFamily(family),
                                    first.Italic ? FontStyles.Italic : FontStyles.Normal,
                                    first.Bold ? FontWeights.Bold : FontWeights.Normal,
                                    FontStretches.Normal);
                                var ft = new FormattedText(text, CultureInfo.CurrentUICulture,
                                    FlowDirection.LeftToRight, typeface, fontDip, color, 1.0)
                                {
                                    MaxTextWidth = Math.Max(1, w - 4),
                                    TextAlignment = para.Align == "ctr" ? TextAlignment.Center : para.Align == "r" ? TextAlignment.Right : TextAlignment.Left
                                };
                                dc.DrawText(ft, new Point(x + 2, curY));
                                curY += ft.Height;
                            }
                        }
                    }
                    finally
                    {
                        if (rotated) dc.Pop();
                    }
                }
            }
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            result.Add(rtb);
        }
        return result;
    }

    private static Geometry? CreateGeometry(PptxShape shape, Rect r)
    {
        double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        switch (shape.GeometryPreset)
        {
            case "ellipse":
                return new EllipseGeometry(new Point(cx, cy), r.Width / 2, r.Height / 2);
            case "triangle":
                return PolygonGeometry(r, new[] { new Point(0.5, 0), new Point(1, 1), new Point(0, 1) });
            case "rtTriangle":
                return PolygonGeometry(r, new[] { new Point(0, 0), new Point(1, 1), new Point(0, 1) });
            case "diamond":
                return PolygonGeometry(r, new[] { new Point(0.5, 0), new Point(1, 0.5), new Point(0.5, 1), new Point(0, 0.5) });
            case "parallelogram":
                return PolygonGeometry(r, new[] { new Point(0.2, 0), new Point(1, 0), new Point(0.8, 1), new Point(0, 1) });
            case "trapezoid":
                return PolygonGeometry(r, new[] { new Point(0.2, 0), new Point(0.8, 0), new Point(1, 1), new Point(0, 1) });
            case "roundRect":
            {
                double rad = Math.Min(r.Width, r.Height) * 0.12;
                return new RectangleGeometry(r, rad, rad);
            }
            case "custom":
            {
                if (shape.CustomPaths == null || shape.CustomPaths.Count == 0) return new RectangleGeometry(r);
                var group = new GeometryGroup { FillRule = FillRule.Nonzero };
                foreach (var poly in shape.CustomPaths)
                {
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        bool first = true;
                        foreach (var p in poly)
                        {
                            var pt = new Point(r.X + p.X * r.Width, r.Y + p.Y * r.Height);
                            if (first) { ctx.BeginFigure(pt, true, true); first = false; }
                            else ctx.LineTo(pt, true, false);
                        }
                    }
                    g.Freeze();
                    group.Children.Add(g);
                }
                return group;
            }
            default:
                return new RectangleGeometry(r);
        }
    }

    private static Geometry PolygonGeometry(Rect r, Point[] normalized)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (int i = 0; i < normalized.Length; i++)
            {
                var pt = new Point(r.X + normalized[i].X * r.Width, r.Y + normalized[i].Y * r.Height);
                if (i == 0) ctx.BeginFigure(pt, true, true);
                else ctx.LineTo(pt, true, false);
            }
        }
        g.Freeze();
        return g;
    }

    private static System.Windows.Media.Brush? CreateShapeFill(PptxShape shape)
    {
        if (string.IsNullOrEmpty(shape.FillHex)) return null;
        var c1 = ParseColor(shape.FillHex);
        if (c1 == null) return null;
        if (!string.IsNullOrEmpty(shape.FillHex2))
        {
            var c2 = ParseColor(shape.FillHex2) ?? c1.Value;
            double rad = shape.FillAngleDeg * Math.PI / 180.0;
            var brush = new LinearGradientBrush(c1.Value, c2,
                new Point(0.5 - Math.Cos(rad) / 2, 0.5 - Math.Sin(rad) / 2),
                new Point(0.5 + Math.Cos(rad) / 2, 0.5 + Math.Sin(rad) / 2));
            brush.Freeze();
            return brush;
        }
        var solid = new SolidColorBrush(c1.Value);
        solid.Freeze();
        return solid;
    }

    private static System.Windows.Media.Brush? ParseBrush(string? hex)
    {
        var color = ParseColor(hex);
        if (color == null) return null;
        var brush = new SolidColorBrush(color.Value);
        brush.Freeze();
        return brush;
    }

    private static Color? ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try
        {
            return (Color)ColorConverter.ConvertFromString("#" + hex.TrimStart('#'));
        }
        catch { return null; }
    }
}
#endif
