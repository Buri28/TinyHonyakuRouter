// ホットキー翻訳・「クリップボードを翻訳」の訳文を出す、カーソルのそばの小さなウィンドウ。
using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui.Common;

namespace TinyHonyakuRouter.Gui.Quick
{
    /// <summary>訳文のウィンドウ（Python 版の QuickPopup）。枠の無い常に手前の小さなウィンドウ。Esc・「閉じる」・外のクリック
    /// （ウィンドウが非アクティブになる）で閉じる。</summary>
    sealed class QuickPopup : Form
    {
        public readonly Label Message;
        public readonly TextBox Body;
        public readonly Label Info;
        public readonly Button CopyButton, CloseButton;
        readonly TableLayoutPanel column;
        readonly System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer { Interval = 50 };
        public new Point Anchor;
        bool wasActive;
        (bool Pressed, bool Escape) inputBefore = (true, true);
        public event Action Closed2;
        const int MaxWidth = 480;

        public QuickPopup()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.Font;
            Theme.Apply(this);
            Padding = new Padding(1);  // QFrame.Box の線
            column = Ui.Column(new Padding(Ui.S(10), Ui.S(8), Ui.S(10), Ui.S(8)));  // Qt の setContentsMargins(10, 8, 10, 8)
            Message = Ui.Wrapping();
            Ui.Add(column, Message);
            Body = new TextBox
            {
                Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, WordWrap = true, ScrollBars = ScrollBars.None,
                BackColor = Theme.Field, ForeColor = Theme.Text, TabStop = true,
            };
            // Qt の文書の余白（4 px）と setCursorWidth(0)（読むだけ：点滅するキャレットを出さない。選択はできる）
            Body.HandleCreated += (s, e) => SendMessage(Body.Handle, 0xD3, (IntPtr)3, (IntPtr)(TextMargin | (TextMargin << 16)));  // EM_SETMARGINS
            Body.GotFocus += (s, e) => HideCaret(Body.Handle);
            Body.MouseUp += (s, e) => HideCaret(Body.Handle);
            Body.KeyUp += (s, e) => HideCaret(Body.Handle);
            Ui.Add(column, Body);
            Info = Ui.Wrapping();
            Info.Tag = "dim";
            Info.ForeColor = Theme.Dim;
            Info.Font = new Font(Theme.Font.FontFamily, Math.Max(Theme.Font.SizeInPoints - 1, 7));
            Ui.Add(column, Info);
            CopyButton = Ui.Button("", (s, e) => Copy());
            CloseButton = Ui.Button("", (s, e) => Close());
            Ui.Add(column, Ui.Row(null, CopyButton, CloseButton));
            column.Dock = DockStyle.Fill;
            column.AutoSize = false;
            Controls.Add(column);
            Body.BackColor = Theme.Field;
            Theme.Changed += Recolor;
            watch.Tick += (s, e) => WatchInput();
            Retranslate();
        }

