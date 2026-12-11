// source "auto" の言語判定。かな・漢字の規則（もとの Python 版の detect_language・auto_target と同じ）を先に使い、
// それで英語になった文（かなも漢字も無い文、英語に日本語が少し混ざっただけの文）だけを CLD2 に聞く（DESIGN.md「CLD2 による言語の判定」）。
// 日本語の漢字かどうか（Python は cp932 と shift_jis_2004 で書けるかで見る）は、
// Resources/japanese_kanji.bin（正本。もとの Python 版の判定から作った）（U+3400〜U+9FFF の1文字1ビット）で引く。
using System;
using System.Collections.Generic;
using System.IO;
using TinyHonyakuRouter.Core;

namespace TinyHonyakuRouter.Translation
{
    static class Language
    {
        const int KanjiFirst = 0x3400, KanjiLast = 0x9FFF;
        static byte[] kanji;
        // 日本語の文は助詞や「です」などのかなで字数がすぐ増えるので、2倍でも英語の用語が多めに混ざった日本語の文
        // （「Expert+ の NJS は…」）は ja のまま。英語の文に名前が数文字混ざっただけなら en になる。
        const int EnglishWordsPerChar = 2;

        static byte[] Kanji
        {
            get
            {
                if (kanji != null) return kanji;
                using (var stream = typeof(Language).Assembly.GetManifestResourceStream("japanese_kanji.bin"))
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return kanji = memory.ToArray();
                }
            }
        }

        static bool IsKana(char c) => (c >= 0x3040 && c <= 0x30FF) || (c >= 0xFF66 && c <= 0xFF9F);

        static bool IsIdeograph(char c) => (c >= 0x3400 && c <= 0x4DBF) || (c >= 0x4E00 && c <= 0x9FFF);

        // 日本語の字の集まりにはあるが、日本語ではまず使わない繁体字：這們說麼嗎沒呢妳
        static bool IsChineseOnly(char c) =>
            c == '這' || c == '們' || c == '說' || c == '麼' || c == '嗎' || c == '沒'
            || c == '呢' || c == '妳';

        public static bool IsJapaneseKanji(char c)
        {
            if (c < KanjiFirst || c > KanjiLast) return false;
            var index = c - KanjiFirst;
            return (Kanji[index / 8] & (1 << (index % 8))) != 0;
        }

        static bool IsLatin(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        static bool IsHangul(char c) => (c >= 0xAC00 && c <= 0xD7AF) || (c >= 0x1100 && c <= 0x11FF) || (c >= 0x3130 && c <= 0x318F);

        static bool IsThai(char c) => c >= 0x0E00 && c <= 0x0E7F;

        static bool IsUrlStart(string text, int i) =>
            (i == 0 || !IsLatin(text[i - 1]))
            && (string.CompareOrdinal(text, i, "http://", 0, 7) == 0 || string.CompareOrdinal(text, i, "https://", 0, 8) == 0);

        /// <summary>文字の種類だけで決める判定（CLD2 を使わない）。英語の文に日本語の名前などが少し混ざっただけのとき（英単語の数が、
        /// かなと漢字の字数の EnglishWordsPerChar 倍より多い）は en。譜面の説明の「Original song by 楽音」のような文を日本語と判定して、
        /// 訳さずに返していた。そうでなければ、かながあれば ja。無くて漢字があれば、日本語の漢字でない字か
        /// IsChineseOnly の字が1つでもあれば zh、無ければ ja。どちらも無ければ、ハングルが英単語の数以上あれば ko、
        /// タイ文字が英単語の数以上あれば th、それ以外は en。
        /// （BMP の外の文字はどの範囲にも入らないので、UTF-16 の1文字ずつで見てよい）</summary>
        public static string DetectScript(string text)
        {
            int words = 0, cjk = 0, hangul = 0, thai = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (IsUrlStart(text, i))
                {
                    // URL は英単語に数えない（「原曲: https://…」のような短い日本語の文が en にならないように）
                    while (i + 1 < text.Length && text[i + 1] > ' ' && text[i + 1] < 0x7F) i++;
                    continue;
                }
                if (IsKana(c) || IsIdeograph(c)) cjk++;
                else if (IsLatin(c) && (i == 0 || !IsLatin(text[i - 1]))) words++;
                else if (IsHangul(c)) hangul++;
                else if (IsThai(c)) thai++;
            }
            if (cjk > 0 && words > cjk * EnglishWordsPerChar) return "en";
            foreach (var c in text) if (IsKana(c)) return "ja";
            var ideographs = false;
            foreach (var c in text)
            {
                if (!IsIdeograph(c)) continue;
                ideographs = true;
                if (IsChineseOnly(c) || !IsJapaneseKanji(c)) return "zh";
            }
            if (ideographs) return "ja";
            if (hangul > 0 && hangul >= words) return "ko";
            if (thai > 0 && thai >= words) return "th";
            return "en";
        }

