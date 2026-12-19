using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Gui.Quick;

namespace TinyHonyakuRouter.Gui.Dialogs
{
    sealed class CacheDialog : DialogBase
    {
        readonly TranslationCache cache = new TranslationCache();
        readonly Timer delay = new Timer { Interval = 250 };
        internal readonly TextBox Search = new TextBox(), Original = Ui.TextArea(true), Result = Ui.TextArea(true);
        internal readonly FitCombo Language = new FitCombo(), Engine = new FitCombo();
        internal readonly DataGridView Grid = new DataGridView
        {
            ReadOnly = true, MultiSelect = false, RowHeadersVisible = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
        };
        readonly Label count = Ui.Label(), info = Ui.Label(), resultTitle = Ui.Label();
        internal readonly Button Apply, CopyOriginal, CopyResult;
        readonly Button previous, next, delete;
        long offset;
        bool loading, pending, deleting;
        public TranslationCache.Entry Chosen { get; private set; }
        TranslationCache.Entry Current => Grid.SelectedRows.Count == 0 ? null : Grid.SelectedRows[0].Tag as TranslationCache.Entry;

        public CacheDialog()
        {
            Text = I18n.Tr("cache.title");
            MaximizeBox = true;
            var column = Ui.Column();
            Ui.Add(column, Ui.Row(Ui.Label(I18n.Tr("cache.search")), Ui.Grow(Search, 2),
                Ui.Label(I18n.Tr("cache.language")), Ui.Grow(Language),
                Ui.Label(I18n.Tr("label.engine")), Ui.Grow(Engine)));
            void AddColumn(string key, int width = 0)
            {
                var cell = new DataGridViewTextBoxColumn { HeaderText = I18n.Tr(key), SortMode = DataGridViewColumnSortMode.NotSortable };
                if (width > 0)
                {
                    cell.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                    cell.Width = Ui.S(width);
                }
                Grid.Columns.Add(cell);
            }
            AddColumn("cache.used", 182);
            AddColumn("label.pair", 118);
            AddColumn("label.source");
            AddColumn("cache.result");
            Ui.Add(column, Grid, 54);
            previous = Ui.Button(I18n.Tr("cache.prev"), (s, e) => RefreshPage(offset - TranslationCache.PageSize));
            next = Ui.Button(I18n.Tr("cache.next"), (s, e) => RefreshPage(offset + TranslationCache.PageSize));
            info.AutoSize = false;
            info.AutoEllipsis = true;
            Ui.Add(column, Ui.Row(Ui.Grow(info), count, previous, next));
            Button Detail(Label title, TextBox box)
            {
                var button = Ui.Button(I18n.Tr("quick.copy"), (s, e) =>
                {
                    var sender = (Button)s;
                    try
                    {
                        QuickPopup.WriteClipboard(box.Text);
                        sender.Text = I18n.Tr("cache.copied");
                    }
                    catch (System.Runtime.InteropServices.ExternalException) { sender.Text = I18n.Tr("cache.retry"); }
                });
                Ui.Add(column, Ui.Row(title, null, button));
                Ui.Add(column, box, 23);
                return button;
            }
            CopyOriginal = Detail(Ui.Label(I18n.Tr("label.source")), Original);
            CopyResult = Detail(resultTitle, Result);
            var close = Ui.Button(I18n.Tr("models.close"), (s, e) => Close());
            CancelButton = close;
            delete = Ui.Button(I18n.Tr("models.confirm_delete"), (s, e) => DeleteSelected());
            Apply = Ui.Button(I18n.Tr("cache.apply"), (s, e) =>
            {
                if (Current == null) return;
                Chosen = Current;
                DialogResult = DialogResult.OK;
            });
            Ui.Add(column, Ui.Row(delete, null, Apply, close));
            FitTo(column, size: new Size(960, 660));
            MinimumSize = Ui.S(730, 520);
            Grid.SelectionChanged += (s, e) =>
            {
                // 選択中のレイアウト変更で DataGridView のセル移動に再入しないようにする。
                if (!loading && !Disposing && IsHandleCreated) BeginInvoke((Action)Details);
            };
            Grid.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && Grid.Rows[e.RowIndex].Selected)
                    Apply.PerformClick();
            };
            delay.Tick += (s, e) => RefreshPage(0);
            Shown += async (s, e) =>
            {
                ResetPage();
                try
                {
                    var filters = await Task.Run(cache.Filters);
                    if (IsDisposed) return;
                    foreach (var combo in new[] { Language, Engine })
                    {
                        combo.Items.Add(I18n.Tr("cache.all"));
                        combo.Items.AddRange(combo == Language ? filters.Languages : filters.Engines);
                        combo.SelectedIndex = 0;
                        combo.SelectedIndexChanged += (sender, args) => RefreshPage(0);
                    }
                    Search.TextChanged += (sender, args) =>
                    {
                        ResetPage();
                        delay.Stop();
                        delay.Start();
                    };
                    RefreshPage(0);
                }
                catch (Exception error) { Failed(error); }
            };
            FormClosing += (s, e) => { if (deleting && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            FormClosed += (s, e) => delay.Dispose();
        }

        internal static string Lines(string text) => text.Replace("\r\n", "\n").Replace("\n", "\r\n");
        static string Preview(string text) => (text.Length > 120 ? text.Substring(0, 120) + "…" : text)
            .Replace('\r', ' ').Replace('\n', ' ');

        void Details()
        {
            if (Disposing || IsDisposed) return;
            var entry = Current;
            info.Text = entry == null ? "" : $"{I18n.Tr("label.engine")}: {entry.Engine}    {I18n.Tr("label.model")}: {entry.Model}";
            resultTitle.Text = I18n.Tr(entry?.HasSourceTerms == true ? "cache.raw" : "cache.result");
            Original.Text = Lines(entry?.Text ?? "");
            Result.Text = Lines(entry?.Translation ?? "");
            CopyOriginal.Text = CopyResult.Text = I18n.Tr("quick.copy");
            Apply.Enabled = delete.Enabled = CopyOriginal.Enabled = CopyResult.Enabled = entry != null;
        }

        void ResetPage()
        {
            previous.Enabled = next.Enabled = false;
            if (Grid.RowCount > 0) Grid.Rows.Clear();
            Details();
            count.Text = I18n.Tr("busy.loading");
        }

        void Failed(Exception error)
        {
            if (IsDisposed) return;
            count.Text = I18n.Tr("cache.failed");
            info.Text = error.Message;
        }

        // 連続入力中は実行中の検索と最新の条件だけを残す。
        async void RefreshPage(long start)
        {
            delay.Stop();
            ResetPage();
            if (loading) { pending = true; return; }
            loading = true;
            try
            {
                var query = Search.Text;
                var language = Language.SelectedIndex > 0 ? Language.Text : null;
                var engine = Engine.SelectedIndex > 0 ? Engine.Text : null;
                var page = await Task.Run(() => cache.Browse(query, language, engine, start));
                if (IsDisposed || pending || delay.Enabled) return;
                offset = page.Offset;
                var rows = new System.Collections.Generic.List<DataGridViewRow>();
                foreach (var entry in page.Rows)
                {
                    var time = DateTimeOffset.FromUnixTimeMilliseconds(entry.LastUsed / 1000000).LocalDateTime;
                    var row = new DataGridViewRow { Tag = entry, Height = Grid.RowTemplate.Height };
                    row.CreateCells(Grid, time.ToString("yyyy-MM-dd HH:mm:ss"), entry.Direction,
                        Preview(entry.Text), Preview(entry.Translation));
                    rows.Add(row);
                }
                if (rows.Count > 0) Grid.Rows.AddRange(rows.ToArray());
                if (Grid.RowCount > 0)
                {
                    Grid.CurrentCell = Grid[0, 0];
                    Grid.Rows[0].Selected = true;
                }
                count.Text = I18n.Tr("cache.count", ("count", page.Count.ToString("N0")));
                if (page.Count > TranslationCache.PageSize) count.Text += $"  ({offset + 1}–{offset + page.Rows.Length})";
                previous.Enabled = offset > 0;
                next.Enabled = offset + page.Rows.Length < page.Count;
                Details();
            }
            catch (Exception error) { Failed(error); }
            finally
            {
                loading = false;
                var reload = pending && !IsDisposed && !delay.Enabled;
                pending = false;
                if (reload) RefreshPage(0);
            }
        }

        async void DeleteSelected()
        {
            if (Disposing || IsDisposed) return;
            var entry = Current;
            if (entry == null) return;
            var description = $"{entry.Direction}   {entry.Engine} / {entry.Model}\r\n{Preview(entry.Text)}\r\n{Preview(entry.Translation)}";
            using (var dialog = new MessageDialog(this, Text, I18n.Tr("cache.confirm"), description,
                MessageBoxIcon.Warning, new[] { delete.Text, I18n.Tr("settings.cancel") }, 1, 1))
            {
                dialog.ShowDialog(this);
                if (dialog.Clicked != 0) return;
            }
            deleting = true;
            Enabled = false;
            try
            {
                await Task.Run(() => cache.Delete(entry));
                if (!IsDisposed) RefreshPage(offset);
            }
            catch (Exception error) { Failed(error); }
            finally { deleting = false; if (!IsDisposed) Enabled = true; }
        }
    }
}
