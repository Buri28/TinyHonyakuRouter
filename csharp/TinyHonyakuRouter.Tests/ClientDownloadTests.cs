// 呼び出し元のアプリ（MapMemo などの MOD）が自分の画面で承認するモデルの取得（ヘッダー X-TinyHonyakuRouter-Downloads、GET/POST /download）。
// Windows の確認ダイアログを出さないことと、ヘッダーの無い依頼・ブラウザからの依頼では取得を始めないことを確かめる。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using TinyHonyakuRouter.Api;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        /// <summary>待ち受けへ1件送る。(状態コード, 応答の JSON)。</summary>
        static (int Status, JsonObject Fields) Call(int port, string method, string path, JsonObject payload = null,
                                                   Dictionary<string, string> headers = null)
        {
            var request = (HttpWebRequest)WebRequest.Create($"http://127.0.0.1:{port}{path}");
            request.Proxy = null;
            request.KeepAlive = false;
            request.Method = method;
            request.ServicePoint.Expect100Continue = false;
            request.Timeout = request.ReadWriteTimeout = 20000;
            foreach (var header in headers ?? new Dictionary<string, string>()) request.Headers[header.Key] = header.Value;
            if (method == "POST")
            {
                var body = payload == null ? new byte[0] : Encoding.UTF8.GetBytes(Json.Serialize(payload, false));
                request.ContentType = "application/json";
                request.ContentLength = body.Length;
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
            }
            HttpWebResponse response;
            try { response = (HttpWebResponse)request.GetResponse(); }
            catch (WebException error) when (error.Response is HttpWebResponse failed) { response = failed; }
            using (response)
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return ((int)response.StatusCode, (JsonObject)Json.Parse(reader.ReadToEnd()));
        }

        static readonly Dictionary<string, string> ModHeader = new Dictionary<string, string> { [HttpApi.ClientHeader] = "en" };

        sealed class ClientScope : IDisposable
        {
            public readonly DownloadScope Download = new DownloadScope();
            public readonly HttpApi Api = new HttpApi(0);
            readonly Func<JsonObject, string, bool, object> prompt = HttpApi.DownloadPrompt;
            public int Prompts;
            public readonly List<bool> Asks = new List<bool>();

            public ClientScope()
            {
                ClientDownload.Reset();
                HttpApi.DownloadPrompt = (request, error, ask) =>
                {
                    Interlocked.Increment(ref Prompts);
                    lock (Asks) Asks.Add(ask);
                    return null;
                };
            }

            public void Dispose()
            {
                ClientDownload.Shutdown(2);
                ClientDownload.Reset();
                HttpApi.DownloadPrompt = prompt;
                Api.Dispose();
                Download.Dispose();
            }
        }

        static JsonObject WaitForEnd(int port)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                var (_, state) = Call(port, "GET", "/download");
                if ((string)state["state"] != "running") return state;
                Thread.Sleep(20);
            }
            throw new Exception("download did not end");
        }

        public static void ClientTranslate409ListsDownloadsWithoutAWindow()
        {
            using (var scope = new ClientScope())
            {
                scope.Download.Ollama();
                TinyHonyakuRouter.Translation.Ollama.ExeFound = () => true;
                var request = new JsonObject { ["source"] = "auto", ["target"] = "ja", ["text"] = "Hello" };
                var (status, fields) = Call(scope.Api.Port, "POST", "/translate", request, ModHeader);
                Check.Equal(409, status, "status");
                Check.Equal(0, scope.Prompts, "no Windows dialog");
                var downloads = ((List<object>)fields["downloads"]).Cast<JsonObject>().ToList();
                Check.True(downloads.Any(d => (string)d["id"] == "ollama"), "ollama offered: " + Json.Serialize(fields, false));
                var ollama = downloads.First(d => (string)d["id"] == "ollama");
                Check.Equal(I18n.Strings["download.size_ollama"]["en"], ollama["size"], "English text");
                // ヘッダーの無い依頼（MyBeatSaberStats など）は、これまでどおり GUI で聞く
                (status, fields) = Call(scope.Api.Port, "POST", "/translate", request);
                Check.Equal(409, status, "status without the header");
                Check.Equal(1, scope.Prompts, "asked in the GUI");
                Check.True(!fields.ContainsKey("downloads"), "no list without the header");
            }
        }

        /// <summary>利用者が押した「再試行」（MyBeatSaberStats）は AskDownloadHeader を付ける：GUI の確認へ「聞き直す」を渡す。無い依頼・ほかの値は渡さない。</summary>
        public static void AskDownloadHeaderReachesThePrompt()
        {
            using (var scope = new ClientScope())
            {
                TinyHonyakuRouter.Translation.Ollama.ExeFound = () => true;
                var request = new JsonObject { ["source"] = "auto", ["target"] = "ja", ["text"] = "Hello" };
                Check.Equal(409, Call(scope.Api.Port, "POST", "/translate", request).Status, "status");
                Check.Equal(409, Call(scope.Api.Port, "POST", "/translate", request,
                                      new Dictionary<string, string> { [HttpApi.AskDownloadHeader] = "1" }).Status, "status with the header");
                Check.Equal(409, Call(scope.Api.Port, "POST", "/translate", request,
                                      new Dictionary<string, string> { [HttpApi.AskDownloadHeader] = "0" }).Status, "status with another value");
                lock (scope.Asks) Check.Equal("False,True,False", string.Join(",", scope.Asks), "ask only with the header");
            }
        }

        public static void ClientDownloadNeedsTheHeaderAndRefusesBrowsers()
        {
            using (var scope = new ClientScope())
            {
                var calls = new List<string>();
                ClientDownload.Run = FakeRun(calls);
                var payload = new JsonObject { ["id"] = "ollama" };
                Check.Equal(403, Call(scope.Api.Port, "POST", "/download", payload).Status, "no header");
                var browser = new Dictionary<string, string> { [HttpApi.ClientHeader] = "en", ["Origin"] = "https://example.com" };
                Check.Equal(403, Call(scope.Api.Port, "POST", "/download", payload, browser).Status, "from a page");
                Check.Equal(400, Call(scope.Api.Port, "POST", "/download", new JsonObject { ["id"] = "nothing" }, ModHeader).Status, "unknown id");
                Check.Equal(400, Call(scope.Api.Port, "POST", "/download", new JsonObject(), ModHeader).Status, "no id");
                Thread.Sleep(100);
                Check.Equal(0, calls.Count, "nothing started");
                Check.Equal("idle", Call(scope.Api.Port, "GET", "/download").Fields["state"], "idle");
            }
        }

        public static void ClientDownloadRunsReportsProgressAndRefreshes()
        {
            using (var scope = new ClientScope())
            {
                var calls = new List<string>();
                var gate = new ManualResetEventSlim();
                ClientDownload.Run = FakeRun(calls, gate: gate);
                var succeeded = 0;
                Action listener = () => Interlocked.Increment(ref succeeded);
                ClientDownload.Succeeded += listener;
                try
                {
                    var (status, fields) = Call(scope.Api.Port, "POST", "/download", new JsonObject { ["id"] = "ollama" }, ModHeader);
                    Check.Equal(202, status, "accepted");
                    Check.Equal("running", fields["state"], "running");
                    Pump(() => (string)Call(scope.Api.Port, "GET", "/download").Fields["done"].ToString() == "50", what: "progress");
                    var running = Call(scope.Api.Port, "GET", "/download").Fields;
                    Check.Equal("100", running["total"].ToString(), "total");
                    Check.Equal(Engines.OllamaModel, running["model"], "model");
                    // 1件ずつ。GUI の取得とも共有する（GUI のダウンロードのボタンも押せない）
                    Check.Equal(409, Call(scope.Api.Port, "POST", "/download", new JsonObject { ["id"] = "builtin" }, ModHeader).Status, "second refused");
                    Check.True(ModelDownload.Busy, "the download mark is held");
                    using (var control = new System.Windows.Forms.Control())
                        Check.True(new TinyHonyakuRouter.Gui.Dialogs.DownloadController(control).Active, "GUI sees the MOD download");
                    Check.True(!ModelDownload.TryHold(), "GUI cannot start");
                    gate.Set();
                    var end = WaitForEnd(scope.Api.Port);
                    Check.Equal("ok", end["state"], "ok");
                    Check.Equal("ollama", string.Join(",", calls), "one run");
                    Pump(() => Volatile.Read(ref succeeded) == 1, what: "refresh event");
                    Check.True(!ModelDownload.Busy, "mark released");
                    // GUI の取得の間は、MOD からの取得を断る（202 の後に失敗させない）
                    Check.True(ModelDownload.TryHold(), "GUI holds");
                    try { Check.Equal(409, Call(scope.Api.Port, "POST", "/download", new JsonObject { ["id"] = "ollama" }, ModHeader).Status, "refused while the GUI downloads"); }
                    finally { ModelDownload.Release(); }
                    // 終了の後は始めない
                    ClientDownload.Shutdown();
                    Check.Equal(409, Call(scope.Api.Port, "POST", "/download", new JsonObject { ["id"] = "ollama" }, ModHeader).Status, "refused after quit");
                }
                finally { ClientDownload.Succeeded -= listener; }
            }
        }

        public static void ClientDownloadCanBeStoppedAndFailuresAreEnglish()
        {
            using (var scope = new ClientScope())
            {
                var calls = new List<string>();
                ClientDownload.Run = FakeRun(calls, gate: new ManualResetEventSlim());
                Check.Equal(202, Call(scope.Api.Port, "POST", "/download", new JsonObject { ["id"] = "ollama" }, ModHeader).Status, "accepted");
                Check.Equal(403, Call(scope.Api.Port, "POST", "/download/cancel").Status, "cancel needs the header");
                Check.Equal(200, Call(scope.Api.Port, "POST", "/download/cancel", null, ModHeader).Status, "cancel");
                var end = WaitForEnd(scope.Api.Port);
                Check.Equal("stopped", end["state"], "stopped");
                Check.Equal(I18n.Strings["download.stopped"]["en"], end["message"], "English");

                ClientDownload.Run = (id, progress, cancel) => throw new DownloadError("Start Ollama, then retry.");
                Check.Equal(202, Call(scope.Api.Port, "POST", "/download", new JsonObject { ["id"] = "ollama" }, ModHeader).Status, "accepted again");
                end = WaitForEnd(scope.Api.Port);
                Check.Equal("failed", end["state"], "failed");
                Check.True(((string)end["message"]).StartsWith("The download failed"), (string)end["message"]);
            }
        }

        public static void ClientDownloadOffersForADirection()
        {
            using (var scope = new ClientScope())
            {
                scope.Download.Ollama();
                TinyHonyakuRouter.Translation.Ollama.ExeFound = () => true;
                var (status, fields) = Call(scope.Api.Port, "GET", "/download?source=ja&target=en", null, ModHeader);
                Check.Equal(200, status, "status");
                var ids = ((List<object>)fields["downloads"]).Cast<JsonObject>().Select(d => (string)d["id"]).ToList();
                Check.True(ids.Contains("ollama") && !ids.Contains("builtin"), string.Join(",", ids));
                Check.Equal(400, Call(scope.Api.Port, "GET", "/download?source=xx&target=en").Status, "bad direction");
                Check.Equal(400, Call(scope.Api.Port, "GET", "/download?source=fr&target=zh").Status, "bad target");
                // 英語を経由する方向：〇〇語→英と英→日をまとめた取得案
                (status, fields) = Call(scope.Api.Port, "GET", "/download?source=es&target=ja", null, ModHeader);
                ids = ((List<object>)fields["downloads"]).Cast<JsonObject>().Select(d => (string)d["id"]).ToList();
                Check.True(ids.Contains("bergamot-es-en+builtin") && ids.Contains("bergamot-es-en+ollama"), string.Join(",", ids));
                (status, fields) = Call(scope.Api.Port, "GET", "/download?source=es&target=en", null, ModHeader);
                Check.Equal("bergamot-es-en", string.Join(",", ((List<object>)fields["downloads"]).Cast<JsonObject>().Select(d => (string)d["id"])), "es→en");
            }
        }
    }
}
