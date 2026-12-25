using System.Text;
using System.Text.Json;

using Kiln.Settings;

namespace Kiln.Tests.Settings;

/// <summary>
/// Random documents, with comments and trailing commas in odd places, through <see cref="SettingsText"/>, checked against the
/// system's own reader. A normal run tries the same ones every time; <c>KILN_SETTINGS_FUZZ=20000</c> tries more.
/// </summary>
public class SettingsFuzzTests
{
    private static readonly int Count = int.TryParse(Environment.GetEnvironmentVariable("KILN_SETTINGS_FUZZ"), out var n) ? n : 2000;

    private static readonly (string Path, string[] Raws)[] Targets =
    [
        ("vim", ["true", "false"]), ("vimClipboard", ["true", "false"]), ("autocomplete", ["true", "false"]), ("cursorLine", ["true", "false"]),
        ("restoreSession", ["true", "false"]), ("confirmDangerous", ["\"prod\"", "\"always\"", "\"never\""]),
        ("explorer.width", ["18", "42", "100"]), ("explorer.visible", ["true", "false"]),
    ];

    private sealed class Gen(Random r)
    {
        private readonly string _nl = r.Next(4) switch { 0 => "\r\n", 1 => "", _ => "\n" };
        private readonly string _unit = r.Next(4) switch { 0 => "\t", 1 => "    ", 2 => " ", _ => "  " };
        private readonly bool _comments = r.Next(3) != 0;
        private readonly bool _odd = r.Next(3) == 0;
        private static readonly string[] Names = ["vim", "vimClipboard", "autocomplete", "history", "mouse", "restoreSession", "cursorLine", "confirmDangerous", "maxRows", "explorer", "explorer", "format", "snippets", "keys", "$schema", "other", "é😀", "// no", "/* no */", "a\"b", "", "{", "width", "visible"];
        private static readonly string[] Bodies = ["mine", "\"vim\": true,", "{ } , :", "é😀 日本", "/ * /", "", "}", "\\", "'\""];

        public string Nl => _nl;

        private string Name(string name)
        {
            var s = new StringBuilder("\"");
            foreach (var c in name)
                s.Append(!char.IsSurrogate(c) && r.Next(12) == 0 ? $"\\u{(int)c:x4}" : c switch { '"' => "\\\"", '\\' => "\\\\", _ => c.ToString() });
            return s.Append('"').ToString();
        }

        private string Trivia(int depth, bool breaks)
        {
            var s = new StringBuilder();
            if (_comments && r.Next(5) == 0) s.Append(r.Next(2) == 0 ? " " : "").Append(Comment(depth));
            if (breaks) s.Append(_nl.Length == 0 ? " " : _nl + string.Concat(Enumerable.Repeat(_unit, _odd ? r.Next(5) : depth)));
            else if (r.Next(3) == 0) s.Append(r.Next(4) == 0 ? "\t" : " ");
            if (_comments && r.Next(8) == 0) s.Append(Comment(depth));
            if (_odd && _nl.Length > 0 && r.Next(10) == 0) s.Append(_nl);
            return s.ToString();
        }

        private string Comment(int depth)
        {
            var body = Bodies[r.Next(Bodies.Length)];
            if (_nl.Length > 0 && r.Next(2) == 0) return "//" + body + _nl + string.Concat(Enumerable.Repeat(_unit, depth));
            return "/*" + body + (_nl.Length > 0 && r.Next(4) == 0 ? _nl + " x" : "") + "*/";
        }

        private string Scalar() => r.Next(9) switch
        {
            0 => "true", 1 => "false", 2 => "null", 3 => "-1.5e3", 4 => "99999999999999999999999", 5 => "42", 6 => Name(Bodies[r.Next(Bodies.Length)]), 7 => "\"\"", _ => "\"a\\nb\"",
        };

        private string Value(string name, int depth)
        {
            if (name is "explorer" && r.Next(6) != 0) return Obj(depth + 1);
            if (depth > 4) return Scalar();
            return r.Next(8) switch { 0 => Obj(depth + 1), 1 => Arr(depth + 1), _ => Scalar() };
        }

        private string Arr(int depth)
        {
            var s = new StringBuilder("[");
            var n = r.Next(4);
            for (var i = 0; i < n; i++) s.Append(Trivia(depth, r.Next(2) == 0)).Append(Value("", depth)).Append(Trivia(depth, false)).Append(i < n - 1 || r.Next(3) == 0 ? "," : "");
            return s.Append(Trivia(depth - 1, r.Next(2) == 0)).Append(']').ToString();
        }

