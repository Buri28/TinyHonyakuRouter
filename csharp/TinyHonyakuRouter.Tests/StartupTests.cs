// 起動引数 --setup-startup（MyBeatSaberStats・MapMemo の導入処理が呼ぶ自動起動の登録と、同梱の辞書）の試験。
// ショートカットは試験用の一時フォルダー（TINYHONYAKUROUTER_STARTUP_DIR）に作り、利用者のスタートアップフォルダーには触れない。
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        static string StartupDir()
        {
            var folder = Path.Combine(EnvScope.Current.Root, "startup");
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_STARTUP_DIR", folder);
            return Path.Combine(folder, WindowsStartup.ShortcutName);
        }

        static string FakeExe(string folder)
        {
            Directory.CreateDirectory(folder);
            var exe = Path.Combine(folder, "TinyHonyakuRouter.exe");
            File.WriteAllText(exe, "");
            return exe;
        }

        public static void SetupStartupRegistersOnceAndKeepsTheUsersChoice()
        {
            var link = StartupDir();
            var exe = FakeExe(Path.Combine(EnvScope.Current.Root, "app"));
            Check.Equal("registered", WindowsStartup.SetupOnce(exe), "first install");
            var current = WindowsStartup.Read().Value;
            Check.Equal(exe, current.Target, "target");
            Check.Equal(WindowsStartup.StartupArgument, current.Arguments, "arguments");
            Check.Equal(true, Settings.Load().Get(WindowsStartup.SetupMarker), "recorded");
            File.Delete(link);  // 利用者がトレイから解除した
            Check.Equal("kept", WindowsStartup.SetupOnce(exe), "after the user turned it off");
            Check.True(!File.Exists(link), "not registered again");
        }

        public static void SetupStartupKeepsAShortcutTheUserMade()
        {
            var link = StartupDir();
            var exe = FakeExe(Path.Combine(EnvScope.Current.Root, "app"));
            var other = FakeExe(Path.Combine(EnvScope.Current.Root, "elsewhere"));
            WindowsStartup.Register(other);
            Check.Equal("kept", WindowsStartup.SetupOnce(exe), "user shortcut");
            Check.Equal(other, WindowsStartup.Read().Value.Target, "still the user's target");
            Check.Equal(true, Settings.Load().Get(WindowsStartup.SetupMarker), "recorded");
        }

        public static void SetupStartupReportsAMarkerThatCouldNotBeWritten()
        {
            var link = StartupDir();
            var exe = FakeExe(Path.Combine(EnvScope.Current.Root, "app"));
            Directory.CreateDirectory(AppEnv.SettingsFile);  // settings.json に書けない
            Check.Throws<StartupRecordException>(() => WindowsStartup.SetupOnce(exe), "not recorded");
            Check.True(File.Exists(link), "registered anyway");
        }

        public static void SetupStartupLeavesUnreadableSettingsAlone()
        {
            var link = StartupDir();
            var exe = FakeExe(Path.Combine(EnvScope.Current.Root, "app"));
            Directory.CreateDirectory(Path.GetDirectoryName(AppEnv.SettingsFile));
            File.WriteAllText(AppEnv.SettingsFile, "{\"" + WindowsStartup.SetupMarker + "\": true, broken");
            Check.Throws<IOException>(() => WindowsStartup.SetupOnce(exe), "unreadable settings");
            Check.True(!File.Exists(link), "not registered (the user may have turned it off)");
            Check.True(File.ReadAllText(AppEnv.SettingsFile).EndsWith("broken"), "settings not replaced");
            using (new FileStream(AppEnv.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))  // 開かれたまま
                Check.Throws<IOException>(() => WindowsStartup.SetupOnce(exe), "locked settings");
            Check.True(!File.Exists(link), "not registered while locked");
        }

        // ---- 同梱の辞書（BundledDictionary）----

        const string BundledText = "{\"地図\": \"マップ\"}";

        /// <summary>exe の隣の dictionaries\ に同梱の辞書を置いたフォルダー（withDictionary=false なら置かない）。</summary>
        static string BundledApp(bool withDictionary = true)
        {
            var app = Path.Combine(EnvScope.Current.Root, "app");
            Directory.CreateDirectory(app);
            if (withDictionary)
            {
                Directory.CreateDirectory(Path.Combine(app, "dictionaries"));
                File.WriteAllText(Path.Combine(app, "dictionaries", BundledDictionary.Name), BundledText, new UTF8Encoding(false));
            }
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_SETTINGS", Path.Combine(EnvScope.Current.Root, "settings", "settings.json"));
            return app;
        }

        static string InstalledDictionary => Path.Combine(AppEnv.DictionaryDir, BundledDictionary.Name);

        public static void BundledDictionaryIsCopiedAndSelectedByTheInstallers()
        {
            var app = BundledApp();
            Check.Equal("copied, selected", BundledDictionary.SetupOnce(app), "first install");
            Check.Equal(BundledText, File.ReadAllText(InstalledDictionary, Encoding.UTF8), "copied");
            Check.Equal(BundledDictionary.Name, Settings.LoadDictionaryName(), "selected");
            Check.Equal(true, Settings.Load().Get(BundledDictionary.SetupMarker), "recorded");
            Check.Equal("マップ", Dictionary.Load(BundledDictionary.Name).Replacements["地図"], "loads");
            // 利用者が後で「なし」にし、辞書を消した：再導入・更新では何もしない
            Settings.Update("dictionary", null);
            File.Delete(InstalledDictionary);
            Check.Equal("already-set", BundledDictionary.SetupOnce(app), "second install");
            Check.True(!File.Exists(InstalledDictionary), "not copied again");
            Check.True(Settings.Load().ContainsKey("dictionary") && Settings.Load().Get("dictionary") == null, "still none");
        }

        static bool NoneIsRecorded => Settings.Load().ContainsKey("dictionary") && Settings.Load().Get("dictionary") == null;

        public static void DirectInstallStartsWithNoDictionary()
        {
            // ZIP を自分で展開して起動した：「なし」と記録し、辞書は写さない
            var app = BundledApp();
            TinyHonyakuRouter.Program.RecordNoDictionary();
            TinyHonyakuRouter.Program.MergeBundledDictionary(app);
            Check.True(NoneIsRecorded, "none");
            Check.True(!File.Exists(InstalledDictionary), "not copied");
            // 後から MyBeatSaberStats・MapMemo の導入処理が動いても「なし」のまま（辞書は一覧に足すだけ）
            Check.Equal("copied", BundledDictionary.SetupOnce(app), "installed later");
            Check.True(NoneIsRecorded, "still none");
        }

        public static void ExistingSettingsWithoutADictionaryStayNone()
        {
            // 「なし」と記録する前の版（0.1.1 まで）で使っていた：設定はあるが dictionary が無い
            var app = BundledApp();
            Settings.Update("ui_language", "ja");
            Check.Equal("copied", BundledDictionary.SetupOnce(app), "existing settings");
            Check.True(Settings.LoadDictionaryName() == null, "not selected");
            Check.Equal("ja", Settings.Load().Get("ui_language"), "other keys kept");
            // 設定を変えずに使っていた：翻訳キャッシュだけがある
            File.Delete(AppEnv.SettingsFile);
            File.WriteAllText(AppEnv.CacheFile, "");
            Check.Equal("kept", BundledDictionary.SetupOnce(app), "cache only");
            Check.True(Settings.LoadDictionaryName() == null, "not selected with a cache");
        }

        public static void RestartKeepsTheDictionaryChoice()
        {
            var app = BundledApp();
            Check.Equal("copied, selected", BundledDictionary.SetupOnce(app), "install");
            void Restart()
            {
                TinyHonyakuRouter.Program.RecordNoDictionary();
                TinyHonyakuRouter.Program.MergeBundledDictionary(app);
            }
            foreach (var choice in new[] { BundledDictionary.Name, "Mine.json", null })
            {
                Settings.Update("dictionary", choice);
                Restart();
                Check.True(Settings.Load().ContainsKey("dictionary"), "recorded");
                Check.Equal(choice, Settings.LoadDictionaryName(), "kept after a restart: " + (choice ?? "none"));
                Check.Equal("already-set", BundledDictionary.SetupOnce(app), "installed again");
                Check.Equal(choice, Settings.LoadDictionaryName(), "kept after another install: " + (choice ?? "none"));
            }
            // 読めない設定は書き換えない（起動は続ける）
            File.WriteAllText(AppEnv.SettingsFile, "{\"dictionary\": broken");
            TinyHonyakuRouter.Program.RecordNoDictionary();
            Check.Equal("{\"dictionary\": broken", File.ReadAllText(AppEnv.SettingsFile), "settings not replaced");
            Check.True(File.ReadAllText(Log.FilePath).Contains("record-dictionary: "), "logged");
        }

        public static void BundledDictionaryKeepsTheUsersChoice()
        {
            var app = BundledApp();
            Settings.Update("dictionary", null);  // 「なし」
            Check.Equal("copied", BundledDictionary.SetupOnce(app), "none");
            Check.True(Settings.Load().ContainsKey("dictionary") && Settings.Load().Get("dictionary") == null, "still none");
            Check.Equal(true, Settings.Load().Get(BundledDictionary.SetupMarker), "recorded");

            Settings.Update(BundledDictionary.SetupMarker, null);
            Settings.Update("dictionary", "Mine.json");  // 別の辞書
            Check.Equal("kept", BundledDictionary.SetupOnce(app), "another dictionary");
            Check.Equal("Mine.json", Settings.Load().Get("dictionary"), "still the user's dictionary");
        }

        public static void BundledDictionaryDoesNotOverwriteTheUsersFile()
        {
            var app = BundledApp();
            Directory.CreateDirectory(AppEnv.DictionaryDir);
            File.WriteAllText(InstalledDictionary, "{\"mine\": \"edited\"}");
            Check.Equal("kept, selected", BundledDictionary.SetupOnce(app), "same name");
            Check.Equal("{\"mine\": \"edited\"}", File.ReadAllText(InstalledDictionary), "not overwritten");
            Check.Equal(BundledDictionary.Name, Settings.LoadDictionaryName(), "selected");
        }

        public static void BundledDictionaryFailuresLeaveSettingsAlone()
        {
            // 同梱の辞書が無い（ZIP 以外の exe）：選ばず、記録もしない（その後の起動で「なし」になり、次の導入でも選ばない）
            var app = BundledApp(withDictionary: false);
            Check.Throws<FileNotFoundException>(() => BundledDictionary.SetupOnce(app), "missing");
            Check.True(!File.Exists(AppEnv.SettingsFile), "nothing written");
            TinyHonyakuRouter.Program.SetupDictionary(app);  // ログに残すだけで例外を出さない
            Check.True(File.ReadAllText(Log.FilePath).Contains("setup-dictionary: "), "logged");
            TinyHonyakuRouter.Program.RecordNoDictionary();
            Check.Equal("copied", BundledDictionary.SetupOnce(BundledApp()), "installed again after a start");
            Check.True(NoneIsRecorded, "still none");
            File.Delete(AppEnv.SettingsFile);
            Directory.Delete(AppEnv.DictionaryDir, true);
            // 写せない（辞書フォルダーの場所がファイル）
            app = BundledApp();
            Directory.CreateDirectory(AppEnv.SettingsDir);
            File.WriteAllText(AppEnv.DictionaryDir, "");
            Check.Throws<IOException>(() => BundledDictionary.SetupOnce(app), "cannot copy");
            Check.True(!File.Exists(AppEnv.SettingsFile), "not selected");
            File.Delete(AppEnv.DictionaryDir);
            // 読めない設定は置き換えない
            File.WriteAllText(AppEnv.SettingsFile, "{\"dictionary\": \"Mine.json\", broken");
            Check.Throws<IOException>(() => BundledDictionary.SetupOnce(app), "unreadable settings");
            Check.True(File.ReadAllText(AppEnv.SettingsFile).EndsWith("broken"), "settings not replaced");
            Check.True(!File.Exists(InstalledDictionary), "not copied");
        }

        /// <summary>アップデートした ZIP の同梱の辞書（BundledApp の辞書を書き換える）。</summary>
        static void UpdateBundle(string app, string text) =>
            File.WriteAllText(Path.Combine(app, "dictionaries", BundledDictionary.Name), text, new UTF8Encoding(false));

        public static void BundledDictionaryMergesNewKeysOnUpdate()
        {
            var app = BundledApp();
            Check.Equal("copied, selected", BundledDictionary.SetupOnce(app), "install");
            Check.Equal("up-to-date", BundledDictionary.MergeNewKeys(app), "same version");
            // 利用者が訳を直し、自分の語を足し、同梱の語を1つ消した後で、同梱の辞書に語が増えた版に上げた
            UpdateBundle(app, "{\"地図\": \"マップ\", \"悪いカット\": \"バッドカット\"}");
            File.WriteAllText(InstalledDictionary, "{\"地図\": \"譜面\", \"mine\": \"自分\"}", new UTF8Encoding(false));
            Check.Equal("added 1, replaced 0", BundledDictionary.MergeNewKeys(app), "update");
            Check.Equal("{\n  \"地図\": \"譜面\",\n  \"mine\": \"自分\",\n  \"悪いカット\": \"バッドカット\"\n}\n",
                        File.ReadAllText(InstalledDictionary, Encoding.UTF8), "added at the end, the user's words kept");
            Check.Equal("up-to-date", BundledDictionary.MergeNewKeys(app), "next start");
            // 利用者が足された語を消した：次の起動・同じ版の入れ直しでは戻さない。次の版で増えた語だけを足す
            File.WriteAllText(InstalledDictionary, "{\"地図\": \"譜面\"}", new UTF8Encoding(false));
            Check.Equal("up-to-date", BundledDictionary.MergeNewKeys(app), "deleted word stays deleted");
            UpdateBundle(app, "{\"地図\": \"マップ\", \"悪いカット\": \"バッドカット\", \"ウィップ\": \"未完成品\"}");
            Check.Equal("added 1, replaced 0", BundledDictionary.MergeNewKeys(app), "next version");
            Check.Equal("{\n  \"地図\": \"譜面\",\n  \"ウィップ\": \"未完成品\"\n}\n", File.ReadAllText(InstalledDictionary, Encoding.UTF8), "only the new word");
            // 同梱から消えた語も覚えておき、また同梱されても戻さない
            UpdateBundle(app, "{\"地図\": \"マップ\"}");
            Check.Equal("up-to-date", BundledDictionary.MergeNewKeys(app), "word removed from the bundle");
            UpdateBundle(app, "{\"地図\": \"マップ\", \"悪いカット\": \"バッドカット\"}");
            Check.Equal("up-to-date", BundledDictionary.MergeNewKeys(app), "word bundled again");
            Check.Equal(BundledDictionary.Name, Settings.LoadDictionaryName(), "selection unchanged");
        }

        static void UpdateOverwrite(string app, params string[] keys) =>
            File.WriteAllLines(Path.Combine(app, "dictionaries", BundledDictionary.OverwriteName),
                               new[] { "# 置き換える語", "" }.Concat(keys), new UTF8Encoding(false));

        public static void BundledDictionaryOverwritesListedWordsOnce()
        {
            var app = BundledApp();
            Check.Equal("copied, selected", BundledDictionary.SetupOnce(app), "install");
            // 利用者が2語の訳を直した。次の版で配布側が「地図」の訳を直し、上書きを指定した（「技術」は指定しない）
            File.WriteAllText(InstalledDictionary, "{\"地図\": \"利用者\", \"技術\": \"利用者\"}", new UTF8Encoding(false));
            UpdateBundle(app, "{\"地図\": \"譜面\", \"技術\": \"テック\"}");
            UpdateOverwrite(app, "地図");
            Check.Equal("added 0, replaced 1", BundledDictionary.MergeNewKeys(app), "update");  // 「技術」は増えた語だが、利用者の辞書にある
            var words = Dictionary.Load(BundledDictionary.Name).Replacements;
            Check.Equal("譜面", words["地図"], "listed word replaced");
            Check.Equal("利用者", words["技術"], "unlisted word kept");
            // 利用者がまた直した：同じ版・同じ訳では戻さない
            File.WriteAllText(InstalledDictionary, "{\"地図\": \"利用者2\", \"技術\": \"利用者\"}", new UTF8Encoding(false));
            Check.Equal("up-to-date", BundledDictionary.MergeNewKeys(app), "same version");
            Check.Equal("利用者2", Dictionary.Load(BundledDictionary.Name).Replacements["地図"], "user's fix kept");
            // 配布側が訳をもう一度直した：もう一度置き換える
            UpdateBundle(app, "{\"地図\": \"マップ\", \"技術\": \"テック\"}");
            Check.Equal("added 0, replaced 1", BundledDictionary.MergeNewKeys(app), "changed again");
            Check.Equal("マップ", Dictionary.Load(BundledDictionary.Name).Replacements["地図"], "replaced again");
            // 消した語は戻さない
            File.WriteAllText(InstalledDictionary, "{\"技術\": \"利用者\"}", new UTF8Encoding(false));
            UpdateBundle(app, "{\"地図\": \"マップ2\", \"技術\": \"テック\"}");
            Check.Equal("added 0, replaced 0", BundledDictionary.MergeNewKeys(app), "deleted word");
            Check.True(!Dictionary.Load(BundledDictionary.Name).Replacements.ContainsKey("地図"), "not added back");
        }

        public static void BundledDictionaryKeepsProtectedWords()
        {
            var app = BundledApp();
            Check.Equal("copied, selected", BundledDictionary.SetupOnce(app), "install");
            File.WriteAllText(InstalledDictionary, "{\"地図\": \"利用者\"}", new UTF8Encoding(false));
            BundledDictionary.SaveProtected(new[] { "地図" });
            UpdateBundle(app, "{\"地図\": \"譜面\"}");
            UpdateOverwrite(app, "地図");
            Check.Equal("up-to-date", BundledDictionary.MergeNewKeys(app), "protected");
            Check.Equal("利用者", Dictionary.Load(BundledDictionary.Name).Replacements["地図"], "protected word kept");
            // 保護を外したら、その時の同梱の訳で置き換える
            BundledDictionary.SaveProtected(new string[0]);
            Check.Equal("added 0, replaced 1", BundledDictionary.MergeNewKeys(app), "unprotected");
            Check.Equal("譜面", Dictionary.Load(BundledDictionary.Name).Replacements["地図"], "replaced after unprotecting");
        }

        public static void BundledDictionaryMergeRefusesSettingsOfAnotherShape()
        {
            var app = BundledApp();
            UpdateBundle(app, "{\"地図\": \"マップ\", \"技術\": \"テック\"}");
            UpdateOverwrite(app, "地図", "書き間違い");
            Directory.CreateDirectory(AppEnv.DictionaryDir);
            foreach (var (key, value) in new[] {
                (BundledDictionary.KnownKeysSetting, "\"地図\""), (BundledDictionary.KnownKeysSetting, "[\"地図\", 1]"),
                (BundledDictionary.OverwrittenSetting, "[\"地図\"]"), (BundledDictionary.OverwrittenSetting, "{\"地図\": 1}"),
                (BundledDictionary.ProtectedSetting, "{\"地図\": true}") })
            {
                File.WriteAllText(InstalledDictionary, "{\"地図\": \"利用者\"}", new UTF8Encoding(false));
                var settings = "{\"" + key + "\": " + value + "}";
                File.WriteAllText(AppEnv.SettingsFile, settings, new UTF8Encoding(false));
                Check.Throws<IOException>(() => BundledDictionary.MergeNewKeys(app), key + " " + value);
                Check.Equal("{\"地図\": \"利用者\"}", File.ReadAllText(InstalledDictionary, Encoding.UTF8), "dictionary untouched: " + value);
                Check.Equal(settings, File.ReadAllText(AppEnv.SettingsFile, Encoding.UTF8), "settings untouched: " + value);
            }
            // 同梱の辞書に無い語はログ用の結果に出す（置き換えは続ける）
            File.Delete(AppEnv.SettingsFile);
            Check.Equal("added 1, replaced 1, not in the bundle: 書き間違い", BundledDictionary.MergeNewKeys(app), "unknown word noted");
        }

        public static void BundledDictionaryMergeWithoutRecordAddsMissingWords()
        {
            // この仕組みより前に入れた人（覚えが無い）：同梱の語のうち無いものを足し、ある語の訳は変えない
            var app = BundledApp();
            UpdateBundle(app, "{\"地図\": \"マップ\", \"悪いカット\": \"バッドカット\"}");
            Directory.CreateDirectory(AppEnv.DictionaryDir);
            File.WriteAllText(InstalledDictionary, "{\"地図\": \"譜面\"}", new UTF8Encoding(false));
            Check.Equal("added 1, replaced 0", BundledDictionary.MergeNewKeys(app), "first merge");
            Check.Equal("譜面", Dictionary.Load(BundledDictionary.Name).Replacements["地図"], "user's word kept");
            Check.Equal("バッドカット", Dictionary.Load(BundledDictionary.Name).Replacements["悪いカット"], "added");
        }

        public static void BundledDictionaryMergeLeavesOthersAlone()
        {
            // 辞書フォルダーにその辞書が無い（入れていない・消した）：作らない。設定も書かない
            var app = BundledApp();
            Check.Equal("no-user-copy", BundledDictionary.MergeNewKeys(app), "no user copy");
            Check.True(!File.Exists(InstalledDictionary) && !File.Exists(AppEnv.SettingsFile), "nothing written");
            // 同梱の辞書が無い exe（開発用のビルドなど）
            Check.Equal("no-bundle", BundledDictionary.MergeNewKeys(BundledApp(withDictionary: false) + "-none"), "no bundle");
            // 利用者の辞書が壊れている：書き換えず、覚えも書かない。起動はログに残すだけで続ける
            Directory.CreateDirectory(AppEnv.DictionaryDir);
            File.WriteAllText(InstalledDictionary, "{\"地図\": broken");
            Check.Throws<DictionaryException>(() => BundledDictionary.MergeNewKeys(app), "broken user dictionary");
            Check.Equal("{\"地図\": broken", File.ReadAllText(InstalledDictionary), "not replaced");
            Check.True(!File.Exists(AppEnv.SettingsFile), "not recorded");
            TinyHonyakuRouter.Program.MergeBundledDictionary(app);
            Check.True(File.ReadAllText(Log.FilePath).Contains("merge-dictionary: "), "logged");
            // 読めない設定は置き換えず、辞書も書き換えない
            File.WriteAllText(InstalledDictionary, "{}");
            Directory.CreateDirectory(AppEnv.SettingsDir);
            File.WriteAllText(AppEnv.SettingsFile, "{\"dictionary\": broken");
            Check.Throws<IOException>(() => BundledDictionary.MergeNewKeys(app), "unreadable settings");
            Check.Equal("{}", File.ReadAllText(InstalledDictionary), "dictionary untouched");
            Check.True(File.ReadAllText(AppEnv.SettingsFile).EndsWith("broken"), "settings not replaced");
        }

        /// <summary>ビルドした exe（csharp\out\TinyHonyakuRouter）を一時フォルダーに写し、--setup-startup を子プロセスで動かす。</summary>
        static (int Code, string Output) RunSetupStartup(string app, bool withDictionary)
        {
            var built = Path.Combine(Program.Repo, "csharp", "out", "TinyHonyakuRouter");
            foreach (var name in new[] { "TinyHonyakuRouter.exe", "TinyHonyakuRouter.exe.config", "Microsoft.Web.WebView2.Core.dll",
                                         "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll" })
                File.Copy(Path.Combine(built, name), Path.Combine(app, name), overwrite: true);
            var dictionaries = Path.Combine(app, "dictionaries");
            if (!withDictionary && Directory.Exists(dictionaries)) Directory.Delete(dictionaries, true);
            if (withDictionary && !File.Exists(Path.Combine(dictionaries, BundledDictionary.Name)))
            {
                Directory.CreateDirectory(dictionaries);
                File.WriteAllText(Path.Combine(dictionaries, BundledDictionary.Name), BundledText, new UTF8Encoding(false));
            }
            var info = new ProcessStartInfo(Path.Combine(app, "TinyHonyakuRouter.exe"), "--setup-startup")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = app,
            };
            using (var process = Process.Start(info))
            {
                var output = process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                if (!process.WaitForExit(60000)) { process.Kill(); throw new TimeoutException("--setup-startup"); }
                return (process.ExitCode, output.Trim());
            }
        }

        public static void SetupStartupExeAddsTheBundledDictionaryWithoutChangingItsResult()
        {
            var link = StartupDir();
            var app = BundledApp();
            var run = RunSetupStartup(app, withDictionary: true);
            Check.Equal(0, run.Code, "exit code");
            Check.Equal("registered", run.Output, "stdout");
            Check.True(File.Exists(link), "startup registered");
            Check.Equal(BundledDictionary.Name, Settings.LoadDictionaryName(), "selected");
            Check.Equal(true, Settings.Load().Get(WindowsStartup.SetupMarker), "startup recorded");
            Check.Equal(true, Settings.Load().Get(BundledDictionary.SetupMarker), "dictionary recorded");
            run = RunSetupStartup(app, withDictionary: true);
            Check.Equal(0, run.Code, "second install");
            Check.Equal("kept", run.Output, "second install stdout");
        }

        public static void SetupStartupExeKeepsNoneWhenSettingsExist()
        {
            // 設定がすでにある（上の試験は新規の導入）
            StartupDir();
            var app = BundledApp();
            Settings.Update("ui_language", "en");
            Check.Equal(0, RunSetupStartup(app, withDictionary: true).Code, "exit code");
            Check.True(Settings.LoadDictionaryName() == null, "not selected");
            Check.Equal(true, Settings.Load().Get(BundledDictionary.SetupMarker), "dictionary recorded");
            Check.True(File.Exists(InstalledDictionary), "added to the list");
        }

        public static void SetupStartupExeKeepsItsResultWhenTheDictionaryIsMissing()
        {
            var link = StartupDir();
            var app = BundledApp();
            var run = RunSetupStartup(app, withDictionary: false);
            Check.Equal(0, run.Code, "exit code");
            Check.Equal("registered", run.Output, "stdout");
            Check.True(File.Exists(link), "startup registered");
            Check.True(Settings.Load().Get("dictionary") == null && Settings.Load().Get(BundledDictionary.SetupMarker) == null, "not selected");
            Check.True(File.ReadAllText(Log.FilePath).Contains("setup-dictionary: "), "logged");
            // 設定に書けない（自動起動は 7）ときも、辞書の失敗で終了コードは変わらない
            File.Delete(AppEnv.SettingsFile);
            File.Delete(link);
            Directory.CreateDirectory(AppEnv.SettingsFile);
            var notRecorded = RunSetupStartup(app, withDictionary: true);
            Check.Equal(7, notRecorded.Code, "not recorded");
            Check.Equal("", notRecorded.Output, "no result on stdout");
            // 登録できない（6）ときも同じ
            Directory.Delete(AppEnv.SettingsFile);
            var startup = Path.GetDirectoryName(link);
            Directory.CreateDirectory(Path.GetDirectoryName(startup));
            if (Directory.Exists(startup)) Directory.Delete(startup, true);
            File.WriteAllText(startup, "");  // スタートアップフォルダーの場所がファイル
            var failed = RunSetupStartup(app, withDictionary: true);
            Check.Equal(6, failed.Code, "not registered");
            Check.Equal("", failed.Output, "no result on stdout (6)");
            Check.Equal(BundledDictionary.Name, Settings.LoadDictionaryName(), "the dictionary is still set up");
        }

        public static void TheRepositoryDictionaryLoads()
        {
            // 配る辞書（リポジトリの正本）がそのまま辞書として読めて、Beat Saber の用語に直す
            var app = BundledApp(withDictionary: false);
            Directory.CreateDirectory(Path.Combine(app, "dictionaries"));
            File.Copy(Path.Combine(Program.Repo, "dictionaries", BundledDictionary.Name), Path.Combine(app, "dictionaries", BundledDictionary.Name));
            Check.Equal("copied, selected", BundledDictionary.SetupOnce(app), "setup");
            var dictionary = Dictionary.Load(BundledDictionary.Name);
            Check.True(!dictionary.SourceTerms, "replaces the translation");
            Check.Equal("マップ", dictionary.Replacements["地図"], "地図");
            Check.Equal("バッドカット", dictionary.Replacements["悪いカット"], "悪いカット");
        }

        public static void BundledDictionaryDoesNotReplaceSettingsThatBecomeUnreadable()
        {
            // 確かめた後に読めなくなった（ほかのプログラムが開いている）ときも、設定を置き換えない
            BundledApp();
            Settings.Update("ui_language", "en");
            var before = File.ReadAllText(AppEnv.SettingsFile);
            using (new FileStream(AppEnv.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
                Check.Throws<IOException>(() => Settings.UpdateExisting(new JsonObject { ["dictionary"] = "x.json" }), "locked");
            Check.Equal(before, File.ReadAllText(AppEnv.SettingsFile), "kept");
            File.WriteAllText(AppEnv.SettingsFile, "[]");
            Check.Throws<IOException>(() => Settings.UpdateExisting(new JsonObject { ["dictionary"] = "x.json" }), "not an object");
            Check.Equal("[]", File.ReadAllText(AppEnv.SettingsFile), "not replaced");
        }
    }
}
