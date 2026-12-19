using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui;
using TinyHonyakuRouter.Gui.Dialogs;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        public static void ComparisonGoogle()
        {
            using (new GuiScope())
            using (var dialog = new ComparisonDialog("", new[] { "ja", "en" }))
            {
                string opened = null;
                MainWindow.OpenUrl = url => { opened = url; return true; };
                dialog.Show();
                var google = Descendants(dialog).OfType<Button>().Single(b => b.Text.Contains("Google"));
                Check.Equal(false, google.Enabled);
                var input = Descendants(dialog).OfType<TextBox>().Single();
                input.Text = "日本語 &+#?\r\n次";
                Check.Equal(null, opened);
                MainWindow.OpenUrl = url => false;
                google.PerformClick();
                var error = Descendants(dialog).OfType<Label>().Single(l => l.Text.Contains("Google"));
                MainWindow.OpenUrl = url => { opened = url; return true; };
                google.PerformClick();
                Check.Equal("", error.Text);
                Check.Equal("https://translate.google.com/?sl=ja&tl=en&text=%E6%97%A5%E6%9C%AC%E8%AA%9E+%26%2B%23%3F%0A%E6%AC%A1&op=translate", opened);
                dialog.Close();
            }
        }

        /// <summary>メイン画面から原文付きで開くと、開いてすぐ一括翻訳を始める。原文が空・同じ言語・メイン画面以外からは始めない。</summary>
        public static void ComparisonRunsOnShow()
        {
            using (new GuiScope())
            {
                foreach (var (text, pair, runOnShow, starts) in new[]
                {
                    ("Hello", new[] { "en", "ja" }, true, true),
                    ("  \r\n", new[] { "en", "ja" }, true, false),
                    ("Hello", new[] { "ja", "ja" }, true, false),
                    ("Hello", new[] { "en", "ja" }, false, false),
                    ("Hello", new[] { "en", "de" }, true, false),  // 比較に無い方向：先頭の項目に替わるので始めない
                    ("Hello", (string[])null, true, false),          // 方向が無い
                })
                using (var dialog = new ComparisonDialog(text, pair, runOnShow))
                {
                    var what = $"{text.Trim()} {string.Join("-", pair ?? new string[0])} runOnShow={runOnShow} ";
                    var run = Descendants(dialog).OfType<Button>().Single(b => b.Text == "一括翻訳" || b.Text == "Translate all");
                    var close = Descendants(dialog).OfType<Button>().Single(b => b.Text == I18n.Tr("models.close"));
                    var enabledBefore = run.Enabled;
                    dialog.Show();
                    Application.DoEvents();  // Shown は Show の後に届く
                    // 始めると、終わるまで「一括翻訳」と「閉じる」を押せない
                    Check.Equal(starts, !close.Enabled, what + "started");
                    Pump(() => close.Enabled, what: what + "finished");
                    if (!starts) Check.Equal(enabledBefore, run.Enabled, what + "run button unchanged");
                    // 終わった後は Esc で閉じられる（実行中に無効にした部品にフォーカスが残らない）
                    dialog.Activate();
                    Application.DoEvents();
                    if (Form.ActiveForm == dialog) Check.True(dialog.ContainsFocus, what + "focus after the run");
                    dialog.Close();
                }
            }
        }

        public static void ComparisonLongInput()
        {
            using (new GuiScope())
            {
                var text = string.Concat(Enumerable.Repeat("Long input\r\n", 40));
                foreach (var value in new[] { "", text, text })
                using (var dialog = new ComparisonDialog(value, new[] { "ja", "en" }))
                {
                    dialog.Show();
                    Application.DoEvents();
                    var input = dialog.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<TextBox>().Single();
                    Check.Equal(value, input.Text);
                    if (value.Length > 0) Check.Equal(ScrollBars.Vertical, input.ScrollBars);
                    dialog.Close();
                }
            }
        }

        public static void ComparisonCoverage()
        {
            using (new GuiScope())
            using (var server = new MockServer((m, p, b, s) => MockServer.Reply(s, 401, new JsonObject())))
            {
                var url = $"http://127.0.0.1:{server.Port}";
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_URL", url);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", server.Port.ToString());
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_LIBRETRANSLATE_URL", url);
                var sources = Comparison.Sources.ToList();
                Check.True(!BergamotModels.Languages.Concat(BrowserTranslation.All.SelectMany(b => b.Sources))
                    .Except(sources).Any(), "all source languages");
                foreach (var pair in BergamotModels.Pairs)
                {
                    var models = Comparison.Plan(pair.From, "en", "test").GetAwaiter().GetResult();
                    Check.Equal(1, models.Count(r => r.Last.Model == pair.Name), pair.Name);
                }
                foreach (var spec in OpusModels.All)
                {
                    var routes = Comparison.Plan(spec.Source, spec.Target, "test").GetAwaiter().GetResult();
                    Check.Equal(1, routes.Count(r => r.Last.Model == spec.Name), spec.Name);
                    if (spec.Source == "en")
                    {
                        Check.Equal("builtin,mtran,ollama,ctranslate2,libretranslate,chrome,edge",
                            string.Join(",", routes.Select(r => r.Last.Engine)), "all providers");
                        Check.True(routes.Single(r => r.Last.Engine == "libretranslate").Problem.Contains("401"), "authentication");
                    }
                }
                var pivot = Comparison.Plan("es", "ja", "Hola").GetAwaiter().GetResult();
                Check.True(pivot.Any(r => r.First?.Model == "bergamot-es-en" && r.Last.Model == Engines.BuiltinModel), "pivot");
                Check.True(pivot.All(r => r.Problem != null), "no downloads");
            }
        }

        public static void ComparisonBrowserAndServerResults()
        {
            using (var scope = new DownloadScope())
            using (var bergamot = new FakeBergamot())
            using (var dialog = new ComparisonDialog("Hello", new[] { "en", "ja" }))
            {
                FakeEnJaModel(scope);
                var dir = Directory.CreateDirectory(Path.Combine(scope.MtranDir, "en_ja")).FullName;
                foreach (var file in new[] { "manifest.json", "model.onnx" }) File.WriteAllText(Path.Combine(dir, file), "{}");
                var server = scope.Server((method, path, body, stream) =>
                {
                    if (path == "/api/tags") MockServer.Reply(stream, 200, new JsonObject
                        { ["models"] = new List<object> { new JsonObject { ["name"] = Engines.OllamaModel } } });
                    else if (path == "/languages") MockServer.Reply(stream, 200, new List<object>
                        { new JsonObject { ["code"] = "en", ["targets"] = new List<object> { "ja" } } });
                    else MockServer.Reply(stream, 200, new JsonObject
                    {
                        ["message"] = new JsonObject { ["content"] = "Ollama" },
                        ["translatedText"] = "LibreTranslate", ["result"] = "MTranServer"
                    });
                });
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", server.Port.ToString());
                foreach (var name in new[] { "MTRAN_URL", "LIBRETRANSLATE_URL" })
                    Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_" + name, $"http://127.0.0.1:{server.Port}");
                var workers = BrowserTranslation.All.ToDictionary(b => b, b => new JsonObject
                    { ["worker"] = Guid.NewGuid().ToString("N"), ["pairs"] = new List<object> { "en-ja" } });
                try
                {
                    foreach (var browser in workers.Keys)
                    {
                        Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_" + browser.Engine.ToUpperInvariant() + "_TRANSLATION", "1");
                        browser.Poll(workers[browser]);
                    }
                    dialog.Show();
                    var task = dialog.Execute();
                    Pump(() =>
                    {
                        foreach (var browser in workers.Keys)
                        {
                            var poll = workers[browser];
                            // 訳している間の生存確認（keepalive）は、待っているジョブを受け取らない（次の普通の poll が受け取る）
                            var alive = browser.Poll(new JsonObject { ["worker"] = poll["worker"], ["pairs"] = poll["pairs"], ["keepalive"] = true });
                            Check.True(!alive.ContainsKey("id") && !alive.ContainsKey("setup"), browser.Name + " keepalive takes no job");
                            var job = browser.Poll(poll);
                            if (!job.ContainsKey("id")) continue;
                            Check.Equal("Hello", job["text"]);
                            poll["job"] = job["id"];
                            poll["answer"] = browser.Name;
                        }
                        return task.IsCompleted;
                    });
                    task.GetAwaiter().GetResult();
                    Check.True(((Panel)dialog.Table.Parent).HorizontalScroll.Visible, "scroll to last model");
                    foreach (var button in dialog.Table.Controls.OfType<TableLayoutPanel>().SelectMany(p => p.Controls.OfType<Button>()))
                        button.PerformClick();
                    Check.Equal("[en>ja]Hello,MTranServer,Ollama,LibreTranslate,Chrome,Edge", string.Join(",", scope.Gui.Copied));
                }
                finally { foreach (var browser in workers.Keys) browser.Disconnect(); }
            }
        }

        public static void ComparisonSharesEnglishStep()
        {
            using (var scope = new DownloadScope())
            using (var bergamot = new FakeBergamot())
            {
                FakeEnJaModel(scope);
                FakeBergamotModel("es");
                var start = new Comparison.Leg { Engine = "builtin", Model = "bergamot-es-en", Source = "es", Target = "en" };
                var end = new Comparison.Leg { Engine = "builtin", Model = Engines.BuiltinModel, Source = "en", Target = "ja" };
                var other = new Comparison.Leg { Engine = "ctranslate2", Model = "opus-mt-en-ja", Source = "en", Target = "ja" };
                var routes = Comparison.ViaEnglish(new List<Comparison.Leg> { start, end, other });
                var batch = new Comparison.Batch("Hola", null);
                var tasks = routes.Select(batch.Run).ToArray();
                Pump(() => tasks.All(t => t.IsCompleted));
                Check.Equal(2, tasks.Length);
                Check.Equal("[en>ja][es>en]Hola", tasks[0].Result.Text);
                Check.True(tasks[1].Result.Error != null, "missing second engine");
                Check.Equal(1, bergamot.Calls.Count(c => c.StartsWith("es>en")), "shared first leg");
                Directory.CreateDirectory(AppEnv.DictionaryDir);
                File.WriteAllText(Path.Combine(AppEnv.DictionaryDir, "empty.json"), "{\"[en>ja]Hello\":\"\"}");
                var empty = new Comparison.Batch("Hello", Data.Dictionary.Load("empty.json"))
                    .Run(new Comparison.Route { Last = end });
                Pump(() => empty.IsCompleted);
                Check.True(empty.Result.Text == null && empty.Result.Error != null, "no empty clipboard value");
            }
        }

        public static void ComparisonProgressAndIsolation()
        {
            using (var gui = new GuiScope())
            using (var release = new ManualResetEventSlim())
            using (var server = new MockServer((method, path, body, stream) =>
            {
                if (path == "/languages") MockServer.Reply(stream, 200, new List<object>
                    { new JsonObject { ["code"] = "en", ["targets"] = new List<object> { "ja" } } });
                else if (path == "/api/tags") MockServer.Reply(stream, 200, new JsonObject
                    { ["models"] = new List<object> { new JsonObject { ["name"] = Engines.OllamaModel } } });
                else if (path == "/api/chat")
                {
                    release.Wait(10000);
                    MockServer.Reply(stream, 503, new JsonObject());
                }
                else if (path == "/translate") MockServer.Reply(stream, 200, new JsonObject { ["translatedText"] = "一行\n二行" });
                else MockServer.Reply(stream, 403, new JsonObject());
            }))
            {
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", server.Port.ToString());
                foreach (var name in new[] { "MTRAN_URL", "LIBRETRANSLATE_URL" })
                    Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_" + name, $"http://127.0.0.1:{server.Port}");
                Settings.SaveDefault("builtin", Engines.BuiltinModel);
                Settings.SaveCache(true, 20);
                var key = new Data.CacheKey("libretranslate", "default", "en", "ja", "Hello");
                var cache = new Data.TranslationCache();
                cache.Put(key, "以前の訳", 20 << 20);
                var before = File.ReadAllBytes(AppEnv.CacheFile);
                var saved = File.ReadAllText(AppEnv.SettingsFile);
                var old = Engines.Selection;
                Engines.Selection = ("ollama", Engines.OllamaModel);
                try
                {
                    using (var dialog = new ComparisonDialog("Hello", new[] { "en", "ja" }))
                    {
                        dialog.Show();
                        var task = dialog.Execute();
                        var outputs = dialog.Table.Controls.OfType<TextBox>();
                        Pump(() => task.IsCompleted || outputs.Any(o => o.Text.Length > 0));
                        Check.True(!task.IsCompleted, "result before slow model");
                        var success = outputs.Single(o => o.Text.Length > 0);
                        Check.True(success.AccessibleName.StartsWith("LibreTranslate"), "first result");
                        var actions = dialog.Table.Controls.OfType<TableLayoutPanel>();
                        actions.SelectMany(p => p.Controls.OfType<Button>()).Single(b => b.Enabled).PerformClick();
                        Check.Equal("一行\r\n二行", gui.Copied.Single());
                        release.Set();
                        Pump(() => task.IsCompleted);
                        task.GetAwaiter().GetResult();
                        Check.Equal(2, dialog.Table.ColumnCount);
                        Check.Equal(1, outputs.Select(o => o.Top).Distinct().Count());
                        var failure = actions.Single(p => p.Controls.OfType<Label>().Single().Text.StartsWith("失敗"));
                        Check.True(failure.Controls.OfType<Label>().Single().Text.EndsWith(" ms"), "failure time");
                        Check.True(outputs.Single(o => o != success).AccessibleName.StartsWith("Ollama"), "failed model");
                        Check.Equal("一行\r\n二行", success.Text);
                        Check.Equal(saved, File.ReadAllText(AppEnv.SettingsFile));
                        Check.Equal(("ollama", Engines.OllamaModel), Engines.Selection);
                        Check.True(before.SequenceEqual(File.ReadAllBytes(AppEnv.CacheFile)), "cache unchanged");
                        Check.Equal("以前の訳", cache.Get(key));
                    }
                }
                finally { release.Set(); Engines.Selection = old; }
            }
        }
    }
}
