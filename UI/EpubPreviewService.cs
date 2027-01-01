using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using HtmlAgilityPack;

namespace PeekScope.UI;

/// <summary>Загрузка EPUB (zip + XHTML) — доступна в обеих сборках.</summary>
internal static class EpubPreviewService
{
    public static Task<DocModel> LoadAsync(string path, CancellationToken token)
    {
        return Task.Run(() => Load(path, token), token);
    }

    public static DocModel Load(string path, CancellationToken token)
    {
        var model = new DocModel();
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var container = zip.GetEntry("META-INF/container.xml");
            if (container == null) throw new InvalidOperationException("EPUB: container.xml not found");
            XDocument containerDoc;
            using (var s = container.Open()) containerDoc = XDocument.Load(s);
            string? opfPath = containerDoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
            if (string.IsNullOrEmpty(opfPath)) throw new InvalidOperationException("EPUB: rootfile not found");
            var opfEntry = zip.GetEntry(opfPath.Replace('\\', '/'));
            if (opfEntry == null) throw new InvalidOperationException("EPUB: package not found");
            XDocument opf;
            using (var s = opfEntry.Open()) opf = XDocument.Load(s);
            string baseDir = Path.GetDirectoryName(opfPath)?.Replace('\\', '/') ?? "";
            var manifest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in opf.Descendants().Where(e => e.Name.LocalName == "item"))
            {
                string? id = item.Attribute("id")?.Value;
                string? href = item.Attribute("href")?.Value;
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(href))
                    manifest[id] = href;
            }

            int blocks = 0;
            foreach (var itemref in opf.Descendants().Where(e => e.Name.LocalName == "itemref"))
            {
                token.ThrowIfCancellationRequested();
                string? idref = itemref.Attribute("idref")?.Value;
                if (idref == null || !manifest.TryGetValue(idref, out var href)) continue;
                string entryPath = string.IsNullOrEmpty(baseDir) ? href : baseDir + "/" + href;
                entryPath = NormalizeZipPath(entryPath);
                var entry = zip.GetEntry(entryPath);
                if (entry == null) continue;
                string html;
                using (var sr = new StreamReader(entry.Open(), Encoding.UTF8, true))
                    html = sr.ReadToEnd();
                var hdoc = new HtmlAgilityPack.HtmlDocument();
                hdoc.LoadHtml(html);
                var nodes = hdoc.DocumentNode.SelectNodes("//h1|//h2|//h3|//h4|//h5|//h6|//p|//li|//pre|//blockquote|//td|//img");
                if (nodes == null) continue;
                foreach (var node in nodes)
                {
                    token.ThrowIfCancellationRequested();
                    if (node.Name.Equals("img", StringComparison.OrdinalIgnoreCase))
                    {
                        string src = node.GetAttributeValue("src", "");
                        if (string.IsNullOrWhiteSpace(src)) continue;
                        try
                        {
                            string dir = entryPath.Contains('/') ? entryPath.Substring(0, entryPath.LastIndexOf('/') + 1) : "";
                            string imgPath = NormalizeZipPath(dir + Uri.UnescapeDataString(src));
                            var imgEntry = zip.GetEntry(imgPath);
                            if (imgEntry == null) continue;
                            using var es = imgEntry.Open();
                            using var ms = new MemoryStream();
                            es.CopyTo(ms);
                            ms.Position = 0;
                            var bmp = new BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.StreamSource = ms;
                            bmp.EndInit();
                            bmp.Freeze();
                            model.Blocks.Add(new DocBlock { Kind = "image", Image = bmp });
                            if (++blocks >= 500) return model;
                        }
                        catch { }
                        continue;
                    }
                    string text = HtmlEntity.DeEntitize(node.InnerText ?? "").Trim();
                    if (string.IsNullOrEmpty(text)) continue;
                    string tag = node.Name.ToLowerInvariant();
                    if (tag.StartsWith("h") && tag.Length == 2 && int.TryParse(tag.Substring(1), out int level))
                        model.Blocks.Add(new DocBlock { Kind = "h", Level = level, Text = text });
                    else
                        model.Blocks.Add(new DocBlock { Kind = "p", Text = text });
                    if (++blocks >= 500) return model;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            model.Error = ex.Message;
        }
        return model;
    }

    private static string NormalizeZipPath(string path)
    {
        var parts = new List<string>();
        foreach (var p in path.Replace('\\', '/').Split('/'))
        {
            if (p == "" || p == ".") continue;
            if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else parts.Add(p);
        }
        return string.Join("/", parts);
    }
}
