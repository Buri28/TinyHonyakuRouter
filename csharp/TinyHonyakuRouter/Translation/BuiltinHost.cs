// builtin（Bergamot。英→日と〇〇語→英）と言語の判定（CLD2）：見えない WebView2 の中の WebWorker で、Node.js 版と同じ wasm と JS を動かす。
// 試作（DESIGN.md の「試作の結果」）の作りを使う。WebView2 は起動したまま持ち、最後の依頼から一定時間（既定 5 分）使われなければ
// 閉じて解放し、次の依頼で作り直す。WebView2 は画面のスレッドでしか扱えないので、依頼のスレッドから画面のスレッドへ渡す。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Translation
{
    sealed class BuiltinHost
    {
        public static BuiltinHost Instance { get; private set; }

        /// <summary>Python 版の subprocess.run(timeout=120) と同じ上限（1回の呼び出しごと）。</summary>
        public static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);
        /// <summary>言語の判定を待つ長さ（WebView2 の起動・ほかの訳の待ちも含む）。過ぎたら英語として扱う（英語の依頼を長く止めない）。</summary>
        public static TimeSpan DetectLimit = TimeSpan.FromSeconds(15);
        /// <summary>判定に失敗・時間切れになったら、この間は CLD2 を使わない（依頼ごとに同じだけ待たせない）。</summary>
        public static readonly TimeSpan DetectPause = TimeSpan.FromSeconds(60);
        DateTime detectPausedUntil = DateTime.MinValue;
        static readonly string[] Assets =
        {
            "host.html", "host.js", "translator-worker.js", "bergamot-translator-worker.js", "bergamot-translator-worker.wasm",
            "cld2.js", "cld2.wasm",
        };
        static string runtimeVersion;

        readonly Control owner;
        readonly Timer idle = new Timer();
        // 画面のスレッドの中で、起動・訳・閉じるを1件ずつにする（時間切れで依頼側が先に終わっても、次の依頼が
        // 2つ目の WebView2 を作り始めないように）。
        readonly System.Threading.SemaphoreSlim gate = new System.Threading.SemaphoreSlim(1, 1);
        BergamotEngine engine;
        Task closing = Task.CompletedTask;
        bool busy;

        BuiltinHost(Control owner)
        {
            this.owner = owner;
            idle.Tick += async (s, e) =>
            {
                idle.Stop();
                if (busy || engine == null || !gate.Wait(0)) return;
                try
                {
                    Log.Write("builtin: closing WebView2 after the idle time");
                    await CloseEngineAsync();
                }
                finally { gate.Release(); }
            };
        }

        /// <summary>画面のスレッドで1回だけ呼ぶ。owner は WebView2 の親になる（表示しない）ウィンドウ。</summary>
        public static void Initialize(Control owner) => Instance = new BuiltinHost(owner);

        public static string AssetsFolder => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bergamot");

        /// <summary>Bergamot を動かせないときの理由（WebView2 ランタイムが無い・worker のファイルが無い）。動かせれば null。</summary>
        public static string RuntimeProblem()
        {
            if (!Assets.All(name => File.Exists(Path.Combine(AssetsFolder, name))))
                return "Bergamot worker files are missing next to the exe";
            if (runtimeVersion != null) return null;
            try
            {
                runtimeVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
                return string.IsNullOrEmpty(runtimeVersion) ? "WebView2 Runtime is not installed" : null;
            }
            catch (Exception error) when (error is WebView2RuntimeNotFoundException || error is DllNotFoundException
                                          || error is BadImageFormatException || error is FileNotFoundException)
            {
                runtimeVersion = null;
                return "WebView2 Runtime is not available: " + error.Message;
            }
        }

        /// <summary>依頼のスレッドから呼ぶ。訳文（前後の空白はそのまま）を返し、失敗したら例外。</summary>
        public string Translate(BergamotLoad model, string text)
        {
            if (owner.IsDisposed || !owner.IsHandleCreated) throw new InvalidOperationException("The app is closing");
            return Wait(() => TranslateOnUiAsync(model, text), TimeSpan.FromTicks(Limit.Ticks * 3 + TimeSpan.FromSeconds(15).Ticks),
                        "Bergamot did not answer");
        }

        /// <summary>CLD2 で文の言語を判定する（依頼のスレッドから呼ぶ）。画面のスレッドから呼んだとき・動かせないとき・失敗したときは null
        /// （呼ぶ側は今までどおり英語として扱う）。</summary>
        public Cld2Guess Detect(string text)
        {
            if (owner.IsDisposed || !owner.IsHandleCreated || !owner.InvokeRequired || RuntimeProblem() != null) return null;
            if (DateTime.UtcNow < detectPausedUntil) return null;
            try
            {
                var reply = Wait(() => DetectOnUiAsync(text), DetectLimit, "CLD2 did not answer");
                return Cld2Guess.FromJson(reply);
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                detectPausedUntil = DateTime.UtcNow + DetectPause;
                Log.Write("cld2: " + Log.Describe(error) + $" (not used for {DetectPause.TotalSeconds:F0} s)");
                return null;
            }
        }

        T Wait<T>(Func<Task<T>> work, TimeSpan limit, string timeout)
        {
            var result = new TaskCompletionSource<T>();
            owner.BeginInvoke(new Action(async () =>
            {
                try { result.TrySetResult(await work()); }
                catch (Exception error) { result.TrySetException(error); }
            }));
            // 起動・読み込み・訳のそれぞれに Limit があるので、全体はその合計より少し長く待つ。
            if (!result.Task.Wait(limit)) throw new TimeoutException(timeout);
            return result.Task.GetAwaiter().GetResult();
        }

        /// <summary>Bergamot に渡す前に改行を \n にそろえる（\r\n・\r）。Windows のクリップボードの文で空行が増えないように。</summary>
        public static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n").Replace("\r", "\n");

        /// <summary>画面のスレッドで、WebView2 が無ければ起動して work を動かす。止まった・答えない WebView2 は作り直す。</summary>
        async Task<T> RunOnUiAsync<T>(Func<BergamotEngine, Task<T>> work)
        {
            idle.Stop();
            await gate.WaitAsync();
            busy = true;
            try
            {
                if (engine == null)
                {
                    await closing;
                    var started = new BergamotEngine();
                    try
                    {
                        Directory.CreateDirectory(AppEnv.WebView2Dir);
                        await started.StartAsync(owner.Handle, AssetsFolder, AppEnv.WebView2Dir);
                    }
                    catch
                    {
                        started.Close();
                        throw;
                    }
                    engine = started;
                    Log.Write("builtin: WebView2 " + started.BrowserVersion + " started");
                }
                try
                {
                    return await work(engine);
                }
                catch
                {
                    await CloseEngineAsync();
                    throw;
                }
            }
            finally
            {
                busy = false;
                gate.Release();
                idle.Interval = (int)Math.Max(1000, Math.Min(int.MaxValue, AppEnv.BuiltinIdleSeconds * 1000));
                idle.Start();
            }
        }

        Task<string> TranslateOnUiAsync(BergamotLoad model, string text) => RunOnUiAsync(async started =>
        {
            await started.EnsureModelAsync(model);
            return await started.TranslateAsync(model.From, model.To, NormalizeNewlines(text));
        });

        Task<JsonObject> DetectOnUiAsync(string text) => RunOnUiAsync(started => started.DetectAsync(text));

        /// <summary>WebView2 が開いているか（試験・状態の表示に使う）。</summary>
        public bool Running => engine != null;

        Task CloseEngineAsync()
        {
            var old = engine;
            engine = null;
            if (old == null) return closing;
            closing = old.CloseAsync();
            return closing;
        }

        /// <summary>終了のとき（画面のスレッドで呼ぶ）。</summary>
        public void Shutdown()
        {
            idle.Stop();
            engine?.Close();
            engine = null;
        }
    }

    /// <summary>見えない WebView2 の中の Bergamot を呼ぶ部品（試作の BergamotEngine と同じ作り）。</summary>
    sealed class BergamotEngine
    {
        readonly Dictionary<int, TaskCompletionSource<JsonObject>> pending = new Dictionary<int, TaskCompletionSource<JsonObject>>();
        readonly TaskCompletionSource<bool> ready = new TaskCompletionSource<bool>();
        readonly TaskCompletionSource<bool> exited = new TaskCompletionSource<bool>();
        CoreWebView2Environment environment;
        CoreWebView2Controller controller;
        int nextId = 1;
        string failure;
        bool closed;

        public string BrowserVersion => environment?.BrowserVersionString;

        /// <summary>同時に読み込んでおく翻訳方向の数。超えたら長く使っていないものを解放する（1方向 50〜250 MB 程度のメモリ）。</summary>
        public const int MaxModels = 3;
        // 読み込んだ方向（"from-to"）→ 読み込んだときのフォルダとファイルの印。新しい順。
        readonly List<(string Key, string Signature)> models = new List<(string, string)>();
        // https://model.thr/<名前>/<ファイル名> で渡すモデルのファイル（読み込みの間だけ）。名前は読み込むたびに新しくする。ここに無いものは 404。
        // 仮想ホストの割り当て（SetVirtualHostNameToFolderMapping）は開いた後のページには効かないため、C# が直接返す。
        readonly Dictionary<string, (string Folder, HashSet<string> Files)> served = new Dictionary<string, (string, HashSet<string>)>();
        int nextToken = 1;
        const string ModelHost = "model.thr";
        const string PageOrigin = "https://bergamot.thr";

        public async Task StartAsync(IntPtr parent, string assets, string userData)
        {
            environment = await WithLimit(CoreWebView2Environment.CreateAsync(null, userData));
            environment.BrowserProcessExited += (s, e) => exited.TrySetResult(true);
            var creating = environment.CreateCoreWebView2ControllerAsync(parent);
            try { controller = await WithLimit(creating); }
            catch (TimeoutException)
            {
                // 後からできたものは閉じる（誰も持たない WebView2 を残さない）。
                _ = creating.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) t.Result.Close(); },
                                      TaskScheduler.FromCurrentSynchronizationContext());
                throw;
            }
            if (closed)
            {
                controller.Close();
                controller = null;
                throw new InvalidOperationException("WebView2 was closed");
            }
            controller.IsVisible = false;
            var web = controller.CoreWebView2;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.IsStatusBarEnabled = false;
            web.SetVirtualHostNameToFolderMapping("bergamot.thr", assets, CoreWebView2HostResourceAccessKind.Deny);
            web.AddWebResourceRequestedFilter("https://" + ModelHost + "/*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += OnModelRequest;
            web.NewWindowRequested += (s, e) => e.Handled = true;
            web.WebMessageReceived += OnMessage;
            web.NavigationCompleted += (s, e) =>
            {
                if (!e.IsSuccess) FailAll("Could not open host.html: " + e.WebErrorStatus);
            };
            web.ProcessFailed += (s, e) => FailAll("A WebView2 process stopped: " + e.ProcessFailedKind);
            web.Navigate("https://bergamot.thr/host.html");
            await WithLimit(ready.Task);
        }

        /// <summary>モデルのファイルを返す（served にある名前とファイルだけ）。ページ（bergamot.thr）からの cross-origin の fetch なので
        /// Access-Control-Allow-Origin を付ける。ファイルは読み切ってから渡す（開いたままにして削除を妨げない）。</summary>
        void OnModelRequest(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            var headers = "Access-Control-Allow-Origin: " + PageOrigin;
            try
            {
                var uri = new Uri(e.Request.Uri);
                var parts = uri.AbsolutePath.TrimStart('/').Split('/');
                var name = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : null;
                if (e.Request.Method == "GET" && name != null && served.TryGetValue(parts[0], out var entry) && entry.Files.Contains(name))
                {
                    var bytes = File.ReadAllBytes(Path.Combine(entry.Folder, name));
                    e.Response = environment.CreateWebResourceResponse(new MemoryStream(bytes, false), 200, "OK",
                        headers + "\r\nContent-Type: application/octet-stream");
                    return;
                }
                e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", headers);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is UriFormatException)
            {
                Log.Write("builtin: " + error.Message);
                e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", headers);
            }
        }

        void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            JsonObject message;
            try { message = Json.Parse(e.WebMessageAsJson) as JsonObject; }
            catch (JsonException) { return; }
            if (message == null || !(message.Get("id") is JsonNumber number) || !number.TryGetInt64(out var id)) return;
            if (id == 0)
            {
                if (message.ContainsKey("ready")) ready.TrySetResult(true);
                else FailAll(message.Get("error") as string ?? "worker error");  // worker の error：待っている呼び出しを全て終える
                return;
            }
            if (pending.TryGetValue((int)id, out var call))
            {
                pending.Remove((int)id);
                call.TrySetResult(message);
            }
        }

        void FailAll(string reason)
        {
            failure = reason;
            var error = new InvalidOperationException(reason);
            ready.TrySetException(error);
            foreach (var call in pending.Values.ToList()) call.TrySetException(error);
            pending.Clear();
        }

        static async Task<T> WithLimit<T>(Task<T> task)
        {
            if (await Task.WhenAny(task, Task.Delay(BuiltinHost.Limit)) != task)
                throw new TimeoutException($"Bergamot did not answer within {BuiltinHost.Limit.TotalSeconds:F0} seconds");
            return await task;
        }

        async Task<JsonObject> Call(JsonObject request)
        {
            if (failure != null) throw new InvalidOperationException(failure);
            var id = nextId++;
            request["id"] = id;
            var call = new TaskCompletionSource<JsonObject>();
            pending[id] = call;
            controller.CoreWebView2.PostWebMessageAsJson(Json.Serialize(request, ensureAscii: false));
            JsonObject reply;
            try { reply = await WithLimit(call.Task); }
            finally { pending.Remove(id); }
            if (reply.Get("error") is string error) throw new InvalidOperationException(error);
            return reply;
        }

        /// <summary>その方向のモデルを読み込む（同じフォルダ・同じファイルで読み込み済みなら何もしない）。</summary>
        public async Task EnsureModelAsync(BergamotLoad model)
        {
            var key = model.From + "-" + model.To;
            var index = models.FindIndex(m => m.Key == key);
            if (index >= 0 && models[index].Signature == model.Signature)
            {
                var hit = models[index];
                models.RemoveAt(index);
                models.Insert(0, hit);
                return;
            }
            if (index >= 0) models.RemoveAt(index);
            while (models.Count >= MaxModels)
            {
                var oldest = models[models.Count - 1];
                models.RemoveAt(models.Count - 1);
                await Call(new JsonObject { ["op"] = "free", ["from"] = FromOfKey(oldest.Key), ["to"] = ToOfKey(oldest.Key) });
            }
            // モデルのファイルは、読み込むたびに新しい名前で、読み込みの間だけ渡す。
            var token = "m" + nextToken++;
            served[token] = (model.Folder, new HashSet<string>(model.Files, StringComparer.Ordinal));
            try
            {
                await Call(new JsonObject
                {
                    ["op"] = "load", ["from"] = model.From, ["to"] = model.To, ["host"] = ModelHost + "/" + token, ["files"] = model.Files.ToList(),
                });
            }
            finally { served.Remove(token); }
            models.Insert(0, (key, model.Signature));
        }

        // 方向の名前（"zh-Hans-en" など）は、最後の "-" の前後で分ける（英語へ・英語からの方向だけ）。
        static string FromOfKey(string key) => key.Substring(0, key.LastIndexOf('-'));
        static string ToOfKey(string key) => key.Substring(key.LastIndexOf('-') + 1);

        public async Task<string> TranslateAsync(string from, string to, string text)
        {
            var reply = await Call(new JsonObject { ["op"] = "translate", ["from"] = from, ["to"] = to, ["text"] = text });
            return reply.Get("translation") as string ?? throw new InvalidOperationException("No translation in the reply");
        }

        public async Task<JsonObject> DetectAsync(string text)
        {
            var reply = await Call(new JsonObject { ["op"] = "detect", ["text"] = text });
            return reply.Get("detection") as JsonObject ?? throw new InvalidOperationException("No detection in the reply");
        }

        /// <summary>WebView2 を閉じ、ブラウザのプロセスが終わるまで待つ（最大 10 秒）。</summary>
        public async Task CloseAsync()
        {
            Close();
            if (environment != null) await Task.WhenAny(exited.Task, Task.Delay(10000));
        }

        public void Close()
        {
            closed = true;
            FailAll("WebView2 was closed");
            var current = controller;
            controller = null;
            current?.Close();
        }
    }
}
