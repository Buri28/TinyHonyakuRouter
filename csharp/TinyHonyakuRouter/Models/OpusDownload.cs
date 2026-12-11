using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Translation;

namespace TinyHonyakuRouter.Models
{
    static partial class ModelDownload
    {
        public const string OpusAddonId = "opus-mt-runtime";
        public const string OpusArchiveName = "TinyHonyakuRouter-OPUS-MT-win-x64-v1.zip";
        /// <summary>既定の取得元：GitHub のリリース（タグ opus-mt-v1）。添付ファイルはフォルダーを持てないので、
        /// モデルのファイルは「モデル名.ファイル名」の名前で置く（OpusAssetName）。</summary>
        public const string OpusReleaseUrl = "https://github.com/Buri28/TinyHonyakuRouter/releases/download/opus-mt-v1";

        /// <summary>取得元。環境変数 TINYHONYAKUROUTER_OPUS_MT_SOURCE（フォルダーか URL）、exe の隣の opus-mt（追加部品の
        /// ZIP があるとき）、既定の GitHub のリリースの順に使う。</summary>
        public static string OpusSource
        {
            get
            {
                var env = AppEnv.Get("OPUS_MT_SOURCE");
                if (!string.IsNullOrEmpty(env)) return env;
                var local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "opus-mt");
                return File.Exists(Path.Combine(local, OpusArchiveName)) ? local : OpusReleaseUrl;
            }
        }

        /// <summary>追加部品とモデルの取得元があるか（既定の GitHub のリリースがあるので常にある）。</summary>
        public static bool OpusSourceAvailable => !string.IsNullOrEmpty(OpusSource);

        /// <summary>モデルのファイルの取得元での名前。フォルダーの取得元は「モデル名/ファイル名」、URL の取得元は
        /// 「モデル名.ファイル名」（GitHub のリリースの添付ファイルはフォルダーを持てないため）。</summary>
        public static string OpusAssetName(string source, string model, string file) =>
            Path.IsPathRooted(source) ? model + "/" + file : model + "." + file;

        static DownloadOffer OpusOffer(OpusModels model)
        {
            var addon = !OpusRuntime.Installed;
            var missing = model != null && !OpusRuntime.ModelReady(model);
            var locations = new[] { addon ? OpusRuntime.Folder : null, missing ? AppEnv.OpusFolder(model.Name) : null };
            var size = (addon ? OpusRuntime.ArchiveSize : 0) + (missing ? model.Files.Sum(f => f.Size) : 0);
            return new DownloadOffer
            {
                Id = model?.Name ?? OpusAddonId,
                Engine = "ctranslate2",
                Model = model == null ? OpusAddonId : addon ? model.Name + " + " + OpusAddonId : model.Name,
                Source = OpusSource,
                Size = FormatSize(size), Bytes = size,
                Destination = string.Join(Environment.NewLine, locations.Where(path => path != null)),
            };
        }

