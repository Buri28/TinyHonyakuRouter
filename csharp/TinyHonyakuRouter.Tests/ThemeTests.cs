// 画面の色（明るさ・アクセント色）の試験：設定への保存と読み込み、色の組の読みやすさ、設定のウィンドウでの反映と取り消し。
using System;
using System.Drawing;
using System.Threading;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Gui;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Gui.Dialogs;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        /// <summary>試験の間だけ明るさ・アクセント色を変え、終わったら既定（dark・cyan）に戻す。</summary>
        sealed class ThemeScope : IDisposable
        {
            public void Dispose() => Theme.Set(Theme.DefaultMode, Theme.DefaultAccent);
        }

        public static void ThemeSettingsSaveAndLoad()
        {
            UseSettings();
            Check.Equal(("dark", "cyan"), Settings.LoadTheme(), "default");
            Settings.SaveUiLanguage("en");
            Settings.SaveTheme("light", "blue");
            Check.Equal(("light", "blue"), Settings.LoadTheme(), "preset");
            Settings.SaveCache(false, 9);  // ほかのキーを保存しても残る
            Check.Equal(("light", "blue"), Settings.LoadTheme(), "kept");
            Check.Equal("en", Settings.LoadUiLanguage(), "ui kept");
            Settings.SaveTheme("dark", "#3366CC");
            var data = (JsonObject)Json.Parse(File.ReadAllText(AppEnv.SettingsFile));
            Check.Equal("{\"mode\": \"dark\", \"accent\": \"#3366cc\"}", Json.Serialize(data["theme"], false), "custom saved lower case");
            Check.Equal(("dark", "#3366cc"), Settings.LoadTheme(), "custom");
            // 壊れた値は既定に戻す
            foreach (var (content, mode, accent) in new[]
            {
                ("{\"theme\": {\"mode\": \"night\", \"accent\": \"pink\"}}", "dark", "cyan"),
                ("{\"theme\": {\"mode\": 1, \"accent\": \"#12345\"}}", "dark", "cyan"),
                ("{\"theme\": {\"mode\": \"light\", \"accent\": \"#12345g\"}}", "light", "cyan"),
                ("{\"theme\": {\"accent\": \"green\"}}", "dark", "green"),
                ("{\"theme\": {\"accent\": \"#ABCDEF\"}}", "dark", "#abcdef"),
                ("{\"theme\": \"dark\"}", "dark", "cyan"),
                ("not json", "dark", "cyan"),
            })
            {
                File.WriteAllText(AppEnv.SettingsFile, content, new UTF8Encoding(false));
                Check.Equal((mode, accent), Settings.LoadTheme(), content);
            }
            // 起動時の読み込み（Program が呼ぶ Theme.Load）
            using (new ThemeScope())
            {
                Settings.SaveTheme("light", "purple");
                Theme.Load();
                Check.Equal("light", Theme.Mode, "loaded mode");
                Check.Equal("purple", Theme.AccentChoice, "loaded accent");
                Check.True(!Theme.Dark, "light applies");
                Check.Equal(Theme.Build("purple", false).Accent, Theme.Accent, "purple accent");
            }
        }

        public static void ThemeDefaultIsCyan()
        {
            Check.Equal("dark", Theme.Mode, "default mode");
            Check.Equal("cyan", Theme.AccentChoice, "default accent");
            Check.Equal("cyan,green,blue,purple,magenta,orange,red,gray", string.Join(",", Theme.Presets.Select(p => p.Key)), "preset order");
            // 既定の色は先頭のプリセット（BaseColor の予備の色）と同じで、緑の色の組にはならない
            Check.Equal(Theme.DefaultAccent, Theme.Presets[0].Key, "default is first");
            Check.Equal(Theme.BaseColor(Theme.DefaultAccent).ToArgb(), Theme.BaseColor("unknown").ToArgb(), "fallback color");
            Check.Equal(Color.FromArgb(46, 220, 240).ToArgb(), Theme.Build("cyan", true).Accent.ToArgb(), "cyan");
            Check.Equal(Color.FromArgb(255, 90, 215).ToArgb(), Theme.Build("magenta", true).Accent.ToArgb(), "magenta");
        }

        public static void ThemeGreenKeepsPreviousAccent()
        {
            // 緑（以前の既定）のアクセント色は以前の色そのまま
            Check.Equal(Color.FromArgb(85, 255, 145).ToArgb(), Theme.Build("green", true).Accent.ToArgb(), "dark accent");
            Check.Equal(Color.FromArgb(0, 168, 73).ToArgb(), Theme.Build("green", false).Accent.ToArgb(), "light accent");
        }

        static readonly string[] ManyAccents = Theme.Presets.Select(p => p.Key)
            .Concat(new[] { "#ffffff", "#000000", "#ffff00", "#000080", "#808080", "#3366cc" }).ToArray();

        static (string Name, Color Color)[] PlainColors(Theme.Palette p) => new[]
        {
            ("heading", p.Heading), ("border", p.Border), ("button", p.ButtonFace), ("hover", p.Hover), ("pressed", p.Pressed),
        };

        public static void ThemePlainColorsIgnoreAccent()
        {
            // 普段の枠・見出し・ボタンの地は、どのアクセント色（緑も）でも同じグレー系
            foreach (var dark in new[] { true, false })
            {
                var first = PlainColors(Theme.Build("cyan", dark));
                foreach (var (name, color) in first)
                    Check.True(Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B)) <= 10, $"{name} is gray: {color}");
                foreach (var accent in ManyAccents)
                {
                    var same = PlainColors(Theme.Build(accent, dark));
                    for (var i = 0; i < first.Length; i++) Check.Equal(first[i].Color.ToArgb(), same[i].Color.ToArgb(), $"{accent} dark={dark} {first[i].Name}");
                }
                // マウスを乗せたボタンは、地が少し明るくなる
                var palette = Theme.Build("cyan", dark);
                Check.True(palette.Hover.GetBrightness() > palette.ButtonFace.GetBrightness(), $"hover is lighter dark={dark}");
            }
        }

        public static void ThemeColorsStayReadable()
        {
            // 見出しの文字・枠と、薄い色・暗い色を選んだときのアクセント色が、背景から読める（WCAG のコントラスト比）
            foreach (var accent in ManyAccents)
            {
                foreach (var dark in new[] { true, false })
                {
                    var palette = Theme.Build(accent, dark);
                    var window = dark ? Color.FromArgb(18, 25, 24) : Color.FromArgb(244, 249, 246);
                    var field = dark ? Color.FromArgb(30, 40, 39) : Color.White;
                    var text = dark ? Color.FromArgb(233, 244, 238) : Color.FromArgb(20, 40, 32);
                    var what = accent + (dark ? " dark" : " light");
                    void Ratio(string name, Color a, Color b, double least) =>
                        Check.True(Theme.Contrast(a, b) >= least, $"{what} {name} {Theme.Contrast(a, b)}");
                    Ratio("heading", palette.Heading, window, 5.5);
                    if (accent != "green" || dark) Ratio("accent", palette.Accent, window, 3.0);  // ライトの緑は以前からの色のまま
                    Ratio("border on window", palette.Border, window, 3.0);
                    Ratio("border on field", palette.Border, field, 3.0);
                    Ratio("border on button", palette.Border, palette.ButtonFace, 3.0);
                    Ratio("button text", text, palette.ButtonFace, 7.0);
                    Ratio("hover text", text, palette.Hover, 7.0);
                    Ratio("pressed text", text, palette.Pressed, 7.0);
                }
            }
            Check.Equal("cyan", Theme.NormalizeAccent(null), "null");
            Check.Equal("#00ff00", Theme.NormalizeAccent("#00FF00"), "upper");
            Check.Equal("dark", Theme.NormalizeMode("Dark"), "case");
        }

        public static void ThemeSettingsDialogPreviewsAndCancels()
        {
            using (var scope = new GuiScope())
            using (new ThemeScope())
            {
                Theme.Set("dark", "green");
                var main = new Form();
                Theme.Apply(main);
                var heading = new Label { Text = "原文", Tag = "heading" };
                var check = new CheckBox { Text = "x", Checked = true };
                var field = new TextBox();
                var highlight = new Button { Text = "更新" };
                main.Controls.AddRange(new Control[] { heading, check, field, highlight });
                Theme.Highlight(highlight, true);
                scope.Own(main);
                main.Show();
                var dialog = new SettingsDialog("auto");
                scope.Own(dialog);
                dialog.Show();
                Pump(() => dialog.Visible, what: "dialog shown");
                Check.Equal("green", dialog.Swatches.Single(s => s.Selected).Accent, "green selected");
                Check.True(!dialog.CustomSwatch.Visible, "no custom swatch yet");
                // プリセットを押す：すぐに開いているウィンドウに反映される
                dialog.Swatches.First(s => s.Accent == "blue").PerformClick();
                Check.Equal("blue", Theme.AccentChoice, "blue chosen");
                var blue = Theme.Build("blue", true);
                Check.Equal(Theme.Build("green", true).Heading.ToArgb(), heading.ForeColor.ToArgb(), "heading not tinted");
                Check.Equal(Theme.Build("green", true).ButtonFace.ToArgb(), dialog.Ok.BackColor.ToArgb(), "dialog button not tinted");
                Check.Equal(blue.Accent.ToArgb(), highlight.BackColor.ToArgb(), "highlighted button recolored");
                Check.Equal(Theme.Field.ToArgb(), field.BackColor.ToArgb(), "field not tinted");
                Check.Equal(Color.FromArgb(18, 25, 24).ToArgb(), main.BackColor.ToArgb(), "window not tinted");
                // ライトに切り替える
                dialog.ThemeMode.SelectedIndex = 2;
                Check.True(!Theme.Dark, "light");
                Check.Equal(Color.FromArgb(244, 249, 246).ToArgb(), main.BackColor.ToArgb(), "light window");
                Check.Equal(Theme.Build("blue", false).Heading.ToArgb(), heading.ForeColor.ToArgb(), "light heading");
                // 自由に選んだ色
                dialog.PickColor = current => Color.FromArgb(0x33, 0x66, 0xCC);
                dialog.PickCustom();
                Check.Equal("#3366cc", dialog.AccentChoice, "custom chosen");
                Check.True(dialog.CustomSwatch.Visible && dialog.CustomSwatch.Selected, "custom swatch shown");
                Check.True(dialog.Swatches.All(s => !s.Selected), "presets not selected");
                Check.Equal(Theme.Build("#3366cc", false).Heading.ToArgb(), heading.ForeColor.ToArgb(), "custom heading");
                // 色の選択を閉じた（選ばなかった）ときは変えない
                dialog.PickColor = current => null;
                dialog.PickCustom();
                Check.Equal("#3366cc", dialog.AccentChoice, "picker cancelled");
                // キャンセル：元の色（ダーク・green）に戻す。保存もしない
                dialog.CancelButton_.PerformClick();
                Pump(() => !dialog.Visible, what: "dialog closed");
                Check.Equal(("dark", "green"), (Theme.Mode, Theme.AccentChoice), "restored");
                Check.Equal(Theme.Build("green", true).Heading.ToArgb(), heading.ForeColor.ToArgb(), "heading restored");
                Check.True(!File.Exists(AppEnv.SettingsFile) || !File.ReadAllText(AppEnv.SettingsFile).Contains("theme"), "not saved");
                // OK：選んだ色を残す
                var again = new SettingsDialog("auto");
                scope.Own(again);
                again.Show();
                again.Swatches.First(s => s.Accent == "orange").PerformClick();
                again.ThemeMode.SelectedIndex = 2;
                Check.Equal("light", again.ThemeModeChoice, "mode choice");
                again.Accept();
                Pump(() => !again.Visible, what: "accepted");
                Check.Equal(("light", "orange"), (Theme.Mode, Theme.AccentChoice), "kept after OK");
            }
        }

        public static void ThemeSwatchesFitWithCustomColor()
        {
            // 自由に選んだ色の見本が後から出ても、見本の行（右端は「その他の色…」）が切れない
            foreach (var language in new[] { "ja", "en" })
                using (var scope = new GuiScope())
                using (new ThemeScope())
                {
                    I18n.SetLanguage(language);
                    var dialog = new SettingsDialog(language);
                    scope.Own(dialog);
                    dialog.Show();
                    Pump(() => dialog.Visible, what: "dialog shown");
                    Check.True(!dialog.CustomSwatch.Visible, language + " no custom swatch yet");
                    dialog.PickColor = current => Color.FromArgb(0x33, 0x66, 0xCC);
                    dialog.PickCustom();
                    Check.True(dialog.CustomSwatch.Visible, language + " custom swatch");
                    var row = dialog.MoreColors.Parent;
                    Check.True(dialog.MoreColors.Right <= row.ClientSize.Width, $"{language} {dialog.MoreColors.Right} <= {row.ClientSize.Width}");
                    var right = dialog.PointToClient(row.PointToScreen(new Point(dialog.MoreColors.Right, 0))).X;
                    Check.True(right <= dialog.ClientSize.Width, $"{language} window {right} <= {dialog.ClientSize.Width}");
                }
        }

        public static void ThemeMainWindowSavesChoice()
        {
            using (var scope = new GuiScope())
            using (new ThemeScope())
            {
                var window = scope.Own(new MainWindow(0));
                Check.Equal(Theme.Heading.ToArgb(), window.Status.ForeColor.ToArgb(), "status heading");
                Theme.Set("light", "red");
                var red = Theme.Build("red", false);
                Check.Equal(red.Heading.ToArgb(), window.Status.ForeColor.ToArgb(), "status recolored");
                Check.Equal(red.Heading.ToArgb(), window.SourceLabel.ForeColor.ToArgb(), "source label");
                Check.Equal(red.Heading.ToArgb(), window.CacheBox.ForeColor.ToArgb(), "group title");
                Check.Equal(red.ButtonFace.ToArgb(), window.Toggle.BackColor.ToArgb(), "button");
                Check.Equal(Color.FromArgb(244, 249, 246).ToArgb(), window.BackColor.ToArgb(), "window");
                // 設定のウィンドウで OK を押すと保存し、次の起動（Theme.Load）でも同じ色
                SettingsDialog shown = null;
                window.BeginInvoke((Action)(() =>
                {
                    shown = Application.OpenForms.OfType<SettingsDialog>().FirstOrDefault();
                    shown.Swatches.First(s => s.Accent == "purple").PerformClick();
                    shown.ThemeMode.SelectedIndex = 1;
                    shown.Accept();
                }));
                window.ShowSettings();
                Check.True(shown != null, "dialog opened");
                Check.Equal(("dark", "purple"), Settings.LoadTheme(), "saved");
                Theme.Set("system", "green");
                Theme.Load();
                Check.Equal(("dark", "purple"), (Theme.Mode, Theme.AccentChoice), "loaded after restart");
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hwnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool BitBlt(IntPtr to, int x, int y, int width, int height, IntPtr from, int fromX, int fromY, int operation);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out ListRect rect);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetComboBoxInfo(IntPtr combo, ref ListInfo info);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct ListRect { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct ListInfo { public int Size; public ListRect Item, Button; public int State; public IntPtr Combo, Edit, List; }

        static IntPtr ListHandle(ComboBox combo)
        {
            var info = new ListInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ListInfo)) };
            Check.True(GetComboBoxInfo(combo.Handle, ref info) && info.List != IntPtr.Zero, "list handle");
            return info.List;
        }

        /// <summary>部品（開いた一覧も）のウィンドウの絵。print なら WM_PRINT で描かせ、そうでなければ今出ている画素を写す。</summary>
        static Bitmap WindowImage(IntPtr list, bool print)
        {
            GetWindowRect(list, out var rect);
            var image = new Bitmap(rect.Right - rect.Left, rect.Bottom - rect.Top);
            using (var g = Graphics.FromImage(image))
            {
                var to = g.GetHdc();
                if (print) SendMessage(list, 0x317, to, (IntPtr)(0x2 | 0x4 | 0x8));  // PRF_NONCLIENT | CLIENT | ERASEBKGND
                else
                {
                    var from = GetWindowDC(list);
                    BitBlt(to, 0, 0, image.Width, image.Height, from, 0, 0, 0x00CC0020);
                    ReleaseDC(list, from);
                }
                g.ReleaseHdc(to);
            }
            return image;
        }

        /// <summary>一覧の外枠（四辺の全部の画素）がアクセント色か。print は WM_PRINT、そうでなければ画面の画素。</summary>
        static void CheckListFrame(ComboBox combo, string what)
        {
            foreach (var print in new[] { false, true })
                using (var image = WindowImage(ListHandle(combo), print))
                {
                    var accent = Theme.Accent.ToArgb();
                    for (var x = 0; x < image.Width; x++)
                        foreach (var y in new[] { 0, image.Height - 1 })
                            if (image.GetPixel(x, y).ToArgb() != accent) throw new Exception($"{what} print={print} ({x},{y}) {image.GetPixel(x, y)} of {image.Size}");
                    for (var y = 0; y < image.Height; y++)
                        foreach (var x in new[] { 0, image.Width - 1 })
                            if (image.GetPixel(x, y).ToArgb() != accent) throw new Exception($"{what} print={print} ({x},{y}) {image.GetPixel(x, y)} of {image.Size}");
                    // 枠だけを描く：1 px 内側（項目・スクロールバー）までアクセント色で塗らない
                    Check.True(image.GetPixel(image.Width / 2, 2).ToArgb() != accent, what + " inside");
                }
        }

        /// <summary>欄の上の辺の中央の色を確かめる。線は半画素ずれて描かれるので、外の背景と線の色が半分ずつ混ざる。</summary>
        static void CheckComboEdge(ComboBox combo, Color line, string what)
        {
            Application.DoEvents();
            var expected = Theme.Mix(Theme.Window, line, 0.5);
            // 今画面に出ている画素（描き直しが届いたか）と、その場で描かせた絵の両方
            foreach (var drawn in new[] { false, true })
                using (var image = drawn ? new Bitmap(combo.Width, combo.Height) : WindowImage(combo.Handle, false))
                {
                    if (drawn) combo.DrawToBitmap(image, new Rectangle(Point.Empty, combo.Size));
                    var actual = image.GetPixel(combo.Width / 2, 0);
                    Check.True(Math.Abs(actual.R - expected.R) <= 3 && Math.Abs(actual.G - expected.G) <= 3 && Math.Abs(actual.B - expected.B) <= 3,
                               $"{what} drawn={drawn}: expected {expected}, got {actual}");
                }
        }

        /// <summary>部品の枠（四辺の中央）の色。画面の外に出た所は描かれないので、画面の中にある辺だけを見る。今出ている画素と、WM_PRINT で描かせた絵の両方で確かめる。</summary>
        static void CheckEdge(Control control, Color line, string what)
        {
            Application.DoEvents();  // 描き直しが届くのを待つ（出遅れないことも確かめる：時間は置かない）
            GetWindowRect(control.Handle, out var rect);
            var screen = Screen.FromControl(control).Bounds;
            foreach (var print in new[] { false, true })
                using (var image = WindowImage(control.Handle, print))
                {
                    var points = new[]
                    {
                        new Point(image.Width / 2, 0), new Point(0, image.Height / 2),
                        new Point(image.Width / 2, image.Height - 1), new Point(image.Width - 1, image.Height / 2),
                    }.Where(at => screen.Contains(rect.Left + at.X, rect.Top + at.Y)).ToList();
                    Check.True(points.Count >= 2, what + "on screen");
                    foreach (var at in points)
                        if (image.GetPixel(at.X, at.Y).ToArgb() != line.ToArgb())
                            throw new Exception($"{what} print={print} {at}: expected {line}, got {image.GetPixel(at.X, at.Y)}");
                }
        }

        /// <summary>マウスを部品の上に置いたのと同じにする（利用者のマウスは動かさず、ウィンドウのほうをマウスの下へ動かす）。</summary>
        static void HoverOver(Form form, Control control)
        {
            var cursor = Cursor.Position;
            var area = Screen.FromPoint(cursor).Bounds;
            // 画面の外に出た所は描かれないので、マウスが画面の端にあっても部品の全体が画面に入る位置にする
            var left = Math.Max(area.Left, Math.Min(cursor.X - 10, area.Right - control.Width));
            var top = Math.Max(area.Top, Math.Min(cursor.Y - 10, area.Bottom - control.Height));
            var now = control.PointToScreen(Point.Empty);
            form.Location = new Point(form.Left + left - now.X, form.Top + top - now.Y);
            now = control.PointToScreen(Point.Empty);
            SendMessage(control.Handle, 0x200, IntPtr.Zero, (IntPtr)((cursor.Y - now.Y) << 16 | (cursor.X - now.X)));  // WM_MOUSEMOVE
            Check.True(control.ClientRectangle.Contains(control.PointToClient(Cursor.Position)), "mouse is over " + control.GetType().Name);
        }

        public static void ThemeFramesUseAccentOnlyWhenFocused()
        {
            using (var scope = new GuiScope())
            using (new ThemeScope())
            {
                var form = new Form { StartPosition = FormStartPosition.Manual, Size = new Size(500, 460) };
                var other = new CheckBox { Text = "other", Location = new Point(20, 10) };
                var parts = new Control[]
                {
                    new TextBox(),
                    new TextBox { Multiline = true, Height = 60, ScrollBars = ScrollBars.Vertical },
                    new TextBox { Multiline = true, ReadOnly = true, Height = 40 },
                    new SuffixSpin { Suffix = " MB", Maximum = 100 },
                    new Button { Text = "button", Height = 30 },
                    new Button { Text = "OK", Height = 30 },  // 既定のボタン
                    new KeySequenceBox { KeySequence = "Ctrl+A" },
                };
                form.Controls.Add(other);
                var top = 50;
                foreach (var part in parts)
                {
                    part.Location = new Point(20, top);
                    part.Width = 300;
                    form.Controls.Add(part);
                    top += part.Height + 10;
                }
                form.AcceptButton = (Button)parts[5];
                Theme.Apply(form);
                scope.Own(form);
                form.Show();
                form.Activate();
                foreach (var (mode, accent) in new[] { ("dark", "cyan"), ("light", "magenta"), ("dark", "green") })
                {
                    other.Focus();
                    Pump(() => other.Focused, what: "other focused");
                    Theme.Set(mode, accent);
                    for (var i = 0; i < parts.Length; i++)
                    {
                        var part = parts[i];
                        var what = $"{mode} {accent} {i} {part.GetType().Name} ";
                        CheckEdge(part, Theme.Border, what + "normal");
                        HoverOver(form, part);
                        if (part is Button hover)
                        {
                            // ボタンはマウスを乗せている間もアクセント色。試験の見えないデスクトップには利用者のマウスが無く、
                            // メッセージを回すとすぐ離れた扱い（WM_MOUSELEAVE）になるので、回す前にその場で描かせて見る
                            using (var image = new Bitmap(hover.Width, hover.Height))
                            {
                                hover.DrawToBitmap(image, new Rectangle(Point.Empty, hover.Size));
                                Check.Equal(Theme.Accent.ToArgb(), image.GetPixel(hover.Width / 2, 0).ToArgb(), what + "hover");
                            }
                            CheckEdge(part, Theme.Border, what + "mouse left");
                        }
                        else CheckEdge(part, Theme.Border, what + "hover");
                        form.Location = new Point(40, 40);
                        if (part is KeySequenceBox keys) keys.FocusBox(); else part.Focus();
                        Check.True(part.ContainsFocus, what + "has focus");
                        CheckEdge(part, Theme.Accent, what + "focused");
                        // 選んだまま色を変えると、すぐに新しい色になる
                        Theme.Set(mode, "orange");
                        CheckEdge(part, Theme.Build("orange", mode == "dark").Accent, what + "recolored");
                        Theme.Set(mode, accent);
                        other.Focus();
                        CheckEdge(part, Theme.Border, what + "left");
                        part.Enabled = false;
                        CheckEdge(part, Theme.Border, what + "disabled");
                        part.Enabled = true;
                        CheckEdge(part, Theme.Border, what + "enabled again");
                        // 選んでいる部品が無効になったときも、枠を残さない
                        if (part is KeySequenceBox again) again.FocusBox(); else part.Focus();
                        part.Enabled = false;
                        CheckEdge(part, Theme.Border, what + "disabled while focused");
                        part.Enabled = true;
                        other.Focus();
                    }
                }
            }
        }

        public static void ThemeDefaultButtonFrameFollowsFocus()
        {
            // 本物のダイアログでも、OK（既定のボタン）は選んだときだけアクセント色の枠になる
            using (var scope = new GuiScope())
            using (new ThemeScope())
            {
                var dialog = scope.Own(new SettingsDialog("auto"));
                dialog.Show();
                dialog.Activate();
                dialog.Language.Focus();
                Pump(() => dialog.Language.Focused, what: "language focused");
                Check.True(dialog.AcceptButton == dialog.Ok, "OK is the default button");
                CheckEdge(dialog.Ok, Theme.Border, "default button");
                dialog.Ok.Focus();
                CheckEdge(dialog.Ok, Theme.Accent, "default button focused");
                CheckEdge(dialog.CancelButton_, Theme.Border, "cancel");
                dialog.CancelButton_.Focus();
                CheckEdge(dialog.Ok, Theme.Border, "default button left");
                CheckEdge(dialog.CancelButton_, Theme.Accent, "cancel focused");
            }
        }

        public static void ThemeComboFrameOnlyWhenSelected()
        {
            using (var scope = new GuiScope())
            using (new ThemeScope())
            {
                foreach (var (mode, accent) in new[] { ("dark", "cyan"), ("light", "magenta") })
                {
                    Theme.Set(mode, accent);
                    var form = new Form { StartPosition = FormStartPosition.Manual, Size = new Size(500, 300) };
                    var combo = new FitCombo { Location = new Point(20, 20), Width = 300 };
                    combo.Items.AddRange(new object[] { "a", "b", "c" });
                    combo.SelectedIndex = 0;
                    var other = new TextBox { Location = new Point(20, 120), Width = 300 };
                    form.Controls.AddRange(new Control[] { other, combo });
                    Theme.Apply(form);
                    scope.Own(form);
                    form.Show();
                    form.Activate();
                    other.Focus();
                    Pump(() => other.Focused, what: "other focused");
                    var what = mode + " ";
                    Check.True(!Theme.ComboFramed(combo), what + "normal");
                    CheckComboEdge(combo, Theme.Border, what + "normal edge");
                    HoverOver(form, combo);
                    Check.True(!Theme.ComboFramed(combo), what + "hover");
                    CheckComboEdge(combo, Theme.Border, what + "hover edge");
                    combo.Focus();
                    Check.True(combo.Focused && Theme.ComboFramed(combo), what + "focused");
                    CheckComboEdge(combo, Theme.Accent, what + "focused edge");
                    combo.DroppedDown = true;
                    Check.True(Theme.ComboFramed(combo), what + "open");
                    CheckComboEdge(combo, Theme.Accent, what + "open edge");
                    combo.DroppedDown = false;
                    other.Focus();
                    Check.True(!Theme.ComboFramed(combo), what + "left");
                    CheckComboEdge(combo, Theme.Border, what + "left edge");
                    // フォーカスが無くても、一覧を開いている間は付ける
                    combo.DroppedDown = true;
                    Check.True(combo.DroppedDown && !combo.Focused, what + "opened without focus");
                    Check.True(Theme.ComboFramed(combo), what + "open without focus");
                    CheckComboEdge(combo, Theme.Accent, what + "open without focus edge");
                    combo.DroppedDown = false;
                    CheckComboEdge(combo, Theme.Border, what + "closed without focus edge");
                    combo.Focus();
                    combo.Enabled = false;
                    Check.True(!Theme.ComboFramed(combo), what + "disabled");
                    CheckComboEdge(combo, Theme.Border, what + "disabled edge");
                    form.Close();
                }
            }
        }

        /// <summary>選んだ入力欄が広がっても、右と下までアクセント色の枠になる（比較のウィンドウは結果が届くたびに表を並べ直す）。</summary>
        public static void ThemeFocusedFieldKeepsFrameWhenResized()
        {
            using (var scope = new GuiScope())
            using (new ThemeScope())
            {
                foreach (var (mode, accent) in new[] { ("dark", "cyan"), ("light", "magenta") })
                {
                    Theme.Set(mode, accent);
                    var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Size = new Size(600, 500) };
                    var box = new TextBox { Location = new Point(20, 20), Size = new Size(200, 120), Multiline = true, ReadOnly = true,
                        ScrollBars = ScrollBars.Vertical, Text = "a\r\nb" };
                    form.Controls.Add(box);
                    Theme.Apply(form);
                    scope.Own(form);
                    form.Show();
                    box.Focus();
                    CheckEdge(box, Theme.Accent, mode + " focused");
                    box.Width = 280;  // 比較のウィンドウでは列が増えるたびに幅だけが変わる
                    CheckEdge(box, Theme.Accent, mode + " wider");
                    box.Size = new Size(320, 260);
                    CheckEdge(box, Theme.Accent, mode + " grown");
                    box.Size = new Size(150, 90);
                    CheckEdge(box, Theme.Accent, mode + " shrunk");
                    // スクロールバーは WM_NCPAINT を通らずに描き直される（文字が増えて大きさが変わる・マウスを乗せる・押す）
                    box.Text = string.Join("\r\n", Enumerable.Range(1, 60));
                    CheckEdge(box, Theme.Accent, mode + " scroll range");
                    GetWindowRect(box.Handle, out var bar);
                    var at = (IntPtr)(((bar.Top + 30) << 16) | ((bar.Right - 5) & 0xFFFF));  // 画面の座標
                    SendMessage(box.Handle, 0xA0, (IntPtr)7, at);  // WM_NCMOUSEMOVE, HTVSCROLL
                    var until = DateTime.UtcNow.AddMilliseconds(2500);
                    while (DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(20); }  // バーはマウスが離れて約 1.3 秒後に細く戻り、そのとき右の枠も描き直す。それより後まで待つ
                    CheckEdge(box, Theme.Accent, mode + " scroll bar hovered");
                    SendMessage(box.Handle, 0x115, (IntPtr)1, IntPtr.Zero);  // WM_VSCROLL, SB_LINEDOWN
                    CheckEdge(box, Theme.Accent, mode + " scrolled");
                    SendMessage(box.Handle, 0x2A2, IntPtr.Zero, IntPtr.Zero);  // WM_NCMOUSELEAVE
                    CheckEdge(box, Theme.Accent, mode + " scroll bar left");
                    // 描き直しのタイマー（約 3 秒）が止まった後も、右の線が残っている
                    until = DateTime.UtcNow.AddMilliseconds(4500);
                    while (DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(20); }
                    CheckEdge(box, Theme.Accent, mode + " after the redraw timer");
                    form.Close();
                }
            }
        }

        public static void ThemeSelectedRowIsFramedWithAccent()
        {
            using (var scope = new GuiScope())
            using (new ThemeScope())
            {
                foreach (var (mode, accent) in new[] { ("dark", "cyan"), ("light", "magenta") })
                {
                    Theme.Set(mode, accent);
                    var form = new Form { StartPosition = FormStartPosition.Manual, Size = new Size(500, 300) };
                    var grid = new DataGridView { Location = new Point(10, 10), Size = new Size(460, 200), RowHeadersVisible = false,
                        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, AllowUserToAddRows = false };
                    grid.Columns.Add("a", "a");
                    grid.Columns.Add("b", "b");
                    grid.Columns[0].Width = 100;
                    grid.Columns[1].Width = 150;
                    grid.Rows.Add("1", "x");
                    grid.Rows.Add("2", "y");
                    form.Controls.Add(grid);
                    Theme.Apply(form);
                    scope.Own(form);
                    form.Show();
                    grid.ClearSelection();
                    grid.Rows[1].Selected = true;
                    Application.DoEvents();
                    using (var image = new Bitmap(grid.Width, grid.Height))
                    {
                        grid.DrawToBitmap(image, new Rectangle(Point.Empty, grid.Size));
                        var selected = grid.GetRowDisplayRectangle(1, false);
                        var other = grid.GetRowDisplayRectangle(0, false);
                        var what = mode + " ";
                        Check.Equal(Theme.Accent.ToArgb(), image.GetPixel(50, selected.Top).ToArgb(), what + "top line of the selected row");
                        Check.Equal(Theme.Accent.ToArgb(), image.GetPixel(0, selected.Top + selected.Height / 2).ToArgb(), what + "left line");
                        Check.Equal(Theme.Accent.ToArgb(), image.GetPixel(249, selected.Top + selected.Height / 2).ToArgb(), what + "right line at the last column");
                        Check.True(image.GetPixel(300, selected.Top).ToArgb() != Theme.Accent.ToArgb(), what + "no line right of the columns");
                        Check.True(image.GetPixel(50, other.Top).ToArgb() != Theme.Accent.ToArgb(), what + "other row is not framed");
                    }
                    form.Close();
                }
            }
        }

        public static void ThemeComboListFrameUsesAccent()
        {
            using (var scope = new GuiScope())
            using (new ThemeScope())
            {
                var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(50, 50), Size = new Size(500, 300) };
                var few = new FitCombo { Location = new Point(20, 20), Width = 300 };
                few.Items.AddRange(new object[] { "a", "b", "c", "d" });
                var many = new FitCombo { Location = new Point(20, 80), Width = 300, IntegralHeight = false, MaxDropDownItems = 8 };
                many.Items.AddRange(Enumerable.Range(0, 60).Select(i => (object)("item " + i)).ToArray());
                few.SelectedIndex = many.SelectedIndex = 0;
                form.Controls.AddRange(new Control[] { few, many });
                Theme.Apply(form);
                scope.Own(form);
                form.Show();
                form.Activate();
                foreach (var (mode, accent) in new[] { ("dark", "cyan"), ("dark", "magenta"), ("light", "cyan"), ("light", "#3366cc") })
                {
                    Theme.Set(mode, accent);  // 作った後の一覧にも、変えた後の色を使う
                    foreach (var combo in new[] { few, many })
                    {
                        var what = $"{mode} {accent} {combo.Items.Count}";
                        combo.Focus();
                        combo.SelectedIndex = 0;
                        combo.DroppedDown = true;
                        PumpFor(0.3);
                        CheckListFrame(combo, what + " open");
                        for (var i = 0; i < 12; i++)
                        {
                            SendMessage(combo.Handle, 0x100, (IntPtr)0x28, IntPtr.Zero);  // ↓
                            CheckListFrame(combo, what + " down " + i);
                        }
                        Check.Equal(Math.Min(12, combo.Items.Count - 1), combo.SelectedIndex, what + " moved");
                        SendMessage(combo.Handle, 0x100, (IntPtr)0x26, IntPtr.Zero);  // ↑
                        CheckListFrame(combo, what + " up");
                        var list = ListHandle(combo);
                        SendMessage(list, 0x115, (IntPtr)3, IntPtr.Zero);  // WM_VSCROLL：SB_PAGEDOWN
                        CheckListFrame(combo, what + " scrolled");
                        SendMessage(list, 0x200, IntPtr.Zero, (IntPtr)(30 << 16 | 30));  // WM_MOUSEMOVE
                        PumpFor(0.1);
                        CheckListFrame(combo, what + " mouse");
                        combo.DroppedDown = false;
                    }
                }
                // ハンドルを作り直しても、新しい一覧に付く
                var before = ListHandle(few);
                few.RightToLeft = RightToLeft.Yes;
                few.RightToLeft = RightToLeft.No;
                Check.True(ListHandle(few) != before, "list recreated");
                few.DroppedDown = true;
                PumpFor(0.3);
                CheckListFrame(few, "recreated");
                few.DroppedDown = false;
                form.Controls.Remove(few);
                few.Dispose();
                Application.DoEvents();
            }
        }
    }
}
