#if EXTENDED
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Docnet.Core;
using Docnet.Core.Models;
using DocumentFormat.OpenXml.Packaging;
using XParagraph = DocumentFormat.OpenXml.Wordprocessing.Paragraph;
using XText = DocumentFormat.OpenXml.Wordprocessing.Text;
using XTable = DocumentFormat.OpenXml.Wordprocessing.Table;
using XTableRow = DocumentFormat.OpenXml.Wordprocessing.TableRow;
using XTableCell = DocumentFormat.OpenXml.Wordprocessing.TableCell;
using XCell = DocumentFormat.OpenXml.Spreadsheet.Cell;
using XRow = DocumentFormat.OpenXml.Spreadsheet.Row;
using XSheet = DocumentFormat.OpenXml.Spreadsheet.Sheet;
using XSharedStringItem = DocumentFormat.OpenXml.Spreadsheet.SharedStringItem;
using XFontFamily = System.Windows.Media.FontFamily;

namespace PeekScope.UI;

/// <summary>Загрузка документов (PDF/DOCX/XLSX/PPTX) для extended-сборки.</summary>
internal static class DocumentPreviewService
{
    private static readonly string[] OldOfficeExts = { ".doc", ".xls", ".ppt" };

    public static bool IsOldOffice(string ext) =>
        OldOfficeExts.Contains(ext, StringComparer.OrdinalIgnoreCase);

    public static Task<DocModel> LoadAsync(string path, CancellationToken token)
    {
        return Task.Run(() => LoadCore(path, token), token);
    }

    private static DocModel LoadCore(string path, CancellationToken token)
    {
        var model = new DocModel();
        string ext = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            bool old = IsOldOffice(ext);
            bool officeSetting = SettingsManager.Current.UseOfficeForDocuments;

            if (old)
            {
                if (!officeSetting)
                    return new DocModel { Error = Localization.Get("ErrorOfficeRequired") };
                var converted = TryConvertWithOffice(path, ext);
                if (converted == null)
                    return new DocModel { Error = Localization.Get("ErrorOfficeNotAvailable") };
                try { return RenderPdf(converted, token); }
                finally { TryDeleteDir(Path.GetDirectoryName(converted)); }
            }

            if (officeSetting && ext is ".docx" or ".xlsx" or ".pptx")
            {
                var converted = TryConvertWithOffice(path, ext);
                if (converted != null)
                {
                    try { return RenderPdf(converted, token); }
                    finally { TryDeleteDir(Path.GetDirectoryName(converted)); }
                }
            }

            switch (ext)
            {
                case ".pdf":
                    return RenderPdf(path, token);
                case ".epub":
                    return EpubPreviewService.Load(path, token);
                case ".docx":
                    return LoadDocx(path, token);
                case ".xlsx":
                    return LoadXlsx(path, token);
                case ".pptx":
                    var visual = PptxSlideRenderer.Load(path, token);
                    if (visual.Payload is PptxPresentationModel pm && pm.Slides.Count > 0)
                        return visual;
                    return LoadPptx(path, token);
                default:
                    return new DocModel { Error = Localization.Get("ErrorOfficeNotAvailable") };
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            model.Error = ex.Message;
            return model;
        }
    }

