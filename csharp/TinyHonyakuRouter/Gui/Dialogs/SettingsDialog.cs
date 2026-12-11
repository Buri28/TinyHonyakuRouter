// 「⚙ 設定」のダイアログ（表示言語・ホットキー）と、キーを押して決める入力欄。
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
        string sequence = "";

        public KeySequenceBox()
        {
            AutoSize = false;
            BackColor = Theme.Field;
            Padding = new Padding(1);
            box = new TextBox { BorderStyle = BorderStyle.None, ReadOnly = true, BackColor = Theme.Field, ForeColor = Theme.Text, ShortcutsEnabled = false, Dock = DockStyle.Fill, Tag = "keep-colors" };
            clear = new Button { Text = "×", FlatStyle = FlatStyle.Flat, Dock = DockStyle.Right, Width = Ui.S(22), TabStop = false, Tag = "keep-colors", BackColor = Theme.Field, ForeColor = Theme.Text };
            clear.FlatAppearance.BorderSize = 0;
            clear.Click += (s, e) => { KeySequence = ""; box.Focus(); };
            var inner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(4), Ui.S(3), 0, 0), BackColor = Theme.Field };
            inner.Controls.Add(box);
            Controls.Add(inner);
            Controls.Add(clear);
            Height = box.PreferredHeight + Ui.S(8);
            box.PreviewKeyDown += (s, e) => e.IsInputKey = true;
            box.KeyDown += OnKey;
            EnabledChanged += (s, e) => { box.ForeColor = Enabled ? Theme.Text : Theme.Dim; clear.Visible = Enabled && sequence.Length > 0; };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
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
            Ok = Ui.Button(I18n.Tr("settings.ok"), (s, e) => Accept());
            CancelButton_ = Ui.Button(I18n.Tr("settings.cancel"), (s, e) => { DialogResult = DialogResult.Cancel; Close(); });
            Ui.Add(column, Ui.Row(null, Ok, CancelButton_));
            AcceptButton = Ok;
            CancelButton = CancelButton_;
            FitTo(column, 460);
        }

        void HotkeyControls()
        {
            var on = HotkeyEnabled.Checked;
            HotkeyLabel.Enabled = HotkeyKey.Enabled = HotkeyReset.Enabled = on;
            HotkeyLabel.ForeColor = on ? Theme.Text : Theme.Dim;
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
