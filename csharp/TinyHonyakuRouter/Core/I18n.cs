// 画面の表示言語（日本語・英語）。文言は Resources/strings.json（正本。もとの Python 版の i18n.STRINGS と同じキー）。
// ui_language（auto / ja / en）の扱いももとの Python 版と同じ。翻訳の言語（API の source / target）とは関係しない。
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Core
{
    static class I18n
    {
        public static readonly string[] Choices = { "auto", "ja", "en" };
        public static readonly string[] Languages = { "ja", "en" };
        public const string SettingsKey = "ui_language";

        static string current;
        // このスレッドだけの言語（MOD など、画面の言語と別の言語で文を返す API の依頼）。
        [ThreadStatic] static string forced;
        static Dictionary<string, Dictionary<string, string>> strings;

        public static Dictionary<string, Dictionary<string, string>> Strings
        {
            get
            {
                if (strings != null) return strings;
                var table = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                using (var stream = typeof(I18n).Assembly.GetManifestResourceStream("strings.json"))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    foreach (var entry in (JsonObject)Json.Parse(reader.ReadToEnd()))
                    {
                        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var text in (JsonObject)entry.Value) texts[text.Key] = (string)text.Value;
                        table[entry.Key] = texts;
                    }
                }
                return strings = table;
            }
        }

        /// <summary>i18n.normalize_choice：auto / ja / en 以外は auto。</summary>
        public static string NormalizeChoice(object value) =>
            value is string text && Array.IndexOf(Choices, text) >= 0 ? text : "auto";

        /// <summary>i18n.resolve：設定値から "ja" か "en"。auto（と知らない値）は localeName か OS に従う。</summary>
        public static string Resolve(object choice, string localeName = null)
        {
            var normalized = NormalizeChoice(choice);
            if (normalized != "auto") return normalized;
            var name = (localeName ?? SystemLocaleName() ?? "").Replace("_", "-").ToLowerInvariant();
            return name == "ja" || name.StartsWith("ja-") || name.StartsWith("japanese") ? "ja" : "en";
        }

        public static void SetLanguage(string language) =>
            current = Array.IndexOf(Languages, language) >= 0 ? language : "en";

        /// <summary>このスレッドでだけ、文の言語を language にする（Dispose で戻す）。</summary>
        public static IDisposable Use(string language) => new Forced(language);

        sealed class Forced : IDisposable
        {
            readonly string previous;
            public Forced(string language)
            {
                previous = forced;
                forced = Array.IndexOf(Languages, language) >= 0 ? language : "en";
            }
            public void Dispose() => forced = previous;
        }

        public static string Current
        {
            get
            {
                if (forced != null) return forced;
                if (current == null) SetLanguage(Resolve("auto"));
                return current;
            }
        }

        public static string Tr(string key, params (string Name, object Value)[] values) =>
            Py.Format(Strings[key][Current], values);

        /// <summary>Windows の表示言語（GetUserDefaultUILanguage）のロケール名。分からなければ ""。</summary>
        public static string SystemLocaleName()
        {
            try
            {
                var buffer = new StringBuilder(85);
                if (LCIDToLocaleName(GetUserDefaultUILanguage(), buffer, buffer.Capacity, 0) > 0)
                    return buffer.ToString();
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
            return "";
        }

        [DllImport("kernel32.dll")]
        static extern ushort GetUserDefaultUILanguage();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int LCIDToLocaleName(uint locale, StringBuilder name, int size, int flags);
    }
}
