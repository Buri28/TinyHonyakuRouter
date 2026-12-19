// 訳文・エラー欄とクイック翻訳に出すエンジンのエラー：一覧の更新だけでは出さない、環境変数の名前を出さない、API の文は変えない。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui;
using TinyHonyakuRouter.Gui.Dialogs;
using TinyHonyakuRouter.Gui.Quick;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        const string NoEngineJa = "使用できる翻訳エンジンがありません。\r\n「モデル管理」からモデルをダウンロードしてください。";
        const string MtranDownJa = "MTranServer に接続できません。\nMTranServer を起動してください。";

        static List<object> Unavailable(string model, string error) => new List<object>
        {
            new JsonObject { ["model"] = model, ["available"] = false, ["pairs"] = new List<object> { new List<object> { "en", "ja" } }, ["error"] = error },
        };

        static JsonObject WithUnavailable(JsonObject list)
        {
            var engines = (JsonObject)list["engines"];
            engines["ollama"] = Unavailable(Engines.OllamaModel, "Local Ollama is unavailable");
            engines["mtran"] = Unavailable("default", "MTranServer is not reachable at 127.0.0.1:8989. Start it or check TINYHONYAKUROUTER_MTRAN_URL");
            return list;
        }

        public static void EngineListDoesNotShowUnavailableEngines()
        {
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                window.BrowserInstalled = browser => false;
                var list = WithUnavailable(EngineList(("builtin", Engines.BuiltinModel, "en", "ja")));
                foreach (var before in new[] { I18n.Tr("busy.loading"), NoEngineJa })
                {
                    window.Output.Text = before;
                    window.Completed(window.Generation, "/engines", list, "");
                    Check.Equal("", window.Output.Text, "no reasons of other engines");
                }
                // 使えるエンジンが1つも無い
                var none = WithUnavailable(EngineList());
                window.Completed(window.Generation, "/engines", none, "");
                Check.Equal(NoEngineJa, window.Output.Text, "no engine (ja)");
                Check.True(window.Output.Text.Contains("「" + window.ManageModels.Text + "」"), "names the button");
                I18n.SetLanguage("en");
                window.Completed(window.Generation, "/engines", none, "");
                Check.Equal("No translation engine is available.\r\nDownload a model from Models.", window.Output.Text, "no engine (en)");
                Check.True(window.Output.Text.Contains(I18n.Tr("button.models") + "."), "names the button (en)");
                I18n.SetLanguage("ja");
                // 一覧の取得の失敗は、そのまま出す
                window.Completed(window.Generation, "/engines", null, "HTTP 500 · x");
                Check.Equal("HTTP 500 · x", window.Output.Text, "real failure");
                // 準備前のブラウザーだけが選べるときは、準備の案内
                window.BrowserInstalled = browser => browser == BrowserTranslation.Chrome;
                window.Completed(window.Generation, "/engines", none, "");
                Check.Equal(I18n.Tr("browser.select_setup", ("name", "Chrome"), ("product", "Google Chrome")).Replace("\n", "\r\n"),
                    window.Output.Text, "browser setup");
            }
        }

        /// <summary>本物の待ち受けと模擬の MTranServer：使える状態で選んでから、止める・拒否する。</summary>
        public static void MtranFailuresOnScreenHideEnvironmentNames()
        {
            using (var scope = new DownloadScope())
            {
                var token = false;
                var mtran = scope.Server((method, path, body, stream) =>
                    MockServer.Reply(stream, path == "/health" ? 200 : token ? 401 : 500, new JsonObject()));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_URL", $"http://127.0.0.1:{mtran.Port}");
                var folder = Path.Combine(scope.MtranDir, "en_ja");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "manifest.json"), "{}");
                File.WriteAllBytes(Path.Combine(folder, "model.onnx"), new byte[] { 1 });
                var window = Window(scope.Gui);
                window.BrowserInstalled = browser => false;
                window.Show();
                window.Start();
                Pump(() => !window.Busy, what: "engines");
                Check.Equal("mtran", (string)window.Engine.SelectedItem, "mtran available");
                Check.Equal("", window.Output.Text, "ollama reason is not shown");
                window.Source.Text = "Hello";
                string Submit()
                {
                    window.Submit();
                    Pump(() => !window.Busy, what: "translation");
                    return window.Output.Text.Replace("\r\n", "\n");
                }
                string Quick(string error)
                {
                    var quick = new QuickTranslator(Invoker(scope.Gui));
                    quick.Translate = request => (502, new JsonObject { ["error"] = error });
                    quick.CopySelection = () => "Hello";
                    quick.FromSelection();
                    Pump(() => PopupText(quick) != null && PopupText(quick) != I18n.Tr("quick.translating"), what: "quick error");
                    scope.Gui.Own(quick.Popup);
                    return PopupText(quick);
                }
                string Api() => (string)Translator.Handle(new JsonObject
                    { ["source"] = "en", ["target"] = "ja", ["text"] = "Hello", ["engine"] = "mtran", ["model"] = "default" }).Fields["error"];

                // モデル比較の列
                string Compare()
                {
                    var leg = new Comparison.Leg { Engine = "mtran", Model = "default", Source = "en", Target = "ja" };
                    var run = new Comparison.Batch("Hello", null).Run(new Comparison.Route { Last = leg });
                    Pump(() => run.IsCompleted, what: "comparison");
                    return run.Result.Error;
                }

                Check.Equal("HTTP 502 · MTranServer returned HTTP 500", Submit(), "other failures are unchanged");
                token = true;
                foreach (var language in I18n.Languages)
                {
                    I18n.SetLanguage(language);
                    Check.Equal("MTranServer rejected the access token. Check TINYHONYAKUROUTER_MTRAN_TOKEN", Api(), "API token error");
                    foreach (var shown in new[] { Submit(), Quick(Api()), Compare() })
                        Check.Equal(language == "ja" ? "MTranServer がアクセストークンを拒否しました（アクセストークンの設定を確認）"
                            : "MTranServer rejected the access token (check the access token setting)", shown, "token " + language);
                }
                mtran.Dispose();
                foreach (var language in I18n.Languages)
                {
                    I18n.SetLanguage(language);
                    Check.Equal($"MTranServer is not reachable at 127.0.0.1:{mtran.Port}. Start it or check TINYHONYAKUROUTER_MTRAN_URL", Api(), "API error");
                    foreach (var shown in new[] { Submit(), Quick(Api()), Compare() })
                        Check.Equal(language == "ja" ? MtranDownJa : "Cannot connect to MTranServer.\nStart MTranServer.", shown, "down " + language);
                }
                Check.True(((List<JsonObject>)Engines.Catalog(new[] { "mtran" })["mtran"]).Single()["error"].ToString()
                    .EndsWith("check TINYHONYAKUROUTER_MTRAN_URL"), "/engines error unchanged");
                window.Hide();
            }
        }

        public static void SettingErrorsOnScreenHideEnvironmentNames()
        {
            using (var scope = new GuiScope())
            {
                string Failure(Action action)
                {
                    try { action(); }
                    catch (Exception error) { return error.Message; }
                    throw new Exception("did not fail");
                }
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_URL", "http://example.org");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_LIBRETRANSLATE_URL", "http://example.org");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", "x");
                var errors = new[]
                {
                    (Failure(() => Mtran.Read()), "TINYHONYAKUROUTER_MTRAN_URL must be http://127.0.0.1:<port> or http://localhost:<port>"),
                    (Failure(() => LibreTranslation.Pairs()), "Set TINYHONYAKUROUTER_LIBRETRANSLATE_URL to a local HTTP address such as http://127.0.0.1:5000."),
                    (Failure(() => Console.Write(AppEnv.OllamaPort)), "TINYHONYAKUROUTER_OLLAMA_PORT is not a port number: x"),
                };
                foreach (var language in I18n.Languages)
                {
                    I18n.SetLanguage(language);
                    foreach (var (message, api) in errors)
                    {
                        Check.Equal(api, message, "API text unchanged");
                        var shown = ScreenError.Text(message);
                        Check.True(shown != message && !shown.Contains("TINYHONYAKUROUTER_"), shown);
                    }
                }
                // モデル管理（OLLAMA_PORT の誤りは一覧の読み込みの失敗として出る）
                var models = scope.Own(new ModelStorageDialog(null));
                models.Show();
                Pump(() => !models.Busy, what: "models");
                Check.Equal(I18n.Tr("engine.err.ollama_port"), models.Status.Text, "model manager");
                foreach (var same in new[] { null, "", "No available engine for en to ja.", "MTranServer returned HTTP 500" })
                    Check.Equal(same, ScreenError.Text(same), "others unchanged");
                foreach (var entry in I18n.Strings)
                    Check.True(entry.Value.Values.All(text => !text.Contains("TINYHONYAKUROUTER_")), entry.Key);
            }
        }
    }
}
