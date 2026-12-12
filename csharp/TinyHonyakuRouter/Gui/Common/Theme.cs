// 画面の色（Windows のライト・ダークに従う。Python 版の Qt と同じ）と文字。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using TinyHonyakuRouter.Core;

namespace TinyHonyakuRouter.Gui.Common
{
    static class Theme
    {
        /// <summary>Windows の「アプリのモード」がダークか（AppsUseLightTheme が 0）。画面の確認では、利用者の設定を変えずに
        /// TINYHONYAKUROUTER_THEME（light・dark）で切り替える。</summary>
        public static bool Dark
        {
            get
            {
                var test = AppEnv.Get("THEME");
                if (test == "light" || test == "dark") return test == "dark";
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
                }
                catch (Exception) { return false; }
            }
        }

        // ダークの色は Python 版（Qt 6 の windows11 スタイル）の画面から取った値。
        public static Color Window => Dark ? Color.FromArgb(30, 30, 30) : SystemColors.Control;
        public static Color Text => Dark ? Color.White : SystemColors.ControlText;
        public static Color Field => Dark ? Color.FromArgb(45, 45, 45) : SystemColors.Window;
        public static Color ButtonFace => Dark ? Color.FromArgb(43, 43, 43) : SystemColors.Control;
        public static Color Border => Dark ? Color.FromArgb(70, 70, 70) : SystemColors.ControlDark;
        public static Color Dim => Dark ? Color.FromArgb(160, 160, 160) : SystemColors.GrayText;
        public static readonly Color Error = ColorTranslator.FromHtml("#d13438");