        public void Retranslate()
        {
            Text = I18n.Tr("quick.title");
            CopyButton.Text = I18n.Tr("quick.copy");
            CloseButton.Text = I18n.Tr("quick.close");
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x80;  // WS_EX_TOOLWINDOW（タスクバー・Alt+Tab に出さない。Qt の Qt.Tool）
                return p;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        // 出す中身（訳文か、1行の文か）。Control.Visible はウィンドウを出す前は常に false なので、大きさを決めるのに使えない。
        bool showsText;

        public bool ShowsText => showsText;

        /// <summary>状態かエラーの1行だけ（翻訳中・文字が無い・API のエラー）。</summary>
        public void ShowMessage(string text)
        {
            Message.Text = text;
            showsText = false;
            Message.Visible = true;
            Body.Visible = false;
            Body.Text = "";
            Info.Visible = false;
            CopyButton.Visible = false;
            Place();
        }

        public void ShowResult(string translation, string info)
        {
            showsText = true;
            Message.Visible = false;
            Body.Text = (translation ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            Body.Visible = true;
            Info.Text = info;
            Info.Visible = true;
            CopyButton.Visible = true;
            Place();
            Body.Select(0, 0);
            Body.Focus();
        }

        public void Copy()
        {
            try { WriteClipboard(Body.Text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine)); }
            catch (ExternalException) { }
        }

        /// <summary>試験で差し替える（利用者のクリップボードに触れない）。</summary>
        public static Action<string> WriteClipboard = text => Clipboard.SetText(text);

        public Func<Rectangle> AvailableArea;

        /// <summary>依頼した時のカーソルがある画面の作業領域。</summary>
        public Rectangle Available() => AvailableArea?.Invoke() ?? Screen.FromPoint(Anchor).WorkingArea;

        int ButtonsWidth() => CopyButton.GetPreferredSize(Size.Empty).Width + CloseButton.GetPreferredSize(Size.Empty).Width + Scale(12);

        // デスクトップの DPI（Ui.S）。Form.DeviceDpi は .NET Framework では PerMonitorV2 でない限り 96 のままで、幅の上限が狭くなった
        static int Scale(int value) => Ui.S(value);

        int TextHeight(string text, int width)
        {
            if (width <= 0) return 0;
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;
            var size = TextRenderer.MeasureText(text.Length == 0 ? " " : text + (text.EndsWith("\n") ? " " : ""), Body.Font, new Size(width, int.MaxValue), flags);
            return size.Height;
        }

        int ScrollbarWidth => SystemInformation.VerticalScrollBarWidth;

        /// <summary>place：中身に合わせ（幅は 480 px まで、高さは作業領域の半分まで）、カーソルのそば（右下。はみ出すときは反対側）に、
        /// 作業領域に収めて出す。</summary>
        public void Place()
        {
            var area = Available();
            var margins = column.Padding;
            var chrome = margins.Horizontal + Padding.Horizontal;
            var maxW = Math.Max(Scale(200), Math.Min(Scale(MaxWidth), area.Width - 16));
            var maxH = Math.Max(Scale(120), area.Height / 2);
            var minW = Math.Min(maxW, Math.Max(Scale(240), ButtonsWidth() + chrome));
            int width;
            Body.ScrollBars = ScrollBars.None;
            if (!showsText)
            {
                var lines = (Message.Text ?? "").Replace("\r\n", "\n").Split('\n');
                var natural = lines.Max(line => TextRenderer.MeasureText(line, Message.Font, Size.Empty, TextFormatFlags.NoPadding).Width) + 4;
                width = Math.Max(minW, Math.Min(maxW, natural + chrome));
                Size = new Size(width, Height);
                ApplyWidth(width);
                var height = Math.Min(maxH, PreferredHeight(width));
                Size = new Size(width, height);
            }
            else
            {
                var text = Body.Text;
                var natural = text.Replace("\r\n", "\n").Split('\n')
                    .Max(line => TextRenderer.MeasureText(line.Length == 0 ? " " : line, Body.Font, Size.Empty, TextFormatFlags.NoPadding).Width) + Scale(10) + 2 * TextMargin;
                width = Math.Max(minW, Math.Min(maxW, natural + chrome));
                var textH = TextHeight(text, width - chrome - Scale(6) - 2 * TextMargin) + Scale(4);
                Body.Height = textH;
                ApplyWidth(width);
                if (PreferredHeight(width) > maxH)
                {
                    // スクロールする：スクロールバーの分の幅を取って測り直す
                    width = Math.Max(minW, Math.Min(maxW, natural + ScrollbarWidth + chrome));
                    textH = TextHeight(text, width - chrome - Scale(6) - 2 * TextMargin - ScrollbarWidth) + Scale(4);
                    Body.Height = textH;
                    ApplyWidth(width);
                    var over = PreferredHeight(width) - maxH;
                    if (over > 0)
                    {
                        Body.Height = Math.Max(Scale(48), textH - over);
                        Body.ScrollBars = ScrollBars.Vertical;
                    }
                }
                var height = Math.Min(maxH, PreferredHeight(width));
                Size = new Size(width, height);
            }
            Location = Position(Width, Height, area);
        }

        void ApplyWidth(int width)
        {
            Width = width;
            var inner = width - Padding.Horizontal - column.Padding.Horizontal;
            Message.MaximumSize = new Size(Math.Max(20, inner), 0);
            Info.MaximumSize = new Size(Math.Max(20, inner), 0);
            // 隠していたラベルを出し直すと、表は高さを測り直さない（高さ 0 のまま文が出なかった）。今の幅で決める
            foreach (var label in new Label[] { Message, Info })
                label.Height = label.GetPreferredSize(new Size(Math.Max(20, inner), 0)).Height;
            column.PerformLayout();
        }

        static int TextMargin => Ui.S(4);

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool HideCaret(IntPtr hwnd);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Qt の QFrame.Box の枠と Windows 11 の丸い角（DWMWA_WINDOW_CORNER_PREFERENCE = 角を丸める、DWMWA_BORDER_COLOR）
            var round = 2;
            DwmSetWindowAttribute(Handle, 33, ref round, 4);
            BorderColor();
        }