        /// <summary>CLD2 の割合（%）がこれ未満か、CLD2 が信頼できないとした判定は使わない（今までどおり英語として扱う）。</summary>
        public const int MinPercent = 50;

        /// <summary>CLD2 で判定する（null なら使えない）。画面が BuiltinHost.Detect を設定する。試験で差し替える。</summary>
        public static Func<string, Cld2Guess> Cld2;

        static readonly object memoLock = new object();
        static readonly Dictionary<string, string> memo = new Dictionary<string, string>();
        static readonly Queue<string> memoOrder = new Queue<string>();
        const int MemoSize = 64;

        /// <summary>覚えた判定を消す（試験で CLD2 を差し替えたとき）。</summary>
        public static void ForgetDetections()
        {
            lock (memoLock) { memo.Clear(); memoOrder.Clear(); }
        }

        /// <summary>CLD2 の言語コードを Mozilla のモデルの言語コードにそろえる（iw→he、no→nb、zh→zh-Hans）。</summary>
        public static string FromCld2(string code)
        {
            switch (code)
            {
                case null: return "un";
                case "iw": return "he";
                case "no": return "nb";
                case "zh": return "zh-Hans";
                case "zh-Hant": return "zh-Hant";
                case "sr-ME": return "sr";
                default: return code;
            }
        }

        /// <summary>auto の判定。DetectScript が en 以外ならそれ。en なら CLD2 に聞き、信頼でき MinPercent 以上で、英語・日本語・中国語・
        /// 判定できない（un）以外ならその言語（Mozilla のモデルの言語コード。モデルの無い言語のこともある）。それ以外は en。
        /// CLD2 が使えない（画面が無い・WebView2 が無い・画面のスレッドから呼んだ）ときも en。</summary>
        public static string Detect(string text)
        {
            var script = DetectScript(text);
            var cld2 = Cld2;
            if (script != "en" || cld2 == null) return script;
            lock (memoLock)
                if (memo.TryGetValue(text, out var known)) return known;
            Cld2Guess guess;
            try { guess = cld2(StripUrls(text)); }
            catch (Exception error) when (!(error is OutOfMemoryException)) { guess = null; }
            if (guess == null) return "en";  // 判定できなかった：覚えない（次は CLD2 が動くかもしれない）
            var code = FromCld2(guess.Code);
            var result = !guess.Reliable || guess.Percent < MinPercent || code == "un" || code == "en" || code == "ja"
                         || code == "zh-Hans" || code == "zh-Hant" ? "en" : code;
            lock (memoLock)
            {
                if (!memo.ContainsKey(text))
                {
                    memo[text] = result;
                    memoOrder.Enqueue(text);
                    while (memoOrder.Count > MemoSize) memo.Remove(memoOrder.Dequeue());
                }
            }
            return result;
        }

        /// <summary>中国語と判定した文の、Mozilla のモデルの言語（CLD2 が繁体字とすれば zh-Hant、それ以外は zh-Hans）。</summary>
        public static string ChineseVariant(string text)
        {
            Cld2Guess guess = null;
            if (string.IsNullOrEmpty(text)) return "zh-Hans";
            try { guess = Cld2?.Invoke(text); }
            catch (Exception error) when (!(error is OutOfMemoryException)) { }
            return guess != null && guess.Code == "zh-Hant" ? "zh-Hant" : "zh-Hans";
        }

        /// <summary>URL を除く（CLD2 が URL の英字で英語に寄らないように）。</summary>
        static string StripUrls(string text)
        {
            var result = new System.Text.StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (IsUrlStart(text, i))
                {
                    while (i + 1 < text.Length && text[i + 1] > ' ' && text[i + 1] < 0x7F) i++;
                    result.Append(' ');
                    continue;
                }
                result.Append(text[i]);
            }
            return result.ToString();
        }

        /// <summary>言語の名前（画面の言語。strings.json の lang.&lt;コード&gt;、無ければ Windows の英語の名前、それも無ければコード）。</summary>
        public static string Name(string code)
        {
            if (code != null && I18n.Strings.ContainsKey("lang." + code)) return I18n.Tr("lang." + code);
            try { return code == null ? "?" : System.Globalization.CultureInfo.GetCultureInfo(code).EnglishName; }
            catch (System.Globalization.CultureNotFoundException) { return code; }
            catch (ArgumentException) { return code; }
        }

        /// <summary>言語の英語の名前（API の英語の文に使う）。</summary>
        public static string EnglishName(string code)
        {
            using (I18n.Use("en")) return Name(code);
        }

        /// <summary>ホットキー翻訳の翻訳先：日本語の文は英語、それ以外（英語・中国語・ほかの言語）は日本語（CLD2 は使わない）。</summary>
        public static string AutoTarget(string text) => DetectScript(text) == "ja" ? "en" : "ja";
    }
}
