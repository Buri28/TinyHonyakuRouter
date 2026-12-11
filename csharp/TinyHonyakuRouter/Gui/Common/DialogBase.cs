// ダイアログの土台（DialogBase）と、ほかのアプリの依頼で出すウィンドウを手前に保つ Front。
// ダイアログそのものは Gui\Dialogs（もとの Python 版の GUI と同じ構成・配置・文言）。
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;

namespace TinyHonyakuRouter.Gui.Common
{
    /// <summary>ほかのアプリ（MyBeatSaberStats など）の依頼で出すウィンドウを、閉じるまでほかのウィンドウより手前に保つ。
    /// 依頼はフォーカスのあるほかのアプリから来るので、Windows は前に出す（Activate）のを止めることが多い。そのときはタスクバーのボタンを点滅させる。
    /// 一番上の設定（WS_EX_TOPMOST）は後から外れることがある（ユーザーの画面で、開いてしばらくしたダイアログから外れ、呼び出し元の後ろに
    /// 隠れていた。2026-12-10）。開いている間は確かめ、外れていたら付け直す。</summary>
    static class Front
    {
        const int GwlExStyle = -20, WsExTopmost = 0x8;
        const uint SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10;
        const uint FlashAll = 0x3, FlashUntilForeground = 0xC;
        static readonly IntPtr HwndTopmost = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        struct FlashInfo { public uint Size; public IntPtr Window; public uint Flags; public uint Count; public uint Timeout; }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FlashInfo info);

        /// <summary>一番上の設定が外れていないかを確かめる間隔（ミリ秒）。試験で短くする。</summary>
        public static int CheckInterval = 1000;
        /// <summary>点滅させた回数（試験用）。</summary>
        public static int Flashes;
        /// <summary>form が前面にあるか（試験で差し替える：試験を前面のコンソールから動かすと Activate が通ることがある）。</summary>
        public static Func<Form, bool> IsForeground = form => GetForegroundWindow() == form.Handle;

        /// <summary>実際のウィンドウに一番上の設定が付いているか（Form.TopMost は覚えている値で、外れても true のまま）。</summary>
        public static bool IsTopmost(Form form) =>
            form.IsHandleCreated && !form.IsDisposed && (GetWindowLong(form.Handle, GwlExStyle) & WsExTopmost) != 0;

        /// <summary>表示したばかりの form を手前に出し、閉じるまで一番上に保つ。前に出せなければ点滅させる。</summary>
        public static void Keep(Form form)
        {
            form.TopMost = true;
            Raise(form);
            form.Activate();
            Notify(form);
            var timer = new System.Windows.Forms.Timer { Interval = CheckInterval };
            timer.Tick += (s, e) =>
            {
                if (form.IsDisposed || !form.Visible || IsTopmost(form)) return;
                Log.Write($"window \"{form.Text}\" lost always-on-top; set again");
                Raise(form);
            };
            form.FormClosed += (s, e) => timer.Dispose();
            form.Disposed += (s, e) => timer.Dispose();  // 閉じずに破棄されたときも止める
            timer.Start();
        }

        /// <summary>前面に無ければタスクバーのボタンを点滅させる（前面に来るまで）。</summary>
        public static void Notify(Form form)
        {
            if (form.IsDisposed || !form.IsHandleCreated || IsForeground(form)) return;
            var info = new FlashInfo { Size = (uint)Marshal.SizeOf(typeof(FlashInfo)), Window = form.Handle, Flags = FlashAll | FlashUntilForeground };
            FlashWindowEx(ref info);
            Flashes++;
        }

        static void Raise(Form form)
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            SetWindowPos(form.Handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
    }

    /// <summary>ダイアログの共通の設定（Qt の QDialog：? ボタンなし、最小化・最大化なし）。</summary>
    class DialogBase : Form
    {
        public DialogBase()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowIcon = true;
            Icon = AppIcon.Icon;
            Theme.Apply(this);
        }

        /// <summary>中身の大きさに合わせる（Qt のダイアログは中身の推奨の大きさで開く）。minWidth は setMinimumWidth。</summary>
        protected void FitTo(TableLayoutPanel column, int minWidth = 0, Size? size = null)
        {
            column.Dock = DockStyle.Fill;
            Controls.Add(column);
            if (size != null)
            {
                ClientSize = Ui.S(size.Value.Width, size.Value.Height);
                return;
            }
            var width = Math.Max(Ui.S(minWidth), column.GetPreferredSize(Size.Empty).Width);
            // 幅を先に決め、折り返すラベルをその幅に合わせてから高さを測る
            ClientSize = new Size(width, ClientSize.Height);
            FitHeight(column);
            MinimumSize = new Size(Width - ClientSize.Width + Ui.S(minWidth), 0);
            Shown += (s, e) => FitHeight(column);
        }

        void FitHeight(TableLayoutPanel column)
        {
            for (var i = 0; i < 3; i++)
            {
                column.PerformLayout();
                var height = column.GetPreferredSize(new Size(ClientSize.Width, 0)).Height;
                if (height == ClientSize.Height) break;
                ClientSize = new Size(ClientSize.Width, height);
            }
        }
    }

    // ---- モデル管理
}
