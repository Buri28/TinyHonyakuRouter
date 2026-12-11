// Python 版と同じ結果にするための小さな関数（str.strip・int()・repr・str(Path)・Path.home()）。
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TinyHonyakuRouter.Util
{
    static class Py
    {
        /// <summary>Python の str.isspace() が真になる文字（Unicode の空白。.NET の char.IsWhiteSpace と違い U+001C〜U+001F も含む）。</summary>
        public static bool IsSpace(char c) =>
            (c >= '\t' && c <= '\r') || (c >= '\x1c' && c <= ' ') || c == '\x85' || c == '\xa0' || c == '\u1680'
            || (c >= '\u2000' && c <= '\u200a') || c == '\u2028' || c == '\u2029' || c == '\u202f' || c == '\u205f'
            || c == '\u3000';

        /// <summary>Python の str.strip()。</summary>
        public static string Strip(string text)
        {
            int start = 0, end = text.Length;
            while (start < end && IsSpace(text[start])) start++;
            while (end > start && IsSpace(text[end - 1])) end--;
            return text.Substring(start, end - start);
        }

        /// <summary>Python の int(text)：前後の空白・符号・数字の間の「_」を受け付ける。</summary>
        public static bool TryParseInt(string text, out long value)
        {
            value = 0;
            if (text == null) return false;
            var s = Strip(text);
            var negative = false;
            if (s.StartsWith("+") || s.StartsWith("-")) { negative = s[0] == '-'; s = s.Substring(1); }
            if (s.Length == 0 || s[0] == '_' || s[s.Length - 1] == '_' || s.Contains("__")) return false;
            var digits = new StringBuilder();
            foreach (var c in s)
            {
                if (c == '_') continue;
                var d = CharUnicodeInfo.GetDecimalDigitValue(c);
                if (d < 0) return false;
                digits.Append((char)('0' + d));
            }
            if (!long.TryParse(digits.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out value))
                return false;
            if (negative) value = -value;
            return true;
        }

        /// <summary>Python の repr(str)（エラー文の {name!r} に使う）。</summary>
        public static string Repr(string text)
        {
            var quote = text.Contains("'") && !text.Contains("\"") ? '"' : '\'';
            var b = new StringBuilder().Append(quote);
            foreach (var c in text)
            {
                if (c == quote || c == '\\') b.Append('\\').Append(c);
                else if (c == '\n') b.Append("\\n");
                else if (c == '\r') b.Append("\\r");
                else if (c == '\t') b.Append("\\t");
                else if (c < 0x20 || (c >= 0x7f && c < 0xa1)) b.Append("\\x").Append(((int)c).ToString("x2"));
                else if (char.IsSurrogate(c)) b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            return b.Append(quote).ToString();
        }

        /// <summary>str(pathlib.Path(text)) と同じ表記（区切りを \ に、重なった区切り・末尾の区切り・「.」を除く）。</summary>
        public static string PathText(string text)
        {
            if (string.IsNullOrEmpty(text)) return ".";
            var s = text.Replace('/', '\\');
            var prefix = "";
            if (s.StartsWith("\\\\")) { prefix = "\\\\"; s = s.Substring(2); }
            else if (s.Length >= 2 && s[1] == ':') { prefix = s.Substring(0, 2); s = s.Substring(2); }
            var rooted = s.StartsWith("\\");
            var parts = s.Split('\\').Where(part => part.Length > 0 && part != ".").ToArray();
            var body = string.Join("\\", parts);
            var result = prefix + (rooted ? "\\" : "") + body;
            return result.Length == 0 ? "." : result;
        }

        /// <summary>Path.home()（Python 3.12 の Windows）：USERPROFILE、無ければ HOMEDRIVE＋HOMEPATH。</summary>
        public static string Home()
        {
            var profile = Environment.GetEnvironmentVariable("USERPROFILE");
            if (profile != null) return profile;
            var homePath = Environment.GetEnvironmentVariable("HOMEPATH");
            if (homePath != null) return (Environment.GetEnvironmentVariable("HOMEDRIVE") ?? "") + homePath;
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        /// <summary>画面に出すときの str(value)（None・True・False は Python と同じ書き方）。</summary>
        public static string Str(object value)
        {
            switch (value)
            {
                case null: return "None";
                case bool flag: return flag ? "True" : "False";
                case string text: return text;
                default: return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>Python の str.format(**values) の名前付きの置き換え（「{{」「}}」も扱う）。</summary>
        public static string Format(string template, params (string Name, object Value)[] values)
        {
            if (values.Length == 0) return template;
            var b = new StringBuilder();
            for (var i = 0; i < template.Length; i++)
            {
                var c = template[i];
                if (c == '{' && i + 1 < template.Length && template[i + 1] == '{') { b.Append('{'); i++; continue; }
                if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { b.Append('}'); i++; continue; }
                if (c == '{')
                {
                    var close = template.IndexOf('}', i);
                    var name = template.Substring(i + 1, close - i - 1);
                    var match = values.FirstOrDefault(v => v.Name == name);
                    if (match.Name == null) throw new FormatKeyException(name);
                    b.Append(Convert.ToString(match.Value, CultureInfo.InvariantCulture));
                    i = close;
                    continue;
                }
                b.Append(c);
            }
            return b.ToString();
        }

        /// <summary>UTF-8 に書けない文字（対になっていないサロゲート）を含むか。Python の str.encode("utf-8") が失敗する場合。</summary>
        public static bool HasLoneSurrogate(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]))
                {
                    if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
                    return true;
                }
                if (char.IsLowSurrogate(text[i])) return true;
            }
            return false;
        }

        /// <summary>Python の len(str)（コードポイントの数）。</summary>
        public static int CodePointLength(string text)
        {
            var count = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
                count++;
            }
            return count;
        }

        /// <summary>Python の OSError の文（例：[Errno 2] No such file or directory: 'C:\\x'）に近い文。</summary>
        public static string OsErrorText(Exception error, string path)
        {
            switch (error)
            {
                case FileNotFoundException _:
                case DirectoryNotFoundException _:
                    return "[Errno 2] No such file or directory: " + Repr(path);
                case UnauthorizedAccessException _:
                    return "[Errno 13] Permission denied: " + Repr(path);
                case ArgumentException _:
                case NotSupportedException _:
                    return "[Errno 22] Invalid argument: " + Repr(path);
                default:
                    return error.Message;
            }
        }
    }

    sealed class FormatKeyException : Exception
    {
        public FormatKeyException(string name) : base(name) { }
    }
}
