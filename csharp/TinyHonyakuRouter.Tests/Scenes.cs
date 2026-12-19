// 画面確認の起動役：TinyHonyakuRouter.Tests.exe --scenes <出力フォルダ> <ja|en>
// 本物の QuickPopup・トレイのメニューを開き、PrintWindow でそのウィンドウを撮る（ホットキーの経路は Ctrl+C を送り、
// トレイの「クリップボードを翻訳」は利用者のクリップボードを読むので、文字の取得と翻訳だけを差し替える）。
// 見えないデスクトップで動かす（Main が自分を見えないデスクトップで起動し直す）。
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui;
using TinyHonyakuRouter.Gui.Quick;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    static class Scenes
    {
        [DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, int flags);

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        static void Pump(double seconds)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(10); }
        }

        static void Shot(IntPtr hwnd, string path)
        {
            GetWindowRect(hwnd, out var r);
            using (var image = new Bitmap(r.Right - r.Left, r.Bottom - r.Top, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(image))
                {
                    var hdc = g.GetHdc();
                    PrintWindow(hwnd, hdc, 2);  // PW_RENDERFULLCONTENT
                    g.ReleaseHdc(hdc);
                }
                image.Save(path, ImageFormat.Png);
            }
            Console.WriteLine($"shot {path} {r.Right - r.Left}x{r.Bottom - r.Top}");
        }

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        public static int Run(string outDir, string language)
        {
            // 試験と同じく一時フォルダだけを使う（利用者の設定・キャッシュには触れない）
            using (new EnvScope()) return Capture(outDir, language);
        }

        static int Capture(string outDir, string language)
        {
            SetProcessDPIAware();  // 本体の app.manifest と同じ（システムの DPI）。試験の exe は宣言していない
            Directory.CreateDirectory(outDir);
            I18n.SetLanguage(language);
            MainWindow.StartOnCreate = false;
            // スタートアップの登録は一時フォルダで見る（未登録。利用者のスタートアップフォルダーは見ない）
            WindowsStartup.ShortcutPath = () => Path.Combine(EnvScope.Current.Root, "startup", WindowsStartup.ShortcutName);
            NativeInput.Register = (hwnd, mods, vk) => 0;  // 利用者のホットキーを取らない
            NativeInput.Unregister = hwnd => { };
            NativeInput.State = () => null;  // 外のクリックで閉じない
            // 画面の色を選んで撮る（THR_SCENE_THEME=明るさ:アクセント色。例 light:#3366cc。EnvScope が TINYHONYAKUROUTER_ の変数を消すので別の名前）。
            // THR_SCENE_THEME2 を付けると、訳文のウィンドウを出したまま色を変えて popup-recolored.png も撮る
            var theme = Environment.GetEnvironmentVariable("THR_SCENE_THEME")?.Split(':');
            if (theme?.Length == 2) Gui.Common.Theme.Set(theme[0], theme[1]);
            var window = new MainWindow(0);
            var quick = window.Quick;
            var area = Screen.PrimaryScreen.WorkingArea;
            var anchor = new Point(area.Left + 200, area.Top + 200);
            quick.Cursor = () => anchor;
            var english = "The quick brown fox jumps over the lazy dog. Local translation runs on this PC.";
            var japanese = "素早い茶色のキツネが怠け者の犬を飛び越えます。ローカル翻訳はこのPC上で実行されます。";
            quick.ReadClipboard = () => english;
            quick.Translate = request => (200, new JsonObject
            {
                ["translation"] = japanese, ["engine"] = "builtin", ["model"] = "bergamot-en-ja", ["source"] = "en", ["cached"] = false,
            });
            // 訳文
            quick.FromClipboard();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!(quick.Popup != null && quick.Popup.Visible && quick.Popup.ShowsText) && DateTime.UtcNow < deadline) Pump(0.05);
            Pump(0.5);
            Shot(quick.Popup.Handle, Path.Combine(outDir, "popup.png"));
            var theme2 = Environment.GetEnvironmentVariable("THR_SCENE_THEME2")?.Split(':');
            if (theme2?.Length == 2)
            {
                Gui.Common.Theme.Set(theme2[0], theme2[1]);
                Pump(0.5);
                Shot(quick.Popup.Handle, Path.Combine(outDir, "popup-recolored.png"));
            }
            // 文字が無いとき（1行の文）
            quick.Popup.Close();
            quick.ReadClipboard = () => "";
            quick.FromClipboard();
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (!(quick.Popup.Visible && !quick.Popup.ShowsText) && DateTime.UtcNow < deadline) Pump(0.05);
            Pump(0.5);
            Shot(quick.Popup.Handle, Path.Combine(outDir, "popupmsg.png"));
            quick.Popup.Close();
            // MTranServer につながらないとき（API の文を、画面の文に置き換えて出す）
            quick.ReadClipboard = () => english;
            quick.Translate = request => (502, new JsonObject
            {
                ["error"] = "MTranServer is not reachable at 127.0.0.1:8989. Start it or check TINYHONYAKUROUTER_MTRAN_URL",
            });
            quick.FromClipboard();
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (!(quick.Popup.Visible && quick.Popup.Message.Text != I18n.Tr("quick.translating")) && DateTime.UtcNow < deadline) Pump(0.05);
            Pump(0.5);
            Shot(quick.Popup.Handle, Path.Combine(outDir, "popuperror.png"));
            quick.Popup.Close();
            // トレイのメニュー
            window.TrayMenu.Show(anchor);
            Pump(0.8);
            Shot(window.TrayMenu.Handle, Path.Combine(outDir, "tray.png"));
            window.TrayMenu.Close();
            // 新しい版があるとき（メニューの先頭に更新の項目が出る）
            MainWindow.FindUpdate = cancel => new UpdateRelease { Version = new Version(9, 8, 7), Page = AppUpdate.Repository + "/releases" };
            window.CheckForUpdate(null);
            Pump(1);
            window.TrayMenu.Show(anchor);
            Pump(0.8);
            Shot(window.TrayMenu.Handle, Path.Combine(outDir, "trayupdate.png"));
            window.TrayMenu.Close();
            window.Shutdown();
            window.Dispose();
            return 0;
        }
    }
}
