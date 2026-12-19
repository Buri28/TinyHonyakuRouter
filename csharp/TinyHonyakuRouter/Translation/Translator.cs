// 1件の /translate の依頼を処理する（もとの Python 版の handle_translate と同じ順・同じ応答。英語・日本語・中国語以外の
// 言語と、英語を経由する訳（〇〇語→en→ja）は C# 版で足した）。
// API とホットキー翻訳（順番の 5 で移す）の両方がこれを呼ぶ。
using System;
using System.Collections.Generic;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Translation
{
    static class Translator
    {
        public const string ChineseModelMissing = "The Chinese to Japanese model (opus-mt-zh-ja) is not downloaded. "
                                                  + "Download it in TinyHonyakuRouter (Models)";
        public const string BadRequest = "Specify source (en/ja/zh/auto, or a language with a Mozilla model such as es), target (en/ja) and text; "
                                         + "engine and model go together or are both omitted";

        static (int, JsonObject) Error(int status, string message) => (status, new JsonObject { ["error"] = message });

        // Python の真偽（None・False・0・""・[]・{} は偽）。engine の検証を省くかどうかに使う（Python 版と同じ）。
        static bool Truthy(object value)
        {
            switch (value)
            {
                case null: return false;
                case bool flag: return flag;
                case string text: return text.Length > 0;
                case JsonNumber number: return !IsZero(number.Raw);
                case JsonObject obj: return obj.Count > 0;
                case List<object> list: return list.Count > 0;
                default: return true;
            }
        }

        static bool IsZero(string raw) =>
            double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v == 0;

        /// <summary>source に書ける言語：en・ja・zh と、内蔵翻訳で英語へ訳せる言語（大文字・小文字は区別せず、一覧の綴りにそろえる）。
        /// 書けなければ null。</summary>
        public static string NormalizeSource(string source)
        {
            if (source == "en" || source == "ja" || source == "zh") return source;
            var pair = BergamotModels.Find(source);
            if (pair != null) return pair.From;
            return Engines.BergamotLanguage(source) ? source : null;
        }

        /// <summary>英語を経由して訳す言語（〇〇語→ja を〇〇語→en と en→ja の2回で）。zh は opus-mt-zh-ja が無いときだけ。</summary>
        public static bool ViaEnglish(string source, string target) =>
            target == "ja" && source != "en" && source != "ja";

        /// <summary>モデルの無い言語を訳そうとしたときのエラーの文。</summary>
        public static string UnsupportedLanguage(string code) =>
            I18n.Tr("translate.unsupported_language", ("name", Language.Name(code)), ("code", code));

        /// <summary>X→en のモデルが無いときの 409 の文（「No available engine」で始めない：MyBeatSaberStats がこの文を見ると Ollama の準備を勧める）。</summary>
        public static string ModelMissing(string source) =>
            $"The {Language.EnglishName(source)} to English model ({BergamotPair.ModelName(source, "en")}) is not downloaded. "
            + "Download it in TinyHonyakuRouter (Models)";

        /// <summary>中国語を英語経由で訳すときの、英語へ訳す言語（取得済みのモデルがある方。両方か両方無ければ CLD2 の判定）。</summary>
        public static string ChineseViaEnglish(string text)
        {
            var simplified = BergamotModels.Ready("zh-Hans") != null;
            var traditional = BergamotModels.Ready("zh-Hant") != null;
            if (simplified != traditional) return simplified ? "zh-Hans" : "zh-Hant";
            return Language.ChineseVariant(text);
        }

        public static (int Status, JsonObject Fields) Handle(object body)
        {
            string source, target, text;
            object engine, model;
            var request = body as JsonObject;
            // 入力の検証（Python 版で KeyError・ValueError・TypeError になるものは 400）
            if (request == null || !request.ContainsKey("source") || !request.ContainsKey("target") || !request.ContainsKey("text"))
                return Error(400, BadRequest);
            engine = request.Get("engine");
            model = request.Get("model");
            if ((engine == null) != (model == null)) return Error(400, BadRequest);
            var checks = new List<object> { request["source"], request["target"], request["text"] };
            if (Truthy(engine)) { checks.Add(engine); checks.Add(model); }
            foreach (var value in checks)
                if (!(value is string s) || Py.Strip(s).Length == 0) return Error(400, BadRequest);
            source = (string)request["source"];
            target = (string)request["target"];
            text = (string)request["text"];
            if (Py.HasLoneSurrogate(text) || text.Contains("\0")) return Error(400, BadRequest);
            var auto = source == "auto";
            // ブラウザー翻訳（Chrome・Edge）は中国語の簡体字・繁体字や英語以外の組を直接訳せる。
            var browser = BrowserTranslation.For(engine) ??
                (engine == null ? BrowserTranslation.For((Engines.Selection ?? Settings.LoadDefault())?.Engine) : null);
            var chrome = browser != null;
            if (!(target == "en" || target == "ja")) return Error(400, BadRequest);
            if (auto)
            {
                source = Language.Detect(text);
                if (!chrome && source == "zh" && target != "ja") source = "ja";
            }
            var detected = source;
            if (chrome && source == "zh") source = auto ? Language.ChineseVariant(text) : "zh-Hans";
            source = browser?.Normalize(source) ?? NormalizeSource(source);
            if (source == null) return auto ? Error(422, UnsupportedLanguage(detected)) : Error(400, BadRequest);

            if (source == target && auto)
                return (200, new JsonObject { ["translation"] = Py.Strip(text), ["engine"] = null, ["model"] = null, ["source"] = source });
            if (source == target) return Error(422, "Select different source and target languages");
            if (source == "zh" && target != "ja") return Error(422, "Chinese is translated only into Japanese");

            var name = Settings.LoadDictionaryName();
            Dictionary dictionary = null;
            if (name != null)
            {
                try { dictionary = Dictionary.Load(name); }
                catch (DictionaryException error) { return Error(422, $"Cannot load dictionary {Py.Repr(name)}: {error.Message}"); }
            }
            // 英語を経由する訳の2つの段（null なら1回で訳す）
            (string Engine, string Model)? first = null, second = null;
            string middle = null;
            if (engine == null)
            {
                // メイン画面で選んでいるエンジン（無ければ保存した選択）。モデルはその翻訳方向を扱えるものに替える（Choose）。
                var chosen = Engines.Choose(source, target, Engines.Selection);
                var chromeCandidate = chrome && browser.Supports(source, target);
                if (chosen == null && ViaEnglish(source, target))
                {
                    middle = source == "zh" ? ChineseViaEnglish(text) : source;
                    first = Engines.Choose(middle, "en", Engines.Selection);
                    // 1段目が無ければ2段目は探さない（止まっている Ollama・MTranServer に聞かない）
                    if (first != null) second = Engines.Choose("en", target, Engines.Selection);
                    if (first != null && second != null) chosen = first;
                    else if (source != "zh" && !chromeCandidate)
                        return Error(409, first == null ? ModelMissing(middle) : $"No available engine for en to {target}. "
                                                                               + "Prepare an engine in TinyHonyakuRouter (see /engines)");
                }
                if (chosen == null)
                {
                    if (chromeCandidate) return Error(409, $"Open {browser.Name} translation setup and prepare this direction.");
                    // 「No available engine」で始めない（MyBeatSaberStats がこの文を見ると、中国語を訳せない Ollama の準備を勧める）。
                    if (source == "zh") return Error(409, ChineseModelMissing);
                    if (target == "en" && source != "ja") return Error(409, ModelMissing(source));
                    return Error(409, $"No available engine for {source} to {target}. Prepare an engine in TinyHonyakuRouter (see /engines)");
                }
                engine = chosen.Value.Engine;
                model = chosen.Value.Model;
            }
            else if (!chrome && ViaEnglish(source, target) && source != "zh")
            {
                // 指定のモデルが訳せる段に使い、もう1つの段はいつもの選び方で決める
                var pairs = Engines.ModelPairs(engine, model);
                if (!pairs.Contains((source, target)))
                {
                    middle = source;
                    if (pairs.Contains((source, "en")))
                    {
                        first = ((string)engine, (string)model);
                        second = Engines.Choose("en", target, Engines.Selection);
                        if (second == null)
                            return Error(409, $"No available engine for en to {target}. Prepare an engine in TinyHonyakuRouter (see /engines)");
                    }
                    else if (pairs.Contains(("en", target)))
                    {
                        second = ((string)engine, (string)model);
                        first = Engines.Choose(source, "en", Engines.Selection);
                        if (first == null) return Error(409, ModelMissing(source));
                    }
                    else middle = null;  // どちらの段も訳せないモデル：そのまま呼んで Engines.Run の 422 を返す
                }
            }
            if (first != null && second != null)
            {
                var (status1, fields1) = Step(first.Value.Engine, first.Value.Model, middle, "en", text, null);
                if (status1 != 200) return (status1, fields1);
                var (status2, fields2) = Step(second.Value.Engine, second.Value.Model, "en", target, (string)fields1["translation"], dictionary);
                if (status2 != 200) return (status2, fields2);
                fields2["source"] = source;
                fields2["cached"] = fields1["cached"] is bool c1 && c1 && fields2["cached"] is bool c2 && c2;
                fields2["pivot"] = new JsonObject
                {
                    ["engine"] = first.Value.Engine, ["model"] = first.Value.Model, ["source"] = middle, ["target"] = "en",
                };
                return (200, fields2);
            }
            return Step(engine, model, source, target, text, dictionary);
        }

        /// <summary>1回の訳（辞書・キャッシュ・エンジンの呼び出し）。応答の source はこの段の source。</summary>
        internal static (int Status, JsonObject Fields) Step(object engine, object model, string source, string target, string text,
            Dictionary dictionary, bool useCache = true)
        {
            var engineText = text;
            Dictionary<string, string> terms = new Dictionary<string, string>();
            string prefix = null;
            if (dictionary != null && dictionary.SourceTerms)
            {
                if (source == "en" && target == "ja")
                {
                    var marked = Dictionary.MarkSourceTerms(text, dictionary);
                    engineText = marked.Marked;
                    terms = marked.Terms;
                    prefix = marked.Prefix;
                }
                dictionary = null;
            }
            var cache = useCache ? Settings.LoadCache() : default;
            // 原文に NUL は来ない。目印を付けた原文は、ふつうの訳と別のキーにする（指定訳語を変えても使えるように）。
            var cacheText = terms.Count > 0 ? text + "\0source-terms-v1\0" + engineText : text;
            var key = CacheKey(engine, OpusModels.CacheModel(engine, model), source, target, cacheText);
            // ctranslate2 の訳は、追加部品やモデルが無くてもキャッシュから返す（Python 版と同じ。キーに model.bin の
            // sha256 と OUTPUT_VERSION が入るので、別のモデルの訳は当たらない）。
            if (cache.Enabled && key != null)
            {
                string hit;
                try { hit = new TranslationCache().Get(key); }
                catch (Exception error) when (error is SqliteException || error is System.IO.IOException
                                              || error is UnauthorizedAccessException || error is DllNotFoundException
                                              || error is EntryPointNotFoundException)
                {
                    hit = null;  // 壊れたキャッシュでも翻訳は止めない
                }
                if (hit != null)
                {
                    var translation = terms.Count > 0 ? Dictionary.RestoreSourceTerms(hit, terms, prefix) : Dictionary.Apply(hit, dictionary);
                    if (translation != null)
                        return (200, new JsonObject
                        {
                            ["translation"] = translation, ["engine"] = engine, ["model"] = model, ["source"] = source, ["cached"] = true,
                        });
                }
            }
            var (status, fields) = Engines.Run(engine, model, source, target, engineText,
                                               terms.Count > 0 && Equals(engine, "ollama") ? prefix : null, useCache);
            if (status != 200) return (status, fields);
            var raw = (string)fields["translation"];
            var result = terms.Count > 0 ? Dictionary.RestoreSourceTerms(raw, terms, prefix) : Dictionary.Apply(raw, dictionary);
            if (result == null) return Error(502, I18n.Tr("dictionary.terms_failed"));
            if (cache.Enabled && raw.Length > 0 && key != null)
            {
                try { new TranslationCache().Put(key, raw, (long)cache.MaxMb << 20); }
                catch (Exception error) when (error is SqliteException || error is System.IO.IOException
                                              || error is UnauthorizedAccessException || error is DllNotFoundException
                                              || error is EntryPointNotFoundException) { }
            }
            fields["translation"] = result;
            fields["cached"] = false;
            return (status, fields);
        }

        // キーの値は文字列だけ（engine の検証を省く偽の値（0・false など）は、Python 版でもキャッシュに残らない）。
        static CacheKey CacheKey(object engine, object model, string source, string target, string text) =>
            engine is string e && model is string m ? new CacheKey(e, m, source, target, text) : null;
    }
}
