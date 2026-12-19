using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Models;

namespace TinyHonyakuRouter.Translation
{
    // Dedicated runtime only. Never infer ownership from a listening port or a process name.
    static class LibreRuntime
    {
        const string PythonUrl = "https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip";
        const string PythonHash = "4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3";
        const string Owner = "TinyHonyakuRouter-LibreTranslate-1";
        public const string AutoKey = "libre_auto_start", StopKey = "libre_auto_stop";
        static string Root => Path.GetFullPath(Path.Combine(AppEnv.SettingsDir, "libretranslate"));
        static string At(string file) => Path.Combine(Root, file);
        static string Python => At(@"rt\python.exe");
        static bool Owned => WindowsUninstall.FileIsSafe(At(".owner")) && File.ReadAllText(At(".owner")) == Owner;
        public static bool Removable => Owned && WindowsUninstall.FileIsSafe(At(".files"));
        public static bool Installed => Removable && WindowsUninstall.FileIsSafe(Python) && WindowsUninstall.FileIsSafe(At("libre.py"));
        public static bool Managed => !LibreTranslation.Configured && Installed;
        public static bool Auto => !Equals(Settings.Load().Get(AutoKey), false);
        public static bool AutoStop => !Equals(Settings.Load().Get(StopKey), false);
        public static string T(string ja, string en) => I18n.Current == "ja" ? ja : en;
        public static string MB(long bytes) => $"{bytes / 1000000.0:N1} MB";
        static volatile bool closing;
        static readonly object Gate = new object();
        public static volatile string Activity;
        public static volatile string Error;

        static string Resource(string name)
        {
            using (var reader = new StreamReader(typeof(LibreRuntime).Assembly.GetManifestResourceStream(name)))
                return reader.ReadToEnd();
        }

        public sealed class Model
        {
            public string Pair, Archive;
            public long Bytes;
            public string Source => Pair.Split('-')[0];
            public string Target => Pair.Split('-')[1];
            public string Folder => At(Path.Combine("models", Pair));
            public bool Present => WindowsUninstall.FileIsSafe(Path.Combine(Folder, ".router"));
        }

        static readonly Model[] catalog = Resource("libre.models").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ')).Select(p => new Model { Pair = p[0], Archive = p[1], Bytes = long.Parse(p[2]) })
            .OrderBy(m => m.Pair == "en-ja" ? 0 : m.Pair == "ja-en" ? 1 : 2).ThenBy(m => m.Pair).ToArray();
        public static IEnumerable<Model> Models => catalog.Where(m => Translator.NormalizeSource(m.Source) == m.Source && m.Source != "zh");
        public static List<string[]> Pairs() => Auto || Running
            ? Models.Where(m => m.Present).Select(m => new[] { m.Source, m.Target }).ToList()
            : new List<string[]>();

