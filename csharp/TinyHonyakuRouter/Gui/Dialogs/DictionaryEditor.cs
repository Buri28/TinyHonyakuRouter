// 辞書の新規作成・編集のダイアログ。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Gui.Dialogs
{
    sealed class DictionaryEditor : DialogBase
    {
        readonly string originalName;
        public readonly TextBox NameBox;
        public readonly DataGridView Table;
        public readonly Label Error;
        public string SavedName;
        /// <summary>「保護」の列（同梱の辞書を編集するときだけ。チェックした語はアップデートで同梱の訳に置き換えない）。無ければ null。</summary>
        public readonly DataGridViewCheckBoxColumn Protect;
        /// <summary>保護の印を読めなかった理由（設定が読めない）。null なら読めた。読めないときは保護の列を変えられず、保存でも書かない。</summary>
        readonly string protectError;

        public DictionaryEditor(string name)
        {
            originalName = name;
            Text = name != null ? I18n.Tr("dictionary.edit") : I18n.Tr("dictionary.new");
            var column = Ui.Column();
            var form = Ui.Form();
            NameBox = new TextBox { Text = name ?? "", ReadOnly = name != null };
            Ui.FormRow(form, Ui.Label(I18n.Tr("dictionary.name")), NameBox);
            Ui.Add(column, form);
            Table = new DataGridView
            {
                AllowUserToAddRows = false, AllowUserToResizeRows = false, RowHeadersVisible = true, RowHeadersWidth = Ui.S(36),
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, BorderStyle = BorderStyle.FixedSingle,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            };
            // 見出しのクリックで昇順、もう一度で降順（▲▼は DataGridView が出す）。紐づけの無い表なので Rows そのものが並べ替わり、
            // Save() が Rows を前から読むと画面の順のまま書く。置換は長い語から当てる（Dictionary.cs）ので訳は変わらない。
            Table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = I18n.Tr("dictionary.before"), SortMode = DataGridViewColumnSortMode.Automatic });
            Table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = I18n.Tr("dictionary.after"), SortMode = DataGridViewColumnSortMode.Automatic });
            if (name != null && BundledDictionary.IsBundled(name))
            {
                Protect = new DataGridViewCheckBoxColumn
                {
                    HeaderText = I18n.Tr("dictionary.protect"), ToolTipText = I18n.Tr("dictionary.protect_tip"),
                    SortMode = DataGridViewColumnSortMode.NotSortable, AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells,
                };
                Table.Columns.Add(Protect);
                // チェックはすぐ値にする（編集中のまま保存・並べ替えをしても落ちないように）
                Table.CurrentCellDirtyStateChanged += (s, e) =>
                {
                    if (Table.CurrentCell?.OwningColumn == Protect) Table.CommitEdit(DataGridViewDataErrorContexts.Commit);
                };
            }
            Table.SortCompare += (s, e) =>
            {
                e.SortResult = CompareRows(e.CellValue1, e.CellValue2, e.RowIndex1, e.RowIndex2, e.Column.Index);
                e.Handled = true;
            };
            Table.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0 && e.ColumnIndex >= 0) Table.BeginEdit(true); };
            Ui.Add(column, Table, 100);
            if (name != null)
            {
                var path = Path.Combine(AppEnv.DictionaryDir, name);
                var guarded = new HashSet<string>();
                if (Protect != null)
                {
                    try { guarded = BundledDictionary.LoadProtected(); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                    {
                        protectError = error.Message;
                        Protect.ReadOnly = true;
                    }
                }
                foreach (var (key, value) in ReadPairs(path)) AddRow(key, value, guarded.Contains(key));
            }
            else AddRow();
            var add = Ui.Button(I18n.Tr("dictionary.add"), (s, e) => AddRow());
            var remove = Ui.Button(I18n.Tr("dictionary.remove"), (s, e) => RemoveRows());
            Ui.Add(column, Ui.Row(Ui.Grow(add), Ui.Grow(remove)));
            Error = Ui.Wrapping();
            NameBox.TextChanged += (s, e) => Error.Text = "";
            Table.CellValueChanged += (s, e) => Error.Text = "";
            Table.RowsRemoved += (s, e) => Error.Text = "";
            Ui.Add(column, Error);
            if (protectError != null) Error.Text = I18n.Tr("dictionary.protect_unreadable", ("error", protectError));
            var write = Ui.Button(I18n.Tr("dictionary.write"), (s, e) => Save());
            var cancel = Ui.Button(I18n.Tr("dictionary.cancel"), (s, e) => { DialogResult = DialogResult.Cancel; Close(); });
            Ui.Add(column, Ui.Row(null, write, cancel));
            AcceptButton = write;  // QDialogButtonBox の AcceptRole（既定のボタン）
            CancelButton = cancel;
            FitTo(column, size: new Size(510, 360));
            Shown += (s, e) => NameBox.Select(NameBox.TextLength, 0);  // 名前を選んだ状態にしない（Qt と同じくカーソルだけ）
        }

        /// <summary>置換の辞書（文字列から文字列）の組を、ファイルの順のまま読む。ほかの形なら ArgumentException。</summary>
        static List<(string, string)> ReadPairs(string path)
        {
            var bytes = File.ReadAllBytes(path);
            var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            var text = new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start);
            object data;
            try { data = Json.Parse(text); }
            catch (JsonException error) { throw new ArgumentException(error.Message); }
            if (!(data is JsonObject pairs) || pairs.Any(p => !(p.Value is string))) throw new ArgumentException(I18n.Tr("dictionary.flat"));
            return pairs.Select(p => (p.Key, (string)p.Value)).ToList();
        }

        /// <summary>並べ替えの比べ方。未入力（null）は空の文字として扱う。同じ値ならもう一方の列、それも同じなら今の順で決める。</summary>
        int CompareRows(object value1, object value2, int row1, int row2, int column)
        {
            var result = CompareText(value1, value2);
            if (result != 0) return result;
            var other = 1 - column;
            result = CompareText(Table.Rows[row1].Cells[other].Value, Table.Rows[row2].Cells[other].Value);
            return result != 0 ? result : row1.CompareTo(row2);
        }

        static int CompareText(object value1, object value2)
        {
            string a = value1 as string ?? "", b = value2 as string ?? "";
            var result = StringComparer.CurrentCulture.Compare(a, b);
            return result != 0 ? result : string.CompareOrdinal(a, b);
        }

        /// <summary>行を末尾に足す（並べ替えたあとでも並べ直さない）。</summary>
        public void AddRow(string key = "", string value = "", bool guarded = false)
        {
            var row = Protect != null ? Table.Rows.Add(key, value, guarded) : Table.Rows.Add(key, value);
            Table.CurrentCell = Table.Rows[row].Cells[0];
        }

        public void RemoveRows()
        {
            foreach (var index in Table.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).OrderByDescending(i => i).ToList())
                Table.Rows.RemoveAt(index);
        }

        static readonly string[] Reserved =
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "CONIN$", "CONOUT$",
        };

        /// <summary>Path(name).is_reserved()（Windows の予約された名前）。</summary>
        static bool IsReserved(string name)
        {
            if (name.EndsWith(".") || name.EndsWith(" ")) return true;
            var stem = name.Split('.')[0].TrimEnd(' ');
            return Reserved.Contains(stem.ToUpperInvariant());
        }

        public void Save()
        {
            Table.EndEdit();
            var name = originalName ?? Py.Strip(NameBox.Text);
            if (name.Length > 0 && !name.ToLowerInvariant().EndsWith(".json")) name += ".json";
            if (!Dictionary.IsName(name) || name.Any(c => c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0) || IsReserved(name))
            {
                Error.Text = I18n.Tr("dictionary.invalid_name");
                return;
            }
            var rows = new Dictionary<string, int>();
            var invalid = new SortedSet<int>();
            var replacements = new JsonObject();
            for (var row = 0; row < Table.Rows.Count; row++)
            {
                var key = Table.Rows[row].Cells[0].Value as string ?? "";
                if (Py.Strip(key).Length == 0 || rows.ContainsKey(key))
                {
                    invalid.Add(row);
                    if (rows.TryGetValue(key, out var first)) invalid.Add(first);
                }
                rows[key] = row;
                replacements[key] = Table.Rows[row].Cells[1].Value as string ?? "";
            }
            if (invalid.Count > 0)
            {
                Table.CurrentCell = Table.Rows[invalid.Min].Cells[0];
                Error.Text = I18n.Tr("dictionary.invalid_rows", ("rows", string.Join(", ", invalid.Select(i => (i + 1).ToString()))));
                return;
            }
            // 保護の印は辞書より先に書く（書けなければ辞書も書かない。辞書だけ変わって保護が消えることのないように）
            if (Protect != null && protectError == null)
            {
                try
                {
                    BundledDictionary.SaveProtected(Table.Rows.Cast<DataGridViewRow>()
                        .Where(r => Equals(r.Cells[Protect.Index].Value, true))
                        .Select(r => r.Cells[0].Value as string ?? ""));
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    Error.Text = I18n.Tr("dictionary.protect_unsaved", ("error", error.Message));
                    return;
                }
            }
            var folder = AppEnv.DictionaryDir;
            string stage = null;
            try
            {
                Directory.CreateDirectory(folder);
                stage = Path.Combine(folder, "tmp" + Guid.NewGuid().ToString("N").Substring(0, 8));
                File.WriteAllBytes(stage, new UTF8Encoding(false).GetBytes(Dictionary.ToJson(replacements) + "\n"));
                var target = Path.Combine(folder, name);
                if (originalName != null)
                {
                    if (File.Exists(target)) File.Replace(stage, target, null);
                    else File.Move(stage, target);
                }
                else File.Move(stage, target);  // ほかの辞書がこの名前ならここで失敗する
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                Error.Text = error.Message;
                return;
            }
            finally
            {
                if (stage != null) try { File.Delete(stage); } catch (Exception) { }  // 後片付けは結果を変えない
            }
            SavedName = name;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
