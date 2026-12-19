// MTranServer と Ollama への中継。もとの Python 版の mtran_*・ollama・run_engine の該当部分と同じ。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Translation
{
    sealed class MtranException : Exception
    {
        public MtranException(int status, string message, bool unreachable = false) : base(message) { Status = status; Unreachable = unreachable; }
        public int Status { get; }
        /// <summary>つなげなかった（動いていない）。URL の設定の誤りでも true（その URL では動いていない）。</summary>
        public bool Unreachable { get; }
    }

    static class Mtran
    {
        // API のエラー文（の始まり）。画面では ScreenError が置き換える
        public const string Unreachable = "MTranServer is not reachable";
        public const string TokenRejected = "MTranServer rejected the access token";
        public const string BadUrl = "TINYHONYAKUROUTER_MTRAN_URL must be";

        /// <summary>mtran_settings：(ホスト, ポート, トークン, モデルフォルダ)。URL はループバックの http だけ。</summary>
        public static (string Host, int Port, string Token, string ModelDir) Read()
        {
            var url = AppEnv.Get("MTRAN_URL", "http://127.0.0.1:8989");
            if (!TrySplit(url, out var scheme, out var host, out var port) || scheme != "http"
                || !(host == "127.0.0.1" || host == "localhost" || host == "::1"))
                throw new MtranException(409, BadUrl + " http://127.0.0.1:<port> or http://localhost:<port>", true);
            return (host, port, AppEnv.Get("MTRAN_TOKEN", ""), AppEnv.MtranModelRoot);
        }

        // urllib.parse.urlsplit の scheme・hostname・port（無い・0 なら 80）と同じに読む。読めない URL は false。
        static bool TrySplit(string url, out string scheme, out string host, out int port)
        {
            scheme = host = null;
            port = 80;
            url = url.Trim(Enumerable.Range(0, 33).Select(i => (char)i).ToArray()).Replace("\t", "").Replace("\r", "").Replace("\n", "");
            var colon = url.IndexOf(':');
            if (colon <= 0 || !char.IsLetter(url[0]) || url.Substring(0, colon).Any(c => !(char.IsLetterOrDigit(c) || c == '+' || c == '-' || c == '.')))
                return false;
            scheme = url.Substring(0, colon).ToLowerInvariant();
            var rest = url.Substring(colon + 1);
            if (!rest.StartsWith("//")) return true;  // ホストが無い（下で弾かれる）
            rest = rest.Substring(2);
            var end = rest.IndexOfAny(new[] { '/', '?', '#' });
            var netloc = end >= 0 ? rest.Substring(0, end) : rest;
            var hostinfo = netloc.Substring(netloc.LastIndexOf('@') + 1);
            string portText;
            var bracket = hostinfo.IndexOf('[');
            if (bracket >= 0)
            {
                var inside = hostinfo.Substring(bracket + 1);
                var close = inside.IndexOf(']');
                if (close < 0) return false;  // Invalid IPv6 URL
                host = inside.Substring(0, close);
                var after = inside.Substring(close + 1);
                var portColon = after.IndexOf(':');
                portText = portColon >= 0 ? after.Substring(portColon + 1) : "";
            }
            else
            {
                var portColon = hostinfo.IndexOf(':');
                host = portColon >= 0 ? hostinfo.Substring(0, portColon) : hostinfo;
                portText = portColon >= 0 ? hostinfo.Substring(portColon + 1) : "";
            }
            host = host.ToLowerInvariant();
            if (portText.Length > 0)
            {
                if (!portText.All(c => c >= '0' && c <= '9') || portText.Length > 6) return false;
                var number = int.Parse(portText);
                if (number > 65535) return false;
                if (number != 0) port = number;
            }
            return true;
        }

        /// <summary>mtran_ready：方向のフォルダに manifest.json と model.onnx があり、取得中（*.download）でない。</summary>
        public static bool Ready(string modelDir, string source, string target)
        {
            var folder = Path.Combine(modelDir, source + "_" + target);
            try
            {
                return File.Exists(Path.Combine(folder, "manifest.json")) && File.Exists(Path.Combine(folder, "model.onnx"))
                       && !Directory.EnumerateFileSystemEntries(folder, "*.download").Any();
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                return false;
            }
        }

        static object Call(string path, JsonObject payload, int timeoutSeconds = 120, bool parse = true)
        {
            var (host, port, token, _) = Read();
            var body = payload == null ? null : Encoding.UTF8.GetBytes(Json.Serialize(payload, ensureAscii: false));
            LocalHttpResponse response;
            try
            {
                response = LocalHttp.Send(host, port, path, body == null ? "GET" : "POST", body,
                    "application/json; charset=utf-8", token.Length > 0 ? "Bearer " + token : null, timeoutSeconds, 1 << 20);
            }
            catch (LocalHttpException error)
            {
                throw new MtranException(502, $"{Unreachable} at {host}:{port}. Start it or check TINYHONYAKUROUTER_MTRAN_URL", error.Refused);
            }
            if (response.Status == 401 || response.Status == 403)
                throw new MtranException(502, TokenRejected + ". Check TINYHONYAKUROUTER_MTRAN_TOKEN");
            if (response.Status != 200) throw new MtranException(502, $"MTranServer returned HTTP {response.Status}");
            if (!parse) return null;
            try { return Json.Parse(LocalHttp.StrictUtf8.GetString(response.Body)); }
            catch (Exception error) when (error is JsonException || error is DecoderFallbackException)
            {
                throw new MtranException(502, "MTranServer returned an unexpected response");
            }
        }

        /// <summary>MTranServer が動いているか（GET /health）。動いていない・拒否されたときは MtranException。</summary>
        public static void Health() => Call("/health", null, 5, parse: false);

        /// <summary>MTranServer が動いているか（つなげないときだけ false。トークンの拒否などの答えがあれば動いている）。</summary>
        public static bool Running()
        {
            try { Health(); return true; }
            catch (MtranException error) { return !error.Unreachable; }
        }

        /// <summary>この PC に MTranServer があるか（動いたことがある印か、今動いている）。無ければモデルの取得を勧めない。</summary>
        public static bool Present(bool? running = null) => Engines.MtranInstalled() || (running ?? Running());

        /// <summary>mtran_catalog：(準備済みの方向, どれも使えないときの理由)。</summary>
        public static (List<string[]> Pairs, string Reason) Catalog()
        {
            string modelDir;
            try
            {
                modelDir = Read().ModelDir;
                Call("/health", null, 5, parse: false);
            }
            catch (MtranException error)
            {
                return (new List<string[]>(), error.Message);
            }
            var ready = new[] { new[] { "en", "ja" }, new[] { "ja", "en" } }.Where(p => Ready(modelDir, p[0], p[1])).ToList();
            if (ready.Count == 0)
                return (ready, $"No en/ja model is prepared in {Py.PathText(modelDir)}. TinyHonyakuRouter does not trigger "
                               + "MTranServer model downloads; prepare en_ja / ja_en in MTranServer first");
            return (ready, null);
        }

        public static (int, JsonObject) Translate(string source, string target, string text, object engine, object model)
        {
            try
            {
                if (!Ready(Read().ModelDir, source, target))
                    return (409, new JsonObject
                    {
                        ["error"] = $"MTranServer model {source}_{target} is not prepared. "
                                    + "TinyHonyakuRouter does not trigger downloads; prepare it in MTranServer",
                    });
                var result = Call("/translate", new JsonObject { ["from"] = source, ["to"] = target, ["text"] = text, ["html"] = false });
                if (!(result is JsonObject obj) || !(obj.Get("result") is string translation) || Py.Strip(translation).Length == 0)
                    return (502, new JsonObject { ["error"] = "MTranServer translation failed" });
                return (200, new JsonObject
                {
                    ["translation"] = Py.Strip(translation), ["engine"] = engine, ["model"] = model, ["source"] = source,
                });
            }
            catch (MtranException error)
            {
                return (error.Status, new JsonObject { ["error"] = error.Message });
            }
        }
    }

    sealed class OllamaException : Exception
    {
        public OllamaException(string message, bool unreachable = false) : base(message) { Unreachable = unreachable; }
        /// <summary>接続できなかった（動いていない・入っていない）。応答はあったが形が違うときは false。</summary>
        public bool Unreachable { get; }
    }

    static class Ollama
    {
        static readonly object ModelLock = new object();
        static int translations;
        // モデル管理の削除が進行中か。削除の間は翻訳を 503 にする。
        static bool deleting = false;

        /// <summary>ollama()：127.0.0.1 の Ollama への依頼。2xx 以外・読めない応答は OllamaException。</summary>
        static object Call(string path, JsonObject payload = null, int timeoutSeconds = 120, string method = null)
        {
            var body = payload == null ? null : Encoding.UTF8.GetBytes(Json.Serialize(payload, ensureAscii: true));
            LocalHttpResponse response;
            try
            {
                response = LocalHttp.Send("127.0.0.1", AppEnv.OllamaPort, path, method ?? (body == null ? "GET" : "POST"), body,
                                          "application/json", null, timeoutSeconds);
            }
            catch (LocalHttpException error) { throw new OllamaException(error.Message, error.Refused); }
            if (response.Status < 200 || response.Status >= 300)
            {
                string detail = null;
                try
                {
                    var head = response.Body.Take(8192).ToArray();
                    detail = (Json.Parse(LocalHttp.StrictUtf8.GetString(head)) as JsonObject)?.Get("error") as string;
                }
                catch (Exception error) when (error is JsonException || error is DecoderFallbackException) { }
                throw new OllamaException($"Ollama HTTP {response.Status}" + (string.IsNullOrEmpty(detail) ? "" : " · " + detail));
            }
            if (method == "DELETE") return null;
            try { return Json.Parse(DecodeJsonBytes(response.Body)); }
            catch (Exception error) when (error is JsonException || error is DecoderFallbackException)
            {
                throw new OllamaException(error.Message);
            }
        }

        // json.load(バイト列) と同じく、UTF-8（BOM 付きも）として読む。
        static string DecodeJsonBytes(byte[] body)
        {
            var start = body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF ? 3 : 0;
            return LocalHttp.StrictUtf8.GetString(body, start, body.Length - start);
        }

        /// <summary>ollama_models の名前（/api/tags）。形が違えば OllamaException。</summary>
        public static HashSet<string> Installed()
        {
            if (!(Call("/api/tags") is JsonObject data) || !data.ContainsKey("models"))
                throw new OllamaException("Invalid Ollama response");
            if (!(data["models"] is List<object> models)) throw new OllamaException("Invalid Ollama model list");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in models)
            {
                if (!(item is JsonObject entry) || !entry.ContainsKey("name")) throw new OllamaException("Invalid Ollama model");
                if (!(entry["name"] is string name) || name.Length == 0) throw new OllamaException("Invalid Ollama model name");
                names.Add(name);
            }
            return names;
        }

        /// <summary>Ollama の exe がこの PC にあるか（既定の導入先 %LOCALAPPDATA%\Programs\Ollama か PATH）。
        /// ~/.ollama はアンインストール後も残るので見ない。試験で差し替える。</summary>
        public static Func<bool> ExeFound = FindExe;

        static bool FindExe()
        {
            var folders = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama"),
            };
            folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(folder => folder.Trim().Trim('"')));
            foreach (var folder in folders)
            {
                if (folder.Length == 0) continue;
                try { if (File.Exists(Path.Combine(folder, "ollama.exe"))) return true; }
                catch (ArgumentException) { }  // PATH の中の読めない項目
            }
            return false;
        }

        /// <summary>Ollama が動いているか（GET /api/version）。動いていなければ OllamaException。</summary>
        public static void Ping() => Call("/api/version", null, 5);

        /// <summary>ollama_models：名前 → 項目（/api/tags か /api/ps）。形が違えば OllamaException。</summary>
        public static Dictionary<string, JsonObject> Models(string path = "/api/tags", int timeoutSeconds = 120)
        {
            if (!(Call(path, null, timeoutSeconds) is JsonObject data) || !data.ContainsKey("models"))
                throw new OllamaException("Invalid Ollama response");
            if (!(data["models"] is List<object> models)) throw new OllamaException("Invalid Ollama model list");
            var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var item in models)
            {
                if (!(item is JsonObject entry) || !entry.ContainsKey("name")) throw new OllamaException("Invalid Ollama model");
                if (!(entry["name"] is string name) || name.Length == 0) throw new OllamaException("Invalid Ollama model name");
                result[name] = entry;
            }
            return result;
        }

        /// <summary>delete_local_model：対応している Ollama のタグだけを、一覧で確かめた digest のまま・使用中でないときに消す。
        /// 消せない理由は InvalidOperationException（画面の言語の文）、Ollama との通信の失敗は OllamaException。</summary>
        public static void Delete(string engine, string model, string digest)
        {
            if (engine != "ollama" || model != Engines.OllamaModel || string.IsNullOrEmpty(digest))
                throw new InvalidOperationException(I18n.Tr("models.err.not_deletable"));
            lock (ModelLock)
            {
                if (translations > 0) throw new InvalidOperationException(I18n.Tr("models.err.translating"));
                if (deleting) throw new InvalidOperationException(I18n.Tr("models.err.deleting"));
                deleting = true;
            }
            try
            {
                if (!Models(timeoutSeconds: 5).TryGetValue(model, out var entry))
                    throw new InvalidOperationException(I18n.Tr("models.err.gone"));
                if (!Equals(entry.Get("digest"), digest)) throw new InvalidOperationException(I18n.Tr("models.err.changed"));
                var running = Models("/api/ps", 5);
                if (running.Values.Any(item => !(item.Get("digest") is string d) || d.Length == 0))
                    throw new InvalidOperationException(I18n.Tr("models.err.ps_unknown"));
                if (running.ContainsKey(model) || running.Values.Any(item => Equals(item.Get("digest"), digest)))
                    throw new InvalidOperationException(I18n.Tr("models.err.in_use"));
                Call("/api/delete", new JsonObject { ["model"] = model }, 30, "DELETE");
            }
            finally
            {
                lock (ModelLock) deleting = false;
            }
        }

        public static (int, JsonObject) Translate(string source, string target, string text, string termPrefix)
        {
            var model = Engines.OllamaModel;
            lock (ModelLock)
            {
                if (deleting) return (503, new JsonObject { ["error"] = "Ollama model management is busy" });
                translations++;
            }
            try
            {
                if (!Installed().Contains(model))
                    return (409, new JsonObject { ["error"] = "Model is not installed: " + model });
                var src = Engines.LanguageNames[source];
                var dst = Engines.LanguageNames[target];
                var termInstruction = termPrefix != null
                    ? $"Copy placeholders such as {termPrefix}0__ verbatim into the translated sentence, once per occurrence.\n"
                    : "";
                var prompt =
                    $"You are a professional {src} ({source}) to {dst} ({target}) translator. "
                    + $"Your goal is to accurately convey the meaning and nuances of the original "
                    + $"{src} text while adhering to {dst} grammar, vocabulary, and cultural sensitivities.\n"
                    + $"Produce only the {dst} translation, without any additional explanations or commentary. "
                    + $"{termInstruction}Please translate the following {src} text into {dst}:\n\n\n{text}";
                var result = Call("/api/chat", new JsonObject
                {
                    ["model"] = model, ["stream"] = false,
                    ["messages"] = new List<object> { new JsonObject { ["role"] = "user", ["content"] = prompt } },
                });
                if (!(result is JsonObject obj) || !(obj.Get("message") is JsonObject message)
                    || !(message.Get("content") is string translation) || Py.Strip(translation).Length == 0)
                    return (502, new JsonObject { ["error"] = "Local Ollama translation failed" });
                return (200, new JsonObject
                {
                    ["translation"] = Py.Strip(translation), ["engine"] = "ollama", ["model"] = model, ["source"] = source,
                });
            }
            catch (OllamaException)
            {
                return (502, new JsonObject { ["error"] = "Local Ollama translation failed" });
            }
            finally
            {
                lock (ModelLock) translations--;
            }
        }
    }
}
