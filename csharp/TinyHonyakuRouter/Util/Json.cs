// Python の json（loads / dumps）と同じに読み書きする小さな JSON。追加の DLL を使わないため自前で持つ。
// - オブジェクトはキーの順を保つ（JsonObject）。同じキーが2回あれば、最初の位置のまま後の値にする（Python の dict と同じ）。
// - 数は書かれた文字のまま持つ（JsonNumber）。設定ファイルの知らないキーを書き戻しても値が変わらない。
// - 書き出しは json.dumps の既定（区切りは ", " と ": "）。ensureAscii は json.dumps の ensure_ascii と同じ。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace TinyHonyakuRouter.Util
{
    sealed class JsonObject : IEnumerable<KeyValuePair<string, object>>
    {
        readonly List<string> order = new List<string>();
        readonly Dictionary<string, object> values = new Dictionary<string, object>(StringComparer.Ordinal);

        public int Count => order.Count;
        public IEnumerable<string> Keys => order;

        public object this[string key]
        {
            get => values[key];
            set { if (!values.ContainsKey(key)) order.Add(key); values[key] = value; }
        }

        public bool ContainsKey(string key) => values.ContainsKey(key);
        public bool TryGetValue(string key, out object value) => values.TryGetValue(key, out value);
        /// <summary>Python の dict.get(key)：無ければ null。</summary>
        public object Get(string key) => values.TryGetValue(key, out var value) ? value : null;
        public void Add(string key, object value) => this[key] = value;

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator() =>
            order.Select(key => new KeyValuePair<string, object>(key, values[key])).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>JSON の数。書かれた文字（Raw）をそのまま持つ。</summary>
    sealed class JsonNumber
    {
        public JsonNumber(string raw) { Raw = raw; }
        public string Raw { get; }
        /// <summary>Python の json が int として読む形（小数点・指数が無い）。</summary>
        public bool IsInteger => Raw.All(c => c == '-' || (c >= '0' && c <= '9'));
        public bool TryGetInt64(out long value) =>
            long.TryParse(Raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) && IsInteger;
        public override string ToString() => Raw;
    }

    sealed class JsonException : Exception
    {
        public JsonException(string message) : base(message) { }
    }

    static class Json
    {
        // Python の再帰の上限（1000）で RecursionError になる深さに近い値。深すぎる入れ子は読まない。
        const int MaxDepth = 900;

        public static object Parse(string text)
        {
            var parser = new Parser(text);
            var value = parser.Value(0);
            parser.SkipSpace();
            if (parser.Position != text.Length) throw parser.Error("Extra data");
            return value;
        }

        sealed class Parser
        {
            readonly string s;
            public int Position;
            public Parser(string text) { s = text; }

            public JsonException Error(string message)
            {
                int line = 1, column = 1;
                for (var i = 0; i < Math.Min(Position, s.Length); i++)
                {
                    if (s[i] == '\n') { line++; column = 1; } else column++;
                }
                return new JsonException($"{message}: line {line} column {column} (char {Position})");
            }

            public void SkipSpace()
            {
                while (Position < s.Length && (s[Position] == ' ' || s[Position] == '\t' || s[Position] == '\n' || s[Position] == '\r'))
                    Position++;
            }

            bool Literal(string word)
            {
                if (string.CompareOrdinal(s, Position, word, 0, word.Length) != 0) return false;
                Position += word.Length;
                return true;
            }

            public object Value(int depth)
            {
                if (depth > MaxDepth) throw Error("Too deeply nested");
                SkipSpace();
                if (Position >= s.Length) throw Error("Expecting value");
                var c = s[Position];
                if (c == '{') return Object(depth);
                if (c == '[') return Array(depth);
                if (c == '"') { Position++; return String(); }
                if (Literal("null")) return null;
                if (Literal("true")) return true;
                if (Literal("false")) return false;
                if (Literal("NaN")) return new JsonNumber("NaN");
                if (Literal("Infinity")) return new JsonNumber("Infinity");
                if (Literal("-Infinity")) return new JsonNumber("-Infinity");
                return Number();
            }

            object Number()
            {
                var start = Position;
                if (Position < s.Length && s[Position] == '-') Position++;
                if (Position < s.Length && s[Position] == '0') Position++;
                else if (Position < s.Length && s[Position] >= '1' && s[Position] <= '9')
                    while (Position < s.Length && char.IsDigit(s[Position]) && s[Position] < 128) Position++;
                else { Position = start; throw Error("Expecting value"); }
                if (Position + 1 < s.Length && s[Position] == '.' && s[Position + 1] >= '0' && s[Position + 1] <= '9')
                {
                    Position++;
                    while (Position < s.Length && s[Position] >= '0' && s[Position] <= '9') Position++;
                }
                if (Position < s.Length && (s[Position] == 'e' || s[Position] == 'E'))
                {
                    var mark = Position++;
                    if (Position < s.Length && (s[Position] == '+' || s[Position] == '-')) Position++;
                    if (Position < s.Length && s[Position] >= '0' && s[Position] <= '9')
                        while (Position < s.Length && s[Position] >= '0' && s[Position] <= '9') Position++;
                    else Position = mark;  // Python も「1e」の e を数に含めない（その後 Extra data になる）
                }
                return new JsonNumber(s.Substring(start, Position - start));
            }

            string String()
            {
                var builder = new StringBuilder();
                while (true)
                {
                    if (Position >= s.Length) throw Error("Unterminated string starting at");
                    var c = s[Position++];
                    if (c == '"') return builder.ToString();
                    if (c < 0x20) { Position--; throw Error("Invalid control character at"); }
                    if (c != '\\') { builder.Append(c); continue; }
                    if (Position >= s.Length) throw Error("Unterminated string starting at");
                    var e = s[Position++];
                    switch (e)
                    {
                        case '"': builder.Append('"'); break;
                        case '\\': builder.Append('\\'); break;
                        case '/': builder.Append('/'); break;
                        case 'b': builder.Append('\b'); break;
                        case 'f': builder.Append('\f'); break;
                        case 'n': builder.Append('\n'); break;
                        case 'r': builder.Append('\r'); break;
                        case 't': builder.Append('\t'); break;
                        case 'u': builder.Append(Hex4()); break;  // 対になっていないサロゲートも Python と同じく受け取る
                        default: Position -= 2; throw Error("Invalid \\escape");
                    }
                }
            }

            char Hex4()
            {
                if (Position + 4 > s.Length) throw Error("Invalid \\uXXXX escape");
                var hex = s.Substring(Position, 4);
                if (!hex.All(Uri.IsHexDigit)) throw Error("Invalid \\uXXXX escape");
                Position += 4;
                return (char)Convert.ToInt32(hex, 16);
            }

            JsonObject Object(int depth)
            {
                Position++;
                var result = new JsonObject();
                SkipSpace();
                if (Position < s.Length && s[Position] == '}') { Position++; return result; }
                while (true)
                {
                    SkipSpace();
                    if (Position >= s.Length || s[Position] != '"')
                        throw Error("Expecting property name enclosed in double quotes");
                    Position++;
                    var key = String();
                    SkipSpace();
                    if (Position >= s.Length || s[Position] != ':') throw Error("Expecting ':' delimiter");
                    Position++;
                    result[key] = Value(depth + 1);
                    SkipSpace();
                    if (Position < s.Length && s[Position] == ',') { Position++; continue; }
                    if (Position < s.Length && s[Position] == '}') { Position++; return result; }
                    throw Error("Expecting ',' delimiter");
                }
            }

            List<object> Array(int depth)
            {
                Position++;
                var result = new List<object>();
                SkipSpace();
                if (Position < s.Length && s[Position] == ']') { Position++; return result; }
                while (true)
                {
                    result.Add(Value(depth + 1));
                    SkipSpace();
                    if (Position < s.Length && s[Position] == ',') { Position++; continue; }
                    if (Position < s.Length && s[Position] == ']') { Position++; return result; }
                    throw Error("Expecting ',' delimiter");
                }
            }
        }

        /// <summary>json.dumps(value, ensure_ascii=ensureAscii) と同じ文字列。</summary>
        public static string Serialize(object value, bool ensureAscii)
        {
            var builder = new StringBuilder();
            Write(builder, value, ensureAscii);
            return builder.ToString();
        }

        static void Write(StringBuilder b, object value, bool ascii)
        {
            switch (value)
            {
                case null: b.Append("null"); break;
                case bool flag: b.Append(flag ? "true" : "false"); break;
                case string text: WriteString(b, text, ascii); break;
                case JsonNumber number: b.Append(number.Raw); break;
                case int n: b.Append(n.ToString(CultureInfo.InvariantCulture)); break;
                case long n: b.Append(n.ToString(CultureInfo.InvariantCulture)); break;
                case JsonObject obj:
                    b.Append('{');
                    var first = true;
                    foreach (var pair in obj)
                    {
                        if (!first) b.Append(", ");
                        first = false;
                        WriteString(b, pair.Key, ascii);
                        b.Append(": ");
                        Write(b, pair.Value, ascii);
                    }
                    b.Append('}');
                    break;
                case System.Collections.IEnumerable list:
                    b.Append('[');
                    var head = true;
                    foreach (var item in list)
                    {
                        if (!head) b.Append(", ");
                        head = false;
                        Write(b, item, ascii);
                    }
                    b.Append(']');
                    break;
                default: throw new ArgumentException("Cannot write " + value.GetType());
            }
        }

        static void WriteString(StringBuilder b, string text, bool ascii)
        {
            b.Append('"');
            foreach (var c in text)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    case '\b': b.Append("\\b"); break;
                    case '\f': b.Append("\\f"); break;
                    default:
                        if (c < 0x20 || (ascii && c > 0x7e)) b.Append("\\u").Append(((int)c).ToString("x4"));
                        else b.Append(c);
                        break;
                }
            }
            b.Append('"');
        }
    }
}