        void BorderColor()
        {
            var color = ColorTranslator.ToWin32(Theme.Border);
            DwmSetWindowAttribute(Handle, 34, ref color, 4);
        }

        int PreferredHeight(int width)
        {
            column.PerformLayout();
            var rows = column.Controls.Cast<Control>().Where(c => c == Message ? !showsText : c == Body || c == Info ? showsText : true).ToList();
            var height = column.Padding.Vertical + Padding.Vertical;
            foreach (var control in rows)
            {
                // 行の間は表と同じく各行の上の余白（ボタンの行は文字の行より広い）
                var h = control == Body ? Body.Height : control.GetPreferredSize(new Size(width, 0)).Height;
                height += h + control.Margin.Top;
            }
            return height;
        }

        /// <summary>position：アンカーの右下。作業領域から出るときは反対側。</summary>
        public Point Position(int width, int height, Rectangle area)
        {
            int x = Anchor.X + 12, y = Anchor.Y + 16;
            if (x + width > area.Right) x = Anchor.X - 12 - width;
            if (y + height > area.Bottom) y = Anchor.Y - 16 - height;
            x = Math.Max(area.Left, Math.Min(x, area.Right - width));
            y = Math.Max(area.Top, Math.Min(y, area.Bottom - height));
            return new Point(x, y);
        }

        /// <summary>依頼した時の位置で出す。アクティブにならなければ前面に出す（Esc と外のクリックで閉じられるように）。</summary>
        public void OpenAt(Point anchor)
        {
            Anchor = anchor;
            wasActive = false;
            Place();
            Show();
            if (IsHandleCreated) NativeInput.EnableWindow(Handle, true);
            BringToFront();
            Activate();
            var timer = new System.Windows.Forms.Timer { Interval = 150 };
            timer.Tick += (s, e) =>
            {
                timer.Dispose();
                if (Visible && ActiveForm != this) NativeInput.ForceActivate(Handle);
            };
            timer.Start();
            inputBefore = NativeInput.State() ?? (true, true);  // 開く前から押されていたものは数えない
            watch.Start();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (Visible) wasActive = true;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // 外のクリック（ほかのアプリへの切り替え）。訳文の右クリックのメニューでは非アクティブにならない。
            if (Visible && wasActive) BeginInvoke(new Action(() => { if (Visible && ActiveForm != this) Close(); }));
        }

        /// <summary>watch_input：Windows がアクティブにしなかった場合のため、新しく押されたマウスボタンがウィンドウの外か、
        /// Esc が新しく押されたら閉じる。カーソルが読めない（別のデスクトップが表示中）ときは見ない。</summary>
        public void WatchInput()
        {
            var state = NativeInput.State();
            if (state == null) return;
            var newPress = state.Value.Pressed && !inputBefore.Pressed;
            var newEscape = state.Value.Escape && !inputBefore.Escape;
            inputBefore = state.Value;
            if (!Visible || NativeInput.MenuOpen()) return;  // 訳文の右クリックのメニューはウィンドウの外にはみ出すことがある
            if (newEscape || (newPress && !Bounds.Contains(NativeInput.CursorPosition()))) Close();
        }

        /// <summary>閉じても破棄しない（同じウィンドウを使い回す）。</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            watch.Stop();
            if (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None)
            {
                e.Cancel = true;
                Hide();
                Owner = null;
                Closed2?.Invoke();
                return;
            }
            base.OnFormClosing(e);
        }

        public new void Close()
        {
            if (!Visible) return;
            watch.Stop();
            Hide();
            Owner = null;  // 持ち主のダイアログが破棄されるとき、一緒に破棄されないように
            Closed2?.Invoke();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                watch.Dispose();
                Theme.Changed -= Recolor;
            }
            base.Dispose(disposing);
        }

        /// <summary>画面の色を選び直したとき：訳文の欄の地（Theme は枠の無い読むだけの欄を背景の色にする）と、ウィンドウの枠の色。</summary>
        void Recolor()
        {
            Body.BackColor = Theme.Field;
            if (IsHandleCreated) BorderColor();
            Invalidate();
        }
    }
}
