// 画面の試験（Python 版の test_quick_translate.py・test_gui_icon.py と、test_model_download.py の画面の部分）。
// 常に手前のウィンドウを出すので、見えないデスクトップで動かす（csharp\test.bat）。利用者のクリップボード・ホットキー・トレイには触れない。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Gui;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Gui.Dialogs;
using TinyHonyakuRouter.Gui.Quick;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        // ---- 画面の試験の道具

        /// <summary>画面のメッセージを回しながら、条件がそろうまで待つ。</summary>
        static void Pump(Func<bool> condition, double seconds = 10, string what = "timed out")
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                if (condition()) return;
                Thread.Sleep(10);
            }
            throw new Exception(what);
        }

        static void PumpFor(double seconds)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        /// <summary>試験の間だけ画面の言語と差し替えた静的な値を変え、終わったら戻す。</summary>
        sealed class GuiScope : IDisposable
        {
            readonly string language = I18n.Current;
            readonly Func<IntPtr, int, int, int> register = NativeInput.Register;
            readonly Action<IntPtr> unregister = NativeInput.Unregister;
            readonly Func<(bool, bool)?> state = NativeInput.State;
            readonly Func<Point> cursor = NativeInput.CursorPosition;
            readonly Func<bool> menuOpen = NativeInput.MenuOpen;
            readonly Action<string> clipboard = QuickPopup.WriteClipboard;
            readonly bool startOnCreate = MainWindow.StartOnCreate;
            readonly Action<NotifyIcon, string, string> notify = MainWindow.Notify;
            readonly Func<List<StorageRow>> catalog = ModelStorageDialog.LoadCatalog;
            readonly Func<string, bool> reveal = ModelStorageDialog.RevealFolder;
            readonly Func<string, bool> openUrl = MainWindow.OpenUrl;
            readonly Func<DownloadCancel, UpdateRelease> findUpdate = MainWindow.FindUpdate;
            readonly string updateFolder = MainWindow.UpdateFolder;
            readonly Action<string, Version, bool> launchUpdate = MainWindow.LaunchUpdate;
            readonly List<IDisposable> owned = new List<IDisposable>();
            public readonly List<string> Copied = new List<string>();
            public readonly List<(string Title, string Text)> Notified = new List<(string, string)>();

            public GuiScope(string ui = "ja")
            {
                I18n.SetLanguage(ui);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_SETTINGS", Path.Combine(EnvScope.Current.Root, "settings", "settings.json"));
                // 何もつながらない：試験が必要な模擬のサーバーを立てる
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", FreePort().ToString());
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_URL", $"http://127.0.0.1:{FreePort()}");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", Path.Combine(EnvScope.Current.Root, "mtran"));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", Path.Combine(EnvScope.Current.Root, "bergamot", "en_ja"));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_SOURCE", $"http://127.0.0.1:{FreePort()}/v1");
                Directory.CreateDirectory(Path.Combine(EnvScope.Current.Root, "mtran"));
                // 本物のホットキー・クリップボード・トレイの通知・フォルダを開く操作は使わない
                NativeInput.Register = (hwnd, mods, vk) => 0;
                NativeInput.Unregister = hwnd => { };
                QuickPopup.WriteClipboard = Copied.Add;
                MainWindow.Notify = (tray, title, text) => Notified.Add((title, text));
                MainWindow.StartOnCreate = false;
                // 新しい版の確認は GitHub へ行かず、exe の差し替えも始めない
                MainWindow.FindUpdate = cancel => throw new Exception("checked for an update");
                MainWindow.UpdateFolder = Path.Combine(EnvScope.Current.Root, "app");
                MainWindow.LaunchUpdate = (work, version, hidden) => throw new Exception("launched " + work);
                MainWindow.OpenUrl = url => throw new Exception("opened " + url);
                ModelStorageDialog.RevealFolder = path => throw new Exception("revealed " + path);
            }

            public T Own<T>(T item) where T : IDisposable
            {
                owned.Add(item);
                return item;
            }

            public void Dispose()
            {
                owned.Reverse();
                foreach (var item in owned)
                {
                    try
                    {
                        if (item is MainWindow window) { window.Shutdown(); window.Quick.Popup?.Close(); }
                        if (item is Form form && form.Visible) { form.Hide(); }
                        item.Dispose();
                    }
                    catch (Exception) { }
                }
                foreach (Form form in Application.OpenForms.Cast<Form>().ToList())
                {
                    try { form.Hide(); form.Dispose(); }
                    catch (Exception) { }
                }
                PumpFor(0.05);
                I18n.SetLanguage(language);
                NativeInput.Register = register;
                NativeInput.Unregister = unregister;
                NativeInput.State = state;
                NativeInput.CursorPosition = cursor;
                NativeInput.MenuOpen = menuOpen;
                QuickPopup.WriteClipboard = clipboard;
                MainWindow.StartOnCreate = startOnCreate;
                MainWindow.Notify = notify;
                MainWindow.OpenUrl = openUrl;
                MainWindow.FindUpdate = findUpdate;
                MainWindow.UpdateFolder = updateFolder;
                MainWindow.LaunchUpdate = launchUpdate;
                ModelStorageDialog.LoadCatalog = catalog;
                ModelStorageDialog.RevealFolder = reveal;
            }
        }

        public static void BrowserModelManagerReportsMissingBrowserWithoutStartingServer()
        {
            using (var scope = new GuiScope())
            {
                var window = scope.Own(new MainWindow(0));
                window.BrowserInstalled = browser => false;
                foreach (var browser in BrowserTranslation.All)
                {
                    var message = window.OpenModelManager(browser);
                    Check.True(message.Contains(browser.Name) && message.Contains("インストール"), message);
                }
            }
        }

        public static void ExternalLibreStatsMissing() => ExternalLibre(false, false);
        public static void ExternalLibreMapMemoMissing() => ExternalLibre(true, false);
        public static void ExternalLibreStatsReady() => ExternalLibre(false, true);
        public static void ExternalLibreMapMemoReady() => ExternalLibre(true, true);

        static void ExternalLibre(bool mod, bool ready)
        {
            using (var scope = new GuiScope())
            using (var server = new MockServer((method, path, body, stream) => {
                if (path == "/languages") MockServer.Reply(stream, 200, new List<object> {
                    new JsonObject { ["code"] = "en", ["targets"] = new List<object> { "ja" } } });
                else MockServer.Reply(stream, 200, new JsonObject { ["translatedText"] = "素敵な曲です。" });
            }))
            {
                ClientDownload.Reset();
                var window = scope.Own(new MainWindow(0));
                window.BrowserInstalled = b => false;
                window.Show();
                window.Start();
                Pump(() => !window.Busy);
                const string url = "TINYHONYAKUROUTER_LIBRETRANSLATE_URL";
                Environment.SetEnvironmentVariable(url, "http://example.org");
                Check.Equal(0, ModelDownload.ExternalOffers("en", "ja", LibreTranslation.Engine).Count);
                Environment.SetEnvironmentVariable(url, ready ? $"http://127.0.0.1:{server.Port}" : null);
                if (!ready)
                {
                    var root = Path.Combine(AppEnv.SettingsDir, "libretranslate");
                    Directory.CreateDirectory(Path.Combine(root, "rt"));
                    File.WriteAllText(Path.Combine(root, ".owner"), "TinyHonyakuRouter-LibreTranslate-1");
                    foreach (var file in new[] { "rt/python.exe", "libre.py", ".files" })
                        File.WriteAllText(Path.Combine(root, file), "");
                    Check.Equal(0, ModelDownload.ExternalOffers("fr", "ja", LibreTranslation.Engine).Count);
                    Check.Throws<ArgumentException>(() => ModelDownload.OfferById("builtin+libre:en:ja"), "combined");
                }
                var port = window.Server.Port;
                var headers = mod ? ModHeader : null;
                const string id = "libre:en:ja";
                var request = new JsonObject { ["source"] = "auto", ["target"] = "ja", ["text"] = "This is a beautiful song." };
                var response = System.Threading.Tasks.Task.Run(() => Call(port, "POST", "/translate", request, headers));
                if (mod)
                {
                    Pump(() => response.IsCompleted);
                    Check.Equal(409, response.Result.Status);
                    var offer = ((List<object>)response.Result.Fields["downloads"]).Cast<JsonObject>().Single(o => Equals(o["id"], id));
                    Check.True(((string)offer["model"]).Contains(ready ? "(ready)" : "setup required"), "state");
                    Check.Equal(202, Call(port, "POST", "/download", new JsonObject { ["id"] = id }, headers).Status);
                }
                else
                {
                    DownloadConfirmDialog Prompt() => Application.OpenForms.OfType<DownloadConfirmDialog>().FirstOrDefault();
                    Pump(() => Prompt() != null);
                    var dialog = Prompt();
                    dialog.Choices.Single(c => c.Text.StartsWith("libretranslate /")).PerformClick();
                    Check.True(dialog.Chosen().Model.Contains(ready ? "準備済み" : "モデル未準備"), "state");
                    dialog.Download.PerformClick();
                }
                if (!ready && !mod)
                {
                    LibreDialog Setup() => Application.OpenForms.OfType<LibreDialog>().FirstOrDefault();
                    Pump(() => Setup() != null);
                    Check.True(Setup().Text.Contains("en-ja"), "setup direction");
                    Setup().Close();
                }
                if (mod)
                {
                    Pump(() => !ClientDownload.Active);
                    Check.Equal(ready ? "ok" : "failed", ClientDownload.State()["state"]);
                    Check.True(!Application.OpenForms.OfType<LibreDialog>().Any(), "no settings dialog");
                    request["engine"] = LibreTranslation.Engine;
                    request["model"] = "default";
                    if (ready) response = System.Threading.Tasks.Task.Run(() => Call(port, "POST", "/translate", request, headers));
                }
                Pump(() => response.IsCompleted);
                Check.Equal(ready ? 200 : 409, response.Result.Status, Json.Serialize(response.Result.Fields, false));
                if (ready) Check.Equal("libretranslate", response.Result.Fields["engine"]);
            }
        }

        public static void LiveVrModels()
        {
            var engine = Environment.GetEnvironmentVariable("LIVE_VR_ENGINE");
            if (engine != "edge" && engine != "chrome" && engine != "libretranslate") return;
            // Keep the OS user profile variable intact for Chromium. All Router paths remain isolated.
            Environment.SetEnvironmentVariable("USERPROFILE", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            using (var scope = new GuiScope())
            {
                ClientDownload.Reset();
                var window = scope.Own(new MainWindow(0));
                window.Show();
                window.Start();
                Pump(() => !window.Busy);
                var browser = BrowserTranslation.For(engine);
                if (browser == null) LibreRuntime.Install();
                else Check.True(!Directory.Exists(BrowserProcess.ProfileFolder(browser)), "fresh profile");
                var id = browser == null ? "libre:en:ja" : $"browser:{engine}:en:ja";
                var port = window.Server.Port;
                Console.WriteLine("offer " + ModelDownload.OfferById(id).Model);
                Check.Equal(202, Call(port, "POST", "/download", new JsonObject { ["id"] = id }, ModHeader).Status);
                Pump(() => !ClientDownload.Active || (long)ClientDownload.State()["done"] > 0 ||
                    (browser != null && browser.Acquisition != null), 90);
                ClientDownload.Cancel();
                Pump(() => !ClientDownload.Active, 90);
                Check.Equal("stopped", ClientDownload.State()["state"], "cancel");
                Console.WriteLine("cancelled: " + id);
                Check.Equal(202, Call(port, "POST", "/download", new JsonObject { ["id"] = id }, ModHeader).Status);
                string last = "";
                Pump(() => {
                    var s = Json.Serialize(ClientDownload.State(), false) + Json.Serialize(browser?.Acquisition, false);
                    if (s != last) Console.WriteLine(last = s);
                    Check.True(!Application.OpenForms.OfType<LibreDialog>().Any(), "no dialog");
                    return !ClientDownload.Active;
                }, 245);
                if (engine == "edge" && !Equals("ok", ClientDownload.State()["state"]))
                {
                    Check.Equal("failed", ClientDownload.State()["state"]);
                    Check.True(((string)ClientDownload.State()["message"]).Contains("could not create a translator"), "specific fallback");
                    Console.WriteLine("Edge fallback, no translation");
                    return;
                }
                Check.Equal("ok", ClientDownload.State()["state"]);
                Console.WriteLine(ModelDownload.OfferById(id).Model);
                var request = new JsonObject { ["source"] = "auto", ["target"] = "ja", ["text"] = "This is a beautiful song.", ["engine"] = engine, ["model"] = "default" };
                var response = System.Threading.Tasks.Task.Run(() => Call(port, "POST", "/translate", request, ModHeader));
                Pump(() => response.IsCompleted, 100);
                Console.WriteLine(Json.Serialize(response.Result.Fields, false));
                Check.Equal(200, response.Result.Status);
                if (browser == null) LibreRuntime.Stop();
            }
        }

        public static void ExternalBrowserStatsChrome() => ExternalBrowser(BrowserTranslation.Chrome, false);
        public static void ExternalBrowserStatsEdge() => ExternalBrowser(BrowserTranslation.Edge, false);
        public static void ExternalBrowserMapMemoChrome() => ExternalBrowser(BrowserTranslation.Chrome, true);
        public static void ExternalBrowserMapMemoEdge() => ExternalBrowser(BrowserTranslation.Edge, true);

        static void ExternalBrowser(BrowserTranslation browser, bool mod)
        {
            using (var scope = new GuiScope())
            {
                ClientDownload.Reset();
                var window = scope.Own(new MainWindow(0));
                window.BrowserInstalled = b => b == browser;
                Check.True(!browser.VersionSupportsApi(null) && !browser.VersionSupportsApi("120.0"), "missing or old");
                Check.True(browser.VersionSupportsApi("159.0"), "supported version");
                var launches = 0;
                window.LaunchBrowserTranslation = (b, url) => { launches++; return b == browser; };
                window.Show();
                window.Start();
                Pump(() => !window.Busy);
                var port = window.Server.Port;
                var id = "browser:" + browser.Engine + ":en:ja";
                var blocked = new JsonObject { ["worker"] = Guid.NewGuid().ToString("N"),
                    ["unavailable"] = new List<object> { "en-ja" } };
                browser.Poll(blocked);
                Check.Equal(0, ModelDownload.ExternalOffers("en", "ja", browser.Engine).Count, "API rejected pair");
                browser.Disconnect();
                var poll = new JsonObject { ["worker"] = Guid.NewGuid().ToString("N"), ["recordSetup"] = true };
                var headers = mod ? ModHeader : null;
                var request = new JsonObject { ["source"] = "auto", ["target"] = "ja", ["text"] = "This is a beautiful song." };
                var response = System.Threading.Tasks.Task.Run(() => Call(port, "POST", "/translate", request, headers));
                if (mod)
                {
                    Pump(() => response.IsCompleted);
                    Check.Equal(409, response.Result.Status, "missing");
                    var offer = ((List<object>)response.Result.Fields["downloads"]).Cast<JsonObject>()
                        .Single(o => ((string)o["id"]).StartsWith("browser:"));
                    Check.Equal(id, offer["id"], "installed only");
                    Check.Equal(true, offer["background"]);
                    ClientDownload.BrowserSetup = (b, from, to, progress, cancel) => {
                        Check.Equal(browser, b);
                        Check.Equal("en-ja", from + "-" + to);
                        poll["pairs"] = new List<object> { "en-ja" };
                        b.Poll(poll);
                    };
                    Check.True(((string)offer["model"]).Contains("setup required"), "setup label");
                    Check.Equal(202, Call(port, "POST", "/download", new JsonObject { ["id"] = id }, headers).Status, "start");
                }
                else
                {
                    DownloadConfirmDialog Dialog() => Application.OpenForms.OfType<DownloadConfirmDialog>().FirstOrDefault();
                    Pump(() => Dialog() != null);
                    var dialog = Dialog();
                    var choice = dialog.Choices.Single(c => c.Text.Contains("モデル未準備"));
                    choice.PerformClick();
                    Check.Equal(browser.Engine, dialog.Fields["download.engine"].Text, "selected details");
                    Check.Equal(id, dialog.Chosen().Id, "installed only");
                    dialog.Download.PerformClick();
                }
                if (!mod)
                {
                    Pump(() => launches == 1);
                    Check.Equal("en-ja", string.Join("-", (string[])browser.Poll(poll)["setup"]), "setup direction");
                    poll["pairs"] = new List<object> { "en-ja" };
                    browser.Poll(poll);
                }
                else
                {
                    Pump(() => !ClientDownload.Active);
                    request["engine"] = browser.Engine;
                    request["model"] = "default";
                }
                Check.True(ModelDownload.OfferById(id).Model.Contains("準備済み"), "prepared offer");
                if (mod)
                {
                    Pump(() => (string)ClientDownload.State()["state"] == "ok");
                    response = System.Threading.Tasks.Task.Run(() => Call(port, "POST", "/translate", request, headers));
                }
                for (var i = 0; i < 2; i++)
                {
                    Pump(() => {
                        var job = browser.Poll(poll);
                        if (job.ContainsKey("id"))
                        {
                            poll["job"] = job["id"];
                            poll["answer"] = "素敵な曲です。";
                            browser.Poll(poll);
                        }
                        return response.IsCompleted;
                    });
                    Check.Equal(200, response.Result.Status, Json.Serialize(response.Result.Fields, false));
                    Check.Equal(browser.Engine, response.Result.Fields["engine"], "selected browser");
                    Check.Equal(mod ? 0 : 1, launches, "no second setup");
                    if (i == 0)
                    {
                        request["text"] = "This song is great.";
                        response = System.Threading.Tasks.Task.Run(() => Call(port, "POST", "/translate", request, headers));
                    }
                }
            }
        }

        public static void InstalledChromeIsListedBeforeSetupWithoutChangingDefault()
        {
            using (var scope = new GuiScope())
            {
                var window = scope.Own(new MainWindow(0));
                window.BrowserInstalled = browser => browser == BrowserTranslation.Chrome;
                window.Output.Text = "";
                Settings.SaveDefault("builtin", "bergamot-en-ja");
                JsonObject data = new JsonObject { ["engines"] = new JsonObject
                {
                    ["builtin"] = new List<object> { new JsonObject { ["available"] = true,
                        ["model"] = "bergamot-en-ja", ["pairs"] = new List<object> { new List<object> { "en", "ja" } } } },
                } };
                window.Completed(window.Generation, "/engines", data, "");
                Check.True(window.Engine.Items.Contains("chrome"), "installed Chrome is offered before setup");
                Check.True(!window.Engine.Items.Contains("edge"), "Edge absent when not installed");
                Check.Equal("builtin", window.Engine.SelectedItem, "existing default retained");
                Check.Equal("Chrome を開く", window.BrowserSetupButton.Text, "installed browser label");
                Check.True(!window.BrowserSetupButton.Enabled, "builtin cannot open Chrome");
                window.Engine.SelectedItem = "chrome";
                Check.Equal(I18n.Tr("browser.select_setup", ("name", "Chrome"), ("product", "Google Chrome")).Replace("\n", "\r\n"),
                    window.Output.Text, "setup instruction is shown");
                Check.True(window.BrowserSetupButton.Enabled, "Chrome enables setup");
                window.Engine.SelectedItem = "builtin";
                Check.True(!window.BrowserSetupButton.Enabled, "switching back disables setup");
                window.Engine.SelectedItem = "chrome";
                Check.Equal(0, window.Model.Items.Count, "no model until prepared");
                Check.Equal("builtin", Settings.LoadDefault().Value.Engine, "unprepared option does not change saved default");
                window.Completed(window.Generation, "/engines", data, "");
                Check.Equal("chrome", window.Engine.SelectedItem, "refresh preserves the chosen option");
                window.BrowserInstalled = browser => false;
                window.Completed(window.Generation, "/engines", data, "");
                Check.True(!window.Engine.Items.Contains("chrome"), "Chrome absent when not installed");
            }
        }

        public static void InstalledEdgeIsAnIndependentEngine()
        {
            using (var scope = new GuiScope())
            {
                var window = scope.Own(new MainWindow(0));
                window.BrowserInstalled = browser => true;
                // 削除した firefox が保存値に残っていても、エラーにせず一覧の先頭（既定）を選ぶ。
                Settings.SaveDefault("firefox", "firefox");
                Check.True(Settings.LoadDefault() == null, "removed firefox default is ignored");
                JsonObject data = new JsonObject { ["engines"] = new JsonObject
                {
                    ["builtin"] = new List<object> { new JsonObject { ["available"] = true,
                        ["model"] = "bergamot-en-ja", ["pairs"] = new List<object> { new List<object> { "en", "ja" } } } },
                } };
                window.Completed(window.Generation, "/engines", data, "");
                Check.True(window.Engine.Items.Contains("chrome") && window.Engine.Items.Contains("edge"), "both browsers are engines");
                Check.True(!window.Engine.Items.Contains("firefox"), "firefox is not an engine");
                Check.Equal("builtin", window.Engine.SelectedItem, "saved firefox falls back to the first engine");
                Check.True(window.Output.Text.IndexOf("firefox", StringComparison.OrdinalIgnoreCase) < 0, "no firefox message");
                window.Engine.SelectedItem = "edge";
                Check.Equal("Edge を開く", window.BrowserSetupButton.Text, "button follows the selected browser");
                Check.True(window.BrowserSetupButton.Enabled, "Edge can open its own setup");
                Check.True(window.Output.Text.Contains("Microsoft Edge"), "Edge setup instruction is shown");
            }
        }

        public static void ChromeSetupButtonOpensLocalPageWithoutPowerShell()
        {
            var before = BrowserTranslation.Chrome.DesktopEnabled;
            var edgeBefore = BrowserTranslation.Edge.DesktopEnabled;
            var env = Environment.GetEnvironmentVariable("TINYHONYAKUROUTER_CHROME_TRANSLATION");
            try
            {
                BrowserTranslation.Chrome.DesktopEnabled = false;
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_CHROME_TRANSLATION", null);
                using (var scope = new GuiScope())
                {
                    var window = scope.Own(new MainWindow(0));
                    window.BrowserInstalled = browser => true;
                    window.Show();
                    string opened = null;
                    BrowserTranslation launched = null;
                    window.LaunchBrowserTranslation = (browser, url) =>
                    {
                        Check.True(browser.Enabled, "bridge is live when the browser opens");
                        launched = browser;
                        opened = url;
                        return true;
                    };
                    Check.True(!window.BrowserSetupButton.Enabled, "no selection at startup");
                    window.Engine.Items.Add("chrome");
                    window.Engine.SelectedItem = "chrome";
                    window.BrowserSetupButton.PerformClick();
                    Check.True(window.Server != null, "button starts the local API if needed");
                    Check.Equal($"http://127.0.0.1:{window.Server.Port}/chrome-translation", opened, "uses active port");
                    Check.Equal(I18n.Tr("browser.setup_help", ("name", "Chrome")).Replace("\n", "\r\n"), window.Output.Text, "shows preparation steps");
                    opened = null;
                    window.Engine.SelectedIndex = -1;
                    window.Engine.SelectedItem = "chrome";
                    Check.Equal($"http://127.0.0.1:{window.Server.Port}/chrome-translation", opened, "selection opens setup automatically");
                    opened = null;
                    window.Engine.Items.Add("edge");
                    window.Engine.SelectedItem = "edge";
                    Check.Equal($"http://127.0.0.1:{window.Server.Port}/edge-translation", opened, "Edge selection opens the Edge page");
                    Check.True(launched == BrowserTranslation.Edge, "Edge page is opened in Edge");
                }
            }
            finally
            {
                BrowserTranslation.Chrome.DesktopEnabled = before;
                BrowserTranslation.Edge.DesktopEnabled = edgeBefore;
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_CHROME_TRANSLATION", env);
            }
        }

        public static void ChromeBackgroundStartsOnlyForPreparedDirection()
        {
            foreach (var browser in BrowserTranslation.All)
                BackgroundStartsOnlyForPreparedDirection(browser);
        }

        static void BackgroundStartsOnlyForPreparedDirection(BrowserTranslation browser)
        {
            var previous = browser.StartBackground;
            var enabled = browser.DesktopEnabled;
            var other = BrowserTranslation.All.First(b => b != browser);
            try
            {
                browser.Disconnect();
                browser.DesktopEnabled = true;
                var worker = Guid.NewGuid().ToString("N");
                browser.Poll(new JsonObject { ["worker"] = worker, ["background"] = true,
                    ["pairs"] = new List<object> { "en-ja" } });
                Check.Equal(0, browser.Prepared().Count, "probing does not approve a pair");
                browser.RememberReady("en", "ja");
                browser.Disconnect();
                browser.DesktopEnabled = false;
                var starts = 0;
                browser.StartBackground = () =>
                {
                    starts++;
                    browser.Poll(new JsonObject { ["worker"] = worker,
                        ["pairs"] = new List<object> { "en-ja" } });
                    return true;
                };
                Check.True(browser.Enabled, "saved setup enables the browser after restart");
                Check.Equal(1, browser.OfferedPairs().Count, "prepared direction appears while idle");
                Check.Equal(0, starts, "listing does not start the browser");
                Check.True(!browser.EnsureReady("ja", "en"), "unprepared direction requires visible setup");
                Check.Equal(0, starts, "unprepared request has no background side effect");
                Check.True(browser.EnsureReady("en", "ja"), "prepared background worker becomes ready");
                Check.True(browser.EnsureReady("en", "ja"), "reuse worker");
                Check.Equal(1, starts, "launch only once");
                Check.True(!other.Pairs().Any(), "the other browser stays separate");
            }
            finally
            {
                browser.Disconnect();
                browser.StartBackground = previous;
                browser.DesktopEnabled = enabled;
            }
        }

        static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var inner in Descendants(child)) yield return inner;
            }
        }

        static int FreePort()
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        static Control Invoker(GuiScope scope)
        {
            var control = scope.Own(new Control());
            control.CreateControl();
            var _ = control.Handle;
            return control;
        }

        static string PopupText(QuickTranslator quick)
        {
            var popup = quick.Popup;
            if (popup == null || !popup.Visible) return null;
            return popup.ShowsText ? popup.Body.Text.Replace("\r\n", "\n") : popup.Message.Text;
        }

        static (int, JsonObject) FakeTranslate(List<JsonObject> requests, JsonObject request)
        {
            lock (requests) requests.Add(Copy(request));
            var target = (string)request["target"];
            return (200, new JsonObject
            {
                ["translation"] = $"<{target}>{request["text"]}", ["engine"] = "ollama", ["model"] = "m",
                ["source"] = Language.Detect((string)request["text"]), ["cached"] = false,
            });
        }

        static JsonObject Copy(JsonObject value)
        {
            var copy = new JsonObject();
            foreach (var pair in value) copy[pair.Key] = pair.Value;
            return copy;
        }

        static string Show(JsonObject value) => Json.Serialize(value, false);

        static void SameRequests(IEnumerable<JsonObject> expected, List<JsonObject> actual, string what)
        {
            List<JsonObject> got;
            lock (actual) got = actual.ToList();
            Check.Equal(string.Join("\n", expected.Select(Show)), string.Join("\n", got.Select(Show)), what);
        }

        // ---- 翻訳先（TargetTests）

        public static void QuickTargetIsTheOtherLanguage()
        {
            foreach (var text in new[] { "こんにちは", "カタカナ", "漢字", "Hello 世界", "ｶﾀｶﾅ" })
                Check.Equal("en", Hotkeys.AutoTarget(text), text);
            foreach (var text in new[] { "Hello", "123", "Ça va?", "  The sky\nis blue. " })
                Check.Equal("ja", Hotkeys.AutoTarget(text), text);
            foreach (var text in new[] { "Hello", "こんにちは", "Hello 世界", "42" })
                Check.True(Hotkeys.AutoTarget(text) != Language.Detect(text), "same rule as source auto: " + text);
        }

        // ---- ホットキーの読み方（HotkeyParseTests）

        public static void HotkeyParse()
        {
            Check.Equal((Hotkeys.ModControl | Hotkeys.ModAlt, (int)'T'), Hotkeys.Parse("Ctrl+Alt+T").Value, "Ctrl+Alt+T");
            Check.Equal((Hotkeys.ModControl | Hotkeys.ModShift, (int)'1'), Hotkeys.Parse("Ctrl+Shift+1").Value, "Ctrl+Shift+1");
            Check.Equal((Hotkeys.ModWin, 0x7B), Hotkeys.Parse("Meta+F12").Value, "Meta+F12");
            Check.Equal((Hotkeys.ModAlt, 0x20), Hotkeys.Parse("Alt+Space").Value, "Alt+Space");
            Check.Equal((Hotkeys.ModControl, 0x87), Hotkeys.Parse("Ctrl+F24").Value, "Ctrl+F24");
            Check.Equal("Win+T", Hotkeys.Display("Meta+T"), "display Win");
            Check.Equal("Ctrl+Alt+T", Hotkeys.Display("Ctrl+Alt+T"), "display");
            foreach (var text in new object[] { "", "T", "Shift+T", "Ctrl+", "Ctrl+Ctrl+T", "Ctrl+Alt+Ä", "Ctrl+F25", "Hyper+T", null, 3 })
                Check.True(Hotkeys.Parse(text) == null, "invalid " + Check.Show(text));
        }

        // ---- ホットキーの設定（HotkeySettingsTests）

        public static void HotkeySettings()
        {
            UseSettings();
            Check.Equal((true, "Ctrl+Alt+T"), Hotkeys.Load(), "default");
            Settings.SaveDefault("ollama", "m");
            Settings.SaveCache(false, 7);
            Settings.SaveUiLanguage("en");
            Hotkeys.Save(false, "Ctrl+Shift+Y");
            var data = (JsonObject)Json.Parse(File.ReadAllText(AppEnv.SettingsFile));
            Check.Equal("{\"enabled\": false, \"key\": \"Ctrl+Shift+Y\"}", Json.Serialize(data["hotkey"], false), "hotkey");
            Check.Equal("{\"engine\": \"ollama\", \"model\": \"m\"}", Json.Serialize(data["default"], false), "default");
            Check.Equal("{\"enabled\": false, \"max_mb\": 7}", Json.Serialize(data["cache"], false), "cache");
            Check.Equal("en", data["ui_language"], "ui_language");
            // 後でほかを保存してもホットキーは残る
            Settings.SaveCache(true, 9);
            Settings.SaveDefault("builtin", "bergamot-en-ja");
            Check.Equal((false, "Ctrl+Shift+Y"), Hotkeys.Load(), "kept");
            // 壊れた値は既定に戻す
            File.WriteAllText(AppEnv.SettingsFile, "{\"hotkey\": {\"enabled\": \"yes\", \"key\": \"Shift+T\"}}");
            Check.Equal((true, "Ctrl+Alt+T"), Hotkeys.Load(), "broken");
            Check.Throws<ArgumentException>(() => Hotkeys.Save(true, "T"), "save invalid");
        }

        // ---- クイック翻訳（TranslatorTests）

        public static void QuickEmptySelectionAndClipboard()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var requests = new List<JsonObject>();
                quick.Translate = request => FakeTranslate(requests, request);
                foreach (var text in new[] { "", "   \n\t" })
                {
                    quick.CopySelection = () => text;
                    quick.FromSelection();
                    Pump(() => PopupText(quick) == "文字が選択されていません", what: "no selection");
                    quick.ReadClipboard = () => text;
                    quick.FromClipboard();
                    Pump(() => PopupText(quick) == "クリップボードに文字がありません", what: "empty clipboard");
                }
                Check.Equal(0, requests.Count, "no request");
                scope.Own(quick.Popup);
            }
        }

        public static void QuickRequestUsesAutoAndTargetWithoutEngine()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var requests = new List<JsonObject>();
                quick.Translate = request => FakeTranslate(requests, request);
                quick.CopySelection = () => "Hello";
                quick.FromSelection();
                Pump(() => PopupText(quick) == "<ja>Hello", what: "Hello");
                scope.Own(quick.Popup);
                quick.ReadClipboard = () => "こんにちは";
                quick.FromClipboard();
                Pump(() => PopupText(quick) == "<en>こんにちは", what: "こんにちは");
                SameRequests(new[]
                {
                    new JsonObject { ["source"] = "auto", ["target"] = "ja", ["text"] = "Hello" },
                    new JsonObject { ["source"] = "auto", ["target"] = "en", ["text"] = "こんにちは" },
                }, requests, "requests");
                Check.Equal("ollama / m · 日本語 → 英語", quick.Popup.Info.Text, "info");
            }
        }

        public static void QuickEngineSelectedInWindowIsUsed()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var requests = new List<JsonObject>();
                quick.Translate = request => FakeTranslate(requests, request);
                quick.Preferred = () => ("ctranslate2", "opus-mt-en-ja");
                var chosen = new List<string>();
                quick.Choose = (source, target, prefer) =>
                {
                    lock (chosen) chosen.Add($"{source} {target} {prefer}");
                    return target == "en" ? ("ctranslate2", "opus-mt-ja-en") : ((string, string)?)null;
                };
                quick.ReadClipboard = () => "こんにちは";
                quick.FromClipboard();
                Pump(() => PopupText(quick) == "<en>こんにちは", what: "ja→en");
                scope.Own(quick.Popup);
                quick.ReadClipboard = () => "Hello";
                quick.FromClipboard();
                Pump(() => PopupText(quick) == "<ja>Hello", what: "en→ja");
                Check.Equal("ja en (ctranslate2, opus-mt-en-ja)|en ja (ctranslate2, opus-mt-en-ja)", string.Join("|", chosen), "chosen");
                // そのエンジンに使えるモデルが無い：既定の選び方に任せる
                SameRequests(new[]
                {
                    new JsonObject { ["source"] = "auto", ["target"] = "en", ["text"] = "こんにちは", ["engine"] = "ctranslate2", ["model"] = "opus-mt-ja-en" },
                    new JsonObject { ["source"] = "auto", ["target"] = "ja", ["text"] = "Hello" },
                }, requests, "requests");
            }
        }

        public static void QuickErrorIsShownAsReturned()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                quick.Translate = request => (409, new JsonObject { ["error"] = "No available engine for en to ja." });
                quick.CopySelection = () => "Hello";
                quick.FromSelection();
                Pump(() => PopupText(quick) == "No available engine for en to ja.", what: "error");
                scope.Own(quick.Popup);
                Check.True(!quick.Popup.CopyButton.Visible, "no copy button");
            }
        }

        public static void QuickOldResultIsDropped()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var requests = new List<JsonObject>();
                var releaseFirst = new ManualResetEventSlim();
                quick.Translate = request =>
                {
                    if ((string)request["text"] == "first") releaseFirst.Wait(5000);
                    return FakeTranslate(requests, request);
                };
                // 1件目が始まり、2件目は順番を待つ。1件目が最後に終わる。
                quick.CopySelection = () => "first";
                quick.FromSelection();
                Pump(() => requests.Count == 0 && PopupText(quick) == "翻訳中…", what: "translating");
                scope.Own(quick.Popup);
                var old = quick.Generation;
                quick.CopySelection = () => "second";
                quick.FromSelection();
                Check.Equal(old + 1, quick.Generation, "generation");
                releaseFirst.Set();
                Pump(() => PopupText(quick) == "<ja>second", what: "second");
                // 古い世代の結果は捨てる
                quick.Deliver(old, new QuickTranslator.Payload
                {
                    Anchor = quick.Popup.Anchor,
                    Result = new JsonObject { ["translation"] = "<ja>first", ["engine"] = "x", ["model"] = "y", ["source"] = "en", ["target"] = "ja" },
                });
                Check.Equal("<ja>second", PopupText(quick), "old dropped");
            }
        }

        public static void QuickClosingDropsTheRunningResult()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var requests = new List<JsonObject>();
                var gate = new ManualResetEventSlim();
                quick.Translate = request => { gate.Wait(5000); return FakeTranslate(requests, request); };
                quick.CopySelection = () => "Hello";
                quick.FromSelection();
                Pump(() => PopupText(quick) == "翻訳中…", what: "translating");
                scope.Own(quick.Popup);
                quick.Popup.Close();
                gate.Set();
                Pump(() => requests.Count == 1, what: "translated");
                PumpFor(0.2);
                Check.True(!quick.Popup.Visible, "still closed");
            }
        }

        static int BodyScrollMax(QuickPopup popup)
        {
            // 縦のスクロールバーが要らないなら最大値は 0（Qt の verticalScrollBar().maximum()）
            var info = new ScrollInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(ScrollInfo)), Mask = 0x1 | 0x2 };
            if (!GetScrollInfo(popup.Body.Handle, 1, ref info)) return 0;
            return Math.Max(0, info.Max - (int)info.Page + 1);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct ScrollInfo { public uint Size, Mask; public int Min, Max; public uint Page; public int Pos, TrackPos; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo info);

        public static void QuickShortTextsAreShownWithoutScrolling()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var popup = scope.Own(quick.Window());
                foreach (var text in new[] { "Hello", new string('a', 30), "茶色のキツネが怠け者の犬の上を飛び越えた。ローカル翻訳はこのPC上で実行されます。",
                                             "The quick brown fox jumps over the lazy dog. Local translation runs on this PC.",
                                             string.Concat(Enumerable.Repeat("x ", 300)) })
                {
                    popup.ShowResult(text, "builtin / bergamot-en-ja · 英語 → 日本語");
                    popup.OpenAt(new Point(100, 100));
                    PumpFor(0.05);
                    Check.Equal(0, BodyScrollMax(popup), "no scroll: " + text.Substring(0, Math.Min(20, text.Length)));
                    Check.True(popup.Width <= Ui.S(480), "width " + popup.Width);
                }
            }
        }

        public static void QuickEscapeCloses()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var popup = scope.Own(quick.Window());
                popup.ShowResult("x", "y");
                popup.OpenAt(new Point(10, 10));
                PumpFor(0.05);
                var generation = quick.Generation;
                // 訳文の欄に Esc を送る（キーの処理は Form の KeyPreview か ProcessDialogKey で受ける）
                SendMessage(popup.Body.Handle, 0x0100, (IntPtr)Keys.Escape, IntPtr.Zero);
                PumpFor(0.05);
                Check.True(!popup.Visible, "closed by Esc");
                Check.Equal(generation + 1, quick.Generation, "running result dropped");
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        public static void QuickClickOutsideIsIgnoredWhileTheTextMenuIsOpen()
        {
            // 訳文の右クリックのメニューはウィンドウの外にはみ出すことがある。開いている間の外のクリック・Esc では閉じない
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var popup = scope.Own(quick.Window());
                (bool, bool)? state = (false, false);
                var menu = true;
                NativeInput.State = () => state;
                NativeInput.CursorPosition = () => new Point(5, 5);
                NativeInput.MenuOpen = () => menu;
                popup.ShowMessage("x");
                popup.OpenAt(new Point(100, 100));
                popup.WatchInput();
                state = (true, false);
                popup.WatchInput();
                Check.True(popup.Visible, "click outside on the menu");
                state = (false, true);
                popup.WatchInput();
                Check.True(popup.Visible, "Esc closes the menu only");
                menu = false;
                state = (false, false);
                popup.WatchInput();
                state = (true, false);
                popup.WatchInput();
                Check.True(!popup.Visible, "click outside after the menu closed");
            }
        }

        public static void QuickClickOutsideOrEscapeClosesWithoutActivation()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var popup = scope.Own(quick.Window());
                (bool, bool)? state = (true, false);  // 開いたボタン（トレイのクリック）がまだ押されている
                var cursor = new Point(5, 5);
                NativeInput.State = () => state;
                NativeInput.CursorPosition = () => cursor;
                popup.ShowMessage("x");
                popup.OpenAt(new Point(100, 100));
                popup.WatchInput();
                Check.True(popup.Visible, "held since before");
                state = (false, false);
                popup.WatchInput();
                cursor = new Point(popup.Bounds.X + popup.Width / 2, popup.Bounds.Y + popup.Height / 2);
                state = (true, false);
                popup.WatchInput();
                Check.True(popup.Visible, "click inside");
                state = (false, false);
                popup.WatchInput();
                cursor = new Point(5, 5);
                state = (true, false);
                popup.WatchInput();
                Check.True(!popup.Visible, "new click outside");
                state = (false, true);
                popup.OpenAt(new Point(100, 100));
                popup.WatchInput();
                Check.True(popup.Visible, "Esc held when opened");
                state = (false, false);
                popup.WatchInput();
                state = (false, true);
                popup.WatchInput();
                Check.True(!popup.Visible, "new Esc");
                popup.OpenAt(new Point(100, 100));
                state = null;  // カーソルが読めない：閉じない
                popup.WatchInput();
                Check.True(popup.Visible, "unreadable");
                popup.Close();
            }
        }

        public static void QuickUsableWhileAModalDialogIsOpen()
        {
            using (var scope = new GuiScope())
            {
                var invoker = Invoker(scope);
                var quick = new QuickTranslator(invoker);
                var dialog = scope.Own(new Form { ShowInTaskbar = false });
                var clicked = 0;
                var popupClosed = false;
                invoker.BeginInvoke(new Action(() =>
                {
                    quick.CopySelection = () => "";
                    quick.FromSelection();
                }));
                // モーダルのダイアログを開いている間に結果を出し、「閉じる」を押す
                dialog.Shown += (s, e) =>
                {
                    Pump(() => PopupText(quick) == "文字が選択されていません", what: "no selection");
                    Check.Equal(dialog, quick.Popup.Owner, "owner is the modal dialog");
                    quick.Popup.CloseButton.Click += (s2, e2) => clicked++;
                    // 本物のクリックと同じく、ウィンドウのメッセージで押す（モーダルの間に無効なら届かない）
                    Check.True(IsWindowEnabled(quick.Popup.Handle), "popup enabled during modal");
                    SendMessage(quick.Popup.CloseButton.Handle, 0x00F5, IntPtr.Zero, IntPtr.Zero);  // BM_CLICK
                    popupClosed = !quick.Popup.Visible;
                    dialog.Close();
                };
                dialog.ShowDialog();
                scope.Own(quick.Popup);
                Check.Equal(1, clicked, "clicked");
                Check.True(popupClosed, "closed");
                // モーダルが無ければ持ち主は無い
                quick.FromSelection();
                Pump(() => PopupText(quick) == "文字が選択されていません", what: "again");
                Check.True(quick.Popup.Owner == null, "no owner");
            }
        }

        public static void QuickSurvivesTheOwnerDialogBeingDisposed()
        {
            // WinForms は持ち主のフォームを破棄すると持たれているフォームも破棄する。ダイアログ（using で破棄される）を
            // 閉じた後も、訳文のウィンドウが使えること
            using (var scope = new GuiScope())
            {
                var invoker = Invoker(scope);
                var quick = new QuickTranslator(invoker);
                quick.CopySelection = () => "";
                using (var dialog = new Form { ShowInTaskbar = false })
                {
                    dialog.Shown += (s, e) =>
                    {
                        quick.FromSelection();
                        Pump(() => PopupText(quick) == "文字が選択されていません", what: "no selection");
                        Check.Equal(dialog, quick.Popup.Owner, "owner is the modal dialog");
                        dialog.Close();
                    };
                    dialog.ShowDialog();
                }
                scope.Own(quick.Popup);
                Check.True(!quick.Popup.IsDisposed, "popup survives the dialog");
                Check.True(quick.Popup.Owner == null, "owner released");
                quick.Popup.Close();
                quick.FromSelection();
                Pump(() => quick.Popup.Visible && PopupText(quick) == "文字が選択されていません", what: "shown again");
                quick.Popup.Close();
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsWindowEnabled(IntPtr hwnd);

        public static void QuickClipboardBusyMessageIsTranslated()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                quick.ReadClipboard = () => throw new IOException(I18n.Tr("quick.clipboard_busy"));
                quick.FromClipboard();
                Pump(() => PopupText(quick) == "ほかのアプリがクリップボードを使用中です。しばらく待ってから再試行してください。", what: "busy");
                scope.Own(quick.Popup);
            }
        }

        public static void QuickCopyButtonCopiesTheTranslation()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var popup = scope.Own(quick.Window());
                popup.ShowResult("訳文です", "x");
                popup.OpenAt(new Point(10, 10));
                popup.CopyButton.PerformClick();
                Check.Equal("訳文です", scope.Copied.LastOrDefault(), "copied");
                popup.ShowResult("1行目\n2行目", "x");
                popup.CopyButton.PerformClick();
                Check.Equal("1行目\r\n2行目", scope.Copied.LastOrDefault(), "copied lines");
            }
        }

        public static void QuickCachedAndSizeLimits()
        {
            using (var scope = new GuiScope())
            {
                var quick = new QuickTranslator(Invoker(scope));
                var popup = scope.Own(quick.Window());
                var info = QuickTranslator.ResultInfo(new JsonObject
                {
                    ["engine"] = "builtin", ["model"] = "bergamot-en-ja", ["source"] = "en", ["target"] = "ja", ["cached"] = true,
                });
                Check.Equal("builtin / bergamot-en-ja · 英語 → 日本語 · キャッシュから", info, "info");
                popup.ShowResult(string.Concat(Enumerable.Repeat("word ", 4000)), info);
                popup.OpenAt(popup.Anchor);
                PumpFor(0.05);
                var area = popup.Available();
                Check.True(popup.Width <= Ui.S(480), "width " + popup.Width);
                Check.True(popup.Height <= area.Height / 2, "height " + popup.Height);
                Check.True(area.Contains(popup.Bounds), "inside the work area");
                Check.True(BodyScrollMax(popup) > 0, $"scrolls: popup {popup.Size} body {popup.Body.Size} {popup.Body.ScrollBars} area {area} lines {popup.Body.GetLineFromCharIndex(popup.Body.TextLength)}");
            }
        }

        public static void QuickPositionFlipsAtTheEdges()
        {
            using (var scope = new GuiScope())
            {
                var popup = scope.Own(new QuickPopup());
                var area = new Rectangle(0, 0, 1000, 800);
                popup.Anchor = new Point(100, 100);
                Check.Equal(new Point(112, 116), popup.Position(200, 100, area), "below right");
                popup.Anchor = new Point(950, 780);
                Check.Equal(new Point(950 - 12 - 200, 780 - 16 - 100), popup.Position(200, 100, area), "flipped");
                popup.Anchor = new Point(5, 5);
                Check.Equal(new Point(0, 0), popup.Position(2000, 1000, area), "kept inside");
            }
        }

        // ---- メイン画面のホットキー・トレイ（HotkeyWindowTests）

        static MainWindow Window(GuiScope scope) => scope.Own(new MainWindow(FreePort()));

        public static void WindowFailedHotkeyIsReportedAndAppKeepsRunning()
        {
            using (var scope = new GuiScope())
            {
                NativeInput.Register = (hwnd, mods, vk) => Hotkeys.ErrorHotkeyAlreadyRegistered;
                var window = Window(scope);
                Check.Equal("ホットキー:Ctrl+Alt+T (登録できませんでした。エラー 1409)", window.HotkeyStatus.Text, "status");
                Check.Equal(1, scope.Notified.Count, "notified once");
                Check.Equal("ホットキーを登録できませんでした", scope.Notified[0].Title, "notify title");
                Check.True(scope.Notified[0].Text.Contains("「⚙ 設定」で別のキーを指定してください"), scope.Notified[0].Text);
                Check.True(window.Hotkey.Registered == null, "not registered");
                I18n.SetLanguage("en");
                window.Retranslate();
                Check.Equal("Hotkey:Ctrl+Alt+T (could not be registered; error 1409)", window.HotkeyStatus.Text, "en status");
                window.ApplyHotkey((true, "Shift+T"));
                Check.Equal("Hotkey:Shift+T (this key cannot be used)", window.HotkeyStatus.Text, "en invalid");
                I18n.SetLanguage("ja");
                window.Retranslate();
                Check.Equal("ホットキー:Shift+T (使用できないキーです)", window.HotkeyStatus.Text, "invalid");
            }
        }

        public static void WindowHotkeySuccessOffAndUnregister()
        {
            using (var scope = new GuiScope())
            {
                var calls = new List<string>();
                NativeInput.Register = (hwnd, mods, vk) => { calls.Add($"on {mods} {vk} {hwnd != IntPtr.Zero}"); return 0; };
                NativeInput.Unregister = hwnd => calls.Add($"off {hwnd != IntPtr.Zero}");
                var window = Window(scope);
                Check.Equal("Ctrl+Alt+T", window.Hotkey.Registered, "registered");
                Check.Equal($"on {Hotkeys.ModControl | Hotkeys.ModAlt} {(int)'T'} True", calls[0], "register call");
                Check.Equal("ホットキー:Ctrl+Alt+T (選択した文字を翻訳)", window.HotkeyStatus.Text, "status");
                window.ApplyHotkey((true, "Meta+Shift+F2"));
                Check.Equal("ホットキー:Shift+Win+F2 (選択した文字を翻訳)", window.HotkeyStatus.Text, "changed in Settings");
                window.ApplyHotkey((false, "Ctrl+Alt+T"));
                Check.Equal("off True", calls.Last(), "unregistered on the window");
                Check.True(window.Hotkey.Registered == null, "none");
                Check.Equal("ホットキー:オフ", window.HotkeyStatus.Text, "off");
                Check.Equal(0, scope.Notified.Count, "no notification");
            }
        }

        public static void WindowTrayMenuHasClipboardItemBelowShow()
        {
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                var texts = window.TrayMenu.Items.OfType<ToolStripMenuItem>().Where(item => item.Available).Select(item => item.Text);
                Check.Equal("画面を表示|クリップボードを翻訳|ログイン時に自動起動|自動起動を解除|アンインストール|終了",
                    string.Join("|", texts), "tray");
                Check.Equal(2, window.TrayMenu.Items.OfType<ToolStripSeparator>().Count(item => item.Available), "separators");
            }
        }

        public static void WindowTrayUninstallConfirmationAppearsAtBottomRight()
        {
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                var area = Screen.PrimaryScreen.WorkingArea;
                window.TrayMenu.Show(new Point(area.Right - 1, area.Bottom - 1));
                var uninstall = window.TrayMenu.Items.OfType<ToolStripMenuItem>()
                    .Single(item => item.Text == I18n.Tr("tray.uninstall"));
                Rectangle? bounds = null;
                bool topMost = false;
                EventHandler cancel = (s, e) =>
                {
                    var dialog = Application.OpenForms.OfType<MessageDialog>().FirstOrDefault(form => form.Visible);
                    if (dialog == null) return;
                    bounds = dialog.Bounds;
                    topMost = dialog.TopMost;
                    ((Button)dialog.CancelButton).PerformClick();
                };
                Application.Idle += cancel;
                try { uninstall.PerformClick(); }
                finally { Application.Idle -= cancel; }

                Check.True(bounds.HasValue && area.Contains(bounds.Value), "confirmation stays in the work area");
                Check.Equal(Ui.S(12), area.Right - bounds.Value.Right, "right edge");
                Check.Equal(Ui.S(12), area.Bottom - bounds.Value.Bottom, "bottom edge");
                Check.True(topMost, "confirmation stays above other windows");
            }
        }

        public static void WindowQuitClosesTheResultWindowFirst()
        {
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                var popup = window.Quick.Window();
                popup.ShowMessage("x");
                popup.OpenAt(new Point(10, 10));
                var quit = 0;
                window.QuitRequested += () => quit++;
                window.TrayMenu.Items.OfType<ToolStripMenuItem>().Last().PerformClick();
                Check.True(!popup.Visible, "popup closed first");
                Check.Equal(0, quit, "quit after the menu");
                Pump(() => quit == 1, 2, "quit requested");
            }
        }

        public static void WindowWmHotkeyTriggersTranslation()
        {
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                var pressed = 0;
                window.Quick.CopySelection = () => { Interlocked.Increment(ref pressed); return ""; };
                SendMessage(window.Handle, Hotkeys.WmHotkey, (IntPtr)Hotkeys.HotkeyId, IntPtr.Zero);
                SendMessage(window.Handle, Hotkeys.WmHotkey, (IntPtr)1, IntPtr.Zero);  // ほかの番号は受けない
                Pump(() => PopupText(window.Quick) == "文字が選択されていません", what: "translated the selection");
                PumpFor(0.1);
                Check.Equal(1, pressed, "pressed once");
            }
        }

        public static void WindowCloseHidesToTheTray()
        {
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                window.Show();
                window.Close();
                Check.True(!window.IsDisposed && !window.Visible, "hidden, not closed");
                window.Restore();
                Check.True(window.Visible, "shown again");
                window.Hide();
            }
        }

        public static void WindowExternalCloseHidesToTheTray()
        {
            // 外からの WM_CLOSE（taskkill など。CloseReason.TaskManagerClosing）も隠すだけで、アプリは使える
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                window.Show();
                SendMessage(window.Handle, 0x0010, IntPtr.Zero, IntPtr.Zero);  // WM_CLOSE
                PumpFor(0.1);
                Check.True(!window.IsDisposed && !window.Visible, "hidden, not disposed");
                window.Restore();
                Check.True(window.Visible, "shown again");
                window.Hide();
            }
        }

        public static void WindowTrayUsesTheSmallIcon()
        {
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                var size = SystemInformation.SmallIconSize.Width;
                Check.Equal(size, window.Tray.Icon.Width, "tray icon size");
                // 小さい大きさ用の絵（32 px の絵を縮めたものではない）
                using (var shown = window.Tray.Icon.ToBitmap())
                using (var drawn = AppIcon.Draw(size))
                {
                    var differ = 0;
                    for (var x = 0; x < size; x++)
                        for (var y = 0; y < size; y++)
                        {
                            Color a = shown.GetPixel(x, y), b = drawn.GetPixel(x, y);
                            if (Math.Abs(a.A - b.A) > 8 || (b.A > 128 && (Math.Abs(a.R - b.R) > 8 || Math.Abs(a.G - b.G) > 8 || Math.Abs(a.B - b.B) > 8))) differ++;
                        }
                    Check.True(differ <= size * size / 50, $"same image as AppIcon.Draw({size}): {differ} pixels differ");
                }
            }
        }

        public static void WindowPortInUseIsShownAndKeepsRunning()
        {
            using (var scope = new GuiScope())
            {
                var busy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                busy.Start();
                try
                {
                    var port = ((System.Net.IPEndPoint)busy.LocalEndpoint).Port;
                    var window = scope.Own(new MainWindow(port));
                    window.Start();
                    Check.Equal("start_failed", window.State, "state");
                    Check.Equal("起動失敗 (http://127.0.0.1)", window.Status.Text, "status");
                    Check.True(window.Output.Text.Contains(port.ToString()), window.Output.Text);
                    Check.True(window.Server == null, "no server");
                }
                finally { busy.Stop(); }
            }
        }

        public static void WindowStatusLineShowsStateAndAddressWithoutPort()
        {
            using (var scope = new GuiScope())
            {
                var port = FreePort();
                var window = scope.Own(new MainWindow(port));
                window.SendRequest = (path, payload) => { };
                Check.Equal("停止中 (http://127.0.0.1)", window.Status.Text, "before the start");
                window.Start();
                Check.Equal("稼働中 (http://127.0.0.1)", window.Status.Text, "running");
                Check.Equal(port, window.Server.Port, "the real port is unchanged");
                Check.Equal("Tiny Honyaku Router · 稼働中", window.Tray.Text, "tray");
                I18n.SetLanguage("en");
                window.Retranslate();
                Check.Equal("Running (http://127.0.0.1)", window.Status.Text, "en running");
                window.Stop();
                Check.Equal("Stopped (http://127.0.0.1)", window.Status.Text, "en stopped");
                I18n.SetLanguage("ja");
                window.Retranslate();
                Check.Equal("停止中 (http://127.0.0.1)", window.Status.Text, "stopped");
            }
        }

        static JsonObject EngineList(params (string Engine, string Model, string Source, string Target)[] items)
        {
            var engines = new JsonObject();
            foreach (var item in items)
            {
                if (!(engines.Get(item.Engine) is List<object> list)) engines[item.Engine] = list = new List<object>();
                list.Add(new JsonObject
                {
                    ["model"] = item.Model, ["available"] = true,
                    ["pairs"] = new List<object> { new List<object> { item.Source, item.Target } }, ["error"] = null,
                });
            }
            return new JsonObject { ["engines"] = engines, ["default"] = null };
        }

        // エンジンを省いた API の依頼（MyBeatSaberStats・MapMemo）は、メイン画面で今選んでいるエンジンを使う。選び直したら保存し、次の起動で戻す。
        public static void WindowSelectionIsUsedForRequestsWithoutEngine()
        {
            using (var scope = new GuiScope())
            {
                UseSettings();
                if (File.Exists(AppEnv.SettingsFile)) File.Delete(AppEnv.SettingsFile);
                var list = EngineList(("ctranslate2", "opus-mt-en-ja", "en", "ja"), ("ctranslate2", "opus-mt-ja-en", "ja", "en"),
                                      ("builtin", Engines.BuiltinModel, "en", "ja"));
                var window = Window(scope);
                window.SendRequest = (path, payload) => { };
                Check.True(Engines.Selection == null, "no list yet");
                window.Completed(window.Generation, "/engines", list, "");
                // 何も保存していない：画面に出ている先頭（ctranslate2）を、そのまま使う。一覧の表示だけでは保存しない
                Check.Equal(("ctranslate2", "opus-mt-en-ja"), Engines.Selection.Value, "shown engine");
                Check.True(Settings.LoadDefault() == null, "not saved by the list");
                Check.True(!Descendants(window).OfType<Button>().Any(b => b.Text == "既定にする"), "no Set default button");
                // 利用者が builtin を選ぶ
                window.Engine.SelectedIndex = window.Engine.Items.IndexOf("builtin");
                Check.Equal(("builtin", Engines.BuiltinModel), Engines.Selection.Value, "selected builtin");
                Check.Equal(("builtin", Engines.BuiltinModel), Settings.LoadDefault().Value, "saved");
                // 一覧を取り直しても、選んだものを保つ
                window.Completed(window.Generation, "/engines", list, "");
                Check.Equal("builtin", (string)window.Engine.SelectedItem, "kept after refresh");
                // モデルを選び直しても保存する
                window.Engine.SelectedIndex = window.Engine.Items.IndexOf("ctranslate2");
                Check.Equal(("ctranslate2", "opus-mt-en-ja"), Settings.LoadDefault().Value, "engine saved with its first model");
                window.Model.SelectedIndex = 1;
                Check.Equal(("ctranslate2", "opus-mt-ja-en"), Settings.LoadDefault().Value, "model saved");
                Check.Equal(("ctranslate2", "opus-mt-ja-en"), Engines.Selection.Value, "model selected");
                // 次の起動（新しい画面）：保存したものを選び直す。モデルも保存したもの
                Settings.SaveDefault("ctranslate2", "opus-mt-ja-en");
                window.Stop();
                Check.True(Engines.Selection == null, "stopped");
                window.Completed(window.Generation, "/engines", list, "");
                Check.Equal(("ctranslate2", "opus-mt-ja-en"), Engines.Selection.Value, "restored saved choice");
                // 保存した選択が一覧に無い（止まっている）：画面に出ているものを使い、保存した選択は消さない
                window.Stop();
                window.Completed(window.Generation, "/engines", EngineList(("builtin", Engines.BuiltinModel, "en", "ja")), "");
                Check.Equal(("builtin", Engines.BuiltinModel), Engines.Selection.Value, "fallback shown");
                Check.Equal(("ctranslate2", "opus-mt-ja-en"), Settings.LoadDefault().Value, "saved choice kept");
                // 保存したエンジンが使えるようになったら、一覧の取り直しで戻る
                window.Completed(window.Generation, "/engines", list, "");
                Check.Equal(("ctranslate2", "opus-mt-ja-en"), Engines.Selection.Value, "back to the saved choice");
                // 設定ファイルが読めないときは、選び直しても書かない（ほかの設定を消さない）
                File.WriteAllText(AppEnv.SettingsFile, "{\"hotkey\": broken");
                window.Engine.SelectedIndex = window.Engine.Items.IndexOf("builtin");
                Check.Equal("{\"hotkey\": broken", File.ReadAllText(AppEnv.SettingsFile), "broken settings kept");
                Check.Equal(("builtin", Engines.BuiltinModel), Engines.Selection.Value, "still used while running");
                File.Delete(AppEnv.SettingsFile);
            }
            Check.True(Engines.Selection == null, "cleared when the window closes");
        }

        // エンジンを省いた依頼は、選んでいるエンジンのその方向のモデルで訳し、そのエンジンのキャッシュだけを使う。
        public static void RequestWithoutEngineUsesSelectionAndItsCache()
        {
            using (var scope = new DownloadScope())
            {
                UseSettings();
                if (File.Exists(AppEnv.SettingsFile)) File.Delete(AppEnv.SettingsFile);
                var mtranCalls = 0;
                var ollama = scope.Server((method, path, body, stream) =>
                {
                    if (path == "/api/tags")
                        MockServer.Reply(stream, 200, new JsonObject { ["models"] = new List<object> { new JsonObject { ["name"] = Engines.OllamaModel, ["size"] = 1, ["digest"] = "d" } } });
                    else if (path == "/api/chat")
                        MockServer.Reply(stream, 200, new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = "オラマ訳" } });
                    else MockServer.Reply(stream, 404, new JsonObject { ["error"] = "unknown" });
                });
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", ollama.Port.ToString());
                var mtran = scope.Server((method, path, body, stream) =>
                {
                    if (path == "/health") MockServer.Reply(stream, 200, new JsonObject { ["status"] = "ok" });
                    else if (path == "/translate") { Interlocked.Increment(ref mtranCalls); MockServer.Reply(stream, 200, new JsonObject { ["result"] = "エム訳" }); }
                    else MockServer.Reply(stream, 404, new JsonObject { ["error"] = "unknown" });
                });
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_URL", $"http://127.0.0.1:{mtran.Port}");
                var folder = Path.Combine(scope.MtranDir, "en_ja");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "manifest.json"), "{}");
                File.WriteAllBytes(Path.Combine(folder, "model.onnx"), new byte[] { 1 });
                Check.True(Engines.Selection == null, "no selection");
                // 同じ原文の Ollama の訳をキャッシュに入れておく
                var (status, fields) = Translator.Handle(new JsonObject { ["source"] = "en", ["target"] = "ja", ["text"] = "Hello", ["engine"] = "ollama", ["model"] = Engines.OllamaModel });
                Check.Equal("オラマ訳", fields.Get("translation"), "ollama " + Check.Show(fields));
                // 選んでいない間は、これまでどおりの順（builtin は無い → mtran）
                (status, fields) = Translator.Handle(new JsonObject { ["source"] = "en", ["target"] = "ja", ["text"] = "Hello" });
                Check.Equal("mtran", fields.Get("engine"), "order without selection " + Check.Show(fields));
                new TranslationCache().Clear();
                Translator.Handle(new JsonObject { ["source"] = "en", ["target"] = "ja", ["text"] = "Hello", ["engine"] = "ollama", ["model"] = Engines.OllamaModel });
                mtranCalls = 0;
                Engines.Selection = ("mtran", Engines.MtranModel);
                try
                {
                    (status, fields) = Translator.Handle(new JsonObject { ["source"] = "en", ["target"] = "ja", ["text"] = "Hello" });
                    Check.Equal(200, status, "status " + Check.Show(fields));
                    Check.Equal("mtran", fields["engine"], "selected engine");
                    Check.Equal("エム訳", fields["translation"], "mtran translation");
                    Check.Equal(false, fields["cached"], "not the ollama cache");
                    (status, fields) = Translator.Handle(new JsonObject { ["source"] = "auto", ["target"] = "ja", ["text"] = "Hello" });
                    Check.Equal("mtran", fields["engine"], "selected engine again");
                    Check.Equal(true, fields["cached"], "its own cache");
                    Check.Equal(1, mtranCalls, "mtran called once");
                    // 選んだエンジンを替えれば、そのエンジンのキャッシュ
                    Engines.Selection = ("ollama", Engines.OllamaModel);
                    (status, fields) = Translator.Handle(new JsonObject { ["source"] = "en", ["target"] = "ja", ["text"] = "Hello" });
                    Check.Equal("ollama|オラマ訳|True", $"{fields["engine"]}|{fields["translation"]}|{fields["cached"]}", "ollama cache");
                }
                finally { Engines.Selection = null; }
            }
        }

        // ---- アイコン（test_gui_icon.py）

        public static void IconHasEverySize()
        {
            // System.Drawing.Icon（.NET Framework）は PNG の 256 px を選ばないので、.ico の中身を自分で読む。
            // Windows がその PNG をアイコンとして読めることも確かめる。
            byte[] data;
            using (var stream = new MemoryStream())
            {
                AppIcon.Make().Save(stream);
                data = stream.ToArray();
            }
            var count = BitConverter.ToInt16(data, 4);
            var sizes = new List<int>();
            for (var i = 0; i < count; i++)
            {
                var entry = 6 + 16 * i;
                var size = data[entry] == 0 ? 256 : data[entry];
                sizes.Add(size);
                var length = BitConverter.ToInt32(data, entry + 8);
                var offset = BitConverter.ToInt32(data, entry + 12);
                var bytes = new byte[length];
                Array.Copy(data, offset, bytes, 0, length);
                using (var png = new MemoryStream(bytes))
                using (var image = new Bitmap(png))
                {
                    Check.Equal(size, image.Width, "width " + size);
                    Check.Equal(size, image.Height, "height " + size);
                    // 角の丸い四角：中心は不透明、角は透明
                    Check.Equal(255, (int)image.GetPixel(size / 2, size / 2).A, "centre " + size);
                    Check.True(image.GetPixel(0, 0).A < 255, "corner " + size);
                }
                var handle = CreateIconFromResourceEx(bytes, (uint)bytes.Length, true, 0x00030000, size, size, 0);
                Check.True(handle != IntPtr.Zero, "Windows reads the icon " + size);
                using (var icon = Icon.FromHandle(handle))
                    Check.Equal(size, icon.Width, "Windows icon width " + size);
                DestroyIcon(handle);
            }
            Check.Equal("16 24 32 48 64 256", string.Join(" ", sizes), "sizes");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint size, bool icon, uint version, int width, int height, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        public static void IconWhiteMarksAreDrawn()
        {
            foreach (var size in new[] { 16, 32, 256 })
            {
                using (var image = AppIcon.Draw(size))
                {
                    var white = 0;
                    for (var x = 0; x < size; x++)
                        for (var y = 0; y < size; y++)
                            if (image.GetPixel(x, y).GetBrightness() > 200 / 255.0) white++;
                    Check.True(white > size, $"white marks {size}: {white}");
                }
            }
        }

        public static void IconGlyphsAreReal()
        {
            // 文字が無いフォントでは「A」と「あ」が同じ四角になる
            using (var family = AppIcon.IconFont())
            using (var a = new System.Drawing.Drawing2D.GraphicsPath())
            using (var kana = new System.Drawing.Drawing2D.GraphicsPath())
            {
                a.AddString("A", family, 0, 100, Point.Empty, StringFormat.GenericTypographic);
                kana.AddString("あ", family, 0, 100, Point.Empty, StringFormat.GenericTypographic);
                Check.True(a.GetBounds() != kana.GetBounds(), "different glyphs");
            }
        }
    }
}
