using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Gui.Quick;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Gui.Dialogs
{
    sealed class ComparisonDialog : DialogBase
    {
        readonly FitCombo from = new FitCombo(), to = new FitCombo();
        readonly TextBox input = Ui.TextArea();
        readonly Label summary = Ui.Label();
        readonly Label googleError = Ui.Label();
        readonly Button run, google, close;
        readonly Panel viewport = new Panel { AutoScroll = true };
        internal readonly TableLayoutPanel Table = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4 };
        readonly string[] sources;
        static readonly string[] targets = { "ja", "en" };
        bool busy;

        static string T(string ja, string en) => I18n.Current == "ja" ? ja : en;
        static string Caption(string code) => Language.Name(code) + " (" + code + ")";

        /// <param name="runOnShow">開いたとき、原文があればすぐ一括翻訳する（メイン画面の「モデル比較」から開いたとき）。</param>
        public ComparisonDialog(string text, string[] pair, bool runOnShow = false)
        {
            Text = I18n.Tr("button.compare");
            MaximizeBox = true;
            var column = Ui.Column();
            sources = Comparison.Sources.OrderBy(s => s == "en" ? 0 : s == "ja" ? 1 : s == "zh" ? 2 : 3)
                .ThenBy(Caption).ToArray();
            from.Items.AddRange(sources.Select(Caption).ToArray());
            to.Items.AddRange(targets.Select(Caption).ToArray());
            var fromIndex = Array.IndexOf(sources, pair?.FirstOrDefault());
            var toIndex = Array.IndexOf(targets, pair?.LastOrDefault());
            from.SelectedIndex = Math.Max(0, fromIndex);
            to.SelectedIndex = Math.Max(0, toIndex);
            // メイン画面の方向がそのまま選べたときだけ始める（無い方向は先頭の項目に替わるので、別の方向を訳してしまう）。
            // 原文が空・同じ言語なら run が無効で、Execute は何もしない。
            if (runOnShow && fromIndex >= 0 && toIndex >= 0) Shown += async (s, e) => await Execute();
            Ui.Add(column, Ui.Row(Ui.Label(T("翻訳元", "From")), Ui.Grow(from),
                Ui.Label(T("翻訳先", "To")), Ui.Grow(to)));
            var heading = Ui.Label(I18n.Tr("label.source"));
            heading.Tag = "heading";
            google = Ui.Button(T("Google 翻訳で開く", "Open in Google Translate"), (s, e) => OpenGoogle());
            Ui.Add(column, Ui.Row(heading, null, googleError, google));
            input.Text = text;
            input.Height = Ui.S(56);
            Ui.Add(column, input);
            run = Ui.Button(T("一括翻訳", "Translate all"), async (s, e) => await Execute());
            close = Ui.Button(I18n.Tr("models.close"), (s, e) => Close());
            Ui.Add(column, Ui.Row(run, summary, null, close));
            Ui.Add(column, viewport, 100);
            viewport.Controls.Add(Table);
            Table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (Control row in column.Controls)
                if (row.Margin.Top > 0) row.Margin = new Padding(0, Ui.S(4), 0, 0);
            CancelButton = close;
            FitTo(column, size: new Size(1040, 550));
            MinimumSize = Ui.S(700, 440);
            FormClosing += (s, e) => { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            input.TextChanged += (s, e) => ResetResults();
            from.SelectedIndexChanged += (s, e) => ResetResults();
            to.SelectedIndexChanged += (s, e) => ResetResults();
            ResetResults();
            // 画面の色を選び直したとき、各列の見出しの地（ボタンの地の色）も塗り直す
            Action recolor = () =>
            {
                foreach (Control control in Table.Controls)
                    if (control is Label label && label.Tag as string == "heading") label.BackColor = Theme.ButtonFace;
            };
            Theme.Changed += recolor;
            FormClosed += (s, e) => Theme.Changed -= recolor;
        }

        void ResetResults()
        {
            ClearResults();
            googleError.Text = "";
            bool same = sources[from.SelectedIndex] == targets[to.SelectedIndex];
            summary.Text = same ? T("異なる言語を選択してください。", "Choose different languages.") : "";
            google.Enabled = run.Enabled = !same && !string.IsNullOrWhiteSpace(input.Text);
        }

        void OpenGoogle()
        {
            var text = input.Text.Replace("\r\n", "\n");
            if (Py.HasLoneSurrogate(text) || text.Contains("\0"))
            {
                googleError.Text = T("原文に無効な文字があります。", "Invalid text.");
                return;
            }
            var source = sources[from.SelectedIndex];
            if (source == "zh-Hans") source = "zh-CN";
            if (source == "zh-Hant") source = "zh-TW";
            var url = $"https://translate.google.com/?sl={Uri.EscapeDataString(source)}&tl={targets[to.SelectedIndex]}"
                + "&text=" + System.Net.WebUtility.UrlEncode(text) + "&op=translate";
            googleError.Text = MainWindow.OpenUrl(url) ? "" : T("Google 翻訳を開けません。", "Cannot open Google Translate.");
        }

        void ClearResults()
        {
            viewport.AutoScrollPosition = Point.Empty;
            Table.SuspendLayout();
            while (Table.Controls.Count > 0) Table.Controls[0].Dispose();
            Table.ColumnStyles.Clear();
            Table.ColumnCount = 0;
            viewport.AutoScrollMinSize = Size.Empty;
            Table.ResumeLayout();
        }

        static string Lines(string value) => value.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);

        static void Copy(Button button, string value)
        {
            try
            {
                QuickPopup.WriteClipboard(value);
                button.Text = T("コピー済み", "Copied");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                button.Text = T("再試行", "Retry");
            }
        }

        internal async Task Execute()
        {
            if (busy || !run.Enabled) return;
            var text = input.Text.Replace("\r\n", "\n");
            if (Py.HasLoneSurrogate(text) || text.Contains("\0"))
            {
                summary.Text = T("原文に無効な文字があります。", "Invalid text.");
                return;
            }
            busy = true;
            from.Enabled = to.Enabled = google.Enabled = run.Enabled = close.Enabled = false;
            input.ReadOnly = true;
            ClearResults();
            summary.Text = T("モデルを確認中…", "Checking models…");
            try
            {
                var name = Settings.LoadDictionaryName();
                var dictionary = name == null ? null : Data.Dictionary.Load(name);
                var batch = new Comparison.Batch(text, dictionary);
                var source = sources[from.SelectedIndex];
                var target = targets[to.SelectedIndex];
                var plan = await Task.Run(() => Comparison.Plan(source, target, text));
                // 導入・設定の確認で除外する。実行を開始したモデルの失敗は列に残す。
                var routes = plan.Where(r => r.Problem == null).ToArray();
                if (IsDisposed) return;
                var done = 0;
                var total = routes.Length;
                if (total == 0)
                {
                    summary.Text = T("この翻訳方向で利用できるモデルがありません。", "No models available for this direction.");
                    return;
                }
                Table.ColumnCount = total;
                viewport.AutoScrollMinSize = Ui.S(250 * total, 150);
                var failed = 0;
                void Progress() => summary.Text = T($"完了 {done} / {total}　失敗 {failed}",
                    $"Finished {done} / {total}    Failed {failed}");
                Progress();
                async Task Translate(Comparison.Route route, int index)
                {
                    Table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / total));
                    var status = Ui.Label(T("翻訳中", "Running"));
                    var output = new TextBox
                    {
                        Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
                        ScrollBars = ScrollBars.Vertical, AccessibleName = route.Provider + " " + route.Model
                    };
                    var copy = Ui.Button(T("コピー", "Copy"), (s, e) => Copy((Button)s, output.Text));
                    copy.Enabled = false;
                    var title = Ui.Label(route.Model);
                    title.Tag = "heading";
                    title.BackColor = Theme.ButtonFace;
                    title.Dock = DockStyle.Fill;
                    title.Padding = new Padding(Ui.S(4), Ui.S(2), 0, Ui.S(2));
                    title.Paint += (s, e) => Theme.Frame(e.Graphics, title.ClientSize, Theme.Border);
                    Table.Controls.Add(title, index, 0);
                    Table.Controls.Add(Ui.Label(route.Provider), index, 1);
                    Table.Controls.Add(Ui.Row(status, null, copy), index, 2);
                    Table.Controls.Add(output, index, 3);
                    var result = await batch.Run(route);
                    if (IsDisposed) return;
                    var ok = result.Error == null;
                    status.Text = (ok ? T("完了", "Done") : T("失敗", "Failed")) +
                        "   " + result.Milliseconds.ToString("N0") + " ms";
                    output.Text = Lines(result.Error ?? result.Text);
                    copy.Enabled = ok;
                    if (!ok) failed++;
                    done++;
                    Progress();
                }
                await Task.WhenAll(routes.Select(Translate));
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                if (!IsDisposed) summary.Text = T("比較できません。", "Cannot compare. ") + error.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed)
                {
                    from.Enabled = to.Enabled = google.Enabled = run.Enabled = close.Enabled = true;
                    input.ReadOnly = false;
                    // 実行中に無効にした部品にフォーカスがあると、どこにもフォーカスが無くなり Esc で閉じられない
                    if (Form.ActiveForm == this && !ContainsFocus) run.Select();
                }
            }
        }
    }
}
