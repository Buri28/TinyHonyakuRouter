// 辞書（設定フォルダの dictionaries\*.json）。もとの Python 版の load_dictionary・apply_dictionary・
// mark_source_terms・restore_source_terms と同じ形式・同じ照合（大文字小文字を区別、長い語を優先、置換した文字は
// 再置換しない、原文の指定訳語は目印で守る）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Data
{
    sealed class Dictionary
    {
        /// <summary>true なら原文の指定訳語（{"source_terms": {...}}）、false なら訳文の置換。</summary>
        public bool SourceTerms { get; private set; }
        public Dictionary<string, string> Replacements { get; private set; }
        /// <summary>長い順（Python の len＝コードポイントの数。同じ長さはファイルの順）。</summary>
        public List<string> Keys { get; private set; }

        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        const string Invalid = "Expected a JSON object with nonempty keys and string values";

        /// <summary>is_dictionary_name：パスを含まない「*.json」の名前だけ。</summary>
        public static bool IsName(object value)
        {
            if (!(value is string name) || name.Contains("\0")) return false;
            // pathlib の Path(name).name == name（区切りとドライブ名を含まない）
            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0) return false;
            if (name.Length >= 2 && name[1] == ':' && ((name[0] | 0x20) >= 'a' && (name[0] | 0x20) <= 'z')) return false;
            if (name == "." || name == "..") return false;
            // Path(name).suffix.lower() == ".json"
            var dot = name.LastIndexOf('.');
            if (!(dot > 0 && dot < name.Length - 1)) return false;
            return name.Substring(dot).ToLowerInvariant() == ".json";
        }

        /// <summary>辞書を読む。読めないときは DictionaryException（文は Python 版の例外の文に近いもの）。</summary>
        public static Dictionary Load(string name)
        {
            // Path.Combine は .NET Framework では「| " < >」などで例外になるので、文字列でつないで try の中で開く。
            var (sourceTerms, replacements) = Read(AppEnv.DictionaryDir.TrimEnd('\\', '/') + "\\" + name);
            var table = replacements.ToDictionary(pair => pair.Key, pair => (string)pair.Value, StringComparer.Ordinal);
            return new Dictionary
            {
                SourceTerms = sourceTerms,
                Replacements = table,
                Keys = replacements.Keys.OrderByDescending(Py.CodePointLength).ToList(),
            };
        }

        /// <summary>辞書のファイルを読み、原文の指定訳語か（SourceTerms）と、ファイルの順のままの項目を返す。
        /// 読めない・形式が違うときは DictionaryException。</summary>
        public static (bool SourceTerms, JsonObject Replacements) Read(string path)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException
                                          || error is ArgumentException || error is NotSupportedException)
            {
                throw new DictionaryException(Py.OsErrorText(error, Py.PathText(path)));
            }
            string text;
            try
            {
                var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                text = StrictUtf8.GetString(bytes, start, bytes.Length - start);
            }
            catch (DecoderFallbackException) { throw new DictionaryException("'utf-8' codec can't decode the file"); }
            object data;
            try { data = Json.Parse(text); }
            catch (JsonException error) { throw new DictionaryException(error.Message); }
            // 入れ子の {"source_terms": {...}} だけが原文の指定訳語。平らな "source_terms" はふつうの置換の1項目。
            var obj = data as JsonObject;
            var sourceTerms = obj != null && obj.Get("source_terms") is JsonObject;
            if (sourceTerms && obj.Count != 1)
                throw new DictionaryException("Expected only the source_terms object in a source dictionary");
            var replacements = sourceTerms ? (JsonObject)obj.Get("source_terms") : obj;
            if (replacements == null || replacements.Any(pair => pair.Key.Length == 0 || !(pair.Value is string)))
                throw new DictionaryException(Invalid);
            // JSON では書けても UTF-8 の応答に書けない文字（対になっていないサロゲート）は受け付けない。
            if (replacements.Any(pair => Py.HasLoneSurrogate(pair.Key) || Py.HasLoneSurrogate((string)pair.Value)))
                throw new DictionaryException("'utf-8' codec can't encode a surrogate: surrogates not allowed");
            return (sourceTerms, replacements);
        }

        /// <summary>json.dump(replacements, ensure_ascii=False, indent=2) と同じ書き方（辞書の編集と同梱の辞書の追加で使う）。</summary>
        public static string ToJson(JsonObject data)
        {
            if (data.Count == 0) return "{}";
            var b = new StringBuilder("{\n");
            var first = true;
            foreach (var pair in data)
            {
                if (!first) b.Append(",\n");
                first = false;
                b.Append("  ").Append(Json.Serialize(pair.Key, false)).Append(": ").Append(Json.Serialize(pair.Value, false));
            }
            return b.Append("\n}").ToString();
        }

        /// <summary>apply_dictionary：訳文の中の語を置き換える（置き換えた文字は見直さない）。</summary>
        public static string Apply(string translation, Dictionary dictionary)
        {
            if (dictionary == null || dictionary.Keys.Count == 0) return translation;
            return Scan(translation, dictionary.Keys, false, key => dictionary.Replacements[key]);
        }

        /// <summary>mark_source_terms：原文の一致した語を目印（__THR0__ など）に置き換える。語の境界（英数字・_・結合文字）で照合する。</summary>
        public static (string Marked, Dictionary<string, string> Terms, string Prefix) MarkSourceTerms(
            string text, Dictionary dictionary)
        {
            var prefix = "__THR";
            while (text.Contains(prefix)) prefix += "X";
            var terms = new Dictionary<string, string>(StringComparer.Ordinal);
            var order = new List<string>();
            if (dictionary.Replacements.Count == 0) return (text, terms, prefix);
            var marked = Scan(text, dictionary.Keys, true, key =>
            {
                var marker = prefix + terms.Count.ToString(CultureInfo.InvariantCulture) + "__";
                terms[marker] = dictionary.Replacements[key];
                return marker;
            });
            return (marked, terms, prefix);
        }

        /// <summary>restore_source_terms：訳文の目印を指定訳語に戻す。目印が欠けた・重なった訳は null（使わない・キャッシュしない）。</summary>
        public static string RestoreSourceTerms(string translation, Dictionary<string, string> terms, string prefix)
        {
            var markers = new Regex(Regex.Escape(prefix) + "[0-9]+__", RegexOptions.CultureInvariant);
            var count = 0;
            for (var at = translation.IndexOf(prefix, StringComparison.Ordinal); at >= 0;
                 at = translation.IndexOf(prefix, at + prefix.Length, StringComparison.Ordinal))
                count++;
            var found = markers.Matches(translation).Cast<Match>().Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal);
            if (count != terms.Count || !found.SequenceEqual(terms.Keys.OrderBy(v => v, StringComparer.Ordinal)))
                return null;
            return markers.Replace(translation, match => terms[match.Value]);
        }

        // Python の re で「長い順の語の選択（|）」を左から重ならずに当てるのと同じ。wordBoundary のときは
        // (?<!\w)(?:語)(?!\w) の \w を Python と同じ（文字・数字・_ と、結合文字）にして、コードポイント単位で見る。
        static string Scan(string text, List<string> keys, bool wordBoundary, Func<string, string> replace)
        {
            var b = new StringBuilder();
            var i = 0;
            while (i < text.Length)
            {
                string hit = null;
                if (!wordBoundary || !WordBefore(text, i))
                {
                    foreach (var key in keys)
                    {
                        if (string.CompareOrdinal(text, i, key, 0, key.Length) != 0 || i + key.Length > text.Length) continue;
                        if (wordBoundary && WordAt(text, i + key.Length)) continue;
                        hit = key;
                        break;
                    }
                }
                if (hit != null)
                {
                    b.Append(replace(hit));
                    i += hit.Length;
                }
                else
                {
                    b.Append(text[i]);
                    i++;
                }
            }
            return b.ToString();
        }

        static bool WordBefore(string text, int index)
        {
            if (index == 0) return false;
            var start = index - 1;
            if (char.IsLowSurrogate(text[start]) && start > 0 && char.IsHighSurrogate(text[start - 1])) start--;
            return IsWord(text, start);
        }

        static bool WordAt(string text, int index) => index < text.Length && IsWord(text, index);

        static bool IsWord(string text, int index)
        {
            if (text[index] == '_') return true;
            switch (CharUnicodeInfo.GetUnicodeCategory(text, index))
            {
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.ModifierLetter:
                case UnicodeCategory.OtherLetter:
                case UnicodeCategory.DecimalDigitNumber:
                case UnicodeCategory.LetterNumber:
                case UnicodeCategory.OtherNumber:
                case UnicodeCategory.NonSpacingMark:
                case UnicodeCategory.SpacingCombiningMark:
                case UnicodeCategory.EnclosingMark:
                    return true;
                default:
                    return false;
            }
        }
    }

    sealed class DictionaryException : Exception
    {
        public DictionaryException(string message) : base(message) { }
    }
}
