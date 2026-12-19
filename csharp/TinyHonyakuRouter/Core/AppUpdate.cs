// アプリの更新。GitHub のリリースから新しい版を探し、ZIP を取得・照合・展開して、アプリの終了後にファイルを差し替える。
// 流れは JumpDrill の Update.exe と同じ：
//   1. 動いているアプリが <アプリ>\.update\<id>\ に ZIP を取得し、照合して new\ に展開する（Prepare）。
//   2. 自分の exe の写しを同じフォルダーに置き、--apply-update で起動してから終了する（Launch）。
//   3. 写しがアプリの終了を待ち、元のファイルを backup\ に写してから差し替え、新しい版を起動する（Apply）。
//      途中で失敗したら backup\ から元に戻し、元の版を起動して理由を出す。
//   4. .update は、次に起動したアプリが消す（写しは自分を消せない）。差し替えの途中で PC が落ちたときも、そこで元に戻す（Recover）。
// 触れるのは ZIP に入っているファイルと、前の版の一覧（TinyHonyakuRouter.package.json）にあって今回は無いファイルだけ。
// 設定・辞書・キャッシュ・モデル・追加部品はアプリのフォルダーの外にあり、自動起動のショートカットは同じ exe を指し続ける。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Core
{
    /// <summary>利用者に見せる文の付いた、更新の失敗。</summary>
    sealed class UpdateError : Exception
    {
        public UpdateError(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>今より新しい版のリリース。Sha256 が null なら（配布元にハッシュが無い）自動では更新しない。</summary>
    sealed class UpdateRelease
    {
        public Version Version;
        public string Url, Sha256, Page;
        public long Size;
    }

    static class AppUpdate
    {
        public const string Repository = "https://github.com/Buri28/TinyHonyakuRouter";
        const string ReleasesApi = "https://api.github.com/repos/Buri28/TinyHonyakuRouter/releases?per_page=100";
        public const string ApplyArgument = "--apply-update";
        /// <summary>更新の後の最初の起動に付ける（差し替えの終わりの印を待たずに動く）。</summary>
        public const string UpdatedArgument = "--updated";

        const string ExeName = "TinyHonyakuRouter.exe";
        const string WorkFolder = ".update";
        const string ReadyEventVariable = "THR_UPDATE_READY_EVENT";
        const string ReadyEventPrefix = @"Local\TinyHonyakuRouter-Update-";
        // 差し替えの印。写しが動いている間は開いたままにする。差し替えを始める直前に、増えるファイルの一覧を書く
        // （空なら、まだ何も差し替えていない）。終わるか元に戻したら消す。
        const string Marker = "applying";
        static readonly string[] Required = { ExeName, WindowsUninstall.PackageManifest, @"bergamot\host.html" };
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        // 待つ長さ（試験で短くする）
        internal static TimeSpan BusyWait = TimeSpan.FromSeconds(20);

        // ---- 新しい版の確認

        /// <summary>リリースの一覧の取得元。TINYHONYAKUROUTER_UPDATE_SOURCE は試験用：ループバックの URL だけを受け付け、0 なら確認しない（null）。</summary>
        static string Source
        {
            get
            {
                var test = AppEnv.Get("UPDATE_SOURCE");
                if (test == "0") return null;
                return Uri.TryCreate(test, UriKind.Absolute, out var uri) && uri.IsLoopback ? test : ReleasesApi;
            }
        }

        /// <summary>今より新しい版。無ければ null。取得できなければ DownloadError。</summary>
        public static UpdateRelease Check(DownloadCancel cancel)
        {
            var source = Source;
            return source == null ? null : Newest(ModelDownload.GetJson(source, cancel, 20), Current, source);
        }

        public static Version Current
        {
            get
            {
                var version = typeof(AppUpdate).Assembly.GetName().Version;
                return new Version(version.Major, version.Minor, version.Build);
            }
        }

        /// <summary>v0.1.2 の形の版。数値として比べる。それ以外（opus-mt-v1・v0.2.0-beta など）は null。</summary>
        public static Version ParseTag(string tag)
        {
            var match = Regex.Match(tag ?? "", @"^v?([0-9]{1,9})\.([0-9]{1,9})\.([0-9]{1,9})$");
            return match.Success ? new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value)) : null;
        }

        /// <summary>リリースの一覧から、current より新しい一番新しい版。下書き・プレリリース・モデルや追加部品のリリース・
        /// Windows 用の ZIP（Windows-TinyHonyakuRouter-版.zip）の無いリリースは数えない。</summary>
        public static UpdateRelease Newest(object releases, Version current, string source = ReleasesApi)
        {
            UpdateRelease newest = null;
            foreach (var release in (releases as List<object> ?? new List<object>()).OfType<JsonObject>())
            {
                var version = ParseTag(release.Get("tag_name") as string);
                if (version == null || version <= current || newest != null && version <= newest.Version) continue;
                if (Equals(release.Get("draft"), true) || Equals(release.Get("prerelease"), true)) continue;
                foreach (var asset in (release.Get("assets") as List<object> ?? new List<object>()).OfType<JsonObject>())
                {
                    if (!Equals(asset.Get("name"), $"Windows-TinyHonyakuRouter-{version}.zip")) continue;
                    if (!(asset.Get("browser_download_url") is string url) || !FromSource(url, source)) continue;
                    if (!(asset.Get("size") is JsonNumber number) || !number.TryGetInt64(out var size) || size <= 0) continue;
                    var digest = Regex.Match(asset.Get("digest") as string ?? "", "^sha256:([0-9a-fA-F]{64})$");
                    var page = release.Get("html_url") as string;
                    newest = new UpdateRelease
                    {
                        Version = version, Url = url, Size = size,
                        Sha256 = digest.Success ? digest.Groups[1].Value.ToLowerInvariant() : null,
                        Page = page != null && page.StartsWith(Repository + "/", StringComparison.Ordinal) ? page : Repository + "/releases",
                    };
                    break;
                }
            }
            return newest;
        }

        static bool FromSource(string url, string source) => source == ReleasesApi
            ? url.StartsWith(Repository + "/releases/download/", StringComparison.Ordinal)
            : Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Port == new Uri(source).Port;

        // ---- 取得と展開（アプリの動いている間）

        /// <summary>自動で更新できない理由（できるなら null）。配布の一覧が無いのは、開発用のビルドか、ZIP からそろえていないフォルダー。</summary>
        public static string Blocked(string install, UpdateRelease release)
        {
            if (release.Sha256 == null) return I18n.Tr("update.err.no_hash");
            if (!File.Exists(Path.Combine(install, WindowsUninstall.PackageManifest))) return I18n.Tr("update.err.not_packaged");
            try
            {
                var probe = Path.Combine(install, "." + Guid.NewGuid().ToString("N") + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return null;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Log.Write("update: cannot write " + install + ": " + error.Message);
                return I18n.Tr("update.err.not_writable", ("folder", install));
            }
        }

        /// <summary>ZIP を取得・照合・展開し、差し替える写しを置く。戻り値は作業フォルダー。失敗・中止なら何も残さない。</summary>
        public static string Prepare(string install, UpdateRelease release, Action<long, long?> progress, DownloadCancel cancel)
        {
            var work = Path.Combine(install, WorkFolder, Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(work);
                var zip = Path.Combine(work, "package.zip");
                var name = Path.GetFileName(new Uri(release.Url).LocalPath);
                try { ModelDownload.DownloadFile(release.Url, zip, release.Size, release.Sha256, name, 0, release.Size, progress, cancel); }
                catch (DownloadError error) when (error.Message == I18n.Tr("download.err.hash", ("name", name)))
                {
                    throw new UpdateError(I18n.Tr("update.err.hash"), error);
                }
                var fresh = Path.Combine(work, "new");
                Extract(zip, fresh, cancel);
                File.Delete(zip);
                var missing = Required.FirstOrDefault(file => !File.Exists(Path.Combine(fresh, file)));
                if (missing != null) throw new UpdateError(I18n.Tr("update.err.package", ("detail", missing)));
                var built = FileVersionInfo.GetVersionInfo(Path.Combine(fresh, ExeName));
                var version = new Version(built.FileMajorPart, built.FileMinorPart, built.FileBuildPart);
                // 違う版の exe だと、更新しても同じ更新を勧め続ける
                if (version != release.Version) throw new UpdateError(I18n.Tr("update.err.package", ("detail", $"{ExeName} {version}")));
                // バイト列で写す：ブラウザで取得した印（Zone.Identifier）を写すと、起動のときに Windows が確認を出す
                File.WriteAllBytes(Path.Combine(work, ExeName), File.ReadAllBytes(Path.Combine(install, ExeName)));
                var config = Path.Combine(install, ExeName + ".config");
                if (File.Exists(config)) File.WriteAllBytes(Path.Combine(work, ExeName + ".config"), File.ReadAllBytes(config));
                cancel.Check();
                return work;
            }
            catch (Exception error)
            {
                RemoveWork(work);
                if (error is IOException || error is UnauthorizedAccessException || error is InvalidDataException)
                    throw new UpdateError(error.Message, error);
                throw;
            }
        }

        /// <summary>folder の外へ出る名前の項目があれば、どれも展開しない。</summary>
        internal static void Extract(string zip, string folder, DownloadCancel cancel)
        {
            var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            using (var archive = ZipFile.OpenRead(zip))
            {
                var targets = new List<(ZipArchiveEntry Entry, string Target)>();
                foreach (var entry in archive.Entries)
                {
                    string target = null;
                    if (entry.FullName.IndexOf(':') < 0)
                        try { target = Path.GetFullPath(Path.Combine(root, entry.FullName)); }
                        catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException) { }
                    if (target == null || !target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new UpdateError(I18n.Tr("update.err.package", ("detail", entry.FullName)));
                    targets.Add((entry, target));
                }
                Directory.CreateDirectory(root);
                foreach (var (entry, target) in targets)
                {
                    cancel.Check();
                    if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\")) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var source = entry.Open()) WriteThrough(source, target);
                }
            }
        }

        /// <summary>差し替える写しを起動し、動き出すのを待つ。この後、呼んだ側はアプリを終える。起動できなければ作業フォルダーを消す。</summary>
        public static void Launch(string work, Version version, bool startHidden)
        {
            try { StartHelper(work, version, startHidden); }
            catch (Exception error)
            {
                RemoveWork(work);
                throw error as UpdateError ?? new UpdateError(error.Message, error);
            }
        }

        static void StartHelper(string work, Version version, bool startHidden)
        {
            using (var app = Process.GetCurrentProcess())
                File.WriteAllText(Path.Combine(work, "plan.json"), Json.Serialize(new JsonObject
                {
                    ["pid"] = app.Id.ToString(), ["started"] = app.StartTime.ToUniversalTime().Ticks.ToString(),
                    ["version"] = version.ToString(), ["language"] = I18n.Current, ["hidden"] = startHidden,
                }, false), Utf8);
            // シェルから起動する：待ち受けのソケットなどを写しに引き継がせない（引き継ぐと、新しい版が同じポートを使えない）
            var start = new ProcessStartInfo(Path.Combine(work, ExeName), ApplyArgument)
            {
                UseShellExecute = true, WorkingDirectory = Directory.GetCurrentDirectory(),
            };
            using (var helper = Process.Start(start) ?? throw new UpdateError(I18n.Tr("update.err.helper")))
            {
                Log.Write($"update: helper {helper.Id} started for v{version}");
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (!File.Exists(Path.Combine(work, Marker)))
                {
                    if (helper.HasExited || DateTime.UtcNow > deadline)
                    {
                        try { if (!helper.HasExited) helper.Kill(); } catch (Exception error) when (error is InvalidOperationException || error is Win32Exception) { }
                        throw new UpdateError(I18n.Tr("update.err.helper"));
                    }
                    Thread.Sleep(50);
                }
            }
        }

        // ---- 差し替え（写しのプロセス）

        /// <summary>--apply-update。exe は作業フォルダーの写し自身。終了コード：0 更新した、1 できなかった（理由は画面に出した）。</summary>
        public static int Apply(string exe)
        {
            var work = Path.GetDirectoryName(exe);
            var parent = Path.GetDirectoryName(work);
            var plan = File.Exists(Path.Combine(work, "plan.json")) && Path.GetFileName(parent) == WorkFolder
                ? Json.Parse(File.ReadAllText(Path.Combine(work, "plan.json"), Utf8)) as JsonObject : null;
            if (plan == null) return 1;
            var install = Path.GetDirectoryName(parent);
            var app = Path.Combine(install, ExeName);
            I18n.SetLanguage(plan.Get("language") as string);
            var hidden = Equals(plan.Get("hidden"), true);
            var marker = Path.Combine(work, Marker);
            var closed = false;
            var restored = true;
            string reason;
            using (var mark = new FileStream(marker, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                try
                {
                    try { WindowsUninstall.WaitForExit(int.Parse((string)plan.Get("pid")), long.Parse((string)plan.Get("started"))); }
                    catch (IOException error) { throw new UpdateError(I18n.Tr("update.err.not_closed"), error); }
                    closed = true;
                    List<string> added;
                    try { added = Swap(install, work, mark); }
                    catch (RestoreFailed) { restored = false; throw; }
                    if (!Starts(app, UpdatedArgument + (hidden ? " " + WindowsStartup.StartupArgument : "")))
                    {
                        try { Restore(install, work, added); }
                        catch (Exception error) { restored = false; throw new RestoreFailed(error); }
                        throw new UpdateError(I18n.Tr("update.err.start"));
                    }
                    KeepEdited(install, work);
                    reason = null;
                    Log.Write($"update: v{plan.Get("version")} installed in {install}");
                }
                catch (Exception error)
                {
                    Log.Write("update: " + error);
                    reason = error.Message;
                }
            }
            if (restored) TryDelete(marker);  // 元に戻せなかったら残す：次の起動でもう一度戻す（Recover）
            if (reason == null) return 0;
            if (closed)
                try { using (Process.Start(StartInfo(app, hidden ? WindowsStartup.StartupArgument : ""))) { } }
                catch (Exception error) when (error is Win32Exception || error is IOException) { Log.Write("update: restart: " + error.Message); }
            ShowFailure(I18n.Tr(restored ? "update.failed_restored" : "update.failed_broken", ("error", reason)));
            return 1;
        }

        static void ShowFailure(string text)
        {
            using (var box = new MessageDialog(null, I18n.Tr("update.title"), text, null, MessageBoxIcon.Error,
                                               new[] { I18n.Tr("update.open_page"), I18n.Tr("dialog.close") }, 1, 1) { TopMost = true })
            {
                box.ShowDialog();
                if (box.Clicked == 0) Gui.MainWindow.OpenUrl(Repository + "/releases");
            }
        }

        static ProcessStartInfo StartInfo(string exe, string arguments) =>
            new ProcessStartInfo(exe, arguments) { UseShellExecute = false, WorkingDirectory = Directory.GetCurrentDirectory() };

        /// <summary>新版が翻訳 API の待ち受けを始めたことを確認する。</summary>
        internal static bool Starts(string exe, string arguments)
        {
            try
            {
                var name = ReadyEventPrefix + Guid.NewGuid().ToString("N");
                using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name))
                {
                    var info = StartInfo(exe, arguments);
                    info.EnvironmentVariables[ReadyEventVariable] = name;
                    using (var process = Process.Start(info))
                    {
                        var timer = Stopwatch.StartNew();
                        while (timer.Elapsed < TimeSpan.FromSeconds(30) && !process.HasExited)
                            if (ready.WaitOne(50)) return !process.HasExited;
                        if (!process.HasExited)
                        {
                            try { process.Kill(); }
                            catch (InvalidOperationException) { }  // 終了状態を調べた直後に終わった
                            process.WaitForExit(5000);
                        }
                        return false;
                    }
                }
            }
            catch (Win32Exception error)
            {
                Log.Write("update: start: " + error.Message);
                return false;
            }
        }

        internal static void ConfirmStarted()
        {
            var name = Environment.GetEnvironmentVariable(ReadyEventVariable);
            if (name == null || !name.StartsWith(ReadyEventPrefix, StringComparison.Ordinal)
                || !Guid.TryParseExact(name.Substring(ReadyEventPrefix.Length), "N", out _)) return;
            Environment.SetEnvironmentVariable(ReadyEventVariable, null);
            if (EventWaitHandle.TryOpenExisting(name, out var ready))
                using (ready) ready.Set();
        }

        /// <summary>元に戻すことにも失敗した。</summary>
        internal sealed class RestoreFailed : Exception
        {
            public RestoreFailed(Exception inner) : base(inner.Message, inner) { }
        }

        /// <summary>work\new のファイルを install に置く。失敗したら元に戻してから投げる。戻り値は新しく増えたファイル。
        /// exe を最後に替える：途中で落ちても、元の exe が起動して Recover で戻せる。</summary>
        internal static List<string> Swap(string install, string work, FileStream mark)
        {
            var fresh = Path.Combine(work, "new");
            var backup = Path.Combine(work, "backup");
            var files = Files(fresh).OrderBy(name => name == ExeName ? 1 : 0).ToList();
            var old = Manifest(install);
            var obsolete = old.Keys.Where(name => WindowsUninstall.IsPackagePath(name) && !files.Contains(name, StringComparer.OrdinalIgnoreCase)
                                                  && Unchanged(install, name, old)).ToList();
            var existing = files.Where(name => File.Exists(Path.Combine(install, name))).ToList();
            var added = files.Except(existing).ToList();

            // まだ何も変えない：置けない・使用中なら、ここで止める
            foreach (var name in files)
            {
                var target = Path.Combine(install, name);
                if (Directory.Exists(target) || !Plain(install, name)) throw new UpdateError(I18n.Tr("update.err.write", ("name", name)));
            }
            var deadline = DateTime.UtcNow + BusyWait;
            foreach (var name in existing.Concat(obsolete)) RequireFree(install, name, deadline);
            try
            {
                foreach (var name in existing.Concat(obsolete))
                {
                    var target = Path.Combine(backup, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var source = File.OpenRead(Path.Combine(install, name))) WriteThrough(source, target);
                }
                var journal = Utf8.GetBytes("swap\n" + string.Join("\n", added));
                mark.Write(journal, 0, journal.Length);
                mark.Flush(true);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new UpdateError(error.Message, error);
            }
            try
            {
                foreach (var name in obsolete) Retry(() => File.Delete(Path.Combine(install, name)));
                foreach (var name in files)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(install, name)));
                    Retry(() => Replace(Path.Combine(fresh, name), Path.Combine(install, name)));
                }
            }
            catch (Exception error)
            {
                try { Restore(install, work, added); }
                catch (Exception second) { throw new RestoreFailed(second); }
                throw new UpdateError(error.Message, error);
            }
            return added;
        }

        /// <summary>差し替えたファイルを backup から戻し、増えたファイルを消す。まだ差し替えていないもの（new に残っているもの）には触れない。
        /// 途中まで戻した後に、もう一度呼んでもよい。exe を最初に戻す：途中で止まっても、元の exe が起動して続きを戻せる。</summary>
        internal static void Restore(string install, string work, IEnumerable<string> added)
        {
            var fresh = Path.Combine(work, "new");
            var backup = Path.Combine(work, "backup");
            if (!Directory.Exists(backup)) return;
            PutBack(ExeName);
            foreach (var name in added)
            {
                if (File.Exists(Path.Combine(fresh, name)) || !Plain(install, name)) continue;
                var target = Path.Combine(install, name);
                if (File.Exists(target)) Retry(() => File.Delete(target));
                if (name.IndexOf('\\') >= 0) RemoveEmpty(Path.GetDirectoryName(target));
            }
            foreach (var name in Files(backup)) PutBack(name);
            Log.Write("update: restored " + install);

            void PutBack(string name)
            {
                if (File.Exists(Path.Combine(fresh, name)) || !File.Exists(Path.Combine(backup, name))) return;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(install, name)));
                Retry(() => Replace(Path.Combine(backup, name), Path.Combine(install, name)));
            }
        }

        /// <summary>アプリのフォルダーにある同梱の辞書を利用者が直していたら、.bak に残す（ふだん使う辞書は設定のフォルダーにある）。</summary>
        internal static void KeepEdited(string install, string work)
        {
            var backup = Path.Combine(work, "backup");
            var old = Manifest(backup);
            foreach (var name in Files(backup).Where(name => name.StartsWith(@"dictionaries\", StringComparison.OrdinalIgnoreCase) && !Unchanged(backup, name, old)))
                try { File.Copy(Path.Combine(backup, name), Path.Combine(install, name + ".bak"), true); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Log.Write("update: " + error.Message); }
        }

        /// <summary>差し替えか、元に戻す処理が途中で止まっているか。差し替えは exe が最後、戻すときは exe が最初：
        /// new に exe があれば差し替えの途中、new にも backup にも無ければ戻している途中、backup にだけあれば差し替えは終わっている。</summary>
        static bool Halfway(string work) =>
            File.Exists(Path.Combine(work, "new", ExeName)) || !File.Exists(Path.Combine(work, "backup", ExeName));

        // ---- 起動のとき

        /// <summary>前の更新の後片付け。差し替えの途中で止まっていたら元に戻す。false なら、ほかのプロセスが差し替えているので起動しない
        /// （終わると、そのプロセスが起動する）。</summary>
        public static bool Recover(string install, bool updated)
        {
            var root = Path.Combine(install, WorkFolder);
            if (!IsFolder(root)) return true;
            var works = Directory.GetDirectories(root);
            foreach (var work in works)
            {
                var marker = Path.Combine(work, Marker);
                if (!File.Exists(marker)) continue;
                try
                {
                    string[] journal;
                    using (var mark = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.None))
                    using (var reader = new StreamReader(mark, Utf8)) journal = reader.ReadToEnd().Split('\n');
                    if (journal[0] == "swap" && Halfway(work))
                    {
                        Log.Write("update: an update stopped halfway");
                        Restore(install, work, journal.Skip(1).Where(name => name.Length > 0));
                    }
                    File.Delete(marker);
                }
                catch (IOException) when (Locked(marker))
                {
                    if (!updated) return false;
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    Log.Write("update: recover: " + error.Message);
                }
            }
            new Thread(() =>
            {
                // 写しは、失敗の知らせを閉じるまで動いていることがある。消せなければ次の起動で消す
                for (var i = 0; i < 120 && works.Any(work => Directory.Exists(work)); i++)
                {
                    foreach (var work in works)
                        if (Directory.Exists(work) && !File.Exists(Path.Combine(work, Marker))) RemoveWork(work);
                    Thread.Sleep(500);
                }
            }) { IsBackground = true, Name = "update cleanup" }.Start();
            return true;
        }

        static bool Locked(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) return false; }
            catch (FileNotFoundException) { return false; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static void RemoveWork(string work)
        {
            try
            {
                var root = Path.GetDirectoryName(work);
                if (!IsFolder(root)) return;
                if (IsFolder(work)) Directory.Delete(work, true);
                RemoveEmpty(root);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
        }

        /// <summary>アンインストール：残っている .update を消す。</summary>
        internal static void RemoveAllWork(string install)
        {
            try
            {
                var root = Path.Combine(install, WorkFolder);
                if (WindowsUninstall.DirectoryIsSafe(root)) Directory.Delete(root, true);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Log.Write("uninstall: " + error.Message); }
        }

        // ---- ファイル

        /// <summary>リンク（ジャンクションなど）ではないフォルダーか。アプリのフォルダーの親がリンクでもかまわない。</summary>
        static bool IsFolder(string path) => Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

        static void RemoveEmpty(string path)
        {
            if (IsFolder(path) && Directory.GetFileSystemEntries(path).Length == 0) Directory.Delete(path);
        }

        /// <summary>中身をディスクまで書き出す（差し替えの直後に電源が落ちても、空のファイルが残らない）。</summary>
        static void WriteThrough(Stream source, string target)
        {
            using (var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(file);
                file.Flush(true);
            }
        }

        static List<string> Files(string folder)
        {
            var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            return Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetFullPath(path).Substring(root.Length)).ToList();
        }

        static Dictionary<string, string> Manifest(string install)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var path = Path.Combine(install, WindowsUninstall.PackageManifest);
            try
            {
                if (File.Exists(path) && Json.Parse(File.ReadAllText(path)) is JsonObject files)
                    foreach (var file in files)
                        if (file.Value is string hash) result[file.Key] = hash;
            }
            catch (JsonException error) { Log.Write("update: " + path + ": " + error.Message); }
            return result;
        }

        static bool Unchanged(string install, string name, Dictionary<string, string> manifest)
        {
            var path = Path.Combine(install, name);
            return File.Exists(path) && Plain(install, name) && manifest.TryGetValue(name, out var hash) && ModelDownload.Sha256(path) == hash;
        }

        /// <summary>install の下を、リンク（ジャンクションなど）を通らずにたどれるか。</summary>
        static bool Plain(string install, string name)
        {
            for (var part = name; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
            {
                var path = Path.Combine(install, part);
                if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            }
            return true;
        }

        /// <summary>ほかのプロセスが開いていないか（動いている exe・DLL も開けない）。終了の直後は放すまで少しかかるので待つ。</summary>
        static void RequireFree(string install, string name, DateTime deadline)
        {
            while (true)
            {
                try
                {
                    using (new FileStream(Path.Combine(install, name), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return;
                }
                catch (IOException error)
                {
                    if (DateTime.UtcNow > deadline) throw new UpdateError(I18n.Tr("update.err.in_use", ("name", name)), error);
                }
                catch (UnauthorizedAccessException error)
                {
                    if (DateTime.UtcNow > deadline) throw new UpdateError(I18n.Tr("update.err.write", ("name", name)), error);
                }
                Thread.Sleep(250);
            }
        }

        internal static void Retry(Action action)
        {
            var deadline = DateTime.UtcNow + BusyWait;
            while (true)
            {
                try { action(); return; }
                catch (Exception error) when ((error is IOException || error is UnauthorizedAccessException) && DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(250);
                }
            }
        }

        /// <summary>同じボリュームの中で、置き換えを1回で行う（target の無い瞬間を作らない）。</summary>
        static void Replace(string source, string target)
        {
            if (!MoveFileEx(source, target, 1 | 8))  // MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH
                throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message + " " + target);
        }

        static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Log.Write("update: " + error.Message); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string existing, string target, int flags);
    }
}
