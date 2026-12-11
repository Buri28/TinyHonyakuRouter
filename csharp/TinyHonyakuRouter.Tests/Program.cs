// C# 版の試験。入出力の表（tests/fixtures/shared）と、Python 版（削除済み）が出した値を保存した python_reference.json とを照合する。
// 一時フォルダだけを使い、利用者の設定・キャッシュ・動いている TinyHonyakuRouter には触れない。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    static class Program
    {
        static int passed, failed;
        static readonly List<string> failures = new List<string>();
        public static readonly string Repo = FindRepo();
        public static readonly string Shared = Path.Combine(Repo, "tests", "fixtures", "shared");

        static string FindRepo()
        {
            var dir = AppDomain.CurrentDomain.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "csharp", "TinyHonyakuRouter", "TinyHonyakuRouter.csproj"))) dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("repository not found");
        }

        [STAThread]
        static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            // 画面の試験は常に手前のウィンドウ・トレイのアイコンを出すので、利用者の画面ではなく見えないデスクトップで動かす
            // （そのデスクトップの上で自分をもう一度起動し、終わるまで待つ。フォーカスを奪わない）。
            // --run <コマンド>：そのコマンド（子のプロセスも）を見えないデスクトップで動かす（csharp\test.bat の契約の試験。C# の exe の画面を出さない）
            if (args.Length > 1 && args[0] == "--run")
            {
                var line = Environment.CommandLine;
                return HiddenDesktop.RunSelf(line.Substring(line.IndexOf("--run", StringComparison.Ordinal) + 5).TrimStart());
            }
            if (HiddenDesktop.Name() == "Default" && Environment.GetEnvironmentVariable("TINYHONYAKUROUTER_TEST_VISIBLE") != "1")
                return HiddenDesktop.RunSelf(Environment.CommandLine);
            Console.WriteLine("desktop: " + HiddenDesktop.Name());
            if (args.Length == 3 && args[0] == "--scenes") return Scenes.Run(args[1], args[2]);  // 画面確認の起動役
            var filter = args.FirstOrDefault();
            var tests = typeof(Tests).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => filter == null || m.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
            foreach (var test in tests)
            {
                using (var env = new EnvScope())
                {
                    try
                    {
                        test.Invoke(null, null);
                        passed++;
                        Console.WriteLine("ok    " + test.Name);
                    }
                    catch (TargetInvocationException error)
                    {
                        failed++;
                        failures.Add(test.Name + ": " + error.InnerException);
                        Console.WriteLine("FAIL  " + test.Name + ": " + error.InnerException?.Message);
                    }
                }
            }
            Console.WriteLine($"\n{passed} passed, {failed} failed");
            foreach (var failure in failures) Console.WriteLine("\n" + failure);
            return failed == 0 ? 0 : 1;
        }
    }

    static class HiddenDesktop
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr attributes);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetThreadDesktop(int threadId);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern int GetCurrentThreadId();

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder info, int length, out int needed);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        struct StartupInfo
        {
            public int Size;
            public string Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XCount, YCount, FillAttribute, Flags;
            public short ShowWindow, Reserved2;
            public IntPtr Reserved3, StdInput, StdOutput, StdError;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct ProcessInformation { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
                                         bool inheritHandles, int flags, IntPtr environment, string directory, ref StartupInfo info, out ProcessInformation process);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern IntPtr GetStdHandle(int which);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern int WaitForSingleObject(IntPtr handle, int milliseconds);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool GetExitCodeProcess(IntPtr process, out int code);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool CloseDesktop(IntPtr desktop);

        public static string Name()
        {
            var name = new StringBuilder(256);
            GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, name.Capacity * 2, out _);
            return name.ToString();
        }

        /// <summary>見えないデスクトップを作り、その上で同じコマンドラインを動かす。出力は同じ書き先（標準出力・標準エラー）。</summary>
        public static int RunSelf(string commandLine)
        {
            var name = "thr-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);  // GENERIC_ALL
            if (desktop == IntPtr.Zero) throw new InvalidOperationException("CreateDesktop failed: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            try
            {
                var info = new StartupInfo
                {
                    Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(StartupInfo)), Desktop = name,
                    Flags = 0x100,  // STARTF_USESTDHANDLES
                    StdInput = GetStdHandle(-10), StdOutput = GetStdHandle(-11), StdError = GetStdHandle(-12),
                };
                if (!CreateProcess(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, true, 0, IntPtr.Zero, null, ref info, out var process))
                    throw new InvalidOperationException("CreateProcess failed: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                CloseHandle(process.Thread);
                WaitForSingleObject(process.Process, -1);
                GetExitCodeProcess(process.Process, out var code);
                CloseHandle(process.Process);
                return code;
            }
            finally { CloseDesktop(desktop); }
        }
    }

    /// <summary>試験の間だけ環境変数を変え、TINYHONYAKUROUTER_* を外す。終わったら元に戻す。</summary>
    sealed class EnvScope : IDisposable
    {
        readonly Dictionary<string, string> saved = new Dictionary<string, string>();
        public readonly string Root;

        public EnvScope()
        {
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                var key = (string)entry.Key;
                if (key.StartsWith("TINYHONYAKUROUTER_", StringComparison.OrdinalIgnoreCase) || key == "USERPROFILE")
                    saved[key] = (string)entry.Value;
            }
            foreach (var key in saved.Keys.Where(k => k != "USERPROFILE")) Environment.SetEnvironmentVariable(key, null);
            Root = Path.Combine(Path.GetTempPath(), "thr-cs-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Path.Combine(Root, "home"));
            Current = this;
            // 既定では一時フォルダの中だけを見る（利用者のホーム・設定は使わない）
            Environment.SetEnvironmentVariable("USERPROFILE", Path.Combine(Root, "home"));
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_DATA_DIR", Path.Combine(Root, "data"));
        }

        public static EnvScope Current { get; private set; }

        public void Dispose()
        {
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                var key = (string)entry.Key;
                if (key.StartsWith("TINYHONYAKUROUTER_", StringComparison.OrdinalIgnoreCase))
                    Environment.SetEnvironmentVariable(key, null);
            }
            Environment.SetEnvironmentVariable("USERPROFILE", null);
            foreach (var pair in saved) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            for (var i = 0; i < 5; i++)
            {
                try { if (Directory.Exists(Root)) Directory.Delete(Root, true); break; }
                catch (IOException) { Thread.Sleep(200); }
                catch (UnauthorizedAccessException) { ClearReadOnly(Root); Thread.Sleep(100); }
            }
        }

        static void ClearReadOnly(string folder)
        {
            foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    static class Check
    {
        public static void Equal(object expected, object actual, string what = null)
        {
            if (!Equals(expected, actual))
                throw new Exception($"{what}: expected {Show(expected)}, got {Show(actual)}");
        }

        public static void True(bool condition, string what)
        {
            if (!condition) throw new Exception(what);
        }

        public static string Show(object value) => value == null ? "null" : value is string s ? Py.Repr(s) : value.ToString();

        public static T Throws<T>(Action action, string what) where T : Exception
        {
            try { action(); }
            catch (T error) { return error; }
            throw new Exception(what + ": no " + typeof(T).Name);
        }
    }

    static class Helpers
    {
        public static JsonObject Table(string name) =>
            (JsonObject)Json.Parse(File.ReadAllText(Path.Combine(Program.Shared, name), Encoding.UTF8));

        public static List<object> List(object value) => (List<object>)value;
    }
}