        public string Obj(int depth)
        {
            var multi = r.Next(5) != 0;
            var s = new StringBuilder("{");
            var n = r.Next(6) == 0 ? 0 : r.Next(1, 7);
            for (var i = 0; i < n; i++)
            {
                var name = Names[r.Next(Names.Length)];
                s.Append(Trivia(depth, multi && !(_odd && r.Next(4) == 0))).Append(Name(name)).Append(Trivia(depth, false)).Append(':').Append(Trivia(depth, _odd && r.Next(8) == 0))
                    .Append(Value(name, depth)).Append(Trivia(depth, _odd && r.Next(8) == 0)).Append(i < n - 1 || r.Next(3) == 0 ? "," : "");
            }
            return s.Append(Trivia(depth - 1, multi)).Append('}').ToString();
        }

        public string Document() => Trivia(0, r.Next(4) == 0) + Obj(1) + Trivia(0, r.Next(2) == 0);
    }

    private static string Canon(JsonElement e, bool last = true)
    {
        // As a reader ends up with it: the last of a repeated name.
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
                foreach (var p in e.EnumerateObject()) all[p.Name] = Canon(p.Value);
                return "{" + string.Join(",", all.Select(p => JsonSerializer.Serialize(p.Key) + ":" + p.Value)) + "}";
            case JsonValueKind.Array: return "[" + string.Join(",", e.EnumerateArray().Select(x => Canon(x))) + "]";
            default: return e.GetRawText();
        }
    }

    private static string CanonWith(JsonElement root, string[] path, string raw)
    {
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        JsonElement? child = null;
        if (root.ValueKind == JsonValueKind.Object) foreach (var p in root.EnumerateObject()) { all[p.Name] = Canon(p.Value); if (p.Name == path[0]) child = p.Value; }
        using var none = JsonDocument.Parse("0");
        all[path[0]] = path.Length == 1 ? raw : CanonWith(child ?? none.RootElement, path[1..], raw);
        return "{" + string.Join(",", all.Select(p => JsonSerializer.Serialize(p.Key) + ":" + p.Value)) + "}";
    }

    private static readonly JsonDocumentOptions Loose = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    // Whether `next` is `text` with characters put in (nothing taken out) in at most `runs` places.
    private static int Insertions(string text, string next)
    {
        // Greedy from both ends: prefix, then suffix; what is left of the old text has to be found in one piece in the new.
        var a = 0;
        while (a < text.Length && a < next.Length && text[a] == next[a]) a++;
        var b = 0;
        while (b < text.Length - a && b < next.Length - a && text[^(b + 1)] == next[^(b + 1)]) b++;
        var middle = text[a..(text.Length - b)];
        if (string.IsNullOrWhiteSpace(middle)) return 1; // the blanks of an empty object make way
        return next[a..(next.Length - b)].Contains(middle, StringComparison.Ordinal) ? 2 : 99;
    }

    [Fact]
    public void Setting_a_value_changes_that_value_only()
    {
        var failures = new List<string>();
                for (var seed = 0; seed < Count && failures.Count < 8; seed++)
        {
            var r = new Random(seed);
            var g = new Gen(r);
            var text = g.Document();
            string canonBefore;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(text, Loose); }
            catch (JsonException) { continue; }
            using var _ = doc;
            canonBefore = Canon(doc.RootElement);
            var (path, raws) = Targets[r.Next(Targets.Length)];
            var raw = raws[r.Next(raws.Length)];
            var names = path.Split('.');
            string? next;
            try { next = SettingsText.Set(text, names, raw, out var fault); }
            catch (Exception e) { failures.Add($"seed {seed} {path}={raw} threw {e.GetType().Name}: {e.Message}\n{text}"); continue; }
            if (next is null) { failures.Add($"seed {seed}: refused a document that parses\n{text}"); continue; }

            string? wrong = null;
            try
            {
                using var after = JsonDocument.Parse(next, Loose);
                if (Canon(after.RootElement) != CanonWith(doc.RootElement, names, raw)) wrong = "reads otherwise";
            }
            catch (JsonException e) { wrong = "does not parse: " + e.Message; }

            // Where the old value was, as the raw text of the last such member.
            JsonElement at = doc.RootElement; var there = true; var level = 0;
            foreach (var name in names)
            {
                if (at.ValueKind != JsonValueKind.Object) break;
                if (!at.TryGetProperty(name, out var inner)) { there = false; break; }
                at = inner; level++;
            }
            if (there)
            {
                // One place: some prefix + old value + suffix.
                var old = at.GetRawText();
                var ok = false;
                for (var i = text.IndexOf(old, StringComparison.Ordinal); i >= 0 && !ok; i = text.IndexOf(old, i + 1, StringComparison.Ordinal))
                    ok = next.StartsWith(text[..i], StringComparison.Ordinal) && next.EndsWith(text[(i + old.Length)..], StringComparison.Ordinal);
                // JsonDocument keeps the raw text without comments skipped inside a value only when there are none; allow what it cannot tell.
                if (!ok && level == names.Length) wrong ??= "something besides the value changed";
            }
            else
            {
                if (Insertions(text, next) > 2) wrong ??= "something was taken out";
                if (text.Contains('\n') && g.Nl == "\r\n" && next.Replace("\r\n", "").Contains('\n')) wrong ??= "a lone newline in a CRLF file";
            }
            if (SettingsText.Set(next, names, raw, out var _f) != next) wrong ??= "setting it again changes it again";
            var settings = SettingsText.Read(next);
            if (settings.Fault is not null || SettingsText.Raw(settings.Settings, names) != raw) wrong ??= "Kiln reads another value: " + SettingsText.Raw(settings.Settings, names);
            if (wrong is not null) failures.Add($"seed {seed} {path}={raw}: {wrong}\n--- before\n{text}\n--- after\n{next}");
        }
        Assert.True(failures.Count == 0, string.Join("\n=======\n", failures));
    }

    [Fact]
    public void Damaged_text_never_throws_and_is_refused_exactly_when_it_does_not_parse()
    {
        var failures = new List<string>();
        const string chars = "{}[]\",:/*\\\r\n 0eu-ntf\u2028\u0085\ud83d\0";
        for (var seed = 0; seed < Count && failures.Count < 8; seed++)
        {
            var r = new Random(seed);
            var text = new StringBuilder(new Gen(r).Document());
            for (var k = r.Next(1, 4); k > 0; k--)
            {
                var at = r.Next(text.Length);
                switch (r.Next(3))
                {
                    case 0: text.Remove(at, Math.Min(r.Next(1, 4), text.Length - at)); break;
                    case 1: text.Insert(at, chars[r.Next(chars.Length)]); break;
                    default: text[at] = chars[r.Next(chars.Length)]; break;
                }
                if (text.Length == 0) text.Append('{');
            }
            var s = text.ToString();
            bool good;
            try { using var d = JsonDocument.Parse(Encoding.UTF8.GetBytes(s), Loose); good = d.RootElement.ValueKind == JsonValueKind.Object; }
            catch (JsonException) { good = false; }
            if (string.IsNullOrWhiteSpace(s)) continue;
            try
            {
                var reading = SettingsText.Read(s);
                if (reading.Fault is null != good) failures.Add($"seed {seed}: fault {reading.Fault} but good={good}\n{s}");
                _ = reading.Errors; _ = reading.Summary;
                foreach (var e in reading.Errors) if (!s.Replace("\r\n", "").Contains('\r') && (e.Line < 1 || e.Line > s.Split('\n').Length)) failures.Add($"seed {seed}: line {e.Line} is not in the text\n{System.Text.Json.JsonSerializer.Serialize(s)}");
                var next = SettingsText.Set(s, ["explorer", "width"], "42", out _);
                if (next is null == good) failures.Add($"seed {seed}: Set null={next is null} good={good}\n{s}");
                // What a toggle does with settings that were read from such a file.
                foreach (var (path, _) in Targets) SettingsText.Raw(reading.Settings, path.Split('.'));
            }
            catch (Exception e) { failures.Add($"seed {seed} threw {e}\n{s}"); }
        }
        Assert.True(failures.Count == 0, string.Join("\n=======\n", failures));
    }

    [Theory]
    [InlineData("null")] [InlineData("99999999999999999999999999")] [InlineData("2147483647")] [InlineData("-2147483648")] [InlineData("1e400")] [InlineData("[]")] [InlineData("{}")] [InlineData("\"\"")]
    [InlineData("[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]")]
    [InlineData("\"\\ud800\"")]
    public void Every_setting_given_the_same_value_reads_and_can_be_changed(string raw)
    {
        string[] top = ["vim", "vimClipboard", "autocomplete", "history", "mouse", "restoreSession", "cursorLine", "confirmDangerous", "queryTimeoutSeconds", "maxRows", "explorer", "format", "snippets", "keys"];
        foreach (var text in new[]
        {
            "{" + string.Join(",", top.Select(n => $"\"{n}\": {raw}")) + "}",
            "{ \"explorer\": { \"visible\": " + raw + ", \"width\": " + raw + " }, \"format\": { \"keywordCase\": " + raw + ", \"indent\": " + raw + ", \"alignClauseBodies\": " + raw + ", \"predicatePerLine\": " + raw + " } }",
            "{ \"snippets\": { \"a\": " + raw + ", \"b\": { \"body\": " + raw + ", \"description\": " + raw + " }, \"c\": { \"body\": [" + raw + "] }, \"good\": { \"body\": \"x\" } }, \"keys\": { \"run.script\": " + raw + ", \"x\": [" + raw + "] } }",
        })
        {
            var reading = SettingsText.Read(text);
            Assert.Null(reading.Fault);
            _ = reading.Summary;
            _ = reading.Settings.Keys.Table;
            var m = Extras.Models.WithResults() with { StoredSettings = reading.Settings };
            _ = m.SnippetList;
            m.Relayout().View();
            foreach (var (path, raws) in Targets) Assert.NotNull(SettingsText.Set(text, path.Split('.'), SettingsText.Raw(reading.Settings, path.Split('.')), out _));
        }
    }
}
