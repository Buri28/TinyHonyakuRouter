// 「⚙ 設定」のダイアログ（表示言語・ホットキー・画面の色）と、キーを押して決める入力欄。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Gui.Quick;

namespace TinyHonyakuRouter.Gui.Dialogs
{
    /// <summary>キーの入力欄（Qt の QKeySequenceEdit。1つの組み合わせだけ、右に消去のボタン）。値は Qt の PortableText と同じ書き方。</summary>
    sealed class KeySequenceBox : UserControl
    {
        readonly TextBox box;
        readonly Button clear;
        readonly Panel inner;
        string sequence = "";

        public KeySequenceBox()
        {
            AutoSize = false;
            Padding = new Padding(1);
            box = new TextBox { BorderStyle = BorderStyle.None, ReadOnly = true, ShortcutsEnabled = false, Dock = DockStyle.Fill, Tag = "keep-colors" };
            clear = new Button { Text = "×", FlatStyle = FlatStyle.Flat, Dock = DockStyle.Right, Width = Ui.S(22), TabStop = false, Tag = "keep-colors" };
            clear.FlatAppearance.BorderSize = 0;
            clear.Click += (s, e) => { KeySequence = ""; box.Focus(); };
            inner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(4), Ui.S(3), 0, 0) };
            inner.Controls.Add(box);
            Controls.Add(inner);
            Controls.Add(clear);
            Height = box.PreferredHeight + Ui.S(8);
            box.PreviewKeyDown += (s, e) => e.IsInputKey = true;
            box.KeyDown += OnKey;
            // 枠はフォーカスのあるときだけアクセント色（Theme.Edge）
            foreach (var part in new Control[] { box, clear })
            {
                part.GotFocus += (s, e) => Invalidate();
                part.LostFocus += (s, e) => Invalidate();
            }
            EnabledChanged += (s, e) => { box.ForeColor = Enabled ? Theme.Text : Theme.Dim; clear.Visible = Enabled && sequence.Length > 0; Invalidate(); };
            Recolor();
            Theme.Changed += Recolor;  // 設定のウィンドウで画面の色を選び直したとき
        }

        void Recolor()
        {
            BackColor = inner.BackColor = box.BackColor = clear.BackColor = Theme.Field;
            box.ForeColor = Enabled ? Theme.Text : Theme.Dim;
            clear.ForeColor = Theme.Text;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Theme.Changed -= Recolor;
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Edge(this))) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        public new event EventHandler TextChanged;

        public string KeySequence
        {
            get => sequence;
            set
            {
                sequence = Hotkeys.Normalize(value ?? "");
                box.Text = sequence;
                clear.Visible = Enabled && sequence.Length > 0;
                TextChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public void FocusBox() => box.Focus();

        [DllImport("user32.dll")] static extern short GetKeyState(int vk);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);

        static bool Win => (GetKeyState(0x5B) & 0x8000) != 0 || (GetKeyState(0x5C) & 0x8000) != 0;

        void OnKey(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            var name = KeyName(e.KeyCode);
            if (name == null) return;  // 修飾キーだけ
            var parts = new List<string>();
            if (e.Control) parts.Add("Ctrl");
            if (e.Alt) parts.Add("Alt");
            if (e.Shift) parts.Add("Shift");
            if (Win) parts.Add("Meta");
            parts.Add(name);
            KeySequence = string.Join("+", parts);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Alt の組み合わせ・Tab なども入力として受ける（メニューやフォーカスの移動にしない）
            if (box.Focused && (msg.Msg == 0x100 || msg.Msg == 0x104))
            {
                OnKey(box, new KeyEventArgs(keyData));
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>Qt の PortableText のキーの名前。修飾キーだけなら null。</summary>
        public static string KeyName(Keys key)
        {
            if (key >= Keys.A && key <= Keys.Z) return ((char)('A' + (key - Keys.A))).ToString();
            if (key >= Keys.D0 && key <= Keys.D9) return ((char)('0' + (key - Keys.D0))).ToString();
            if (key >= Keys.NumPad0 && key <= Keys.NumPad9) return ((char)('0' + (key - Keys.NumPad0))).ToString();
            if (key >= Keys.F1 && key <= Keys.F24) return "F" + (1 + (key - Keys.F1));
            switch (key)
            {
                case Keys.ShiftKey: case Keys.ControlKey: case Keys.Menu: case Keys.LWin: case Keys.RWin:
                case Keys.LShiftKey: case Keys.RShiftKey: case Keys.LControlKey: case Keys.RControlKey:
                case Keys.LMenu: case Keys.RMenu:
                    return null;
                case Keys.Space: return "Space";
                case Keys.PageUp: return "PgUp";
                case Keys.PageDown: return "PgDown";
                case Keys.End: return "End";
                case Keys.Home: return "Home";
                case Keys.Left: return "Left";
                case Keys.Up: return "Up";
                case Keys.Right: return "Right";
                case Keys.Down: return "Down";
                case Keys.Insert: return "Ins";
                case Keys.Delete: return "Del";
                case Keys.Pause: return "Pause";
                case Keys.PrintScreen: return "Print";
                case Keys.Tab: return "Tab";
                case Keys.Escape: return "Esc";
                case Keys.Enter: return "Return";
                case Keys.Back: return "Backspace";
            }
            var ch = MapVirtualKey((uint)key, 2) & 0x7FFF;  // MAPVK_VK_TO_CHAR
            return ch > 32 ? ((char)ch).ToString().ToUpperInvariant() : key.ToString();
        }
    }

    /// <summary>アクセント色の見本のボタン。今の明るさで実際に使う色（読めるように明るさを寄せた色）で塗り、選んでいる色は外側に太い輪を描く。
    /// 輪の色は、フォーカスがあるときだけアクセント色。</summary>
    sealed class ColorSwatch : Button
    {
        /// <summary>プリセットの名前か "#rrggbb"。自由に選んだ色の見本で、まだ選んでいなければ null。</summary>
        public string Accent;
        bool selected, hover;

        public ColorSwatch(string accent, string name)
        {
            Accent = accent;
            Tag = "keep-colors";  // Theme に塗らせない（自分で描く）
            AccessibleName = name;
            AccessibleRole = AccessibleRole.PushButton;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Size = MinimumSize = Ui.S(26, 26);
            Text = name;  // 描かない（OnPaint は色だけ）。読み上げ・ウィンドウの文字として色の名前を持つ
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public bool Selected
        {
            get => selected;
            set { if (selected != value) { selected = value; Invalidate(); } }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Window);
            if (Accent == null) return;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var color = Theme.Build(Accent, Theme.Dark).Accent;
            var inset = Ui.S(4);
            var box = new RectangleF(inset, inset, Width - 2 * inset - 1, Height - 2 * inset - 1);
            using (var path = Theme.Rounded(box, Ui.S(3)))
            using (var brush = new SolidBrush(color))
                g.FillPath(brush, path);
            if (selected || hover || Focused)
            {
                var width = selected ? Math.Max(2f, Ui.S(2)) : 1f;
                var ring = new RectangleF(width / 2 + 0.5f, width / 2 + 0.5f, Width - width - 1, Height - width - 1);
                using (var path = Theme.Rounded(ring, Ui.S(5)))
                using (var pen = new Pen(Focused ? Theme.Accent : selected ? Theme.Text : Theme.Border, width))
                    g.DrawPath(pen, path);
            }
        }
    }

    /// <summary>画面の表示言語（翻訳の言語 en / ja はここでは変えない）と、選んだ文字を訳すホットキー。</summary>
    sealed class SettingsDialog : DialogBase
    {
        public readonly ComboBox Language;
        public readonly CheckBox HotkeyEnabled;
        public readonly Label HotkeyLabel, HotkeyError;
        public readonly KeySequenceBox HotkeyKey;
        public readonly Button HotkeyReset, Ok, CancelButton_;
        static readonly string[] Values = { "auto", "ja", "en" };

        public SettingsDialog(string choice, (bool Enabled, string Key)? hotkey = null)
        {
            Text = I18n.Tr("settings.title");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            var column = Ui.Column();
            var form = Ui.Form();
            Language = new FitCombo { DropDownStyle = ComboBoxStyle.DropDownList };
            // 日本語・English はその言語で書く（どちらの表示でも見つけられるように）
            Language.Items.AddRange(new object[] { I18n.Tr("settings.auto"), "日本語", "English" });
            Language.SelectedIndex = Math.Max(0, Array.IndexOf(Values, choice));
            Ui.FormRow(form, Ui.Label(I18n.Tr("settings.language")), Language);
            Ui.Add(column, form);
            var name = I18n.SystemLocaleName();
            var auto = I18n.Resolve("auto", name);
            Ui.Add(column, Ui.Wrapping(I18n.Tr("settings.auto_hint", ("locale", string.IsNullOrEmpty(name) ? "?" : name),
                                                       ("language", auto == "ja" ? "日本語" : "English"))));
            var value = hotkey ?? (true, Hotkeys.DefaultKey);
            var group = new FitGroup { Text = I18n.Tr("settings.hotkey_group") };
            var inner = Ui.Column(new Padding(0));
            HotkeyEnabled = new CheckBox { Text = I18n.Tr("settings.hotkey_enabled"), AutoSize = true, Checked = value.Enabled, UseMnemonic = false };
            Ui.Add(inner, HotkeyEnabled);
            HotkeyLabel = Ui.Label(I18n.Tr("settings.hotkey_key"));
            HotkeyKey = new KeySequenceBox { KeySequence = value.Key };
            HotkeyReset = Ui.Button(I18n.Tr("settings.hotkey_reset"), (s, e) => HotkeyKey.KeySequence = Hotkeys.DefaultKey);
            var keyRow = Ui.Row(HotkeyLabel, Ui.Grow(HotkeyKey), HotkeyReset);
            HotkeyKey.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Ui.Add(inner, keyRow);
            Ui.Add(inner, Ui.Wrapping(I18n.Tr("settings.hotkey_hint")));
            HotkeyError = Ui.Wrapping();
            HotkeyError.Tag = "error";
            HotkeyError.ForeColor = Theme.Error;
            HotkeyError.Visible = false;
            Ui.Add(inner, HotkeyError);
            inner.Dock = DockStyle.Fill;
            group.Controls.Add(inner);
            Ui.Add(column, group);
            HotkeyEnabled.CheckedChanged += (s, e) => HotkeyControls();
            HotkeyControls();
            Ui.Add(column, AppearanceGroup());
            Ok = Ui.Button(I18n.Tr("settings.ok"), (s, e) => Accept());
            CancelButton_ = Ui.Button(I18n.Tr("settings.cancel"), (s, e) => { DialogResult = DialogResult.Cancel; Close(); });
            Ui.Add(column, Ui.Row(null, Ok, CancelButton_));
            AcceptButton = Ok;
            CancelButton = CancelButton_;
            // 自由に選んだ色の見本が後から出ても「その他の色…」が切れないように、見本を出した状態で幅を決める
            CustomSwatch.Visible = true;
            FitTo(column, 460);
            ShowAccent();
            // 選んだ色はすぐに開いているウィンドウに反映する（見ながら選べるように）。OK 以外で閉じたら元の色に戻す
            Theme.Changed += OnThemeChanged;
            FormClosed += (s, e) =>
            {
                Theme.Changed -= OnThemeChanged;
                tips.Dispose();
                if (DialogResult != DialogResult.OK) Theme.Set(initialTheme.Mode, initialTheme.Accent);
            };
        }

        void HotkeyControls()
        {
            var on = HotkeyEnabled.Checked;
            HotkeyLabel.Enabled = HotkeyKey.Enabled = HotkeyReset.Enabled = on;
            HotkeyLabel.ForeColor = on ? Theme.Text : Theme.Dim;
        }

        // ---- 画面の色（明るさ・アクセント色）

        public ComboBox ThemeMode;
        public ColorSwatch[] Swatches;
        public ColorSwatch CustomSwatch;
        public Button MoreColors;
        readonly (string Mode, string Accent) initialTheme = (Theme.Mode, Theme.AccentChoice);
        string accent = Theme.AccentChoice;
        /// <summary>「その他の色…」で開く色の選択（試験で差し替える）。選ばなければ null。</summary>
        public Func<Color, Color?> PickColor;

        /// <summary>選んでいる明るさ（system・dark・light）とアクセント色（プリセットの名前か "#rrggbb"）。</summary>
        public string ThemeModeChoice => Theme.Modes[Math.Max(0, ThemeMode.SelectedIndex)];
        public string AccentChoice => accent;

        FitGroup AppearanceGroup()
        {
            var group = new FitGroup { Text = I18n.Tr("settings.appearance_group") };
            var inner = Ui.Column(new Padding(0));
            var form = Ui.Form();
            ThemeMode = new FitCombo { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = I18n.Tr("settings.theme_mode") };
            ThemeMode.Items.AddRange(new object[] { I18n.Tr("settings.theme_system"), I18n.Tr("settings.theme_dark"), I18n.Tr("settings.theme_light") });
            ThemeMode.SelectedIndex = Math.Max(0, Array.IndexOf(Theme.Modes, Theme.Mode));
            // 一覧を開いたまま上下のキーで動かしている間は反映しない（閉じたときに反映する）
            ThemeMode.SelectedIndexChanged += (s, e) => { if (!ThemeMode.DroppedDown) Preview(); };
            ThemeMode.DropDownClosed += (s, e) => Preview();
            Ui.FormRow(form, Ui.Label(I18n.Tr("settings.theme_mode")), ThemeMode);
            var items = new List<object>();
            Swatches = new ColorSwatch[Theme.Presets.Length];
            for (var i = 0; i < Theme.Presets.Length; i++)
            {
                var key = Theme.Presets[i].Key;
                var swatch = new ColorSwatch(key, I18n.Tr("settings.accent_" + key));
                swatch.Click += (s, e) => ChooseAccent(key);
                tips.SetToolTip(swatch, swatch.AccessibleName);
                Swatches[i] = swatch;
                items.Add(swatch);
            }
            CustomSwatch = new ColorSwatch(Theme.ParseHex(accent) != null ? accent : null, "");
            CustomSwatch.Click += (s, e) => { if (CustomSwatch.Accent != null) ChooseAccent(CustomSwatch.Accent); };
            items.Add(CustomSwatch);
            MoreColors = Ui.Button(I18n.Tr("settings.accent_more"), (s, e) => PickCustom());
            items.Add(MoreColors);
            items.Add(null);
            var swatchRow = Ui.Row(items.ToArray());
            foreach (var swatch in Swatches) swatch.Margin = new Padding(swatch == Swatches[0] ? 0 : Ui.S(4), 0, 0, 0);
            CustomSwatch.Margin = new Padding(Ui.S(4), 0, 0, 0);
            MoreColors.Margin = new Padding(Ui.S(8), 0, 0, 0);
            Ui.FormRow(form, Ui.Label(I18n.Tr("settings.accent")), swatchRow);
            swatchRow.Dock = DockStyle.Fill;
            Ui.Add(inner, form);
            Ui.Add(inner, Ui.Wrapping(I18n.Tr("settings.appearance_hint")));
            inner.Dock = DockStyle.Fill;
            group.Controls.Add(inner);
            PickColor = current =>
            {
                using (var dialog = new ColorDialog { Color = current, FullOpen = true, AnyColor = true })
                    return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Color : (Color?)null;
            };
            ShowAccent();
            return group;
        }

        readonly ToolTip tips = new ToolTip();

        void ChooseAccent(string key)
        {
            accent = Theme.NormalizeAccent(key);
            Preview();
        }

        /// <summary>「その他の色…」：Windows の色の選択で好きな色を選ぶ。</summary>
        public void PickCustom()
        {
            var picked = PickColor(Theme.BaseColor(accent));
            if (picked == null) return;
            ChooseAccent(Theme.Hex(picked.Value));
        }

        void Preview()
        {
            Theme.Set(ThemeModeChoice, accent);
            ShowAccent();
        }

        /// <summary>選んでいる色の印と、自由に選んだ色の見本（選んだことがあるときだけ出す）。</summary>
        void ShowAccent()
        {
            foreach (var swatch in Swatches) swatch.Selected = swatch.Accent == accent;
            if (Theme.ParseHex(accent) != null) CustomSwatch.Accent = accent;
            CustomSwatch.Visible = CustomSwatch.Accent != null;
            CustomSwatch.Selected = CustomSwatch.Accent == accent;
            if (CustomSwatch.Accent != null)
            {
                CustomSwatch.AccessibleName = CustomSwatch.Text = I18n.Tr("settings.accent_custom", ("color", CustomSwatch.Accent));
                tips.SetToolTip(CustomSwatch, CustomSwatch.AccessibleName);
            }
            foreach (var swatch in Swatches) swatch.Invalidate();
            CustomSwatch.Invalidate();
        }

        void OnThemeChanged()
        {
            HotkeyControls();  // 塗り直しで無効の文字の色が戻るので付け直す
            ShowAccent();
        }

        public string Choice => Values[Math.Max(0, Language.SelectedIndex)];

        /// <summary>(使う, キー)。キーは "Ctrl+Alt+T" のような PortableText（消したときは ""）。</summary>
        public (bool Enabled, string Key) Hotkey => (HotkeyEnabled.Checked, HotkeyKey.KeySequence);

        public void Accept()
        {
            // オフにしたキーは確かめない（空のまま）。そのときは前のキーを残す。
            if (HotkeyEnabled.Checked && Hotkeys.Parse(Hotkey.Key) == null)
            {
                HotkeyError.Text = I18n.Tr("settings.hotkey_invalid");
                HotkeyError.Visible = true;
                HotkeyKey.FocusBox();
                var height = Controls[0].GetPreferredSize(new Size(ClientSize.Width, 0)).Height;
                if (height > ClientSize.Height) ClientSize = new Size(ClientSize.Width, height);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    // ---- 辞書の編集
}
