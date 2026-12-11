// 英語・日本語・中国語以外の言語：CLD2 による判定、英語を経由する訳、モデルが足りないときの 409 と取得案、
// モデルの無い言語のエラー、「〇〇語→英語」のモデルの取得・モデル管理。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        /// <summary>CLD2 を差し替える（文 → 判定）。終わったら外す。</summary>
        sealed class Cld2Scope : IDisposable
        {
            public readonly List<string> Asked = new List<string>();

            public Cld2Scope(Func<string, Cld2Guess> guess)
            {
                Language.ForgetDetections();
                Language.Cld2 = text => { lock (Asked) Asked.Add(text); return guess(text); };
            }

            public void Dispose()
            {
                Language.Cld2 = null;
                Language.ForgetDetections();
            }
        }

        static Cld2Guess Guess(string code, int percent = 95, bool reliable = true) =>
            new Cld2Guess { Code = code, Percent = percent, Reliable = reliable };

        // 本物の CLD2（下の LanguageRealCld2DetectsLanguages）が出した判定と同じもの
        static readonly Dictionary<string, string> Examples = new Dictionary<string, string>
        {
            ["Hola, ¿cómo estás? Me gusta mucho esta canción."] = "es",
            ["Bonjour, comment allez-vous ? J'aime beaucoup cette chanson."] = "fr",
            ["Guten Tag, wie geht es Ihnen? Ich mag dieses Lied sehr."] = "de",
            ["Привет, как дела? Мне очень нравится эта песня."] = "ru",
            ["안녕하세요, 어떻게 지내세요? 이 노래를 정말 좋아해요."] = "ko",
            ["Xin chào, bạn có khỏe không? Tôi rất thích bài hát này."] = "vi",
            ["สวัสดีครับ คุณสบายดีไหม ผมชอบเพลงนี้มาก"] = "th",
            ["مرحبا، كيف حالك؟ أنا أحب هذه الأغنية كثيرا."] = "ar",
        };

        public static void LanguageScriptRulesComeBeforeCld2()
        {
            using (var cld2 = new Cld2Scope(text => Examples.TryGetValue(text.Trim(), out var code) ? Guess(code) : Guess("en")))
            {
                foreach (var example in Examples) Check.Equal(example.Value, Language.Detect(example.Key), example.Key);
                // 今の規則：かな・漢字の文、英語に少し日本語が混ざった文、英語の文
                Check.Equal("ja", Language.Detect("こんにちは"), "kana");
                Check.Equal("zh", Language.Detect("我爱你"), "chinese");
                Check.Equal("ja", Language.Detect("日本語"), "kanji");
                Check.Equal("en", Language.Detect("The song is by 楽音 and was made in 2020, thanks for playing it"), "mixed");
                Check.Equal("en", Language.Detect("The sky is blue."), "english");
                // かな・漢字・ハングル・タイ文字の文は CLD2 に聞かない（ハングルとタイ文字は文字の種類で決める）
                lock (cld2.Asked)
                    Check.True(!cld2.Asked.Any(t => t.Contains("こんにちは") || t.Contains("我") || t.Contains("안녕") || t.Contains("สวัสดี")),
                               string.Join(" | ", cld2.Asked));
                // URL は CLD2 に渡さない
                Language.Detect("Thanks https://example.com/es/hola");
                lock (cld2.Asked) Check.True(!cld2.Asked.Last().Contains("example.com"), cld2.Asked.Last());
            }
            // CLD2 が無くても、ハングル・タイ文字は文字の種類で決まる。ほかは今までどおり en
            Check.Equal("ko", Language.Detect("안녕하세요"), "hangul without cld2");
            Check.Equal("th", Language.Detect("สวัสดีครับ"), "thai without cld2");
            Check.Equal("en", Language.Detect("Hola, ¿cómo estás?"), "spanish without cld2");
            Check.Equal("en", Language.Detect("Seoul 서울 is the capital city of the country"), "mostly english with hangul");
            // ホットキー翻訳の翻訳先は CLD2 を使わない（日本語なら英語、ほかは日本語）
            Check.Equal("ja", Language.AutoTarget("Hola, ¿cómo estás?"), "auto target");
            Check.Equal("en", Language.AutoTarget("こんにちは"), "auto target ja");
        }

        public static void LanguageLowConfidenceStaysEnglish()
        {
            var answers = new Dictionary<string, Cld2Guess>
            {
                ["low"] = Guess("es", 40), ["unreliable"] = Guess("es", 90, false), ["unknown"] = Guess("un"),
                ["japanese"] = Guess("ja"), ["chinese"] = Guess("zh"), ["hebrew"] = Guess("iw"), ["norwegian"] = Guess("no"),
                ["swahili"] = Guess("sw"), ["failed"] = null, ["english"] = Guess("en"),
            };
            using (new Cld2Scope(text => text == "boom" ? throw new InvalidOperationException("boom") : answers[text]))
            {
                Check.Equal("en", Language.Detect("low"), "below MinPercent");
                Check.Equal("en", Language.Detect("unreliable"), "not reliable");
                Check.Equal("en", Language.Detect("unknown"), "un");
                Check.Equal("en", Language.Detect("japanese"), "ja from cld2 on latin text");
                Check.Equal("en", Language.Detect("chinese"), "zh from cld2 on latin text");
                Check.Equal("he", Language.Detect("hebrew"), "iw is he");
                Check.Equal("nb", Language.Detect("norwegian"), "no is nb");
                Check.Equal("sw", Language.Detect("swahili"), "no model, still detected");
                Check.Equal("en", Language.Detect("failed"), "cld2 unavailable");
                Check.Equal("en", Language.Detect("boom"), "cld2 threw");
                Check.Equal("en", Language.Detect("english"), "english");
            }
            Check.Equal("zh-Hans", Language.FromCld2("zh"), "zh");
            Check.Equal("zh-Hant", Language.FromCld2("zh-Hant"), "zh-Hant");
            using (new Cld2Scope(text => text.Contains("們") ? Guess("zh-Hant") : Guess("zh")))
            {
                Check.Equal("zh-Hant", Language.ChineseVariant("我們的歌"), "traditional");
                Check.Equal("zh-Hans", Language.ChineseVariant("我们的歌"), "simplified");
            }
        }

        /// <summary>見えないウィンドウの上で本物の WebView2 と CLD2 を動かし、例文の言語を判定させる。</summary>
        public static void LanguageRealCld2DetectsLanguages()
        {
            using (var host = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Size = new System.Drawing.Size(1, 1) })
            {
                host.CreateControl();
                var handle = host.Handle;
                var previous = BuiltinHost.Instance;
                BuiltinHost.Initialize(host);
                Language.ForgetDetections();
                Language.Cld2 = text => BuiltinHost.Instance.Detect(text);
                try
                {
                    Check.True(BuiltinHost.Instance.Detect("Hola") == null, "not from the window's thread");
                    var results = new Dictionary<string, string>();
                    var texts = Examples.Keys.Concat(new[] { "Hello", "The sky is blue.", "Expert+ map by Joetastic", "Camellia - Ghost (Extended Mix)",
                                                             "This map has a lot of fast streams near the end." }).ToList();
                    var worker = new Thread(() => { foreach (var text in texts) results[text] = Language.Detect(text); });
                    worker.Start();
                    Pump(() => !worker.IsAlive, 120, "cld2 did not answer");
                    foreach (var example in Examples) Check.Equal(example.Value, results[example.Key], example.Key);
                    foreach (var text in texts.Skip(Examples.Count)) Check.Equal("en", results[text], text);
                    Cld2Guess hant = null;
                    var second = new Thread(() => hant = BuiltinHost.Instance.Detect("我們的歌很好聽，這是真的。"));
                    second.Start();
                    Pump(() => !second.IsAlive, 60, "cld2 did not answer (zh)");
                    Check.Equal("zh-Hant", hant?.Code, "traditional chinese");
                    // 判定が時間切れになったら英語として扱い、しばらくは CLD2 を待たない（英語の依頼を毎回止めない）
                    var limit = BuiltinHost.DetectLimit;
                    BuiltinHost.DetectLimit = TimeSpan.FromMilliseconds(1);
                    Cld2Guess late = Guess("x"), paused = Guess("x");
                    var elapsed = TimeSpan.Zero;
                    var third = new Thread(() =>
                    {
                        late = BuiltinHost.Instance.Detect("Bonjour, comment allez-vous ? J'aime beaucoup cette chanson.");
                        BuiltinHost.DetectLimit = limit;
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        paused = BuiltinHost.Instance.Detect("Guten Tag, wie geht es Ihnen? Ich mag dieses Lied sehr.");
                        elapsed = watch.Elapsed;
                    });
                    third.Start();
                    Pump(() => !third.IsAlive, 60, "cld2 did not answer (timeout)");
                    BuiltinHost.DetectLimit = limit;
                    Check.True(late == null && paused == null && elapsed < TimeSpan.FromSeconds(1), $"timeout {late?.Code} {paused?.Code} {elapsed}");
                }
                finally
                {
                    Language.Cld2 = null;
                    Language.ForgetDetections();
                    BuiltinHost.Instance.Shutdown();
                    typeof(BuiltinHost).GetProperty("Instance").SetValue(null, previous);
                }
            }
        }

        /// <summary>本物の WebView2 で、モデルのファイルがページに届くこと（開いた後のページへ渡す。以前は仮想ホストを後から割り当てて
        /// 「Failed to fetch」になり、内蔵翻訳がすべて 502 になった）。ファイルは中身の無いものなので、読み込みは Bergamot の中で失敗してよい。
        /// TINYHONYAKUROUTER_TEST_MODELS に取得済みのモデルのフォルダ（bergamot-es-en・bergamot-en-ja を含む）があれば、本物の訳も確かめる。</summary>
        public static void LanguageRealBergamotGetsModelFiles()
        {
            using (var env = new EnvScope())
            using (var host = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Size = new System.Drawing.Size(1, 1) })
            {
                host.CreateControl();
                var handle = host.Handle;
                var previous = BuiltinHost.Instance;
                BuiltinHost.Initialize(host);
                try
                {
                    var folder = Path.Combine(env.Root, "fake-model");
                    Directory.CreateDirectory(folder);
                    var files = new[] { "model.esen.intgemm.alphas.bin", "lex.50.50.esen.s2t.bin", "vocab.esen.spm" };
                    foreach (var name in files) File.WriteAllBytes(Path.Combine(folder, name), new byte[] { 1, 2, 3 });
                    Exception failure = null;
                    var worker = new Thread(() =>
                    {
                        try { BuiltinHost.Instance.Translate(BergamotLoad.Create("es", "en", folder, files), "Hola"); }
                        catch (Exception error) { failure = error; }
                    });
                    worker.Start();
                    Pump(() => !worker.IsAlive, 120, "bergamot did not answer");
                    Check.True(failure != null, "a 3-byte model cannot be loaded");
                    Check.True(!failure.Message.Contains("Failed to fetch") && !failure.Message.Contains("HTTP"), failure.Message);

                    var real = Environment.GetEnvironmentVariable("TINYHONYAKUROUTER_TEST_MODELS");
                    if (!string.IsNullOrEmpty(real))
                    {
                        var answers = new List<string>();
                        var second = new Thread(() =>
                        {
                            foreach (var (from, to, text) in new[] { ("es", "en", "Me gusta mucho esta canción."), ("en", "ja", "The sky is blue."),
                                                                     ("es", "en", "Hola, ¿cómo estás?") })
                            {
                                var dir = Path.Combine(real, $"bergamot-{from}-{to}");
                                var names = Directory.GetFiles(dir).Select(Path.GetFileName).Where(n => n != "manifest.json").ToArray();
                                var ordered = names.OrderBy(n => n.StartsWith("model.") ? 0 : n.StartsWith("lex.") ? 1 : n.StartsWith("srcvocab.") ? 2 : 3).ToArray();
                                answers.Add(BuiltinHost.Instance.Translate(BergamotLoad.Create(from, to, dir, ordered), text));
                            }
                        });
                        second.Start();
                        Pump(() => !second.IsAlive, 180, "bergamot did not answer (real models)");
                        Check.Equal("I really like this song.|空は青い。|Hello, how are you?", string.Join("|", answers.Select(a => a.Trim())), "real models");
                    }
                }
                finally
                {
                    BuiltinHost.Instance.Shutdown();
                    typeof(BuiltinHost).GetProperty("Instance").SetValue(null, previous);
                }
            }
        }

        // ---- 英語を経由する訳

        /// <summary>「〇〇語→英語」のモデルを取得済みにする（小さなファイルと manifest.json）。</summary>
        static void FakeBergamotModel(string from)
        {
            var folder = BergamotModels.Folder(from);
            Directory.CreateDirectory(folder);
            var pair = new BergamotPair
            {
                From = from, To = "en", Version = "3.0",
                Files = new List<BergamotFile>
                {
                    new BergamotFile { Name = $"model.{from}en.intgemm.alphas.bin", Type = "model", Size = 30 },
                    new BergamotFile { Name = $"lex.50.50.{from}en.s2t.bin", Type = "lex", Size = 20 },
                    new BergamotFile { Name = $"vocab.{from}en.spm", Type = "vocab", Size = 10 },
                },
            };
            foreach (var file in pair.Files) File.WriteAllBytes(Path.Combine(folder, file.Name), new byte[file.Size]);
            BergamotModels.WriteManifest(folder, pair, pair.Files.ToDictionary(f => f.Name, f => new string('0', 64)));
        }

        /// <summary>内蔵の英日モデルを置く（小さなファイル）。</summary>
        static void FakeEnJaModel(DownloadScope scope)
        {
            scope.UseSmallFiles();
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", scope.ModelDir);
            Directory.CreateDirectory(scope.ModelDir);
            foreach (var (name, size) in Engines.BuiltinFiles) File.WriteAllBytes(Path.Combine(scope.ModelDir, name), new byte[size]);
        }

        sealed class FakeBergamot : IDisposable
        {
            readonly Func<BergamotLoad, string, string> saved = Engines.Bergamot;
            public readonly List<string> Calls = new List<string>();

            public FakeBergamot()
            {
                Engines.Bergamot = (load, text) =>
                {
                    lock (Calls) Calls.Add($"{load.From}>{load.To}:{Path.GetFileName(load.Folder)}:{string.Join(",", load.Files)}");
                    return $"[{load.From}>{load.To}]{text}";
                };
            }

            public void Dispose() => Engines.Bergamot = saved;
        }

        static (int Status, JsonObject Fields) Translate(string source, string target, string text, string engine = null, string model = null)
        {
            var request = new JsonObject { ["source"] = source, ["target"] = target, ["text"] = text };
            if (engine != null) { request["engine"] = engine; request["model"] = model; }
            return Translator.Handle(request);
        }

        public static void TranslateViaEnglish()
        {
            using (var scope = new DownloadScope())
            using (var bergamot = new FakeBergamot())
            using (new Cld2Scope(text => text.StartsWith("Hola") ? Guess("es") : Guess("en")))
            {
                FakeEnJaModel(scope);
                FakeBergamotModel("es");
                // 〇〇語→en は1回で
                var (status, fields) = Translate("es", "en", "Hola amigo");
                Check.Equal(200, status, Py.Str(fields.Get("error")));
                Check.Equal("[es>en]Hola amigo", fields["translation"], "es→en");
                Check.Equal("bergamot-es-en", fields["model"], "es→en model");
                Check.Equal("es", fields["source"], "es→en source");
                Check.True(!fields.ContainsKey("pivot"), "no pivot");
                Check.Equal("es>en:bergamot-es-en:model.esen.intgemm.alphas.bin,lex.50.50.esen.s2t.bin,vocab.esen.spm", bergamot.Calls.Last(), "load order");
                // 〇〇語→ja は〇〇語→en と en→ja の2回で
                (status, fields) = Translate("es", "ja", "Hola amigo");
                Check.Equal(200, status, Py.Str(fields.Get("error")));
                Check.Equal("[en>ja][es>en]Hola amigo", fields["translation"], "es→ja");
                Check.Equal(("builtin", Engines.BuiltinModel, "es", false), ((string)fields["engine"], (string)fields["model"], (string)fields["source"], (bool)fields["cached"]), "es→ja fields");
                var pivot = (JsonObject)fields["pivot"];
                Check.Equal("builtin bergamot-es-en es en", $"{pivot["engine"]} {pivot["model"]} {pivot["source"]} {pivot["target"]}", "pivot");
                // auto：CLD2 が es と判定した文。応答の source は判定した言語
                (status, fields) = Translate("auto", "ja", "Hola amigo");
                Check.Equal((200, "es", true), (status, (string)fields["source"], (bool)fields["cached"]), "auto es→ja from the cache");
                // キャッシュは段ごとのキー（言語が入る）：es→en の訳と en→ja の訳が混ざらない
                var calls = bergamot.Calls.Count;
                (status, fields) = Translate("es", "en", "Hola amigo");
                Check.Equal(("[es>en]Hola amigo", true), ((string)fields["translation"], (bool)fields["cached"]), "es→en cached");
                (status, fields) = Translate("en", "ja", "[es>en]Hola amigo");
                Check.Equal(("[en>ja][es>en]Hola amigo", true), ((string)fields["translation"], (bool)fields["cached"]), "en→ja cached");
                Check.Equal(calls, bergamot.Calls.Count, "no engine calls");
                var cache = new TranslationCache();
                Check.Equal(null, cache.Get(new CacheKey("builtin", "bergamot-es-en", "es", "ja", "Hola amigo")), "no es→ja key");
                Check.Equal(null, cache.Get(new CacheKey("builtin", "bergamot-es-en", "fr", "en", "Hola amigo")), "language is part of the key");
                // 大文字の言語コードも受け付ける（一覧の綴りにそろえる）
                Check.Equal("es", Translate("ES", "en", "Hola amigo").Fields["source"], "upper case");
                // 指定したモデルは訳せる段に使う
                (status, fields) = Translate("es", "ja", "Hola de nuevo", "builtin", "bergamot-es-en");
                Check.Equal((200, "[en>ja][es>en]Hola de nuevo"), (status, (string)fields["translation"]), "named first step");
                (status, fields) = Translate("es", "ja", "Hola otra vez", "builtin", Engines.BuiltinModel);
                Check.Equal((200, "[en>ja][es>en]Hola otra vez"), (status, (string)fields["translation"]), "named second step");
                Check.Equal(422, Translate("fr", "en", "Bonjour", "builtin", "bergamot-es-en").Status, "wrong language for the model");
                Check.Equal(422, Translate("es", "ja", "Hola", "nothing", "x").Status, "unknown engine");
            }
        }

        public static void TranslateChineseFallsBackToEnglish()
        {
            using (var scope = new DownloadScope())
            using (var bergamot = new FakeBergamot())
            using (new Cld2Scope(text => text.Contains("們") ? Guess("zh-Hant") : Guess("zh")))
            {
                FakeEnJaModel(scope);
                // opus-mt-zh-ja も英語経由のモデルも無い：今までと同じ文の 409
                Check.Equal((409, Translator.ChineseModelMissing), ((int, string))(Translate("zh", "ja", "我们的歌").Status, (string)Translate("zh", "ja", "我们的歌").Fields["error"]), "missing");
                FakeBergamotModel("zh-Hans");
                var (status, fields) = Translate("auto", "ja", "我爱你");
                Check.Equal((200, "zh", "[en>ja][zh-Hans>en]我爱你"), (status, (string)fields["source"], (string)fields["translation"]), "zh via zh-Hans");
                // 繁体字の文でも、取得済みの方（簡体字）を使う
                Check.Equal("[en>ja][zh-Hans>en]我們的歌", Translate("zh", "ja", "我們的歌").Fields["translation"], "only zh-Hans installed");
                FakeBergamotModel("zh-Hant");
                Check.Equal("[en>ja][zh-Hant>en]我們的歌", Translate("zh", "ja", "我們的歌").Fields["translation"], "both: cld2 picks zh-Hant");
                // 中国語は日本語にだけ訳す（今までどおり）。英語へは、auto なら日本語として扱う
                Check.Equal((422, "Chinese is translated only into Japanese"), ((int, string))(Translate("zh", "en", "我爱你").Status, (string)Translate("zh", "en", "我爱你").Fields["error"]), "zh→en");
                // zh-Hans を直接指定すれば英語へも訳せる
                Check.Equal("[zh-Hans>en]我爱你", Translate("zh-Hans", "en", "我爱你").Fields["translation"], "zh-Hans→en");
            }
        }

        public static void TranslateMissingModelsAndOffers()
        {
            using (var scope = new DownloadScope())
            using (new FakeBergamot())
            using (new Cld2Scope(text => Guess("es")))
            {
                scope.Ollama();
                string Ids(List<DownloadOffer> offers) => string.Join(",", offers.Select(o => o.Id));
                // どちらも無い：〇〇語→en のモデルが無いと答え、〇〇語→en と en→ja の組を勧める
                var (status, fields) = Translate("auto", "ja", "Hola amigo, ¿qué tal?");
                Check.Equal((409, Translator.ModelMissing("es")), (status, (string)fields["error"]), "es→ja missing");
                Check.Equal("bergamot-es-en+builtin,bergamot-es-en+opus-mt-en-ja,bergamot-es-en+ollama", Ids(ModelDownload.OffersFor("es", "ja")), "es→ja offers");
                Check.Equal("bergamot-es-en", Ids(ModelDownload.OffersFor("es", "en")), "es→en offers");
                Check.Equal("bergamot-es-en+ollama", Ids(ModelDownload.OffersFor("es", "ja", "ollama")), "named engine for the en→ja step");
                // 見込みの容量：部分ごとと合計
                var offer = ModelDownload.OffersFor("es", "ja")[0];
                Check.Equal("builtin", offer.Engine, "engine");
                Check.Equal("bergamot-es-en + bergamot-en-ja", offer.Model, "model");
                Check.True(offer.Size.Contains("bergamot-es-en:") && offer.Size.Contains("bergamot-en-ja:") && offer.Size.Contains("合計"), offer.Size);
                Check.Equal(BergamotModels.Find("es").Files.Sum(f => f.Size) + Engines.BuiltinFiles.Sum(f => f.Size), offer.Bytes, "bytes");
                Check.Equal(offer.Model, ModelDownload.OfferById(offer.Id).Model, "offer by id");
                Check.True(offer.Destination.Contains("bergamot-es-en"), offer.Destination);
                // en→ja があれば〇〇語→en だけ
                FakeEnJaModel(scope);
                Check.Equal("bergamot-es-en", Ids(ModelDownload.OffersFor("es", "ja")), "only es→en is missing");
                Check.Equal((409, Translator.ModelMissing("es")), ((int, string))(Translate("es", "ja", "Hola").Status, (string)Translate("es", "ja", "Hola").Fields["error"]), "409 text");
                // 〇〇語→en があり en→ja が無い
                foreach (var (name, _) in Engines.BuiltinFiles) File.Delete(Path.Combine(scope.ModelDir, name));
                FakeBergamotModel("es");
                Check.Equal("builtin,opus-mt-en-ja,ollama", Ids(ModelDownload.OffersFor("es", "ja")), "only en→ja is missing");
                Check.Equal(409, Translate("es", "ja", "Hola").Status, "en→ja missing");
                Check.True(((string)Translate("es", "ja", "Hola").Fields["error"]).StartsWith("No available engine for en to ja"), "en→ja message");
                // 一覧に無いコード・en/ja/zh 以外の向きは勧めない
                Check.Equal("", Ids(ModelDownload.OffersFor("sw", "ja")), "no model");
                Check.Equal("", Ids(ModelDownload.OffersFor("es", "fr")), "bad target");
            }
        }

        public static void TranslateUnsupportedLanguage()
        {
            using (new DownloadScope())
            using (new Cld2Scope(text => text.StartsWith("Habari") ? Guess("sw") : Guess("la", 30)))
            {
                var (status, fields) = Translate("auto", "ja", "Habari yako? Ninapenda wimbo huu sana.");
                Check.Equal(422, status, "unsupported");
                Check.True(((string)fields["error"]).Contains("sw") && ((string)fields["error"]).Contains("訳せません"), (string)fields["error"]);
                Check.Equal(0, ModelDownload.OffersFor("sw", "ja").Count, "no offers");
                // 書かれた source が知らない言語なら 400（今までどおり）
                Check.Equal((400, Translator.BadRequest), ((int, string))(Translate("sw", "ja", "x").Status, (string)Translate("sw", "ja", "x").Fields["error"]), "explicit");
                Check.Equal(400, Translate("xx", "ja", "x").Status, "unknown code");
                // フォルダの外を指す source：取得済みのモデルのように見えるフォルダがあっても受け付けない
                var outside = Path.Combine(Path.GetDirectoryName(BergamotModels.Folder("es")), "..", "evil");
                Directory.CreateDirectory(outside);
                File.WriteAllText(Path.Combine(outside, BergamotModels.ManifestFile), "{}");
                Check.Equal(400, Translate(@"..\evil", "en", "x").Status, "path in source");
                Check.True(BergamotModels.Ready(@"..\evil") == null && BergamotModels.Ready("../evil") == null, "ready outside");
                Check.Equal(400, Translate("es", "fr", "x").Status, "target");
                // 確信度が低い：英語として扱う（今までどおり）
                Check.Equal("en", Language.Detect("Lorem ipsum"), "low confidence");
                using (I18n.Use("en"))
                {
                    var text = Translator.UnsupportedLanguage("sw");
                    Check.True(text.StartsWith("This language (") && text.EndsWith(", sw) cannot be translated: no model is available for it"), text);
                    Check.Equal("This language (Spanish, es) cannot be translated: no model is available for it", Translator.UnsupportedLanguage("es"), "named");
                }
            }
        }

        // ---- Mozilla の一覧と取得

        static JsonObject MozRecord(string name, string type, string from, string version, string filter = "", long size = 10, int modified = 1) => new JsonObject
        {
            ["name"] = name, ["fileType"] = type, ["sourceLanguage"] = from, ["targetLanguage"] = "en", ["version"] = version,
            ["filter_expression"] = filter, ["decompressedSize"] = size, ["decompressedHash"] = new string('a', 64), ["last_modified"] = modified,
            ["attachment"] = new JsonObject { ["hash"] = new string('b', 64), ["size"] = size / 2 + 1, ["location"] = "x/" + name },
        };

        static List<object> MozPair(string from, string version, string filter = "", string vocab = "vocab", int modified = 1)
        {
            var list = new List<object>
            {
                MozRecord($"model.{from}en.bin", "model", from, version, filter, 100, modified),
                MozRecord($"lex.{from}en.bin", "lex", from, version, filter, 20, modified),
            };
            if (vocab == "vocab") list.Add(MozRecord($"vocab.{from}en.spm", "vocab", from, version, filter, 10, modified));
            else if (vocab == "split")
            {
                list.Add(MozRecord($"srcvocab.{from}en.spm", "srcvocab", from, version, filter, 10, modified));
                list.Add(MozRecord($"trgvocab.{from}en.spm", "trgvocab", from, version, filter, 11, modified));
            }
            return list;
        }

        public static void BergamotSelectFollowsFirefoxRules()
        {
            var records = new List<object>();
            records.AddRange(MozPair("aa", "3.0"));
            records.AddRange(MozPair("aa", "3.1", "env.appinfo.OS == 'Android'"));                                // Android だけ：使わない
            records.AddRange(MozPair("bb", "3.0", "env.appinfo.OS != 'Android'"));
            records.AddRange(MozPair("bb", "3.1"));                                                               // 新しい版
            records.AddRange(MozPair("cc", "3.0a1", "env.channel == 'default' || env.channel == 'nightly'"));     // nightly だけ：それを使う
            records.AddRange(MozPair("dd", "3.0a1", "env.channel == 'default' || env.channel == 'nightly'"));
            records.AddRange(MozPair("dd", "2.0"));                                                               // 通常版を先に
            records.AddRange(MozPair("ee", "3.0", vocab: "none"));                                                // そろっていない
            records.AddRange(MozPair("ff", "3.0", vocab: "split"));
            records.AddRange(MozPair("ja", "3.0"));                                                               // 日本語は除く
            records.AddRange(MozPair("../x", "3.0"));                                                             // 使えない名前
            var selected = BergamotModels.Select(Json.Parse(Json.Serialize(records, false)));  // 配布元の応答と同じ JsonNumber にする
            Check.Equal("aa:3.0 bb:3.1 cc:3.0a1 dd:2.0 ff:3.0", string.Join(" ", selected.Select(s => s.Pair.From + ":" + s.Pair.Version)), "selected");
            Check.Equal("model.ffen.bin,lex.ffen.bin,srcvocab.ffen.spm,trgvocab.ffen.spm", string.Join(",", selected.Last().Pair.LoadOrder()), "split vocab order");
            Check.Equal(3, selected[0].Pair.Files.Count, "files");
            Check.Equal(51L, selected[0].Pair.Files.Single(f => f.Type == "model").Download, "download size");
            Check.True(BergamotModels.CompareVersions("3.1", "3.0") > 0 && BergamotModels.CompareVersions("3.0", "3.0a1") > 0
                       && BergamotModels.CompareVersions("10.0", "9.9") > 0, "versions");
            // 埋め込みの一覧：英語へ訳せる言語（Mozilla の一覧の「〇〇語→英語」から日本語を除いたもの）
            var languages = BergamotModels.Languages.ToList();
            Check.True(languages.Count >= 50 && languages.Contains("es") && languages.Contains("zh-Hans") && languages.Contains("zh-Hant")
                       && !languages.Contains("ja") && !languages.Contains("en"), string.Join(" ", languages));
            foreach (var code in languages) Check.True(I18n.Strings.ContainsKey("lang." + code), "no name for " + code);
        }

        /// <summary>Remote Settings に似せた配布元に、〇〇語→英語の小さなモデルを置く（Node.js で zstd に圧縮）。</summary>
        static MockServer BergamotDistributor(DownloadScope scope, string from, string corrupt = null, bool withEnJa = false)
        {
            var packs = Path.Combine(EnvScope.Current.Root, "packs-" + from);
            Directory.CreateDirectory(packs);
            var records = new List<object>();
            var files = new List<(string Name, string Type, int Size, string From, string To)>
            {
                ($"model.{from}en.intgemm.alphas.bin", "model", 2000, from, "en"), ($"lex.50.50.{from}en.s2t.bin", "lex", 500, from, "en"),
                ($"vocab.{from}en.spm", "vocab", 300, from, "en"),
            };
            if (withEnJa)
            {
                // 内蔵の英日（小さなファイル。種類は英日の選び方では見ない）
                scope.UseSmallFiles();
                foreach (var (name, size) in SmallFiles) files.Add((name, "model", (int)size, "en", "ja"));
            }
            for (var index = 0; index < files.Count; index++)
            {
                var (name, type, size, source, target) = files[index];
                var raw = Enumerable.Range(0, size).Select(i => (byte)((index * 5 + i * 11) % 253)).ToArray();
                scope.Contents[name] = raw;
                File.WriteAllBytes(Path.Combine(packs, name), raw);
                RunNode("const fs=require('fs'),z=require('zlib');fs.writeFileSync(process.argv[2],z.zstdCompressSync(fs.readFileSync(process.argv[1])))",
                        Path.Combine(packs, name), Path.Combine(packs, name + ".zst"));
                var packed = File.ReadAllBytes(Path.Combine(packs, name + ".zst"));
                JsonObject Record(string version, string filter, int modified) => new JsonObject
                {
                    ["name"] = name, ["fileType"] = type, ["sourceLanguage"] = source, ["targetLanguage"] = target, ["version"] = version,
                    ["filter_expression"] = filter, ["decompressedSize"] = size, ["decompressedHash"] = Hex(raw), ["last_modified"] = modified,
                    ["attachment"] = new JsonObject { ["hash"] = Hex(packed), ["size"] = packed.Length, ["filename"] = name + ".zst", ["location"] = $"files/{name}.zst" },
                };
                records.Add(Record("3.0", "", 2));
                // Android だけの新しい版は使わない（中身が違うので、使えば照合に失敗する）
                var android = Record("3.1", "env.appinfo.OS == 'Android'", 3);
                ((JsonObject)android["attachment"])["hash"] = new string('c', 64);
                if (target == "en") records.Add(android);  // 英日の選び方は filter_expression を見ないので入れない
            }
            MockServer server = null;
            server = scope.Server((method, path, body, stream) =>
            {
                if (path == "/v1/")
                {
                    MockServer.Reply(stream, 200, new JsonObject
                    {
                        ["capabilities"] = new JsonObject { ["attachments"] = new JsonObject { ["base_url"] = $"http://127.0.0.1:{server.Port}/att/" } },
                    });
                    return;
                }
                if (path == "/v1" + ModelDownload.BergamotCollection) { MockServer.Reply(stream, 200, new JsonObject { ["data"] = records }); return; }
                if (path.StartsWith("/att/files/"))
                {
                    var name = path.Substring("/att/files/".Length, path.Length - "/att/files/".Length - ".zst".Length);
                    var data = File.ReadAllBytes(Path.Combine(packs, name + ".zst"));
                    if (name == corrupt) data = File.ReadAllBytes(Path.Combine(packs, files[0].Item1 + ".zst"));
                    MockServer.Head(stream, 200, "application/octet-stream", data.Length);
                    stream.Write(data, 0, data.Length);
                    return;
                }
                MockServer.Reply(stream, 404, new JsonObject { ["error"] = "unknown" });
            });
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_SOURCE", $"http://127.0.0.1:{server.Port}/v1");
            return server;
        }

        public static void BergamotDownloadPlacesFilesAndManifest()
        {
            using (var scope = new DownloadScope())
            {
                BergamotDistributor(scope, "es");
                Check.True(BergamotModels.Ready("es") == null, "not ready");
                var (message, progress) = RunDownload("bergamot-es-en");
                Check.True(message.Contains("bergamot-es-en"), message);
                var folder = BergamotModels.Folder("es");
                Check.Equal("lex.50.50.esen.s2t.bin,manifest.json,model.esen.intgemm.alphas.bin,vocab.esen.spm",
                    string.Join(",", FilesIn(folder).Where(name => !name.StartsWith(".thr-download-", StringComparison.Ordinal))), "files");
                Check.Equal(3, FilesIn(folder).Count(name => name.StartsWith(".thr-download-", StringComparison.Ordinal)), "downloads recorded");
                foreach (var pair in scope.Contents)
                    Check.True(File.ReadAllBytes(Path.Combine(folder, pair.Key)).SequenceEqual(pair.Value), "content " + pair.Key);
                var load = BergamotModels.Ready("es");
                Check.Equal("model.esen.intgemm.alphas.bin,lex.50.50.esen.s2t.bin,vocab.esen.spm", string.Join(",", load.Files), "load order");
                Check.Equal(progress.Last().Item1, progress.Last().Item2, "progress complete");
                // 読んだ一覧を訳せる言語の一覧として残す（この配布元には es だけ）
                Check.True(File.Exists(AppEnv.OpusFolder(BergamotModels.CatalogFile)), "catalog saved");
                Check.Equal("es", string.Join(",", BergamotModels.Languages), "catalog from the fetched list");
                // 取得済みのモデルは /engines に並び、es→en を訳せる
                var entries = (List<JsonObject>)Engines.Catalog(new[] { "builtin" })["builtin"];
                Check.True(entries.Any(e => (string)e["model"] == "bergamot-es-en" && (bool)e["available"]), "listed");
                // モデル管理：言語の行と削除
                var row = ModelStorage.Catalog().Single(r => r.Model == "bergamot-es-en");
                Check.True(row.Size != null && row.Deletable && !row.Incomplete && row.Label.Contains("スペイン語"), row.Label);
                Check.True(ModelDownload.StorageOffer(row) == null, "no download button");
                ModelStorage.DeleteBuiltin(row);
                Check.True(!Directory.Exists(folder), "deleted");
                var after = ModelStorage.Catalog().Single(r => r.Model == "bergamot-es-en");
                Check.True(after.Size == null && ModelDownload.StorageOffer(after)?.Id == "bergamot-es-en", "download button again");
            }
        }

        public static void BergamotDownloadRejectsWrongContentAndCombines()
        {
            using (var scope = new DownloadScope())
            {
                BergamotDistributor(scope, "es", corrupt: "vocab.esen.spm");
                Raises<DownloadError>(() => RunDownload("bergamot-es-en"), null);
                var folder = BergamotModels.Folder("es");
                Check.True(!File.Exists(Path.Combine(folder, "vocab.esen.spm")) && !File.Exists(Path.Combine(folder, "manifest.json")), "not placed");
                Check.True(!FilesIn(folder).Any(n => n.EndsWith(".part")), "no part files");
                Check.True(BergamotModels.Ready("es") == null, "not ready");
            }
            using (var scope = new DownloadScope())
            {
                File.Delete(AppEnv.OpusFolder(BergamotModels.CatalogFile));  // 上の取得が残した一覧（es だけ）を使わない
                // まとめた取得案：〇〇語→英と英→日を順に取る
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", scope.ModelDir);
                BergamotDistributor(scope, "fr", withEnJa: true);
                Check.True(ModelDownload.BuiltinMissing(), "en-ja missing");
                var (message, progress) = RunDownload("bergamot-fr-en+builtin");
                Check.True(message.Contains("bergamot-fr-en") && message.Contains(Engines.BuiltinModel), message);
                Check.True(BergamotModels.Ready("fr") != null && !ModelDownload.BuiltinMissing(), "both placed");
                Check.True(progress.All(p => p.Item2 == null || p.Item1 <= p.Item2), "progress within total");
                // 2つ目の部分は、1つ目の分を足した量と全体で出す
                var totals = progress.Where(p => p.Item2 != null).Select(p => p.Item2.Value).Distinct().ToList();
                Check.True(totals.Count >= 2 && totals.Last() > totals.First(), string.Join(",", totals));
            }
        }
    }
}
