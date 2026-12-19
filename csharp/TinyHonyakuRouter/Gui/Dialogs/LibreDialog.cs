using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Translation;
using static TinyHonyakuRouter.Translation.LibreRuntime;

namespace TinyHonyakuRouter.Gui.Dialogs
{
    sealed class LibreDialog : DialogBase
    {
        readonly Button install, start, stop, uninstall, remove, close;
        readonly CheckBox auto, shutdown;
        readonly Label status = Ui.Wrapping();
        readonly DataGridView table = new DataGridView();
        readonly Timer timer = new Timer { Interval = 350 };
        bool busy, running, installed;
        string failure;
        Model Selected => table.CurrentRow?.Tag as Model;

        public LibreDialog(string pair = null)
        {
            Text = "LibreTranslate";
            var column = Ui.Column();
            install = Ui.Button(T("インストール", "Install"), (s, e) => Execute(Install));
            start = Ui.Button(T("起動", "Start"), (s, e) => Execute(Start));
            stop = Ui.Button(T("停止", "Stop"), (s, e) => Execute(Stop));
            uninstall = Ui.Button(T("アンインストール", "Uninstall"), (s, e) =>
            {
                if (Confirm(T("専用の Python、LibreTranslate と取得したすべてのモデルを削除しますか？",
                              "Remove private Python, LibreTranslate and all its downloaded models?"))) Execute(Uninstall);
            });
            Ui.Add(column, Ui.Row(install, start, stop, null, uninstall));
            auto = new CheckBox { Text = T("翻訳時に自動起動", "Start when translating"), AutoSize = true, Checked = Auto };
            shutdown = new CheckBox { Text = T("アプリ終了時に自動停止", "Stop when the app exits"), AutoSize = true, Checked = AutoStop };
            auto.Click += (s, e) => Save(AutoKey, auto.Checked);
            shutdown.Click += (s, e) => Save(StopKey, shutdown.Checked);
            Ui.Add(column, Ui.Row(auto, shutdown, null));
            if (pair != null) Ui.Add(column, Ui.Wrapping(T(
                $"{pair} が未取得の場合は、停止してから取得してください。その後、自動起動を有効にするか、起動してから閉じてください。",
                $"If missing, stop and download {pair}. Enable auto-start or start the server, then close.")));
            Ui.Add(column, status);
            table.AllowUserToAddRows = table.AllowUserToDeleteRows = table.AllowUserToResizeRows = false;
            table.ReadOnly = true;
            table.RowHeadersVisible = table.MultiSelect = false;
            table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            table.BorderStyle = BorderStyle.FixedSingle;
            table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            table.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            foreach (var title in new[] { T("翻訳方向", "Direction"), T("取得容量", "Download size"), T("状態", "Status"), I18n.Tr("models.col.download") })
                table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable });
            table.Columns[0].FillWeight = 180;
            table.SelectionChanged += (s, e) => UpdateRemove();
            table.CellClick += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex != 3 || !table.Enabled) return;
                var row = table.Rows[e.RowIndex];
                if (row.Cells[3] is DownloadCell cell && cell.Enabled)
                    Execute(() => Change((Model)row.Tag, false));
            };
            Ui.Add(column, table, 100);
            Ui.Add(column, Ui.Wrapping(LibreTranslation.Configured
                ? T("接続先 URL が指定されています。このアプリ専用の LibreTranslate を使用するには、URL の指定を解除してアプリを再起動してください。",
                    "A custom URL takes priority. Clear the URL and restart the app to use this installation.")
                : T("本体の取得は約 161 MB です。モデルは停止中に追加・削除できます。\n取得容量は翻訳モデルの目安です。必要な文分割モデルも取得します。",
                    "The runtime download is about 161 MB. Stop the server to add or remove models.\nSizes are estimates. A sentence splitter is downloaded if needed.")));
            remove = Ui.Button(I18n.Tr("models.delete"), (s, e) =>
            {
                var selected = Selected;
                if (selected != null && Confirm(T($"{selected.Pair} のモデルを削除しますか？", $"Delete the {selected.Pair} model?")))
                    Execute(() => Change(selected, true));
            });
            close = Ui.Button(I18n.Tr("models.close"), (s, e) => Close());
            Ui.Add(column, Ui.Row(null, remove, close));
            CancelButton = close;
            FitTo(column, size: new Size(700, 430));
            MinimumSize = Ui.S(590, 360);
            FormClosing += (s, e) => e.Cancel = busy;
            timer.Tick += (s, e) => RefreshState(false);
            Disposed += (s, e) => timer.Dispose();
            RefreshState(true);
            if (pair != null)
            {
                Text += " · " + pair;
                Shown += (s, e) => {
                    foreach (DataGridViewRow row in table.Rows)
                        if (((Model)row.Tag).Pair == pair) table.CurrentCell = row.Cells[0];
                };
            }
            timer.Start();
        }

        bool Confirm(string question)
        {
            using (var dialog = new MessageDialog(this, "LibreTranslate", question, "", MessageBoxIcon.Warning,
                new[] { I18n.Tr("models.confirm_delete"), I18n.Tr("models.confirm_cancel") }, 1, 1))
            {
                dialog.ShowDialog(this);
                return dialog.Clicked == 0;
            }
        }

        void Save(string key, bool value) => Execute(() => Configure(key, value));

        async void Execute(Action action)
        {
            if (busy) return;
            busy = true;
            failure = null;
            RefreshState(false);
            try { await Task.Run(action); }
            catch (Exception ex) { failure = ex.Message; }
            finally
            {
                busy = false;
                if (!IsDisposed) RefreshState(true);
            }
        }

        void UpdateRemove()
        {
            if (remove != null) remove.Enabled = installed && !busy && !running && Selected?.Present == true;
        }

        void RefreshState(bool reload)
        {
            var activity = Activity;
            var error = failure ?? Error;
            if (!busy && activity == null)
            {
                var ready = Installed;
                var live = ready && Running;
                reload |= ready != installed || live != running;
                installed = ready;
                running = live;
            }
            status.Text = activity ?? (busy ? T("処理中…", "Working…") :
                error != null ? T("エラー　", "Error: ") + error :
                !installed ? T("未インストール", "Not installed") :
                running ? T("稼働中", "Running") : T("停止中", "Stopped"));
            var idle = !busy && activity == null;
            close.Enabled = !busy;
            auto.Enabled = shutdown.Enabled = idle;
            install.Enabled = idle && !installed;
            stop.Enabled = idle && running;
            uninstall.Enabled = idle && Removable;
            table.Enabled = idle;
            if (reload)
            {
                auto.Checked = Auto;
                shutdown.Checked = AutoStop;
                var selected = Selected;
                table.Rows.Clear();
                foreach (var model in LibreRuntime.Models)
                {
                    var present = installed && model.Present;
                    var row = table.Rows[table.Rows.Add($"{Language.Name(model.Source)} → {Language.Name(model.Target)} ({model.Pair})",
                        MB(model.Bytes), present ? T("取得済み", "Installed") : T("未取得", "Not installed"), "—")];
                    row.Tag = model;
                    if (!present) row.Cells[3] = new DownloadCell { Enabled = installed && !running,
                        Value = I18n.Tr("models.download"), AccessibleName = I18n.Tr("models.download") + " " + model.Pair };
                    if (model == selected) table.CurrentCell = row.Cells[0];
                }
            }
            start.Enabled = idle && installed && !running && !LibreTranslation.Configured && LibreRuntime.Models.Any(m => m.Present);
            UpdateRemove();
        }
    }
}