        // A second Router can run with another API port but the same settings directory.
        static void Exclusive(Action work)
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Root));
                using (var hash = SHA256.Create())
                using (var mutex = new Mutex(false, @"Global\TinyHonyakuRouter-Libre-" +
                    BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Root.ToUpperInvariant())))))
                {
                    try
                    {
                        if (!mutex.WaitOne(0)) throw new IOException(T("別の処理が進行中です。", "Another operation is in progress."));
                    }
                    catch (AbandonedMutexException) { }
                    try { Error = null; work(); }
                    catch (Exception ex) { Error = ex.Message; throw; }
                    finally { Activity = null; mutex.ReleaseMutex(); }
                }
            }
        }

        static void CheckTree(string directory)
        {
            if (!WindowsUninstall.DirectoryIsSafe(directory)) throw new IOException(directory);
            foreach (var child in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(child);
                if ((attributes & FileAttributes.Directory) != 0) CheckTree(child);
            }
        }

        // Keep user-added files, even inside the private environment.
        static void RemoveInventory(string folder, string manifest)
        {
            var list = Path.Combine(folder, manifest);
            if (!WindowsUninstall.FileIsSafe(list)) return;
            foreach (var relative in File.ReadAllLines(list))
            {
                var file = Path.GetFullPath(Path.Combine(folder, relative));
                if (!file.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) || relative.Contains(":"))
                    throw new IOException(relative);
                if (file != At(".owner") && File.Exists(file)) File.Delete(file);
            }
            File.Delete(list);
            if (folder == Root) File.Delete(At(".owner"));
            foreach (var dir in Directory.GetDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                WindowsUninstall.RemoveEmptyDirectory(dir);
            WindowsUninstall.RemoveEmptyDirectory(folder);
        }

        public static void Install() => Exclusive(() =>
        {
            if (Installed) return;
            if (!WindowsUninstall.DirectoryIsSafe(Path.GetDirectoryName(Root))) throw new IOException(Root);
            if (Directory.Exists(Root)) throw new IOException(Removable
                ? T("先にアンインストールしてください。", "Uninstall first.")
                : T("管理対象外のフォルダーです。", "Unmanaged folder: ") + Root);
            var stage = Path.Combine(Path.GetDirectoryName(Root), "lt-" + Guid.NewGuid().ToString("N"));
            string Temp(string file) => Path.Combine(stage, file);
            Directory.CreateDirectory(stage);
            try
            {
                Activity = T("ダウンロード中", "Downloading") + " · Python 3.12.10 (11.1 MB)";
                File.WriteAllText(Temp(".owner"), Owner);
                var zip = Temp("runtime.zip");
                using (var client = new WebClient()) client.DownloadFile(PythonUrl, zip);
                using (var sha = SHA256.Create())
                using (var input = File.OpenRead(zip))
                    if (BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "") != PythonHash)
                        throw new IOException("Python SHA-256 mismatch");
                ZipFile.ExtractToDirectory(zip, Temp("rt"));
                File.Delete(zip);
                File.AppendAllText(Temp(@"rt\python312._pth"), "\n..\\packages\n", Encoding.ASCII);
                foreach (var file in new[] { "libre.py", "libre.lock" })
                    File.WriteAllText(Temp(file), Resource(file), new UTF8Encoding(false));
                Activity = T("依存ライブラリをダウンロード中", "Downloading dependencies");
                Run("install", stage);
                if (!File.Exists(Temp(".files"))) throw new IOException("Incomplete LibreTranslate installation");
                Publish(stage);
            }
            finally
            {
                if (Directory.Exists(stage)) { CheckTree(stage); AppUpdate.Retry(() => Directory.Delete(stage, true)); }
            }
        });

        // Windows can refuse a directory rename after running Python from it.
        // In that case commit individual files without replacing existing files.
        // The inventory is the commit marker, so readers never see a partial install.
        static void Publish(string stage)
        {
            try { Directory.Move(stage, Root); return; }
            catch (Exception e) when (e is UnauthorizedAccessException || e is IOException)
            {
                if (Directory.Exists(Root)) throw;
            }
            Activity = T("導入中", "Installing");
            CheckTree(stage);
            var transferred = new List<string>();
            var created = new List<string>();
            try
            {
                var directories = Directory.GetDirectories(stage, "*", SearchOption.AllDirectories);
                foreach (var directory in new[] { stage }.Concat(directories.OrderBy(d => d.Length)))
                {
                    var target = Root + directory.Substring(stage.Length);
                    if (Directory.Exists(target)) throw new IOException(target);
                    AppUpdate.Retry(() => Directory.CreateDirectory(target));
                    created.Add(target);
                }
                var inventory = Path.Combine(stage, ".files");
                foreach (var file in Directory.GetFiles(stage, "*", SearchOption.AllDirectories).OrderBy(f => f == inventory))
                {
                    var target = Root + file.Substring(stage.Length);
                    AppUpdate.Retry(() => File.Move(file, target));
                    transferred.Add(target);
                }
            }
            catch
            {
                foreach (var file in transferred) File.Delete(file);
                foreach (var dir in created.AsEnumerable().Reverse()) WindowsUninstall.RemoveEmptyDirectory(dir);
                throw;
            }
        }

        internal static void Acquire(string from, string to, Action<long, long?> progress, DownloadCancel cancel)
        {
            if (LibreTranslation.Pairs().Any(p => p[0] == from && p[1] == to)) return;
            if (!Managed) throw new DownloadError("External LibreTranslate manages its own models. Choose another engine.");
            Exclusive(() =>
            {
                var model = Models.Single(m => m.Source == from && m.Target == to);
                cancel.Check();
                var restart = Running;
                if (restart && !model.Present) StopCore();
                try
                {
                    if (!model.Present) ChangeCore(model, false, progress, cancel);
                    cancel.Check();
                    if (!Auto && !restart) StartCore(false);
                }
                finally { if (restart && !Running) StartCore(false); }
            });
        }

        public static void Change(Model model, bool remove) => Exclusive(() => ChangeCore(model, remove));

        static void ChangeCore(Model model, bool remove, Action<long, long?> progress = null, DownloadCancel cancel = null)
        {
            if (!Installed || !catalog.Contains(model) || Running)
                throw new InvalidOperationException(T("先に停止してください。", "Stop LibreTranslate first."));
            if (remove && model.Present)
            {
                Activity = T("削除中", "Removing");
                CheckTree(model.Folder);
                RemoveInventory(model.Folder, ".router");
            }
            else if (!remove && !model.Present)
            {
                if (!WindowsUninstall.DirectoryIsSafe(At("models")) || Directory.Exists(model.Folder))
                    throw new IOException(model.Folder);
                Activity = T("ダウンロード中", "Downloading") + " · " + model.Pair;
                Run($"model {model.Pair} {model.Archive} {model.Bytes}", Root, progress, cancel);
            }
        }

        public static void Uninstall()
        {
            if (!Removable) return;
            Exclusive(() =>
            {
                if (!Removable) return;
                StopCore();
                Activity = T("アンインストール中", "Uninstalling");
                CheckTree(Root);
                foreach (var model in catalog.Where(m => m.Present)) RemoveInventory(model.Folder, ".router");
                // Keep the retired Argos model removable through its existing ownership inventory.
                RemoveInventory(At(Path.Combine("models", "ru-en")), ".router");
                foreach (var name in new[] { "keep", "parent", "startup.log", "server" }) File.Delete(At(name));
                RemoveInventory(Root, ".files");
            });
        }

        static Process Launch(string arguments, bool capture, string folder, bool embedded = false)
        {
            var python = Path.Combine(folder, @"rt\python.exe");
            if (!WindowsUninstall.FileIsSafe(python) || !WindowsUninstall.FileIsSafe(Path.Combine(folder, "libre.py")))
                throw new IOException(python);
            var parts = arguments.Split(new[] { ' ' }, 2);
            using (var parent = Process.GetCurrentProcess())
            {
                var script = embedded ? "-" : "libre.py";
                var info = new ProcessStartInfo(python, $"-IBu -X utf8 {script} {parts[0]} {parent.Id} " + parts.ElementAtOrDefault(1))
                {
                    WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = embedded, RedirectStandardOutput = capture, RedirectStandardError = capture
                };
                if (capture) info.StandardErrorEncoding = Encoding.UTF8;
                var process = capture ? Process.Start(info) : StartDetached(info);
                Log.Write($"LibreTranslate {parts[0]} {process.Id} {process.StartTime:O} {python}");
                return process;
            }
        }

        // Process.Start on .NET Framework inherits handles. A kept server must not
        // retain the Router listener after the Router exits.
        [StructLayout(LayoutKind.Sequential)]
        struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
            public short Show, ReservedSize;
            public IntPtr ReservedData, Input, Output, Error;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo
        {
            public IntPtr Process, Thread;
            public int Id, ThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string app, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity,
            bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfo start, out ProcessInfo result);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        static Process StartDetached(ProcessStartInfo info)
        {
            var start = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
            var command = new StringBuilder("\"" + info.FileName + "\" " + info.Arguments);
            const uint NoWindow = 0x08000000;
            if (!CreateProcess(info.FileName, command, IntPtr.Zero, IntPtr.Zero, false, NoWindow,
                IntPtr.Zero, info.WorkingDirectory, ref start, out var result))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try { return Process.GetProcessById(result.Id); }
            finally { CloseHandle(result.Thread); CloseHandle(result.Process); }
        }

        static void Run(string arguments, string folder, Action<long, long?> progress = null, DownloadCancel cancel = null)
        {
            // Run the packaged helper even on installations with an older libre.py.
            // The temporary file exists only while this download is approved.
            var ticket = "download-" + Guid.NewGuid().ToString("N");
            using (var permit = cancel == null ? null : new FileStream(At(ticket), FileMode.CreateNew,
                FileAccess.Write, FileShare.Read | FileShare.Delete, 1, FileOptions.DeleteOnClose))
            using (var p = Launch(cancel == null ? arguments : arguments + " " + ticket, true, folder, cancel != null))
            {
                var errors = p.StandardError.ReadToEndAsync();
                if (cancel != null)
                {
                    cancel.Add(permit.Dispose);
                    using (var input = p.StandardInput.BaseStream)
                    {
                        var script = Encoding.UTF8.GetBytes(Resource("libre.py"));
                        input.Write(script, 0, script.Length);
                    }
                }
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    var fields = line.Split(' ');
                    if (fields[0] == "download")
                    {
                        progress?.Invoke(long.Parse(fields[1]), long.Parse(fields[2]));
                        Activity = T("ダウンロード中", "Downloading") + $" · {MB(long.Parse(fields[1]))} / {MB(long.Parse(fields[2]))}";
                    }
                    else if (fields[0] == "install")
                        Activity = T("ダウンロード・導入中", "Downloading and installing") + $" · {fields[1]} / {fields[2]} · {fields[3]}";
                    else if (fields[0] == "extract")
                    {
                        progress?.Invoke(0, null);
                        Activity = T("モデルを導入中", "Installing model");
                    }
                }
                p.WaitForExit();
                if (p.ExitCode != 0)
                {
                    var message = errors.Result.Trim().Split('\n').Last();
                    throw new IOException(message.Length > 0 ? message : "LibreTranslate: " + p.ExitCode);
                }
            }
        }

        static Process Server(out string token)
        {
            token = null;
            if (!Owned || !WindowsUninstall.FileIsSafe(At("server"))) return null;
            Process p = null;
            try
            {
                var fields = File.ReadAllText(At("server")).Split(' ');
                if (fields.Length != 3 || !Guid.TryParseExact(fields[2], "N", out _) ||
                    !int.TryParse(fields[0], out int id) || !long.TryParse(fields[1], out long ticks)) return null;
                token = fields[2];
                p = Process.GetProcessById(id);
                if (!p.HasExited && p.StartTime.ToUniversalTime().Ticks == ticks &&
                    string.Equals(p.MainModule.FileName, Python, StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) { }
            p?.Dispose();
            return null;
        }

        public static bool Running { get { using (var p = Server(out _)) return p != null; } }
        static int Port(string token)
        {
            var file = At(token + ".ready");
            return File.Exists(file) && int.TryParse(File.ReadAllText(file), out var port) && port > 0 && port <= 65535 ? port : 0;
        }

        static void SetKeep()
        {
            if (AutoStop)
            {
                using (var parent = Process.GetCurrentProcess()) File.WriteAllText(At("parent"), parent.Id.ToString());
                File.Delete(At("keep"));
            }
            else File.WriteAllText(At("keep"), Owner);
        }

        public static void Configure(string key, bool enabled) => Exclusive(() =>
        {
            Settings.UpdateExisting(new Util.JsonObject { [key] = enabled });
            if (Installed && key == StopKey) SetKeep();
        });

        public static void Start() => Exclusive(() => StartCore(false));
        public static (int Port, string Auth) Endpoint(bool useCache = true)
        {
            (int, string) result = default;
            Exclusive(() => result = StartCore(true, useCache));
            return result;
        }

        static (int, string) StartCore(bool translation, bool useCache = true)
        {
            if (closing || !Installed || LibreTranslation.Configured || !Models.Any(m => m.Present))
                throw new InvalidOperationException(T("接続設定とモデルを確認してください。", "Check the URL and models."));
            string token;
            using (var existing = Server(out token))
            {
                if (existing != null)
                {
                    var port = Port(token);
                    if (port == 0) throw new InvalidOperationException("LibreTranslate is starting");
                    // A kept server may still be running the previous helper.
                    if (!useCache && File.ReadAllText(At("libre.py")) != Resource("libre.py"))
                        throw new InvalidOperationException(T(
                            "モデル比較の前に LibreTranslate を再起動してください。",
                            "Stop and restart LibreTranslate before comparing models."));
                    return (port, "Bearer " + token);
                }
            }
            if (translation && !Auto) throw new InvalidOperationException("Start LibreTranslate first");
            if (token != null) RequestStop(null, token);
            Activity = T("起動中", "Starting");
            SetKeep();
            token = Guid.NewGuid().ToString("N");
            // Existing installations also run the helper packaged with this build.
            var helper = At("libre.py");
            if (!WindowsUninstall.FileIsSafe(helper)) throw new IOException(helper);
            var source = Resource("libre.py");
            if (File.ReadAllText(helper) != source)
            {
                var temp = At(token + ".tmp");
                try
                {
                    File.WriteAllText(temp, source);
                    File.Replace(temp, helper, null);
                }
                finally { File.Delete(temp); }
            }
            using (var p = Launch("serve " + token, false, Root))
            {
                try
                {
                    File.WriteAllText(At("server"), $"{p.Id} {p.StartTime.ToUniversalTime().Ticks} {token}");
                    for (int i = 0; i < 900 && !p.WaitForExit(100); i++)
                    {
                        int port = Port(token);
                        if (port > 0) return (port, "Bearer " + token);
                        if (closing) break;
                    }
                    throw new InvalidOperationException(File.Exists(At("startup.log"))
                        ? File.ReadAllText(At("startup.log")).Trim().Split('\n').Last() : "LibreTranslate startup failed");
                }
                catch { RequestStop(p, token); throw; }
            }
        }

        static void RequestStop(Process p, string token)
        {
            if (p != null && !p.HasExited)
            {
                File.WriteAllText(At(token + ".stop"), "");
                if (!p.WaitForExit(50000)) throw new IOException("LibreTranslate stop timed out");
            }
            File.Delete(At(token + ".ready"));
            File.Delete(At(token + ".stop"));
            File.Delete(At("server"));
        }

        static void StopCore()
        {
            Activity = T("停止処理中", "Stopping");
            using (var p = Server(out var token))
                if (token != null) RequestStop(p, token);
        }

        public static void Stop() => Exclusive(StopCore);
        public static void Shutdown()
        {
            closing = true;
            try { if (Owned && AutoStop) Stop(); }
            catch (Exception error) { Log.Write("LibreTranslate stop: " + error.Message); }
        }
    }
}