        static long CopyOpusFile(string name, string path, long size, string hash, long done, long total,
            Action<long, long?> progress, DownloadCancel cancel)
        {
            cancel.Check();
            var source = OpusSource;
            if (!Path.IsPathRooted(source))
                return DownloadFile(source.TrimEnd('/') + "/" + name, path, size, hash, name, done, total, progress, cancel);
            using (var input = File.OpenRead(Path.Combine(source, name)))
            using (var output = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                var buffer = new byte[Chunk];
                int read;
                long copied = 0;
                while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    cancel.Check();
                    copied += read;
                    if (copied > size) break;
                    output.Write(buffer, 0, read);
                    progress(done + copied, total);
                }
                if (copied != size) throw new DownloadError(I18n.Tr("download.err.hash", ("name", name)));
            }
            if (Sha256(path) != hash) throw new DownloadError(I18n.Tr("download.err.hash", ("name", name)));
            return done + size;
        }

        static string FetchOpus(OpusModels model, Action<long, long?> progress, DownloadCancel cancel)
        {
            var addon = !OpusRuntime.Installed;
            var missing = model != null && !OpusRuntime.ModelReady(model);
            var total = (addon ? OpusRuntime.ArchiveSize : 0) + (missing ? model.Files.Sum(f => f.Size) : 0);
            var staging = Path.Combine(AppEnv.SettingsDir, ".opus-mt-" + Guid.NewGuid().ToString("N"));
            FileStream stagingLock = null;
            try
            {
                RemoveOpusStaging();
                Directory.CreateDirectory(staging);
                stagingLock = File.Open(Path.Combine(staging, ".lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                long done = 0;
                var unpacked = Path.Combine(staging, "runtime");
                if (addon)
                {
                    var archive = Path.Combine(staging, OpusArchiveName);
                    done = CopyOpusFile(OpusArchiveName, archive, OpusRuntime.ArchiveSize, OpusRuntime.ArchiveHash,
                        done, total, progress, cancel);
                    ZipFile.ExtractToDirectory(archive, unpacked);
                    if (!OpusRuntime.Matches(Path.Combine(unpacked, OpusRuntime.LibraryName), OpusRuntime.LibrarySize, OpusRuntime.LibraryHash))
                        throw new DownloadError(I18n.Tr("download.err.hash", ("name", OpusRuntime.LibraryName)));
                }
                var prepared = model == null ? null : Path.Combine(staging, model.Name);
                if (missing)
                {
                    Directory.CreateDirectory(prepared);
                    foreach (var file in model.Files)
                        done = CopyOpusFile(OpusAssetName(OpusSource, model.Name, file.Name), Path.Combine(prepared, file.Name),
                            file.Size, file.Hash, done, total, progress, cancel);
                }
                cancel.Check();
                Engines.BuiltinSlot.Wait();
                try
                {
                    cancel.Check();
                    if (missing) InstallOpusFiles(prepared, AppEnv.OpusFolder(model.Name));
                    if (addon) InstallOpusFiles(unpacked, OpusRuntime.Folder);
                }
                finally { Engines.BuiltinSlot.Release(); }
                return I18n.Tr("download.done", ("model", model?.Name ?? OpusAddonId));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is InvalidDataException)
            {
                throw new DownloadError(I18n.Tr("download.err.source", ("error", error.Message)));
            }
            finally
            {
                stagingLock?.Dispose();
                RemoveOpusStage(staging);
            }
        }

        static void RemoveOpusStaging()
        {
            if (!Directory.Exists(AppEnv.SettingsDir)) return;
            foreach (var folder in Directory.GetDirectories(AppEnv.SettingsDir, ".opus-mt-*"))
            {
                const string prefix = ".opus-mt-";
                var name = Path.GetFileName(folder);
                if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(name.Substring(prefix.Length), "N", out _)) continue;
                try
                {
                    // A fresh directory may belong to an installer that is about to create its lock.
                    if (Directory.GetLastWriteTimeUtc(folder) > DateTime.UtcNow.AddDays(-1) ||
                        (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                    var lockPath = Path.Combine(folder, ".lock");
                    using (File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) { }
                    RemoveOpusStage(folder);
                }
                catch (IOException) { }  // Another instance is using or removing this staging directory.
                catch (UnauthorizedAccessException error) { Log.Write(error.Message); }
            }
        }

        static void RemoveOpusStage(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (IOException error) { Log.Write(error.Message); }
            catch (UnauthorizedAccessException error) { Log.Write(error.Message); }
        }

        static void InstallOpusFiles(string stage, string folder)
        {
            Directory.CreateDirectory(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new DownloadError(I18n.Tr("models.err.link"));
            foreach (var path in Directory.GetFiles(stage).OrderBy(path => Path.GetFileName(path) == OpusRuntime.LibraryName))
            {
                var name = Path.GetFileName(path);
                var target = Path.Combine(folder, name);
                var local = Temporary(folder, name, ".part");
                try
                {
                    File.Copy(path, local, true);
                    if (File.Exists(target)) File.Replace(local, target, null);
                    else File.Move(local, target);
                }
                finally { File.Delete(local); }
            }
        }
    }
}
