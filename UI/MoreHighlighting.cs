using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace PeekScope.UI;

/// <summary>Доп. языки подсветки, генерируемые как XSHD (без новых DLL, ~десятки КБ кода).</summary>
internal static class MoreHighlighting
{
    private static readonly Dictionary<string, string> XshdBySyntax = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, IHighlightingDefinition?> Cache = new(StringComparer.OrdinalIgnoreCase);

    static MoreHighlighting()
    {
        Add("TypeScript", ".ts,.tsx", "import export from default class interface type enum extends implements public private protected readonly static async await function return const let var if else for while do switch case break continue new this super throw try catch finally typeof instanceof keyof as in of void null undefined true false", "string number boolean any unknown never void", "//", "/\\*", "\\*/", null);
        Add("Go", ".go", "package import func type struct interface var const return if else for range switch case default break continue defer go chan map select fallthrough goto nil true false", "string int int32 int64 uint uint32 uint64 float32 float64 bool byte rune error", "//", "/\\*", "\\*/", null);
        Add("Rust", ".rs", "fn let mut const static struct enum trait impl pub use mod crate self super match if else loop while for in return break continue as where unsafe async await move dyn ref type true false", "i8 i16 i32 i64 u8 u16 u32 u64 f32 f64 usize isize bool char str String Vec Option Result Box", "//", "/\\*", "\\*/", null);
        Add("Ruby", ".rb", "def end class module if elsif else unless while until for in do return break next yield begin rescue ensure raise require include extend attr_accessor attr_reader attr_writer self nil true false and or not then when case lambda proc", "String Integer Float Array Hash Symbol", "#", null, null, null);
        Add("Bash", ".sh,.bash,.zsh", "if then else elif fi for in do done while until case esac function return exit echo cd export local readonly declare source alias unset test", "string int", "#", null, null, null);
        Add("Kotlin", ".kt,.kts", "package import fun val var class object interface data sealed enum open override private public protected internal companion init constructor if else when for while do return break continue try catch finally throw null true false is in as typealias suspend lateinit", "String Int Long Double Float Boolean Any Unit Nothing List Map Set", "//", "/\\*", "\\*/", null);
        Add("Swift", ".swift", "import func var let class struct enum protocol extension if else guard switch case default for in while repeat return break continue defer do try catch throw throws nil true false self Self init deinit public private internal fileprivate open static final override weak mutating", "String Int Double Float Bool Array Dictionary Optional Set", "//", "/\\*", "\\*/", null);
        Add("Lua", ".lua", "function local end if then elseif else for in do while repeat until return break goto nil true false and or not", "string number boolean table", "--", "--\\[\\[", "\\]\\]", null);
        Add("YAML", ".yaml,.yml", "true false null yes no on off", "string number", "#", null, null, "^[ \\t]*[\\w.-]+(?=\\s*:)");
        Add("TOML", ".toml", "true false", "string number", "#", null, null, "^[ \\t]*[\\w.-]+(?=\\s*=)");
        Add("Dockerfile", ".dockerfile", "FROM RUN CMD LABEL MAINTAINER EXPOSE ENV ADD COPY ENTRYPOINT VOLUME USER WORKDIR ARG ONBUILD STOPSIGNAL HEALTHCHECK SHELL AS", "string", "#", null, null, null, true);
        Add("Scala", ".scala", "package import class object trait case def val var if else match for while do yield new this super with extends return true false null sealed implicit override", "String Int Long Double Float Boolean List Map Option", "//", "/\\*", "\\*/", null);
        Add("Dart", ".dart", "import export library part class abstract extends implements with mixin enum typedef if else for while do switch case default return break continue new const final var late required static async await try catch finally throw rethrow null true false", "String int double bool List Map Set", "//", "/\\*", "\\*/", null);
        Add("Perl", ".pl,.pm", "sub my our local use package if elsif else unless while until for foreach do last next redo return require bless ref undef", "string int", "#", null, null, null);
        Add("Haskell", ".hs", "module import where let in data type newtype class instance deriving if then else case of do return", "Int Integer Float Double Bool String Char", "--", "\\{-", "-\\}", null);
        Add("Groovy", ".groovy,.gradle", "package import class interface def if else for while switch case default return new this super static final public private protected void true false null", "String int long double boolean List Map", "//", "/\\*", "\\*/", null);
        Add("Batch", ".bat,.cmd", "echo set if else for in do goto call exit rem pause cd md rd del copy move start setlocal endlocal", "string", "rem ", null, null, null);
    }

    private static void Add(string name, string extensions, string keywords, string types, string lineComment,
        string? blockBegin, string? blockEnd, string? keyRule, bool lineStartKeywords = false)
    {
        var rules = new List<string>();
        if (!string.IsNullOrEmpty(blockBegin))
            rules.Add($"<Span color=\"Comment\" multiline=\"true\" begin=\"{SecurityElement.Escape(blockBegin)}\" end=\"{SecurityElement.Escape(blockEnd)}\" />");
        if (!string.IsNullOrEmpty(lineComment))
            rules.Add($"<Rule color=\"Comment\">{SecurityElement.Escape(lineComment)}.*</Rule>");
        rules.Add("<Span color=\"String\" begin=\"&quot;\" end=\"&quot;\" />");
        rules.Add("<Span color=\"String\" begin=\"'\" end=\"'\" />");
        if (keyRule != null)
            rules.Add($"<Rule color=\"Type\">{SecurityElement.Escape(keyRule)}</Rule>");
        rules.Add("<Rule color=\"Number\">\\b0[xX][0-9a-fA-F]+\\b|\\b\\d+(\\.\\d+)?\\b</Rule>");

        string kwRules = "";
        if (lineStartKeywords)
        {
            var parts = keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            kwRules += $"<Rule color=\"Keyword\">^\\s*({string.Join("|", parts)})\\b</Rule>";
        }
        else
        {
            kwRules += "<Keywords color=\"Keyword\">";
            foreach (var w in keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                kwRules += $"<Word>{SecurityElement.Escape(w)}</Word>";
            kwRules += "</Keywords>";
        }
        if (!string.IsNullOrEmpty(types))
        {
            kwRules += "<Keywords color=\"Type\">";
            foreach (var w in types.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                kwRules += $"<Word>{SecurityElement.Escape(w)}</Word>";
            kwRules += "</Keywords>";
        }

        string xshd = $@"<SyntaxDefinition name=""{SecurityElement.Escape(name)}"" extensions=""{SecurityElement.Escape(extensions)}"" xmlns=""http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008"">
  <Color name=""Comment"" foreground=""#57A64A"" />
  <Color name=""String"" foreground=""#D69D85"" />
  <Color name=""Number"" foreground=""#B5CEA8"" />
  <Color name=""Keyword"" foreground=""#569CD6"" />
  <Color name=""Type"" foreground=""#4EC9B0"" />
  <RuleSet>
    {string.Join("\n    ", rules)}
    {kwRules}
  </RuleSet>
</SyntaxDefinition>";
        XshdBySyntax[name] = xshd;
    }

    public static bool Has(string syntaxName) => XshdBySyntax.ContainsKey(syntaxName);

    public static IHighlightingDefinition? GetDefinition(string syntaxName)
    {
        if (!XshdBySyntax.TryGetValue(syntaxName, out var xshd)) return null;
        if (Cache.TryGetValue(syntaxName, out var cached)) return cached;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xshd));
            var def = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            Cache[syntaxName] = def;
            return def;
        }
        catch
        {
            Cache[syntaxName] = null;
            return null;
        }
    }
}
