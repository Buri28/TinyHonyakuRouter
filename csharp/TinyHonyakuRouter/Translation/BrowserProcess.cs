using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using TinyHonyakuRouter.Models;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Translation
{
    /// <summary>専用プロファイルで起動したブラウザー（Chrome・Edge）。ジョブオブジェクトに入れて起動するので、
    /// 子プロセスも含めてこのアプリが止めるか、アプリが落ちたときに Windows が必ず終了させる。
    /// 利用者がふだん使うブラウザーは別のプロファイル（別のプロセス）なので、ここで止めることはない。</summary>
    sealed class BrowserProcess : IDisposable
    {
        IntPtr job;
        public readonly int Id;
        public readonly DateTime StartTime;
        public readonly string Executable;
        public readonly BrowserTranslation Browser;
        public bool ModelManager { get; private set; }
        BrowserPipe pipe;

        // Windows の CRT が継承する fd 3, 4。ブラウザーとの通信は匿名パイプ内に限定する。
        sealed class BrowserPipe : IDisposable
        {
            readonly AnonymousPipeServerStream send = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            readonly AnonymousPipeServerStream receive = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            int sequence;
            Task<bool> pending;

            public void Configure(ref StartupInfo start)
            {
                start.cbReserved2 = (short)(9 + 5 * IntPtr.Size);
                var ptr = start.lpReserved2 = Marshal.AllocHGlobal(start.cbReserved2);
                Marshal.WriteInt32(ptr, 5);
                for (int i = 0; i < 5; i++)
                {
                    Marshal.WriteByte(ptr, 4 + i, (byte)(i < 3 ? 0 : 9));
                    Marshal.WriteIntPtr(ptr, 9 + i * IntPtr.Size, i < 3 ? new IntPtr(-1) :
                        (i == 3 ? send : receive).ClientSafePipeHandle.DangerousGetHandle());
                }
            }

            public void Connected()
            {
                send.DisposeLocalCopyOfClientHandle();
                receive.DisposeLocalCopyOfClientHandle();
            }

            public bool Open(string url)
            {
                // タイムアウト後、前の読み取りが終わるまで同じパイプを二重に読まない。
                if (pending != null && !pending.IsCompleted) return false;
                var id = ++sequence;
                var command = Encoding.UTF8.GetBytes($@"{{""id"":{id},""method"":""Target.createTarget"",""params"":{{""url"":""{url}"",""newWindow"":true}}}}" + "\0");
                pending = Task.Run(() =>
                {
                    try
                    {
                        send.Write(command, 0, command.Length);
                        var response = new StringBuilder();
                        for (int n = 0; n < 65536; n++)
                        {
                            int c = receive.ReadByte();
                            if (c < 0) return false;
                            if (c != 0) { response.Append((char)c); continue; }
                            if (Json.Parse(response.ToString()) is JsonObject message && message.Get("id")?.ToString() == id.ToString())
                                return message.Get("result") is JsonObject result && result.Get("targetId") is string;
                            response.Clear();
                        }
                    }
                    catch (Exception e) { Log.Write("Browser window: " + e.GetType().Name); }
                    return false;
                });
                return pending.Wait(8000) && pending.Result;
            }

            JsonObject Call(string method, JsonObject args, string session = null)
            {
                var id = ++sequence;
                var request = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = args };
                if (session != null) request["sessionId"] = session;
                var bytes = Encoding.UTF8.GetBytes(Json.Serialize(request, true) + "\0");
                send.Write(bytes, 0, bytes.Length);
                using (var buffer = new MemoryStream())
                {
                    for (int i = 0; i < 1048576; i++)
                    {
                        int c = receive.ReadByte();
                        if (c < 0) break;
                        if (c != 0) { buffer.WriteByte((byte)c); continue; }
                        var message = (JsonObject)Json.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
                        buffer.SetLength(0);
                        if (message.Get("id")?.ToString() != id.ToString()) continue;
                        if (message.Get("result") is JsonObject result) return result;
                        break;
                    }
                }
                throw new DownloadError("Browser control failed. Choose another engine.");
            }

            public void Acquire(string url, string source, string target, string token)
            {
                var pages = (List<object>)Call("Target.getTargets", new JsonObject())["targetInfos"];
                var page = pages.OfType<JsonObject>().FirstOrDefault(p => Equals(p.Get("type"), "page") &&
                    Equals(p.Get("url"), url + "#background"));
                if (page == null) throw new DownloadError("Background page unavailable. Choose another engine.");
                var session = (string)Call("Target.attachToTarget", new JsonObject {
                    ["targetId"] = page["targetId"], ["flatten"] = true })["sessionId"];
                try
                {
                    var reply = Call("Runtime.evaluate", new JsonObject {
                        ["expression"] = $"acquireModel({Json.Serialize(source, true)},{Json.Serialize(target, true)},{Json.Serialize(token, true)})",
                        ["userGesture"] = true
                    }, session);
                    if (reply.ContainsKey("exceptionDetails")) throw new DownloadError("Browser rejected setup. Choose another engine.");
                }
                finally { Call("Target.detachFromTarget", new JsonObject { ["sessionId"] = session }); }
            }

            public void CloseBrowser()
            {
                try
                {
                    var command = Encoding.UTF8.GetBytes("{\"id\":0,\"method\":\"Browser.close\"}\0");
                    send.Write(command, 0, command.Length);
                }
                catch (IOException) { }
            }

            public void Dispose() { send.Dispose(); receive.Dispose(); }
        }

        public Task Acquire(string url, string source, string target, string token) =>
            Task.Run(() => pipe.Acquire(url, source, target, token));

        public bool OpenTranslation(string url)
        {
            invisibleChecks = 0;
            return pipe != null && pipe.Open(url + "#managed");
        }
        public bool OpenManager()
        {
            if (pipe == null || !pipe.Open(Browser.Engine + "://on-device-translation-internals")) return false;
            invisibleChecks = 0;
            ModelManager = true;
            return true;
        }
        readonly Process process;

        BrowserProcess(IntPtr job, Process process, string executable, BrowserTranslation browser)
        {
            Browser = browser;
            this.job = job;
            this.process = process;
            Executable = executable;
            Id = process.Id;
            try { StartTime = process.StartTime; } catch (InvalidOperationException) { StartTime = DateTime.Now; }
        }

        /// <summary>専用プロファイルのフォルダー（AppEnv.DataDir の下）。</summary>
        public static string ProfileFolder(BrowserTranslation browser) => Path.Combine(AppEnv.DataDir, browser.Engine + "-translation-profile");

        /// <summary>headless はウィンドウを出さずに起動する（取得済みの方向を裏で訳す）。それ以外は準備用のウィンドウ。</summary>
        public static BrowserProcess Start(BrowserTranslation browser, string url, bool headless)
        {
            var executable = browser.Executable();
            if (executable == null) return null;
            var profile = ProfileFolder(browser);
            Directory.CreateDirectory(profile);
            // セキュリティ機能を無効にする引数（--no-sandbox・--disable-web-security など）や、待ち受けを開く
            // --remote-debugging-port は使わない。
            var manager = url == browser.Engine + "://on-device-translation-internals";
            var args = "--user-data-dir=\"" + profile + "\" --no-first-run --no-default-browser-check --disable-background-mode "
                + "--profile-directory=Default --disable-sync " + (headless ? "--headless --remote-debugging-pipe " + url + "#background" :
                    "--remote-debugging-pipe " + (manager ? "--no-startup-window" : "--new-window " + url + "#managed"));
            BrowserPipe control = null;
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) throw new Win32Exception();
            try
            {
                var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = KillOnJobClose } };
                if (!SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf(typeof(ExtendedLimits))))
                    throw new Win32Exception();
                var start = new StartupInfo { cb = Marshal.SizeOf(typeof(StartupInfo)) };
                var command = new StringBuilder("\"" + executable + "\" " + args);
                // 止めた状態で作ってジョブに入れてから動かす（先に子プロセスを作られると、子がジョブの外に出る）。
                var flags = Suspended | (headless ? NoWindow : 0);
                ProcessInformation info;
                try
                {
                    control = new BrowserPipe();
                    control.Configure(ref start);
                    if (!CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, true, flags, IntPtr.Zero, profile, ref start, out info))
                        throw new Win32Exception();
                }
                finally { Marshal.FreeHGlobal(start.lpReserved2); }
                try
                {
                    if (!AssignProcessToJobObject(job, info.Process))
                    {
                        var error = new Win32Exception();
                        TerminateProcess(info.Process, 1);
                        throw error;
                    }
                    var process = Process.GetProcessById(info.Id);
                    control?.Connected();
                    ResumeThread(info.Thread);
                    var started = new BrowserProcess(job, process, executable, browser);
                    Log.Write($"started {browser.Name} translation browser (pid {started.Id}, {started.StartTime:O}, {(headless ? "background" : "setup window")}, {executable})");
                    started.pipe = control;

                    if (manager && !started.OpenManager())
                    {
                        process.Dispose();
                        throw new InvalidOperationException("Manager unavailable");
                    }
                    control = null;
                    job = IntPtr.Zero;
                    return started;
                }
                finally { CloseHandle(info.Thread); CloseHandle(info.Process); }
            }
            finally { control?.Dispose(); if (job != IntPtr.Zero) CloseHandle(job); }
        }

        /// <summary>ジョブの中に動いているプロセスが残っているか。</summary>
        public bool Running
        {
            get
            {
                if (job == IntPtr.Zero) return false;
                var accounting = new BasicAccounting();
                return QueryInformationJobObject(job, BasicAccountingInformation, ref accounting, Marshal.SizeOf(typeof(BasicAccounting)), IntPtr.Zero)
                    ? accounting.ActiveProcesses > 0 : !process.HasExited;
            }
        }

        int invisibleChecks;
        public bool WindowsClosed
        {
            get
            {
                try
                {
                    process.Refresh();
                    if (process.MainWindowHandle != IntPtr.Zero) invisibleChecks = 0;
                    else invisibleChecks++;
                    return invisibleChecks >= 3 && DateTime.Now - StartTime > TimeSpan.FromSeconds(5);
                }
                catch (InvalidOperationException) { return true; }
            }
        }

        public bool WaitForExit(int milliseconds)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (Running)
            {
                if (DateTime.UtcNow >= deadline) return false;
                System.Threading.Thread.Sleep(50);
            }
            return true;
        }

        /// <summary>ウィンドウがあれば閉じるよう頼み、待っても残るプロセスはジョブごと終了させる。</summary>
        public void Close(int graceMilliseconds)
        {
            try { if (pipe != null) pipe.CloseBrowser(); else if (!process.HasExited) process.CloseMainWindow(); }
            catch (InvalidOperationException) { }
            if (!WaitForExit(graceMilliseconds) && job != IntPtr.Zero)
            {
                Log.Write($"terminating translation browser processes (pid {Id})");
                TerminateJobObject(job, 0);
                WaitForExit(3000);
            }
        }

        public void Dispose()
        {
            // KillOnJobClose：閉じると残ったプロセスも終了する。
            if (job != IntPtr.Zero) { CloseHandle(job); job = IntPtr.Zero; }
            pipe?.Dispose();
            process.Dispose();
        }

        const uint Suspended = 0x4, NoWindow = 0x08000000, KillOnJobClose = 0x2000;
        const int BasicAccountingInformation = 1, ExtendedLimitInformation = 9;

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters { public ulong a, b, c, d, e, f; }

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BasicAccounting
        {
            public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
            public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInformation
        {
            public IntPtr Process, Thread;
            public int Id, ThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits info, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool QueryInformationJobObject(IntPtr job, int kind, ref BasicAccounting info, int size, IntPtr returned);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateJobObject(IntPtr job, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateProcess(IntPtr process, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
            bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfo start, out ProcessInformation info);
    }
}
