// モデル管理の一覧（もとの Python 版の model_storage_catalog・disk_entry・ollama_model_dir と同じ）。
// ディスクの使用量は、エンジンが翻訳に使えるかとは別に数える。各行の Folder は「フォルダを開く」で開くフォルダ。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Models
{
    sealed class StorageRow
    {
        public string Engine, Model, Error, Policy = "", Digest, Folder;
        /// <summary>画面に出すモデルの名前（null なら Model）。言語ごとのモデルに言語の名前を添える。</summary>
        public string Label;
        public long? Size;
        public bool Incomplete;
        /// <summary>容量が分からない（Ollama が動いていない）。失敗ではないので「取得失敗」と出さない。</summary>
        public bool SizeUnknown;
        /// <summary>builtin を自分のフォルダから消せる。</summary>
        public bool Deletable;
        /// <summary>取得できない理由（「未インストール」「停止中」）。あれば取得のボタンの代わりに出す。</summary>
        public string Unavailable, UnavailableTip;
    }

    /// <summary>disk_entry の ValueError（リンク・種類の違い・通常のファイルでない）。</summary>
    sealed class DiskEntryException : Exception
    {
        public DiskEntryException(string message) : base(message) { }
    }

    static class ModelStorage
    {
        /// <summary>ollama_model_dir：Ollama がモデルを置くフォルダ（OLLAMA_MODELS、無ければ ~/.ollama/models）。</summary>
        public static string OllamaModelDir
        {
            get
            {
                var value = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
                return string.IsNullOrEmpty(value) ? Path.Combine(AppEnv.Home, ".ollama", "models") : value;
            }
        }

        /// <summary>disk_entry：シンボリックリンク・ジャンクションをたどらずに通常のファイルの大きさを足す。無ければ null（missingOk のとき）。</summary>
        public static long? DiskEntry(string path, bool missingOk = false, bool? directory = null)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException)
            {
                if (missingOk) return null;
                throw;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new DiskEntryException(I18n.Tr("models.err.link"));
            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            if (directory != null && directory.Value != isDirectory) throw new DiskEntryException(I18n.Tr("models.err.kind"));
            if (isDirectory)
                return Directory.EnumerateFileSystemEntries(path).Sum(child => DiskEntry(child) ?? 0);
            if ((attributes & FileAttributes.Device) != 0) throw new DiskEntryException(I18n.Tr("models.err.not_file"));
            return new FileInfo(path).Length;
        }

        static void AddLocal(List<StorageRow> rows, string engine, string name, Func<long?> measure, string policy, string folder)
        {
            var row = new StorageRow { Engine = engine, Model = name, Policy = policy, Folder = folder };
            try { row.Size = measure(); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException
                                          || error is DiskEntryException || error is ArgumentException
                                          || error is NotSupportedException)
            {
                row.Size = null;
                row.Error = error.Message;
            }
            rows.Add(row);
        }

        /// <summary>model_storage_catalog：この PC だけで済む builtin・ctranslate2 を先に、別のアプリが要る MTranServer の2方向・Ollama を後に並べる。</summary>
        public static List<StorageRow> Catalog()
        {
            var rows = new List<StorageRow>();
            var shared = I18n.Tr("models.policy.shared");
            var external = I18n.Tr("models.policy.mtran");
            var builtinFolder = Engines.BuiltinDir();
            var modelDir = AppEnv.MtranModelRoot;
            long? BuiltinSize()
            {
                var sizes = Engines.BuiltinFiles.Select(file => DiskEntry(Path.Combine(builtinFolder, file.Name), true, false))
                    .Where(size => size != null).ToList();
                return sizes.Count > 0 ? sizes.Sum() : null;
            }
            // MTranServer と共有するフォルダのときだけ「共有」（消すと MTranServer の en_ja が壊れるので消さない）。
            // 自分のフォルダは ctranslate2 と同じく消せる。
            var sharedFolder = SamePath(builtinFolder, Path.Combine(modelDir, "en_ja"));
            AddLocal(rows, "builtin", Engines.BuiltinModel, BuiltinSize, sharedFolder ? shared : "", builtinFolder);
            if (!sharedFolder && BuiltinDeletableFolder(builtinFolder) && rows.Last().Size != null)
            {
                rows.Last().Deletable = true;
                rows.Last().Policy = I18n.Tr("models.deletable");
            }
            // 内蔵翻訳の「〇〇語→英語」：Mozilla の一覧の言語と、取得済みの言語（一覧から消えたものも）
            var english = Language.Name("en");
            foreach (var code in BergamotModels.Languages.Union(BergamotModels.Installed()).Distinct().OrderBy(c => c, StringComparer.Ordinal))
            {
                var folder = BergamotModels.Folder(code);
                var name = BergamotPair.ModelName(code, "en");
                AddLocal(rows, "builtin", name, () => DiskEntry(folder, true, true), "", folder);
                var row = rows.Last();
                row.Label = $"{name}（{Language.Name(code)} → {english}）";
                row.Incomplete = BergamotModels.Ready(code) == null;
                if (row.Size != null)
                {
                    row.Deletable = true;
                    row.Policy = I18n.Tr("models.deletable");
                }
            }
            AddLocal(rows, "ctranslate2", ModelDownload.OpusAddonId, () => DiskEntry(OpusRuntime.Folder, true, true),
                "", OpusRuntime.Folder);
            rows.Last().Incomplete = !OpusRuntime.Installed;
            MarkOpusDeletable(rows.Last());
            foreach (var model in OpusModels.All)
            {
                var folder = AppEnv.OpusFolder(model.Name);
                AddLocal(rows, "ctranslate2", model.Name, () => DiskEntry(folder, true, true), "", folder);
                rows.Last().Incomplete = !OpusRuntime.ModelReady(model);
                MarkOpusDeletable(rows.Last());
            }
            // MTranServer が入っていない・動いていないと取得できないので、取得のボタンの代わりにその状態を出す
            var mtranRunning = Mtran.Running();
            var mtranState = !Mtran.Present(mtranRunning) ? "missing" : mtranRunning ? null : "stopped";
            foreach (var direction in new[] { "en_ja", "ja_en" })
            {
                var folder = Path.Combine(modelDir, direction);
                AddLocal(rows, Engines.MtranEngine, $"{Engines.MtranModel} / {direction}", () => DiskEntry(folder, true, true), external, folder);
                if (mtranState != null && rows.Last().Size == null && string.IsNullOrEmpty(rows.Last().Error))
                {
                    var missing = mtranState == "missing";
                    rows.Last().Unavailable = missing ? I18n.Tr("models.engine_missing") : I18n.Tr("models.engine_stopped");
                    rows.Last().UnavailableTip = missing ? I18n.Tr("models.tip.mtran_missing") : I18n.Tr("models.tip.mtran_stopped");
                }
            }
            var ollama = new StorageRow { Engine = "ollama", Model = Engines.OllamaModel, Folder = OllamaModelDir };
            try
            {
                if (Ollama.Models(timeoutSeconds: 5).TryGetValue(Engines.OllamaModel, out var entry))
                {
                    if (entry.Get("size") is JsonNumber number && number.IsInteger && number.TryGetInt64(out var size) && size >= 0)
                        ollama.Size = size;
                    else
                        ollama.Error = I18n.Tr("models.err.no_size");
                    if (entry.Get("digest") is string digest && digest.Length > 0) ollama.Digest = digest;
                    else ollama.Policy = I18n.Tr("models.policy.no_digest");
                }
            }
            catch (OllamaException error) when (error.Unreachable)
            {
                // 動いていない：容量は分からない（失敗ではない）。exe も無ければ「未インストール」
                var stopped = Ollama.ExeFound();
                ollama.SizeUnknown = true;
                ollama.Unavailable = stopped ? I18n.Tr("models.engine_stopped") : I18n.Tr("models.engine_missing");
                ollama.UnavailableTip = stopped ? I18n.Tr("models.tip.ollama_stopped") : I18n.Tr("models.tip.ollama_missing");
            }
            catch (OllamaException error)
            {
                ollama.Error = error.Message;
            }
            rows.Add(ollama);
            return rows;
        }

        /// <summary>builtin のモデルを消してよいフォルダ：自分の models の下（TINYHONYAKUROUTER_BERGAMOT_DIR で指定したフォルダは消さない）。</summary>
        static bool BuiltinDeletableFolder(string folder) =>
            AppEnv.BergamotFixedDir == null && SamePath(folder, AppEnv.OpusFolder(Engines.BuiltinModel));

        /// <summary>builtin の4ファイル（と取得途中の一時ファイル）だけを消す。ほかのファイルがあればフォルダは残す。</summary>
        public static void DeleteBuiltin(StorageRow row)
        {
            if (row.Model != Engines.BuiltinModel)
            {
                DeleteBergamot(row);
                return;
            }
            // 内蔵の取得は BuiltinSlot を取らないので、取得の印も取って、消している間に取得が始まらないようにする
            if (!ModelDownload.TryHold()) throw new InvalidOperationException(I18n.Tr("download.err.busy"));
            if (!Engines.BuiltinSlot.Wait(0))
            {
                ModelDownload.Release();
                throw new InvalidOperationException(I18n.Tr("download.err.busy"));
            }
            try
            {
                var folder = Engines.BuiltinDir();
                if (row.Model != Engines.BuiltinModel || !SamePath(folder, row.Folder) || !BuiltinDeletableFolder(folder)
                    || SamePath(folder, Path.Combine(AppEnv.MtranModelRoot, "en_ja")))
                    throw new InvalidOperationException(I18n.Tr("models.err.not_deletable"));
                // DiskEntry はリンク・フォルダを断る（リンクの先は消さない）
                if (DiskEntry(folder, true, true) == null) return;
                foreach (var (name, _) in Engines.BuiltinFiles)
                {
                    var path = Path.Combine(folder, name);
                    if (DiskEntry(path, true, false) != null) File.Delete(path);
                    var record = Path.Combine(folder, DownloadRecordPrefix + name);
                    if (WindowsUninstall.FileIsSafe(record)) File.Delete(record);
                }
                ModelDownload.RemoveLeftovers(folder);
                if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            finally
            {
                Engines.BuiltinSlot.Release();
                ModelDownload.Release();
            }
        }

        /// <summary>内蔵翻訳の「〇〇語→英語」のフォルダ（自分の models の下の bergamot-&lt;言語&gt;-en）を消す。</summary>
        static void DeleteBergamot(StorageRow row)
        {
            var code = row.Model.StartsWith("bergamot-") && row.Model.EndsWith("-en") && row.Model.Length > "bergamot--en".Length
                ? row.Model.Substring(9, row.Model.Length - 12) : null;
            if (code == null || !BergamotModels.IsSafeName(code) || !SamePath(BergamotModels.Folder(code), row.Folder))
                throw new InvalidOperationException(I18n.Tr("models.err.not_deletable"));
            if (!ModelDownload.TryHold()) throw new InvalidOperationException(I18n.Tr("download.err.busy"));
            if (!Engines.BuiltinSlot.Wait(0))
            {
                ModelDownload.Release();
                throw new InvalidOperationException(I18n.Tr("download.err.busy"));
            }
            try
            {
                // DiskEntry はリンク・フォルダでないものを断る（リンクの先は消さない）
                if (DiskEntry(row.Folder, true, true) != null) Directory.Delete(row.Folder, true);
            }
            finally
            {
                Engines.BuiltinSlot.Release();
                ModelDownload.Release();
            }
        }

        static void MarkOpusDeletable(StorageRow row)
        {
            if (row.Size != null) row.Policy = I18n.Tr("models.deletable");
        }

        public static void DeleteOpus(StorageRow row)
        {
            if (ModelDownload.Busy || !Engines.BuiltinSlot.Wait(0))
                throw new InvalidOperationException(I18n.Tr("download.err.busy"));
            try
            {
                var addon = row.Model == ModelDownload.OpusAddonId;
                var model = OpusModels.All.SingleOrDefault(spec => spec.Name == row.Model);
                var folder = addon ? OpusRuntime.Folder : model != null ? AppEnv.OpusFolder(model.Name) : null;
                if (folder == null || !SamePath(folder, row.Folder))
                    throw new InvalidOperationException(I18n.Tr("models.err.kind"));
                // DiskEntry rejects links before deleting an app-owned directory.
                if (DiskEntry(folder, true, true) != null) Directory.Delete(folder, true);
            }
            finally { Engines.BuiltinSlot.Release(); }
        }

        public static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return a == b; }
        }

        const string DownloadRecordPrefix = ".thr-download-";

        /// <summary>アンインストール時に、専用フォルダー内のモデルと OPUS-MT の追加部品を消す。</summary>
        public static void RemoveLocalModelData()
        {
            LibreRuntime.Uninstall();
            RemoveLocalModels();

            var runtime = Path.GetFullPath(OpusRuntime.Folder);
            if (!WindowsUninstall.DirectoryIsSafe(runtime)) return;
            // 追加部品の ZIP は DLL とライセンス文書で構成される。
            DeleteSafeFile(Path.Combine(runtime, OpusRuntime.LibraryName));
            foreach (var license in Directory.GetFiles(runtime, "*-LICENSE.txt"))
                if (Path.GetFileName(license).EndsWith("-LICENSE.txt", StringComparison.OrdinalIgnoreCase))
                    DeleteSafeFile(license);

            WindowsUninstall.RemoveEmptyDirectory(runtime);
            var opus = Path.GetDirectoryName(runtime);
            WindowsUninstall.RemoveEmptyDirectory(opus);
            WindowsUninstall.RemoveEmptyDirectory(Path.GetDirectoryName(opus));
        }

        static void RemoveLocalModels()
        {
            var root = Path.GetFullPath(Path.Combine(AppEnv.SettingsDir, "models"));
            if (!WindowsUninstall.DirectoryIsSafe(root)) return;

            var customOpus = AppEnv.OpusFolder("");
            var mtran = AppEnv.MtranModelRoot;
            var folders = Directory.GetDirectories(root);
            var external = new[] { mtran, Path.Combine(mtran, "en_ja"), Path.Combine(mtran, "ja_en"),
                                   OllamaModelDir, AppEnv.BergamotFixedDir }
                .Where(path => path != null);
            if (!SamePath(customOpus, root))
            {
                external = external.Concat(new[] { customOpus })
                    .Concat(folders.Select(folder => Path.Combine(customOpus, Path.GetFileName(folder))));
            }
            var protectedPaths = external.Select(WindowsUninstall.RealDirectory).ToArray();
            var localRoot = WindowsUninstall.RealDirectory(root);
            List<BergamotPair> bundled = null;
            foreach (var folder in folders)
            {
                if (!WindowsUninstall.DirectoryIsSafe(folder)) continue;
                var name = Path.GetFileName(folder);
                var real = Path.Combine(localRoot, name);
                if (protectedPaths.Any(path => Inside(real, path) || Inside(path, real))) continue;

                var opus = OpusModels.All.SingleOrDefault(model => string.Equals(model.Name, name, StringComparison.OrdinalIgnoreCase));
                IEnumerable<string> files;
                if (string.Equals(name, Engines.BuiltinModel, StringComparison.OrdinalIgnoreCase))
                    files = Engines.BuiltinFiles.Select(file => file.Name);
                else if (opus != null)
                    files = opus.Files.Select(file => file.Name);
                else if (name.StartsWith("bergamot-", StringComparison.OrdinalIgnoreCase)
                         && name.EndsWith("-en", StringComparison.OrdinalIgnoreCase) && name.Length > "bergamot--en".Length)
                {
                    var from = name.Substring("bergamot-".Length, name.Length - "bergamot--en".Length);
                    var manifestPath = Path.Combine(folder, BergamotModels.ManifestFile);
                    var manifest = WindowsUninstall.FileIsSafe(manifestPath) ? BergamotModels.ReadManifest(folder) : null;
                    if (manifest.HasValue)
                        files = manifest.Value.Files.Select(file => file.Name).Concat(new[] { BergamotModels.ManifestFile });
                    else
                    {
                        if (bundled == null) bundled = BergamotModels.LoadBundledCatalog();
                        var pair = bundled.FirstOrDefault(model => string.Equals(model.From, from, StringComparison.OrdinalIgnoreCase));
                        if (pair == null) continue;
                        files = pair.Files.Select(file => file.Name);
                    }
                }
                else continue;

                foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!BergamotModels.IsSafeName(file) || file.EndsWith(".", StringComparison.Ordinal)) continue;
                    DeleteSafeFile(Path.Combine(folder, file));
                    DeleteSafeFile(Path.Combine(folder, DownloadRecordPrefix + file));
                }
                WindowsUninstall.RemoveEmptyDirectory(folder);
            }
            WindowsUninstall.RemoveEmptyDirectory(root);
        }

        static bool Inside(string path, string folder) =>
            (path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).StartsWith(
                folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        static void DeleteSafeFile(string path)
        {
            if (WindowsUninstall.FileIsSafe(path)) File.Delete(path);
        }


        /// <summary>format_model_size：1024 ごとの単位（B・KiB・MiB・GiB・TiB）。</summary>
        public static string FormatSize(long size)
        {
            double amount = size;
            foreach (var unit in new[] { "B", "KiB", "MiB", "GiB", "TiB" })
            {
                if (amount < 1024 || unit == "TiB")
                    return unit == "B" ? $"{size} B" : amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " " + unit;
                amount /= 1024;
            }
            return size + " B";
        }

        /// <summary>model_folder_state：(開くフォルダか null, 開けないときの理由)。</summary>
        public static (string Folder, string Reason) FolderState(StorageRow row)
        {
            if (row == null) return (null, I18n.Tr("models.folder_no_row"));
            if (row.Size == null && string.IsNullOrEmpty(row.Error)) return (null, I18n.Tr("models.folder_not_downloaded"));
            bool exists;
            try { exists = row.Folder != null && FolderExists(row.Folder); }
            catch (Exception) { exists = false; }  // アクセスの拒否など：開けないフォルダとして扱う
            if (!exists) return (null, I18n.Tr("models.folder_missing", ("path", Py.Str(row.Folder))));
            return (row.Folder, "");
        }

        /// <summary>試験で差し替える（Python 版の試験の Path.is_dir の差し替えと同じ）。</summary>
        public static Func<string, bool> FolderExists = Directory.Exists;
    }
}
