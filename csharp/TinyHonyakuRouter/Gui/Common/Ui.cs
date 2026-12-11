// 画面の並べ方と部品の作り方（Qt の QVBoxLayout・QHBoxLayout・QFormLayout に当たるもの）。
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TinyHonyakuRouter.Gui.Common
{
    /// <summary>Qt のレイアウトに当たる並べ方。余白とすき間は Qt の既定（9・6。DPI に合わせて広げる）。</summary>
    static class Ui
    {
        static float? scale;

        /// <summary>画面の拡大率（96 DPI を 1）。プロセスは DPI を認識する（app.manifest）ので、寸法は自分で拡大する。</summary>
        public static float Scale
        {
            get
            {
                if (scale == null)
                    using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
                return scale.Value;
            }
        }

        public static int S(int pixels) => (int)Math.Round(pixels * Scale);

        public static Size S(int width, int height) => new Size(S(width), S(height));

        public static int Margin => S(9);
        public static int Spacing => S(6);

        /// <summary>縦に並べる（QVBoxLayout）。stretch の行は残りの高さを分ける。</summary>
        public static TableLayoutPanel Column(Padding? margin = null)
        {
            var panel = new TableLayoutPanel
            {
                ColumnCount = 1, RowCount = 0, Dock = DockStyle.Fill, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = margin ?? new Padding(Margin), Margin = new Padding(0),
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }

        public static T Add<T>(TableLayoutPanel column, T control, float stretch = 0) where T : Control
        {
            column.RowCount++;
            column.RowStyles.Add(stretch > 0 ? new RowStyle(SizeType.Percent, stretch) : new RowStyle(SizeType.AutoSize));
            // 文字だけの行の間は狭く、ボタン・入力欄の前は広く（Qt の windows11 スタイルの見た目の間隔）
            control.Margin = new Padding(0, column.RowCount == 1 ? 0 : control is Label || control is TextBox t && t.BorderStyle == BorderStyle.None ? Spacing : S(9), 0, 0);
            if (control is WrapLabel) control.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            else if (control.Dock == DockStyle.None) control.Dock = DockStyle.Fill;
            column.Controls.Add(control, 0, column.RowCount - 1);
            return control;
        }

        /// <summary>横に並べる（QHBoxLayout）。null は伸びる空き（addStretch）。stretch の列は残りの幅を分ける。</summary>
        public static TableLayoutPanel Row(params object[] items)
        {
            var panel = new TableLayoutPanel
            {
                RowCount = 1, ColumnCount = 0, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0),
            };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var first = true;
            foreach (var item in items)
            {
                panel.ColumnCount++;
                var index = panel.ColumnCount - 1;
                if (item == null)
                {
                    panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    panel.Controls.Add(new Panel { Size = new Size(0, 0), Margin = new Padding(0) }, index, 0);
                    continue;
                }
                var (control, stretch) = item is Stretch s ? (s.Control, s.Factor) : ((Control)item, 0f);
                panel.ColumnStyles.Add(stretch > 0 ? new ColumnStyle(SizeType.Percent, stretch * 100) : new ColumnStyle(SizeType.AutoSize));
                control.Margin = new Padding(first ? 0 : Spacing, 0, 0, 0);
                control.Anchor = stretch > 0 ? AnchorStyles.Left | AnchorStyles.Right : AnchorStyles.Left;
                if (control is Label) control.Anchor |= AnchorStyles.Top | AnchorStyles.Bottom;
                panel.Controls.Add(control, index, 0);
                first = false;
            }
            return panel;
        }

        public sealed class Stretch
        {
            public Control Control;
            public float Factor;
        }

        public static Stretch Grow(Control control, float factor = 1) => new Stretch { Control = control, Factor = factor };

        /// <summary>見出しと欄を2列に並べる（QFormLayout）。</summary>
        public static TableLayoutPanel Form()
        {
            var panel = new TableLayoutPanel
            {
                ColumnCount = 2, RowCount = 0, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0),
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }

        public static void FormRow(TableLayoutPanel form, Control label, Control field)
        {
            form.RowCount++;
            form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            // 入力欄の行の間は広く、文字だけの行の間は狭く（Qt の QFormLayout の見た目の間隔）
            var top = form.RowCount == 1 ? 0 : field is Label ? Spacing : S(10);
            label.Margin = new Padding(0, top, Spacing, 0);
            // 入力欄の横は縦の中央、折り返す文の横は1行目にそろえる（QFormLayout と同じ）
            label.Anchor = field is WrapLabel ? AnchorStyles.Left | AnchorStyles.Top : AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Bottom;
            field.Margin = new Padding(0, top, 0, 0);
            if (field is WrapLabel) field.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            else field.Dock = DockStyle.Fill;
            form.Controls.Add(label, 0, form.RowCount - 1);
            form.Controls.Add(field, 1, form.RowCount - 1);
        }

        public static Label Label(string text = "", bool wrap = false)
        {
            var label = new Label { Text = text, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            if (wrap) label.MaximumSize = new Size(1, 0);  // 幅は WrapTo で親に合わせる
            return label;
        }

        /// <summary>折り返すラベル：親の幅に合わせて最大幅を決める（QLabel の setWordWrap）。</summary>
        public static Label Wrapping(string text = "") => new WrapLabel { Text = text };

        public static Button Button(string text = "", EventHandler click = null)
        {
            var button = new Button
            {
                Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, UseMnemonic = false,
                // Qt の windows11 スタイルと同じ高さ（23 px × DPI）。幅は文字に合わせ、75 px より狭くしない
                // （文字の左右の余白はボタン自身が取る。Padding を足すと Qt より広くなり、英語の行がはみ出した）
                Padding = new Padding(0), MinimumSize = new Size(S(75), S(23)), MaximumSize = new Size(0, S(23)),
            };
            if (click != null) button.Click += click;
            return button;
        }

        /// <summary>複数行の入力欄（QPlainTextEdit）。縦のスクロールバーは、行が入りきらないときだけ出す。</summary>
        public static TextBox TextArea(bool readOnly = false)
        {
            var box = new TextBox { Multiline = true, ReadOnly = readOnly, WordWrap = true, AcceptsReturn = !readOnly, ScrollBars = ScrollBars.None };
            var busy = false;
            void Fit()
            {
                if (busy || !box.IsHandleCreated) return;
                busy = true;
                try
                {
                    var lines = (int)SendMessage(box.Handle, 0x00BA, IntPtr.Zero, IntPtr.Zero);  // EM_GETLINECOUNT
                    var visible = Math.Max(1, (box.ClientSize.Height - 4) / Math.Max(1, box.Font.Height));
                    var need = lines > visible ? ScrollBars.Vertical : ScrollBars.None;
                    if (box.ScrollBars != need) box.ScrollBars = need;
                }
                finally { busy = false; }
            }
            box.TextChanged += (s, e) => Fit();
            box.SizeChanged += (s, e) => Fit();
            box.HandleCreated += (s, e) => Fit();
            return box;
        }

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        /// <summary>文字を選べるラベル（QLabel の TextSelectableByMouse）。</summary>
        public static TextBox Selectable(string text = "")
        {
            return new TextBox
            {
                Text = text, ReadOnly = true, BorderStyle = BorderStyle.None, TabStop = false, Multiline = false,
                Margin = new Padding(S(3), 0, 0, 0),  // ラベルの文字と左をそろえる
            };
        }
    }
}
