// 二重起動の防止（もとの Python 版の GUI と同じ取り決め）。名前付きパイプ「TinyHonyakuRouter-<ポート>」
// （Qt の QLocalServer と同じ \\.\pipe\ の名前）で1つ目の起動を見つけ、"show" を送ってウィンドウを出させる。
// 同時の起動は名前付きミューテックスで1つずつにする。
using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TinyHonyakuRouter.Core
{
    sealed class SingleInstance : IDisposable
    {
        public static string ServerName(int port) => "TinyHonyakuRouter-" + port;

        readonly string name;
        readonly Mutex mutex;
        readonly Thread thread;
        volatile bool closed;
        NamedPipeServerStream current;

        /// <summary>"show" を受けたとき（パイプのスレッドから）。</summary>
        public event Action ShowRequested;
        /// <summary>"quit" を受けたとき（TinyHonyakuRouter.exe --quit。パイプのスレッドから）。</summary>
        public event Action QuitRequested;

        SingleInstance(string name, Mutex mutex)
        {
            this.name = name;
            this.mutex = mutex;
            thread = new Thread(Listen) { IsBackground = true, Name = "SingleInstance" };
            thread.Start();
        }

        /// <summary>動いている1つ目に知らせる。見つかれば true。</summary>
        public static bool NotifyExisting(string name, string message = "show", int timeoutMs = 500)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", name, PipeDirection.Out))
                {
                    client.Connect(timeoutMs);
                    if (message != null)
                    {
                        var bytes = Encoding.ASCII.GetBytes(message);
                        client.Write(bytes, 0, bytes.Length);
                        // 読まれるまで閉じない：1つ目が WaitForConnection に入る前に閉じると、知らせごと失われる（ERROR_NO_DATA）。
                        // 1つ目が固まっていても、ここで待ち続けない。
                        Task.Run(() =>
                        {
                            try { client.WaitForPipeDrain(); }
                            catch (Exception error) when (error is IOException || error is ObjectDisposedException
                                                          || error is InvalidOperationException) { }  // 読んだ後に相手が閉じた
                        }).Wait(2000);
                    }
                    return true;
                }
            }
            catch (TimeoutException) { return false; }
            catch (IOException) { return true; }  // つながった後に相手が閉じた（1つ目は居る）
            catch (UnauthorizedAccessException) { return true; }  // 別のユーザーのもの：同じ名前は使えない
        }

        /// <summary>1つ目なら待ち受けを返す。ほかに居ればそれに知らせて null（呼んだ側は終わる）。show が false なら "show" を送らない。</summary>
        public static SingleInstance Acquire(int port, bool show = true, string nameOverride = null)
        {
            var message = show ? "show" : null;
            var name = nameOverride ?? ServerName(port);
            var mutex = new Mutex(false, @"Local\" + name + ".instance");
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (true)
            {
                if (NotifyExisting(name, message)) { mutex.Dispose(); return null; }
                bool owned;
                try { owned = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { owned = true; }  // 前の起動が異常終了した
                if (owned)
                {
                    // 待ち受けを作る前に、もう一度確かめる（ミューテックスを持たない旧版・Python 版が先に作っていた場合）。
                    if (NotifyExisting(name, message, 100)) { mutex.ReleaseMutex(); mutex.Dispose(); return null; }
                    return new SingleInstance(name, mutex);
                }
                if (DateTime.UtcNow >= deadline)
                {
                    mutex.Dispose();
                    throw new IOException("Cannot acquire the instance lock");
                }
                Thread.Sleep(50);
            }
        }

        NamedPipeServerStream CreateServer()
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl,
                                                      AccessControlType.Allow));
            // Qt の QLocalSocket（Python 版の GUI）は読み書き両方で開くので InOut にする。インスタンスの数も Qt と同じく
            // 制限しない（1つ目かどうかはミューテックスと、作る前の NotifyExisting で決める）。
            return new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                                             PipeTransmissionMode.Byte, PipeOptions.None, 256, 256, security);
        }

        void Listen()
        {
            while (!closed)
            {
                try
                {
                    var server = CreateServer();
                    current = server;
                    try { server.WaitForConnection(); }
                    catch { server.Dispose(); throw; }
                    if (closed) { server.Dispose(); return; }
                    // 読むのは別のスレッドで行い、すぐ次の待ち受けを作る（待ち受けが途切れないように）。
                    new Thread(() => Receive(server)) { IsBackground = true, Name = "SingleInstance receive" }.Start();
                }
                catch (IOException) { if (!closed) Thread.Sleep(100); }
                catch (ObjectDisposedException) { return; }
                catch (UnauthorizedAccessException error)
                {
                    Log.Write("single instance: " + error.Message);
                    return;
                }
            }
        }

        void Receive(NamedPipeServerStream server)
        {
            using (server)
            {
                try
                {
                    var data = new StringBuilder();
                    var buffer = new byte[64];
                    int read;
                    // Python 版と同じく、"show" が来た時点で処理する（相手が切るのを待たない）。
                    while (data.Length < 1024 && (read = server.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        data.Append(Encoding.ASCII.GetString(buffer, 0, read));
                        var text = data.ToString();
                        if (text.Contains("show")) { if (!closed) ShowRequested?.Invoke(); return; }
                        if (text.Contains("quit")) { if (!closed) QuitRequested?.Invoke(); return; }
                    }
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
                catch (Exception error) { Log.Write("single instance: " + error.Message); }
            }
        }

        public void Dispose()
        {
            closed = true;
            // 同期の WaitForConnection は閉じても戻らないことがあるので、つないで起こしてから終わりを待つ。
            NotifyExisting(name, null, 200);
            thread.Join(2000);
            try { current?.Dispose(); } catch (IOException) { }
            try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
            mutex.Dispose();
        }
    }
}
