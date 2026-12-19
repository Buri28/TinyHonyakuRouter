// モデル管理のダイアログ（一覧・ダウンロード・削除・フォルダを開く）。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;

namespace TinyHonyakuRouter.Gui.Dialogs
{
    /// <summary>取得の列のボタン（押せないときは灰色で描き、押しても何もしない）。</summary>
    sealed class DownloadCell : DataGridViewButtonCell
    {
        public bool Enabled = true;
        public DownloadOffer Offer;
        public string AccessibleName;

        protected override void Paint(Graphics graphics, Rectangle clipBounds, Rectangle cellBounds, int rowIndex,
                                      DataGridViewElementStates elementState, object value, object formattedValue, string errorText,
                                      DataGridViewCellStyle cellStyle, DataGridViewAdvancedBorderStyle advancedBorderStyle,
                                      DataGridViewPaintParts paintParts)
        {
            using (var back = new SolidBrush(cellStyle.BackColor)) graphics.FillRectangle(back, cellBounds);
            var inset = Ui.S(3);
            var box = new Rectangle(cellBounds.X + inset, cellBounds.Y + inset, cellBounds.Width - 2 * inset - 1, cellBounds.Height - 2 * inset - 1);
            if (Theme.Dark)
            {
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = Theme.Rounded(new RectangleF(box.X + 0.5f, box.Y + 0.5f, box.Width, box.Height), Ui.S(4)))
                using (var face = new SolidBrush(Enabled ? Color.FromArgb(55, 55, 55) : Color.FromArgb(43, 43, 43)))
                using (var pen = new Pen(Color.FromArgb(70, 70, 70)))
                {
                    graphics.FillPath(face, path);
                    graphics.DrawPath(pen, path);
                }
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            }
            else
            {
                ButtonRenderer.DrawButton(graphics, box, Enabled ? System.Windows.Forms.VisualStyles.PushButtonState.Normal
                                                                 : System.Windows.Forms.VisualStyles.PushButtonState.Disabled);
            }
            TextRenderer.DrawText(graphics, formattedValue as string, cellStyle.Font, box,
                Enabled ? Theme.Text : Color.FromArgb(128, 128, 128),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new Accessible(this);

        sealed class Accessible : DataGridViewButtonCellAccessibleObject
        {
            readonly DownloadCell cell;
            public Accessible(DownloadCell cell) : base(cell) { this.cell = cell; }
            public override string Name => cell.AccessibleName ?? base.Name;
        }
    }

    sealed class ModelStorageDialog : DialogBase
    {
        public readonly DataGridView Table;
        public readonly DataGridView BrowserTable;
        public readonly Label BrowserTotal;
        public readonly Button ReloadBrowser;
        bool readingBrowser, reloadPending;
        public readonly Label Status;
        public readonly Button RefreshList, OpenFolder, Remove, CloseButton;
        public List<StorageRow> Rows = new List<StorageRow>();
        public bool Busy;
        public bool DeleteAttempted;
        readonly DownloadController downloads;
        readonly ToolTip tips = new ToolTip();
        public List<DownloadCell> DownloadButtons = new List<DownloadCell>();

        /// <summary>試験で差し替える。</summary>
        public static Func<List<StorageRow>> LoadCatalog = ModelStorage.Catalog;
        public static Func<string, bool> RevealFolder = MainWindow.OpenFolder;

