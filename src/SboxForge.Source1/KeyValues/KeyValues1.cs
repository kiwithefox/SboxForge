using System.Text;

namespace SboxForge.Source1.KeyValues;

/// <summary>KeyValues1 node. Duplicate keys are preserved in Pairs, in source order.</summary>
public sealed class KeyValuesNode
{
    public string Name { get; set; } = "";
    public List<KeyValuePair<string, string>> Pairs { get; set; } = new();
    public List<KeyValuesNode> Children { get; set; } = new();

    public string? Get(string key)
    {
        string? value = null;
        foreach (var kv in Pairs)
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) value = kv.Value;
        return value;
    }

    public string Get(string key, string fallback) => Get(key) ?? fallback;

    public IEnumerable<string> GetAll(string key)
    {
        foreach (var kv in Pairs)
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) yield return kv.Value;
    }

    public bool Has(string key) => Pairs.Any(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));

    public void Set(string key, string value)
    {
        for (int i = Pairs.Count - 1; i >= 0; i--)
        {
            if (string.Equals(Pairs[i].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                Pairs[i] = new KeyValuePair<string, string>(key, value);
                return;
            }
        }
        Pairs.Add(new KeyValuePair<string, string>(key, value));
    }

    public void Remove(string key) => Pairs.RemoveAll(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));

    public int CountPairsDeep() => Pairs.Count + Children.Sum(c => c.CountPairsDeep());
}

/// <summary>Tolerant KeyValues1 reader for entity lumps, VMT/VMF and Steam VDF files.</summary>
public static class KeyValues1
{
    private struct Token
    {
        public string Text;
        public bool IsQuoted;
        public bool IsOpen;
        public bool IsClose;
    }

    public static KeyValuesNode Parse(string text)
    {
        var tokens = Tokenize(text);
        int pos = 0;
        var root = new KeyValuesNode();
        ParseBody(tokens, ref pos, root, isRoot: true);
        return root;
    }

    public static KeyValuesNode? ParseSingleBlock(string text)
    {
        var root = Parse(text);
        return root.Children.FirstOrDefault() ?? (root.Pairs.Count > 0 ? root : null);
    }

    private static void ParseBody(List<Token> tokens, ref int pos, KeyValuesNode node, bool isRoot)
    {
        while (pos < tokens.Count)
        {
            var t = tokens[pos];
            if (t.IsClose)
            {
                pos++;
                if (!isRoot) return;
                continue;
            }
            if (t.IsOpen)
            {
                pos++;
                var anon = new KeyValuesNode();
                ParseBody(tokens, ref pos, anon, isRoot: false);
                node.Children.Add(anon);
                continue;
            }
            string key = t.Text;
            pos++;
            if (pos >= tokens.Count) { node.Pairs.Add(new KeyValuePair<string, string>(key, "")); break; }
            var next = tokens[pos];
            if (next.IsOpen)
            {
                pos++;
                var child = new KeyValuesNode { Name = key };
                ParseBody(tokens, ref pos, child, isRoot: false);
                node.Children.Add(child);
            }
            else if (next.IsClose)
            {
                node.Pairs.Add(new KeyValuePair<string, string>(key, ""));
            }
            else
            {
                pos++;
                node.Pairs.Add(new KeyValuePair<string, string>(key, next.Text));
            }
        }
    }

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        int i = 0, n = text.Length;
        // Skip UTF-8 BOM if present.
        if (n > 0 && text[0] == '\uFEFF') i = 1;
        while (i < n)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                while (i < n && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < n && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < n && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i = System.Math.Min(n, i + 2);
                continue;
            }
            if (c == '{') { tokens.Add(new Token { IsOpen = true, Text = "{" }); i++; continue; }
            if (c == '}') { tokens.Add(new Token { IsClose = true, Text = "}" }); i++; continue; }
            if (c == '[')
            {
                // Platform conditional such as [$WIN32] or [!$X360]: skip the bracket token.
                int depth = 1;
                i++;
                while (i < n && depth > 0)
                {
                    if (text[i] == '[') depth++;
                    else if (text[i] == ']') depth--;
                    i++;
                }
                continue;
            }
            if (c == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < n)
                {
                    char ch = text[i++];
                    if (ch == '"') break;
                    if (ch == '\\' && i < n)
                    {
                        // Valve KeyValues only unescapes \" and \\ inside quoted strings. Other backslash sequences
                        // stay verbatim: VMT texture paths use backslashes ("de_nuke\nukroofa" is a folder, not a newline).
                        char esc = text[i++];
                        if (esc == '"' || esc == '\\') sb.Append(esc);
                        else { sb.Append('\\'); sb.Append(esc); }
                    }
                    else sb.Append(ch);
                }
                tokens.Add(new Token { Text = sb.ToString(), IsQuoted = true });
                continue;
            }
            // Unquoted token.
            int start = i;
            while (i < n && !char.IsWhiteSpace(text[i]) && text[i] != '{' && text[i] != '}' && text[i] != '"') i++;
            tokens.Add(new Token { Text = text.Substring(start, i - start) });
        }
        return tokens;
    }
}
