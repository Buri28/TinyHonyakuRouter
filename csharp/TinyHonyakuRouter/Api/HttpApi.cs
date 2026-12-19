// 翻訳 API の待ち受け（127.0.0.1:8766）。TcpListener で、必要な分だけの HTTP/1.x を自分で読む。
// 応答は Python 版（http.server の BaseHTTPRequestHandler）と同じく HTTP/1.0 で、1回答えたら接続を閉じる。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Api
{
    sealed class HttpApi : IDisposable
    {
        public const string GuiHeader = "X-TinyHonyakuRouter-GUI";
        /// <summary>モデルの取得を自分の画面で聞くアプリ（MapMemo などの MOD）が付ける。値は文の言語（en / ja）。
        /// 付けた /translate の 409 は Windows の確認ダイアログを出さず、取得できるモデル（downloads）を返す。
        /// POST /download・/download/cancel はこれが無いと 403（ブラウザのページからは、付けると事前確認が要り送れない）。</summary>
        public const string ClientHeader = "X-TinyHonyakuRouter-Downloads";
        /// <summary>利用者が自分で「再試行」を押した依頼（MyBeatSaberStats の譜面説明）が付ける。値は "1"。
        /// 付けた /translate の 409 は、キャンセルの後しばらく聞かない間（MainWindow.ApiDeclineSeconds）でも、モデルの取得をもう一度聞く。</summary>
        public const string AskDownloadHeader = "X-TinyHonyakuRouter-Ask-Download";
        [ThreadStatic] internal static bool ClientTranslation;
        const int MaxLine = 65536;
        const int MaxHeaders = 100;

        readonly TcpListener listener;
        volatile bool stopped;

        /// <summary>GUI（順番の 5）が設定する：API の依頼が 409 になったとき、GUI でモデルの取得を聞く。
        /// 3 つめは AskDownloadHeader があるか（キャンセルの後でも聞き直す）。
        /// true ならもう一度訳す、文字列なら 409 の error をそれに置き換える、null ならそのまま。</summary>
        public static Func<JsonObject, string, bool, object> DownloadPrompt;

        public int Port { get; }

        public HttpApi(int port)
        {
            listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();  // 使用中なら SocketException（AddressAlreadyInUse・AccessDenied）
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            new Thread(AcceptLoop) { IsBackground = true, Name = "HttpApi accept" }.Start();
        }

        void AcceptLoop()
        {
            while (!stopped)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (SocketException) { if (stopped) return; continue; }
                catch (ObjectDisposedException) { return; }
                new Thread(() => Serve(client)) { IsBackground = true, Name = "HttpApi request" }.Start();
            }
        }

        public void Dispose()
        {
            stopped = true;
            listener.Stop();
        }

        sealed class BadRequestException : Exception
        {
            public BadRequestException(int status, string message) : base(message) { Status = status; }
            public int Status { get; }
        }

        static string ReadLine(Stream stream)
        {
            var bytes = new List<byte>();
            while (true)
            {
                var b = stream.ReadByte();
                if (b < 0) return bytes.Count == 0 ? null : Encoding.GetEncoding("iso-8859-1").GetString(bytes.ToArray());
                bytes.Add((byte)b);
                if (b == '\n') return Encoding.GetEncoding("iso-8859-1").GetString(bytes.ToArray());
                if (bytes.Count > MaxLine) throw new BadRequestException(414, "Request-URI Too Long");
            }
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    var stream = client.GetStream();
                    stream.ReadTimeout = 120000;
                    stream.WriteTimeout = 120000;
                    var buffered = new BufferedStream(stream);
                    Handle(buffered, stream);
                    // 読まなかった本文（501・大きすぎる本文など）が残ったまま閉じると、Windows は接続をリセットし、
                    // 相手が応答を読めないことがある。送信を閉じてから、残りを少しだけ読み捨てて閉じる。
                    client.Client.Shutdown(SocketShutdown.Send);
                    client.Client.ReceiveTimeout = 1000;
                    var rest = new byte[8192];
                    var deadline = DateTime.UtcNow.AddSeconds(2);
                    while (DateTime.UtcNow < deadline && client.Client.Receive(rest) > 0) { }
                }
                catch (IOException) { }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
                catch (Exception error)
                {
                    Log.Write("api: " + error);
                }
            }
        }

        void Handle(Stream input, Stream output)
        {
            string method, path, version;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var line = ReadLine(input);
                if (line == null) return;
                line = line.TrimEnd('\r', '\n');
                var words = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length != 3 || !words[2].StartsWith("HTTP/"))
                    throw new BadRequestException(400, "Bad request syntax (" + Py.Repr(line) + ")");
                method = words[0];
                path = words[1];
                version = words[2];
                var number = version.Substring(5).Split('.');
                if (number.Length != 2 || !int.TryParse(number[0], out var major) || !int.TryParse(number[1], out _))
                    throw new BadRequestException(400, "Bad request version (" + Py.Repr(version) + ")");
                if (major >= 2) throw new BadRequestException(505, "Invalid HTTP version (" + version.Substring(5) + ")");
                for (var count = 0; ; count++)
                {
                    var header = ReadLine(input);
                    if (header == null || header == "\r\n" || header == "\n") break;
                    if (count >= MaxHeaders) throw new BadRequestException(431, "Too many headers");
                    var colon = header.IndexOf(':');
                    if (colon <= 0) continue;
                    var name = header.Substring(0, colon).Trim();
                    if (!headers.ContainsKey(name)) headers[name] = header.Substring(colon + 1).Trim();
                }
                // Expect: 100-continue には 100 を返さない（Python 版も protocol_version が HTTP/1.0 なので返さない）。
                // 相手（.NET の HttpWebRequest など）は少し待ってから本文を送る。
            }
            catch (BadRequestException error)
            {
                SendError(output, error.Status, error.Message);
                return;
            }

            var browser = BrowserTranslation.ForPage(path);
            if (browser != null)
            {
                HandleBrowser(browser, input, output, method, path, headers);
                return;
            }
            if (method == "GET") Get(output, path, headers);
            else if (method == "POST") Post(input, output, path, headers);
            else SendError(output, 501, $"Unsupported method ({Py.Repr(method)})");
        }

        void HandleBrowser(BrowserTranslation browser, Stream input, Stream output, string method, string path, Dictionary<string, string> headers)
        {
            var host = "127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture);
            if (!browser.Enabled)
            {
                Reply(output, 404, new JsonObject { ["error"] = browser.Name + " translation is not enabled" });
                return;
            }
            if (!headers.TryGetValue("Host", out var supplied) || supplied != host)
            {
                Reply(output, 403, new JsonObject { ["error"] = $"Use the local {browser.Name} translation address" });
                return;
            }
            if (method == "GET" && (path == browser.Page || path == browser.Page + ".js"))
            {
                var script = path.EndsWith(".js", StringComparison.Ordinal);
                var file = Path.Combine(BuiltinHost.AssetsFolder, script ? "browser-translation.js" : "browser-translation.html");
                if (!File.Exists(file)) { SendError(output, 404, browser.Name + " translation page is missing"); return; }
                var text = File.ReadAllText(file);
                text = script
                    ? text.Replace("/*sources*/[]", Json.Serialize(browser.Sources, true))
                          .Replace("/*codes*/{}", Json.Serialize(browser.CodesJson(), true))
                          .Replace("/*browser*/\"\"", Json.Serialize(browser.Name, true))
                          .Replace("/*engine*/\"\"", Json.Serialize(browser.Engine, true))
                    : text.Replace("{{name}}", WebUtility.HtmlEncode(browser.Name)).Replace("{{page}}", browser.Page);
                Write(output, 200, script ? "application/javascript; charset=utf-8" : "text/html; charset=utf-8",
                    Encoding.UTF8.GetBytes(text), true, true);
                return;
            }
            // ページを開いたのがそのブラウザーでなければ受け付けない（Chrome のページを Edge で開いて Chrome として訳さない）。
            if (method != "POST" || path != browser.Page + "/poll"
                || !headers.TryGetValue("Origin", out var origin) || origin != "http://" + host
                || !headers.TryGetValue("X-TinyHonyakuRouter-Browser", out var key) || key != browser.Engine
                || !headers.TryGetValue("User-Agent", out var agent) || !browser.MatchesUserAgent(agent)
                || !headers.TryGetValue("Content-Type", out var contentType) || !contentType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            {
                Reply(output, 403, new JsonObject { ["error"] = $"Only the local {browser.Name} translation page opened in {browser.Product} can poll" });
                return;
            }
            try
            {
                if (!headers.TryGetValue("Content-Length", out var length) || !int.TryParse(length, out var size) || size <= 0 || size > 262144)
                    throw new ArgumentException("Unexpected browser translation payload size.");
                var body = new byte[size];
                for (var offset = 0; offset < size;)
                {
                    var count = input.Read(body, offset, size - offset);
                    if (count == 0) throw new ArgumentException("Incomplete browser translation payload.");
                    offset += count;
                }
                if (!(Json.Parse(LocalHttp.StrictUtf8.GetString(body)) is JsonObject data))
                    throw new ArgumentException("Invalid browser translation payload.");
                var fields = browser.Poll(data);
                Write(output, 200, "application/json; charset=utf-8",
                    Encoding.UTF8.GetBytes(Json.Serialize(fields, ensureAscii: false)), true, true);
            }
            catch (Exception error) when (error is ArgumentException || error is JsonException)
            {
                Reply(output, 400, new JsonObject { ["error"] = $"Invalid {browser.Name} translation payload" });
            }
        }

        /// <summary>ClientHeader の値（en / ja）。無ければ null。</summary>
        static string ClientLanguage(Dictionary<string, string> headers) =>
            headers.TryGetValue(ClientHeader, out var value) && value.Length > 0 ? (value == "ja" ? "ja" : "en") : null;

        /// <summary>クエリ文字列（?a=b&amp;c=d）を読む。</summary>
        static Dictionary<string, string> Query(string path)
        {
            var query = new Dictionary<string, string>(StringComparer.Ordinal);
            var mark = path.IndexOf('?');
            if (mark < 0) return query;
            foreach (var part in path.Substring(mark + 1).Split('&'))
            {
                var equal = part.IndexOf('=');
                if (equal <= 0) continue;
                query[Uri.UnescapeDataString(part.Substring(0, equal))] = Uri.UnescapeDataString(part.Substring(equal + 1).Replace('+', ' '));
            }
            return query;
        }

        /// <summary>GET /download[?source=en&amp;target=ja]：呼び出し元の画面で承認した取得の状態。source と target があれば、その方向で取得できるモデルも返す。</summary>
        static void GetDownload(Stream output, string path, Dictionary<string, string> headers)
        {
            var fields = ClientDownload.State();
            var query = Query(path);
            if (query.TryGetValue("source", out var source) && query.TryGetValue("target", out var target))
            {
                if (Translator.NormalizeSource(source) == null || !(target == "en" || target == "ja"))
                {
                    Reply(output, 400, new JsonObject { ["error"] = "Specify source (en/ja/zh, or a language with a Mozilla model such as es) and target (en/ja)" });
                    return;
                }
                using (I18n.Use(ClientLanguage(headers) ?? "en"))
                {
                    List<DownloadOffer> offers;
                    try { offers = ModelDownload.ExternalOffers(source, target); }
                    catch (Exception) { offers = new List<DownloadOffer>(); }
                    fields["downloads"] = ClientDownload.OffersJson(offers);
                }
            }
            Reply(output, 200, fields);
        }

        void Get(Stream output, string path, Dictionary<string, string> headers)
        {
            if (path == "/health")
            {
                Reply(output, 200, new JsonObject { ["ok"] = true, ["service"] = "tinyhonyakurouter" });
                return;
            }
            if (path == "/download" || path.StartsWith("/download?"))
            {
                GetDownload(output, path, headers);
                return;
            }
            if (path != "/engines")
            {
                Reply(output, 404, new JsonObject { ["error"] = "Unknown endpoint" });
                return;
            }
            var engines = Engines.Catalog();
            var chosen = Engines.Selection ?? Settings.LoadDefault();  // エンジンを省いた依頼で最初に使うもの
            object fallback = chosen == null ? null : new JsonObject { ["engine"] = chosen.Value.Engine, ["model"] = chosen.Value.Model };
            Reply(output, 200, new JsonObject { ["engines"] = engines, ["default"] = fallback, ["browsers"] = Engines.Browsers() });
        }

        void Post(Stream input, Stream output, string path, Dictionary<string, string> headers)
        {
            if (path == "/download" || path == "/download/cancel")
            {
                PostDownload(input, output, path, headers);
                return;
            }
            if (path != "/translate")
            {
                Reply(output, 404, new JsonObject { ["error"] = "Unknown endpoint" });
                return;
            }
            object request;
            headers.TryGetValue("Content-Length", out var lengthText);
            if (!Py.TryParseInt(lengthText ?? "0", out var size))
            {
                Reply(output, 400, new JsonObject { ["error"] = Translator.BadRequest });
                return;
            }
            if (!(size > 0 && size <= 65536))
            {
                Reply(output, 400, new JsonObject { ["error"] = "Expected 1 to 65536 bytes" });
                return;
            }
            var body = new byte[size];
            var read = 0;
            while (read < size)
            {
                var n = input.Read(body, read, (int)size - read);
                if (n <= 0) break;
                read += n;
            }
            try
            {
                request = Json.Parse(new UTF8Encoding(false, true).GetString(body, 0, read));
            }
            catch (Exception error) when (error is JsonException || error is DecoderFallbackException)
            {
                Reply(output, 400, new JsonObject { ["error"] = Translator.BadRequest });
                return;
            }
            var client = ClientLanguage(headers);
            int status;
            JsonObject fields;
            // MOD への応答の文（辞書の失敗など）は、MOD の言語で返す
            ClientTranslation = client != null;
            try
            {
                using (client == null ? null : I18n.Use(client)) (status, fields) = Translator.Handle(request);
            }
            finally { ClientTranslation = false; }
            var prompt = DownloadPrompt;
            // 自分の画面で聞くアプリ（MOD）：Windows の確認ダイアログは出さず、取得できるモデルを返す（取得は POST /download）。
            if (status == 409 && client != null && request is JsonObject clientRequest)
            {
                using (I18n.Use(client))
                {
                    List<DownloadOffer> offers;
                    try
                    {
                        offers = ModelDownload.ExternalOffers(Gui.MainWindow.RequestSource(clientRequest).Source, clientRequest.Get("target") as string,
                                                         null, clientRequest.Get("text") as string);
                    }
                    catch (Exception) { offers = new List<DownloadOffer>(); }
                    fields["downloads"] = ClientDownload.OffersJson(offers);
                }
            }
            // GUI 自身の依頼は、GUI の中でダウンロードを勧める（このヘッダーを付けて送る）。
            else if (status == 409 && prompt != null && !(headers.TryGetValue(GuiHeader, out var gui) && gui.Length > 0) && request is JsonObject requestObject)
            {
                var ask = headers.TryGetValue(AskDownloadHeader, out var askValue) && askValue == "1";
                var outcome = prompt(requestObject, fields.Get("error") as string ?? "", ask);
                if (outcome is bool again && again)
                {
                    (status, fields) = Translator.Handle(request);
                    // 同じダウンロードを待った依頼は一緒にやり直す。ローカルの翻訳は1件ずつ（503）なので、順番を待つ。
                    var deadline = DateTime.UtcNow.AddSeconds(120);
                    while (status == 503 && DateTime.UtcNow < deadline)
                    {
                        Thread.Sleep(200);
                        (status, fields) = Translator.Handle(request);
                    }
                }
                else if (outcome is string message)
                {
                    fields["error"] = message;
                }
            }
            Reply(output, status, fields);
        }

        /// <summary>POST /download（{"id": 取得案の id}）と /download/cancel。呼び出し元のアプリが自分の画面で利用者の承認を得た後だけ送る。
        /// ClientHeader が無い依頼と、ブラウザのページから来た依頼（Origin がある）は 403 で断る。</summary>
        static void PostDownload(Stream input, Stream output, string path, Dictionary<string, string> headers)
        {
            var client = ClientLanguage(headers);
            if (client == null || headers.ContainsKey("Origin"))
            {
                Reply(output, 403, new JsonObject { ["error"] = "Send " + ClientHeader + " after the user approved the download" });
                return;
            }
            if (path == "/download/cancel")
            {
                ClientDownload.Cancel();
                Reply(output, 200, ClientDownload.State());
                return;
            }
            headers.TryGetValue("Content-Length", out var lengthText);
            if (!Py.TryParseInt(lengthText ?? "0", out var size) || !(size > 0 && size <= 4096))
            {
                Reply(output, 400, new JsonObject { ["error"] = "Expected {\"id\": ...}" });
                return;
            }
            var body = new byte[size];
            var read = 0;
            while (read < size)
            {
                var n = input.Read(body, read, (int)size - read);
                if (n <= 0) break;
                read += n;
            }
            object request;
            try { request = Json.Parse(new UTF8Encoding(false, true).GetString(body, 0, read)); }
            catch (Exception error) when (error is JsonException || error is DecoderFallbackException) { request = null; }
            if (!(request is JsonObject data && data.Get("id") is string id && id.Length > 0))
            {
                Reply(output, 400, new JsonObject { ["error"] = "Expected {\"id\": ...}" });
                return;
            }
            var (status, fields) = ClientDownload.Start(id, client);
            Reply(output, status, fields);
        }

        static readonly Dictionary<int, string> Reasons = new Dictionary<int, string>
        {
            [200] = "OK", [202] = "Accepted", [400] = "Bad Request", [403] = "Forbidden", [404] = "Not Found", [409] = "Conflict", [414] = "Request-URI Too Long",
            [422] = "Unprocessable Entity", [431] = "Request Header Fields Too Large", [501] = "Not Implemented",
            [502] = "Bad Gateway", [503] = "Service Unavailable", [505] = "HTTP Version Not Supported",
        };

        static void Write(Stream output, int status, string contentType, byte[] body, bool closeHeader, bool page = false)
        {
            var head = new StringBuilder()
                .Append("HTTP/1.0 ").Append(status).Append(' ').Append(Reasons.TryGetValue(status, out var reason) ? reason : "").Append("\r\n")
                .Append("Server: TinyHonyakuRouter\r\n")
                .Append("Date: ").Append(DateTime.UtcNow.ToString("r", CultureInfo.InvariantCulture)).Append("\r\n")
                .Append("Content-Type: ").Append(contentType).Append("\r\n");
            if (page) head.Append("Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n")
                .Append("Content-Security-Policy: default-src 'none'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'\r\n");
            if (closeHeader) head.Append("Connection: close\r\n");
            head.Append("Content-Length: ").Append(body.Length).Append("\r\n\r\n");
            var bytes = Encoding.ASCII.GetBytes(head.ToString());
            output.Write(bytes, 0, bytes.Length);
            output.Write(body, 0, body.Length);
            output.Flush();
        }

        static void Reply(Stream output, int status, JsonObject fields) =>
            Write(output, status, "application/json; charset=utf-8",
                  Encoding.UTF8.GetBytes(Json.Serialize(fields, ensureAscii: false)), false);

        // http.server の send_error と同じ形の HTML。
        static void SendError(Stream output, int status, string message)
        {
            var reason = Reasons.TryGetValue(status, out var r) ? r : "";
            var html = "<!DOCTYPE HTML>\n<html lang=\"en\">\n    <head>\n        <meta charset=\"utf-8\">\n"
                       + $"        <title>Error response</title>\n    </head>\n    <body>\n        <h1>Error response</h1>\n"
                       + $"        <p>Error code: {status}</p>\n        <p>Message: {WebUtility.HtmlEncode(message)}.</p>\n"
                       + $"        <p>Error code explanation: {status} - {reason}.</p>\n    </body>\n</html>\n";
            Write(output, status, "text/html;charset=utf-8", Encoding.UTF8.GetBytes(html), true);
        }
    }
}
