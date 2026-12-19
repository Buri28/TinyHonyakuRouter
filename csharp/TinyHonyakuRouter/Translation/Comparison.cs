using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Util;
using Dictionary = TinyHonyakuRouter.Data.Dictionary;

namespace TinyHonyakuRouter.Translation
{
    // 比較では既定の選択・キャッシュを使わず、各段の担当を実行前に固定する。
    static class Comparison
    {
        public static IEnumerable<string> Providers => Engines.EngineOrder.Concat(new[] { LibreTranslation.Engine })
            .Concat(BrowserTranslation.All.Select(b => b.Engine));

        public static IEnumerable<string> Sources => Engines.LanguageNames.Keys.Concat(BergamotModels.Languages)
            .Concat(BergamotModels.Installed()).Concat(BrowserTranslation.All.SelectMany(b => b.Sources))
            .Concat(OpusModels.All.Select(m => m.Source)).Distinct();

        public sealed class Leg
        {
            public string Engine, Model, Source, Target, Problem;
            public string Provider => BrowserTranslation.For(Engine)?.Name ??
                (Engine == "mtran" ? "MTranServer" : Engine == "ollama" ? "Ollama" :
                 Engine == "ctranslate2" ? "CTranslate2" : Engine == LibreTranslation.Engine ? "LibreTranslate" : Engine);
        }

        public sealed class Route
        {
            public Leg First, Last;
            public string Problem => First?.Problem ?? Last.Problem;
            public string Provider => First == null ? Last.Provider : First.Provider + " → " + Last.Provider;
            public string Model => First == null ? Last.Model : First.Model + " → " + Last.Model;
        }

        static string T(string ja, string en) => I18n.Current == "ja" ? ja : en;

        static string Explain(string message)
        {
            var known = ScreenError.Text(message);
            if (known != message) return known;
            if (message.Contains("HTTP 401") || message.Contains("HTTP 403"))
                return T("認証に失敗しました。API キーを確認してください。", "Authentication failed. Check the API key.") + " " + message;
            if (I18n.Current != "ja") return message;
            switch (message)
            {
                case Engines.Ct2AddonMissing: return "CTranslate2 の追加部品が未導入です。";
                case Engines.Ct2ModelMissing: return "OPUS-MT モデルが未取得です。";
                case Engines.BuiltinRuntimeMissing: return "内蔵翻訳の実行環境がありません。";
                case "Local Bergamot en-ja model files are missing or incomplete": return "英日モデルが未取得か不完全です。";
                case "Local Ollama is unavailable": return "Ollama に接続できません。";
                case "Model is not installed": return "モデルが未取得です。";
                case "Local Ollama translation failed": return "Ollama での翻訳に失敗しました。";
            }
            return message;
        }

        static List<Leg> Probe(string engine, string source, string target, string middle)
        {
            var browser = BrowserTranslation.For(engine);
            var legs = new List<Leg>();
            void Add(string from, string to)
            {
                if (browser != null) from = browser.Normalize(from) ?? from;
                void Model(string model) => legs.Add(new Leg { Engine = engine, Model = model, Source = from, Target = to });
                switch (engine)
                {
                    case "builtin":
                        if (from == "en" && to == "ja") Model(Engines.BuiltinModel);
                        else if (to == "en" && Engines.BergamotLanguage(from)) Model(BergamotPair.ModelName(from, to));
                        break;
                    case "ctranslate2":
                        foreach (var spec in OpusModels.All.Where(m => m.Source == from && m.Target == to)) Model(spec.Name);
                        break;
                    case "ollama":
                    case Engines.MtranEngine:
                        var name = engine == "ollama" ? Engines.OllamaModel : Engines.MtranModel;
                        if (Engines.ModelPairs(engine, name).Contains((from, to))) Model(name);
                        break;
                    default: Model("default"); break;
                }
            }
            var chinese = source == "zh-Hans" || source == "zh-Hant";
            var direct = engine == "ctranslate2" && chinese ? "zh" :
                source == "zh" && (browser != null || target == "en") ? middle : source;
            Add(direct, target);
            if (Translator.ViaEnglish(source, target))
            {
                Add(middle, "en");
                Add("en", target);
            }
            if (legs.Count == 0) return legs;
            try
            {
                List<string[]> pairs = null;
                List<JsonObject> entries = null;
                string missing = T("この翻訳方向のモデルが未取得です。", "Model not downloaded for this direction.");
                if (browser != null)
                {
                    pairs = browser.Enabled ? browser.OfferedPairs() : new List<string[]>();
                    missing = pairs.Count == 0 && browser.Executable() == null ? T("ブラウザーが未導入です。", "Browser not installed.") :
                        T("ブラウザー翻訳の設定でこの方向を準備してください。", "Prepare this direction in browser translation setup.");
                }
                else if (engine == LibreTranslation.Engine)
                {
                    if (!LibreTranslation.CanProbe()) missing = T("サーバーが起動していません。", "Server is not running.");
                    else if (LibreRuntime.Managed && !LibreRuntime.Auto && !LibreRuntime.Running)
                        missing = T("自動起動が無効です。サーバーを起動してください。", "Auto-start is off. Start the server.");
                    else pairs = LibreTranslation.Pairs();
                }
                else entries = (List<JsonObject>)Engines.Catalog(new[] { engine })[engine];
                foreach (var leg in legs)
                {
                    if (browser != null && !browser.Supports(leg.Source, leg.Target))
                        leg.Problem = T("この翻訳方向には非対応です。", "Unsupported direction.");
                    else if (entries != null)
                    {
                        var item = entries.FirstOrDefault(e => Equals(e["model"], leg.Model) &&
                            ((List<List<string>>)e["pairs"]).Any(p => p[0] == leg.Source && p[1] == leg.Target));
                        leg.Problem = item == null ? missing : (bool)item["available"] ? null : Explain((string)item["error"]);
                    }
                    else if (pairs == null || !pairs.Any(p => p[0] == leg.Source && p[1] == leg.Target))
                        leg.Problem = missing;
                }
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                foreach (var leg in legs) leg.Problem = Explain(error.Message);
            }
            return legs;
        }

