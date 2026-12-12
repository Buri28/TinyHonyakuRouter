using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Core
{
    /// <summary>ZIP で配布したファイルと、このインストールを指す自動起動リンクを取り除く。</summary>
    public static class WindowsUninstall
    {
        internal const string PackageManifest = "TinyHonyakuRouter.package.json";

        // 開発ビルドと、配布一覧が作られる前の ZIP で使う実行用ファイル。
        static readonly string[] LegacyFiles =
        {
            "TinyHonyakuRouter.exe.config", "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll",
            "WebView2Loader.dll",
            @"bergamot\host.html", @"bergamot\host.js", @"bergamot\translator-worker.js",
            @"bergamot\bergamot-translator-worker.js", @"bergamot\bergamot-translator-worker.wasm",
            @"bergamot\package.json", @"bergamot\cld2.js", @"bergamot\cld2.wasm",
        };

        // exe をメモリーに読み込むので、通常の終了後は exe 自体も削除できる。
        // パスなどは環境変数で渡し、PowerShell のコードとして展開しない。
        const string Worker = @"
$ErrorActionPreference = 'Stop'
try {
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($env:THR_UNINSTALL_EXE))
    $assembly.GetType('TinyHonyakuRouter.Core.WindowsUninstall', $true).GetMethod('RemoveAfterExit').Invoke(
        $null, @($env:THR_UNINSTALL_EXE, $env:THR_UNINSTALL_PID, $env:THR_UNINSTALL_STARTED, $env:THR_UNINSTALL_MODELS,
                 $env:THR_UNINSTALL_LANGUAGE, $env:THR_UNINSTALL_CWD))
} catch {
    Add-Type -AssemblyName System.Windows.Forms
    [Windows.Forms.MessageBox]::Show(($env:THR_UNINSTALL_ERROR + [Environment]::NewLine + $_.Exception.GetBaseException().Message),
        $env:THR_UNINSTALL_TITLE, 'OK', 'Error') | Out-Null
    exit 1
}";

        internal static void Start(string exe, bool removeModels)
        {
            if (!FileIsSafe(exe)) throw new IOException(exe);
            var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var start = new ProcessStartInfo(powershell,
                "-NoProfile -NonInteractive -STA -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(Worker)))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Environment.SystemDirectory,
            };
            using (var app = Process.GetCurrentProcess())
            {
                start.EnvironmentVariables["THR_UNINSTALL_EXE"] = exe;
                start.EnvironmentVariables["THR_UNINSTALL_PID"] = app.Id.ToString();
                start.EnvironmentVariables["THR_UNINSTALL_STARTED"] = app.StartTime.ToUniversalTime().Ticks.ToString();
            }
            start.EnvironmentVariables["THR_UNINSTALL_MODELS"] = removeModels ? "1" : "0";
            start.EnvironmentVariables["THR_UNINSTALL_LANGUAGE"] = I18n.Current;
            start.EnvironmentVariables["THR_UNINSTALL_CWD"] = Directory.GetCurrentDirectory();
            start.EnvironmentVariables["THR_UNINSTALL_TITLE"] = I18n.Tr("tray.uninstall");
            start.EnvironmentVariables["THR_UNINSTALL_ERROR"] = I18n.Tr("uninstall.failed", ("error", "")).TrimEnd();
            using (Process.Start(start) ?? throw new IOException(powershell)) { }
        }

        /// <summary>PowerShell から呼び出す。アプリの後片付けが済むまでファイルに触れない。</summary>
        public static void RemoveAfterExit(string exe, string pid, string started, string models, string language, string workingDirectory)
        {
            I18n.SetLanguage(language);
            WaitForExit(int.Parse(pid), long.Parse(started));
            var folder = Path.GetDirectoryName(exe);
            // 相対パスの環境変数は本体と同じ場所から解決する。展開先を消すときは作業フォルダーを保持しない。
            Directory.SetCurrentDirectory(workingDirectory);
            try
            {
                using (var worker = Process.GetCurrentProcess())
                    Log.Write($"uninstall worker started {worker.StartTime:O}: {worker.MainModule.FileName}");
                if (models == "1") ModelStorage.RemoveLocalModelData();
                var link = WindowsStartup.Read();
                if (link.HasValue && ModelStorage.SamePath(exe, link.Value.Target) &&
                    string.Equals(link.Value.Arguments, WindowsStartup.StartupArgument, StringComparison.OrdinalIgnoreCase))
                    WindowsStartup.Unregister();
            }
            finally { Directory.SetCurrentDirectory(Environment.SystemDirectory); }

            AppUpdate.RemoveAllWork(folder);
            RemovePackageFiles(folder);
            if (FileIsSafe(exe)) File.Delete(exe);
            if (Path.GetDirectoryName(folder) != null) RemoveEmptyDirectory(folder);
        }

        static void RemovePackageFiles(string folder)
        {
            var manifest = Path.Combine(folder, PackageManifest);
            if (FileIsSafe(manifest))
            {
                var files = Json.Parse(File.ReadAllText(manifest)) as JsonObject ?? throw new IOException(manifest);
                foreach (var file in files)
                {
                    if (!IsPackagePath(file.Key) || !(file.Value is string hash)) continue;
                    var path = Path.Combine(folder, file.Key);
                    if (FileIsSafe(path) && ModelDownload.Sha256(path) == hash) File.Delete(path);
                }
                File.Delete(manifest);
            }
            else
                foreach (var name in LegacyFiles)
                {
                    var path = Path.Combine(folder, name);
                    if (FileIsSafe(path)) File.Delete(path);
                }
            foreach (var name in new[] { "bergamot", "dictionaries", "licenses" })
                RemoveEmptyDirectory(Path.Combine(folder, name));
        }

        internal static bool IsPackagePath(string path)
        {
            if (Array.IndexOf(LegacyFiles, path) >= 0 || path == "LICENSE" || path == "DESIGN.md" || path == "THIRD_PARTY_NOTICES.md")
                return true;
            if (path == @"dictionaries\Beat Saber 日本語.json" || path == @"dictionaries\Beat Saber 日本語.overwrite.txt")
                return true;
            var parts = path.Split('\\');
            return parts.Length == 2 && parts[0] == "licenses" &&
                parts[1].IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                (parts[1].EndsWith(".txt", StringComparison.Ordinal));
        }

        internal static void WaitForExit(int pid, long started)
        {
            Process app;
            try { app = Process.GetProcessById(pid); }
            catch (ArgumentException) { return; }
            using (app)
            {
                if (app.HasExited || app.StartTime.ToUniversalTime().Ticks != started) return;
                if (!app.WaitForExit(30000)) throw new IOException(I18n.Tr("uninstall.wait_failed"));
            }
        }

        // 子だけでなく親も調べる。ジャンクションやシンボリックリンクを経由する削除は行わない。
        internal static bool DirectoryIsSafe(string path) => Directory.Exists(path) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
            (Path.GetDirectoryName(path) is string parent ? DirectoryIsSafe(parent) : true);

        internal static bool FileIsSafe(string path) => File.Exists(path) &&
            (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
            DirectoryIsSafe(Path.GetDirectoryName(path));

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security, FileMode mode,
                                                uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, int capacity, uint flags);

        internal static string RealDirectory(string path)
        {
            path = Path.GetFullPath(path);
            if (!Directory.Exists(path)) return path;
            using (var file = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
                                         FileMode.Open, 0x02000000, IntPtr.Zero))
            {
                var buffer = new StringBuilder(32768);
                var size = file.IsInvalid ? 0 : GetFinalPathNameByHandle(file, buffer, buffer.Capacity, 0);
                if (size == 0 || size >= buffer.Capacity) throw new IOException(path);
                var full = buffer.ToString();
                if (full.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + full.Substring(8);
                return full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full.Substring(4) : full;
            }
        }

        internal static void RemoveEmptyDirectory(string path)
        {
            if (DirectoryIsSafe(path) && Directory.GetFileSystemEntries(path).Length == 0)
                Directory.Delete(path);
        }
    }
}
