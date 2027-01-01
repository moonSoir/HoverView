using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using Color = System.Windows.Media.Color;

namespace PeekScope.UI;

/// <summary>
/// Сопоставление расширений файлов со встроенными подсветками AvalonEdit
/// и дополнительная подсветка ключевых слов Ren'Py поверх Python.
/// </summary>
public static class CodeHighlighting
{
    private static readonly Dictionary<string, string> ExtensionToSyntax = new(StringComparer.OrdinalIgnoreCase)
    {
        [".py"] = "Python",
        [".pyw"] = "Python",
        [".rpy"] = "Python", // базовая подсветка Python + ключевые слова Ren'Py ниже
        [".html"] = "HTML",
        [".htm"] = "HTML",
        [".xhtml"] = "ASP/XHTML",
        [".css"] = "CSS",
        [".js"] = "JavaScript",
        [".mjs"] = "JavaScript",
        [".jsx"] = "JavaScript",
        [".json"] = "Json",
        [".cs"] = "C#",
        [".cpp"] = "C++",
        [".cc"] = "C++",
        [".cxx"] = "C++",
        [".h"] = "C++",
        [".hpp"] = "C++",
        [".java"] = "Java",
        [".php"] = "PHP",
        [".ps1"] = "PowerShell",
        [".xml"] = "XML",
        [".xaml"] = "XML",
        [".config"] = "XML",
        [".sql"] = "TSQL",
    };

    private static readonly Dictionary<string, string> ExtraSyntax = new(StringComparer.OrdinalIgnoreCase)
    {
        [".ts"] = "TypeScript", [".tsx"] = "TypeScript",
        [".go"] = "Go", [".rs"] = "Rust", [".rb"] = "Ruby",
        [".sh"] = "Bash", [".bash"] = "Bash", [".zsh"] = "Bash",
        [".kt"] = "Kotlin", [".kts"] = "Kotlin", [".swift"] = "Swift", [".lua"] = "Lua",
        [".yaml"] = "YAML", [".yml"] = "YAML", [".toml"] = "TOML",
        [".dockerfile"] = "Dockerfile",
        [".scala"] = "Scala", [".dart"] = "Dart", [".pl"] = "Perl", [".pm"] = "Perl",
        [".hs"] = "Haskell", [".groovy"] = "Groovy", [".gradle"] = "Groovy",
        [".bat"] = "Batch", [".cmd"] = "Batch",
        [".vue"] = "HTML", [".svelte"] = "HTML"
    };

    public static bool TryGetSyntaxName(string extension, out string syntaxName)
    {
        if (ExtensionToSyntax.TryGetValue(extension, out syntaxName!)) return true;
        if (ExtraSyntax.TryGetValue(extension, out syntaxName!)) return true;
        syntaxName = "";
        return false;
    }

    public static bool IsRenPy(string extension) =>
        extension.Equals(".rpy", StringComparison.OrdinalIgnoreCase);

    public static IHighlightingDefinition? GetDefinition(string extension)
    {
        string name;
        if (ExtensionToSyntax.TryGetValue(extension, out var builtInName))
            name = builtInName;
        else if (!ExtraSyntax.TryGetValue(extension, out name!))
            return null;
        return HighlightingManager.Instance.GetDefinition(name) ?? MoreHighlighting.GetDefinition(name);
    }
}

/// <summary>
/// Подсвечивает ключевые слова Ren'Py поверх стандартной подсветки Python.
/// </summary>
public sealed class RenPyKeywordTransformer : DocumentColorizingTransformer
{
    private static readonly Regex KeywordRegex = new(
        @"\b(?:label|jump|call|return|menu|screen|init|python|define|default|scene|show|hide|with|play|stop|pause|queue|voice|window|transform|style|image|if|elif|else|while|for|in|pass|true|True|false|False|None|using|at|as|be|behind|onlayer|zorder|tag|expression|renpy|text|button|frame|vbox|hbox|grid|viewport|use|key|timer|action|add|nvl|centered|extend)\b",
        RegexOptions.Compiled);

    private static readonly SolidColorBrush KeywordBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x56, 0x9C, 0xD6)));

    private static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    protected override void ColorizeLine(DocumentLine line)
    {
        try
        {
            string text = CurrentContext.Document.GetText(line);
            foreach (Match m in KeywordRegex.Matches(text))
            {
                int start = line.Offset + m.Index;
                ChangeLinePart(start, start + m.Length, element =>
                {
                    element.TextRunProperties.SetForegroundBrush(KeywordBrush);
                });
            }
        }
        catch { }
    }
}
