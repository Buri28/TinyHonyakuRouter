// 画面の色（明るさは設定の「画面の色」か Windows のライト・ダークに従う。アクセント色は、選んでいる部品の枠とオンの印などにだけ使う）と文字。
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
        // ---- 明るさとアクセント色（設定の「画面の色」。settings.json の "theme"）

        /// <summary>明るさの選び方：system（Windows のアプリのモードに従う）・dark・light。</summary>
        public static readonly string[] Modes = { "system", "dark", "light" };

        /// <summary>用意したアクセント色（先頭は既定の cyan）。green は以前からの色。</summary>
        public static readonly (string Key, Color Color)[] Presets =
        {
            ("cyan", Color.FromArgb(46, 220, 240)),
            ("green", Color.FromArgb(85, 255, 145)),
            ("blue", Color.FromArgb(80, 160, 255)),
            ("purple", Color.FromArgb(185, 135, 255)),
            ("magenta", Color.FromArgb(255, 90, 215)),
            ("orange", Color.FromArgb(255, 155, 60)),
            ("red", Color.FromArgb(255, 95, 95)),
            ("gray", Color.FromArgb(165, 172, 180)),
        };

        public const string DefaultMode = "dark";
        public const string DefaultAccent = "cyan";

        /// <summary>今の明るさの選び方（system・dark・light）。</summary>
        public static string Mode { get; private set; } = DefaultMode;

        /// <summary>今のアクセント色：プリセットの名前か "#rrggbb"（自由に選んだ色）。</summary>
        public static string AccentChoice { get; private set; } = DefaultAccent;

        /// <summary>色を変えた後（開いているウィンドウを塗り直した後）に呼ぶ。部品が自分で決めた色を塗り直す。</summary>
        public static event Action Changed;

        public static string NormalizeMode(object value) =>
            value is string text && Array.IndexOf(Modes, text) >= 0 ? text : DefaultMode;

        /// <summary>プリセットの名前か "#rrggbb"（小文字にそろえる）。読めない値は既定（cyan）。</summary>
        public static string NormalizeAccent(object value)
        {
            if (!(value is string text)) return DefaultAccent;
            foreach (var preset in Presets) if (preset.Key == text) return text;
            return ParseHex(text) is Color color ? Hex(color) : DefaultAccent;
        }

        public static Color? ParseHex(string text)
        {
            if (text == null || text.Length != 7 || text[0] != '#') return null;
            return int.TryParse(text.Substring(1), System.Globalization.NumberStyles.AllowHexSpecifier,
                                System.Globalization.CultureInfo.InvariantCulture, out var rgb)
                ? Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF) : (Color?)null;
        }

        public static string Hex(Color color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

        /// <summary>選んだアクセント色のもとの色（プリセットの色か、自由に選んだ色）。</summary>
        public static Color BaseColor(string accent)
        {
            foreach (var preset in Presets) if (preset.Key == accent) return preset.Color;
            return ParseHex(accent) ?? Presets[0].Color;
        }

        /// <summary>設定ファイルの選択を読む（起動時）。塗り直しはしない。</summary>
        public static void Load()
        {
            var (mode, accent) = Settings.LoadTheme();
            Mode = mode;
            AccentChoice = accent;
        }

        /// <summary>明るさとアクセント色を変え、開いているウィンドウ・トレイのメニューを塗り直す（保存はしない）。</summary>
        public static void Set(string mode, string accent)
        {
            mode = NormalizeMode(mode);
            accent = NormalizeAccent(accent);
            if (mode == Mode && accent == AccentChoice) return;
            Mode = mode;
            AccentChoice = accent;
            Refresh();
        }

        /// <summary>Windows の「アプリのモード」がダークか（AppsUseLightTheme が 0）。設定で「ダーク」「ライト」を選んだときはそれに従う。
        /// 画面の確認では、利用者の設定を変えずに TINYHONYAKUROUTER_THEME（light・dark）で切り替える。</summary>
        public static bool Dark
        {
            get
            {
                var test = AppEnv.Get("THEME");
                if (test == "light" || test == "dark") return test == "dark";
                if (Mode == "dark" || Mode == "light") return Mode == "dark";
                return SystemDark;
            }
        }

        static bool SystemDark
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
                }
                catch (Exception) { return false; }
            }
        }

        // 背景・文字・入力欄の色はアクセント色で染めない（明るさだけで決まる）
        public static Color Window => Dark ? Color.FromArgb(18, 25, 24) : Color.FromArgb(244, 249, 246);
        public static Color Text => Dark ? Color.FromArgb(233, 244, 238) : Color.FromArgb(20, 40, 32);
        public static Color Field => Dark ? Color.FromArgb(30, 40, 39) : Color.White;
        public static Color Dim => Dark ? Color.FromArgb(168, 190, 180) : SystemColors.GrayText;
        public static readonly Color Error = ColorTranslator.FromHtml("#d13438");

        // 普段の枠・見出し・ボタンの地。アクセント色を変えても同じ（明るさだけで決まるグレー系）
        public static Color ButtonFace => Current.ButtonFace;
        public static Color Border => Current.Border;
        public static Color Heading => Current.Heading;
        static Color ButtonHover => Current.Hover;
        static Color ButtonPressed => Current.Pressed;

        /// <summary>アクセント色。選んでいる（フォーカスのある）部品の枠・開いた一覧の枠と、状態を知らせる所
        /// （オンのチェック、進み具合のバー、更新のボタン）にだけ使う。普段の枠・見出しには使わない。</summary>
        public static Color Accent => Current.Accent;

        /// <summary>画面の色の組。アクセント色の選択で変わるのは Accent だけ。</summary>
        public sealed class Palette
        {
            public Color Accent, Heading, Border, ButtonFace, Hover, Pressed;
        }

        static Palette cached;
        static (bool Dark, string Accent) cachedKey;

        static Palette Current
        {
            get
            {
                var key = (Dark, AccentChoice);
                if (cached == null || cachedKey != key)
                {
                    cached = Build(key.Item2, key.Item1);
                    cachedKey = key;
                }
                return cached;
            }
        }

        /// <summary>色の組を作る。アクセント色は、背景との明るさの差（WCAG のコントラスト比）が足りなければ、ダークでは白へ、
        /// ライトでは黒へ寄せて見えるようにする（green は以前からの色をそのまま使う）。ほかの色は明るさだけで決まる。</summary>
        public static Palette Build(string accent, bool dark)
        {
            var window = dark ? Color.FromArgb(18, 25, 24) : Color.FromArgb(244, 249, 246);
            var main = accent == "green" ? (dark ? Color.FromArgb(85, 255, 145) : Color.FromArgb(0, 168, 73))
                : Readable(BaseColor(accent), window, 3.0, dark ? Color.White : Color.Black);
            return dark
                ? new Palette
                {
                    Accent = main, Heading = Color.FromArgb(200, 206, 203), Border = Color.FromArgb(126, 133, 130),
                    ButtonFace = Color.FromArgb(50, 58, 56), Hover = Color.FromArgb(66, 75, 73), Pressed = window,
                }
                : new Palette
                {
                    Accent = main, Heading = Color.FromArgb(72, 80, 76), Border = Color.FromArgb(120, 128, 124),
                    ButtonFace = Color.FromArgb(220, 226, 223), Hover = Color.FromArgb(233, 238, 235), Pressed = Color.FromArgb(202, 209, 205),
                };
        }

        /// <summary>a から b へ t（0〜1）だけ寄せた色。</summary>
        public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
            (int)Math.Round(a.R + (b.R - a.R) * t), (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));

        /// <summary>back とのコントラスト比が ratio 以上になるまで toward へ寄せる。</summary>
        public static Color Readable(Color color, Color back, double ratio, Color toward)
        {
            for (var i = 0; i < 40 && Contrast(color, back) < ratio; i++) color = Mix(color, toward, 0.08);
            return Contrast(color, back) < ratio ? toward : color;
        }

        static double Luminance(Color c)
        {
            double Linear(byte value)
            {
                var v = value / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        }

        /// <summary>WCAG のコントラスト比（1〜21）。</summary>
        public static double Contrast(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        public static void Frame(Graphics g, Size size, Color color)
        {
            if (size.Width < 2 || size.Height < 2) return;
            using (var pen = new Pen(color)) g.DrawRectangle(pen, 0, 0, size.Width - 1, size.Height - 1);
        }

        // WinForms の無効時の黒い文字が暗い背景に埋もれないようにする。
        static void DisabledText(object sender, PaintEventArgs e)
        {
            var c = (Control)sender;
            if (c.Enabled || c.Text.Length == 0 || c.Text.Contains("\n") || c is Button b && b.Image != null) return;
            var rect = c.ClientRectangle;
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            if (c is Button)
            {
                rect.Inflate(-1, -1);
                flags |= TextFormatFlags.HorizontalCenter;
            }
            using (var brush = new SolidBrush(c.BackColor)) e.Graphics.FillRectangle(brush, rect);
            TextRenderer.DrawText(e.Graphics, c.Text, c.Font, rect, Dim, flags);
        }

        /// <summary>フォーカスの出入り・有効と無効の切り替えで、枠の色を決め直して描き直す。</summary>
        static void Interaction(object sender, EventArgs e)
        {
            var c = (Control)sender;
            // 無効の間はマウスの出入りが届かないので、乗せた印を外す
            if (c is Button off && !off.Enabled) hovered.Remove(off);
            if (c is Button b && b.Tag as string != "keep-colors") b.FlatAppearance.BorderColor = Edge(b);
            // 入力欄の枠は非クライアントにあるので、Invalidate だけでなく枠も描き直す：RDW_INVALIDATE | RDW_FRAME
            if (c.IsHandleCreated) RedrawWindow(c.Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x400);
        }

        /// <summary>部品の枠の色：選んでいる（有効でフォーカスがある）ときと、ボタンにマウスを乗せているときだけアクセント色。既定のボタンでは変えない。</summary>
        internal static Color Edge(Control c) => c.Enabled && (c.ContainsFocus || c is Button b && hovered.Contains(b)) ? Accent : Border;

        static readonly HashSet<Button> hovered = new HashSet<Button>();

        static void ButtonEnter(object sender, EventArgs e)
        {
            var button = (Button)sender;
            hovered.Add(button);
            if (button.Tag as string != "keep-colors") button.FlatAppearance.BorderColor = Edge(button);
        }

        static void ButtonLeave(object sender, EventArgs e)
        {
            var button = (Button)sender;
            hovered.Remove(button);
            if (button.Tag as string != "keep-colors") button.FlatAppearance.BorderColor = Edge(button);
        }

        // ネイティブ入力欄の非クライアント枠だけ描き直す。スクロールバーと文字は Windows に任せる。
        sealed class FieldFrame : NativeWindow
        {
            [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hwnd);
            [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
            [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
            readonly Control field;
            Timer settle;
            int settleTicks;

            /// <summary>スクロールバーの太さ・色が変わるきっかけ（欄やバーへのマウスの出入り・押す・スクロール）。</summary>
            static bool ScrollBarInput(int msg) =>
                msg >= 0xA0 && msg <= 0xA9       // WM_NCMOUSEMOVE・非クライアントのボタン
                || msg == 0x2A2 || msg == 0x2A3  // WM_NCMOUSELEAVE・WM_MOUSELEAVE
                || msg == 0x200                  // WM_MOUSEMOVE
                || msg == 0x114 || msg == 0x115  // WM_HSCROLL・WM_VSCROLL
                || msg == 0x20A || msg == 0x20E; // WM_MOUSEWHEEL・WM_MOUSEHWHEEL

            public FieldFrame(Control field)
            {
                this.field = field;
                field.HandleCreated += (s, e) => AssignHandle(field.Handle);
                field.HandleDestroyed += (s, e) => { settle?.Stop(); ReleaseHandle(); };
                field.Disposed += (s, e) => settle?.Dispose();
                if (field.IsHandleCreated) AssignHandle(field.Handle);
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (ScrollBarInput(m.Msg)) Settle();
                if (m.Msg != 0x85 && m.Msg != 0xF && m.Msg != 0x317) return;
                Draw(m.Msg == 0x317 ? m.WParam : IntPtr.Zero);
            }

            /// <summary>Windows 11 のスクロールバーは、マウスが離れて約 1.3 秒たつと細く戻る。そのときウィンドウを通らない
            /// タイマーで描き直し、右（横のバーなら下）の枠も上書きする。それより長く（約 3 秒）枠を描き直し続ける。</summary>
            void Settle()
            {
                // 枠を描かない欄と、スクロールバーの無い欄では要らない（WS_VSCROLL・WS_HSCROLL）
                if (Handle == IntPtr.Zero || field is TextBoxBase box && box.BorderStyle == BorderStyle.None
                    || (GetWindowLong(Handle, -16) & 0x300000) == 0) return;
                if (settle == null)
                {
                    settle = new Timer { Interval = 60 };
                    settle.Tick += (s, e) => { if (--settleTicks <= 0) settle.Stop(); Draw(IntPtr.Zero); };
                }
                settleTicks = 50;  // 約 3 秒
                settle.Start();
            }

            void Draw(IntPtr printDc)
            {
                if (Handle == IntPtr.Zero || field is TextBoxBase box && box.BorderStyle == BorderStyle.None) return;
                var dc = printDc != IntPtr.Zero ? printDc : GetWindowDC(Handle);
                if (dc == IntPtr.Zero) return;
                try
                {
                    using (var g = Graphics.FromHdc(dc)) Frame(g, field.Size, Edge(field));
                }
                finally { if (printDc == IntPtr.Zero) ReleaseDC(Handle, dc); }
            }
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, FieldFrame> frames =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Control, FieldFrame>();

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
            lock (forms) forms.Add(new WeakReference<Form>(form));
        }

        // 色を付けたウィンドウ・メニュー（色を変えたときに塗り直す。閉じたものは塗り直すときに外す）
        static readonly List<WeakReference<Form>> forms = new List<WeakReference<Form>>();
        static readonly List<WeakReference<ToolStripDropDown>> menus = new List<WeakReference<ToolStripDropDown>>();
        static readonly List<WeakReference<Button>> highlighted = new List<WeakReference<Button>>();

        [DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

        static List<T> Alive<T>(List<WeakReference<T>> list, Func<T, bool> keep) where T : class
        {
            var alive = new List<T>();
            lock (list)
            {
                list.RemoveAll(reference => !reference.TryGetTarget(out var target) || !keep(target));
                foreach (var reference in list) if (reference.TryGetTarget(out var target)) alive.Add(target);
            }
            return alive;
        }

        /// <summary>開いている（隠れているものも）ウィンドウ・メニューを今の色で塗り直す。GUI のスレッドで呼ぶ。</summary>
        public static void Refresh()
        {
            foreach (var form in Alive(forms, f => !f.IsDisposed))
            {
                form.BackColor = Window;
                form.ForeColor = Text;
                ApplyTree(form);
                if (form.IsHandleCreated) DarkFrame(form, force: true);  // まだ出していないウィンドウは、ハンドルを作らない
            }
            foreach (var button in Alive(highlighted, b => !b.IsDisposed && b.Tag as string == "keep-colors")) PaintHighlight(button);
            foreach (var menu in Alive(menus, m => !m.IsDisposed)) Apply(menu);
            Changed?.Invoke();
            foreach (var form in Alive(forms, f => !f.IsDisposed))
            {
                if (!form.IsHandleCreated) continue;
                form.Invalidate(true);
                // 入力欄の枠（非クライアント）とタイトルバーも描き直す：RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN
                RedrawWindow(form.Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x400 | 0x80);
            }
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
            lock (highlighted) highlighted.Add(new WeakReference<Button>(button));
            PaintHighlight(button);
        }

        static void PaintHighlight(Button button)
        {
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

        /// <summary>タイトルバーをダークにする。force は色を変えたとき（ライトに戻すときは明るいタイトルバーに戻す）。</summary>
        static void DarkFrame(Form form, bool force = false)
        {
            var dark = Dark;
            if (!dark && !force) return;
            var on = dark ? 1 : 0;
            if (DwmSetWindowAttribute(form.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(form.Handle, 19, ref on, 4);
            // 色を変えたときは枠を描き直させる（後ろのウィンドウのタイトルバーが前の色のまま残らないように）。
            // SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED
            if (force) SetWindowPos(form.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x4 | 0x10 | 0x20);
        }

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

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
            if (control is Button || control is TextBoxBase || control is ComboBox || control is NumericUpDown)
            {
                control.GotFocus -= Interaction;
                control.LostFocus -= Interaction;
                control.EnabledChanged -= Interaction;
                control.GotFocus += Interaction;
                control.LostFocus += Interaction;
                control.EnabledChanged += Interaction;
            }
            if (control is Button || control is Label labelControl && labelControl.AutoSize && labelControl.MaximumSize.IsEmpty)
            {
                // ライトでも描く：WinForms はフラットのボタンの無効の文字を地の色から作るので、地の色によって有効に見える
                control.Paint -= DisabledText;
                if (dark || control is Button) control.Paint += DisabledText;
            }
            switch (control)
            {
                case Button button:
                    button.FlatStyle = FlatStyle.Flat;
                    // フラットのボタン（自分で描くボタン）も、読み上げ・UI Automation で「ボタン」として見せる
                    button.AccessibleRole = AccessibleRole.PushButton;
                    button.BackColor = ButtonFace;
                    button.ForeColor = Text;
                    button.FlatAppearance.BorderColor = Edge(button);
                    button.FlatAppearance.MouseOverBackColor = ButtonHover;
                    button.FlatAppearance.MouseDownBackColor = ButtonPressed;
                    button.EnabledChanged -= ButtonEnabled;
                    button.EnabledChanged += ButtonEnabled;
                    button.MouseEnter -= ButtonEnter;
                    button.MouseEnter += ButtonEnter;
                    button.MouseLeave -= ButtonLeave;
                    button.MouseLeave += ButtonLeave;
                    button.Disposed -= ButtonLeave;
                    button.Disposed += ButtonLeave;
                    break;
                case TextBoxBase box:
                    box.BackColor = box is TextBox t && t.ReadOnly && t.BorderStyle == BorderStyle.None ? Window : Field;
                    box.ForeColor = Text;
                    if (box.BorderStyle != BorderStyle.None) box.BorderStyle = BorderStyle.FixedSingle;
                    frames.GetValue(box, c => new FieldFrame(c));
                    DarkScroll(box);
                    break;
                case ComboBox combo:
                    combo.BackColor = Field;
                    combo.ForeColor = Text;
                    DarkScroll(combo, "DarkMode_CFD");
                    if (combo.DropDownStyle == ComboBoxStyle.DropDownList) ComboPainter.Attach(combo);
                    break;
                // チェックボックス・ラジオボタンはライトでも自分で描く（チェックの色をアクセント色にする）
                case CheckBox check:
                    check.ForeColor = Text;
                    check.Paint -= PaintCheck; check.Paint += PaintCheck; check.Padding = new Padding(Ui.S(10), 0, 0, 0);
                    break;
                case RadioButton radio:
                    radio.ForeColor = Text;
                    radio.Paint -= PaintCheck; radio.Paint += PaintCheck; radio.Padding = new Padding(Ui.S(10), 0, 0, 0);
                    break;
                case DataGridView grid:
                    StyleGrid(grid, dark);
                    break;
                case NumericUpDown number:
                    number.BackColor = Field;
                    number.ForeColor = Text;
                    number.BorderStyle = BorderStyle.FixedSingle;
                    frames.GetValue(number, c => new FieldFrame(c));
                    break;
                case GroupBox group:
                    group.ForeColor = Heading;
                    break;
                case Label label:
                    var tag = label.Tag as string;
                    label.ForeColor = tag == "heading" ? Heading : tag == "error" ? Error : tag == "dim" ? Dim : Text;
                    break;
            }
        }

        /// <summary>表（QTableWidget の windows11 スタイル）：行は 30 px × DPI、見出しは中央寄せ、行の間だけに線、選んだ行は薄い灰色。
        /// 行の見出し（番号）は自分で描く（WinForms の ▶ の印を出さない）。</summary>
        static void StyleGrid(DataGridView grid, bool dark)
        {
            var header = ButtonFace;
            // ライトも薄い地にする（Windows の青の地では、青に近いアクセント色の囲みの線が見えない）
            var selection = dark ? Color.FromArgb(61, 61, 61) : Mix(Field, Accent, 0.18);
            grid.BackgroundColor = Field;
            grid.GridColor = Border;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.DefaultCellStyle.BackColor = Field;
            grid.DefaultCellStyle.ForeColor = Text;
            grid.DefaultCellStyle.SelectionBackColor = selection;
            grid.DefaultCellStyle.SelectionForeColor = dark ? Color.White : Text;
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
            grid.RowPostPaint -= PaintSelectedRow;
            grid.RowPostPaint += PaintSelectedRow;
            grid.Scroll -= RedrawSelectedRows;
            grid.Scroll += RedrawSelectedRows;
            DarkScroll(grid);
        }

        /// <summary>横にずらすと、表は描いた絵をずらして新しく見えた帯だけを描くので、囲みの線が行の途中に残る。選んだ行を描き直す。</summary>
        static void RedrawSelectedRows(object sender, ScrollEventArgs e)
        {
            if (e.ScrollOrientation != ScrollOrientation.HorizontalScroll) return;
            var grid = (DataGridView)sender;
            foreach (DataGridViewRow row in grid.SelectedRows) grid.InvalidateRow(row.Index);
        }

        /// <summary>選んだ行を、アクセント色の線で囲む（列のある所まで。列の右の空きには引かない）。</summary>
        static void PaintSelectedRow(object sender, DataGridViewRowPostPaintEventArgs e)
        {
            if ((e.State & DataGridViewElementStates.Selected) == 0) return;
            var grid = (DataGridView)sender;
            var left = e.RowBounds.Left + (grid.RowHeadersVisible ? grid.RowHeadersWidth : 0);
            var right = Math.Min(e.RowBounds.Right, left + grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible) - grid.HorizontalScrollingOffset);
            if (right - left < 2 || e.RowBounds.Height < 2) return;
            using (var pen = new Pen(Accent)) e.Graphics.DrawRectangle(pen, left, e.RowBounds.Top, right - left - 1, e.RowBounds.Height - 1);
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

        /// <summary>チェックボックス・ラジオボタン（Qt の windows11 スタイル：アクセント色で塗った角丸の四角・丸。印は塗りとの差が大きい白か黒）。</summary>
        static void PaintCheck(object sender, PaintEventArgs e)
        {
            var control = (ButtonBase)sender;
            var on = control is CheckBox c ? c.Checked : ((RadioButton)control).Checked;
            var dark = Dark;
            var g = e.Graphics;
            g.Clear(control.Parent?.BackColor ?? Window);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var size = Ui.S(16);
            var box = new RectangleF(Ui.S(1) + 0.5f, (control.Height - size) / 2f + 0.5f, size - 1, size - 1);
            var fill = !control.Enabled ? (dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(225, 225, 225))
                : on ? Accent : dark ? Color.FromArgb(39, 39, 39) : Color.White;
            var edge = on && control.Enabled ? Accent : dark ? Color.FromArgb(150, 150, 150) : Color.FromArgb(118, 118, 118);
            var mark = control.Enabled ? OnColor(Accent) : dark ? Color.Black : Color.FromArgb(120, 120, 120);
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
                    using (var dotBrush = new SolidBrush(mark))
                        g.FillEllipse(dotBrush, box.X + (box.Width - dot) / 2, box.Y + (box.Height - dot) / 2, dot, dot);
                }
                else
                {
                    using (var pen = new Pen(mark, Math.Max(1.5f, Ui.Scale * 1.4f)))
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
            // フォーカスの枠（自分で描くので、Windows の枠は出ない。キーボードで動かしたときにどこにあるか分かるように）
            if (control.Focused)
            {
                var measured = TextRenderer.MeasureText(g, control.Text, control.Font, textBox.Size, TextFormatFlags.NoPrefix);
                var focus = new Rectangle(textBox.X - Ui.S(2), (control.Height - measured.Height) / 2 - 1,
                                          Math.Min(measured.Width, textBox.Width) + Ui.S(4), measured.Height + 2);
                ControlPaint.DrawFocusRectangle(g, focus, Text, control.Parent?.BackColor ?? Window);
            }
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

        /// <summary>プルダウンの欄にアクセント色の枠を付けるか：選択中（フォーカスがある）か一覧を開いているときだけ。
        /// それ以外（マウスを乗せただけ・無効）は、入力欄と同じ枠の色（Border）。</summary>
        internal static bool ComboFramed(ComboBox combo) => combo.Enabled && (combo.Focused || combo.DroppedDown);

        /// <summary>プルダウンの開いた一覧（ComboLBox という別のウィンドウ）の外枠をアクセント色で描く。
        /// 項目とスクロールバーは Windows に任せ、Windows が枠（既定は青）を描いた後に上から描き直す。</summary>
        sealed class ListFrame : NativeWindow
        {
            [StructLayout(LayoutKind.Sequential)]
            struct RECT { public int Left, Top, Right, Bottom; }

            [StructLayout(LayoutKind.Sequential)]
            struct COMBOBOXINFO
            {
                public int Size;
                public RECT Item, Button;
                public int ButtonState;
                public IntPtr Combo, Edit, List;
            }

            [DllImport("user32.dll")] static extern bool GetComboBoxInfo(IntPtr combo, ref COMBOBOXINFO info);
            [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
            [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hwnd);
            [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

            /// <summary>一覧のハンドルは欄のハンドルと一緒に作られる。欄のハンドルを作り直したら付け直す。</summary>
            public void Attach(IntPtr combo)
            {
                ReleaseHandle();
                var info = new COMBOBOXINFO { Size = Marshal.SizeOf(typeof(COMBOBOXINFO)) };
                if (GetComboBoxInfo(combo, ref info) && info.List != IntPtr.Zero) AssignHandle(info.List);
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (Handle == IntPtr.Zero) return;
                // WM_PRINT（開くときのアニメーション・撮影）は渡された DC に描く。枠を含まない（PRF_NONCLIENT が無い）ときは描かない
                if (m.Msg == 0x317)
                {
                    if (((long)m.LParam & 0x2) != 0 && m.WParam != IntPtr.Zero) Draw(m.WParam);
                    return;
                }
                if (m.Msg != 0x85 && m.Msg != 0xF) return;  // WM_NCPAINT・WM_PAINT
                var dc = GetWindowDC(Handle);
                if (dc == IntPtr.Zero) return;
                try { Draw(dc); }
                finally { ReleaseDC(Handle, dc); }
            }

            void Draw(IntPtr dc)
            {
                if (!GetWindowRect(Handle, out var rect)) return;
                using (var g = Graphics.FromHdc(dc)) Frame(g, new Size(rect.Right - rect.Left, rect.Bottom - rect.Top), Accent);
            }
        }

        /// <summary>プルダウン（DropDownList）を描く：入力欄の色の角丸の欄、文字、右に ⌄。枠は入力欄と同じ色で、選択中だけアクセント色（ComboFramed）。
        /// 開いた一覧は Windows の一覧で、外枠だけ描き直す（ListFrame）。</summary>
        sealed class ComboPainter : NativeWindow
        {
            readonly ComboBox combo;
            readonly ListFrame list = new ListFrame();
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
                if (combo.IsHandleCreated) painter.AssignHandles();
                combo.HandleCreated += (s, e) => painter.AssignHandles();
                combo.HandleDestroyed += (s, e) => painter.ReleaseHandles();
                combo.Disposed += (s, e) => attached.Remove(combo);
                // 枠は選択中だけなので、一覧の開閉でも描き直す（フォーカスの出入りと有効・無効の切り替えは Interaction が描き直す）
                combo.DropDown += (s, e) => combo.Invalidate();
                combo.DropDownClosed += (s, e) => combo.Invalidate();
            }

            void AssignHandles()
            {
                AssignHandle(combo.Handle);
                list.Attach(combo.Handle);
            }

            void ReleaseHandles()
            {
                list.ReleaseHandle();
                ReleaseHandle();
            }

            static void DrawItem(object sender, DrawItemEventArgs e)
            {
                var combo = (ComboBox)sender;
                if (e.Index < 0) return;
                var selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                using (var brush = new SolidBrush(selected ? ButtonFace : Field))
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
                var fill = enabled ? Field : Window;
                // 選択中でないときは、入力欄（FieldFrame）と同じ枠の色（Border）
                var edge = ComboFramed(combo) ? Accent : Border;
                using (var path = Rounded(box, Ui.S(4)))
                using (var brush = new SolidBrush(fill))
                using (var pen = new Pen(edge))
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

        /// <summary>ダークのスクロールバー（Windows のダークのテーマ）を付けた部品。ライトに戻すときは Windows の既定のテーマに戻す。</summary>
        sealed class ScrollTheme { public string Name; public bool Applied; }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, ScrollTheme> scrollThemes =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Control, ScrollTheme>();

        static void DarkScroll(Control control, string theme = "DarkMode_Explorer")
        {
            var state = scrollThemes.GetValue(control, c =>
            {
                var created = new ScrollTheme();
                c.HandleCreated += (s, e) => { created.Applied = false; SetScrollTheme(c, created); };
                return created;
            });
            state.Name = theme;
            if (control.IsHandleCreated) SetScrollTheme(control, state);
        }

        static void SetScrollTheme(Control control, ScrollTheme state)
        {
            if (Dark)
            {
                SetWindowTheme(control.Handle, state.Name, null);
                state.Applied = true;
            }
            else if (state.Applied)
            {
                SetWindowTheme(control.Handle, null, null);
                state.Applied = false;
            }
        }

        /// <summary>トレイのメニューの色（ダークのとき）。色を変えたときも呼ぶ（ライトでは Windows の既定の色に戻す）。</summary>
        public static void Apply(ToolStripDropDown menu)
        {
            lock (menus)
                if (!menus.Exists(reference => reference.TryGetTarget(out var known) && known == menu))
                    menus.Add(new WeakReference<ToolStripDropDown>(menu));
            menu.Font = Font;
            if (!Dark)
            {
                if (menu.Renderer is ToolStripProfessionalRenderer professional && professional.ColorTable is DarkMenuColors)
                {
                    menu.RenderMode = ToolStripRenderMode.ManagerRenderMode;
                    menu.ResetBackColor();
                    menu.ResetForeColor();
                    foreach (ToolStripItem item in menu.Items) item.ResetForeColor();
                }
                return;
            }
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
