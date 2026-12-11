// 画面の小さな部品：進捗バー・単位付きの数値欄・折り返すラベル・幅を合わせるコンボボックスと枠。
using System;
using System.Drawing;
using System.Windows.Forms;

namespace TinyHonyakuRouter.Gui.Common
{
    /// <summary>細い進捗バー（Qt の windows11 スタイルの QProgressBar と同じく、文字を出さない線）。Maximum が 0 なら動き続ける表示。</summary>
    sealed class Bar : Control
    {
        int maximum = 1000, value;
        readonly Timer timer = new Timer { Interval = 30 };
        int phase;

        public Bar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                     | ControlStyles.ResizeRedraw, true);
            Height = Ui.S(6);
            timer.Tick += (s, e) => { phase = (phase + 2) % 200; Invalidate(); };
        }

        public int Maximum
        {
            get => maximum;
            set
            {
                maximum = Math.Max(0, value);
                timer.Enabled = maximum == 0 && Visible;
                Invalidate();
            }
        }

        public int Value
        {
            get => value;
            set { this.value = Math.Max(0, Math.Min(value, Math.Max(maximum, 0))); Invalidate(); }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            timer.Enabled = maximum == 0 && Visible;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Window);
            var track = new Rectangle(0, Height / 2 - 1, Width, 2);
            using (var brush = new SolidBrush(Theme.Dark ? Color.FromArgb(160, 160, 160) : Color.FromArgb(128, 128, 128)))
                g.FillRectangle(brush, track);
            var bar = new Rectangle(0, Height / 2 - 2, 0, 4);
            if (maximum == 0)
            {
                var span = Width / 4;
                bar.X = (int)((long)(Width + span) * phase / 200) - span;
                bar.Width = span;
            }
            else bar.Width = (int)((long)Width * value / Math.Max(1, maximum));
            if (bar.Width > 0)
                using (var brush = new SolidBrush(Theme.Accent)) g.FillRectangle(brush, bar);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>単位を付けて出す数値欄（QSpinBox の setSuffix）。</summary>
    sealed class SuffixSpin : NumericUpDown
    {
        public string Suffix = "";

        // Value を読むと、打ちかけの文字があれば ValidateEditText が呼ばれる。ここで文字を書き換えるときは「打ちかけ」の印を
        // 先に消す（消さないと Value → ValidateEditText → UpdateEditText → Value … と呼び合って止まらない）。
        protected override void UpdateEditText()
        {
            UserEdit = false;
            ChangingText = true;
            Text = ((int)Value).ToString(System.Globalization.CultureInfo.InvariantCulture) + Suffix;
        }

        protected override void ValidateEditText()
        {
            var text = Text.EndsWith(Suffix) ? Text.Substring(0, Text.Length - Suffix.Length) : Text;
            UserEdit = false;
            if (decimal.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number))
                Value = Math.Max(Minimum, Math.Min(Maximum, Math.Round(number)));
            UpdateEditText();
        }
    }

    /// <summary>折り返すラベル（QLabel の setWordWrap）。表（TableLayoutPanel）が渡す幅で折り返して高さを決める。
    /// 幅の指定が無いときは MaximumSize の幅、それも無ければ 300 px × DPI までの幅で測る（Qt の折り返すラベルの推奨の幅と同じく、
    /// 長い文でダイアログを広げない）。</summary>
    sealed class WrapLabel : Label
    {
        const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

        public WrapLabel()
        {
            AutoSize = false;
            UseMnemonic = false;
            Margin = new Padding(0);
        }

        public override Size GetPreferredSize(Size proposed)
        {
            var width = proposed.Width > 1 && proposed.Width < 1 << 20 ? proposed.Width : 0;
            // 表は幅を渡さずに測るので、一度置かれた後は今の幅（列の幅）で折り返す。幅が変わると OnSizeChanged で測り直させる
            if (width == 0 && placed && Width > 1) width = Width;
            if (MaximumSize.Width > 0) width = width > 0 ? Math.Min(width, MaximumSize.Width) : MaximumSize.Width;
            if (string.IsNullOrEmpty(Text)) return new Size(width, 0);
            if (width <= 0)
            {
                var natural = TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix);
                width = Math.Min(natural.Width + Padding.Horizontal, Ui.S(300));
            }
            var size = TextRenderer.MeasureText(Text, Font, new Size(Math.Max(1, width - Padding.Horizontal), int.MaxValue), Flags);
            return new Size(width, size.Height + Padding.Vertical);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var back = new SolidBrush(BackColor)) e.Graphics.FillRectangle(back, ClientRectangle);
            var box = new Rectangle(Padding.Left, Padding.Top, Width - Padding.Horizontal, Height - Padding.Vertical);
            TextRenderer.DrawText(e.Graphics, Text, Font, box, ForeColor, Flags);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            FitHeight();
            Invalidate();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            FitHeight();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            var widthChanged = Width != lastWidth;
            lastWidth = Width;
            if (Parent != null && Width > 1) placed = true;
            base.OnSizeChanged(e);
            if (widthChanged) FitHeight();  // 幅が変わると行の数が変わる
            Invalidate();
        }

        /// <summary>表（TableLayoutPanel）は AutoSize でない部品の指定の高さで行を決めるので、今の幅で折り返した高さを指定する。</summary>
        void FitHeight()
        {
            if (fitting) return;
            fitting = true;
            try
            {
                var height = GetPreferredSize(new Size(Width > 1 ? Width : 0, 0)).Height;
                if (Height != height)
                {
                    Height = height;
                    Parent?.PerformLayout();
                }
            }
            finally { fitting = false; }
        }

        bool fitting;

        int lastWidth;
        bool placed;
    }

    /// <summary>プルダウン。表（TableLayoutPanel）に、自分で描く高さ（ItemHeight + 6）を推奨の高さとして返す
    /// （WinForms は文字の高さで答え、行が低くなって次の行に重なる）。</summary>
    sealed class FitCombo : ComboBox
    {
        public FitCombo()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            AutoSize = true;  // 表に推奨の高さ（下の GetPreferredSize）を聞かせる
        }

        public override Size GetPreferredSize(Size proposed)
        {
            var size = base.GetPreferredSize(proposed);
            var drawn = DrawMode == DrawMode.OwnerDrawFixed ? ItemHeight + 6 : 0;
            return new Size(size.Width, Math.Max(Math.Max(size.Height, drawn), MinimumSize.Height));
        }
    }

    /// <summary>枠（QGroupBox）。中身（1つの表）の高さを、渡された幅で折り返したときの高さで決める。</summary>
    sealed class FitGroup : GroupBox
    {
        public FitGroup()
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(Ui.S(9));
        }

        // 題名の無い枠（QGroupBox() と同じ）は、上の線を題名の高さの半分だけ下げない（中身の上の余白も左右と同じ）
        public override Rectangle DisplayRectangle
        {
            get
            {
                if (Text.Length > 0) return base.DisplayRectangle;
                var size = ClientSize;
                return new Rectangle(Padding.Left, Padding.Top,
                    Math.Max(size.Width - Padding.Horizontal, 0), Math.Max(size.Height - Padding.Vertical, 0));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Text.Length > 0 || !Application.RenderWithVisualStyles || Width < 10 || Height < 10) { base.OnPaint(e); return; }
            using (var back = new SolidBrush(BackColor)) e.Graphics.FillRectangle(back, ClientRectangle);
            System.Windows.Forms.VisualStyles.GroupBoxState state = Enabled
                ? System.Windows.Forms.VisualStyles.GroupBoxState.Normal : System.Windows.Forms.VisualStyles.GroupBoxState.Disabled;
            GroupBoxRenderer.DrawGroupBox(e.Graphics, ClientRectangle, state);
        }

        public override Size GetPreferredSize(Size proposed)
        {
            if (Controls.Count == 0) return base.GetPreferredSize(proposed);
            var content = Controls[0];
            var display = DisplayRectangle;
            var chrome = new Size(Width - display.Width, Height - display.Height);
            var width = proposed.Width > 1 && proposed.Width < 1 << 20 ? proposed.Width
                : content.GetPreferredSize(Size.Empty).Width + chrome.Width;
            var height = content.GetPreferredSize(new Size(Math.Max(1, width - chrome.Width), 0)).Height + chrome.Height;
            return new Size(width, height);
        }
    }
}
