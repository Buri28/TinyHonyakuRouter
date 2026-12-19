// モデルのダウンロードとモデル管理の試験（Python 版の test_model_download.py・test_model_storage.py）。
// 模擬の Ollama・MTranServer・配布元（Remote Settings）をループバックのポートに立てる。モデルのフォルダと設定は一時フォルダ。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Api;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Gui.Dialogs;
using TinyHonyakuRouter.Gui.Quick;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    /// <summary>ループバックの HTTP サーバー。handler(method, path, body, 応答の書き先) が答える。</summary>
    sealed class MockServer : IDisposable
    {
        readonly TcpListener listener;
        public readonly int Port;
        public readonly List<(string Method, string Path, byte[] Body)> Log = new List<(string, string, byte[])>();
        readonly Action<string, string, byte[], Stream> handler;
        volatile bool closed;

        public MockServer(Action<string, string, byte[], Stream> handler)
        {
            this.handler = handler;
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            new Thread(Accept) { IsBackground = true, Name = "mock server" }.Start();
        }

        public List<(string Method, string Path, byte[] Body)> Entries
        {
            get { lock (Log) return Log.ToList(); }
        }

        void Accept()
        {
            while (!closed)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (Exception) { return; }
                new Thread(() => Serve(client)) { IsBackground = true }.Start();
            }
        }

        void Serve(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                try
                {
                    var head = new List<byte>();
                    while (!(head.Count >= 4 && head[head.Count - 4] == '\r' && head[head.Count - 3] == '\n' && head[head.Count - 2] == '\r' && head[head.Count - 1] == '\n'))
                    {
                        var b = stream.ReadByte();
                        if (b < 0) return;
                        head.Add((byte)b);
                    }
                    var lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
                    var parts = lines[0].Split(' ');
                    var length = 0;
                    foreach (var line in lines.Skip(1))
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line.Substring(15).Trim());
                    var body = new byte[length];
                    for (var read = 0; read < length;)
                    {
                        var n = stream.Read(body, read, length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    lock (Log) Log.Add((parts[0], parts[1], parts[0] == "GET" ? null : body));
                    handler(parts[0], parts[1], body, stream);
                    stream.Flush();
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        }

        public static void Reply(Stream stream, int status, object data)
        {
            var body = Encoding.UTF8.GetBytes(Json.Serialize(data, false));
            Head(stream, status, "application/json", body.Length);
            stream.Write(body, 0, body.Length);
        }

        public static void Head(Stream stream, int status, string type, long? length, string extra = "")
        {
            var text = $"HTTP/1.1 {status} X\r\nContent-Type: {type}\r\nConnection: close\r\n"
                       + (length != null ? $"Content-Length: {length}\r\n" : "") + extra + "\r\n";
            var bytes = Encoding.ASCII.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        public void Dispose()
        {
            closed = true;
            listener.Stop();
        }
    }

    public static partial class Tests
    {
        static readonly (string Name, long Size)[] SmallFiles =
        {
            ("model.enja.intgemm.alphas.bin", 3000), ("lex.50.50.enja.s2t.bin", 700), ("srcvocab.enja.spm", 500), ("trgvocab.enja.spm", 600),
        };

        /// <summary>ダウンロードの試験の場（Python 版の Base）。何もつながらない状態から始め、必要な模擬のサーバーを立てる。</summary>
        sealed class DownloadScope : IDisposable
        {
            public readonly GuiScope Gui = new GuiScope();
            readonly (string, long)[] files = Engines.BuiltinFiles.ToArray();
            readonly List<IDisposable> servers = new List<IDisposable>();
            public readonly string ModelDir = Path.Combine(EnvScope.Current.Root, "bergamot", "en_ja");
            public readonly string MtranDir = Path.Combine(EnvScope.Current.Root, "mtran");
            public Dictionary<string, byte[]> Contents = new Dictionary<string, byte[]>();

            // OPUS-MT の取得元は試験用のフォルダーにする（既定の GitHub のリリースへ取りに行かない）。中身は使わない。
            // Ollama の exe は無いことにする（利用者の PC に入っているかで結果を変えない）。
            public DownloadScope()
            {
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OPUS_MT_SOURCE", Path.Combine(EnvScope.Current.Root, "opus-mt"));
                TinyHonyakuRouter.Translation.Ollama.ExeFound = () => false;
            }

            readonly Func<bool> exeFound = TinyHonyakuRouter.Translation.Ollama.ExeFound;

            public MockServer Server(Action<string, string, byte[], Stream> handler)
            {
                var server = new MockServer(handler);
                servers.Add(server);
                return server;
            }

            public void UseSmallFiles()
            {
                for (var i = 0; i < SmallFiles.Length; i++) Engines.BuiltinFiles[i] = SmallFiles[i];
            }

            public MockServer Ollama(int chunks = 4, int delayMs = 0, string error = null, bool installed = false)
            {
                var state = new[] { installed };
                var server = Server((method, path, body, stream) =>
                {
                    if (path == "/api/version") { MockServer.Reply(stream, 200, new JsonObject { ["version"] = "0.0-test" }); return; }
                    if (path == "/api/tags")
                    {
                        var models = new List<object>();
                        if (state[0]) models.Add(new JsonObject { ["name"] = Engines.OllamaModel, ["size"] = 10, ["digest"] = "d" });
                        MockServer.Reply(stream, 200, new JsonObject { ["models"] = models });
                        return;
                    }
                    if (path == "/api/pull")
                    {
                        MockServer.Head(stream, 200, "application/x-ndjson", null);
                        var lines = new List<JsonObject> { new JsonObject { ["status"] = "pulling manifest" } };
                        for (var i = 0; i < chunks; i++)
                            lines.Add(new JsonObject { ["status"] = "pulling abc", ["digest"] = "sha256:abc", ["total"] = 1000, ["completed"] = 1000 * (i + 1) / chunks });
                        if (error != null) lines.Add(new JsonObject { ["error"] = error });
                        else { lines.Add(new JsonObject { ["status"] = "verifying sha256 digest" }); lines.Add(new JsonObject { ["status"] = "success" }); }
                        foreach (var line in lines)
                        {
                            var bytes = Encoding.UTF8.GetBytes(Json.Serialize(line, false) + "\n");
                            stream.Write(bytes, 0, bytes.Length);
                            stream.Flush();
                            if (delayMs > 0) Thread.Sleep(delayMs);
                        }
                        if (error == null) state[0] = true;
                        return;
                    }
                    MockServer.Reply(stream, 404, new JsonObject { ["error"] = "unknown" });
                });
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", server.Port.ToString());
                return server;
            }

            public MockServer Mtran(int steps = 3, int delayMs = 50, int status = 200)
            {
                var server = Server((method, path, body, stream) =>
                {
                    if (path == "/health") { MockServer.Reply(stream, 200, new JsonObject { ["status"] = "ok" }); return; }
                    if (path == "/translate")
                    {
                        var data = (JsonObject)Json.Parse(Encoding.UTF8.GetString(body));
                        var folder = Path.Combine(MtranDir, $"{data["from"]}_{data["to"]}");
                        Directory.CreateDirectory(folder);
                        var partial = Path.Combine(folder, "model.onnx.download");
                        try
                        {
                            for (var step = 0; step < steps; step++)
                            {
                                using (var file = new FileStream(partial, FileMode.Append)) file.Write(new byte[100], 0, 100);
                                Thread.Sleep(delayMs);
                            }
                        }
                        catch (IOException) { return; }
                        catch (UnauthorizedAccessException) { return; }  // 試験が終わり、フォルダを消した
                        if (status == 200)
                        {
                            File.WriteAllText(Path.Combine(folder, "manifest.json"), "{}");
                            File.WriteAllBytes(Path.Combine(folder, "model.onnx"), Encoding.ASCII.GetBytes("onnx"));
                            File.Delete(partial);
                            MockServer.Reply(stream, 200, new JsonObject { ["result"] = "ok" });
                            return;
                        }
                        MockServer.Reply(stream, status, new JsonObject { ["error"] = "failed" });
                        return;
                    }
                    MockServer.Reply(stream, 404, new JsonObject { ["error"] = "unknown" });
                });
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_URL", $"http://127.0.0.1:{server.Port}");
                return server;
            }

            /// <summary>Remote Settings に似せた配布元。小さなモデルのファイル（Node.js で zstd に圧縮）。</summary>
            public MockServer Distributor(string corrupt = null, bool slow = false)
            {
                UseSmallFiles();
                var packs = Path.Combine(EnvScope.Current.Root, "packs");
                Directory.CreateDirectory(packs);
                var records = new List<object>();
                for (var index = 0; index < SmallFiles.Length; index++)
                {
                    var (name, size) = SmallFiles[index];
                    var raw = Enumerable.Range(0, (int)size).Select(i => (byte)((index * 7 + i * 13) % 251)).ToArray();
                    Contents[name] = raw;
                    File.WriteAllBytes(Path.Combine(packs, name), raw);
                    RunNode("const fs=require('fs'),z=require('zlib');fs.writeFileSync(process.argv[2],z.zstdCompressSync(fs.readFileSync(process.argv[1])))",
                            Path.Combine(packs, name), Path.Combine(packs, name + ".zst"));
                    var packed = File.ReadAllBytes(Path.Combine(packs, name + ".zst"));
                    JsonObject Record(long decompressed, int modified, string source, string target) => new JsonObject
                    {
                        ["name"] = name, ["sourceLanguage"] = source, ["targetLanguage"] = target, ["version"] = "3.0",
                        ["decompressedSize"] = decompressed, ["decompressedHash"] = Hex(raw), ["last_modified"] = modified,
                        ["attachment"] = new JsonObject
                        {
                            ["hash"] = Hex(packed), ["size"] = packed.Length, ["filename"] = name + ".zst", ["location"] = $"files/{name}.zst",
                        },
                    };
                    records.Add(Record(size, 2, "en", "ja"));
                    // 大きさの違う古い記録と、ほかの向きの記録は使わない
                    records.Add(Record(size + 1, 1, "en", "ja"));
                    records.Add(Record(size, 3, "ja", "en"));
                }
                MockServer server = null;
                server = Server((method, path, body, stream) =>
                {
                    if (path == "/v1/")
                    {
                        MockServer.Reply(stream, 200, new JsonObject
                        {
                            ["capabilities"] = new JsonObject { ["attachments"] = new JsonObject { ["base_url"] = $"http://127.0.0.1:{server.Port}/att/" } },
                        });
                        return;
                    }
                    if (path == "/v1" + ModelDownload.BergamotCollection) { MockServer.Reply(stream, 200, new JsonObject { ["data"] = records }); return; }
                    if (path.StartsWith("/att/files/"))
                    {
                        var name = path.Substring("/att/files/".Length, path.Length - "/att/files/".Length - ".zst".Length);
                        var data = File.ReadAllBytes(Path.Combine(packs, name + ".zst"));
                        if (name == corrupt) data[0] ^= 1;
                        MockServer.Head(stream, 200, "application/octet-stream", data.Length);
                        for (var start = 0; start < data.Length; start += 64)
                        {
                            stream.Write(data, start, Math.Min(64, data.Length - start));
                            if (slow) { stream.Flush(); Thread.Sleep(50); }
                        }
                        return;
                    }
                    MockServer.Reply(stream, 404, new JsonObject { ["error"] = "unknown" });
                });
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_SOURCE", $"http://127.0.0.1:{server.Port}/v1");
                return server;
            }

            public void Dispose()
            {
                Gui.Dispose();
                foreach (var server in servers) server.Dispose();
                TinyHonyakuRouter.Translation.Ollama.ExeFound = exeFound;
                for (var i = 0; i < files.Length; i++) Engines.BuiltinFiles[i] = files[i];
            }
        }

        static string Hex(byte[] data)
        {
            using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
        }

        static void RunNode(string script, params string[] args)
        {
            var info = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            info.Arguments = "-e \"" + script + "\" " + string.Join(" ", args.Select(a => "\"" + a + "\""));
            using (var process = Process.Start(info))
            {
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new Exception("node: " + error);
            }
        }

        static (string Message, List<(long, long?)> Progress) RunDownload(string offerId, DownloadCancel cancel = null)
        {
            var progress = new List<(long, long?)>();
            var message = ModelDownload.Run(offerId, (done, total) => { lock (progress) progress.Add((done, total)); }, cancel ?? new DownloadCancel());
            return (message, progress);
        }

        static void Raises<T>(Action action, string contains) where T : Exception
        {
            var error = Check.Throws<T>(action, contains);
            if (contains != null) Check.True(error.Message.Contains(contains), $"'{contains}' not in '{error.Message}'");
        }

        // ---- Ollama

        public static void DownloadOllamaPullStreamsProgressAndFinishes()
        {
            using (var scope = new DownloadScope())
            {
                var server = scope.Ollama();
                var (message, progress) = RunDownload("ollama");
                Check.True(message.Contains(Engines.OllamaModel), message);
                Check.Equal((1000L, (long?)1000), progress.Last(), "progress");
                var pulls = server.Entries.Where(e => e.Path == "/api/pull").ToList();
                Check.Equal(1, pulls.Count, "one pull");
                Check.Equal("{\"model\": \"" + Engines.OllamaModel + "\", \"stream\": true}",
                            Json.Serialize(Json.Parse(Encoding.UTF8.GetString(pulls[0].Body)), false), "pull body");
            }
        }

        public static void DownloadOllamaNotRunningIsReported()
        {
            using (new DownloadScope())
                Raises<DownloadError>(() => RunDownload("ollama"), "Ollama を起動してから再試行");
        }

        public static void DownloadOllamaErrorLineIsReported()
        {
            using (var scope = new DownloadScope())
            {
                scope.Ollama(error: "pull model manifest: file does not exist");
                Raises<DownloadError>(() => RunDownload("ollama"), "file does not exist");
            }
        }

        public static void DownloadOllamaStopClosesThePull()
        {
            using (var scope = new DownloadScope())
            {
                scope.Ollama(chunks: 200, delayMs: 20);
                var cancel = new DownloadCancel();
                var progress = new List<long>();
                Check.Throws<DownloadCancelled>(() => ModelDownload.Run("ollama", (done, total) =>
                {
                    progress.Add(done);
                    if (progress.Count == 3) cancel.Cancel();
                }, cancel), "cancelled");
                Check.True(progress.Last() < 1000, "stopped early");
            }
        }

        // ---- MTranServer

        public static void DownloadMtranShortRequestWithoutModel()
        {
            using (var scope = new DownloadScope())
            {
                var server = scope.Mtran(steps: 6, delayMs: 100);
                var (message, progress) = RunDownload("mtran:ja_en");
                Check.True(message.Contains("ja_en"), message);
                Check.True(Mtran.Ready(scope.MtranDir, "ja", "en"), "ready");
                var posts = server.Entries.Where(e => e.Method == "POST").Select(e => (JsonObject)Json.Parse(Encoding.UTF8.GetString(e.Body))).ToList();
                Check.Equal(1, posts.Count, "one post");
                Check.Equal("from,html,text,to", string.Join(",", posts[0].Keys.OrderBy(k => k, StringComparer.Ordinal)), "no model");
                Check.Equal("ja en", $"{posts[0]["from"]} {posts[0]["to"]}", "direction");
                Check.True(!server.Entries.Any(e => e.Body != null && Encoding.UTF8.GetString(e.Body).Contains("accurate")), "no accurate");
                Check.True(progress.Any(p => p.Item1 > 0), "progress from the download files");
                Check.True(progress.All(p => p.Item2 == null), "no total");
            }
        }

        public static void DownloadMtranNotRunningSendsNothing()
        {
            using (var scope = new DownloadScope())
            {
                Raises<DownloadError>(() => RunDownload("mtran:en_ja"), "MTranServer を起動してから再試行");
                Check.True(!Directory.Exists(Path.Combine(scope.MtranDir, "en_ja")), "nothing made");
            }
        }

        public static void DownloadMtranFailureIsReported()
        {
            using (var scope = new DownloadScope())
            {
                scope.Mtran(steps: 1, status: 500);
                Raises<DownloadError>(() => RunDownload("mtran:en_ja"), "HTTP 500");
            }
        }

        public static void DownloadMtranStopStopsWaiting()
        {
            using (var scope = new DownloadScope())
            {
                scope.Mtran(steps: 40, delayMs: 50);
                var cancel = new DownloadCancel();
                using (new System.Threading.Timer(_ => cancel.Cancel(), null, 300, Timeout.Infinite))
                {
                    var watch = Stopwatch.StartNew();
                    Check.Throws<DownloadCancelled>(() => ModelDownload.Run("mtran:en_ja", (a, b) => { }, cancel), "cancelled");
                    Check.True(watch.Elapsed.TotalSeconds < 1.5, "stopped soon: " + watch.Elapsed);
                }
            }
        }

        // ---- 内蔵（Bergamot）

        static string[] FilesIn(string folder) => Directory.Exists(folder)
            ? Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray() : new string[0];

        public static void DownloadBuiltinFilesAreVerifiedExpandedAndPlaced()
        {
            using (var scope = new DownloadScope())
            {
                scope.Distributor();
                var (message, progress) = RunDownload("builtin");
                Check.True(message.Contains(Engines.BuiltinModel), message);
                foreach (var pair in scope.Contents)
                    Check.True(File.ReadAllBytes(Path.Combine(scope.ModelDir, pair.Key)).SequenceEqual(pair.Value), "content " + pair.Key);
                Check.Equal(string.Join(",", SmallFiles.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal)), string.Join(",", FilesIn(scope.ModelDir)), "files");
                Check.Equal(progress.Last().Item1, progress.Last().Item2, "progress complete");
                Check.True(!ModelDownload.BuiltinMissing(), "not missing");
            }
        }

        public static void DownloadBuiltinHashMismatchIsNotPlaced()
        {
            using (var scope = new DownloadScope())
            {
                scope.Distributor(corrupt: "srcvocab.enja.spm");
                Raises<DownloadError>(() => RunDownload("builtin"), "srcvocab.enja.spm");
                Check.True(!File.Exists(Path.Combine(scope.ModelDir, "srcvocab.enja.spm")), "not placed");
                Check.True(!FilesIn(scope.ModelDir).Any(n => n.EndsWith(".part")), "no part files");
            }
        }

        public static void DownloadBuiltinExistingFilesAreNotOverwritten()
        {
            using (var scope = new DownloadScope())
            {
                scope.Distributor();
                Directory.CreateDirectory(scope.ModelDir);
                var other = Path.Combine(scope.ModelDir, "lex.50.50.enja.s2t.bin");
                File.WriteAllText(other, "mine");
                Raises<DownloadError>(() => RunDownload("builtin"), "上書きしない");
                Check.Equal("mine", File.ReadAllText(other), "kept");
                Check.Equal("lex.50.50.enja.s2t.bin", string.Join(",", FilesIn(scope.ModelDir)), "nothing else");
            }
        }

        public static void DownloadBuiltinExistingCorrectFileIsKept()
        {
            using (var scope = new DownloadScope())
            {
                var server = scope.Distributor();
                Directory.CreateDirectory(scope.ModelDir);
                var kept = Path.Combine(scope.ModelDir, "model.enja.intgemm.alphas.bin");
                File.WriteAllBytes(kept, Enumerable.Repeat((byte)'k', 3000).ToArray());  // 正しい大きさ：もうあるものとする
                RunDownload("builtin");
                Check.True(File.ReadAllBytes(kept).All(b => b == 'k'), "kept");
                Check.True(!server.Entries.Any(e => e.Path.Contains("model.enja.intgemm.alphas.bin")), "not fetched");
            }
        }

        public static void UninstallRemovesLocalModelsEvenWithoutDownloadRecords()
        {
            using (var scope = new DownloadScope())
            {
                var root = Path.Combine(AppEnv.SettingsDir, "models");
                string Write(string folder, string name)
                {
                    Directory.CreateDirectory(folder);
                    var path = Path.Combine(folder, name);
                    File.WriteAllText(path, "test");
                    return path;
                }
                var builtin = Path.Combine(root, Engines.BuiltinModel);
                var builtinFile = Write(builtin, Engines.BuiltinFiles[0].Name);
                var extra = Write(builtin, "notes.txt");
                FakeBergamotModel("es");
                var bergamot = BergamotModels.Folder("es");
                var incomplete = BergamotModels.Folder("de");
                Write(incomplete, BergamotModels.Find("de").Files[0].Name);
                var opus = OpusModels.All.First();
                var opusFolder = Path.Combine(root, opus.Name);
                Write(opusFolder, opus.Files[0].Name);
                var chinese = OpusModels.All.Single(model => model.Name == "opus-mt-zh-ja");
                var chineseFolder = Path.Combine(root, chinese.Name);
                foreach (var file in chinese.Files) Write(chineseFolder, file.Name);

                var shared = Path.Combine(root, BergamotPair.ModelName("ru", "en"));
                var sharedFile = Write(shared, BergamotModels.Find("ru").Files[0].Name);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", shared);
                var custom = Path.Combine(EnvScope.Current.Root, "custom-models");
                var customFile = Write(Path.Combine(custom, opus.Name), opus.Files[0].Name);
                File.WriteAllText(Path.Combine(custom, BergamotModels.CatalogFile), "{\"pairs\":[{}]}");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OPUS_MT_DIR", custom);

                ModelStorage.RemoveLocalModelData();

                Check.True(!File.Exists(builtinFile), "existing builtin file removed");
                Check.True(!Directory.Exists(bergamot), "old Bergamot model and manifest removed");
                Check.True(!Directory.Exists(incomplete), "partial Bergamot model removed without reading the external catalog");
                Check.True(!Directory.Exists(opusFolder), "old OPUS-MT model removed");
                Check.True(!Directory.Exists(chineseFolder), "old Chinese OPUS-MT model and both vocabularies removed");
                Check.True(File.Exists(sharedFile), "shared storage inside local root kept");
                Check.True(File.Exists(customFile), "custom OPUS-MT folder kept");
                Check.True(File.Exists(extra), "unrelated file kept");
            }
        }

        public static void UninstallRemovesOpusRuntimeEvenWhenNoModelsRemain()
        {
            using (var scope = new DownloadScope())
            {
                var runtime = OpusRuntime.Folder;
                var addons = Path.GetDirectoryName(Path.GetDirectoryName(runtime));
                var unrelated = Path.Combine(addons, "notes.txt");
                Directory.CreateDirectory(runtime);
                File.WriteAllText(OpusRuntime.LibraryPath, "runtime");
                File.WriteAllText(Path.Combine(runtime, "CTranslate2-LICENSE.txt"), "license");
                File.WriteAllText(unrelated, "keep");

                ModelStorage.RemoveLocalModelData();

                Check.True(!Directory.Exists(Path.GetDirectoryName(runtime)), "runtime and its empty directories removed");
                Check.True(File.Exists(unrelated), "other add-on files kept");
            }
        }

        public static void DownloadBuiltinNoMatchingRecord()
        {
            using (var scope = new DownloadScope())
            {
                scope.Distributor();
                Engines.BuiltinFiles[2] = ("srcvocab.enja.spm", 12345);
                Raises<DownloadError>(() => RunDownload("builtin"), "12345");
                Check.True(FilesIn(scope.ModelDir).Length == 0, "nothing placed");
            }
        }

        public static void DownloadBuiltinPlainHttpIsRefusedForOtherHosts()
        {
            using (var scope = new DownloadScope())
            {
                scope.UseSmallFiles();
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_SOURCE", "http://example.invalid/v1");
                Raises<DownloadError>(() => RunDownload("builtin"), "https");
            }
        }

        public static void DownloadBuiltinRedirectToPlainHttpIsRefused()
        {
            using (var scope = new DownloadScope())
            {
                scope.UseSmallFiles();
                var server = scope.Server((method, path, body, stream) =>
                    MockServer.Head(stream, 302, "text/plain", 0, "Location: http://example.invalid/v1/\r\n"));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_SOURCE", $"http://127.0.0.1:{server.Port}/v1");
                Raises<DownloadError>(() => RunDownload("builtin"), "https");
                Raises<DownloadError>(() => ModelDownload.CheckUrl("http://example.invalid/v1/"), "https");
            }
        }

        public static void DownloadBuiltinLeftoversOfAnInterruptedRunAreRemoved()
        {
            using (var scope = new DownloadScope())
            {
                scope.Distributor();
                Directory.CreateDirectory(scope.ModelDir);
                var leftover = Path.Combine(scope.ModelDir, ".srcvocab.enja.spm.abc.zst.part");
                File.WriteAllText(leftover, "old");
                var mine = Path.Combine(scope.ModelDir, "notes.part");
                File.WriteAllText(mine, "keep");
                RunDownload("builtin");
                Check.True(!File.Exists(leftover), "leftover removed");
                Check.Equal("keep", File.ReadAllText(mine), "own file kept");
            }
        }

        public static void DownloadBuiltinStop()
        {
            using (var scope = new DownloadScope())
            {
                scope.Distributor(slow: true);
                var cancel = new DownloadCancel();
                using (new System.Threading.Timer(_ => cancel.Cancel(), null, 400, Timeout.Infinite))
                    Check.Throws<DownloadCancelled>(() => ModelDownload.Run("builtin", (a, b) => { }, cancel), "cancelled");
                Check.True(!FilesIn(scope.ModelDir).Any(n => n.EndsWith(".part")), "no part files");
            }
        }

        public static void DownloadSecondIsRefusedWhileOneRuns()
        {
            using (var scope = new DownloadScope())
            {
                scope.Ollama(chunks: 100, delayMs: 20);
                var cancel = new DownloadCancel();
                Exception first = null;
                var worker = new Thread(() =>
                {
                    try { ModelDownload.Run("ollama", (a, b) => { }, cancel); }
                    catch (Exception error) { first = error; }
                });
                worker.Start();
                Pump(() => ModelDownload.Busy, 5, "busy");
                Raises<DownloadError>(() => RunDownload("ollama"), "ほかのダウンロード");
                cancel.Cancel();
                worker.Join(5000);
                Check.True(first is DownloadCancelled, "first cancelled: " + first);
                Check.True(!ModelDownload.Busy, "free");
            }
        }

        // ---- API（ダウンロードしない）

        public static void DownloadApiAnswers409AndDownloadsNothing()
        {
            using (var scope = new DownloadScope())
            {
                var ollama = scope.Ollama();
                var mtran = scope.Mtran();
                var distributor = scope.Distributor();
                var (status, fields) = Translator.Handle(new JsonObject { ["source"] = "en", ["target"] = "ja", ["text"] = "Hello" });
                Check.Equal(409, status, "status");
                Check.True(((string)fields["error"]).Contains("No available engine"), (string)fields["error"]);
                (status, fields) = Translator.Handle(new JsonObject { ["source"] = "en", ["target"] = "ja", ["text"] = "Hello", ["engine"] = "ollama", ["model"] = Engines.OllamaModel });
                Check.Equal(409, status, "named engine");
                Check.True(!ollama.Entries.Any(e => e.Path == "/api/pull"), "no pull");
                Check.True(!mtran.Entries.Any(e => e.Method == "POST"), "no mtran post");
                Check.Equal(0, distributor.Entries.Count, "no distributor request");
                Check.True(!Directory.Exists(scope.ModelDir), "no model folder");
            }
        }

        public static void DownloadOffersFollowTheDirectionAndTheNamedEngine()
        {
            using (var scope = new DownloadScope())
            {
                scope.Ollama();
                scope.Mtran();
                string Ids(List<DownloadOffer> offers) => string.Join(",", offers.Select(o => o.Id));
                Check.Equal("builtin,opus-mt-en-ja,mtran:en_ja,ollama", Ids(ModelDownload.OffersFor("en", "ja")), "en→ja");
                Check.Equal("opus-mt-ja-en,mtran:ja_en,ollama", Ids(ModelDownload.OffersFor("ja", "en")), "ja→en");
                // zh→ja は内蔵だけで訳せる組を先にする。
                Check.Equal("bergamot-zh-Hans-en+builtin,opus-mt-zh-ja,bergamot-zh-Hans-en+opus-mt-en-ja,bergamot-zh-Hans-en+mtran:en_ja,"
                            + "bergamot-zh-Hans-en+ollama", Ids(ModelDownload.OffersFor("zh", "ja")), "zh→ja");
                Check.Equal("ollama", Ids(ModelDownload.OffersFor("en", "ja", "ollama")), "named");
                // メイン画面の選択は内蔵以外の候補の順に反映する。
                Engines.Selection = ("ctranslate2", "opus-mt-en-ja");
                try
                {
                    Check.Equal("builtin,opus-mt-en-ja,mtran:en_ja,ollama", Ids(ModelDownload.OffersFor("en", "ja")), "builtin before selected OPUS-MT");
                    Check.Equal("opus-mt-ja-en,mtran:ja_en,ollama", Ids(ModelDownload.OffersFor("ja", "en")), "selected first ja→en");
                    Check.Equal("ollama", Ids(ModelDownload.OffersFor("en", "ja", "ollama")), "named ignores selection");
                    Engines.Selection = ("ollama", Engines.OllamaModel);
                    Check.Equal("builtin,ollama,opus-mt-en-ja,mtran:en_ja", Ids(ModelDownload.OffersFor("en", "ja")), "builtin before selected Ollama");
                }
                finally { Engines.Selection = null; }
                var mtranOffer = ModelDownload.OfferById("mtran:en_ja");
                Check.Equal("不明", mtranOffer.Size, "mtran size");
                Check.Equal(Path.Combine(scope.MtranDir, "en_ja"), mtranOffer.Destination, "mtran destination");
                var builtin = ModelDownload.OfferById("builtin");
                Check.True(builtin.Source.Contains("translations-models-v2"), builtin.Source);
                Check.Equal(scope.ModelDir, builtin.Destination, "builtin destination");
            }
        }

        // ---- 画面（GuiTests）

        static Func<string, Action<long, long?>, DownloadCancel, string> FakeRun(List<string> calls, string outcome = "ok", ManualResetEventSlim gate = null) =>
            (offerId, progress, cancel) =>
            {
                lock (calls) calls.Add(offerId);
                progress(50, 100);
                if (gate != null)
                    while (!gate.IsSet)
                    {
                        cancel.Check();
                        Thread.Sleep(10);
                    }
                if (outcome == "failed") throw new DownloadError("Ollama を起動してから再試行してください。");
                return "done";
            };

        static Form Parent(DownloadScope scope)
        {
            var parent = scope.Gui.Own(new Form { ShowInTaskbar = false, Size = new System.Drawing.Size(400, 300) });
            parent.Show();
            return parent;
        }

        public static void DownloadConfirmKeepsAParentBlockedByAnotherDialog()
        {
            // ほかのモーダルのダイアログ（モデル管理など）で無効になっている親は、確認を閉じても無効のまま
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                parent.Enabled = false;
                var controller = new DownloadController(parent);
                var dialog = scope.Gui.Own(controller.Offer(parent, new List<DownloadOffer> { ModelDownload.OllamaOffer() }, "x"));
                dialog.Cancel.PerformClick();
                PumpFor(0.05);
                Check.True(!parent.Enabled, "parent stays blocked");
            }
        }

        public static void DownloadConfirmShowsDetailsAndCancelIsDefault()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                var dialog = scope.Gui.Own(controller.Offer(parent, new List<DownloadOffer> { ModelDownload.OllamaOffer() }, "No available engine for en to ja."));
                Check.Equal("ollama", dialog.Fields["download.engine"].Text, "engine");
                Check.Equal(Engines.OllamaModel, dialog.Fields["download.model"].Text, "model");
                Check.True(dialog.Fields["download.source"].Text.Contains("https://ollama.com/library/translategemma:4b"), "source");
                Check.True(dialog.Fields["download.size"].Text.Contains("3.3 GB"), "size");
                Check.Equal(dialog.Cancel, dialog.AcceptButton, "cancel is default");
                Check.Equal(dialog.Cancel, dialog.CancelButton, "Esc is cancel");
                Check.Equal("ダウンロード|キャンセル", dialog.Download.Text + "|" + dialog.Cancel.Text, "buttons");
                Check.True(!parent.Enabled, "parent blocked while open");
                dialog.Cancel.PerformClick();
                PumpFor(0.05);
                Check.True(parent.Enabled, "parent usable after closing");
            }
        }

        public static void DownloadOnlyOneChoiceCanBeSelected()
        {
            using (var scope = new DownloadScope())
            {
                var dialog = scope.Gui.Own(new DownloadConfirmDialog(new List<DownloadOffer>
                    { ModelDownload.BuiltinOffer(), ModelDownload.MtranOffer("en", "ja"), ModelDownload.OllamaOffer() }, "x"));
                dialog.Show();
                Check.Equal("builtin", dialog.Chosen().Id, "first");
                dialog.Choices[1].PerformClick();
                Check.Equal("False,True,False", string.Join(",", dialog.Choices.Select(c => c.Checked)), "one checked");
                Check.Equal("mtran:en_ja", dialog.Chosen().Id, "second");
                dialog.Choose(dialog.Choices[2]);
                Check.Equal("False,False,True", string.Join(",", dialog.Choices.Select(c => c.Checked)), "third");
                Check.Equal("ollama", dialog.Chosen().Id, "chosen");
            }
        }

        public static void DownloadChineseDialogSelectsBuiltinFirst()
        {
            using (var scope = new DownloadScope())
            {
                FakeEnJaModel(scope);
                var offers = ModelDownload.OffersFor("zh", "ja");
                var dialog = scope.Gui.Own(new DownloadConfirmDialog(offers));
                dialog.Show();
                Check.Equal("builtin / bergamot-zh-Hans-en", dialog.Choices[0].Text, "first choice");
                Check.True(dialog.Choices[1].Text.StartsWith("ctranslate2 / opus-mt-zh-ja", StringComparison.Ordinal), "second choice");
                Check.Equal("bergamot-zh-Hans-en", dialog.Chosen().Id, "initial selection");
                dialog.Choices[1].PerformClick();
                Check.Equal("opus-mt-zh-ja", dialog.Chosen().Id, "OPUS-MT remains selectable");
            }
        }

        public static void DownloadCancelAndEscapeDownloadNothing()
        {
            using (var scope = new DownloadScope())
            {
                var ollama = scope.Ollama();
                var mtran = scope.Mtran();
                var distributor = scope.Distributor();
                var offers = ModelDownload.OffersFor("en", "ja");
                Check.Equal(4, offers.Count, "offers include OPUS-MT");
                Check.Equal("opus-mt-en-ja", offers[1].Id, "OPUS-MT offer while add-on is missing (after builtin)");
                lock (ollama.Log) ollama.Log.Clear();
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                var ended = new List<string>();
                foreach (var close in new[] { "cancel", "escape" })
                {
                    var dialog = controller.Offer(parent, offers, "No available engine", onEnd: (outcome, message) => ended.Add(outcome));
                    PumpFor(0.05);
                    if (close == "cancel") dialog.Cancel.PerformClick();
                    else PostMessage(dialog.Cancel.Handle, 0x0100, (IntPtr)Keys.Escape, IntPtr.Zero);  // 本物のキーと同じくメッセージループを通す
                    PumpFor(0.05);
                    Check.True(dialog.IsDisposed || !dialog.Visible, "closed by " + close);
                }
                PumpFor(0.2);
                Check.True(!controller.Active, "not active");
                Check.Equal("declined,declined", string.Join(",", ended), "declined");
                Check.Equal(0, ollama.Entries.Count, "nothing sent to Ollama");
                Check.True(!mtran.Entries.Any(e => e.Method == "POST"), "nothing to MTranServer");
                Check.Equal(0, distributor.Entries.Count, "nothing from the distributor");
            }
        }

        public static void DownloadShowsProgressThenRetries()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                var calls = new List<string>();
                controller.Run = FakeRun(calls);
                var retried = 0;
                var dialog = controller.Offer(parent, new List<DownloadOffer> { ModelDownload.OllamaOffer() }, "x", onSuccess: () => retried++);
                dialog.Download.PerformClick();
                Pump(() => retried == 1, what: "retried");
                Check.Equal("ollama", string.Join(",", calls), "calls");
                var progress = scope.Gui.Own(controller.Dialog);
                Check.Equal("done", progress.Detail.Text, "detail");
                Check.Equal("閉じる", progress.Button.Text, "close button");
                progress.Close();
            }
        }

        public static void DownloadFailureIsShownAndNoRetry()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                controller.Run = FakeRun(new List<string>(), "failed");
                var retried = 0;
                controller.Start(ModelDownload.OllamaOffer(), () => retried++);
                scope.Gui.Own(controller.Dialog);
                Pump(() => !controller.Active, what: "ended");
                Check.True(controller.Dialog.Detail.Text.Contains("ダウンロードに失敗しました: Ollama を起動してから再試行してください。"), controller.Dialog.Detail.Text);
                Check.Equal(0, retried, "no retry");
                controller.Dialog.Close();
            }
        }

        public static void DownloadStopButtonAndOneAtATime()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                var gate = new ManualResetEventSlim();
                var calls = new List<string>();
                controller.Run = FakeRun(calls, gate: gate);
                var states = new List<bool>();
                controller.StateChanged += states.Add;
                try
                {
                    Check.True(controller.Start(ModelDownload.OllamaOffer()), "started");
                    Check.True(!controller.Start(ModelDownload.OllamaOffer()), "second refused");
                    var busy = controller.Offer(parent, new List<DownloadOffer> { ModelDownload.OllamaOffer() });
                    Check.True(!busy.Download.Enabled, "download disabled while busy");
                    busy.Close();
                    var progress = scope.Gui.Own(controller.Dialog);
                    Check.Equal("中止", progress.Button.Text, "stop");
                    progress.Button.PerformClick();
                    Pump(() => !controller.Active, what: "stopped");
                    Check.Equal("中止しました。", progress.Detail.Text, "stopped text");
                    Check.Equal("True,False", string.Join(",", states), "states");
                    Check.Equal("ollama", string.Join(",", calls), "calls");
                    progress.Close();
                }
                finally { gate.Set(); }
            }
        }

        public static void DownloadSizesAbove2GibAreShown()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                var gate = new ManualResetEventSlim();
                controller.Run = FakeRun(new List<string>(), gate: gate);
                try
                {
                    controller.Start(ModelDownload.OllamaOffer());
                    var progress = scope.Gui.Own(controller.Dialog);
                    Pump(() => progress.Detail.Text.Contains("50 B"), what: "own progress");
                    progress.ShowProgress(3_300_000_000, 3_338_801_804);
                    Check.Equal("3.3 GB / 3.3 GB（98.8%）", progress.Detail.Text, "detail");
                    gate.Set();
                    Pump(() => !controller.Active, what: "ended");
                    progress.Close();
                }
                finally { gate.Set(); }
            }
        }

        public static void DownloadOpenConfirmFollowsTheDownloadState()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                var gate = new ManualResetEventSlim();
                controller.Run = FakeRun(new List<string>(), gate: gate);
                try
                {
                    var dialog = scope.Gui.Own(controller.Offer(parent, new List<DownloadOffer> { ModelDownload.OllamaOffer() }, "x"));
                    Check.True(dialog.Download.Enabled, "enabled");
                    controller.Start(ModelDownload.BuiltinOffer());
                    scope.Gui.Own(controller.Dialog);
                    Check.True(!dialog.Download.Enabled, "disabled while another runs");
                    Check.True(dialog.Note.Text.Contains("ほかのダウンロードが進行中"), dialog.Note.Text);
                    gate.Set();
                    Pump(() => !controller.Active, what: "ended");
                    Check.True(dialog.Download.Enabled, "enabled again");
                    controller.Dialog.Close();
                }
                finally { gate.Set(); }
            }
        }

        public static void DownloadProgressSurvivesTheWindowItWasStartedFrom()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                var gate = new ManualResetEventSlim();
                controller.Run = FakeRun(new List<string>(), gate: gate);
                try
                {
                    var storage = new Form { ShowInTaskbar = false };
                    storage.Show(parent);
                    controller.Start(ModelDownload.OllamaOffer());
                    var progress = controller.Dialog;
                    storage.Close();
                    storage.Dispose();
                    PumpFor(0.05);
                    Check.True(progress.Visible, "progress still shown");
                    progress.Button.PerformClick();  // 中止はまだ効く
                    Pump(() => !controller.Active, what: "stopped");
                    Check.Equal("中止しました。", progress.Detail.Text, "stopped");
                    progress.Close();
                    PumpFor(0.05);
                    Check.True(controller.Dialog == null && progress.IsDisposed, "disposed after its result was closed");
                }
                finally { gate.Set(); }
            }
        }

        public static void DownloadShutdownStopsARunningDownload()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                var gate = new ManualResetEventSlim();
                controller.Run = FakeRun(new List<string>(), gate: gate);
                try
                {
                    controller.Start(ModelDownload.OllamaOffer());
                    scope.Gui.Own(controller.Dialog);
                    controller.Shutdown(5);
                    Check.True(!controller.Worker.IsAlive, "worker ended");
                    Pump(() => !controller.Active, what: "ended");
                    controller.Dialog.Close();
                }
                finally { gate.Set(); }
            }
        }

        static StorageRow Row(string engine, string model, long? size, string error = null, string policy = "p", string digest = null, string folder = null) =>
            new StorageRow { Engine = engine, Model = model, Size = size, Error = error, Policy = policy, Digest = digest, Folder = folder };

        public static void StorageDialogHasDownloadButtonsForMissingRows()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var controller = new DownloadController(parent);
                var rows = new List<StorageRow>
                {
                    Row("builtin", Engines.BuiltinModel, null), Row(Engines.MtranEngine, Engines.MtranModel + " / en_ja", null),
                    Row(Engines.MtranEngine, Engines.MtranModel + " / ja_en", 10), Row("ollama", Engines.OllamaModel, null, "offline", ""),
                };
                ModelStorageDialog.LoadCatalog = () => rows;
                var dialog = scope.Gui.Own(new ModelStorageDialog(controller));
                dialog.Show(parent);
                Pump(() => !dialog.Busy, what: "loaded");
                Check.Equal("builtin,mtran:en_ja", string.Join(",", dialog.DownloadButtons.Select(c => c.Offer.Id).OrderBy(x => x, StringComparer.Ordinal)), "buttons");
                Check.True(dialog.DownloadButtons.All(c => c.Enabled), "enabled");
                controller.Active = true;
                dialog.Controls_();
                Check.True(!dialog.DownloadButtons.Any(c => c.Enabled), "disabled while downloading");
                controller.Active = false;
            }
        }

        public static void StorageOpenFolderButtonFollowsTheSelectedRow()
        {
            using (var scope = new DownloadScope())
            {
                var root = EnvScope.Current.Root;
                var builtin = Path.Combine(root, "builtin");
                var enJa = Path.Combine(root, "mtran", "en_ja");
                var ollamaDir = Path.Combine(root, "ollama");
                foreach (var folder in new[] { builtin, enJa, ollamaDir }) Directory.CreateDirectory(folder);
                var rows = new List<StorageRow>
                {
                    Row("builtin", Engines.BuiltinModel, 10, folder: builtin),
                    Row(Engines.MtranEngine, "default / en_ja", 20, folder: enJa),
                    Row(Engines.MtranEngine, "default / ja_en", null, folder: Path.Combine(root, "mtran", "ja_en")),
                    Row("ollama", Engines.OllamaModel, 30, policy: "", digest: "d", folder: ollamaDir),
                    Row(Engines.MtranEngine, "gone", 5, folder: Path.Combine(root, "gone")),
                };
                var opened = new List<string>();
                ModelStorageDialog.RevealFolder = path => { opened.Add(path); return true; };
                ModelStorageDialog.LoadCatalog = () => rows;
                var parent = Parent(scope);
                var dialog = scope.Gui.Own(new ModelStorageDialog(new DownloadController(parent)));
                dialog.Show(parent);
                Pump(() => !dialog.Busy, what: "loaded");
                var button = dialog.OpenFolder;
                Check.Equal("フォルダを開く", button.Text, "text");
                Check.True(!button.Enabled, "no row selected");
                Check.Equal("一覧でモデルを選択してください", dialog.OpenFolderTip, "tip");
                foreach (var (index, expected) in new[] { (0, builtin), (1, enJa), (3, ollamaDir) })
                {
                    dialog.SelectRow(index);
                    Check.True(button.Enabled, rows[index].Model);
                    Check.Equal(expected, dialog.OpenFolderTip, "tip " + index);
                    button.PerformClick();
                    Check.Equal(expected, opened.Last(), "opened " + index);
                }
                dialog.SelectRow(2);
                Check.True(!button.Enabled, "not downloaded");
                Check.Equal("このモデルはダウンロードされていません", dialog.OpenFolderTip, "not downloaded tip");
                dialog.SelectRow(4);
                Check.True(!button.Enabled, "gone");
                Check.True(dialog.OpenFolderTip.Contains("フォルダがありません"), dialog.OpenFolderTip);
                // 選んだ後に消えた：押したときに確かめ直し、開かずに理由を出す
                dialog.SelectRow(1);
                Directory.Delete(enJa);
                dialog.RevealSelected();
                Check.Equal(3, opened.Count, "not opened");
                Check.True(dialog.Status.Text.Contains("フォルダがありません"), dialog.Status.Text);
                Check.True(!button.Enabled, "disabled");
                // 削除のボタン：digest のある Ollama の行だけ
                dialog.SelectRow(3);
                Check.True(dialog.Remove.Enabled, "ollama deletable");
                dialog.SelectRow(0);
                Check.True(!dialog.Remove.Enabled, "builtin not deletable");
                ModelStorageDialog.RevealFolder = path => false;
                button.PerformClick();
                Check.True(dialog.Status.Text.Contains("フォルダを開けませんでした"), dialog.Status.Text);
                ModelStorageDialog.RevealFolder = path => { opened.Add(path); return true; };
                button.PerformClick();
                Check.Equal("", dialog.Status.Text, "old message cleared");
                dialog.Busy = true;
                dialog.Controls_();
                Check.True(!button.Enabled, "disabled while loading");
                dialog.Busy = false;
                // 確かめられないフォルダ（アクセス拒否など）は、例外を出さずに「無い」と扱う
                var exists = ModelStorage.FolderExists;
                ModelStorage.FolderExists = path => throw new UnauthorizedAccessException("denied");
                try
                {
                    dialog.Controls_();
                    Check.True(!button.Enabled, "unreadable folder");
                    Check.True(dialog.OpenFolderTip.Contains("フォルダがありません"), dialog.OpenFolderTip);
                }
                finally { ModelStorage.FolderExists = exists; }
            }
        }

        public static void StorageIncompleteBuiltinStillHasADownloadButton()
        {
            using (var scope = new DownloadScope())
            {
                scope.UseSmallFiles();
                Directory.CreateDirectory(scope.ModelDir);
                var row = Row("builtin", Engines.BuiltinModel, 700);
                File.WriteAllBytes(Path.Combine(scope.ModelDir, "lex.50.50.enja.s2t.bin"), new byte[700]);
                Check.Equal("builtin", ModelDownload.StorageOffer(row)?.Id, "partial");
                foreach (var (name, size) in SmallFiles) File.WriteAllBytes(Path.Combine(scope.ModelDir, name), new byte[size]);
                Check.True(ModelDownload.StorageOffer(Row("builtin", Engines.BuiltinModel, SmallFiles.Sum(f => f.Size))) == null, "complete");
            }
        }

        public static void Window409OffersDownloadThenRefreshesAndTranslatesAgain()
        {
            using (var scope = new DownloadScope())
            {
                var window = Window(scope.Gui);
                var requests = new List<(string Path, JsonObject Payload)>();
                window.SendRequest = (path, payload) => requests.Add((path, payload));
                window.Start();  // 待ち受ける（一覧の依頼は差し替えた先へ）
                Check.True(window.Server != null, "running");
                requests.Clear();
                window.Busy = false;
                window.ControlsState();
                Check.True(window.Translate.Enabled, "translate enabled without engines");
                window.Show();
                window.Source.Text = "Hello";
                window.Submit();
                Check.Equal(1, requests.Count, "one request");
                Check.Equal("/translate {\"source\": \"auto\", \"target\": \"ja\", \"text\": \"Hello\"}", requests[0].Path + " " + Show(requests[0].Payload), "request");
                var calls = new List<string>();
                window.Downloads.Run = FakeRun(calls);
                var payload = requests[0].Payload;
                window.Completed(window.Generation, "/translate", new JsonObject
                {
                    ["error"] = "No available engine for en to ja.", ["_payload"] = payload,
                    ["_offers"] = new List<DownloadOffer> { ModelDownload.OllamaOffer() },
                }, "HTTP 409 · No available engine");
                var dialog = Application.OpenForms.OfType<DownloadConfirmDialog>().Single(d => d.Visible);
                dialog.Download.PerformClick();
                Pump(() => !window.Downloads.Active && requests.Count == 2, what: "engines requested");
                Check.Equal("/engines", requests[1].Path + (requests[1].Payload == null ? "" : " payload"), "engines");
                window.Completed(window.Generation, "/engines", new JsonObject
                {
                    ["engines"] = new JsonObject
                    {
                        ["ollama"] = new List<object> { new JsonObject { ["model"] = Engines.OllamaModel, ["available"] = true, ["pairs"] = new List<object> { new List<object> { "en", "ja" } }, ["error"] = null } },
                    },
                }, "");
                Check.Equal("/translate " + Show(payload), requests[2].Path + " " + Show(requests[2].Payload), "translated again");
                scope.Gui.Own(window.Downloads.Dialog).Close();
                // サーバーを止める・一覧が戻らないと、もう一度は訳さない。依頼の途中で取得が終わったら、その依頼の後に一覧を更新する
                window.QueueRetry(payload);
                window.Stop();
                Check.True(window.PendingRetry == null, "dropped on stop");
                window.Start();
                requests.Clear();
                window.Busy = false;
                window.QueueRetry(payload);
                window.Completed(window.Generation, "/engines", null, "HTTP 500 · x");
                Check.True(window.PendingRetry == null, "dropped on failure");
                requests.Clear();
                window.Busy = true;
                window.DownloadEnded("ok", "done");
                Check.Equal(0, requests.Count, "waits for the running request");
                window.Completed(window.Generation, "/translate", new JsonObject { ["translation"] = "t" }, "");
                Check.Equal("/engines", string.Join(",", requests.Select(r => r.Path)), "then refreshes");
                window.Hide();
            }
        }

        /// <summary>ほかのアプリの依頼でモデルが無いときの文：言語名を入れた3行。言語が分からなければ言語名を出さない。中国語も同じ形。</summary>
        public static void ApiPromptIntroNamesTheLanguage()
        {
            const string jaTail = "\n以下のモデルをダウンロードしますか？\nダウンロード後に翻訳を行います。";
            const string enTail = "\nDownload the following model?\nThe text will be translated after the download.";
            using (I18n.Use("ja"))
            {
                Check.Equal("英語を検出しましたが、翻訳に使用できるモデルが見つかりません。" + jaTail, MainWindow.ApiPromptIntro("en"), "ja: en");
                Check.Equal("日本語を検出しましたが、翻訳に使用できるモデルが見つかりません。" + jaTail, MainWindow.ApiPromptIntro("ja"), "ja: ja");
                Check.Equal("中国語を検出しましたが、翻訳に使用できるモデルが見つかりません。" + jaTail, MainWindow.ApiPromptIntro("zh"), "ja: zh");
                Check.Equal("フランス語を検出しましたが、翻訳に使用できるモデルが見つかりません。" + jaTail, MainWindow.ApiPromptIntro("fr"), "ja: fr");
                Check.Equal("翻訳に使用できるモデルが見つかりません。" + jaTail, MainWindow.ApiPromptIntro(""), "ja: unknown");
                Check.Equal("翻訳に使用できるモデルが見つかりません。" + jaTail, MainWindow.ApiPromptIntro(null), "ja: null");
            }
            using (I18n.Use("en"))
            {
                Check.Equal("English text was detected, but no model is available for translation." + enTail, MainWindow.ApiPromptIntro("en"), "en: en");
                Check.Equal("Japanese text was detected, but no model is available for translation." + enTail, MainWindow.ApiPromptIntro("ja"), "en: ja");
                Check.Equal("Chinese text was detected, but no model is available for translation." + enTail, MainWindow.ApiPromptIntro("zh"), "en: zh");
                Check.Equal("French text was detected, but no model is available for translation." + enTail, MainWindow.ApiPromptIntro("fr"), "en: fr");
                Check.Equal("No model is available for translation." + enTail, MainWindow.ApiPromptIntro(""), "en: unknown");
            }
        }

        public static void WindowApiPromptAsksAndRemembersTheAnswer()
        {
            using (var scope = new DownloadScope())
            {
                TinyHonyakuRouter.Translation.Ollama.ExeFound = () => true;  // 入っているが止まっている Ollama：取得を勧める
                var window = Window(scope.Gui);
                Check.True(HttpApi.DownloadPrompt != null, "prompt set by the window");
                var request = new JsonObject { ["source"] = "auto", ["target"] = "ja", ["text"] = "Hello", ["engine"] = "ollama" };
                object answer = "none";
                var worker = new Thread(() => answer = window.ApiDownloadPrompt(request, "No available engine"));
                worker.Start();
                DownloadConfirmDialog dialog = null;
                Pump(() => (dialog = Application.OpenForms.OfType<DownloadConfirmDialog>().FirstOrDefault(d => d.Visible)) != null, what: "asked");
                Check.True(dialog.TopMost && dialog.Owner == null, "on top, without a parent");
                Check.True(Front.IsTopmost(dialog), "the window itself is always on top (WS_EX_TOPMOST)");
                Check.Equal("ollama", string.Join(",", dialog.Offers.Select(o => o.Id)), "offers");
                // 文は intro の3行だけ：「理由:」の行は出さない（同じことを繰り返すため）
                var texts = Descendants(dialog).OfType<Label>().Select(l => l.Text).ToList();
                Check.True(texts.Contains(MainWindow.ApiPromptIntro("en")), "the intro names the language: " + string.Join(" | ", texts));
                var reasonPrefix = I18n.Tr("download.reason", ("error", "")).Trim();
                Check.True(!texts.Any(t => t.StartsWith(reasonPrefix, StringComparison.Ordinal)), "no reason line");
                dialog.Cancel.PerformClick();
                Pump(() => !worker.IsAlive, what: "answered");
                Check.Equal(MainWindow.ApiDeclined, answer, "declined");
                // 断った後しばらくは聞き直さない
                Check.Equal(MainWindow.ApiDeclined, window.ApiDownloadPrompt(request, "No available engine"), "remembered");
                Check.True(!Application.OpenForms.OfType<DownloadConfirmDialog>().Any(d => d.Visible), "no dialog while remembered");
                // 利用者が押した「再試行」（ask）は、その間でも聞き直す。キャンセルすれば今までどおり断ったことになる
                bool Waiting(object value) => value is string text && text == "none";
                DownloadConfirmDialog AskAgain(Action<object> done)
                {
                    new Thread(() => done(window.ApiDownloadPrompt(request, "No available engine", ask: true))).Start();
                    DownloadConfirmDialog asked = null;
                    Pump(() => (asked = Application.OpenForms.OfType<DownloadConfirmDialog>().FirstOrDefault(d => d.Visible)) != null, what: "asked again");
                    Check.True(asked.TopMost && asked.Owner == null, "asked again: on top, without a parent");
                    Check.True(Front.IsTopmost(asked), "asked again: always on top (WS_EX_TOPMOST)");
                    return asked;
                }
                answer = "none";
                dialog = AskAgain(value => answer = value);
                // 開いている間に来た同じモデルの「再試行」は、新しいダイアログを作らず同じ答えを待つ
                object second = "none";
                new Thread(() => second = window.ApiDownloadPrompt(request, "No available engine", ask: true)).Start();
                Pump(() => window.ApiPromptsJoined == 1, what: "the second retry waits for the open dialog");
                PumpFor(0.1);
                Check.Equal(1, Application.OpenForms.OfType<DownloadConfirmDialog>().Count(d => d.Visible), "one dialog for the same model");
                dialog.Cancel.PerformClick();
                Pump(() => !Waiting(answer) && !Waiting(second), what: "answered again");
                Check.Equal(MainWindow.ApiDeclined, answer, "declined again");
                Check.Equal(MainWindow.ApiDeclined, second, "the waiting retry gets the same answer");
                // 「再試行」の後も、印の無い依頼は聞かない
                Check.Equal(MainWindow.ApiDeclined, window.ApiDownloadPrompt(request, "No available engine"), "remembered after the retry");
                Check.True(!Application.OpenForms.OfType<DownloadConfirmDialog>().Any(d => d.Visible), "no dialog after the retry");
                // 「再試行」で聞き直してダウンロードすれば true（もう一度訳す）
                var calls = new List<string>();
                window.Downloads.Run = FakeRun(calls);
                answer = "none";
                dialog = AskAgain(value => answer = value);
                dialog.Download.PerformClick();
                Pump(() => !Waiting(answer), what: "downloaded");
                Check.Equal(true, answer, "translate again after the download");
                Check.Equal("ollama", string.Join(",", calls), "downloaded the offer");
                if (window.Downloads.Dialog != null) scope.Gui.Own(window.Downloads.Dialog).Close();
                window.Shutdown();
                Check.True(HttpApi.DownloadPrompt == null, "removed on shutdown");
            }
        }

        /// <summary>ほかのアプリの依頼で出るウィンドウ（確認・進み具合）は、閉じるまでほかのウィンドウより手前にあり、
        /// 前に出せなければ点滅する。一番上の設定を外されても付け直す。画面の中の依頼（親あり）は今までどおり。</summary>
        public static void ExternalDownloadWindowsStayOnTop()
        {
            var interval = Front.CheckInterval;
            var isForeground = Front.IsForeground;
            Front.CheckInterval = 50;
            Front.IsForeground = form => false;  // ほかのアプリが前面にある（Windows が前に出すのを止めた）
            try
            {
                using (var scope = new DownloadScope())
                {
                    var parent = Parent(scope);
                    var controller = new DownloadController(parent);
                    var gate = new ManualResetEventSlim();
                    controller.Run = FakeRun(new List<string>(), "failed", gate);
                    var inside = controller.Offer(parent, new List<DownloadOffer> { ModelDownload.OllamaOffer() }, "x");
                    PumpFor(0.05);
                    Check.True(!Front.IsTopmost(inside), "a dialog with a parent is not always on top");
                    inside.Cancel.PerformClick();
                    PumpFor(0.05);
                    var flashes = Front.Flashes;
                    var dialog = scope.Gui.Own(controller.Offer(null, new List<DownloadOffer> { ModelDownload.OllamaOffer() }, "x"));
                    PumpFor(0.05);
                    Check.True(Front.IsTopmost(dialog), "confirm: always on top");
                    Check.True(dialog.ShowInTaskbar && dialog.Owner == null, "confirm: own taskbar button, no parent");
                    // 前面にできないので、点滅で知らせる
                    Check.True(Front.Flashes > flashes, "confirm: flashes when it cannot come to the foreground");
                    SetWindowPos(dialog.Handle, new IntPtr(-2), 0, 0, 0, 0, 0x13);  // HWND_NOTOPMOST（ほかのアプリなどが外した）
                    Check.True(!Front.IsTopmost(dialog), "cleared from outside");
                    Pump(() => Front.IsTopmost(dialog), 5, "confirm: always on top again");
                    dialog.Download.PerformClick();
                    Pump(() => controller.Dialog != null, what: "progress shown");
                    var progress = scope.Gui.Own(controller.Dialog);
                    Check.True(progress.External && Front.IsTopmost(progress), "progress: always on top");
                    flashes = Front.Flashes;
                    gate.Set();
                    Pump(() => !controller.Active, what: "ended");
                    Check.Equal("error", progress.Detail.Tag as string, "failure shown");
                    Check.True(Front.Flashes > flashes, "progress: flashes at the end");
                    Check.True(Front.IsTopmost(progress), "progress: still on top until closed");
                    progress.Close();
                    PumpFor(0.05);
                }
            }
            finally
            {
                Front.CheckInterval = interval;
                Front.IsForeground = isForeground;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

        public static void Quick409OffersADownloadAndTranslatesAgain()
        {
            using (var scope = new DownloadScope())
            {
                var quick = new QuickTranslator(Invoker(scope.Gui));
                var answers = new[]
                {
                    (409, new JsonObject { ["error"] = "No available engine for en to ja." }),
                    (200, new JsonObject { ["translation"] = "こんにちは", ["engine"] = "ollama", ["model"] = Engines.OllamaModel, ["source"] = "en", ["cached"] = false }),
                };
                var requests = new List<JsonObject>();
                quick.Translate = request => { lock (requests) { requests.Add(request); return answers[requests.Count - 1]; } };
                quick.FindOffers = (source, target, text) => source == "en" && target == "ja" ? new List<DownloadOffer> { ModelDownload.OllamaOffer() } : new List<DownloadOffer>();
                var offered = new List<(List<DownloadOffer> Offers, string Reason, Action Retry)>();
                quick.OfferHandler = (offers, reason, retry) => offered.Add((offers, reason, retry));
                quick.ReadClipboard = () => "Hello";
                quick.FromClipboard();
                Pump(() => offered.Count > 0, what: "offered");
                Check.Equal("ollama", string.Join(",", offered[0].Offers.Select(o => o.Id)), "offers");
                Check.Equal("No available engine for en to ja.", offered[0].Reason, "reason");
                Check.Equal(1, requests.Count, "one request");
                offered[0].Retry();
                Pump(() => quick.Popup != null && quick.Popup.Visible && quick.Popup.ShowsText, what: "translated again");
                scope.Gui.Own(quick.Popup);
                Check.Equal("こんにちは", quick.Popup.Body.Text, "text");
                Check.Equal("Hello,Hello", string.Join(",", requests.Select(r => r["text"])), "same text twice");
            }
        }

        // ---- モデル管理（test_model_storage.py）

        public static void StorageSeparatesZeroMissingAndFailed()
        {
            using (var scope = new DownloadScope())
            {
                var root = EnvScope.Current.Root;
                var builtin = Path.Combine(root, "store", "en_ja");
                Directory.CreateDirectory(builtin);
                File.WriteAllBytes(Path.Combine(builtin, Engines.BuiltinFiles[0].Name), new byte[0]);
                File.WriteAllBytes(Path.Combine(builtin, "model.onnx"), Encoding.ASCII.GetBytes("mtran"));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", builtin);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", Path.Combine(root, "store"));
                var rows = ModelStorage.Catalog();
                StorageRow Find(string model) => rows.Single(r => r.Model.EndsWith(model));
                Check.Equal(0L, rows[0].Size, "builtin zero");
                Check.Equal(5L, Find("en_ja").Size, "en_ja");
                Check.True(Find("ja_en").Size == null && Find("ja_en").Error == null, "ja_en missing");
                // Ollama が動いていないのは失敗ではない（「取得失敗」と出さない）
                var ollama = Find(Engines.OllamaModel);
                Check.True(ollama.Error == null && ollama.SizeUnknown && ollama.Unavailable == "未インストール", "ollama not installed");
            }
        }

        public static void StorageEachRowNamesItsFolder()
        {
            using (var scope = new DownloadScope())
            {
                var root = EnvScope.Current.Root;
                string builtinDir = Path.Combine(root, "bergamot"), mtranDir = Path.Combine(root, "mtran2"), ollamaDir = Path.Combine(root, "ollama");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", builtinDir);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", mtranDir);
                var previous = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
                Environment.SetEnvironmentVariable("OLLAMA_MODELS", ollamaDir);
                try
                {
                    var rows = ModelStorage.Catalog();
                    // この PC だけで済む builtin・ctranslate2 が先、MTranServer・Ollama が後
                    var expected = new[] { builtinDir }
                        .Concat(BergamotModels.Languages.OrderBy(c => c, StringComparer.Ordinal).Select(c => AppEnv.OpusFolder("bergamot-" + c + "-en")))
                        .Concat(new[] { OpusRuntime.Folder })
                        .Concat(OpusModels.All.Select(m => AppEnv.OpusFolder(m.Name)))
                        .Concat(new[] { Path.Combine(mtranDir, "en_ja"), Path.Combine(mtranDir, "ja_en"), ollamaDir });
                    Check.Equal(string.Join("\n", expected), string.Join("\n", rows.Select(r => r.Folder)), "folders");
                    Environment.SetEnvironmentVariable("OLLAMA_MODELS", null);
                    Check.Equal(Path.Combine(AppEnv.Home, ".ollama", "models"), ModelStorage.OllamaModelDir, "default ollama folder");
                }
                finally { Environment.SetEnvironmentVariable("OLLAMA_MODELS", previous); }
            }
        }

        public static void StorageBuiltinFolderFollowsMtranserver()
        {
            using (new DownloadScope())
            {
                var root = EnvScope.Current.Root;
                var mtran = Path.Combine(root, "mtran3", "models");
                var ownRoot = Path.Combine(root, "own");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", null);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", mtran);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OPUS_MT_DIR", ownRoot);
                var own = Path.Combine(ownRoot, Engines.BuiltinModel);
                void Fill(string folder)
                {
                    Directory.CreateDirectory(folder);
                    foreach (var (name, size) in Engines.BuiltinFiles)
                        using (var stream = File.Create(Path.Combine(folder, name))) stream.SetLength(size);
                }
                Check.Equal(own, Engines.BuiltinDir(), "no MTranServer");
                Fill(own);
                Directory.CreateDirectory(mtran);
                Check.Equal(own, Engines.BuiltinDir(), "complete files stay");
                foreach (var (name, _) in Engines.BuiltinFiles) File.Delete(Path.Combine(own, name));
                Check.Equal(own, Engines.BuiltinDir(), "model folder alone is not MTranServer");
                Directory.CreateDirectory(Path.Combine(root, "mtran3", "server"));
                Check.Equal(Path.Combine(mtran, "en_ja"), Engines.BuiltinDir(), "MTranServer installed");
                Directory.Delete(Path.Combine(root, "mtran3", "server"));
                Directory.CreateDirectory(Path.Combine(mtran, "ja_en"));
                File.WriteAllText(Path.Combine(mtran, "ja_en", "manifest.json"), "{}");
                Check.Equal(Path.Combine(mtran, "en_ja"), Engines.BuiltinDir(), "a model MTranServer downloaded");
                Fill(Path.Combine(mtran, "en_ja"));
                Check.Equal(Path.Combine(mtran, "en_ja"), Engines.BuiltinDir(), "complete there");
                foreach (var (name, _) in Engines.BuiltinFiles) File.Delete(Path.Combine(mtran, "en_ja", name));
                Directory.CreateDirectory(own);
                var first = Engines.BuiltinFiles[0].Name;
                File.WriteAllText(Path.Combine(own, $".{first}.abc123.part"), "part");
                Check.Equal(own, Engines.BuiltinDir(), "partial download continues in the own folder");
                File.Delete(Path.Combine(own, $".{first}.abc123.part"));
                Check.Equal(Path.Combine(mtran, "en_ja"), Engines.BuiltinDir(), "nothing started any more");
                File.WriteAllText(Path.Combine(own, first), "part");
                Check.Equal(own, Engines.BuiltinDir(), "a file in the own folder");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", Path.Combine(root, "fixed"));
                Check.Equal(Path.Combine(root, "fixed"), Engines.BuiltinDir(), "fixed");
            }
        }

        public static void StorageBuiltinRowIsSharedOnlyInTheMtranserverFolder()
        {
            using (new DownloadScope())
            {
                var root = EnvScope.Current.Root;
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", null);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", Path.Combine(root, "mtran"));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OPUS_MT_DIR", Path.Combine(root, "own"));
                var own = ModelStorage.Catalog()[0];
                Directory.CreateDirectory(Path.Combine(root, "server"));
                var shared = ModelStorage.Catalog()[0];
                Check.Equal(Path.Combine(root, "own", "bergamot-en-ja") + "|", own.Folder + "|" + own.Policy, "own");
                Check.Equal(Path.Combine(root, "mtran", "en_ja") + "|共有フォルダーのモデル", shared.Folder + "|" + shared.Policy, "shared");
            }
        }

        /// <summary>/api/tags・/api/ps・/api/delete に、順に決めた答えを返す模擬の Ollama。</summary>
        static MockServer OllamaAnswers(DownloadScope scope, params object[] answers)
        {
            var index = 0;
            var server = scope.Server((method, path, body, stream) =>
            {
                var answer = answers[Math.Min(Interlocked.Increment(ref index) - 1, answers.Length - 1)];
                if (answer is Exception) { MockServer.Reply(stream, 500, new JsonObject { ["error"] = "offline" }); return; }
                if (method == "DELETE") { MockServer.Head(stream, 200, "application/json", 0); return; }
                MockServer.Reply(stream, 200, answer);
            });
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", server.Port.ToString());
            return server;
        }

        static JsonObject Models(params JsonObject[] models) => new JsonObject { ["models"] = models.Cast<object>().ToList() };

        public static void StorageOnlyTheConfirmedOllamaTagCanBeDeleted()
        {
            using (var scope = new DownloadScope())
            {
                JsonObject Tag() => new JsonObject { ["name"] = Engines.OllamaModel, ["size"] = 4096, ["digest"] = "same" };
                JsonObject Peer() => new JsonObject { ["name"] = "other:latest", ["size"] = 4096, ["digest"] = "same" };
                var server = OllamaAnswers(scope, Models(Tag(), Peer()), Models(Tag(), Peer()), Models(), new JsonObject(), Models(Peer()));
                Check.Equal(4096L, ModelStorage.Catalog().First(r => r.Engine == "ollama").Size, "listed");
                foreach (var (engine, model) in new[] { ("builtin", Engines.BuiltinModel), ("ollama", "other:latest"), (Engines.MtranEngine, "../../outside") })
                    Check.Throws<InvalidOperationException>(() => Ollama.Delete(engine, model, "same"), "refused " + model);
                Ollama.Delete("ollama", Engines.OllamaModel, "same");
                var last = server.Entries.Last();
                Check.Equal("DELETE /api/delete {\"model\": \"" + Engines.OllamaModel + "\"}", $"{last.Method} {last.Path} {Json.Serialize(Json.Parse(Encoding.UTF8.GetString(last.Body)), false)}", "delete call");
                Check.True(ModelStorage.Catalog().First(r => r.Engine == "ollama").Size == null, "gone");
            }
        }

        public static void StorageReplacedLoadedOrUnverifiableModelIsProtected()
        {
            foreach (var (digest, running, reason) in new[]
            {
                ("old", Models(), "変更"),
                ("same", Models(new JsonObject { ["name"] = Engines.OllamaModel, ["digest"] = "different" }), "使用中"),
                ("same", Models(new JsonObject { ["name"] = "alias:latest", ["digest"] = "same" }), "使用中"),
                ("same", Models(new JsonObject { ["name"] = "alias:latest" }), "確認できません"),
            })
            {
                using (var scope = new DownloadScope())
                {
                    var server = OllamaAnswers(scope, Models(new JsonObject { ["name"] = Engines.OllamaModel, ["digest"] = "same" }), running);
                    Raises<InvalidOperationException>(() => Ollama.Delete("ollama", Engines.OllamaModel, digest), reason);
                    Check.True(server.Entries.All(e => e.Path != "/api/delete"), "not deleted: " + reason);
                }
            }
        }

        public static void StorageTranslationBlocksDeleteBeforeOllamaIsChecked()
        {
            using (var scope = new DownloadScope())
            {
                var entered = new ManualResetEventSlim();
                var release = new ManualResetEventSlim();
                var server = scope.Server((method, path, body, stream) =>
                {
                    if (path == "/api/tags") { MockServer.Reply(stream, 200, Models(new JsonObject { ["name"] = Engines.OllamaModel })); return; }
                    entered.Set();
                    release.Wait(5000);
                    MockServer.Reply(stream, 200, new JsonObject { ["message"] = new JsonObject { ["content"] = "訳" } });
                });
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", server.Port.ToString());
                int status = 0;
                var worker = new Thread(() => status = Ollama.Translate("en", "ja", "Hello", null).Item1);
                worker.Start();
                try
                {
                    Check.True(entered.Wait(5000), "translating");
                    Raises<InvalidOperationException>(() => Ollama.Delete("ollama", Engines.OllamaModel, "same"), "TinyHonyakuRouter で");
                    Check.Equal(1, server.Entries.Count(e => e.Path != "/api/tags"), "no other Ollama call");
                }
                finally
                {
                    release.Set();
                    worker.Join(5000);
                }
                Check.Equal(200, status, "translated");
            }
        }

        static int ClosedPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        public static void OffersSkipEnginesThatAreNotInstalled()
        {
            using (var scope = new DownloadScope())
            {
                string Ids(List<DownloadOffer> offers) => string.Join(",", offers.Select(o => o.Id));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", ClosedPort().ToString());
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_URL", $"http://127.0.0.1:{ClosedPort()}");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", scope.MtranDir);
                // どちらも入っていない：選択肢に出さない
                Check.Equal("builtin,opus-mt-en-ja", Ids(ModelDownload.OffersFor("en", "ja")), "neither installed");
                Check.Equal("opus-mt-ja-en", Ids(ModelDownload.OffersFor("ja", "en")), "ja→en neither installed");
                Check.Equal("", Ids(ModelDownload.OffersFor("en", "ja", "ollama")), "named ollama not installed");
                // Ollama の exe がある（止まっている）：出す。承認の後に起動を頼む
                TinyHonyakuRouter.Translation.Ollama.ExeFound = () => true;
                Check.Equal("builtin,opus-mt-en-ja,ollama", Ids(ModelDownload.OffersFor("en", "ja")), "ollama exe found");
                // MTranServer が動いたことがある（モデルフォルダの隣の server）：止まっていても出す
                Directory.CreateDirectory(Path.Combine(EnvScope.Current.Root, "server"));
                Check.Equal("builtin,opus-mt-en-ja,mtran:en_ja,ollama", Ids(ModelDownload.OffersFor("en", "ja")), "mtran installed");
            }
        }

        public static void StorageShowsEnginesThatAreNotInstalledOrRunning()
        {
            using (var scope = new DownloadScope())
            {
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", ClosedPort().ToString());
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_URL", $"http://127.0.0.1:{ClosedPort()}");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", scope.MtranDir);
                string States() => string.Join(",", ModelStorage.Catalog().Where(r => r.Engine == Engines.MtranEngine || r.Engine == "ollama")
                    .Select(r => (r.Unavailable ?? "") + (ModelDownload.StorageOffer(r) == null ? "" : "+button")));
                Check.Equal("未インストール,未インストール,未インストール", States(), "not installed");
                TinyHonyakuRouter.Translation.Ollama.ExeFound = () => true;
                Directory.CreateDirectory(Path.Combine(EnvScope.Current.Root, "server"));
                Check.Equal("停止中,停止中,停止中", States(), "not running");
                scope.Mtran();
                scope.Ollama();
                Check.Equal("+button,+button,+button", States(), "running");
                // Ollama が答えたが一覧が読めない：本当の失敗なので「取得失敗」のまま
                var broken = scope.Server((method, path, body, stream) => MockServer.Reply(stream, 500, new JsonObject { ["error"] = "x" }));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OLLAMA_PORT", broken.Port.ToString());
                var row = ModelStorage.Catalog().Single(r => r.Engine == "ollama");
                Check.True(!string.IsNullOrEmpty(row.Error) && row.Unavailable == null && !row.SizeUnknown, "ollama error");
            }
        }

        public static void StorageDialogShowsTheStateInsteadOfAButton()
        {
            using (var scope = new DownloadScope())
            {
                var parent = Parent(scope);
                var rows = new List<StorageRow>
                {
                    new StorageRow { Engine = Engines.MtranEngine, Model = "default / en_ja", Unavailable = "未インストール", UnavailableTip = "tip" },
                    new StorageRow { Engine = "ollama", Model = Engines.OllamaModel, SizeUnknown = true, Unavailable = "停止中", UnavailableTip = "tip2" },
                };
                ModelStorageDialog.LoadCatalog = () => rows;
                var dialog = scope.Gui.Own(new ModelStorageDialog(new DownloadController(parent)));
                dialog.Show(parent);
                Pump(() => !dialog.Busy, what: "loaded");
                Check.Equal(0, dialog.DownloadButtons.Count, "no buttons");
                Check.Equal("未ダウンロード|未インストール|tip", $"{dialog.Table.Rows[0].Cells[2].Value}|{dialog.Table.Rows[0].Cells[4].Value}|{dialog.Table.Rows[0].Cells[4].ToolTipText}", "mtran");
                Check.Equal("—|停止中|tip2", $"{dialog.Table.Rows[1].Cells[2].Value}|{dialog.Table.Rows[1].Cells[4].Value}|{dialog.Table.Rows[1].Cells[2].ToolTipText}", "ollama");
            }
        }

        public static void StorageBuiltinCanBeDeletedOnlyFromTheOwnFolder()
        {
            using (var scope = new DownloadScope())
            {
                scope.UseSmallFiles();
                var root = EnvScope.Current.Root;
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", null);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", Path.Combine(root, "mtran"));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OPUS_MT_DIR", Path.Combine(root, "own"));
                var own = Path.Combine(root, "own", Engines.BuiltinModel);
                Directory.CreateDirectory(own);
                foreach (var (name, size) in SmallFiles) File.WriteAllBytes(Path.Combine(own, name), new byte[size]);
                File.WriteAllText(Path.Combine(own, $".{SmallFiles[0].Name}.abc123.part"), "part");
                File.WriteAllText(Path.Combine(own, "keep.txt"), "not ours");
                var row = ModelStorage.Catalog()[0];
                Check.True(row.Deletable && row.Policy == "削除対象", "own folder is deletable");
                ModelStorage.DeleteBuiltin(row);
                Check.Equal("keep.txt", string.Join(",", Directory.GetFiles(own).Select(Path.GetFileName)), "only builtin files removed");
                File.Delete(Path.Combine(own, "keep.txt"));
                foreach (var (name, size) in SmallFiles) File.WriteAllBytes(Path.Combine(own, name), new byte[size]);
                ModelStorage.DeleteBuiltin(ModelStorage.Catalog()[0]);
                Check.True(!Directory.Exists(own), "empty folder removed");
                Check.True(ModelStorage.Catalog()[0].Size == null && !ModelStorage.Catalog()[0].Deletable, "not downloaded");
                // MTranServer と共有するフォルダ・指定したフォルダは消さない
                var shared = Path.Combine(root, "mtran", "en_ja");
                Directory.CreateDirectory(shared);
                foreach (var (name, size) in SmallFiles) File.WriteAllBytes(Path.Combine(shared, name), new byte[size]);
                row = ModelStorage.Catalog()[0];
                Check.True(row.Folder == shared && !row.Deletable, "shared not deletable");
                Check.Throws<InvalidOperationException>(() => ModelStorage.DeleteBuiltin(row), "shared refused");
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", shared);
                Check.True(!ModelStorage.Catalog()[0].Deletable, "fixed folder not deletable");
                Check.Equal(SmallFiles.Length, Directory.GetFiles(shared).Length, "shared files kept");
            }
        }

        public static void StorageDialogDeletesBuiltin()
        {
            using (var scope = new DownloadScope())
            {
                scope.UseSmallFiles();
                var root = EnvScope.Current.Root;
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_BERGAMOT_DIR", null);
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_MTRAN_MODEL_DIR", Path.Combine(root, "mtran"));
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OPUS_MT_DIR", Path.Combine(root, "own"));
                var own = Path.Combine(root, "own", Engines.BuiltinModel);
                Directory.CreateDirectory(own);
                foreach (var (name, size) in SmallFiles) File.WriteAllBytes(Path.Combine(own, name), new byte[size]);
                var parent = Parent(scope);
                ModelStorageDialog.LoadCatalog = ModelStorage.Catalog;
                var dialog = scope.Gui.Own(new ModelStorageDialog(new DownloadController(parent)));
                dialog.Show(parent);
                Pump(() => !dialog.Busy, what: "loaded", seconds: 20);
                dialog.SelectRow(0);
                Check.True(dialog.Remove.Enabled, "builtin deletable");
                dialog.Load_(dialog.Selected);
                Pump(() => !dialog.Busy, what: "deleted", seconds: 20);
                Check.Equal("bergamot-en-ja を削除しました。", dialog.Status.Text, "message");
                Check.True(!Directory.Exists(own), "folder removed");
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        // ---- 二重起動（test_single_instance.py の残り）

        public static void SingleInstanceServerNameUsesPort()
        {
            Check.Equal("TinyHonyakuRouter-8766", SingleInstance.ServerName(AppEnv.ApiPort), "name");
        }
    }
}