        public static async Task<List<Route>> Plan(string source, string target, string text)
        {
            var middle = source == "zh" ? Translator.ChineseViaEnglish(text) : source;
            var groups = await Task.WhenAll(Providers.Select(engine => Task.Run(() => Probe(engine, source, target, middle))))
                .ConfigureAwait(false);
            var legs = groups.SelectMany(g => g).ToList();
            if (!Translator.ViaEnglish(source, target)) return legs.Select(l => new Route { Last = l }).ToList();
            return ViaEnglish(legs);
        }

        internal static List<Route> ViaEnglish(List<Leg> legs)
        {
            // 直接訳せるモデルを優先。残りは相手の段を共通にし、全組み合わせの重複実行を避ける。
            var routes = legs.Where(l => l.Target == "ja" && l.Source != "en")
                .Select(l => new Route { Last = l }).ToList();
            var first = legs.Where(l => l.Target == "en").OrderBy(l => l.Problem != null).ToList();
            var last = legs.Where(l => l.Source == "en").OrderBy(l => l.Problem != null).ToList();
            if (first.Count == 0 || last.Count == 0) return routes;
            bool Same(Leg a, Leg b) => a != null && a.Engine == b.Engine && a.Model == b.Model;
            void Include(Leg model, Route candidate)
            {
                var previous = routes.Find(r => Same(r.First, model) || Same(r.Last, model));
                if (previous == null) routes.Add(candidate);
                else if (previous.First == null && previous.Problem != null && candidate.Problem == null)
                    routes[routes.IndexOf(previous)] = candidate;
            }
            foreach (var end in last) Include(end, new Route { First = first[0], Last = end });
            foreach (var start in first) Include(start, new Route { First = start, Last = last[0] });
            return routes.OrderBy(r => r.Problem != null).ToList();
        }

        // Engines.Run は内蔵翻訳と OPUS-MT の競合を 503 にする。比較内では先に順番を待つ。
        static readonly SemaphoreSlim local = new SemaphoreSlim(1, 1);

        // UI スレッドから一括翻訳ごとに作り、同じ第1段の英訳を使う行で送信を共有する。
        public sealed class Batch
        {
            readonly string text;
            readonly Dictionary dictionary;
            readonly Dictionary<Leg, Task<(string Text, string Error, long Milliseconds)>> intermediates =
                new Dictionary<Leg, Task<(string, string, long)>>();

            public Batch(string text, Dictionary dictionary)
            {
                this.text = text;
                this.dictionary = dictionary;
            }

            public async Task<(string Text, string Error, long Milliseconds)> Run(Route route)
            {
                if (route.First == null) return await Step(route.Last, text, dictionary);
                if (!intermediates.TryGetValue(route.First, out var shared))
                    intermediates.Add(route.First, shared = Step(route.First, text, null));
                var first = await shared;
                if (first.Error != null) return first;
                var last = await Step(route.Last, first.Text, dictionary);
                return (last.Text, last.Error, first.Milliseconds + last.Milliseconds);
            }

            static Task<(string Text, string Error, long Milliseconds)> Step(Leg leg, string input, Dictionary terms) =>
                Task.Run(async () =>
            {
                var exclusive = leg.Engine == "builtin" || leg.Engine == "ctranslate2";
                if (exclusive) await local.WaitAsync().ConfigureAwait(false);
                var watch = Stopwatch.StartNew();
                try
                {
                    var (status, fields) = Translator.Step(leg.Engine, leg.Model, leg.Source, leg.Target, input, terms, useCache: false);
                    if (status != 200) return ((string)null, Explain((string)fields["error"]), watch.ElapsedMilliseconds);
                    var output = (string)fields["translation"];
                    if (string.IsNullOrWhiteSpace(output))
                        return (null, T("訳文が空です。", "Empty translation."), watch.ElapsedMilliseconds);
                    return (output, null, watch.ElapsedMilliseconds);
                }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    return (null, Explain(error.Message), watch.ElapsedMilliseconds);
                }
                finally
                {
                    if (exclusive) local.Release();
                }
            });
        }
    }
}