    private static DocModel RenderPdf(string path, CancellationToken token)
    {
        using var reader = DocLib.Instance.GetDocReader(path, new PageDimensions(2.0));
        var model = new DocModel { Pages = reader.GetPageCount() };
        int toRender = Math.Min(model.Pages, 20);
        for (int i = 0; i < toRender; i++)
        {
            token.ThrowIfCancellationRequested();
            using var page = reader.GetPageReader(i);
            int w = page.GetPageWidth();
            int h = page.GetPageHeight();
            byte[] bytes = page.GetImage();

            // Композитим прозрачные пиксели на белый фон (иначе тёмный текст на тёмном фоне).
            for (int p = 0; p + 3 < bytes.Length; p += 4)
            {
                int a = bytes[p + 3];
                if (a < 255)
                {
                    int inv = 255 - a;
                    bytes[p] = (byte)((bytes[p] * a + 255 * inv) / 255);
                    bytes[p + 1] = (byte)((bytes[p + 1] * a + 255 * inv) / 255);
                    bytes[p + 2] = (byte)((bytes[p + 2] * a + 255 * inv) / 255);
                    bytes[p + 3] = 255;
                }
            }

            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bytes, w * 4);
            bmp.Freeze();
            model.PageImages.Add(bmp);
        }
        return model;
    }

    private static DocModel LoadDocx(string path, CancellationToken token)
    {
        var model = new DocModel();
        using var doc = WordprocessingDocument.Open(path, false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body == null) return model;

        int blocks = 0;
        foreach (var el in body.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (el is XParagraph p)
            {
                string text = string.Concat(p.Descendants<XText>().Select(t => t.Text)).Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    string style = p.ParagraphProperties?.ParagraphStyleId?.Val?.Value ?? "";
                    int level = 0;
                    if (style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(style.Substring(7), out int lv)) level = Math.Clamp(lv, 1, 6);
                    else if (style.Equals("Title", StringComparison.OrdinalIgnoreCase)) level = 1;

                    if (level > 0)
                        model.Blocks.Add(new DocBlock { Kind = "h", Level = level, Text = text });
                    else
                        model.Blocks.Add(new DocBlock { Kind = "p", Text = text });
                    if (++blocks >= 500) break;
                }

                foreach (var blip in p.Descendants<DocumentFormat.OpenXml.Drawing.Blip>())
                {
                    token.ThrowIfCancellationRequested();
                    string? relId = blip.Embed?.Value;
                    if (string.IsNullOrEmpty(relId)) continue;
                    try
                    {
                        if (doc.MainDocumentPart?.GetPartById(relId) is ImagePart ip)
                        {
                            using var s = ip.GetStream();
                            using var ms = new MemoryStream();
                            s.CopyTo(ms);
                            ms.Position = 0;
                            var bmp = new BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.StreamSource = ms;
                            bmp.EndInit();
                            bmp.Freeze();
                            model.Blocks.Add(new DocBlock { Kind = "image", Image = bmp });
                            if (++blocks >= 500) break;
                        }
                    }
                    catch { }
                }
                if (blocks >= 500) break;
            }
            else if (el is XTable tbl)
            {
                var rows = new List<List<string>>();
                foreach (var row in tbl.Elements<XTableRow>().Take(100))
                {
                    var cells = new List<string>();
                    foreach (var cell in row.Elements<XTableCell>())
                        cells.Add(string.Concat(cell.Descendants<XText>().Select(t => t.Text)).Trim());
                    if (cells.Count > 0) rows.Add(cells);
                }
                if (rows.Count > 0) model.Blocks.Add(new DocBlock { Kind = "table", Table = rows });
                if (++blocks >= 500) break;
            }
        }
        return model;
    }

    private static DocModel LoadXlsx(string path, CancellationToken token)
    {
        var model = new DocModel();
        using var doc = SpreadsheetDocument.Open(path, false);
        var wbPart = doc.WorkbookPart;
        if (wbPart?.Workbook == null) return model;
        var shared = wbPart.SharedStringTablePart?.SharedStringTable?
            .Elements<XSharedStringItem>().Select(s => s.InnerText).ToList() ?? new List<string>();

        int sheetsRendered = 0;
        foreach (var sheet in wbPart.Workbook.Sheets!.Elements<XSheet>())
        {
            token.ThrowIfCancellationRequested();
            if (sheet.Id?.Value == null) continue;
            var wsPart = wbPart.GetPartById(sheet.Id.Value) as WorksheetPart;
            var sheetData = wsPart?.Worksheet?.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.SheetData>();
            if (sheetData == null) continue;

            var rows = new List<List<string>>();
            foreach (var row in sheetData.Elements<XRow>().Take(100))
            {
                var cells = new List<string>();
                foreach (var cell in row.Elements<XCell>().Take(30))
                {
                    string val = "";
                    if (cell.CellValue != null)
                    {
                        val = cell.CellValue.Text ?? "";
                        if (cell.DataType?.Value == DocumentFormat.OpenXml.Spreadsheet.CellValues.SharedString &&
                            int.TryParse(val, out int idx) && idx >= 0 && idx < shared.Count)
                            val = shared[idx];
                    }
                    else if (cell.InlineString != null)
                        val = cell.InlineString.InnerText;
                    cells.Add(val);
                }
                if (cells.Any(c => !string.IsNullOrEmpty(c))) rows.Add(cells);
            }
            if (rows.Count == 0) continue;
            model.Blocks.Add(new DocBlock { Kind = "h", Level = 1, Text = sheet.Name?.Value ?? $"Sheet {sheetsRendered + 1}" });
            model.Blocks.Add(new DocBlock { Kind = "table", Table = rows });
            sheetsRendered++;
            if (sheetsRendered >= 5) break;
        }
        return model;
    }

    private static DocModel LoadPptx(string path, CancellationToken token)
    {
        var model = new DocModel();
        using var doc = PresentationDocument.Open(path, false);
        var presPart = doc.PresentationPart;
        var slideIdList = presPart?.Presentation?.SlideIdList;
        if (presPart == null || slideIdList == null) return model;

        int slideNum = 0;
        foreach (var slideId in slideIdList.Elements<DocumentFormat.OpenXml.Presentation.SlideId>())
        {
            token.ThrowIfCancellationRequested();
            if (slideId.RelationshipId?.Value == null) continue;
            var slidePart = presPart.GetPartById(slideId.RelationshipId.Value) as SlidePart;
            if (slidePart?.Slide == null) continue;
            slideNum++;
            model.Blocks.Add(new DocBlock { Kind = "h", Level = 2, Text = $"Slide {slideNum}" });
            var paragraphs = slidePart.Slide.Descendants<DocumentFormat.OpenXml.Drawing.Paragraph>();
            foreach (var p in paragraphs)
            {
                string text = string.Concat(p.Descendants<DocumentFormat.OpenXml.Drawing.Text>().Select(t => t.Text)).Trim();
                if (!string.IsNullOrEmpty(text))
                    model.Blocks.Add(new DocBlock { Kind = "p", Text = text });
            }
            if (slideNum >= 30) break;
        }
        model.Pages = slideNum;
        return model;
    }

    // --- Конвертация через LibreOffice/Office ---
    private static string? TryConvertWithOffice(string path, string ext)
    {
        string? lo = FindLibreOffice();
        if (lo != null)
        {
            string? pdf = ConvertViaLibreOffice(lo, path);
            if (pdf != null) return pdf;
        }
        string? officePdf = ConvertViaCom(path, ext);
        return officePdf;
    }

    private static string? FindLibreOffice()
    {
        try
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program", "soffice.exe")
            };
            foreach (var c in candidates)
                if (File.Exists(c)) return c;
            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (pathEnv != null)
            {
                foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        string c = Path.Combine(dir.Trim(), "soffice.exe");
                        if (File.Exists(c)) return c;
                    }
                    catch { }
                }
            }
        }
        catch { }
        return null;
    }

    private static string? ConvertViaLibreOffice(string soffice, string path)
    {
        string dir = Path.Combine(Path.GetTempPath(), "PeekScopeDoc", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = soffice,
                Arguments = $"--headless --convert-to pdf --outdir \"{dir}\" \"{path}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            if (!proc.WaitForExit(60000))
            {
                try { proc.Kill(true); } catch { }
                return null;
            }
            string expected = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + ".pdf");
            if (File.Exists(expected)) return expected;
            var pdf = Directory.GetFiles(dir, "*.pdf").FirstOrDefault();
            return pdf;
        }
        catch
        {
            TryDeleteDir(dir);
            return null;
        }
    }

    private static string? ConvertViaCom(string path, string ext)
    {
        string dir = Path.Combine(Path.GetTempPath(), "PeekScopeDoc", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string pdf = Path.Combine(dir, "converted.pdf");
        bool ok = false;
        string finalPdf = pdf;
        var thread = new Thread(() =>
        {
            try
            {
                if (ext is ".doc" or ".docx")
                    ok = ConvertWordCom(path, finalPdf);
                else if (ext is ".xls" or ".xlsx")
                    ok = ConvertExcelCom(path, finalPdf);
                else if (ext is ".ppt" or ".pptx")
                    ok = ConvertPowerPointCom(path, finalPdf);
            }
            catch { ok = false; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(25000)) return null;
        if (ok && File.Exists(pdf)) return pdf;
        TryDeleteDir(dir);
        return null;
    }

    private static bool ConvertWordCom(string path, string pdf)
    {
        var t = Type.GetTypeFromProgID("Word.Application");
        if (t == null) return false;
        dynamic? app = null; dynamic? docs = null; dynamic? doc = null;
        try
        {
            app = Activator.CreateInstance(t);
            if (app == null) return false;
            app.Visible = false;
            app.DisplayAlerts = 0;
            docs = app.Documents;
            doc = docs.Open(path, false, true);
            doc.ExportAsFixedFormat(pdf, 17);
            return true;
        }
        finally
        {
            try { doc?.Close(false); } catch { }
            try { app?.Quit(false); } catch { }
            ReleaseCom(doc); ReleaseCom(docs); ReleaseCom(app);
        }
    }

    private static bool ConvertExcelCom(string path, string pdf)
    {
        var t = Type.GetTypeFromProgID("Excel.Application");
        if (t == null) return false;
        dynamic? app = null; dynamic? wbs = null; dynamic? wb = null;
        try
        {
            app = Activator.CreateInstance(t);
            if (app == null) return false;
            app.Visible = false;
            app.DisplayAlerts = false;
            wbs = app.Workbooks;
            wb = wbs.Open(path, 0, true);
            wb.ExportAsFixedFormat(0, pdf);
            return true;
        }
        finally
        {
            try { wb?.Close(false); } catch { }
            try { app?.Quit(); } catch { }
            ReleaseCom(wb); ReleaseCom(wbs); ReleaseCom(app);
        }
    }

    private static bool ConvertPowerPointCom(string path, string pdf)
    {
        var t = Type.GetTypeFromProgID("PowerPoint.Application");
        if (t == null) return false;
        dynamic? app = null; dynamic? pres = null;
        try
        {
            app = Activator.CreateInstance(t);
            if (app == null) return false;
            pres = app.Presentations.Open(path, -1, 0, 0);
            pres.SaveAs(pdf, 32);
            return true;
        }
        finally
        {
            try { pres?.Close(); } catch { }
            try { app?.Quit(); } catch { }
            ReleaseCom(pres); ReleaseCom(app);
        }
    }

    private static void ReleaseCom(object? o)
    {
        try { if (o != null) Marshal.FinalReleaseComObject(o); } catch { }
    }

    private static void TryDeleteDir(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return;
        try { Directory.Delete(dir, true); } catch { }
    }

}
#endif
