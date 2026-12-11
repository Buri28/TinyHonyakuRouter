// C# 版 TinyHonyakuRouter の起動。メイン画面（トレイ・ホットキー・ポップアップ・モデル管理）を持ち、翻訳 API はその画面が始める。
//
// 起動引数：
//   --startup  自動起動。ウィンドウを出さずにトレイで動く。ほかに起動していても、そのウィンドウを出させない（Python 版の GUI と同じ）
//   --quit     動いている TinyHonyakuRouter（同じポート）を終了させて終わる
//   --setup-startup  MyBeatSaberStats・MapMemo の導入処理用。自動起動を1回だけ登録して終わる（SetupStartup）。
//                    Windows の表示言語が日本語なら、同梱の辞書も1回だけ写して選ぶ（BundledDictionary）
// ふつうの起動では、同梱の辞書に増えた語を利用者の辞書に足す（BundledDictionary.MergeNewKeys）。
using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Translation;

namespace TinyHonyakuRouter
{
    static class Program
    {
        /// <summary>終了コード：0 正常、3 設定の誤り（ポートの値など）、4 二重起動の確認に失敗。待ち受けのポートを使えないときは
        /// 画面に「起動失敗」と理由を出して動き続ける（Python 版の GUI と同じ）。</summary>
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // 画面の処理で思わぬ例外が出ても、ログに残して動き続ける（Python 版の Qt も、スロットの例外を出して続ける）
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log.Write("unhandled: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("unhandled (exiting): " + e.ExceptionObject);
            int port;
            try { port = AppEnv.ApiPort; }
            catch (InvalidOperationException error)
            {
                Log.Write(error.Message);
                return 3;
            }
            if (args.Contains("--quit"))
                return SingleInstance.NotifyExisting(SingleInstance.ServerName(port), "quit") ? 0 : 1;
            if (args.Length > 0 && args[0] == "--setup-startup") return SetupStartup();

            SingleInstance instance;
            try { instance = SingleInstance.Acquire(port, show: !args.Contains("--startup")); }
            catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException)
            {
                Log.Write("single instance: " + error.Message);
                return 4;
            }
            if (instance == null) return 0;  // ほかの TinyHonyakuRouter が動いている（そちらに知らせた）
            using (instance)
            {
                I18n.SetLanguage(I18n.Resolve(Settings.LoadUiLanguage()));
                MergeBundledDictionary(System.IO.Path.GetDirectoryName(Application.ExecutablePath));
                using (var app = new AppContext(port, instance, startup: args.Contains("--startup")))
                {
                    Application.Run(app);
                    return 0;
                }
            }
        }

        /// <summary>--setup-startup：MyBeatSaberStats・MapMemo の導入処理が呼ぶ。画面を出さずに
        /// 自動起動を1回だけ登録して終わる（WindowsStartup.SetupOnce）。結果（registered・kept）を標準出力に書く。
        /// 終了コード：0 成功、6 登録できなかった、7 登録したが記録できなかった（理由は標準エラー出力）。
        /// その後、同梱の辞書を扱う（SetupDictionary。結果と終了コードには影響しない）。</summary>
        static int SetupStartup()
        {
            // コンソールの無い exe の標準出力・標準エラー出力は ANSI のコードページになるので、UTF-8 で書く
            // （導入処理は UTF-8 で読む。日本語の OS のエラーの文が化けないように）。
            var utf8 = new System.Text.UTF8Encoding(false);
            using (var output = new System.IO.StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true })
            using (var errors = new System.IO.StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true })
            {
                int code;
                try
                {
                    var result = WindowsStartup.SetupOnce(Application.ExecutablePath);
                    Log.Write("setup-startup: " + result);
                    output.WriteLine(result);
                    code = 0;
                }
                catch (StartupRecordException error)
                {
                    Log.Write("setup-startup: registered, not recorded: " + error.Message);
                    errors.WriteLine(error.Message);
                    code = 7;
                }
                catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException
                                              || error is System.Runtime.InteropServices.COMException || error is ArgumentException)
                {
                    Log.Write("setup-startup: " + error.Message);
                    errors.WriteLine(error.Message);
                    code = 6;
                }
                SetupDictionary(System.IO.Path.GetDirectoryName(Application.ExecutablePath));
                return code;
            }
        }

        /// <summary>起動のとき、同梱の辞書に増えた語を利用者の辞書に足す（BundledDictionary.MergeNewKeys）。
        /// 失敗してもログに残すだけで、起動は続ける。</summary>
        internal static void MergeBundledDictionary(string exeFolder)
        {
            try { Log.Write("merge-dictionary: " + BundledDictionary.MergeNewKeys(exeFolder)); }
            catch (Exception error) { Log.Write("merge-dictionary: " + error.Message); }
        }

        /// <summary>--setup-startup の中で、自動起動とは別に同梱の辞書を一度だけ写して選ぶ（BundledDictionary.SetupOnce）。
        /// 失敗してもログに残すだけで、自動起動の結果（標準出力・終了コード）は変えない。</summary>
        internal static void SetupDictionary(string exeFolder)
        {
            try { Log.Write("setup-dictionary: " + BundledDictionary.SetupOnce(exeFolder)); }
            catch (Exception error) { Log.Write("setup-dictionary: " + error.Message); }
        }
    }

    /// <summary>見えないウィンドウ（WebView2 の親）とメイン画面（翻訳 API・トレイ・ホットキー）を持つ。</summary>
    sealed class AppContext : ApplicationContext
    {
        readonly Form host;
        readonly Gui.MainWindow window;
        bool quitting;

        public AppContext(int port, SingleInstance instance, bool startup)
        {
            host = new Form { ShowInTaskbar = false, Text = "TinyHonyakuRouter", FormBorderStyle = FormBorderStyle.None, Size = new Size(1, 1) };
            host.CreateControl();
            var handle = host.Handle;  // 表示せずにウィンドウを作る（WebView2 の親）
            BuiltinHost.Initialize(host);
            // auto の判定で、かなも漢字も無い文の言語を CLD2 に聞く（依頼のスレッドから。画面のスレッドからは聞かない）
            Language.Cld2 = text => BuiltinHost.Instance?.Detect(text);
            window = new Gui.MainWindow(port);
            window.QuitRequested += Quit;
            instance.QuitRequested += () => Post(Quit);
            instance.ShowRequested += () =>
            {
                Log.Write("another launch asked to show the window");
                Post(window.Restore);
            };
            if (!startup) window.Show();
        }

        void Post(Action action)
        {
            // 終了の途中（画面を閉じた後）に届いた知らせは無視する。
            try { if (!window.IsDisposed && window.IsHandleCreated) window.BeginInvoke(action); }
            catch (InvalidOperationException) { }  // ObjectDisposedException も含む
        }

        void Quit()
        {
            if (quitting) return;
            quitting = true;
            Log.Write("quit");
            window.Shutdown();
            BuiltinHost.Instance?.Shutdown();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                window.Dispose();
                host.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
