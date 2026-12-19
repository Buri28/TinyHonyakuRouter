// アプリの更新の試験。GitHub へは行かない（リリースの一覧と ZIP はループバックの模擬のサーバーが返す）。
// 差し替えは一時フォルダーの「アプリ」に対して行う。exe を起動し直すところは含まない（別に通しで確かめる）。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        const string ReleaseUrl = "https://github.com/Buri28/TinyHonyakuRouter/releases/download/";
        const string BundledJson = @"dictionaries\Beat Saber 日本語.json";

        static JsonObject ReleaseEntry(string tag, string asset, string url = null, long size = 100, string digest = null, bool draft = false, bool prerelease = false) =>
            new JsonObject
            {
                ["tag_name"] = tag, ["draft"] = draft, ["prerelease"] = prerelease,
                ["html_url"] = AppUpdate.Repository + "/releases/tag/" + tag,
                ["assets"] = asset == null ? new List<object>() : new List<object>
                {
                    new JsonObject
                    {
                        ["name"] = asset, ["size"] = size, ["browser_download_url"] = url ?? ReleaseUrl + tag + "/" + asset,
                        ["digest"] = digest ?? "sha256:" + new string('A', 64),
                    },
                },
            };

        static string ZipName(string version) => $"Windows-TinyHonyakuRouter-{version}.zip";

        static UpdateRelease Newest(string current, params JsonObject[] releases) =>
            AppUpdate.Newest(Json.Parse(Json.Serialize(releases.Cast<object>().ToList(), false)), Version.Parse(current));

        public static void UpdateComparesVersionsAsNumbers()
        {
            var releases = new[] { ReleaseEntry("v0.1.9", ZipName("0.1.9")), ReleaseEntry("v0.1.10", ZipName("0.1.10")), ReleaseEntry("v0.1.2", ZipName("0.1.2")) };
            Check.Equal("0.1.10", Newest("0.1.9", releases)?.Version.ToString(), "0.1.10 is newer than 0.1.9");
            Check.Equal("0.1.10", Newest("0.1.1", releases)?.Version.ToString(), "newest of all");
            Check.Equal(null, Newest("0.1.10", releases), "same version");
            Check.Equal(null, Newest("0.2.0", releases), "older versions");
            Check.Equal(new string('a', 64), Newest("0.1.9", releases).Sha256, "digest in lower case");
            Check.Equal(AppUpdate.Repository + "/releases/tag/v0.1.10", Newest("0.1.9", releases).Page, "page");
            foreach (var tag in new[] { "opus-mt-v1", "v1", "v1.2", "v0.2.0-beta", "v1.2.3.4", "v99999999999.0.0", "", null })
                Check.Equal(null, AppUpdate.ParseTag(tag), "tag " + tag);
        }

        public static void UpdateIgnoresReleasesThatAreNotTheApp()
        {
            Check.Equal(null, Newest("0.1.1",
                ReleaseEntry("opus-mt-v1", "TinyHonyakuRouter-OPUS-MT-win-x64-v1.zip"),
                ReleaseEntry("opus-mt-v9.9.9", ZipName("9.9.9")),
                ReleaseEntry("v0.5.0", null),                                              // 資材が無い
                ReleaseEntry("v0.5.1", "TinyHonyakuRouter-0.5.1.zip"),                      // Windows 用の ZIP ではない
                ReleaseEntry("v0.5.2", ZipName("0.5.1")),                                   // 名前の版が違う
                ReleaseEntry("v0.5.3", ZipName("0.5.3"), "https://example.com/" + ZipName("0.5.3")),  // ほかの配布元
                ReleaseEntry("v0.5.4", ZipName("0.5.4"), size: 0),
                ReleaseEntry("v0.5.5", ZipName("0.5.5"), draft: true),
                ReleaseEntry("v0.5.6-rc1", ZipName("0.5.6"), prerelease: true),
                ReleaseEntry("v0.5.7", ZipName("0.5.7"), prerelease: true)), "nothing to offer");
            // ZIP の無いリリースの下に、ZIP のある新しい版があればそれを選ぶ
            Check.Equal("0.1.2", Newest("0.1.1", ReleaseEntry("v0.5.0", null), ReleaseEntry("v0.1.2", ZipName("0.1.2"))).Version.ToString(), "with a ZIP");
            Check.Equal(null, AppUpdate.Newest(new JsonObject { ["message"] = "rate limit" }, new Version(0, 1, 1)), "not a list");
            var unsigned = Newest("0.1.1", ReleaseEntry("v0.1.2", ZipName("0.1.2"), digest: "md5:abc"));
            Check.True(unsigned != null && unsigned.Sha256 == null, "found, but without a hash");
            Check.Equal(I18n.Tr("update.err.no_hash"), AppUpdate.Blocked(EnvScope.Current.Root, unsigned), "not installed automatically");
        }

        // ---- 取得と展開

        static string Sha256Digest(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return "sha256:" + string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
        }

        /// <summary>試験用のアプリのフォルダーと、新しい版の ZIP を返す模擬のサーバー。新しい版の exe は、この試験が参照している本体の exe。</summary>
        sealed class UpdateScope : IDisposable
        {
            public readonly string App = Path.Combine(EnvScope.Current.Root, "app");
            public readonly Dictionary<string, byte[]> Package = new Dictionary<string, byte[]>();
            public byte[] Zip;
            public readonly MockServer Server;
            public Action<Stream> Send;
            public string Digest;
            readonly TimeSpan wait = AppUpdate.BusyWait;

            public UpdateScope()
            {
                AppUpdate.BusyWait = TimeSpan.FromSeconds(0.6);
                Put("TinyHonyakuRouter.exe", "old exe");
                Put("Microsoft.Web.WebView2.Core.dll", "old dll");
                Put(@"bergamot\host.html", "old page");
                Put(@"bergamot\cld2.js", "old, gone in the new version");
                Put(BundledJson, "{\"old\": \"同梱\"}");
                var manifest = new JsonObject();
                foreach (var name in new[] { "Microsoft.Web.WebView2.Core.dll", @"bergamot\host.html", @"bergamot\cld2.js", BundledJson })
                    manifest[name] = ModelDownload.Sha256(In(name));
                Put("TinyHonyakuRouter.package.json", Json.Serialize(manifest, false));
                Put("my-notes.txt", "mine");
                Package["TinyHonyakuRouter.exe"] = File.ReadAllBytes(typeof(AppUpdate).Assembly.Location);
                Package["Microsoft.Web.WebView2.Core.dll"] = Encoding.UTF8.GetBytes("new dll");
                Package["bergamot/host.html"] = Encoding.UTF8.GetBytes("new page");
                Package["extra/added.txt"] = Encoding.UTF8.GetBytes("new file");
                Package[BundledJson.Replace('\\', '/')] = Encoding.UTF8.GetBytes("{\"new\": \"同梱\"}");
                Package["TinyHonyakuRouter.package.json"] = Encoding.UTF8.GetBytes("{}");
                Server = new MockServer(Answer);
            }

            void Answer(string method, string path, byte[] body, Stream stream)
            {
                if (path == "/releases")
                    MockServer.Reply(stream, 200, new List<object>
                    {
                        ReleaseEntry("v" + AppUpdate.Current, ZipName(AppUpdate.Current.ToString()), $"http://127.0.0.1:{Server.Port}/zip", Zip.Length, Digest),
                    });
                else if (Send != null) Send(stream);
                else
                {
                    MockServer.Head(stream, 200, "application/zip", Zip.Length);
                    stream.Write(Zip, 0, Zip.Length);
                }
            }

            public string In(string name) => Path.Combine(App, name);
            public string Read(string name) => File.ReadAllText(In(name));
            public void Put(string name, string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(In(name)));
                File.WriteAllText(In(name), text);
            }

            public void Pack()
            {
                using (var memory = new MemoryStream())
                {
                    using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
                        foreach (var file in Package)
                            using (var stream = zip.CreateEntry(file.Key).Open()) stream.Write(file.Value, 0, file.Value.Length);
                    Zip = memory.ToArray();
                }
                Digest = Sha256Digest(Zip);
            }

            public UpdateRelease Release() => new UpdateRelease
            {
                Version = AppUpdate.Current, Url = $"http://127.0.0.1:{Server.Port}/zip", Size = Zip.Length, Sha256 = Digest.Substring(7), Page = MainWindow.ReleasePage,
            };

            public string Prepare(DownloadCancel cancel = null, Action<long, long?> progress = null) =>
                AppUpdate.Prepare(App, Release(), progress ?? ((done, total) => { }), cancel ?? new DownloadCancel());

            public List<string> Swap(string work)
            {
                using (var mark = new FileStream(Path.Combine(work, "applying"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                    return AppUpdate.Swap(App, work, mark);
            }

            /// <summary>作業フォルダーを除く、アプリのファイルの名前と中身。</summary>
            public string State() => string.Join("\n", Directory.GetFiles(App).Concat(
                Directory.GetDirectories(App).Where(folder => folder != In(".update"))
                    .SelectMany(folder => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)))
                .OrderBy(path => path, StringComparer.Ordinal).Select(path => path.Substring(App.Length) + "=" + ModelDownload.Sha256(path)));

            public void Dispose()
            {
                AppUpdate.BusyWait = wait;
                Server.Dispose();
            }
        }

        public static void UpdateCheckReadsTheReleaseListFromTheTestServer()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                var source = $"http://127.0.0.1:{scope.Server.Port}/releases";
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_UPDATE_SOURCE", source);
                Check.Equal(null, AppUpdate.Check(new DownloadCancel()), "the server has the version in use");
                var found = AppUpdate.Newest(ModelDownload.GetJson(source, new DownloadCancel()), new Version(0, 0, 1), source);
                Check.Equal((long)scope.Zip.Length, found.Size, "size");
                // オフライン（つながらない）は DownloadError
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_UPDATE_SOURCE", $"http://127.0.0.1:{FreePort()}/releases");
                Check.Throws<DownloadError>(() => AppUpdate.Check(new DownloadCancel()), "offline");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_UPDATE_SOURCE", "0");
                Check.Equal(null, AppUpdate.Check(new DownloadCancel()), "checks off");
            }
        }

        public static void UpdateReplacesOnlyThePackageFiles()
        {
            using (var scope = new UpdateScope())
            {
                // 設定・辞書・キャッシュ・モデル・追加部品・自動起動は、アプリのフォルダーの外にある
                var kept = new[] { @"home\.config\tinyhonyakurouter\settings.json", @"home\.config\tinyhonyakurouter\dictionaries\Beat Saber 日本語.json",
                                   @"home\.config\tinyhonyakurouter\translation_cache.sqlite3", @"home\.config\tinyhonyakurouter\models\bergamot-en-ja\model.bin",
                                   @"home\.config\tinyhonyakurouter\addons\opus-mt\1\ctranslate2.dll", @"startup\TinyHonyakuRouter.lnk" }
                    .Select(name => Path.Combine(EnvScope.Current.Root, name)).ToList();
                foreach (var path in kept)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, "利用者のもの " + path);
                }
                var times = kept.Select(File.GetLastWriteTimeUtc).ToList();
                scope.Put(BundledJson, "{\"old\": \"直した\"}");
                scope.Pack();
                long last = 0;
                var work = scope.Prepare(progress: (done, total) => { Check.True(done >= last && total == scope.Zip.Length, "progress"); last = done; });
                Check.Equal((long)scope.Zip.Length, last, "progress reached the end");
                Check.Equal("old exe", scope.Read("TinyHonyakuRouter.exe"), "nothing replaced yet");
                Check.Equal("old exe", File.ReadAllText(Path.Combine(work, "TinyHonyakuRouter.exe")), "helper is a copy of the running exe");
                scope.Swap(work);
                AppUpdate.KeepEdited(scope.App, work);
                Check.Equal(ModelDownload.Sha256(typeof(AppUpdate).Assembly.Location), ModelDownload.Sha256(scope.In("TinyHonyakuRouter.exe")), "new exe");
                Check.Equal("new dll|new page|new file",
                    string.Join("|", scope.Read("Microsoft.Web.WebView2.Core.dll"), scope.Read(@"bergamot\host.html"), scope.Read(@"extra\added.txt")), "new files");
                Check.True(!File.Exists(scope.In(@"bergamot\cld2.js")), "file of the old version only: removed");
                Check.Equal("mine", scope.Read("my-notes.txt"), "a file of the user's");
                Check.Equal("{\"new\": \"同梱\"}", scope.Read(BundledJson), "bundled dictionary");
                Check.Equal("{\"old\": \"直した\"}", scope.Read(BundledJson + ".bak"), "the copy the user edited");
                for (var i = 0; i < kept.Count; i++)
                {
                    Check.Equal("利用者のもの " + kept[i], File.ReadAllText(kept[i]), "kept");
                    Check.Equal(times[i], File.GetLastWriteTimeUtc(kept[i]), "not rewritten");
                }
                // 次の起動が作業フォルダーを消す
                File.Delete(Path.Combine(work, "applying"));
                Check.True(AppUpdate.Recover(scope.App, true), "starts");
                WaitUntil(() => !Directory.Exists(scope.In(".update")), "work folder removed");
            }
        }

        static void WaitUntil(Func<bool> condition, string what)
        {
            for (var i = 0; i < 100; i++)
            {
                if (condition()) return;
                Thread.Sleep(50);
            }
            throw new Exception(what);
        }

        public static void UpdateRefusesADamagedOrWrongPackage()
        {
            using (var scope = new UpdateScope())
            {
                var before = scope.State();
                void Refused<T>(string part) where T : Exception
                {
                    var error = Check.Throws<T>(() => scope.Prepare(), part);
                    Check.True(error.Message.Contains(part), $"{part}: {error.Message}");
                    Check.Equal(before, scope.State(), "app unchanged: " + part);
                    Check.True(!Directory.Exists(scope.In(".update")), "nothing left: " + part);
                }
                scope.Pack();
                scope.Digest = "sha256:" + new string('0', 64);
                Refused<UpdateError>("壊れています");
                // 途中で切れた
                scope.Pack();
                scope.Send = stream => { MockServer.Head(stream, 200, "application/zip", null); stream.Write(scope.Zip, 0, scope.Zip.Length / 2); };
                Refused<UpdateError>("壊れています");
                scope.Send = stream => MockServer.Head(stream, 404, "text/plain", 0);
                Refused<DownloadError>("404");
                scope.Send = null;
                // 展開先の外へ出る名前
                foreach (var name in new[] { "../escaped.txt", "..\\escaped.txt", "bergamot/../../escaped.txt", "/escaped.txt", "C:\\escaped.txt", "C:escaped.txt", "LICENSE:stream" })
                {
                    scope.Package[name] = new byte[] { 1 };
                    scope.Pack();
                    Refused<UpdateError>(name);
                    scope.Package.Remove(name);
                }
                Check.True(!File.Exists(Path.Combine(scope.App, "escaped.txt")) && !File.Exists(Path.Combine(EnvScope.Current.Root, "escaped.txt")), "nothing outside");
                // ZIP ではない・要るファイルが無い・リリースと違う版の exe
                scope.Zip = Encoding.ASCII.GetBytes("not a zip");
                scope.Digest = Sha256Digest(scope.Zip);
                Refused<UpdateError>("");
                var manifest = scope.Package["TinyHonyakuRouter.package.json"];
                scope.Package.Remove("TinyHonyakuRouter.package.json");
                scope.Pack();
                Refused<UpdateError>("TinyHonyakuRouter.package.json");
                scope.Package["TinyHonyakuRouter.package.json"] = manifest;
                scope.Package["TinyHonyakuRouter.exe"] = File.ReadAllBytes(typeof(Tests).Assembly.Location);
                scope.Pack();
                Refused<UpdateError>("TinyHonyakuRouter.exe");
            }
        }

        public static void UpdateCancelLeavesNothing()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                var before = scope.State();
                var cancel = new DownloadCancel();
                scope.Send = stream =>
                {
                    MockServer.Head(stream, 200, "application/zip", scope.Zip.Length);
                    stream.Write(scope.Zip, 0, 1000);
                    stream.Flush();
                    for (var i = 0; i < 100 && !cancel.IsSet; i++) Thread.Sleep(50);  // 残りを送らずに待たせる
                };
                new Thread(() => { Thread.Sleep(300); cancel.Cancel(); }) { IsBackground = true }.Start();
                Check.Throws<DownloadCancelled>(() => scope.Prepare(cancel), "cancelled while waiting for the server");
                Check.Equal(before, scope.State(), "app unchanged");
                Check.True(!Directory.Exists(scope.In(".update")), "nothing left");
            }
        }

        public static void UpdateStopsBeforeReplacingWhenAFileIsInUse()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                var before = scope.State();
                var work = scope.Prepare();
                using (new FileStream(scope.In(@"bergamot\host.html"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var error = Check.Throws<UpdateError>(() => scope.Swap(work), "in use");
                    Check.True(error.Message.Contains(@"bergamot\host.html"), error.Message);
                    Check.Equal(before, scope.State(), "nothing replaced");
                }
                var dll = scope.In("Microsoft.Web.WebView2.Core.dll");
                File.SetAttributes(dll, FileAttributes.ReadOnly);
                Check.True(Check.Throws<UpdateError>(() => scope.Swap(work), "read-only").Message.Contains("Core.dll"), "names the file");
                File.SetAttributes(dll, FileAttributes.Normal);
                Check.Equal(before, scope.State(), "nothing replaced");
            }
        }

        public static void UpdateRestoresTheOldVersionWhenReplacingFails()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                var before = scope.State();
                var work = scope.Prepare();
                // 差し替えの最後（exe）で失敗させる：新しい exe をほかのプロセスが開いている
                using (new FileStream(Path.Combine(work, "new", "TinyHonyakuRouter.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    Check.Throws<UpdateError>(() => scope.Swap(work), "exe cannot be moved");
                Check.Equal(before, scope.State(), "every file is the old one");
                Check.True(!Directory.Exists(scope.In("extra")), "added folder removed");
            }
        }

        public static void UpdateRestoresTheOldVersionWhenTheNewOneDoesNotStart()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                var before = scope.State();
                var work = scope.Prepare();
                var added = scope.Swap(work);
                Check.True(before != scope.State(), "replaced");
                AppUpdate.Restore(scope.App, work, added);
                Check.Equal(before, scope.State(), "every file is the old one");
                AppUpdate.Restore(scope.App, work, added);
                Check.Equal(before, scope.State(), "restoring again changes nothing");
            }
        }

        public static void UpdateRestartRequiresTheNewProcessToServeTheApi()
        {
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_UPDATE_SOURCE", "0");
            var exe = typeof(AppUpdate).Assembly.Location;
            var args = AppUpdate.UpdatedArgument + " --startup";
            using (var server = new MockServer((method, path, body, stream) => MockServer.Head(stream, 404, "text/plain", 0)))
            {
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_PORT", server.Port.ToString());
                Check.True(!AppUpdate.Starts(exe, args), "port held by another process");
            }
            var port = FreePort();
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_PORT", port.ToString());
            using (SingleInstance.Acquire(port, show: false))
                Check.True(!AppUpdate.Starts(exe, args), "another instance makes the child exit without starting");

            try { Check.True(AppUpdate.Starts(exe, args), "child starts and confirms the listening API"); }
            finally { SingleInstance.NotifyExisting(SingleInstance.ServerName(port), "quit"); }
        }

        public static void UpdateStoppedHalfwayIsRestoredAtTheNextStart()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                var before = scope.State();
                var work = scope.Prepare();
                scope.Swap(work);
                // 差し替えの途中で PC が落ちた形：exe はまだ元のまま、ほかは新しい
                File.Move(scope.In("TinyHonyakuRouter.exe"), Path.Combine(work, "new", "TinyHonyakuRouter.exe"));
                File.Move(Path.Combine(work, "backup", "TinyHonyakuRouter.exe"), scope.In("TinyHonyakuRouter.exe"));
                using (new FileStream(Path.Combine(work, "applying"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Check.True(!AppUpdate.Recover(scope.App, false), "another process is replacing the files: do not start");
                    Check.True(before != scope.State(), "left to that process");
                    Check.True(AppUpdate.Recover(scope.App, true), "the new version itself starts");
                }
                Check.True(AppUpdate.Recover(scope.App, false), "starts");
                Check.Equal(before, scope.State(), "every file is the old one");
                WaitUntil(() => !Directory.Exists(scope.In(".update")), "work folder removed");
            }
        }

        public static void UpdateRestoreStoppedHalfwayContinuesAtTheNextStart()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                var before = scope.State();
                var work = scope.Prepare();
                var added = scope.Swap(work);
                // 新しい版が起動せず、戻している途中でファイルを使われた：exe は最初に戻っている
                using (new FileStream(scope.In(@"bergamot\host.html"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    Check.True(Check.Throws<Exception>(() => AppUpdate.Restore(scope.App, work, added), "in use") != null, "stopped");
                Check.Equal("old exe", scope.Read("TinyHonyakuRouter.exe"), "the exe first");
                Check.True(before != scope.State(), "halfway");
                Check.True(AppUpdate.Recover(scope.App, false), "starts");
                Check.Equal(before, scope.State(), "every file is the old one");
                WaitUntil(() => !Directory.Exists(scope.In(".update")), "work folder removed");
            }
        }

        public static void UpdateWorksUnderALinkedFolder()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                // %LOCALAPPDATA% などを別のドライブへ移している人：アプリのフォルダーの親がジャンクション
                var link = Path.Combine(EnvScope.Current.Root, "link");
                var target = Path.Combine(EnvScope.Current.Root, "real");
                Directory.CreateDirectory(target);
                Directory.Move(scope.App, Path.Combine(target, "app"));
                using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                    process.WaitForExit();
                try
                {
                    var app = Path.Combine(link, "app");
                    var work = AppUpdate.Prepare(app, scope.Release(), (done, total) => { }, new DownloadCancel());
                    using (var mark = new FileStream(Path.Combine(work, "applying"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                    {
                        AppUpdate.Swap(app, work, mark);
                        Check.True(!AppUpdate.Recover(app, false), "another process is replacing the files: do not start");
                    }
                    Check.True(AppUpdate.Recover(app, false), "starts");
                    Check.Equal("new dll", File.ReadAllText(Path.Combine(app, "Microsoft.Web.WebView2.Core.dll")), "updated");
                    WaitUntil(() => !Directory.Exists(Path.Combine(app, ".update")), "work folder removed");
                }
                finally { Directory.Delete(link); }
            }
        }

        public static void UpdateFinishedButNotMarkedKeepsTheNewVersion()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                scope.Swap(scope.Prepare());  // 印（applying）を消す前に終わった
                var after = scope.State();
                Check.True(AppUpdate.Recover(scope.App, false), "starts");
                Check.Equal(after, scope.State(), "new version kept");
            }
        }

        public static void UpdateIsManualForOtherFolders()
        {
            using (var scope = new UpdateScope())
            {
                scope.Pack();
                Check.Equal(null, AppUpdate.Blocked(scope.App, scope.Release()), "release folder");
                File.Delete(scope.In("TinyHonyakuRouter.package.json"));
                Check.Equal(I18n.Tr("update.err.not_packaged"), AppUpdate.Blocked(scope.App, scope.Release()), "development build");
                scope.Put("TinyHonyakuRouter.package.json", "{}");
                var folder = new DirectoryInfo(scope.App);
                var access = folder.GetAccessControl();
                var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User,
                    System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
                access.AddAccessRule(rule);
                folder.SetAccessControl(access);
                try { Check.Equal(I18n.Tr("update.err.not_writable", ("folder", scope.App)), AppUpdate.Blocked(scope.App, scope.Release()), "no write access"); }
                finally
                {
                    access.RemoveAccessRule(rule);
                    folder.SetAccessControl(access);
                }
                Check.Equal(null, AppUpdate.Blocked(scope.App, scope.Release()), "writable again");
            }
        }

        // ---- 画面

        /// <summary>開いた知らせに順に答える。answers は押すボタンの文字。見た文を返す。</summary>
        static List<string> AnswerBoxes(Action action, Func<bool> finished, params string[] answers)
        {
            var seen = new List<string>();
            var queue = new Queue<string>(answers);
            MessageDialog last = null;
            EventHandler press = (s, e) =>
            {
                var box = Application.OpenForms.OfType<MessageDialog>().FirstOrDefault(form => form.Visible);
                if (box == null || box == last || queue.Count == 0) return;
                last = box;
                Check.Equal(I18n.Tr("update.title"), box.Text, "title");
                seen.Add(Descendants(box).OfType<Label>().First().Text);
                var label = queue.Dequeue();
                Descendants(box).OfType<Button>().First(b => b.Text == label).PerformClick();
            };
            Application.Idle += press;
            try
            {
                action();
                Pump(() => queue.Count == 0 && finished(), 10, "boxes: " + string.Join(" / ", seen));
            }
            finally { Application.Idle -= press; }
            return seen;
        }

        static UpdateRelease FakeRelease(string version) => new UpdateRelease
        {
            Version = Version.Parse(version), Url = ReleaseUrl + "v" + version + "/" + ZipName(version), Size = 3300000, Sha256 = new string('a', 64),
            Page = AppUpdate.Repository + "/releases/tag/v" + version,
        };

        public static void UpdateButtonIsHighlightedOnlyWhenThereIsANewVersion()
        {
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                window.Show();
                var plain = $"v{MainWindow.Version} · 更新";
                Check.Equal(plain, window.UpdateButton.Text, "button");
                var face = window.UpdateButton.BackColor;
                var item = window.TrayMenu.Items[0];
                Check.True(!item.Available, "no tray item");

                // 起動のときの失敗は、表示を変えず、知らせも出さない
                var called = 0;
                MainWindow.FindUpdate = cancel => { called++; throw new DownloadError("offline"); };
                window.CheckForUpdate(null);
                PumpFor(0.4);
                Check.Equal($"1|{plain}|0", $"{called}|{window.UpdateButton.Text}|{Application.OpenForms.OfType<MessageDialog>().Count()}", "quiet failure");

                MainWindow.FindUpdate = cancel => FakeRelease("9.8.7");
                window.CheckForUpdate(null);
                Pump(() => window.UpdateButton.Text == "v9.8.7 に更新", 5, "button of the new version");
                Check.Equal(Theme.Accent.ToArgb(), window.UpdateButton.BackColor.ToArgb(), "accent");
                Check.Equal(Theme.OnColor(Theme.Accent), window.UpdateButton.ForeColor, "readable text");
                Check.True(item.Available && item.Text == "v9.8.7 に更新", "tray item");
                Check.True(window.Tray.Text.EndsWith("v9.8.7 に更新できます") && window.Tray.Text.Length <= 63, "tray tip: " + window.Tray.Text);
                window.Enabled = false;  // モデルのダウンロードの確認が開いて閉じた
                window.Enabled = true;
                Check.Equal(Theme.OnColor(Theme.Accent), window.UpdateButton.ForeColor, "still readable");
                I18n.SetLanguage("en");
                window.Retranslate();
                Check.Equal("Update to v9.8.7", window.UpdateButton.Text, "English");
                I18n.SetLanguage("ja");

                MainWindow.FindUpdate = cancel => null;
                window.CheckForUpdate(null);
                Pump(() => window.UpdateButton.Text == plain, 5, "release withdrawn");
                Check.Equal(face.ToArgb(), window.UpdateButton.BackColor.ToArgb(), "plain again");
                Check.True(!item.Available, "tray item gone");
            }
        }

        public static void UpdateTextColorIsReadableOnAnyAccent()
        {
            Check.Equal(Color.White, Theme.OnColor(Color.FromArgb(0, 90, 158)), "dark blue");
            Check.Equal(Color.Black, Theme.OnColor(Color.FromArgb(255, 185, 0)), "yellow");
            Check.Equal(Color.Black, Theme.OnColor(Color.FromArgb(0, 183, 195)), "teal");
        }

        public static void UpdateManualCheckTellsTheResult()
        {
            using (var scope = new GuiScope())
            {
                var window = Window(scope);
                window.Show();
                var opened = new List<string>();
                MainWindow.OpenUrl = url => { opened.Add(url); return true; };
                MainWindow.FindUpdate = cancel => null;
                var seen = AnswerBoxes(() =>
                {
                    window.UpdateButton.PerformClick();
                    Check.Equal("確認中…", window.UpdateButton.Text, "while checking");
                    Check.True(!window.UpdateButton.Enabled, "not pressed twice");
                }, () => window.UpdateButton.Enabled, "閉じる");
                Check.Equal($"v{MainWindow.Version} は最新バージョンです。", seen.Single(), "latest");
                MainWindow.FindUpdate = cancel => throw new DownloadError("つながりません");
                seen = AnswerBoxes(() => window.UpdateButton.PerformClick(), () => opened.Count > 0, "リリースページを開く");
                Check.True(seen.Single().Contains("つながりません"), "reason");
                Check.Equal(MainWindow.ReleasePage, opened.Single(), "release page");
                // 自動で更新できないフォルダー（配布の一覧が無い）では、手で更新する手順を出す
                opened.Clear();
                Directory.CreateDirectory(MainWindow.UpdateFolder);
                MainWindow.FindUpdate = cancel => FakeRelease("9.8.7");
                seen = AnswerBoxes(() => window.UpdateButton.PerformClick(), () => opened.Count > 0, "リリースページを開く");
                Check.True(seen.Single().Contains("Windows-TinyHonyakuRouter-9.8.7.zip"), "manual steps");
                Check.Equal(AppUpdate.Repository + "/releases/tag/v9.8.7", opened.Single(), "page of that release");
            }
        }

        public static void UpdateDownloadsThenQuitsForTheHelper()
        {
            using (var scope = new GuiScope())
            using (var update = new UpdateScope())
            {
                update.Pack();
                var window = Window(scope);
                window.Show();
                var opened = new List<string>();
                MainWindow.OpenUrl = url => { opened.Add(url); return true; };
                MainWindow.UpdateFolder = update.App;
                MainWindow.FindUpdate = cancel => update.Release();
                var quit = 0;
                window.QuitRequested += () => quit++;
                window.CheckForUpdate(null);
                Pump(() => window.UpdateButton.Text == $"v{AppUpdate.Current} に更新", 5, "found");

                // 変更点を見てから、キャンセル：何も取得しない
                AnswerBoxes(() => window.UpdateButton.PerformClick(), () => true, "変更点を表示", "キャンセル");
                Check.Equal(1, opened.Count, "page opened");
                Check.True(update.Server.Entries.Count == 0 && window.UpdateProgress == null, "nothing downloaded");

                // ダウンロード中のキャンセル
                using (var release = new ManualResetEvent(false))
                {
                    update.Send = stream =>
                    {
                        MockServer.Head(stream, 200, "application/zip", update.Zip.Length);
                        stream.Write(update.Zip, 0, update.Zip.Length / 2);
                        stream.Flush();
                        release.WaitOne(8000);
                    };
                    AnswerBoxes(() => window.UpdateButton.PerformClick(), () => window.UpdateProgress?.Progress.Value > 0, "更新");
                    Check.Equal("キャンセル", window.UpdateProgress.Button.Text, "cancel button");
                    window.UpdateProgress.Button.PerformClick();
                    Pump(() => window.UpdateProgress == null, 5, "progress closed");
                    release.Set();
                }
                Check.True(!Directory.Exists(update.In(".update")), "nothing left");

                // 失敗：理由を出す
                update.Send = stream => MockServer.Head(stream, 503, "text/plain", 0);
                var seen = AnswerBoxes(() => window.UpdateButton.PerformClick(), () => window.UpdateProgress == null, "更新", "閉じる");
                Check.True(seen.Last().Contains("503"), seen.Last());
                update.Send = null;

                // モデルの取得中は始めない
                window.Downloads.Active = true;
                seen = AnswerBoxes(() => window.UpdateButton.PerformClick(), () => true, "更新", "閉じる");
                Check.True(seen.Last().Contains(I18n.Tr("update.err.model_download")), seen.Last());
                window.Downloads.Active = false;

                // 差し替え役を起動できなければ、アプリは終わらない
                MainWindow.LaunchUpdate = (work, version, hidden) => throw new UpdateError("起動できない");
                seen = AnswerBoxes(() => window.UpdateButton.PerformClick(), () => window.UpdateProgress == null, "更新", "閉じる");
                Check.True(seen.Last().Contains("起動できない") && quit == 0, seen.Last());

                // 辞書の編集などを開いている間は終わらせない。待っている間のキャンセルも効く
                Directory.Delete(update.In(".update"), true);  // 上の差し替え役の代わりは、作業フォルダーを消さない
                var started = 0;
                Exception failure = null;  // ShowDialog の中の例外は、外へ出さないと知らせのウィンドウで止まる
                MainWindow.LaunchUpdate = (work, version, hidden) => started++;
                using (var editor = new Form { ShowInTaskbar = false })
                {
                    editor.Shown += (s, e) =>
                    {
                        try
                        {
                            AnswerBoxes(() => window.TrayMenu.Items[0].PerformClick(),
                                () => window.UpdateProgress?.Detail.Text == I18n.Tr("update.waiting"), "更新");
                            PumpFor(0.8);
                            Check.True(started == 0 && quit == 0, "waits");
                            window.UpdateProgress.Button.PerformClick();
                            Pump(() => window.UpdateProgress == null, 5, "cancelled");
                            Check.True(!Directory.Exists(update.In(".update")), "nothing left");
                            AnswerBoxes(() => window.TrayMenu.Items[0].PerformClick(),
                                () => window.UpdateProgress?.Detail.Text == I18n.Tr("update.waiting"), "更新");
                        }
                        catch (Exception error) { failure = error; }
                        editor.Close();
                    };
                    editor.ShowDialog(window);
                }
                if (failure != null) throw new Exception("while a window is open", failure);
                Pump(() => quit == 1, 5, "continues after the window is closed");
                Check.Equal(1, started, "helper");
                Directory.Delete(update.In(".update"), true);
                quit = 0;

                // 成功：隠れているときはトレイから。ウィンドウを出さずに起動し直す
                window.Hide();
                string launched = null;
                MainWindow.LaunchUpdate = (work, version, hidden) =>
                    launched = $"{version}|{hidden}|{File.Exists(Path.Combine(work, "new", "TinyHonyakuRouter.exe"))}";
                AnswerBoxes(() => window.TrayMenu.Items[0].PerformClick(), () => quit == 1, "更新");
                Check.Equal($"{AppUpdate.Current}|True|True", launched, "helper");
            }
        }
    }
}