        public ModelStorageDialog(DownloadController downloads, Func<BrowserTranslation, string> openManager = null)
        {
            this.downloads = downloads;
            Text = I18n.Tr("models.title");
            var column = Ui.Column();
            Table = new DataGridView
            {
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, ReadOnly = true,
                RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
                BorderStyle = BorderStyle.FixedSingle,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize, StandardTab = true,
            };
            foreach (var key in new[] { "models.col.engine", "models.col.model", "models.col.size", "models.col.delete", "models.col.download" })
                Table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = I18n.Tr(key), SortMode = DataGridViewColumnSortMode.NotSortable });
            Table.Columns[4].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;  // setStretchLastSection
            Table.Columns[4].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            Table.SelectionChanged += (s, e) => Controls_();
            Table.CellClick += (s, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex == 4 && Table.Rows[e.RowIndex].Cells[4] is DownloadCell cell && cell.Enabled)
                    AskDownload(cell.Offer);
            };
            Ui.Add(column, Table, 100);
            Ui.Add(column, Ui.Wrapping(I18n.Tr("models.hint")));
            Status = Ui.Wrapping();
            Ui.Add(column, Status);
            RefreshList = Ui.Button(I18n.Tr("models.refresh"), (s, e) => Load_());
            OpenFolder = Ui.Button(I18n.Tr("models.open_folder"), (s, e) => RevealSelected());
            Remove = Ui.Button(I18n.Tr("models.delete"), (s, e) => ConfirmDelete());
            CloseButton = Ui.Button(I18n.Tr("models.close"), (s, e) => Close());
            var libre = Ui.Button("LibreTranslate", (s, e) =>
            {
                using (var dialog = new LibreDialog()) dialog.ShowDialog(this);
                DeleteAttempted = true; // refresh /engines after model and auto-start changes
            });
            Ui.Add(column, Ui.Row(RefreshList, OpenFolder, libre, null, Remove));
            BrowserTotal = Ui.Label();
            ReloadBrowser = Ui.Button(I18n.Tr("browser.reload"), (s, e) => RefreshBrowser());
            Ui.Add(column, Ui.Row(Ui.Label(I18n.Tr("browser.title")), null, BrowserTotal, ReloadBrowser));
            BrowserTable = new DataGridView
            {
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, ReadOnly = true,
                RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
                BorderStyle = BorderStyle.FixedSingle, StandardTab = true, Height = Ui.S(102),
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            };
            foreach (var key in new[] { "browser.name", "models.col.model", "browser.languages", "browser.size" })
                BrowserTable.Columns.Add(new DataGridViewTextBoxColumn
                {
                    HeaderText = I18n.Tr(key), SortMode = DataGridViewColumnSortMode.NotSortable, Width = Ui.S(100)
                });
            BrowserTable.Columns[2].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            BrowserTable.Columns[2].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            BrowserTable.Columns[3].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            Ui.Add(column, BrowserTable);
            Button Manager(BrowserTranslation browser) => Ui.Button(I18n.Tr("browser.manage", ("browser", browser.Name)),
                (s, e) => Status.Text = openManager(browser));
            Ui.Add(column, openManager == null ? Ui.Row(null, CloseButton)
                : Ui.Row(Manager(BrowserTranslation.Chrome), Manager(BrowserTranslation.Edge), null, CloseButton));
            Shown += (s, e) => RefreshBrowser();
            Activated += (s, e) => { if (Visible && browserShown) RefreshBrowser(); };
            AcceptButton = CloseButton;
            CancelButton = CloseButton;
            FitTo(column, size: new Size(820, 535));
            MinimumSize = SizeFromClientSize(Ui.S(720, 420));
            if (downloads != null) downloads.StateChanged += DownloadState;
            FormClosed += (s, e) => { if (downloads != null) downloads.StateChanged -= DownloadState; };
            FormClosing += (s, e) => { if (Busy) e.Cancel = true; };
            Load_();
        }

        bool browserShown;

        async void RefreshBrowser()
        {
            browserShown = true;
            if (readingBrowser) { reloadPending = true; return; }
            readingBrowser = true;
            ReloadBrowser.Enabled = false;
            BrowserTotal.Text = I18n.Tr("models.loading");
            try
            {
                do
                {
                    reloadPending = false;
                    var rows = await Task.Run(BrowserModel.Scan);
                    if (IsDisposed || !Visible) return;
                    BrowserTable.Rows.Clear();
                    string SizeText(long bytes) => (bytes / 1048576d).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " MiB";
                    foreach (var row in rows)
                    {
                        var languages = row.StatusKey != null ? I18n.Tr(row.StatusKey)
                            : row.Languages.Length == 0 ? I18n.Tr("browser.unknown")
                            : string.Join(I18n.Current == "ja" ? "・" : ", ", row.Languages.Select(Language.Name));
                        BrowserTable.Rows.Add(row.Browser, row.Model, languages, row.Model == null ? null : SizeText(row.Bytes));
                    }
                    BrowserTable.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
                    BrowserTable.ClearSelection();
                    BrowserTotal.Text = I18n.Tr(rows.Any(r => r.StatusKey == "browser.read_failed") ? "browser.partial" : "browser.total",
                        ("size", SizeText(rows.Sum(r => r.Bytes))));
                } while (reloadPending);
            }
            catch (Exception ex)
            {
                Log.Write(ex.ToString());
                if (!IsDisposed) BrowserTotal.Text = I18n.Tr("browser.read_failed");
            }
            finally
            {
                readingBrowser = false;
                if (!IsDisposed) ReloadBrowser.Enabled = true;
            }
        }

        public StorageRow Selected => Table.CurrentRow != null && Table.CurrentRow.Index < Rows.Count && Table.SelectedRows.Count > 0
            ? Rows[Table.CurrentRow.Index] : null;

        public int SelectedIndex => Selected == null ? -1 : Table.CurrentRow.Index;

        public void Controls_()
        {
            var row = Selected;
            RefreshList.Enabled = !Busy;
            CloseButton.Enabled = !Busy;
            Remove.Enabled = !Busy && row != null && (!string.IsNullOrEmpty(row.Digest) ||
                (row.Engine == "ctranslate2" && row.Size != null && !ModelDownload.Busy) ||
                (row.Engine == "builtin" && row.Deletable && row.Size != null && !ModelDownload.Busy));
            var (folder, reason) = ModelStorage.FolderState(row);
            OpenFolder.Enabled = !Busy && folder != null;
            // 開けるならそのパス、開けないなら理由（押せないボタンでもツールチップは出る）
            tips.SetToolTip(OpenFolder, folder ?? reason);
            OpenFolderTip = folder ?? reason;
            var downloading = downloads != null && downloads.Active;
            foreach (var cell in DownloadButtons)
            {
                cell.Enabled = !Busy && !downloading;
                cell.DataGridView?.InvalidateCell(cell);
            }
        }

        public string OpenFolderTip { get; private set; }

        void DownloadState(bool running)
        {
            if (IsDisposed) return;
            if (running) Controls_();
            else Load_();
        }

        void AskDownload(DownloadOffer offer)
        {
            if (downloads == null || downloads.Active) return;
            downloads.Offer(this, new List<DownloadOffer> { offer });
        }

        public void RevealSelected()
        {
            var row = Selected;
            if (Busy || row == null) return;
            var (folder, reason) = ModelStorage.FolderState(row);  // もう一度確かめる：消えたかもしれない
            if (folder == null) Status.Text = reason;
            else if (RevealFolder(folder)) Status.Text = "";  // 前の「ありません」「削除しました」はもう当たらない
            else Status.Text = I18n.Tr("models.folder_open_failed", ("path", folder));
            Controls_();
        }

        void ConfirmDelete()
        {
            if (!Remove.Enabled) return;
            var row = Selected;
            using (var dialog = new MessageDialog(this, I18n.Tr("models.confirm_title"),
                I18n.Tr("models.confirm_text", ("engine", row.Engine), ("model", row.Model)), I18n.Tr("models.confirm_info"),
                MessageBoxIcon.Warning, new[] { I18n.Tr("models.confirm_delete"), I18n.Tr("models.confirm_cancel") }, 1, 1))
            {
                dialog.ShowDialog(this);
                if (dialog.Clicked != 0) return;
            }
            DeleteAttempted = true;
            Load_(row);
        }

        public void Load_(StorageRow delete = null)
        {
            Busy = true;
            Controls_();
            Status.Text = delete != null ? I18n.Tr("models.deleting") : I18n.Tr("models.loading");
            new Thread(() =>
            {
                var message = "";
                string failure = null;
                if (delete != null)
                {
                    try
                    {
                        if (delete.Engine == "ctranslate2") ModelStorage.DeleteOpus(delete);
                        else if (delete.Engine == "builtin") ModelStorage.DeleteBuiltin(delete);
                        else Ollama.Delete(delete.Engine, delete.Model, delete.Digest);
                    }
                    catch (Exception error) when (error is OllamaException || error is InvalidOperationException ||
                        error is IOException || error is UnauthorizedAccessException || error is DiskEntryException) { failure = error.Message; }
                }
                List<StorageRow> rows;
                try { rows = LoadCatalog(); }
                catch (Exception error) { rows = Rows; message = ScreenError.Text(error.Message); }
                if (delete != null)
                {
                    var name = delete.Model;
                    // builtin は消すと MTranServer のフォルダを指すことがある：別のフォルダの行は消した行と見ない
                    var current = rows.FirstOrDefault(r => r.Engine == delete.Engine && r.Model == name
                                                           && (delete.Engine != "builtin" || ModelStorage.SamePath(r.Folder, delete.Folder)));
                    if (failure != null) message = I18n.Tr("models.delete_error", ("name", name), ("error", failure));
                    else if (current != null && (!string.IsNullOrEmpty(current.Error) || current.Size != null))
                        message = I18n.Tr("models.delete_unknown", ("name", name), ("reason", current.Error ?? I18n.Tr("models.still_listed")));
                    else message = I18n.Tr("models.deleted", ("name", name));
                }
                // ハンドルの有無の確かめと pending の受け渡しを OnHandleCreated と同じ鍵でまとめる（間でハンドルができると結果が失われる）
                lock (pendingLock)
                {
                    try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(() => ShowRows(rows, message))); else pending = (rows, message); }
                    catch (InvalidOperationException) { }
                }
            }) { IsBackground = true, Name = "models" }.Start();
        }

        (List<StorageRow>, string)? pending;
        readonly object pendingLock = new object();

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            lock (pendingLock)
            {
                if (pending != null)
                {
                    var (rows, message) = pending.Value;
                    pending = null;
                    BeginInvoke(new Action(() => ShowRows(rows, message)));
                }
            }
        }

        public void ShowRows(List<StorageRow> rows, string message)
        {
            var previous = SelectedIndex;
            Rows = rows;
            DownloadButtons = new List<DownloadCell>();
            Table.Rows.Clear();
            foreach (var row in rows)
            {
                string usage = !string.IsNullOrEmpty(row.Error) ? I18n.Tr("models.size_failed")
                    : row.SizeUnknown ? "—"
                    : row.Size == null || row.Incomplete ? I18n.Tr("models.not_downloaded") : ModelStorage.FormatSize(row.Size.Value);
                var policy = !string.IsNullOrEmpty(row.Policy) ? row.Policy : !string.IsNullOrEmpty(row.Digest) ? I18n.Tr("models.deletable") : "—";
                // 取得できないエンジン（未インストール・停止中）は、ボタンの代わりにその状態を出す
                var index = Table.Rows.Add(row.Engine, row.Label ?? row.Model, usage, policy, string.IsNullOrEmpty(row.Unavailable) ? "—" : row.Unavailable);
                if (!string.IsNullOrEmpty(row.Error)) Table.Rows[index].Cells[2].ToolTipText = row.Error;
                if (!string.IsNullOrEmpty(row.UnavailableTip))
                {
                    Table.Rows[index].Cells[4].ToolTipText = row.UnavailableTip;
                    if (row.SizeUnknown) Table.Rows[index].Cells[2].ToolTipText = row.UnavailableTip;
                }
                var offer = downloads != null ? ModelDownload.StorageOffer(row) : null;
                if (offer != null)
                {
                    // 行が複数あるので、どのモデルのボタンかを名前で示す
                    var cell = new DownloadCell
                    {
                        Value = I18n.Tr("models.download"), Offer = offer,
                        AccessibleName = $"{I18n.Tr("models.download")}: {row.Engine} / {row.Model}",
                    };
                    Table.Rows[index].Cells[4] = cell;
                    DownloadButtons.Add(cell);
                }
            }
            Table.AutoResizeColumns(DataGridViewAutoSizeColumnsMode.AllCells);
            for (var column = 0; column < Table.Columns.Count - 1; column++)
                Table.Columns[column].Width += Ui.S(18);  // Windows の選択の印とセルの余白の分
            Table.ClearSelection();
            if (previous >= 0 && previous < rows.Count)
            {
                Table.CurrentCell = Table.Rows[previous].Cells[0];
                Table.Rows[previous].Selected = true;
            }
            else Table.CurrentCell = null;
            // 一覧取得中に押したブラウザーの案内は、取得成功時にも残す。
            if (!string.IsNullOrEmpty(message) || Status.Text == I18n.Tr("models.loading"))
                Status.Text = message;
            Busy = false;
            Controls_();
        }

        /// <summary>行を選ぶ（試験と画面確認用）。</summary>
        public void SelectRow(int index)
        {
            Table.ClearSelection();
            Table.CurrentCell = Table.Rows[index].Cells[0];
            Table.Rows[index].Selected = true;
            Controls_();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }

    // ---- ダウンロードの確認と進み具合
}
