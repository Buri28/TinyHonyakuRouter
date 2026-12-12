// テーマに合わせたメッセージボックス。
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TinyHonyakuRouter.Gui.Common
{
    /// <summary>ボタンの文字を決められるメッセージ（QMessageBox）。押したボタンの番号を返す（Esc・× は escape の番号）。</summary>
    sealed class MessageDialog : Form
    {
        public int Clicked = -1;

        public MessageDialog(IWin32Window owner, string title, string text, string informative, MessageBoxIcon icon,
                             string[] buttons, int defaultButton, int escapeButton, Control extra = null)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = owner == null;
            StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            AutoScaleMode = AutoScaleMode.None;
            Theme.Apply(this);
            var column = Ui.Column(new Padding(Ui.S(14)));
            var picture = new PictureBox { Size = Ui.S(32, 32), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 0, Ui.S(12), 0) };
            var systemIcon = icon == MessageBoxIcon.Warning ? SystemIcons.Warning : icon == MessageBoxIcon.Error ? SystemIcons.Error
                : icon == MessageBoxIcon.Information ? SystemIcons.Information : null;
            if (systemIcon != null) picture.Image = systemIcon.ToBitmap();
            var texts = Ui.Column(new Padding(0));
            var main = new Label { Text = text, AutoSize = true, MaximumSize = new Size(Ui.S(520), 0), UseMnemonic = false };
            Ui.Add(texts, main);
            if (!string.IsNullOrEmpty(informative))
                Ui.Add(texts, new Label { Text = informative, AutoSize = true, MaximumSize = new Size(Ui.S(520), 0), UseMnemonic = false });
            var top = Ui.Row(picture, Ui.Grow(texts));
            picture.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            Ui.Add(column, top);
            if (extra != null) Ui.Add(column, extra);
            var items = new List<object> { null };
            for (var i = 0; i < buttons.Length; i++)
            {
                var index = i;
                var button = Ui.Button(buttons[i], (s, e) => { Clicked = index; Close(); });
                button.MinimumSize = new Size(Ui.S(80), 0);
                items.Add(button);
                if (i == defaultButton) AcceptButton = button;
                if (i == escapeButton) CancelButton = button;
            }
            var row = Ui.Row(items.ToArray());
            row.Margin = new Padding(0, Ui.S(12), 0, 0);
            Ui.Add(column, row);
            column.Dock = DockStyle.None;
            Controls.Add(column);
            Load += (s, e) =>
            {
                Clicked = -1;
                ActiveControl = AcceptButton as Control;  // まだ表示されていないので Focus() は効かない
            };
            FormClosed += (s, e) => { if (Clicked < 0) Clicked = escapeButton; };
            if (owner == null) Icon = AppIcon.Icon;
        }
    }
}
