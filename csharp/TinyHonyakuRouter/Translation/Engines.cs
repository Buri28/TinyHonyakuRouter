// 翻訳エンジン（builtin・mtran・ollama・ctranslate2）の一覧・既定の解決・呼び出し。
// もとの Python 版の engine_catalog・choose_engine・run_engine ほかと同じ動き・同じ応答の文。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Translation
{
    static class Engines
    {
        public const string BuiltinModel = "bergamot-en-ja";
        public const string OllamaModel = "translategemma:4b";
        public const string MtranEngine = "mtran";
        public const string MtranModel = "default";
        public const string BuiltinRuntimeMissing = "Bergamot runtime is not installed";
        public const string Ct2AddonMissing = "CTranslate2 add-on is not installed";
        public const string Ct2ModelMissing = "OPUS-MT model is not downloaded";

        public static readonly string[] EngineOrder = { "builtin", MtranEngine, "ollama", "ctranslate2" };
        public static readonly Dictionary<string, string> LanguageNames = new Dictionary<string, string>
        {
            ["en"] = "English", ["ja"] = "Japanese", ["zh"] = "Chinese",
        };

        /// <summary>内蔵モデルの4ファイル（名前・大きさ・順は Python 版の FILES と同じ）。</summary>
        public static readonly (string Name, long Size)[] BuiltinFiles =
        {
            ("model.enja.intgemm.alphas.bin", 43849787), ("lex.50.50.enja.s2t.bin", 4128360),
            ("srcvocab.enja.spm", 796275), ("trgvocab.enja.spm", 827144),
        };

        static readonly string[][] MtranPairs = { new[] { "en", "ja" }, new[] { "ja", "en" } };

        /// <summary>どのエンジンが、何が入っていても訳せない方向か（その方向の依頼では動いているかを確かめない）。</summary>
        static bool EngineCanTranslate(string engine, string source, string target)
        {
            switch (engine)
            {
                case "builtin": return (source == "en" && target == "ja") || (target == "en" && BergamotLanguage(source));
                case MtranEngine:
                case "ollama": return (source == "en" && target == "ja") || (source == "ja" && target == "en");
                case "chrome":
                case "edge": return BrowserTranslation.For(engine) is var browser && browser.Enabled && browser.Supports(source, target);
                case LibreTranslation.Engine: return true;
                case "ctranslate2": return OpusModels.All.Any(m => m.Source == source && m.Target == target);
                default: return false;
            }
        }

        /// <summary>内蔵翻訳で英語へ訳せる言語（Mozilla の一覧にあるか、モデルを取得済み）。</summary>
        public static bool BergamotLanguage(string source) =>
            source != null && source != "en" && source != "ja"
            && (BergamotModels.Find(source) != null || BergamotModels.Ready(source) != null);

        /// <summary>モデル名が訳せる方向（エンジンとモデルの組が分からなければ空）。英語を経由して訳すときの、指定されたモデルの段を決める。</summary>
        public static List<(string Source, string Target)> ModelPairs(object engine, object model)
        {
            var pairs = new List<(string, string)>();
            if (!(engine is string e) || !(model is string m)) return pairs;
            if (e == "builtin")
            {
                if (m == BuiltinModel) pairs.Add(("en", "ja"));
                else if (m.StartsWith("bergamot-") && m.EndsWith("-en") && m.Length > "bergamot--en".Length)
                    pairs.Add((m.Substring(9, m.Length - 12), "en"));
            }
            else if (e == "ctranslate2") pairs.AddRange(OpusModels.All.Where(spec => spec.Name == m).Select(spec => (spec.Source, spec.Target)));
            else if ((e == MtranEngine && m == MtranModel) || (e == "ollama" && m == OllamaModel)) pairs.AddRange(new[] { ("en", "ja"), ("ja", "en") });
            else if (m == "default" && (BrowserTranslation.For(e) != null || e == LibreTranslation.Engine))
            {
                try { pairs.AddRange((BrowserTranslation.For(e)?.OfferedPairs() ?? LibreTranslation.Pairs()).Select(p => (p[0], p[1]))); }
                catch (Exception error) when (!(error is OutOfMemoryException)) { }
            }
            return pairs;
        }

        // ---- builtin のモデルの置き場所（builtin_dir）

        public static bool BuiltinComplete(string folder)
        {
            try
            {
                return BuiltinFiles.All(file =>
                {
                    var info = new FileInfo(Path.Combine(folder, file.Name));
                    return info.Exists && info.Length == file.Size;
                });
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException
                                          || error is ArgumentException || error is NotSupportedException)
            {
                return false;
            }
        }

        /// <summary>取得が始まっている（できたファイルか、一時ファイル .&lt;名前&gt;.*.part がある）。</summary>
        static bool BuiltinStarted(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return false;
                return BuiltinFiles.Any(file => File.Exists(Path.Combine(folder, file.Name))
                                                || Directory.Exists(Path.Combine(folder, file.Name))
                                                || Directory.EnumerateFileSystemEntries(folder, "." + file.Name + ".*.part").Any());
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                return false;
            }
        }

        /// <summary>MTranServer がこの PC で動いたことがある（モデルフォルダの隣の server・logs か、取得したモデルの manifest.json）。</summary>
        public static bool MtranInstalled()
        {
            var root = AppEnv.MtranModelRoot;
            try
            {
                var parent = AppEnv.ParentOf(root);
                if (Directory.Exists(Path.Combine(parent, "server")) || Directory.Exists(Path.Combine(parent, "logs")))
                    return true;
                return Directory.Exists(root) && Directory.EnumerateDirectories(root)
                    .Any(folder => File.Exists(Path.Combine(folder, "manifest.json")) || Directory.Exists(Path.Combine(folder, "manifest.json")));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                return false;
            }
        }

        /// <summary>builtin_dir：内蔵モデルのフォルダ。指定があればそこ。そろったファイルがある方（MTranServer の en_ja、自分の
        /// フォルダの順）。無ければ、自分のフォルダで取得途中ならそこ、MTranServer があればその en_ja、無ければ自分のフォルダ。</summary>
        public static string BuiltinDir()
        {
            var fixedDir = AppEnv.BergamotFixedDir;
            if (fixedDir != null) return fixedDir;
            var shared = Path.Combine(AppEnv.MtranModelRoot, "en_ja");
            var own = AppEnv.OpusFolder(BuiltinModel);
            foreach (var folder in new[] { shared, own })
                if (BuiltinComplete(folder)) return folder;
            if (BuiltinStarted(own)) return own;
            return MtranInstalled() ? shared : own;
        }

        public static string BuiltinProblem()
        {
            if (BuiltinHost.RuntimeProblem() != null) return BuiltinRuntimeMissing;
            if (BuiltinComplete(BuiltinDir())) return null;
            return "Local Bergamot en-ja model files are missing or incomplete";
        }

        // ---- 一覧（/engines）

        static JsonObject Entry(string model, bool available, IEnumerable<string[]> pairs, string error) => new JsonObject
        {
            ["model"] = model, ["available"] = available, ["pairs"] = pairs.Select(p => p.ToList()).ToList(),
            ["error"] = error,
        };

        static List<JsonObject> OpusEntries() =>
            OpusModels.All.Select(m =>
            {
                var problem = OpusRuntime.Problem(m);
                return Entry(m.Name, problem == null, new[] { new[] { m.Source, m.Target } }, problem);
            }).ToList();

        /// <summary>英日のモデルと、取得済みの「〇〇語→英語」のモデル（取得していない言語は並べない：画面の一覧が使えないモデルで埋まらないように）。</summary>
        static List<JsonObject> BuiltinEntries()
        {
            var problem = BuiltinProblem();
            var entries = new List<JsonObject> { Entry(BuiltinModel, problem == null, new[] { new[] { "en", "ja" } }, problem) };
            var runtime = BuiltinHost.RuntimeProblem() != null ? BuiltinRuntimeMissing : null;
            foreach (var language in BergamotModels.Installed())
                entries.Add(Entry(BergamotPair.ModelName(language, "en"), runtime == null, new[] { new[] { language, "en" } }, runtime));
            return entries;
        }

        static List<JsonObject> OllamaEntries()
        {
            bool available;
            string reason;
            try
            {
                available = Ollama.Installed().Contains(OllamaModel);
                reason = available ? null : "Model is not installed";
            }
            catch (OllamaException)
            {
                available = false;
                reason = "Local Ollama is unavailable";
            }
            return new List<JsonObject> { Entry(OllamaModel, available, MtranPairs, reason) };
        }

        static List<JsonObject> MtranEntries()
        {
            var (pairs, reason) = Mtran.Catalog();
            return new List<JsonObject> { Entry(MtranModel, pairs.Count > 0, pairs.Count > 0 ? pairs : MtranPairs.ToList(), reason) };
        }

        static List<JsonObject> LocalEntries(Func<List<string[]>> check, string unavailable)
        {
            List<string[]> pairs;
            try { pairs = check(); }
            catch (Exception error) when (!(error is OutOfMemoryException)) { pairs = new List<string[]>(); }
            return new List<JsonObject> { Entry("default", pairs.Count > 0, pairs, pairs.Count > 0 ? null : unavailable) };
        }

        // キーの順が /engines の応答の順。
        static readonly (string Name, Func<List<JsonObject>> Check)[] CatalogEntries =
        {
            ("ctranslate2", OpusEntries), ("builtin", BuiltinEntries), ("ollama", OllamaEntries), (MtranEngine, MtranEntries),
        };

        /// <summary>各エンジンが使えるか。engines を渡すとその名前だけを確かめる（止まっている Ollama・MTranServer は1回約2秒かかる）。</summary>
        public static JsonObject Catalog(ICollection<string> engines = null)
        {
            var result = new JsonObject();
            foreach (var (name, check) in CatalogEntries)
                if (engines == null || engines.Contains(name)) result[name] = check();
            if ((engines == null || engines.Contains(LibreTranslation.Engine)) && LibreTranslation.CanProbe())
            {
                var entries = LocalEntries(LibreTranslation.Pairs, "Start LibreTranslate and check its local URL and models.");
                if (LibreTranslation.Configured || Equals(entries[0].Get("available"), true))
                    result[LibreTranslation.Engine] = entries;
            }
            foreach (var browser in BrowserTranslation.All)
                if (browser.Enabled && (engines == null || engines.Contains(browser.Engine)))
                    result[browser.Engine] = LocalEntries(browser.OfferedPairs, $"Open {browser.Page} in {browser.Product} and prepare a language pair.");
            return result;
        }

        /// <summary>ブラウザー内蔵翻訳の状態（導入・版・準備した方向）。</summary>
        public static JsonObject Browsers()
        {
            var result = new JsonObject();
            foreach (var browser in BrowserTranslation.All) result[browser.Engine] = browser.Status();
            return result;
        }

        static readonly object selectionLock = new object();
        static (string Engine, string Model)? selection;

        /// <summary>メイン画面で今選んでいるエンジンとモデル（画面のスレッドが書き、API の依頼が読む）。
        /// エンジンを省いた依頼（MyBeatSaberStats・MapMemo など）は、まずこれで訳す。画面の一覧がまだ無い間は null（設定の保存値を使う）。</summary>
        public static (string Engine, string Model)? Selection
        {
            get { lock (selectionLock) return selection; }
            set { lock (selectionLock) selection = value; }
        }

        /// <summary>choose_engine：エンジンを指定しない依頼のエンジンとモデル。prefer（ホットキー翻訳のメイン画面の選択）、
        /// GUI の既定、builtin・mtran・ollama・ctranslate2 の順に、その方向を訳せる使えるものを1つずつ確かめる。
        /// 既定の解決だけで、失敗した翻訳を別のエンジンでやり直すことはしない。</summary>
        public static (string Engine, string Model)? Choose(string source, string target,
                                                             (string Engine, string Model)? prefer = null,
                                                             bool onlyPrefer = false)
        {
            var order = new List<(string Engine, string Model)>();
            var choices = onlyPrefer ? new[] { prefer } : new[] { prefer, Settings.LoadDefault() };
            foreach (var choice in choices)
            {
                if (choice == null) continue;
                order.Add((choice.Value.Engine, choice.Value.Model));
                order.Add((choice.Value.Engine, null));
            }
            if (!onlyPrefer) order.AddRange(EngineOrder.Select(engine => (engine, (string)null)));
            var checkedEngines = new Dictionary<string, List<JsonObject>>();
            foreach (var (engine, model) in order)
            {
                if (!EngineCanTranslate(engine, source, target)) continue;
                if (!checkedEngines.TryGetValue(engine, out var items))
                {
                    var catalog = Catalog(new[] { engine });
                    items = catalog.Get(engine) as List<JsonObject> ?? new List<JsonObject>();
                    checkedEngines[engine] = items;
                }
                foreach (var item in items)
                {
                    if (model != null && (string)item["model"] != model) continue;
                    var pairs = (List<List<string>>)item["pairs"];
                    if ((bool)item["available"] && pairs.Any(p => p[0] == source && p[1] == target))
                        return (engine, (string)item["model"]);
                }
            }
            return null;
        }

        // ---- 呼び出し（run_engine）

        /// <summary>内蔵翻訳を呼ぶ（試験で差し替える）。</summary>
        public static Func<BergamotLoad, string, string> Bergamot = (load, text) => BuiltinHost.Instance.Translate(load, text);

        /// <summary>内蔵翻訳と ctranslate2 の同時実行を1件に制限する。処理中は 503。</summary>
        public static readonly SemaphoreSlim BuiltinSlot = new SemaphoreSlim(1, 1);

        static (int, JsonObject) Fail(int status, string message) => (status, new JsonObject { ["error"] = message });

        static (int, JsonObject) Success(string translation, object engine, object model, string source) =>
            (200, new JsonObject { ["translation"] = translation, ["engine"] = engine, ["model"] = model, ["source"] = source });

        /// <summary>エンジンを呼ぶ。(HTTP の状態コード, 応答の項目)。termPrefix は Ollama に目印を写すよう頼むときの目印の頭。</summary>
        public static (int Status, JsonObject Fields) Run(object engine, object model, string source, string target,
                                                          string text, string termPrefix = null, bool useCache = true)
        {
            if (Equals(engine, "ctranslate2"))
            {
                var spec = OpusModels.All.FirstOrDefault(m => Equals(m.Name, model));
                if (spec == null || spec.Source != source || spec.Target != target)
                    return Fail(422, "Unsupported OPUS-MT model or direction");
                var problem = OpusRuntime.Problem(spec);
                if (problem != null) return Fail(409, problem);
                if (!BuiltinSlot.Wait(0)) return Fail(503, "Local translator is busy");
                try
                {
                    problem = OpusRuntime.Problem(spec);
                    if (problem != null) return Fail(409, problem);
                    var translation = OpusRuntime.Translate(spec, text);
                    if (translation.Length == 0) throw new InvalidOperationException("Empty translation");
                    return Success(translation, engine, model, source);
                }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    Log.Write("ctranslate2: " + error.Message);
                    return Fail(502, "Local OPUS-MT translation failed");
                }
                finally
                {
                    BuiltinSlot.Release();
                }
            }
            if (Equals(engine, "builtin"))
            {
                BergamotLoad load;
                string problem;
                if (Equals(model, BuiltinModel) && source == "en" && target == "ja")
                {
                    problem = BuiltinProblem();
                    load = problem == null ? BergamotLoad.Create("en", "ja", BuiltinDir(), BuiltinFiles.Select(f => f.Name).ToArray()) : null;
                }
                else if (target == "en" && Equals(model, BergamotPair.ModelName(source, "en")) && BergamotLanguage(source))
                {
                    load = BergamotModels.Ready(source);
                    problem = BuiltinHost.RuntimeProblem() != null ? BuiltinRuntimeMissing
                        : load == null ? $"Local Bergamot {source}-en model files are missing or incomplete" : null;
                }
                else if (ModelPairs(engine, model) is var pairs && pairs.Count == 1 && pairs[0].Target == "en" && BergamotLanguage(pairs[0].Source))
                    return Fail(422, $"Builtin {model} translates only from {pairs[0].Source} to en");
                else return Fail(422, "Builtin supports bergamot-en-ja from en to ja");  // 今までと同じ文（ほかのアプリが見ているかもしれない）
                if (problem != null) return Fail(409, problem);
                if (!BuiltinSlot.Wait(0)) return Fail(503, "Builtin translator is busy");
                string translation;
                try
                {
                    translation = Py.Strip(Bergamot(load, text));
                    if (translation.Length == 0) throw new InvalidOperationException("Empty translation");
                }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    Log.Write("builtin: " + Log.Describe(error));
                    return Fail(502, "Local Bergamot translation failed");
                }
                finally
                {
                    BuiltinSlot.Release();
                }
                return Success(translation, engine, model, source);
            }
            if (Equals(engine, MtranEngine))
            {
                if (!Equals(model, MtranModel)) return Fail(422, "MTranServer supports only the default model");
                if (!MtranPairs.Any(p => p[0] == source && p[1] == target))
                    return Fail(422, "MTranServer supports en to ja and ja to en");
                return Mtran.Translate(source, target, text, engine, model);
            }
            if (BrowserTranslation.For(engine) != null || Equals(engine, LibreTranslation.Engine))
            {
                if (!Equals(model, "default")) return Fail(422, "Unsupported engine or model");
                var browser = BrowserTranslation.For(engine);
                if (browser != null && !browser.Enabled)
                    return Fail(409, browser.Executable() == null ? $"{browser.Product} is not installed."
                        : "The local translation engine is not enabled");
                try
                {
                    if (browser != null)
                    {
                        lock (browser)
                        {
                            if (!browser.EnsureReady(source, target))
                                return Fail(409, $"{browser.Name} translation is not ready. Open {browser.Name} translation setup and prepare this direction.");
                            return Success(browser.Translate(source, target, text), engine, model, source);
                        }
                    }
                    if (!LibreTranslation.Pairs().Any(p => p[0] == source && p[1] == target))
                        return Fail(409, "The local translation engine is not ready for this language pair");
                    return Success(LibreTranslation.Translate(source, target, text, useCache), engine, model, source);
                }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    return Fail(502, error is InvalidOperationException ? error.Message : "Local translation engine is unavailable");
                }
            }
            if (!Equals(engine, "ollama") || !Equals(model, OllamaModel)) return Fail(422, "Unsupported engine or model");
            if (!new[] { source, target }.OrderBy(x => x).SequenceEqual(new[] { "en", "ja" }))
                return Fail(422, "Ollama translategemma:4b is used for en to ja and ja to en");
            return Ollama.Translate(source, target, text, termPrefix);
        }
    }

    /// <summary>ctranslate2 のモデル（名前・翻訳方向・キャッシュのキーに付ける model.bin の sha256）。正本は Python 版の opus_mt.MODELS。</summary>
    sealed class OpusModels
    {
        public string Name, Source, Target;
        public (string Name, long Size, string Hash)[] Files;
        public string ModelBinSha256 => Files.Single(f => f.Name == "model.bin").Hash;
        static List<OpusModels> all;
        static int outputVersion;

        public static List<OpusModels> All { get { LoadTables(); return all; } }
        public static int OutputVersion { get { LoadTables(); return outputVersion; } }

        static void LoadTables()
        {
            if (all != null) return;
            using (var stream = typeof(OpusModels).Assembly.GetManifestResourceStream("tables.json"))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var data = (JsonObject)Json.Parse(reader.ReadToEnd());
                outputVersion = int.Parse(((JsonNumber)data["opus_output_version"]).Raw);
                all = ((List<object>)data["opus_models"]).Cast<JsonObject>().Select(m => new OpusModels
                {
                    Name = (string)m["model"],
                    Source = (string)((List<object>)m["pair"])[0],
                    Target = (string)((List<object>)m["pair"])[1],
                    Files = ((JsonObject)m["files"]).Select(file =>
                    {
                        var data = (List<object>)file.Value;
                        return (file.Key, long.Parse(((JsonNumber)data[0]).Raw), (string)data[1]);
                    }).ToArray(),
                }).ToList();
            }
        }

        /// <summary>cache_model：chrome のモデル名には @lines1、ctranslate2 のモデル名には model.bin の sha256 の先頭 12 文字と OUTPUT_VERSION を付ける。</summary>
        public static object CacheModel(object engine, object model)
        {
            // Chrome は行ごとに訳すよう直す前、2行目以降を落とした訳をキャッシュしていたので、キーを分ける。
            if (Equals(engine, "chrome")) return model + "@lines1";
            var spec = Equals(engine, "ctranslate2") ? All.FirstOrDefault(m => Equals(m.Name, model)) : null;
            return spec == null ? model : $"{spec.Name}@{spec.ModelBinSha256.Substring(0, 12)}.{OutputVersion}";
        }
    }
}