        /// <summary>Windows のアクセントの色（無ければ青）。</summary>
        public static Color Accent
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                        if (key?.GetValue("AccentColor") is int abgr)
                            return Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
                }
                catch (Exception) { }
                return Color.FromArgb(0, 120, 215);
            }
        }

        /// <summary>Qt と同じく、Windows のメッセージの文字（日本語の Windows では Yu Gothic UI 9pt）。</summary>
        public static Font Font => SystemFonts.MessageBoxFont;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        /// <summary>フォームとその中の部品に色を付ける。ダークではタイトルバーとスクロールバーもダークにする。</summary>
        public static void Apply(Form form)
        {
            form.Font = Font;
            form.BackColor = Window;
            form.ForeColor = Text;
            form.HandleCreated += (s, e) => DarkFrame(form);
            if (form.IsHandleCreated) DarkFrame(form);
            ApplyChildren(form);
            form.ControlAdded += (s, e) => ApplyTree(e.Control);
            form.Shown += (s, e) => MarkDefault(form);
        }

        /// <summary>既定のボタン（Enter で押されるボタン）の枠をアクセント色にする（Qt の windows11 スタイルと同じ）。</summary>
        public static void MarkDefault(Form form)
        {
            if (!Dark) return;
            foreach (var button in Buttons(form))
                if (button.Tag as string != "keep-colors")
                    button.FlatAppearance.BorderColor = button == form.AcceptButton ? Accent : Border;
        }

        /// <summary>ボタンをアクセントの色で塗って目立たせる・ふつうに戻す。文字は塗りとの差が大きいほう（白か黒）にする。</summary>
        public static void Highlight(Button button, bool on)
        {
            if (on == (button.Tag as string == "keep-colors")) return;
            button.Tag = on ? "keep-colors" : null;
            if (!on)
            {
                button.FlatStyle = FlatStyle.Standard;
                button.ForeColor = Text;
                Style(button);
                return;
            }
            var accent = Accent;
            button.FlatStyle = FlatStyle.Flat;
            button.AccessibleRole = AccessibleRole.PushButton;
            button.BackColor = accent;
            button.ForeColor = OnColor(accent);
            button.FlatAppearance.BorderColor = accent;
            button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(accent, 0.2f);
            button.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(accent, 0.02f);
        }

        /// <summary>塗りの上の文字の色：コントラスト比（WCAG の相対輝度）の大きいほう。</summary>
        internal static Color OnColor(Color back)
        {
            double Linear(byte value)
            {
                var c = value / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            var luminance = 0.2126 * Linear(back.R) + 0.7152 * Linear(back.G) + 0.0722 * Linear(back.B);
            return 1.05 / (luminance + 0.05) >= (luminance + 0.05) / 0.05 ? Color.White : Color.Black;
        }

        static IEnumerable<Button> Buttons(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (child is Button button) yield return button;
                foreach (var inner in Buttons(child)) yield return inner;
            }
        }

        static void DarkFrame(Form form)
        {
            if (!Dark) return;
            var on = 1;
            if (DwmSetWindowAttribute(form.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(form.Handle, 19, ref on, 4);
        }

        static void ApplyChildren(Control parent)
        {
            foreach (Control child in parent.Controls) ApplyTree(child);
        }

        public static void ApplyTree(Control control)
        {
            Style(control);
            ApplyChildren(control);
            control.ControlAdded -= OnAdded;
            control.ControlAdded += OnAdded;
        }

        static void OnAdded(object sender, ControlEventArgs e) => ApplyTree(e.Control);

        static void Style(Control control)
        {
            var dark = Dark;
            if (control.Tag as string == "keep-colors") return;
            switch (control)
            {
                case Button button:
                    if (dark)
                    {
                        button.FlatStyle = FlatStyle.Flat;
                        // フラットのボタン（自分で描くボタン）も、読み上げ・UI Automation で「ボタン」として見せる
                        button.AccessibleRole = AccessibleRole.PushButton;
                        button.BackColor = ButtonFace;
                        button.ForeColor = Text;
                        button.FlatAppearance.BorderColor = Border;
                        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(55, 55, 55);
                        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(38, 38, 38);
                        button.EnabledChanged -= ButtonEnabled;
                        button.EnabledChanged += ButtonEnabled;
                    }
                    else button.UseVisualStyleBackColor = true;
                    break;
                case TextBoxBase box:
                    box.BackColor = box is TextBox t && t.ReadOnly && t.BorderStyle == BorderStyle.None ? Window : Field;
                    box.ForeColor = Text;
                    if (dark) { box.BorderStyle = box.BorderStyle == BorderStyle.None ? BorderStyle.None : BorderStyle.FixedSingle; DarkScroll(box); }
                    break;
                case ComboBox combo:
                    combo.BackColor = Field;
                    combo.ForeColor = Text;
                    if (dark)
                    {
                        DarkScroll(combo, "DarkMode_CFD");
                        ComboPainter.Attach(combo);
                    }
                    break;
                case CheckBox check:
                    check.ForeColor = Text;
                    if (dark) { check.Paint -= PaintCheck; check.Paint += PaintCheck; check.Padding = new Padding(Ui.S(10), 0, 0, 0); }
                    break;
                case RadioButton radio:
                    radio.ForeColor = Text;
                    if (dark) { radio.Paint -= PaintCheck; radio.Paint += PaintCheck; radio.Padding = new Padding(Ui.S(10), 0, 0, 0); }
                    break;
                case DataGridView grid:
                    StyleGrid(grid, dark);
                    break;
                case NumericUpDown number:
                    number.BackColor = Field;
                    number.ForeColor = Text;
                    if (dark) number.BorderStyle = BorderStyle.FixedSingle;
                    break;
                case GroupBox group:
                    group.ForeColor = Text;
                    break;
                case Label label:
                    if (label.Tag as string != "error" && label.Tag as string != "dim") label.ForeColor = Text;
                    break;
            }
        }

        /// <summary>表（QTableWidget の windows11 スタイル）：行は 30 px × DPI、見出しは中央寄せ、行の間だけに線、選んだ行は薄い灰色。
        /// 行の見出し（番号）は自分で描く（WinForms の ▶ の印を出さない）。</summary>
        static void StyleGrid(DataGridView grid, bool dark)
        {
            var header = dark ? Color.FromArgb(43, 43, 43) : SystemColors.Control;
            var selection = dark ? Color.FromArgb(61, 61, 61) : SystemColors.Highlight;
            grid.BackgroundColor = Field;
            grid.GridColor = dark ? Color.FromArgb(55, 55, 55) : SystemColors.ControlLight;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.DefaultCellStyle.BackColor = Field;
            grid.DefaultCellStyle.ForeColor = Text;
            grid.DefaultCellStyle.SelectionBackColor = selection;
            grid.DefaultCellStyle.SelectionForeColor = dark ? Color.White : SystemColors.HighlightText;
            grid.DefaultCellStyle.Padding = new Padding(Ui.S(6), 0, Ui.S(6), 0);
            grid.ColumnHeadersDefaultCellStyle.BackColor = header;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = header;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Text;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Text;
            grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(Ui.S(6), Ui.S(4), Ui.S(6), Ui.S(4));
            grid.RowHeadersDefaultCellStyle.BackColor = header;
            grid.RowHeadersDefaultCellStyle.SelectionBackColor = header;
            grid.RowHeadersDefaultCellStyle.ForeColor = Text;
            grid.EnableHeadersVisualStyles = false;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            grid.RowTemplate.Height = Ui.S(30);
            foreach (DataGridViewRow row in grid.Rows) row.Height = Ui.S(30);
            grid.CellPainting -= PaintRowHeader;
            grid.CellPainting += PaintRowHeader;
            if (dark) DarkScroll(grid);
        }

        static void PaintRowHeader(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.ColumnIndex != -1) return;
            var grid = (DataGridView)sender;
            using (var back = new SolidBrush(grid.RowHeadersDefaultCellStyle.BackColor)) e.Graphics.FillRectangle(back, e.CellBounds);
            if (e.RowIndex >= 0)
                TextRenderer.DrawText(e.Graphics, (e.RowIndex + 1).ToString(), grid.Font, e.CellBounds, Text,
                                      TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            e.Handled = true;
        }

        /// <summary>ダークのチェックボックス・ラジオボタン（Qt の windows11 スタイル：アクセント色で塗った角丸の四角・丸）。</summary>
        static void PaintCheck(object sender, PaintEventArgs e)
        {
            var control = (ButtonBase)sender;
            var on = control is CheckBox c ? c.Checked : ((RadioButton)control).Checked;
            var g = e.Graphics;
            g.Clear(control.Parent?.BackColor ?? Window);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var size = Ui.S(16);
            var box = new RectangleF(Ui.S(1) + 0.5f, (control.Height - size) / 2f + 0.5f, size - 1, size - 1);
            var fill = !control.Enabled ? Color.FromArgb(70, 70, 70) : on ? Accent : Color.FromArgb(39, 39, 39);
            var edge = on && control.Enabled ? Accent : Color.FromArgb(150, 150, 150);
            using (var path = control is RadioButton ? Ellipse(box) : Rounded(box, Ui.S(4)))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(edge))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            if (on)
            {
                if (control is RadioButton)
                {
                    var dot = size * 0.45f;
                    g.FillEllipse(Brushes.Black, box.X + (box.Width - dot) / 2, box.Y + (box.Height - dot) / 2, dot, dot);
                }
                else
                {
                    using (var pen = new Pen(Color.Black, Math.Max(1.5f, Ui.Scale * 1.4f)))
                        g.DrawLines(pen, new[]
                        {
                            new PointF(box.X + box.Width * 0.25f, box.Y + box.Height * 0.52f),
                            new PointF(box.X + box.Width * 0.43f, box.Y + box.Height * 0.70f),
                            new PointF(box.X + box.Width * 0.76f, box.Y + box.Height * 0.32f),
                        });
                }
            }
            var textBox = new Rectangle(size + Ui.S(7), 0, control.Width - size - Ui.S(7), control.Height);
            TextRenderer.DrawText(g, control.Text, control.Font, textBox, control.Enabled ? Text : Color.FromArgb(120, 120, 120),
                                  TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        }

        static System.Drawing.Drawing2D.GraphicsPath Ellipse(RectangleF box)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddEllipse(box);
            return path;
        }

        public static System.Drawing.Drawing2D.GraphicsPath Rounded(RectangleF box, float radius)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            var d = radius * 2;
            path.AddArc(box.X, box.Y, d, d, 180, 90);
            path.AddArc(box.Right - d, box.Y, d, d, 270, 90);
            path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
            path.AddArc(box.X, box.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>ダークのプルダウン（DropDownList）を描く：入力欄の色の角丸の枠、文字、右に ⌄。開いた一覧は Windows のダークの一覧。</summary>
        sealed class ComboPainter : NativeWindow
        {
            readonly ComboBox combo;
            static readonly HashSet<ComboBox> attached = new HashSet<ComboBox>();

            ComboPainter(ComboBox combo) { this.combo = combo; }

            public static void Attach(ComboBox combo)
            {
                if (!attached.Add(combo)) return;
                var painter = new ComboPainter(combo);
                combo.DrawMode = DrawMode.OwnerDrawFixed;
                // 高さは Qt と同じ 23 px × DPI。表の行の高さが欄の高さより低くならないよう、最小の高さも決める
                combo.ItemHeight = Math.Max(combo.Font.Height, Ui.S(23) - 6);
                combo.MinimumSize = new Size(combo.MinimumSize.Width, combo.ItemHeight + 6);
                combo.Height = combo.ItemHeight + 6;  // 表は AutoSize でない部品の指定の高さで行を決める
                combo.DrawItem += DrawItem;
                if (combo.IsHandleCreated) painter.AssignHandle(combo.Handle);
                combo.HandleCreated += (s, e) => painter.AssignHandle(combo.Handle);
                combo.HandleDestroyed += (s, e) => painter.ReleaseHandle();
                combo.Disposed += (s, e) => attached.Remove(combo);
                combo.EnabledChanged += (s, e) => combo.Invalidate();
            }

            static void DrawItem(object sender, DrawItemEventArgs e)
            {
                var combo = (ComboBox)sender;
                if (e.Index < 0) return;
                var selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                using (var brush = new SolidBrush(selected ? Color.FromArgb(61, 61, 61) : Color.FromArgb(44, 44, 44)))
                    e.Graphics.FillRectangle(brush, e.Bounds);
                var bounds = new Rectangle(e.Bounds.X + Ui.S(4), e.Bounds.Y, e.Bounds.Width - Ui.S(4), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), combo.Font, bounds, Text,
                                      TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x000F)  // WM_PAINT
                {
                    var paint = new PAINTSTRUCT();
                    var dc = BeginPaint(m.HWnd, ref paint);
                    try
                    {
                        using (var g = Graphics.FromHdc(dc)) Draw(g);
                    }
                    finally { EndPaint(m.HWnd, ref paint); }
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (m.Msg == 0x0318)  // WM_PRINTCLIENT（PrintWindow・WM_PRINT での撮影）
                {
                    using (var g = Graphics.FromHdc(m.WParam)) Draw(g);
                    m.Result = IntPtr.Zero;
                    return;
                }
                base.WndProc(ref m);
            }

            /// <summary>WM_PRINT（画面の撮影）でも同じ絵にする。</summary>
            public void Draw(Graphics g)
            {
                var size = combo.ClientSize;
                var parent = combo.Parent?.BackColor ?? Window;
                g.Clear(parent);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var enabled = combo.Enabled;
                var box = new RectangleF(0.5f, 0.5f, size.Width - 1, size.Height - 1);
                var edge = enabled ? 60 : 48;
                using (var path = Rounded(box, Ui.S(4)))
                using (var brush = new SolidBrush(enabled ? Color.FromArgb(45, 45, 45) : Color.FromArgb(37, 37, 37)))
                using (var pen = new Pen(Color.FromArgb(edge, edge, edge)))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
                var color = enabled ? Text : Color.FromArgb(120, 120, 120);
                var arrow = Ui.S(30);
                var text = new Rectangle(Ui.S(7), 0, size.Width - arrow - Ui.S(7), size.Height);
                TextRenderer.DrawText(g, combo.Text, combo.Font, text, color,
                                      TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                var cx = size.Width - Ui.S(15);
                var cy = size.Height / 2f;
                float w = Ui.S(4);
                using (var pen = new Pen(color, Math.Max(1f, Ui.Scale)))
                    g.DrawLines(pen, new[] { new PointF(cx - w, cy - w / 2f), new PointF(cx, cy + w / 2f), new PointF(cx + w, cy - w / 2f) });
            }

            [StructLayout(LayoutKind.Sequential)]
            struct PAINTSTRUCT
            {
                public IntPtr Hdc;
                public int Erase;
                public int Left, Top, Right, Bottom;
                public int Restore, IncUpdate;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
            }

            [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hwnd, ref PAINTSTRUCT paint);
            [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT paint);
        }

        static void ButtonEnabled(object sender, EventArgs e)
        {
            var button = (Button)sender;
            button.ForeColor = !button.Enabled ? Color.FromArgb(120, 120, 120)
                : button.Tag as string == "keep-colors" ? OnColor(button.BackColor) : Text;  // 目立たせているボタン（Highlight）
        }

        static void DarkScroll(Control control, string theme = "DarkMode_Explorer")
        {
            if (control.IsHandleCreated) SetWindowTheme(control.Handle, theme, null);
            control.HandleCreated += (s, e) => SetWindowTheme(control.Handle, theme, null);
        }

        /// <summary>トレイのメニューの色（ダークのとき）。</summary>
        public static void Apply(ToolStripDropDown menu)
        {
            menu.Font = Font;
            if (!Dark) return;
            menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
            menu.BackColor = Color.FromArgb(43, 43, 43);
            menu.ForeColor = Color.White;
            foreach (ToolStripItem item in menu.Items) item.ForeColor = Color.White;
        }

        sealed class DarkMenuColors : ProfessionalColorTable
        {
            static readonly Color Back = Color.FromArgb(43, 43, 43);
            static readonly Color Hover = Color.FromArgb(61, 61, 61);
            public override Color ToolStripDropDownBackground => Back;
            public override Color ImageMarginGradientBegin => Back;
            public override Color ImageMarginGradientMiddle => Back;
            public override Color ImageMarginGradientEnd => Back;
            public override Color MenuBorder => Color.FromArgb(70, 70, 70);
            public override Color MenuItemBorder => Hover;
            public override Color MenuItemSelected => Hover;
            public override Color SeparatorDark => Color.FromArgb(70, 70, 70);
            public override Color SeparatorLight => Back;
        }
    }
}
