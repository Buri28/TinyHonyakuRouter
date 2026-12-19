// メイン画面とトレイ。もとの Python 版の GUI の Window と同じ構成・配置・文言。
// 翻訳 API（HttpApi）はこの画面の「起動」「停止」で始め・止める（Python 版の GUI と同じ）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Api;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Gui.Dialogs;
using TinyHonyakuRouter.Gui.Quick;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Gui
{
    /// <summary>API の依頼（MyBeatSaberStats・MapMemo など）で同じモデルが要るときの1つの問い。開いている間に届いた依頼は同じ答えを待つ。</summary>
    sealed class ApiPrompt
    {
        public string Key;
        public List<DownloadOffer> Offers;
        public string Source = "";  // 文の言語（ダイアログの文に使う。空なら言語名を出さない）
        public readonly ManualResetEvent Done = new ManualResetEvent(false);
        public string Outcome;
        public string Message = "";
        public int Joined;  // 開いているダイアログの答えを後から待つ依頼の数（試験で見る）
    }

    sealed partial class MainWindow : Form
    {
        // API の依頼が答えとダウンロードを待つ長さ（MyBeatSaberStats は 250 秒であきらめる）。
        public static int ApiPromptWait = 230;
        // 「キャンセル」（または止めた・失敗したダウンロード）の後、同じモデルの依頼はこの間もう聞かない。
        // ただし利用者が押した「再試行」の依頼（HttpApi.AskDownloadHeader）は聞き直す。
        public static int ApiDeclineSeconds = 600;
        public const string ApiDeclined = "Downloading a translation model was declined in TinyHonyakuRouter. " +
                                          "Download one from Models in TinyHonyakuRouter to translate this text";
        public const string ApiWaiting = "TinyHonyakuRouter is still waiting for the model download to be approved or to " +
                                         "finish. Retry after it has finished";
        // API のエラーは英語のまま（GUI の理由は進み具合のウィンドウに出る）。
        public const string ApiFailed = "The model download in TinyHonyakuRouter was stopped or failed (the reason is shown " +
                                        "in TinyHonyakuRouter). Retry later or download it from Models in TinyHonyakuRouter";
        // ダウンロードが成功した直前に 409 になった API の依頼は、もう一度訳す。
        public const int ApiRetryAfterDownload = 60;
        public const string ReleasePage = AppUpdate.Repository + "/releases";

        readonly int port;
        public HttpApi Server;
        public int Generation;
        JsonObject catalog = new JsonObject();
        public bool Busy;
        public string State = "stopped";
        internal JsonObject PendingRetry;  // ダウンロードの後にもう一度送る /translate
        bool enginesPending;  // 進んでいる依頼が終わったらエンジン一覧を更新する
        public readonly DownloadController Downloads;
        public readonly QuickTranslator Quick;
        public readonly Hotkey Hotkey;
        (string State, int Error, string Key) hotkeyState = ("off", 0, "");
        readonly Dictionary<string, ApiPrompt> apiPrompts = new Dictionary<string, ApiPrompt>();
        readonly Dictionary<string, (DateTime Ended, string Message)> apiDeclined = new Dictionary<string, (DateTime, string)>();
        readonly object apiLock = new object();
        public bool Quitting;
        public event Action QuitRequested;

        public readonly Label Status, HotkeyStatus, CacheLimit, CacheUsage, SourceLabel, OutputLabel, DictionaryLabel;
        public readonly TextBox Source, Output;
        public readonly Button Toggle, RefreshButton, ManageModels, SettingsButton, UpdateButton,
                               DictionaryNew, DictionaryEdit, DictionaryFolder, DictionaryRefresh, CacheList, CacheClear, Translate;
        public readonly ComboBox Engine, Model, Pair, DictionaryBox;
        public readonly Button BrowserSetupButton, Compare;
        internal Func<BrowserTranslation, string, bool> LaunchBrowserTranslation;
        internal Func<BrowserTranslation, bool> BrowserInstalled = browser => browser.SupportsApi();
        bool browserChosenForSetup, libreChosenForSetup;
        readonly Label[] fieldLabels;
        public readonly GroupBox CacheBox;
        public readonly CheckBox CacheEnabled;
        public readonly SuffixSpin CacheSize;
        public readonly Bar CacheBar;
        public readonly NotifyIcon Tray;
        public readonly ContextMenuStrip TrayMenu;
        Rectangle? trayWorkingArea;
        readonly ToolStripSeparator updateSeparator = new ToolStripSeparator { Visible = false };
        readonly ToolStripMenuItem updateAction, showAction, clipboardAction, registerStartup, unregisterStartup, uninstallAction, quitAction;
        readonly ToolTip tips = new ToolTip();
        // 使用量は別のスレッドで数える。変化（ほかのアプリの API の依頼も）は少しまとめ、続けて訳しても数えるのは1回にする。
        int cacheMeasureGeneration;
        object cacheLast;  // (bytes, entries)、"unknown"、最初の結果の前は null
        readonly System.Windows.Forms.Timer cacheTimer = new System.Windows.Forms.Timer { Interval = 200 };
        readonly Action cacheListener;
        readonly Action clientDownloadListener;
        readonly Dictionary<BrowserTranslation, Action> browserReadyListeners = new Dictionary<BrowserTranslation, Action>();
        bool loadingCombos;
        bool listing;  // エンジンの一覧を作り直している間（選択を保存しない）

        sealed class Item
        {
            public string Text;
            public object Data;
            public override string ToString() => Text;
        }

        public MainWindow(int port)
        {
            this.port = port;
            AutoScaleMode = AutoScaleMode.None;
            Text = "Tiny Honyaku Router";
            Icon = AppIcon.Icon;
            StartPosition = FormStartPosition.CenterScreen;
            Downloads = new DownloadController(this);
            Downloads.Ended += DownloadEnded;
            // MOD などが自分の画面で承認した取得（POST /download）が終わったら、エンジン一覧を更新する
            clientDownloadListener = () => Post(() =>
            {
                Downloads.SucceededAt = DateTime.UtcNow;
                DownloadEnded("ok", "");
            });
            ClientDownload.Succeeded += clientDownloadListener;
            LaunchBrowserTranslation = OpenBrowserWindow;
            foreach (var browser in BrowserTranslation.All)
            {
                Action listener = () => Post(() =>
                {
                    if (Quitting || Server == null) return;
                    // Reconnecting a saved worker must not replace the translation with catalog messages.
                    if (catalog.Get(browser.Engine) is List<object> entries &&
                        entries.OfType<JsonObject>().Any(entry => entry.Get("pairs") is List<object> pairs &&
                            pairs.Count == browser.Pairs().Count && browser.Pairs().All(p => pairs.OfType<List<object>>().Any(row => row.SequenceEqual(p)))))
                        return;
                    if (Busy) enginesPending = true;
                    else Request("/engines");
                });
                browserReadyListeners[browser] = listener;
                browser.ReadyChanged += listener;
            }
            var column = Ui.Column(new Padding(Ui.S(7)));
            Status = Ui.Add(column, Ui.Label());
            HotkeyStatus = Ui.Add(column, Ui.Wrapping());
            Toggle = Ui.Button("", (s, e) => ToggleServer());
            RefreshButton = Ui.Button("", (s, e) => Request("/engines"));
            ManageModels = Ui.Button("", (s, e) => ShowModelStorage());
            SettingsButton = Ui.Button("", (s, e) => ShowSettings());
            UpdateButton = Ui.Button("", (s, e) => UpdateClicked(false));
            Ui.Add(column, Ui.Row(Toggle, RefreshButton, ManageModels, null, SettingsButton, UpdateButton));
            var form = Ui.Form();
            Engine = Combo();
            Model = Combo();
            Pair = Combo();
            fieldLabels = new[] { Ui.Label(), Ui.Label(), Ui.Label() };
            BrowserSetupButton = Ui.Button("", (s, e) => OpenBrowserTranslation());
            Ui.FormRow(form, fieldLabels[0], Ui.Row(Ui.Grow(Engine), BrowserSetupButton));
            Ui.FormRow(form, fieldLabels[1], Model);
            Ui.FormRow(form, fieldLabels[2], Pair);
            // 選び直したら保存する。一覧の作り直し（取り直し・停止）で先頭に戻ったときは、保存した選択を消さない
            Engine.SelectedIndexChanged += (s, e) =>
            {
                if (loadingCombos) return;
                Models();
                if (listing) return;
                UpdateSetupButton();
                libreChosenForSetup = false;
                browserChosenForSetup = BrowserNeedsSetup;
                if (BrowserNeedsSetup && Server != null) OpenBrowserTranslation();
                else if (BrowserNeedsSetup) Output.Text = SetupInstruction();
                else if (BrowserTranslation.All.Any(b => Output.Text == SetupInstruction(b))) Output.Clear();
                SaveSelection();
            };
            Model.SelectedIndexChanged += (s, e) => { if (!loadingCombos) { Pairs(); if (!listing) SaveSelection(); } };
            DictionaryLabel = Ui.Label();
            DictionaryBox = Combo();
            DictionaryBox.SelectedIndexChanged += (s, e) => { if (!loadingCombos) { SaveDictionary(); UpdateDictionaryButtons(); } };
            DictionaryNew = Ui.Button("", (s, e) => EditDictionary(null));
            DictionaryEdit = Ui.Button("", (s, e) => EditDictionary((DictionaryBox.SelectedItem as Item)?.Data as string));
            DictionaryFolder = Ui.Button("", (s, e) => OpenDictionaryFolder());
            DictionaryRefresh = Ui.Button("", (s, e) => RefreshDictionaries());
            var dictionaryRow = Ui.Row(Ui.Grow(DictionaryBox), DictionaryNew, DictionaryEdit, DictionaryFolder, DictionaryRefresh);
            Ui.FormRow(form, DictionaryLabel, dictionaryRow);
            Ui.Add(column, form);
            CacheBox = new FitGroup();
            var cacheColumn = Ui.Column(new Padding(0));
            var settings = Settings.LoadCache();
            CacheEnabled = new CheckBox { AutoSize = true, Checked = settings.Enabled, UseMnemonic = false };
            CacheEnabled.CheckedChanged += (s, e) => SaveCache();
            CacheLimit = Ui.Label();
            CacheSize = new SuffixSpin { Suffix = " MB", Minimum = 1, Maximum = Settings.CacheMaxMb, Width = Ui.S(100) };
            CacheSize.Value = Math.Max(1, Math.Min(Settings.CacheMaxMb, settings.MaxMb));
            CacheSize.ValueChanged += (s, e) => SaveCache();
            CacheList = Ui.Button("", (s, e) => BrowseCache());
            CacheClear = Ui.Button("", (s, e) => ClearCache());
            Ui.Add(cacheColumn, Ui.Row(CacheEnabled, CacheLimit, CacheSize, null, CacheList, CacheClear));
            // バーは 使用量 / 上限 を 0.1 % 刻みで
            CacheBar = new Bar { Maximum = 1000, Height = Ui.S(12) };
            CacheUsage = Ui.Label();
            var usageRow = Ui.Row(Ui.Grow(CacheBar), CacheUsage);
            CacheBar.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Ui.Add(cacheColumn, usageRow);
            cacheColumn.Dock = DockStyle.Fill;
            CacheBox.Controls.Add(cacheColumn);
            Ui.Add(column, CacheBox);
            browserTimer.Tick += (s, e) => ReapClosedWindows();
            cacheTimer.Tick += (s, e) => MeasureCache();
            // 待っている間は始め直さない：訳し続けていても 0.2 秒ごとに更新する
            cacheListener = () => Post(() => { if (!cacheTimer.Enabled) cacheTimer.Start(); });
            TranslationCache.Changed += cacheListener;
            Source = Ui.TextArea();
            Output = Ui.TextArea(readOnly: true);
            SourceLabel = Ui.Add(column, Ui.Label());
            Ui.Add(column, Source, 50);
            Translate = Ui.Button("", (s, e) => Submit());
            Compare = Ui.Button("", (s, e) =>
            {
                using (var dialog = new ComparisonDialog(Source.Text, (Pair.SelectedItem as Item)?.Data as string[], runOnShow: true))
                    dialog.ShowDialog(this);
            });
            Ui.Add(column, Ui.Row(Ui.Grow(Translate), Compare));
            OutputLabel = Ui.Add(column, Ui.Label());
            Ui.Add(column, Output, 50);
            SourceLabel.Tag = OutputLabel.Tag = Status.Tag = "heading";
            // メイン画面だけ行間を詰め、入力欄とボタンの高さは保つ。
            foreach (var panel in new[] { column, form, cacheColumn })
                foreach (Control control in panel.Controls)
                    if (control.Margin.Top > 0)
                        control.Margin = new Padding(0, Ui.S(4), control.Margin.Right, 0);
            foreach (var button in new[] { Toggle, ManageModels, SettingsButton, DictionaryNew, DictionaryEdit, CacheClear })
                button.MinimumSize = Ui.S(60, 23);
            Controls.Add(column);
            ClientSize = Ui.S(550, 510);
            MinimumSize = new Size(Width - ClientSize.Width + column.GetPreferredSize(Size.Empty).Width, 0);
            Theme.Apply(this);
            Output.BackColor = Theme.Field;  // 読み取り専用でも、Qt と同じく入力欄の色
            // API の 409 の後にダウンロードを聞く。TINYHONYAKUROUTER_API_DOWNLOAD_PROMPT=0 は試験だけ（GUI の無い Python 版の待ち受けと比べる契約試験）
            if (AppEnv.Get("API_DOWNLOAD_PROMPT") != "0") HttpApi.DownloadPrompt = ApiDownloadPrompt;
            TrayMenu = new ContextMenuStrip();
            Quick = new QuickTranslator(this) { OfferHandler = (offers, reason, retry) => OfferDownload(offers, reason, retry), Preferred = SelectedEngine };
            updateAction = new ToolStripMenuItem("", null, (s, e) => UpdateClicked(true)) { Visible = false, Font = new Font(Theme.Font, FontStyle.Bold) };
            showAction = new ToolStripMenuItem("", null, (s, e) => Restore());
            clipboardAction = new ToolStripMenuItem("", null, (s, e) => Quick.FromClipboard());
            registerStartup = new ToolStripMenuItem("", null, (s, e) => ChangeStartup(true));
            unregisterStartup = new ToolStripMenuItem("", null, (s, e) => ChangeStartup(false));
            uninstallAction = new ToolStripMenuItem("", null, (s, e) => UninstallApp());
            quitAction = new ToolStripMenuItem("", null, (s, e) => QuitApp());
            TrayMenu.Items.AddRange(new ToolStripItem[] { updateAction, updateSeparator, showAction, clipboardAction, new ToolStripSeparator(), registerStartup, unregisterStartup,
                                                      new ToolStripSeparator(), uninstallAction, quitAction });
            TrayMenu.Opening += (s, e) => RefreshStartupActions();
            TrayMenu.Opened += (s, e) => trayWorkingArea = Screen.FromRectangle(TrayMenu.Bounds).WorkingArea;
            // Qt の QMenu と同じく、左の画像の欄を出さず、行を高くする
            TrayMenu.ShowImageMargin = false;
            foreach (ToolStripItem item in TrayMenu.Items)
                if (item is ToolStripMenuItem) item.Padding = new Padding(0, Ui.S(2), 0, Ui.S(2));
            Theme.Apply(TrayMenu);
            Tray = new NotifyIcon { Icon = AppIcon.Sized(SystemInformation.SmallIconSize.Width), ContextMenuStrip = TrayMenu, Text = "Tiny Honyaku Router" };
            Tray.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) Restore(); };
            Tray.Visible = true;
            CreateHandle();  // 隠したまま（--startup）でもホットキーを受ける
            Hotkey = new Hotkey(() => Handle);
            Retranslate();
            ApplyHotkey();
            if (!StartOnCreate) return;
            Start();
            StartUpdateChecks();
        }

        /// <summary>試験で差し替える：作るときに待ち受けを始めるか（Python 版の試験は Window.start を差し替える）と、トレイの通知。</summary>
        public static bool StartOnCreate = true;
        /// <summary>試験で差し替える：自分の待ち受けへの依頼（Python 版の試験の window.request）。</summary>
        internal Action<string, JsonObject> SendRequest;
        public static Action<NotifyIcon, string, string> Notify = (tray, title, text) => tray.ShowBalloonTip(8000, title, text, ToolTipIcon.Warning);

        static ComboBox Combo() => new FitCombo { DropDownStyle = ComboBoxStyle.DropDownList, IntegralHeight = false, MaxDropDownItems = 20 };

        /// <summary>決まった文字を今の表示言語で出す（表示言語を変えた後も呼ぶ）。</summary>
        public void Retranslate()
        {
            RefreshButton.Text = I18n.Tr("button.refresh_engines");
            ManageModels.Text = I18n.Tr("button.models");
            UpdateSetupButton();
            SettingsButton.Text = I18n.Tr("button.settings");
            var keys = new[] { "label.engine", "label.model", "label.pair" };
            for (var i = 0; i < 3; i++) fieldLabels[i].Text = I18n.Tr(keys[i]);
            DictionaryLabel.Text = I18n.Tr("dictionary.label");
            DictionaryNew.Text = I18n.Tr("dictionary.new");
            DictionaryEdit.Text = I18n.Tr("dictionary.edit");
            DictionaryFolder.Text = I18n.Tr("dictionary.folder");
            tips.SetToolTip(DictionaryFolder, Path.GetFullPath(AppEnv.DictionaryDir));
            DictionaryRefresh.Text = I18n.Tr("dictionary.refresh");
            RefreshDictionaries();
            CacheBox.Text = I18n.Tr("cache.group");
            CacheEnabled.Text = I18n.Tr("cache.enabled");
            CacheLimit.Text = I18n.Tr("cache.limit");
            CacheList.Text = I18n.Tr("cache.list");
            CacheClear.Text = I18n.Tr("cache.clear");
            tips.SetToolTip(CacheClear, I18n.Tr("tip.cache_clear"));
            tips.SetToolTip(CacheBar, I18n.Tr("tip.cache_bar"));
            tips.SetToolTip(CacheUsage, I18n.Tr("tip.cache_bar"));
            SourceLabel.Text = I18n.Tr("label.source");
            Translate.Text = I18n.Tr("button.translate");
            Compare.Text = I18n.Tr("button.compare");
            OutputLabel.Text = I18n.Tr("label.output");
            showAction.Text = I18n.Tr("tray.show");
            clipboardAction.Text = I18n.Tr("tray.translate_clipboard");
            registerStartup.Text = I18n.Tr("tray.startup_register");
            unregisterStartup.Text = I18n.Tr("tray.startup_unregister");
            RefreshStartupActions();
            uninstallAction.Text = I18n.Tr("tray.uninstall");
            quitAction.Text = I18n.Tr("tray.quit");
            Quick.Retranslate();
            ShowHotkeyState();
            ShowStatus();
            ShowUpdateState();
            ShowCacheUsage();
            ControlsState();
            if (cacheLast == null && cacheMeasureGeneration == 0) MeasureCache();
        }

        public static string Version
        {
            get
            {
                var version = typeof(MainWindow).Assembly.GetName().Version;
                return version == null ? "?" : $"{version.Major}.{version.Minor}.{version.Build}";
            }
        }

        /// <summary>試験で差し替える（ブラウザ・エクスプローラーを開かない）。</summary>
        public static Func<string, bool> OpenUrl = url =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                return true;
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception || error is FileNotFoundException || error is InvalidOperationException)
            {
                Log.Write("cannot open " + url.Split('?')[0] + ": " + error.Message);
                return false;
            }
        };

        /// <summary>今選んでいるブラウザー翻訳のエンジン（無ければ null）。</summary>
        BrowserTranslation SelectedBrowser => BrowserTranslation.For(Engine.SelectedItem);

        /// <summary>「〇〇を開く」で開くブラウザー：選んでいるブラウザー、無ければ導入済みのもの（Chrome、Edge の順）。</summary>
        BrowserTranslation SetupBrowser => SelectedBrowser ?? BrowserTranslation.All.FirstOrDefault(BrowserInstalled) ?? BrowserTranslation.Chrome;

        void UpdateSetupEnabled() => BrowserSetupButton.Enabled = !Busy && SelectedBrowser != null;

        void UpdateSetupButton()
        {
            var browser = SetupBrowser;
            UpdateSetupEnabled();
            BrowserSetupButton.Text = I18n.Tr("button.browser_setup", ("name", browser.Name));
            tips.SetToolTip(BrowserSetupButton, I18n.Tr("browser.setup_help", ("name", browser.Name)));
        }

        string SetupInstruction(BrowserTranslation browser = null)
        {
            browser = browser ?? SetupBrowser;
            // 準備用のウィンドウを開いている間は、そのウィンドウでの手順を出す。
            lock (browserProcessLock)
                if (setupWindows.Any(window => window.Browser == browser && window.Running))
                    return I18n.Tr("browser.setup_help", ("name", browser.Name)).Replace("\n", "\r\n");
            return I18n.Tr("browser.select_setup", ("name", browser.Name), ("product", browser.Product)).Replace("\n", "\r\n");
        }

        // 準備用のウィンドウ（利用者が方向を選んで取得する）と、取得済みの方向を訳す裏のプロセス。どちらも専用プロファイル。
        readonly object browserProcessLock = new object();
        readonly Dictionary<BrowserTranslation, BrowserProcess> browserBackground = new Dictionary<BrowserTranslation, BrowserProcess>();
        readonly System.Windows.Forms.Timer browserTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly List<BrowserProcess> setupWindows = new List<BrowserProcess>();
        bool browsersStopping;  // 待ち受けを止めている間は裏のブラウザーを起動しない
        static string BrowserPageUrl(BrowserTranslation browser, int port) => $"http://127.0.0.1:{port}{browser.Page}";

        bool OpenBrowserWindow(BrowserTranslation browser, string url)
        {
            try
            {
                var visible = setupWindows.FirstOrDefault(w => w.Browser == browser && w.Running);
                if (visible != null) return visible.OpenTranslation(url);
                var process = BrowserProcess.Start(browser, url, false);
                if (process == null) return false;
                lock (browserProcessLock)
                {
                    setupWindows.RemoveAll(window => { if (window.Running) return false; window.Dispose(); return true; });
                    setupWindows.Add(process);
                    browserTimer.Start();
                }
                return true;
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception || error is IOException
                                           || error is UnauthorizedAccessException || error is InvalidOperationException)
            {
                Log.Write($"cannot open {browser.Name} translation: " + error.Message);
                return false;
            }
        }

        bool StartBrowserBackground(BrowserTranslation browser, int port)
        {
            lock (browserProcessLock)
            {
                var server = Server;
                if (browsersStopping || server == null || server.Port != port) return false;
                // 準備用のウィンドウが同じプロファイルを使っている間は起動しない（2つ目は既存のブラウザーにタブとして渡ってしまう）。
                if (setupWindows.Any(window => window.Browser == browser && window.Running))
                {
                    // 管理画面がプロファイルを保持中なら、同じブラウザーに翻訳ページを渡す。
                    return !HttpApi.ClientTranslation && !browser.Connected && setupWindows.Any(window => window.Browser == browser && window.ModelManager && window.Running)
                        && OpenBrowserWindow(browser, BrowserPageUrl(browser, port));
                }
                if (browserBackground.TryGetValue(browser, out var running) && running.Running)
                {
                    // 動いているのにページがつながっていない（ページが落ちた・閉じた）なら起動し直す。起動直後は待つ。
                    if (browser.Connected || DateTime.Now - running.StartTime < TimeSpan.FromSeconds(20)) return true;
                    Log.Write($"{browser.Name} background browser stopped polling; restarting it");
                    running.Close(0);
                }
                running?.Dispose();
                browserBackground.Remove(browser);
                try
                {
                    var process = BrowserProcess.Start(browser, BrowserPageUrl(browser, port), true);
                    if (process == null) return false;
                    browserBackground[browser] = process;
                    return true;
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception || error is IOException
                                               || error is UnauthorizedAccessException || error is InvalidOperationException)
                {
                    Log.Write($"cannot start {browser.Name} translation in the background: " + error.Message);
                    return false;
                }
            }
        }

        /// <summary>裏で動かしているブラウザーを止める。ページに閉じるよう伝え、閉じなければプロセスごと終了させる。</summary>
        void StopBrowserBackground(BrowserTranslation browser)
        {
            lock (browserProcessLock)
            {
                if (!browserBackground.TryGetValue(browser, out var process)) return;
                try
                {
                    browser.ClosingBackground = true;
                    process.Close(2500);
                }
                finally
                {
                    browser.ClosingBackground = false;
                    process.Dispose();
                    browserBackground.Remove(browser);
                    browser.Disconnect();
                }
            }
        }

        /// <summary>このアプリが開いた専用プロファイルのブラウザーを全部止める（待ち受けを止めるとき・終了するとき）。</summary>
        void StopBrowsers()
        {
            foreach (var browser in BrowserTranslation.All) StopBrowserBackground(browser);
            lock (browserProcessLock)
            {
                foreach (var window in setupWindows)
                {
                    if (window.Running) window.Close(3000);
                    window.Dispose();
                }
                setupWindows.Clear();
                browserTimer.Stop();
            }
        }

        // --no-startup-window では最後のウィンドウを閉じた後も本体が残ることがある。
        void ReapClosedWindows()
        {
            if (!Monitor.TryEnter(browserProcessLock)) return;
            try
            {
                setupWindows.RemoveAll(window =>
                {
                    if (window.Running)
                    {
                        if (!window.WindowsClosed || !Monitor.TryEnter(window.Browser)) return false;
                        try { window.Close(1500); }
                        finally { Monitor.Exit(window.Browser); }
                    }
                    window.Dispose();
                    return true;
                });
                if (setupWindows.Count == 0) browserTimer.Stop();
            }
            finally { Monitor.Exit(browserProcessLock); }
        }

        // Both download workers run off the UI thread. Only report success once the
        // requested direction is ready and the retry will use this browser.
        void SelectExternal(string engine)
        {
            listing = true;
            try {
                if (!Engine.Items.Contains(engine)) Engine.Items.Add(engine);
                Engine.SelectedItem = engine;
            }
            finally { listing = false; }
            Engines.Selection = (engine, "default");
            UpdateSetupButton();
            browserChosenForSetup = BrowserTranslation.For(engine) != null;
            libreChosenForSetup = engine == LibreTranslation.Engine;
        }

        void SetupUi(Action CheckSetup, Action action)
        {
            var task = new System.Threading.Tasks.TaskCompletionSource<bool>();
            if (!Post(() => {
                try { CheckSetup(); action(); task.SetResult(true); }
                catch (Exception ex) { task.SetException(ex); }
            })) throw new DownloadCancelled();
            while (!task.Task.IsCompleted) { CheckSetup(); Thread.Sleep(50); }
            task.Task.GetAwaiter().GetResult();
        }

        string PrepareLibre(string from, string to, DownloadCancel cancel)
        {
            var pair = from + "-" + to;
            bool Ready() => LibreTranslation.Pairs().Any(p => p[0] == from && p[1] == to);
            void Check()
            {
                if (cancel.IsSet || Quitting || Server == null) throw new DownloadCancelled();
            }
            if (!Ready())
            {
                if (!LibreRuntime.Managed) throw new DownloadError(LibreRuntime.T(
                    $"接続先の LibreTranslate に {pair} を追加して再試行してください。",
                    $"Add {pair} to the LibreTranslate server and retry."));
                var closed = new System.Threading.Tasks.TaskCompletionSource<bool>();
                SetupUi(Check, () => {
                    var dialog = new LibreDialog(pair) { TopMost = true };
                    var timer = new System.Windows.Forms.Timer { Interval = 250 };
                    timer.Tick += (s, e) => { if (cancel.IsSet || Quitting || Server == null) dialog.Close(); };
                    dialog.Disposed += (s, e) => { timer.Dispose(); closed.TrySetResult(true); };
                    try { dialog.Show(); timer.Start(); }
                    catch { dialog.Dispose(); throw; }
                });
                while (!closed.Task.Wait(100)) Check();
                Check();
                if (!LibreRuntime.Managed || !Ready()) throw new DownloadCancelled();
            }
            SetupUi(Check, () => SelectExternal(LibreTranslation.Engine));
            return "LibreTranslate " + pair + LibreRuntime.T(" 準備完了", " ready");
        }

        internal void AcquireBrowser(BrowserTranslation browser, string from, string to,
            Action<long, long?> progress, DownloadCancel cancel)
        {
            lock (browser)
            {
                if (browser.Pairs().Any(p => p[0] == from && p[1] == to))
                {
                    browser.RememberReady(from, to);
                    return;
                }
                var failure = new DownloadError(browser.Name + " cannot download in the background. Choose another engine.");
                var deadline = DateTime.UtcNow.AddSeconds(30);
                void Check()
                {
                    cancel.Check();
                    if (Quitting || Server == null || DateTime.UtcNow > deadline) throw failure;
                }
                Check();
                browser.Acquiring = true;
                browser.Acquisition = null;
                browser.IdleAfterCancel = false;
                var active = Guid.NewGuid().ToString("N");
                var success = false;
                try
                {
                    BrowserProcess process;
                    var port = Server.Port;
                    lock (browserProcessLock)
                    {
                        if (setupWindows.Any(w => w.Browser == browser && w.Running) ||
                            !StartBrowserBackground(browser, port) || !browserBackground.TryGetValue(browser, out process))
                            throw failure;
                    }
                    while (!browser.Connected) { Check(); Thread.Sleep(100); }
                    if (browser.Unavailable(from + "-" + to)) throw failure;
                    deadline = DateTime.UtcNow.AddSeconds(10);
                    var task = process.Acquire(BrowserPageUrl(browser, port), from, to, active);
                    while (!task.IsCompleted) { Check(); Thread.Sleep(100); }
                    task.GetAwaiter().GetResult();
                    deadline = DateTime.UtcNow.AddSeconds(195);
                    while (true)
                    {
                        Check();
                        if (!browser.Connected) throw failure;
                        var status = browser.Acquisition;
                        if (!Equals(status?.Get("token"), active)) { Thread.Sleep(150); continue; }
                        var state = status.Get("state") as string;
                        if (state == "NotSupportedError")
                            throw new DownloadError(browser.Name + " could not create a translator for this pair. Choose another engine.");
                        if (state == "ready" && browser.Pairs().Any(p => p[0] == from && p[1] == to)) break;
                        if (state != null && state != "starting" && state != "ready")
                            throw new DownloadError(browser.Name + " download failed (" + state + "). Choose another engine.");
                        if (int.TryParse(status?.Get("percent")?.ToString(), out var percent) && percent > 0 && percent < 100)
                            progress(percent, 100);
                        Thread.Sleep(150);
                    }
                    cancel.Check();
                    browser.RememberReady(from, to);
                    success = true;
                }
                finally
                {
                    // Give Translator.create a chance to abort before closing its process.
                    // Restarting Chrome mid-transfer can stall the next request.
                    if (cancel.IsSet && browser.Connected)
                    {
                        browser.AbortToken = active;
                        var until = DateTime.UtcNow.AddSeconds(3);
                        while (DateTime.UtcNow < until && browser.Connected)
                        {
                            var result = browser.Acquisition;
                            if (Equals(result?.Get("token"), active) && Equals(result.Get("state"), "Aborted"))
                            {
                                browser.IdleUntil = DateTime.UtcNow.AddSeconds(45);
                                browser.IdleAfterCancel = true;
                                break;
                            }
                            Thread.Sleep(100);
                        }
                        browser.AbortToken = null;
                    }
                    browser.Acquiring = false;
                    if (!success && !browser.IdleAfterCancel) StopBrowserBackground(browser);
                }
            }
        }

        string PrepareBrowser(BrowserTranslation browser, string from, string to, DownloadCancel cancel)
        {
            var pair = from + "-" + to;
            var ja = I18n.Current == "ja";
            var error = new DownloadError(browser.Name + (ja ? " で翻訳を準備できませんでした。" : " translation setup failed."));
            var deadline = DateTime.UtcNow.AddMinutes(3);
            void CheckSetup()
            {
                if (cancel.IsSet || Quitting || Server == null) throw new DownloadCancelled();
                if (DateTime.UtcNow >= deadline || browser.Unavailable(pair)) throw error;
            }
            void OnUi(Action action) => SetupUi(CheckSetup, action);
            CheckSetup();
            if (!browser.EnsureReady(from, to))
            {
                try
                {
                    BrowserProcess setup = null;
                    OnUi(() => {
                        browser.RequestedPair = pair;
                        // A second tab would be refused while the first one owns the worker.
                        lock (browserProcessLock)
                        {
                            if ((!browser.Connected || browserBackground.ContainsKey(browser)) && !LaunchSetup(browser))
                                throw error;
                            setup = setupWindows.FirstOrDefault(w => w.Browser == browser && w.Running);
                        }
                    });
                    while (!browser.Pairs().Any(p => p[0] == from && p[1] == to))
                    {
                        CheckSetup();
                        if (browser.RequestedPair == null && !browser.Connected) throw new DownloadCancelled();
                        if (setup != null)
                            lock (browserProcessLock)
                                if (!setupWindows.Contains(setup)) throw new DownloadCancelled();
                        Thread.Sleep(150);
                    }
                }
                finally { browser.RequestedPair = null; }
            }
            OnUi(() => SelectExternal(browser.Engine));
            return browser.Name + " " + from + " → " + to + (ja ? " 準備完了" : " ready");
        }

        void OpenBrowserTranslation()
        {
            if (Server == null) Start();
            if (Server == null) return; // Start() already displays the reason.
            var browser = SetupBrowser;
            if (BrowserNeedsSetup) browserChosenForSetup = true;
            LaunchSetup(browser);
        }

        bool LaunchSetup(BrowserTranslation browser)
        {
            var previous = browser.DesktopEnabled;
            browser.DesktopEnabled = true;
            var url = BrowserPageUrl(browser, Server.Port);
            bool launched;
            // 裏のブラウザーを止めてから準備用のウィンドウを開くまで、ほかの依頼が裏のブラウザーを起動し直さないようにする。
            lock (browserProcessLock)
            {
                StopBrowserBackground(browser);
                launched = LaunchBrowserTranslation(browser, url);
            }
            if (launched)
                Output.Text = I18n.Tr("browser.setup_help", ("name", browser.Name)).Replace("\n", "\r\n");
            else
            {
                browser.DesktopEnabled = previous;
                Output.Text = I18n.Tr(BrowserInstalled(browser) ? "browser.open_failed" : "browser.not_installed",
                    ("name", browser.Name), ("product", browser.Product)).Replace("\n", "\r\n");
            }
            return launched;
        }

        /// <summary>フォルダーをエクスプローラーで開く（QDesktopServices.openUrl と同じ）。</summary>
        public static bool OpenFolder(string folder) => Directory.Exists(folder) && OpenUrl(folder);

        public void ShowSettings()
        {
            var current = Hotkeys.Load();
            using (var dialog = new SettingsDialog(Settings.LoadUiLanguage(), current))
            {
                // 開いている間は放す（今のホットキーをキーの欄に打てるように）
                Hotkey.Unregister();
                var hotkey = current;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    var choice = dialog.Choice;
                    try { Settings.SaveUiLanguage(choice); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                    {
                        Output.Text = I18n.Tr("settings.save_failed", ("error", error.Message));
                    }
                    // 保存に失敗しても、すぐに使う（そのときはこの起動の間だけ）
                    I18n.SetLanguage(I18n.Resolve(choice));
                    // 画面の色はダイアログで選んだときに反映済み。ここでは保存だけする
                    try { Settings.SaveTheme(dialog.ThemeModeChoice, dialog.AccentChoice); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                    {
                        Output.Text = I18n.Tr("settings.theme_save_failed", ("error", error.Message));
                    }
                    hotkey = dialog.Hotkey;
                    if (Hotkeys.Parse(hotkey.Key) == null) hotkey.Key = current.Key;  // 空の欄でオフにした：前のキーを残す
                    try { Hotkeys.Save(hotkey.Enabled, hotkey.Key); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
                    {
                        Output.Text = I18n.Tr("settings.hotkey_save_failed", ("error", error.Message));
                    }
                }
                ApplyHotkey(hotkey);
                Retranslate();
            }
        }

        /// <summary>ホットキーを登録する。失敗は画面とトレイに出し、アプリは動き続ける。</summary>
        public void ApplyHotkey((bool Enabled, string Key)? settings = null)
        {
            var value = settings ?? Hotkeys.Load();
            var (state, error) = Hotkey.Apply(value.Enabled, value.Key);
            hotkeyState = (state, error, value.Key);
            ShowHotkeyState();
            if (state == "failed" || state == "invalid")
                Notify(Tray, I18n.Tr("hotkey.notify_title"), tips.GetToolTip(HotkeyStatus));
        }

        void ShowHotkeyState()
        {
            var (state, error, key) = hotkeyState;
            var name = string.IsNullOrEmpty(key) ? "" : Hotkeys.Display(key);
            // state は ok・off・failed・invalid。失敗の行は短くし、理由と直し方はトレイの通知とツールチップに出す
            var bad = state == "failed" || state == "invalid";
            HotkeyStatus.Text = I18n.Tr("hotkey.status_" + state, ("hotkey", name), ("code", error));
            tips.SetToolTip(HotkeyStatus, bad ? I18n.Tr("hotkey.help_" + state, ("hotkey", name), ("code", error)) : "");
            HotkeyStatus.Tag = bad ? "error" : null;
            HotkeyStatus.ForeColor = bad ? Theme.Error : Theme.Text;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Hotkeys.WmHotkey && (long)m.WParam == Hotkeys.HotkeyId)
            {
                Quick.FromSelection();
                return;
            }
            base.WndProc(ref m);
        }

        // ---- 辞書

        public void RefreshDictionaries()
        {
            var active = Settings.LoadDictionaryName();
            var names = new HashSet<string>();
            try
            {
                foreach (var path in Directory.GetFiles(AppEnv.DictionaryDir))
                {
                    var name = Path.GetFileName(path);
                    if (Dictionary.IsName(name)) names.Add(name);
                }
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Output.Text = I18n.Tr("dictionary.folder_failed", ("error", error.Message));
            }
            loadingCombos = true;
            try
            {
                DictionaryBox.Items.Clear();
                DictionaryBox.Items.Add(new Item { Text = I18n.Tr("dictionary.none"), Data = null });
                foreach (var name in names.OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal))
                    DictionaryBox.Items.Add(new Item { Text = name, Data = name });
                if (!string.IsNullOrEmpty(active) && !names.Contains(active))
                    DictionaryBox.Items.Add(new Item { Text = I18n.Tr("dictionary.missing", ("name", active)), Data = active });
                var index = 0;
                for (var i = 0; i < DictionaryBox.Items.Count; i++)
                    if (Equals(((Item)DictionaryBox.Items[i]).Data, active)) index = i;
                DictionaryBox.SelectedIndex = index;
            }
            finally { loadingCombos = false; }
            UpdateDictionaryButtons();
        }

        void UpdateDictionaryButtons() => DictionaryEdit.Enabled = (DictionaryBox.SelectedItem as Item)?.Data != null;

        void EditDictionary(string name)
        {
            DictionaryEditor editor;
            try { editor = new DictionaryEditor(name); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException
                                          || error is DecoderFallbackException)
            {
                Output.Text = error.Message;
                return;
            }
            using (editor)
            {
                if (editor.ShowDialog(this) != DialogResult.OK) return;
                RefreshDictionaries();
                for (var i = 0; i < DictionaryBox.Items.Count; i++)
                    if (Equals(((Item)DictionaryBox.Items[i]).Data, editor.SavedName)) DictionaryBox.SelectedIndex = i;
            }
        }

        void SaveDictionary()
        {
            try { Settings.Update("dictionary", (DictionaryBox.SelectedItem as Item)?.Data); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                RefreshDictionaries();
                Output.Text = I18n.Tr("dictionary.save_failed", ("error", error.Message));
            }
        }

        void OpenDictionaryFolder()
        {
            var folder = Path.GetFullPath(AppEnv.DictionaryDir);
            try
            {
                Directory.CreateDirectory(folder);
                if (!OpenFolder(folder)) throw new IOException(folder);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Output.Text = I18n.Tr("dictionary.folder_failed", ("error", error.Message));
            }
        }

        // ---- トレイ

        /// <summary>トレイから開くウィンドウ：トレイのある画面の右下に、手前に出す。</summary>
        void PlaceAtTray(Form dialog)
        {
            var area = trayWorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.TopMost = true;
            dialog.Load += (s, e) =>
            {
                dialog.PerformLayout();
                var margin = Ui.S(12);
                dialog.Location = new Point(Math.Max(area.Left, area.Right - dialog.Width - margin),
                                            Math.Max(area.Top, area.Bottom - dialog.Height - margin));
            };
        }

        void UninstallApp()
        {
            var owner = Visible ? this : null;
            var title = I18n.Tr("tray.uninstall");
            var removeModels = new CheckBox { Text = I18n.Tr("uninstall.models"), AutoSize = true };
            uninstallAction.Enabled = false;
            try
            {
                using (var dialog = new MessageDialog(owner, title, I18n.Tr("uninstall.confirm"), null,
                    MessageBoxIcon.Warning, new[] { title, I18n.Tr("settings.cancel") }, 1, 1, removeModels))
                {
                    PlaceAtTray(dialog);
                    dialog.ShowDialog(owner);
                    if (dialog.Clicked != 0) return;
                    WindowsUninstall.Start(Application.ExecutablePath, removeModels.Checked);
                }
                QuitApp();
            }
            catch (Exception error)
            {
                Log.Write("uninstall: " + error);
                using (var dialog = new MessageDialog(owner, title, I18n.Tr("uninstall.failed", ("error", error.Message)),
                    null, MessageBoxIcon.Error, new[] { I18n.Tr("dialog.close") }, 0, 0))
                {
                    PlaceAtTray(dialog);
                    dialog.ShowDialog(owner);
                }
            }
            finally { uninstallAction.Enabled = true; }
        }

        void RefreshStartupActions() => unregisterStartup.Enabled = WindowsStartup.Registered();

        void ChangeStartup(bool enabled)
        {
            try
            {
                if (enabled) WindowsStartup.Register(Application.ExecutablePath);
                else WindowsStartup.Unregister();
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                var action = enabled ? registerStartup : unregisterStartup;
                var box = new MessageDialog(Visible ? this : null, I18n.Tr("tray.startup_error_title"),
                    I18n.Tr("tray.startup_error", ("operation", action.Text), ("error", error.Message)), null,
                    MessageBoxIcon.Warning, new[] { I18n.Tr("dialog.close") }, 0, 0);
                box.FormClosed += (s, e) => BeginInvoke(new Action(box.Dispose));
                box.Show(Visible ? this : null);
            }
            finally { RefreshStartupActions(); }
        }

        /// <summary>トレイの「終了」。クイック翻訳のウィンドウを先に閉じ、メニューが終わってから終える。</summary>
        public void QuitApp()
        {
            Quick.Popup?.Close();
            BeginInvoke(new Action(() => QuitRequested?.Invoke()));
        }

        public void Restore()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            BringToFront();
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // × はトレイに隠す（終えるのはトレイの「終了」）
            if (!Quitting)
            {
                e.Cancel = true;
                Hide();
                // 外からの WM_CLOSE（taskkill など）も Python 版と同じく隠すだけ（画面だけを破棄すると、待ち受けとパイプが
                // 残ったまま終われないプロセスになる）。Windows の終了は、トレイの「終了」と同じ手順で終える。
                if (e.CloseReason == CloseReason.WindowsShutDown) QuitRequested?.Invoke();
                return;
            }
            base.OnFormClosing(e);
        }

        /// <summary>アプリの終了：待ち受け・ホットキー・ダウンロードを止める。</summary>
        public void Shutdown()
        {
            Quitting = true;
            Downloads.Shutdown();
            StopUpdate();
            ClientDownload.Succeeded -= clientDownloadListener;
            ClientDownload.Shutdown();
            TranslationCache.Changed -= cacheListener;
            if (HttpApi.DownloadPrompt == (Func<JsonObject, string, bool, object>)ApiDownloadPrompt) HttpApi.DownloadPrompt = null;
            StopServer();
            Hotkey.Unregister();
            lock (apiLock)
            {
                foreach (var prompt in apiPrompts.Values) prompt.Done.Set();  // 待っている依頼を返す
            }
            Tray.Visible = false;
        }

        // ---- 画面の状態

        /// <summary>1行目（状態と接続先。ポート番号は出さない。待ち受けは port のまま）と、トレイの状態。</summary>
        void ShowStatus()
        {
            var state = I18n.Tr("status." + State);
            Status.Text = I18n.Tr("status.line", ("state", state));
            var text = "Tiny Honyaku Router · " + state
                       + (newVersion == null ? "" : " · " + I18n.Tr("update.tray_tip", ("version", newVersion.Version)));
            Tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;  // NotifyIcon は 63 文字まで
        }

        bool BrowserNeedsSetup => SelectedBrowser != null && Model.Items.Count == 0;

        public void ControlsState()
        {
            var running = Server != null;
            Toggle.Text = running ? I18n.Tr("button.stop") : I18n.Tr("button.start");
            RefreshButton.Enabled = running && !Busy;
            UpdateSetupEnabled();
            ManageModels.Enabled = !Busy;
            CacheList.Enabled = !Busy;
            // 使えるエンジンが無くても押せる：依頼が 409 になり、ダウンロードを勧める
            Translate.Enabled = running && !Busy && !BrowserNeedsSetup;
            foreach (var field in new[] { Engine, Model, Pair }) field.Enabled = running && !Busy && field.Items.Count > 0;
        }

        internal string OpenModelManager(BrowserTranslation browser)
        {
            if (!BrowserInstalled(browser)) return browser.Product + " が見つかりません。インストールしてください。";
            // EnsureReady から応答までの間は専用プロファイルを切り替えない。
            if (!Monitor.TryEnter(browser)) return "翻訳中です。翻訳が完了してから再度押してください。";
            try
            {
                lock (browserProcessLock)
                {
                    StopBrowserBackground(browser);
                    var existing = setupWindows.FirstOrDefault(w => w.Browser == browser && w.Running);
                    if (!(existing != null ? existing.OpenManager() : OpenBrowserWindow(browser, browser.Engine + "://on-device-translation-internals")))
                        return browser.Name + " のモデル管理を開けません。ブラウザーの更新と専用プロファイルの使用状況を確認してください。";
                }
                return browser.Name + " の翻訳専用画面です。管理画面が表示されない場合は非対応の可能性があります。ブラウザーを更新してください。";
            }
            finally { Monitor.Exit(browser); }
        }

        void ShowModelStorage()
        {
            using (var dialog = new ModelStorageDialog(Downloads, OpenModelManager))
            {
                dialog.ShowDialog(this);
                if (dialog.DeleteAttempted && Server != null) Request("/engines");
            }
        }

        void ToggleServer()
        {
            if (Server != null) Stop();
            else Start();
        }

        public void Start()
        {
            try
            {
                Server = new HttpApi(port);
                BrowserTranslation.BrowserSupported = b => BrowserInstalled(b);
                ModelDownload.PrepareBrowser = PrepareBrowser;
                ClientDownload.BrowserSetup = AcquireBrowser;
                ModelDownload.PrepareLibre = PrepareLibre;
                var browserPort = Server.Port;
                foreach (var browser in BrowserTranslation.All)
                    browser.StartBackground = () => StartBrowserBackground(browser, browserPort);
                Log.Write($"listening on http://127.0.0.1:{Server.Port}/ (settings: {AppEnv.SettingsFile})");
            }
            catch (SocketException error)
            {
                // ポートを使用中のプロセスは止めない。画面に理由を出し、アプリは動き続ける（Python 版の GUI と同じ）。
                Log.Write($"cannot listen on 127.0.0.1:{port}: {error.Message}");
                State = "start_failed";
                ShowStatus();
                var inUse = error.SocketErrorCode == SocketError.AddressAlreadyInUse || error.SocketErrorCode == SocketError.AccessDenied;
                var hint = inUse ? I18n.Tr("start.port_in_use", ("port", port)) : "";
                Output.Text = hint + $"[WinError {error.ErrorCode}] {error.Message}";
                ControlsState();
                return;
            }
            State = "running";
            ShowStatus();
            Request("/engines");
        }

        void StopServer()
        {
            if (Server == null) { StopBrowsers(); return; }
            BrowserTranslation.BrowserSupported = null;
            ModelDownload.PrepareBrowser = null;
            ClientDownload.BrowserSetup = null;
            ModelDownload.PrepareLibre = null;
            foreach (var browser in BrowserTranslation.All) browser.StartBackground = null;
            lock (browserProcessLock) browsersStopping = true;
            try
            {
                StopBrowsers();
                Server.Dispose();
                Server = null;
            }
            finally { lock (browserProcessLock) browsersStopping = false; }
            foreach (var browser in BrowserTranslation.All)
            {
                browser.DesktopEnabled = false;
                browser.Disconnect();
            }
            Log.Write("stopped listening");
        }

        public void Stop()
        {
            Generation++;
            PendingRetry = null;
            enginesPending = false;
            StopServer();
            if (Busy) Output.Text = I18n.Tr("stop.discarded");
            Busy = false;
            catalog = new JsonObject();
            listing = true;
            try
            {
                Engine.Items.Clear();
                Model.Items.Clear();
                Pair.Items.Clear();
            }
            finally { listing = false; }
            Engines.Selection = null;
            State = "stopped";
            ShowStatus();
            ControlsState();
        }

        void Models()
        {
            Model.Items.Clear();
            Pair.Items.Clear();
            if (Engine.SelectedItem is string engine && catalog.Get(engine) is List<object> items)
                foreach (var item in items.OfType<JsonObject>())
                    if (item.Get("available") is bool available && available)
                        Model.Items.Add(new Item { Text = item.Get("model") as string ?? "", Data = item.Get("pairs") });
            if (Model.Items.Count > 0) Model.SelectedIndex = 0;
            else Pairs();
        }

        void Pairs()
        {
            Pair.Items.Clear();
            if ((Model.SelectedItem as Item)?.Data is List<object> pairs)
                foreach (var pair in pairs.OfType<List<object>>())
                    Pair.Items.Add(new Item { Text = string.Join(" → ", pair.Select(Py.Str)), Data = pair.Select(Py.Str).ToArray() });
            if (Pair.Items.Count > 0) Pair.SelectedIndex = 0;
            // エンジンを省いた API の依頼も、画面で選んでいるものを使う。一覧の作り直しの途中の選択は出さない（終わってから1回）
            if (!listing) Engines.Selection = SelectedEngine();
            ControlsState();
        }

        static string ComboText(ComboBox combo) => combo.SelectedItem?.ToString() ?? "";

        /// <summary>この画面で選んでいるエンジンとモデル（クイック翻訳が先に使う）。</summary>
        public (string Engine, string Model)? SelectedEngine()
        {
            var engine = ComboText(Engine);
            var model = ComboText(Model);
            return engine.Length > 0 && model.Length > 0 ? (engine, model) : ((string, string)?)null;
        }

        /// <summary>選んだエンジンとモデルを保存する（次に起動したとき、画面の一覧ができる前の API の依頼もこれを使う）。</summary>
        void SaveSelection()
        {
            if (!(SelectedEngine() is var (engine, model))) return;
            if (Settings.LoadDefault() is var (savedEngine, savedModel) && savedEngine == engine && savedModel == model) return;
            // 設定が読めないとき（ほかのソフトが開いている・手で書き損じた）は書かない（ほかの設定を消さない）
            try { Settings.UpdateExisting(new JsonObject { ["default"] = new JsonObject { ["engine"] = engine, ["model"] = model } }); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Output.Text = error.Message;
            }
        }

        // ---- キャッシュ

        void SaveCache()
        {
            try { Settings.SaveCache(CacheEnabled.Checked, (int)CacheSize.Value); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SqliteException)
            {
                Output.Text = I18n.Tr("cache.save_failed", ("error", error.Message));
            }
            ShowCacheUsage();  // 新しい上限をすぐに。削ったら（あれば）測り直す
        }

        void BrowseCache()
        {
            using (var dialog = new CacheDialog())
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) ApplyCache(dialog.Chosen);
            }
        }

        internal void ApplyCache(TranslationCache.Entry entry)
        {
            // 今のモデルにない方向も、モデルを切り替えるまで選べるようにする。
            var index = Pair.FindStringExact(entry.Direction);
            if (index < 0)
                index = Pair.Items.Add(new Item { Text = entry.Direction, Data = new[] { entry.Source, entry.Target } });
            Pair.SelectedIndex = index;
            Source.Text = CacheDialog.Lines(entry.Text);
            Output.Text = CacheDialog.Lines(entry.Translation);
            ControlsState();
        }

        void ClearCache()
        {
            try
            {
                new TranslationCache().Clear();
                Output.Text = I18n.Tr("cache.cleared");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SqliteException)
            {
                Output.Text = I18n.Tr("cache.clear_failed", ("error", error.Message));
            }
            MeasureCache();
        }

        /// <summary>キャッシュの大きさを別のスレッドで数える。出すのはいちばん新しい結果だけ。</summary>
        public void MeasureCache()
        {
            cacheTimer.Stop();
            var generation = ++cacheMeasureGeneration;
            new Thread(() =>
            {
                object result;
                try
                {
                    var (bytes, count) = new TranslationCache().Usage();
                    result = Tuple.Create(bytes, count);
                }
                catch (Exception) { result = "unknown"; }  // IOException・SqliteException：「確かめられない」と出す
                Post(() =>
                {
                    if (generation != cacheMeasureGeneration) return;
                    cacheLast = result;
                    ShowCacheUsage();
                });
            }) { IsBackground = true, Name = "cache usage" }.Start();
        }

        /// <summary>最後に数えた使用量を、今の上限と比べて出す。</summary>
        void ShowCacheUsage()
        {
            if (cacheLast == null || cacheLast is string)
            {
                CacheBar.Value = 0;
                CacheUsage.Text = I18n.Tr(cacheLast == null ? "cache.usage_measuring" : "cache.usage_unknown");
                return;
            }
            var (size, count) = (Tuple<long, long>)cacheLast;
            var limit = (int)CacheSize.Value;
            var (value, percent) = TranslationCache.Fill(size, limit);
            CacheBar.Value = value;
            CacheUsage.Text = I18n.Tr("cache.usage", ("used", TranslationCache.FormatSize(size)), ("limit", $"{limit} MB"),
                                      ("percent", percent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)), ("count", count));
        }

        // ---- 翻訳

        internal void Submit()
        {
            var text = Source.Text.Replace("\r\n", "\n");
            if (Pair.Items.Count == 0)
            {
                // 使えるエンジンが無い：既定の選び方で答えさせる（409 ならダウンロードを勧める）
                Request("/translate", new JsonObject { ["source"] = "auto", ["target"] = Language.AutoTarget(text), ["text"] = text });
                return;
            }
            var pair = (string[])((Item)Pair.SelectedItem).Data;
            Request("/translate", new JsonObject
            {
                ["source"] = pair[0], ["target"] = pair[1], ["engine"] = ComboText(Engine), ["model"] = ComboText(Model), ["text"] = text,
            });
        }

        /// <summary>409（使えるエンジン・モデルが無い）の後：何かをダウンロードする前に聞く。</summary>
        public DownloadConfirmDialog OfferDownload(List<DownloadOffer> offers, string reason, Action retry)
        {
            var dialog = Downloads.Offer(this, offers, reason, onSuccess: retry);
            dialog.BringToFront();
            dialog.Activate();
            return dialog;
        }

        /// <summary>(訳す元の言語, 文で見分けた言語)。handle_translate と同じ：auto で中国語と見分けた文は、訳す先が ja でなければ日本語として扱う。</summary>
        public static (string Source, string Detected) RequestSource(JsonObject payload)
        {
            var source = payload.Get("source") as string;
            var detected = source;
            if (source == "auto")
            {
                source = detected = Language.Detect(payload.Get("text") as string ?? "");
                if (source == "zh" && payload.Get("target") as string != "ja") source = "ja";
            }
            return (source, detected);
        }

        /// <summary>409 になった /translate の依頼に勧めるダウンロード（ローカルの状態だけを確かめる）。</summary>
        public static List<DownloadOffer> DownloadOffers(JsonObject payload)
        {
            try
            {
                return ModelDownload.OffersFor(RequestSource(payload).Source, payload.Get("target") as string, payload.Get("engine") as string,
                                               payload.Get("text") as string);
            }
            catch (Exception) { return new List<DownloadOffer>(); }
        }

        /// <summary>依頼のスレッド：API の依頼が 409 になった後、モデルを取得するかを GUI で聞く。ダウンロードが終わるか断るまで待つ。
        /// true ならもう一度訳す。「ダウンロード」を押すまで何も取得しない。
        /// ask（利用者が押した「再試行」）なら、キャンセルの後しばらく聞かない間でも聞き直す（その記録は消す）。</summary>
        public object ApiDownloadPrompt(JsonObject request, string error, bool ask = false)
        {
            string source, detected;
            List<DownloadOffer> offers;
            try
            {
                (source, detected) = RequestSource(request);
                offers = ModelDownload.ExternalOffers(source, request.Get("target") as string,
                    request.Get("engine") as string, request.Get("text") as string);
            }
            catch (Exception) { return null; }
            if (offers.Count == 0)
            {
                // 取得するものが残っていない：この依頼の 409 の後にダウンロードが終わったかもしれない。そのときはもう一度訳す（本当の 409 は 409 のまま）。
                // ほかの理由の 409（ランタイムが無い・エンジンが止まっている…）は、そのまま答える。
                var finished = Downloads.SucceededAt;
                if (finished != null && (DateTime.UtcNow - finished.Value).TotalSeconds < ApiRetryAfterDownload) return true;
                return null;
            }
            if (detected != source) source = "";  // 中国語の文を日本語として扱う：言語名を出さない文
            // 並びはメイン画面の選択で変わるので、キーは並びに依らない（同じ候補の組は、選択を変えても同じ答え・同じダイアログ）
            var key = string.Join("\n", offers.Select(offer => offer.Id).OrderBy(id => id, StringComparer.Ordinal));
            ApiPrompt prompt;
            bool created;
            lock (apiLock)
            {
                if (ask) apiDeclined.Remove(key);
                else if (apiDeclined.TryGetValue(key, out var declined) && (DateTime.UtcNow - declined.Ended).TotalSeconds < ApiDeclineSeconds)
                    return declined.Message;
                created = !apiPrompts.TryGetValue(key, out prompt);
                if (created) prompt = apiPrompts[key] = new ApiPrompt { Key = key, Offers = offers, Source = source };
                else prompt.Joined++;
            }
            if (created && !Post(() => ShowApiPrompt(prompt))) return null;  // 画面がもう無い（終了中）
            if (!prompt.Done.WaitOne(TimeSpan.FromSeconds(ApiPromptWait))) return ApiWaiting;
            if (prompt.Outcome == "ok") return true;
            if (prompt.Outcome == null) return null;  // 終了中
            return prompt.Outcome == "declined" ? ApiDeclined : ApiFailed;
        }

        /// <summary>開いているダイアログの答えを後から待っている依頼の数（試験で見る）。</summary>
        internal int ApiPromptsJoined
        {
            get { lock (apiLock) return apiPrompts.Values.Sum(prompt => prompt.Joined); }
        }

        /// <summary>画面のスレッド。ダイアログは親を持たず、閉じるまでほかのウィンドウより前に出す（Downloads.Offer の親の無いとき・Front）：
        /// メイン画面はトレイに隠れているかもしれず、依頼はフォーカスのあるほかのアプリから来る。</summary>
        public DownloadConfirmDialog ShowApiPrompt(ApiPrompt prompt)
        {
            void Ended(string outcome, string message)
            {
                lock (apiLock)
                {
                    apiPrompts.Remove(prompt.Key);
                    if (outcome != "ok") apiDeclined[prompt.Key] = (DateTime.UtcNow, outcome == "declined" ? ApiDeclined : ApiFailed);
                }
                prompt.Outcome = outcome;
                prompt.Message = message;
                prompt.Done.Set();
            }
            // 理由（reason）は渡さない：言語と足りないことは intro に書いてあり、「理由:」の行が同じことを繰り返すため
            return Downloads.Offer(null, prompt.Offers, null, onEnd: Ended, intro: ApiPromptIntro(prompt.Source));
        }

        /// <summary>ほかのアプリの依頼でモデルが無いときのダイアログの文（3行）。言語が分からなければ言語名を出さない。</summary>
        internal static string ApiPromptIntro(string source) => string.IsNullOrEmpty(source)
            ? I18n.Tr("download.intro_api_unknown")
            : I18n.Tr("download.intro_api", ("name", Language.Name(source)));

        internal void DownloadEnded(string outcome, string message)
        {
            if (outcome != "ok" || Server == null)
            {
                PendingRetry = null;
                return;
            }
            if (Busy) enginesPending = true;  // 進んでいる依頼の後に（並べて送らない）
            else Request("/engines");
        }

        /// <summary>画面のスレッドで後から動かす。画面がもう無ければ false。</summary>
        bool Post(Action action)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return false;
                BeginInvoke(action);
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }

        /// <summary>自分の待ち受けへ依頼を送る（GUI のヘッダー付き：409 は画面でダウンロードを勧める）。</summary>
        public void Request(string path, JsonObject payload = null)
        {
            if (SendRequest != null)
            {
                SendRequest(path, payload);
                return;
            }
            var generation = Generation;
            Busy = true;
            ControlsState();
            Output.Text = payload == null ? I18n.Tr("busy.loading") : I18n.Tr("busy.translating");
            new Thread(() =>
            {
                JsonObject data = null;
                string error;
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create($"http://127.0.0.1:{port}{path}");
                    request.Proxy = null;
                    request.KeepAlive = false;
                    request.AllowAutoRedirect = false;
                    request.ServicePoint.Expect100Continue = false;
                    request.Timeout = request.ReadWriteTimeout = 250 * 1000;
                    request.Headers[HttpApi.GuiHeader] = "1";
                    request.Method = payload == null ? "GET" : "POST";
                    if (payload != null)
                    {
                        var body = Encoding.UTF8.GetBytes(Json.Serialize(payload, false));
                        request.ContentType = "application/json; charset=utf-8";
                        request.ContentLength = body.Length;
                        using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                    }
                    HttpWebResponse response;
                    try { response = (HttpWebResponse)request.GetResponse(); }
                    catch (WebException failed) when (failed.Response is HttpWebResponse answer) { response = answer; }
                    int status;
                    using (response)
                    using (var stream = response.GetResponseStream())
                    using (var reader = new StreamReader(stream, LocalHttp.StrictUtf8))
                    {
                        status = (int)response.StatusCode;
                        data = Json.Parse(reader.ReadToEnd()) as JsonObject ?? throw new JsonException("not an object");
                    }
                    error = status == 200 ? "" : $"HTTP {status} · {Py.Str(data.Get("error"))}";
                    if (path == "/translate" && status == 409)
                    {
                        data["_payload"] = payload;
                        data["_offers"] = DownloadOffers(payload);
                    }
                }
                catch (Exception failure)
                {
                    data = null;
                    error = failure.Message;
                }
                Post(() => Completed(generation, path, data, error));
            }) { IsBackground = true, Name = "gui request" }.Start();
        }

        internal void Completed(int generation, string path, JsonObject data, string error)
        {
            if (generation != Generation) return;
            Busy = false;
            if (error.Length > 0)
            {
                var reason = data?.Get("error") as string;
                var screen = ScreenError.Text(reason);
                Output.Text = path == "/translate" && error.StartsWith("HTTP 409") && SelectedBrowser != null ? SetupInstruction()
                    : screen != reason ? screen.Replace("\n", "\r\n") : error;
                if (path == "/engines") PendingRetry = null;  // 一覧が戻らなかった：後で訳さない
                if (data != null && data.Get("_offers") is List<DownloadOffer> offers && offers.Count > 0)
                {
                    var payload = (JsonObject)data["_payload"];
                    OfferDownload(offers, screen, () => QueueRetry(payload));
                }
            }
            else if (path == "/translate")
            {
                Output.Text = (data.Get("translation") as string ?? "").Replace("\n", "\r\n");
            }
            else
            {
                var previous = (ComboText(Engine), ComboText(Model), ComboText(Pair));
                // 保存した選択（利用者が最後に選んだもの）が一覧にあれば、それに戻す。起動時に止まっていたエンジンが
                // 後で使えるようになったときも、一覧の取り直しで戻る
                var saved = Settings.LoadDefault();
                catalog = data.Get("engines") as JsonObject ?? new JsonObject();
                listing = true;
                try
                {
                    Engine.Items.Clear();
                    foreach (var pair in catalog)
                    {
                        var items = (pair.Value as List<object> ?? new List<object>()).OfType<JsonObject>().ToList();
                        if (items.Any(item => item.Get("available") is bool ok && ok)) Engine.Items.Add(pair.Key);
                    }
                    // 導入済みのブラウザーは、準備前でも選べるようにする（選ぶと準備用のウィンドウを開く）。
                    foreach (var browser in BrowserTranslation.All)
                        if (!Engine.Items.Contains(browser.Engine) && BrowserInstalled(browser))
                            Engine.Items.Add(browser.Engine);
                    if (Engine.Items.Count > 0) Engine.SelectedIndex = 0;
                    else Models();
                    if (BrowserTranslation.For(previous.Item1) == null && !libreChosenForSetup && saved is var (savedEngine, savedModel) && Engine.Items.Contains(savedEngine))
                        previous = (savedEngine, savedModel, previous.Item1 == savedEngine && previous.Item2 == savedModel ? previous.Item3 : "");
                    Select(Engine, previous.Item1);
                    Select(Model, previous.Item2);
                    Select(Pair, previous.Item3);
                }
                finally { listing = false; }
                Engines.Selection = SelectedEngine();
                UpdateSetupButton();
                // 使えないエンジンの理由は出さない（翻訳していないのに、選んでいないエンジンのエラーが出るため）。1つも使えないときだけ案内する
                Output.Text = BrowserNeedsSetup ? SetupInstruction()
                    : Engine.Items.Count == 0 ? I18n.Tr("engine.none").Replace("\n", "\r\n") : "";
                if (libreChosenForSetup)
                {
                    libreChosenForSetup = false;
                    if (Equals(Engine.SelectedItem, LibreTranslation.Engine)) SaveSelection();
                }
                if (browserChosenForSetup && SelectedBrowser != null && !BrowserNeedsSetup)
                {
                    browserChosenForSetup = false;
                    SaveSelection();
                }
                if (PendingRetry != null)
                {
                    var payload = PendingRetry;
                    PendingRetry = null;
                    ControlsState();
                    Request("/translate", payload);
                    return;
                }
            }
            ControlsState();
            if (enginesPending && Server != null && !Busy)
            {
                enginesPending = false;
                Request("/engines");
            }
        }

        static void Select(ComboBox combo, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            for (var i = 0; i < combo.Items.Count; i++)
                if (combo.Items[i].ToString() == value) { combo.SelectedIndex = i; return; }
        }

        /// <summary>エンジン一覧を更新した後でもう一度訳す（DownloadEnded が一覧の更新を頼む）。</summary>
        internal void QueueRetry(JsonObject payload)
        {
            if (Server == null) return;
            PendingRetry = payload;
            Output.Text = I18n.Tr("download.retrying");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var pair in browserReadyListeners) pair.Key.ReadyChanged -= pair.Value;
                Engines.Selection = null;  // 閉じた画面の選択を、後の依頼に残さない
                tips.Dispose();
                browserTimer.Dispose();
                cacheTimer.Dispose();
                updateTimer.Dispose();
                Tray.Dispose();
                TrayMenu.Dispose();
                Quick.Popup?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
