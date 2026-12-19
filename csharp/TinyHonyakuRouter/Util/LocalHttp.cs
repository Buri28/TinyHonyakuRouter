// ローカルの Ollama・MTranServer への HTTP の依頼（Python の http.client.HTTPConnection と同じく、プロキシを通さず1回ずつ接続する）。
using System;
using System.IO;
using System.Net;
using System.Text;

namespace TinyHonyakuRouter.Util
{
    sealed class LocalHttpResponse
    {
        public int Status;
        public byte[] Body;
    }

    /// <summary>接続できない・応答が途中で切れたとき（Python の OSError・HTTPException）。</summary>
    sealed class LocalHttpException : Exception
    {
        public LocalHttpException(string message, Exception inner) : base(message, inner) { }

        /// <summary>つなげなかった（相手が待ち受けていない）。時間切れや途中で切れたときは false（相手はいる）。</summary>
        public bool Refused => InnerException is WebException web
            && (web.Status == WebExceptionStatus.ConnectFailure || web.Status == WebExceptionStatus.NameResolutionFailure);
    }

    static class LocalHttp
    {
        /// <summary>依頼を送り、状態コードと本文（maxBytes まで）を返す。body が null なら GET。</summary>
        public static LocalHttpResponse Send(string host, int port, string path, string method, byte[] body,
                                             string contentType, string authorization, int timeoutSeconds,
                                             int maxBytes = int.MaxValue, string cacheControl = null)
        {
            var hostText = host.Contains(":") ? "[" + host + "]" : host;
            var request = (HttpWebRequest)WebRequest.Create($"http://{hostText}:{port}{path}");
            request.Method = method;
            request.Proxy = null;
            request.KeepAlive = false;
            request.AllowAutoRedirect = false;
            request.ServicePoint.Expect100Continue = false;
            request.Timeout = timeoutSeconds * 1000;
            request.ReadWriteTimeout = timeoutSeconds * 1000;
            request.ContentType = contentType;
            if (authorization != null) request.Headers[HttpRequestHeader.Authorization] = authorization;
            if (cacheControl != null) request.Headers[HttpRequestHeader.CacheControl] = cacheControl;
            HttpWebResponse response;
            try
            {
                if (body != null)
                {
                    request.ContentLength = body.Length;
                    using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                }
                try { response = (HttpWebResponse)request.GetResponse(); }
                catch (WebException error) when (error.Response is HttpWebResponse failed) { response = failed; }
                using (response)
                using (var stream = response.GetResponseStream())
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[81920];
                    int read;
                    while (memory.Length < maxBytes
                           && (read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, maxBytes - memory.Length))) > 0)
                        memory.Write(buffer, 0, read);
                    return new LocalHttpResponse { Status = (int)response.StatusCode, Body = memory.ToArray() };
                }
            }
            catch (Exception error) when (error is WebException || error is IOException || error is ProtocolViolationException)
            {
                throw new LocalHttpException(error.Message, error);
            }
        }

        public static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
    }
}
