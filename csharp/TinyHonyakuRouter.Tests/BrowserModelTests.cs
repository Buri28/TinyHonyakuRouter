using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui.Dialogs;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        public static void BrowserModelStorageRefresh()
        {
            using (var gui = new GuiScope())
            {
                I18n.SetLanguage("ja");
                var chrome = Path.Combine(BrowserProcess.ProfileFolder(BrowserTranslation.Chrome), "TranslateKit", "models");
                var edge = Path.Combine(BrowserProcess.ProfileFolder(BrowserTranslation.Edge), "EdgeTranslateKitLanguagePack");
                Directory.CreateDirectory(chrome);
                ModelStorageDialog.LoadCatalog = () => new List<StorageRow>();
                var dialog = gui.Own(new ModelStorageDialog(null, b => b.Name));
                dialog.Show();
                string TextAt(int row, int col) => (string)dialog.BrowserTable.Rows[row].Cells[col].Value;
                Pump(() => !dialog.Busy && dialog.ReloadBrowser.Enabled && dialog.BrowserTable.Rows.Count == 2, what: "initial display");
                Check.Equal("未導入", TextAt(0, 2), "empty");
                Check.Equal("保存先がありません", TextAt(1, 2), "missing");

                string Pack(string folder, string version, string file)
                {
                    var dir = Directory.CreateDirectory(Path.Combine(folder, version, "a_nmt"));
                    File.WriteAllText(Path.Combine(dir.Parent.FullName, "manifest.json"), "{}");
                    File.WriteAllBytes(Path.Combine(dir.FullName, file), new byte[1048576]);
                    return dir.FullName;
                }
                Pack(Path.Combine(chrome, "en_ja"), "1.9", "encoder.tflite");
                var ja = Pack(Path.Combine(chrome, "en_ja"), "1.10", "encoder.tflite");
                File.WriteAllBytes(Path.Combine(ja, "other.pb"), new byte[12]);
                Pack(Path.Combine(chrome, "Cache"), "1.0", "encoder.tflite");
                var zh = Pack(Path.Combine(edge, "en-zh"), "2.0", "encoder.onnx");
                var config = Path.Combine(zh, "config.json");
                File.WriteAllText(config, "{\"released_langs\":[\"enu-jpn\",\"jpn-enu\",\"CHS\",\"KOR\",\"CHT\",\"YUE\",\"LZH\"],\"supported_langs\":[\"enu-mng\"]}");
                dialog.ReloadBrowser.PerformClick();
                Pump(() => dialog.ReloadBrowser.Enabled && dialog.BrowserTotal.Text == "合計 2.0 MiB", what: "manual reload");
                Check.Equal("en-ja", TextAt(0, 1), "normalized");
                Check.Equal("日本語", TextAt(0, 2), "chrome");
                Check.Equal("日本語・韓国語・中国語（簡体字）・中国語（繁体字）・広東語・文語中国語", TextAt(1, 2), "released only");
                Check.Equal(1048590L, BrowserModel.Scan().First().Bytes, "newest only");
                using (var other = new Form())
                {
                    other.Show(dialog);
                    Pump(() => other.ContainsFocus, what: "other window");
                    File.WriteAllBytes(Path.Combine(zh, "encoder.onnx.data"), new byte[1048576]);
                    File.WriteAllText(config, "{");
                    other.Close();
                    dialog.Activate();
                    Pump(() => dialog.ReloadBrowser.Enabled && dialog.BrowserTotal.Text == "合計 3.0 MiB", what: "reactivated");
                    Check.Equal("対応言語不明", TextAt(1, 2), "malformed");
                }
                using (File.Open(config, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    dialog.ReloadBrowser.PerformClick();
                    Pump(() => dialog.ReloadBrowser.Enabled && dialog.BrowserTotal.Text == "確認済み 1.0 MiB", what: "read error");
                    Check.Equal("保存先を読み取れません", TextAt(1, 2), "locked");
                }
                Pack(Path.Combine(chrome, "en_zh_Hant"), "1.0", "encoder.tflite");
                Check.Equal("zh-Hant", BrowserModel.Scan().Single(r => r.Model == "en-zh-Hant").Languages.Single(), "script");
            }
        }
    }
}
