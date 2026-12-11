// 辞書の編集ウィンドウ（DictionaryEditor）の試験：見出しのクリックで並べ替え、保存すると画面の順でファイルに書く。
// 一時フォルダの設定（GuiScope）の辞書だけを使う。見えないデスクトップで動かす（csharp\test.bat）。
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Gui.Dialogs;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        /// <summary>見出しの真ん中をマウスでクリックする（WM_LBUTTONDOWN・WM_LBUTTONUP）。</summary>
        static void ClickHeader(DataGridView table, int column)
        {
            var r = table.GetCellDisplayRectangle(column, -1, false);
            var point = (IntPtr)(((r.Y + r.Height / 2) << 16) | (r.X + r.Width / 2));
            SendMessage(table.Handle, 0x0201, (IntPtr)1, point);
            SendMessage(table.Handle, 0x0202, IntPtr.Zero, point);
            PumpFor(0.05);
        }

        static string[] Keys_(DictionaryEditor editor) =>
            editor.Table.Rows.Cast<DataGridViewRow>().Select(r => r.Cells[0].Value as string).ToArray();

        static DictionaryEditor OpenEditor(GuiScope scope, string name, string json)
        {
            Directory.CreateDirectory(AppEnv.DictionaryDir);
            File.WriteAllText(Path.Combine(AppEnv.DictionaryDir, name), json, new UTF8Encoding(false));
            var editor = scope.Own(new DictionaryEditor(name));
            editor.Show();
            PumpFor(0.1);
            return editor;
        }

        public static void DictionaryEditorProtectsWordsOfTheBundledDictionary()
        {
            using (var scope = new GuiScope())
            {
                // ほかの辞書には「保護」の列を出さない
                var other = OpenEditor(scope, "other.json", "{\"a\": \"1\"}");
                Check.True(other.Protect == null && other.Table.Columns.Count == 2, "no protect column");
                other.Close();

                BundledDictionary.SaveProtected(new[] { "地図" });
                var editor = OpenEditor(scope, BundledDictionary.Name, "{\"地図\": \"マップ\", \"技術\": \"テック\"}");
                var table = editor.Table;
                Check.True(editor.Protect != null, "protect column");
                Check.Equal(I18n.Tr("dictionary.protect"), editor.Protect.HeaderText, "header");
                Check.Equal(true, table.Rows[0].Cells[editor.Protect.Index].Value, "saved protection shown");
                Check.True(!Equals(table.Rows[1].Cells[editor.Protect.Index].Value, true), "other word not protected");
                // 並べ替えても印は行と一緒に動く。保護を付け替え、足した行も保護して保存する
                ClickHeader(table, 0);
                var rowOf = (Func<string, DataGridViewRow>)(key => table.Rows.Cast<DataGridViewRow>().First(r => (string)r.Cells[0].Value == key));
                Check.Equal(true, rowOf("地図").Cells[editor.Protect.Index].Value, "moved with the row");
                rowOf("地図").Cells[editor.Protect.Index].Value = false;
                rowOf("技術").Cells[editor.Protect.Index].Value = true;
                editor.AddRow("効果", "エフェクト", true);
                editor.Save();
                Check.Equal("", editor.Error.Text, "no error");
                Check.Equal("技術,効果", string.Join(",", BundledDictionary.LoadProtected().OrderBy(k => k == "技術" ? 0 : 1)), "protection saved");
                Check.True(!File.ReadAllText(Path.Combine(AppEnv.DictionaryDir, BundledDictionary.Name), Encoding.UTF8).Contains("true"), "file format unchanged");
            }
        }

        public static void DictionaryEditorKeepsSettingsItCannotRead()
        {
            using (var scope = new GuiScope())
            {
                // 名前の大文字小文字が違っても同梱の辞書（Windows のファイル名と同じ）
                Directory.CreateDirectory(AppEnv.SettingsDir);
                File.WriteAllText(AppEnv.SettingsFile, "{\"dictionary\": \"x.json\", broken");
                var editor = OpenEditor(scope, BundledDictionary.Name.ToUpperInvariant(), "{\"地図\": \"マップ\"}");
                Check.True(editor.Protect != null && editor.Protect.ReadOnly, "protect column shown but locked");
                Check.True(editor.Error.Text.Length > 0, "reason shown");
                editor.Save();
                Check.Equal(DialogResult.OK, editor.DialogResult, "dictionary saved");
                Check.Equal("{\"dictionary\": \"x.json\", broken", File.ReadAllText(AppEnv.SettingsFile), "settings not replaced");
            }
        }

        public static void DictionaryEditorSortsByHeaderAndSavesInShownOrder()
        {
            using (var scope = new GuiScope())
            {
                var editor = OpenEditor(scope, "sort.json", "{\n  \"b\": \"2\",\n  \"a\": \"3\",\n  \"c\": \"1\"\n}\n");
                var table = editor.Table;
                Check.Equal("b,a,c", string.Join(",", Keys_(editor)), "file order");
                Check.Equal(SortOrder.None, table.Columns[0].HeaderCell.SortGlyphDirection, "no glyph at first");

                ClickHeader(table, 0);
                Check.Equal("a,b,c", string.Join(",", Keys_(editor)), "before ascending");
                Check.Equal(SortOrder.Ascending, table.Columns[0].HeaderCell.SortGlyphDirection, "glyph ▲");
                ClickHeader(table, 0);
                Check.Equal("c,b,a", string.Join(",", Keys_(editor)), "before descending");
                Check.Equal(SortOrder.Descending, table.Columns[0].HeaderCell.SortGlyphDirection, "glyph ▼");
                ClickHeader(table, 1);
                Check.Equal("c,b,a", string.Join(",", Keys_(editor)), "after ascending (1, 2, 3)");
                Check.Equal(SortOrder.Ascending, table.Columns[1].HeaderCell.SortGlyphDirection, "after glyph ▲");
                Check.Equal(SortOrder.None, table.Columns[0].HeaderCell.SortGlyphDirection, "before glyph cleared");
                ClickHeader(table, 1);
                Check.Equal("a,b,c", string.Join(",", Keys_(editor)), "after descending (3, 2, 1)");

                // 並べ替えたあとに足した行は末尾に入り、並べ直さない
                editor.AddRow("aa", "0");
                Check.Equal("a,b,c,aa", string.Join(",", Keys_(editor)), "added at the end");
                Check.Equal(3, table.CurrentCell.RowIndex, "added row is current");

                editor.Save();
                Check.Equal("", editor.Error.Text, "no error");
                Check.Equal(DialogResult.OK, editor.DialogResult, "saved");
                Check.Equal("{\n  \"a\": \"3\",\n  \"b\": \"2\",\n  \"c\": \"1\",\n  \"aa\": \"0\"\n}\n",
                            File.ReadAllText(Path.Combine(AppEnv.DictionaryDir, "sort.json"), Encoding.UTF8), "written in the shown order");
                // 置換は長い語から当てるので、並べ替えても訳は変わらない
                Check.Equal("3", Dictionary.Load("sort.json").Replacements["a"], "loads");
            }
        }

        public static void DictionaryEditorSortCommitsTheCellBeingEdited()
        {
            using (var scope = new GuiScope())
            {
                var editor = OpenEditor(scope, "edit.json", "{\n  \"m\": \"1\",\n  \"n\": \"2\"\n}\n");
                var table = editor.Table;
                table.CurrentCell = table.Rows[1].Cells[0];
                Check.True(table.BeginEdit(true), "editing");
                table.EditingControl.Text = "a";
                ClickHeader(table, 0);
                // 入力中の値を確定してから並べ替える（入力が消えない）
                Check.True(!table.IsCurrentCellInEditMode, "edit ended");
                Check.Equal("a,m", string.Join(",", Keys_(editor)), "sorted with the typed value");
                Check.Equal("2", table.Rows[0].Cells[1].Value, "row moved with its value");
            }
        }

        public static void DictionaryEditorSortWithEmptyCellsAndRowNumbersOfErrors()
        {
            using (var scope = new GuiScope())
            {
                var editor = OpenEditor(scope, "dup.json", "{\n  \"b\": \"1\",\n  \"a\": \"2\"\n}\n");
                var table = editor.Table;
                editor.AddRow("b", "");  // 重複
                table.Rows.Add();        // 未入力（Value が null）のセル
                Check.True(table.Rows[3].Cells[0].Value == null && table.Rows[3].Cells[1].Value == null, "null cells");

                // 未入力のセルがあっても例外を出さない（どちらの列・どちらの向きでも）
                ClickHeader(table, 1);
                ClickHeader(table, 1);
                ClickHeader(table, 0);
                Check.Equal(",a,b,b", string.Join(",", Keys_(editor).Select(k => k ?? "")), "ascending, empty first");
                ClickHeader(table, 0);
                // 降順：b(1), b(""), a, 未入力。同じ「b」は変換後の値の順（の逆）
                Check.Equal("b,b,a,", string.Join(",", Keys_(editor).Select(k => k ?? "")), "descending");
                Check.Equal("1", table.Rows[0].Cells[1].Value, "b with 1 first");

                editor.Save();
                // 行番号は画面の順（ファイルの順なら 1, 3, 4）
                Check.Equal(I18n.Tr("dictionary.invalid_rows", ("rows", "1, 2, 4")), editor.Error.Text, "row numbers in the shown order");
                Check.Equal(0, table.CurrentCell.RowIndex, "first invalid row is current");
                Check.Equal(DialogResult.None, editor.DialogResult, "not saved");
                Check.Equal("{\n  \"b\": \"1\",\n  \"a\": \"2\"\n}\n",
                            File.ReadAllText(Path.Combine(AppEnv.DictionaryDir, "dup.json"), Encoding.UTF8), "file unchanged");
            }
        }
    }
}
