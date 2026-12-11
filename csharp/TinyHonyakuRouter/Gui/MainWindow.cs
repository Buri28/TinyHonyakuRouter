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

    sealed class MainWindow : Form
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
        public const string ReleasePage = "https://github.com/Buri28/TinyHonyakuRouter/releases";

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

        public readonly Label Status, HotkeyStatus, DefaultLabel, CacheLimit, CacheUsage, SourceLabel, OutputLabel, DictionaryLabel;
        public readonly TextBox Address, Source, Output;
        public readonly Button Toggle, RefreshButton, ManageModels, SettingsButton, UpdateButton,
                               DictionaryNew, DictionaryEdit, DictionaryFolder, DictionaryRefresh, CacheClear, Translate;
        public readonly ComboBox Engine, Model, Pair, DictionaryBox;
        readonly Label[] fieldLabels;
        public readonly GroupBox CacheBox;
        public readonly CheckBox CacheEnabled;
        public readonly SuffixSpin CacheSize;
        public readonly Bar CacheBar;
        public readonly NotifyIcon Tray;
        public readonly ContextMenuStrip TrayMenu;
        Rectangle? trayWorkingArea;
        readonly ToolStripMenuItem showAction, clipboardAction, registerStartup, unregisterStartup, uninstallAction, quitAction;
        readonly ToolTip tips = new ToolTip();
        // 使用量は別のスレッドで数える。変化（ほかのアプリの API の依頼も）は少しまとめ、続けて訳しても数えるのは1回にする。
        int cacheMeasureGeneration;
        object cacheLast;  // (bytes, entries)、"unknown"、最初の結果の前は null
        readonly System.Windows.Forms.Timer cacheTimer = new System.Windows.Forms.Timer { Interval = 200 };
        readonly Action cacheListener;
        readonly Action clientDownloadListener;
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
            var column = Ui.Column();
            Status = Ui.Add(column, Ui.Label());
            HotkeyStatus = Ui.Add(column, Ui.Wrapping());
            Address = Ui.Add(column, Ui.Selectable($"http://127.0.0.1:{port}"));
            DefaultLabel = Ui.Add(column, Ui.Wrapping());  // アプリ名と選んだエンジンで長くなる。最小幅では折り返す
            Toggle = Ui.Button("", (s, e) => ToggleServer());
            RefreshButton = Ui.Button("", (s, e) => Request("/engines"));
            ManageModels = Ui.Button("", (s, e) => ShowModelStorage());
            SettingsButton = Ui.Button("", (s, e) => ShowSettings());
            UpdateButton = Ui.Button("", (s, e) => ShowUpdateHelp());
            Ui.Add(column, Ui.Row(Toggle, RefreshButton, ManageModels, null, SettingsButton, UpdateButton));
            var form = Ui.Form();
            Engine = Combo();
            Model = Combo();
            Pair = Combo();
            fieldLabels = new[] { Ui.Label(), Ui.Label(), Ui.Label() };
            Ui.FormRow(form, fieldLabels[0], Engine);
            Ui.FormRow(form, fieldLabels[1], Model);
            Ui.FormRow(form, fieldLabels[2], Pair);
            // 選び直したら保存する。一覧の作り直し（取り直し・停止）で先頭に戻ったときは、保存した選択を消さない
            Engine.SelectedIndexChanged += (s, e) => { if (!loadingCombos) { Models(); if (!listing) SaveSelection(); } };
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
            CacheClear = Ui.Button("", (s, e) => ClearCache());
            Ui.Add(cacheColumn, Ui.Row(CacheEnabled, CacheLimit, CacheSize, null, CacheClear));
            // バーは 使用量 / 上限 を 0.1 % 刻みで
            CacheBar = new Bar { Maximum = 1000, Height = Ui.S(12) };
            CacheUsage = Ui.Label();
            var usageRow = Ui.Row(Ui.Grow(CacheBar), CacheUsage);
            CacheBar.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Ui.Add(cacheColumn, usageRow);
            cacheColumn.Dock = DockStyle.Fill;
            CacheBox.Controls.Add(cacheColumn);
            Ui.Add(column, CacheBox);
            cacheTimer.Tick += (s, e) => MeasureCache();
            // 待っている間は始め直さない：訳し続けていても 0.2 秒ごとに更新する
            cacheListener = () => Post(() => { if (!cacheTimer.Enabled) cacheTimer.Start(); });
            TranslationCache.Changed += cacheListener;
            Source = Ui.TextArea();
            Output = Ui.TextArea(readOnly: true);
            SourceLabel = Ui.Add(column, Ui.Label());
            Ui.Add(column, Source, 50);
            Translate = Ui.Add(column, Ui.Button("", (s, e) => Submit()));
            OutputLabel = Ui.Add(column, Ui.Label());
            Ui.Add(column, Output, 50);
            Controls.Add(column);
            ClientSize = Ui.S(600, 600);
            MinimumSize = new Size(Width - ClientSize.Width + column.GetPreferredSize(Size.Empty).Width, 0);
            Theme.Apply(this);
            Output.BackColor = Theme.Field;  // 読み取り専用でも、Qt と同じく入力欄の色
            // API の 409 の後にダウンロードを聞く。TINYHONYAKUROUTER_API_DOWNLOAD_PROMPT=0 は試験だけ（GUI の無い Python 版の待ち受けと比べる契約試験）
            if (AppEnv.Get("API_DOWNLOAD_PROMPT") != "0") HttpApi.DownloadPrompt = ApiDownloadPrompt;
            TrayMenu = new ContextMenuStrip();
            Quick = new QuickTranslator(this) { OfferHandler = (offers, reason, retry) => OfferDownload(offers, reason, retry), Preferred = SelectedEngine };
            showAction = new ToolStripMenuItem("", null, (s, e) => Restore());
            clipboardAction = new ToolStripMenuItem("", null, (s, e) => Quick.FromClipboard());
            registerStartup = new ToolStripMenuItem("", null, (s, e) => ChangeStartup(true));
            unregisterStartup = new ToolStripMenuItem("", null, (s, e) => ChangeStartup(false));
            uninstallAction = new ToolStripMenuItem("", null, (s, e) => UninstallApp());
            quitAction = new ToolStripMenuItem("", null, (s, e) => QuitApp());
            TrayMenu.Items.AddRange(new ToolStripItem[] { showAction, clipboardAction, new ToolStripSeparator(), registerStartup, unregisterStartup,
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
            if (StartOnCreate) Start();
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
            CacheClear.Text = I18n.Tr("cache.clear");
            tips.SetToolTip(CacheClear, I18n.Tr("tip.cache_clear"));
            tips.SetToolTip(CacheBar, I18n.Tr("tip.cache_bar"));
            tips.SetToolTip(CacheUsage, I18n.Tr("tip.cache_bar"));
            SourceLabel.Text = I18n.Tr("label.source");
            Translate.Text = I18n.Tr("button.translate");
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
            // アップデートの画面は移さない：版を出し、押すとリリースページを案内する（Python 版の Windows 版と同じ）
            UpdateButton.Text = I18n.Tr("update.windows_button", ("version", Version));
            tips.SetToolTip(UpdateButton, I18n.Tr("update.windows_tip"));
            Status.Text = I18n.Tr("status." + State);
            ShowDefault();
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
                Log.Write("cannot open " + url + ": " + error.Message);
                return false;
            }
        };

        /// <summary>フォルダーをエクスプローラーで開く（QDesktopServices.openUrl と同じ）。</summary>
        public static bool OpenFolder(string folder) => Directory.Exists(folder) && OpenUrl(folder);

        void ShowUpdateHelp()
        {
            using (var box = new MessageDialog(this, I18n.Tr("update.title"), I18n.Tr("update.windows_help", ("version", Version)), null,
                                               MessageBoxIcon.Information, new[] { I18n.Tr("update.open_page"), I18n.Tr("dialog.close") }, 1, 1))
            {
                box.ShowDialog(this);
                if (box.Clicked == 0) OpenUrl(ReleasePage);
            }
        }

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
                Notify(Tray, I18n.Tr("hotkey.notify_title"), HotkeyStatus.Text);
        }

        void ShowHotkeyState()
        {
            var (state, error, key) = hotkeyState;
            var name = string.IsNullOrEmpty(key) ? "" : Hotkeys.Display(key);
            string text;
            if (state == "ok") text = I18n.Tr("hotkey.status_ok", ("hotkey", name));
            else if (state == "failed") text = I18n.Tr("hotkey.status_failed", ("hotkey", name), ("code", error));
            else if (state == "invalid") text = I18n.Tr("hotkey.status_invalid", ("hotkey", name));
            else text = I18n.Tr("hotkey.status_off");
            HotkeyStatus.Text = text;
            var bad = state == "failed" || state == "invalid";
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

        void UninstallApp()
        {
            var owner = Visible ? this : null;
            var title = I18n.Tr("tray.uninstall");
            var area = trayWorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
            var removeModels = new CheckBox { Text = I18n.Tr("uninstall.models"), AutoSize = true };
            void ShowAtTray(MessageDialog dialog)
            {
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.TopMost = true;
                dialog.Load += (s, e) =>
                {
                    dialog.PerformLayout();
                    var margin = Ui.S(12);
                    dialog.Location = new Point(Math.Max(area.Left, area.Right - dialog.Width - margin),
                                                Math.Max(area.Top, area.Bottom - dialog.Height - margin));
                };
                dialog.ShowDialog(owner);
            }
            uninstallAction.Enabled = false;
            try
            {
                using (var dialog = new MessageDialog(owner, title, I18n.Tr("uninstall.confirm"), null,
                    MessageBoxIcon.Warning, new[] { title, I18n.Tr("settings.cancel") }, 1, 1, removeModels))
                {
                    ShowAtTray(dialog);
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
                    ShowAtTray(dialog);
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

        public void ControlsState()
        {
            var running = Server != null;
            Toggle.Text = running ? I18n.Tr("button.stop") : I18n.Tr("button.start");
            RefreshButton.Enabled = running && !Busy;
            ManageModels.Enabled = !Busy;
            // 使えるエンジンが無くても押せる：依頼が 409 になり、ダウンロードを勧める
            Translate.Enabled = running && !Busy;
            foreach (var field in new[] { Engine, Model, Pair }) field.Enabled = running && !Busy && field.Items.Count > 0;
            var tip = "Tiny Honyaku Router · " + Status.Text;
            Tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;  // NotifyIcon は 63 文字まで
        }

        void ShowModelStorage()
        {
            using (var dialog = new ModelStorageDialog(Downloads))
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
                Log.Write($"listening on http://127.0.0.1:{Server.Port}/ (settings: {AppEnv.SettingsFile})");
            }
            catch (SocketException error)
            {
                // ポートを使用中のプロセスは止めない。画面に理由を出し、アプリは動き続ける（Python 版の GUI と同じ）。
                Log.Write($"cannot listen on 127.0.0.1:{port}: {error.Message}");
                State = "start_failed";
                Status.Text = I18n.Tr("status.start_failed");
                var inUse = error.SocketErrorCode == SocketError.AddressAlreadyInUse || error.SocketErrorCode == SocketError.AccessDenied;
                var hint = inUse ? I18n.Tr("start.port_in_use", ("port", port)) : "";
                Output.Text = hint + $"[WinError {error.ErrorCode}] {error.Message}";
                ControlsState();
                return;
            }
            State = "running";
            Status.Text = I18n.Tr("status.running");
            Request("/engines");
        }

        void StopServer()
        {
            if (Server == null) return;
            Server.Dispose();
            Server = null;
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
            ShowDefault();
            State = "stopped";
            Status.Text = I18n.Tr("status.stopped");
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
            if (!listing)
            {
                Engines.Selection = SelectedEngine();
                ShowDefault();
            }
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

        /// <summary>エンジンを省いた依頼（MyBeatSaberStats・MapMemo など）で使うエンジン。画面の一覧ができる前は保存した選択。</summary>
        void ShowDefault()
        {
            var value = Engines.Selection ?? Settings.LoadDefault();
            DefaultLabel.Text = I18n.Tr("default.label", ("value", value is var (engine, _) ? I18n.Tr("default.engine", ("engine", engine))
                                                                                             : I18n.Tr("default.none")));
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
                offers = DownloadOffers(request);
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
                Output.Text = error;
                if (path == "/engines") PendingRetry = null;  // 一覧が戻らなかった：後で訳さない
                if (data != null && data.Get("_offers") is List<DownloadOffer> offers && offers.Count > 0)
                {
                    var payload = (JsonObject)data["_payload"];
                    OfferDownload(offers, data.Get("error") as string, () => QueueRetry(payload));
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
                var problems = new List<string>();
                listing = true;
                try
                {
                    Engine.Items.Clear();
                    foreach (var pair in catalog)
                    {
                        var items = (pair.Value as List<object> ?? new List<object>()).OfType<JsonObject>().ToList();
                        if (items.Any(item => item.Get("available") is bool ok && ok)) Engine.Items.Add(pair.Key);
                        problems.AddRange(items.Where(item => !(item.Get("available") is bool ok && ok))
                                               .Select(item => $"{pair.Key} / {Py.Str(item.Get("model"))} · {Py.Str(item.Get("error"))}"));
                    }
                    if (Engine.Items.Count > 0) Engine.SelectedIndex = 0;
                    else Models();
                    if (saved is var (savedEngine, savedModel) && Engine.Items.Contains(savedEngine))
                        previous = (savedEngine, savedModel, previous.Item1 == savedEngine && previous.Item2 == savedModel ? previous.Item3 : "");
                    Select(Engine, previous.Item1);
                    Select(Model, previous.Item2);
                    Select(Pair, previous.Item3);
                }
                finally { listing = false; }
                Engines.Selection = SelectedEngine();
                ShowDefault();
                Output.Text = string.Join("\r\n", problems);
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
                Engines.Selection = null;  // 閉じた画面の選択を、後の依頼に残さない
                tips.Dispose();
                cacheTimer.Dispose();
                Tray.Dispose();
                TrayMenu.Dispose();
                Quick.Popup?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
