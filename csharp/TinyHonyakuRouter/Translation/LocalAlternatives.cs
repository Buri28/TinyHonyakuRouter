using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Text;
using System.Threading.Tasks;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Translation
{
    static class LibreTranslation
    {
        public const string Engine = "libretranslate";
        public static bool Configured => !string.IsNullOrWhiteSpace(AppEnv.Get("LIBRETRANSLATE_URL"));
        // API のエラー文の始まり。画面では ScreenError が置き換える
        public const string BadUrl = "Set TINYHONYAKUROUTER_LIBRETRANSLATE_URL";
        const string DefaultUrl = "http://127.0.0.1:5000";

        // Avoid the Windows connection-refused delay on every engine refresh.
        public static bool CanProbe()
        {
            if (Configured || LibreRuntime.Managed) return true;
            try
            {
                return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint =>
                    endpoint.Port == 5000 && (endpoint.Address.Equals(IPAddress.Loopback) || endpoint.Address.Equals(IPAddress.Any)));
            }
            catch (NetworkInformationException) { return false; }
        }

        internal static string CacheControl(bool useCache, string auth) =>
            !useCache && auth != null ? "no-cache" : null;

        static object Call(string path, JsonObject body = null, bool useCache = true)
        {
            if (!Uri.TryCreate(AppEnv.Get("LIBRETRANSLATE_URL", DefaultUrl), UriKind.Absolute, out var uri)
                || uri.Scheme != "http" || !(uri.Host == "127.0.0.1" || uri.Host == "localhost")
                || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new InvalidOperationException(BadUrl + " to a local HTTP address such as http://127.0.0.1:5000.");
            var bytes = body == null ? null : Encoding.UTF8.GetBytes(Json.Serialize(body, ensureAscii: false));
            var (port, auth) = LibreRuntime.Managed ? LibreRuntime.Endpoint(useCache) : (uri.Port, (string)null);
            var result = LocalHttp.Send("127.0.0.1", port, path, bytes == null ? "GET" : "POST", bytes,
                "application/json; charset=utf-8", auth, bytes == null ? 3 : 45, 1 << 20, CacheControl(useCache, auth));
            if (result.Status != 200) throw new InvalidOperationException($"LibreTranslate returned HTTP {result.Status}.");
            return Json.Parse(LocalHttp.StrictUtf8.GetString(result.Body));
        }

        public static List<string[]> Pairs() => Pairs(out _);

        public static List<string[]> Pairs(out bool identified)
        {
            identified = true;
            if (LibreRuntime.Managed) return LibreRuntime.Pairs();
            var languages = Call("/languages") as List<object>;
            if (languages == null) throw new InvalidOperationException("Unexpected LibreTranslate language list.");
            var entries = languages.OfType<JsonObject>().ToList();
            var codes = entries.Select(x => x.Get("code") as string).ToList();
            identified = entries.Count > 0 && entries.Count == languages.Count &&
                codes.All(code => !string.IsNullOrWhiteSpace(code)) &&
                entries.All(row => row.Get("targets") is List<object> targets
                    ? targets.All(t => t is string) : Configured && !row.ContainsKey("targets"));
            return entries.SelectMany(row =>
            {
                var source = row.Get("code") as string;
                var targets = row.Get("targets") is List<object> items ? items.OfType<string>() : Configured ? codes : Enumerable.Empty<string>();
                return targets.Where(target => source != null && source != target && (target == "en" || target == "ja")
                    && !(source == "zh" && target == "en") && Translator.NormalizeSource(source) == source)
                    .Select(target => new[] { source, target });
            }).ToList();
        }

        public static string Translate(string source, string target, string text, bool useCache = true)
        {
            var body = new JsonObject { ["q"] = text, ["source"] = source, ["target"] = target, ["format"] = "text" };
            var key = AppEnv.Get("LIBRETRANSLATE_KEY");
            if (Configured && !string.IsNullOrWhiteSpace(key)) body["api_key"] = key;
            var result = Call("/translate", body, useCache) as JsonObject;
            var answer = result?.Get("translatedText") as string;
            if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException("LibreTranslate returned no translation.");
            return answer;
        }
    }

    /// <summary>ブラウザー内蔵のオンデバイス翻訳（Translator API）。Chrome と Edge は同じ API を持つ。
    /// TinyHonyakuRouter のページを専用プロファイルのブラウザーで開き、ページがポーリングで依頼を受け取って端末内で訳す。
    /// クラウド翻訳には切り替えない（Translator API は端末内のモデルだけを使う）。</summary>
    sealed class BrowserTranslation
    {
        // https://developer.chrome.com/docs/ai/translator-api#supported_languages
        // Router 表記。Chrome に渡すときだけ zh-Hans → zh、nb → no。
        public static readonly BrowserTranslation Chrome = new BrowserTranslation("chrome", "Chrome", "Google Chrome",
            @"Google\Chrome\Application\chrome.exe",
            "en ja zh-Hans zh-Hant ko ar bg bn cs da de el es fi fr he hi hr hu id it kn lt mr nl nb pl pt ro ru sk sl sv ta te th tr uk vi",
            new Dictionary<string, string> { ["zh-Hans"] = "zh", ["nb"] = "no" });

        // https://learn.microsoft.com/microsoft-edge/web-ai/translator-api（言語の一覧は公開されていない）
        // Edge 159 安定版で Translator.availability() が ja・en のどちらにも downloadable を返したコード（2026-12-16 確認）。
        // in・iw・jw・mo・sh・no・zh は he などの別名なので除いた。
        public static readonly BrowserTranslation Edge = new BrowserTranslation("edge", "Edge", "Microsoft Edge",
            @"Microsoft\Edge\Application\msedge.exe",
            "en ja zh-Hans zh-Hant af am ar as az ba be bg bn bo bs ca ce cs cv cy da de dv dz el es et eu fa fi fj fo fr ga gl gu ha haw he hi hr ht hu hy id ig is it iu jv ka kk km kn ko ks ku ky la lb lg ln lo lt lv mg mi mk ml mr ms mt mww my nb ne nl ny oc or pa pl prs ps pt rn ro ru rw sa sd si sk sl sm sn so sq sr-Latn st su sv sw ta te tg th ti tk tn to tr tt ty ug uk ur uz vi xh yo yue zu",
            new Dictionary<string, string>());

        public static readonly BrowserTranslation[] All = { Chrome, Edge };
        public static BrowserTranslation For(object engine) => All.FirstOrDefault(browser => Equals(browser.Engine, engine));
        public static BrowserTranslation ForPage(string path) => All.FirstOrDefault(browser =>
            path == browser.Page || path == browser.Page + ".js" || path == browser.Page + "/poll");

        public readonly string Engine, Name, Product, Page;
        internal readonly string[] Sources;
        internal readonly Dictionary<string, string> BrowserCodes;
        readonly string relativeExecutable;
        readonly string[] supported;
        readonly string preparedKey;
        readonly object sync = new object();
        string worker;
        DateTime lastPoll;
        static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);
        List<string[]> ready = new List<string[]>();
        Job job;

        BrowserTranslation(string engine, string name, string product, string executable, string sources, Dictionary<string, string> codes)
        {
            Engine = engine;
            Name = name;
            Product = product;
            Page = "/" + engine + "-translation";
            relativeExecutable = executable;
            Sources = sources.Split(' ');
            BrowserCodes = codes;
            supported = Sources.SelectMany(source => new[] { "ja", "en" }
                .Where(target => target != source).Select(target => source + "-" + target)).ToArray();
            preparedKey = engine + "_translation_prepared";
        }

        sealed class Job
        {
            public string Id = Guid.NewGuid().ToString("N");
            public string Source, Target, Text, Worker;
            public bool Sent;
            public string Error;
            public TaskCompletionSource<string> Result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>ブラウザーの実行ファイル（ユーザー別・全ユーザーの既定の場所、無ければ App Paths）。無ければ null。</summary>
        public string Executable()
        {
            var folders = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            };
            var installed = folders.Where(folder => !string.IsNullOrEmpty(folder))
                .Select(folder => Path.Combine(folder, relativeExecutable)).FirstOrDefault(File.Exists);
            return installed ?? AppPath(Path.GetFileName(relativeExecutable));
        }

        internal static string AppPath(string file)
        {
            var entry = @"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + file;
            foreach (var hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
            {
                try
                {
                    var path = (Microsoft.Win32.Registry.GetValue(hive + entry, "", null) as string)?.Trim().Trim('"');
                    if (File.Exists(path) && string.Equals(Path.GetFileName(path), file, StringComparison.OrdinalIgnoreCase))
                        return path;
                }
                catch (Exception error) when (error is System.Security.SecurityException || error is UnauthorizedAccessException || error is IOException)
                { }
            }
            return null;
        }

        internal static string Version(string executable)
        {
            try { return executable == null ? null : FileVersionInfo.GetVersionInfo(executable).ProductVersion; }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { return null; }
        }

        /// <summary>このブラウザーのページを開いたのが、そのブラウザー本体か（Chrome のページを Edge で開いても Chrome として扱わない）。</summary>
        public bool MatchesUserAgent(string agent)
        {
            if (string.IsNullOrEmpty(agent)) return false;
            var edge = agent.Contains(" Edg/");
            // ヘッドレスで起動したときは Chrome/ ではなく HeadlessChrome/ になる（Edge は Edg/ が付く）。
            return this == Edge ? edge : (agent.Contains(" Chrome/") || agent.Contains(" HeadlessChrome/")) && !edge && !agent.Contains(" OPR/");
        }

        internal JsonObject CodesJson()
        {
            var codes = new JsonObject();
            foreach (var pair in BrowserCodes) codes[pair.Key] = pair.Value;
            return codes;
        }

        public bool Supports(string source, string target) => supported.Contains(source + "-" + target);
        public string Normalize(string source) => Sources.FirstOrDefault(code =>
            string.Equals(code, source == "no" ? "nb" : source, StringComparison.OrdinalIgnoreCase));
        static string[] ParsePair(string pair)
        {
            int split = pair.LastIndexOf('-');
            return new[] { pair.Substring(0, split), pair.Substring(split + 1) };
        }
        internal bool SupportsApi() => VersionSupportsApi(Version(Executable()));
        internal bool VersionSupportsApi(string version) =>
            int.TryParse(version?.Split('.')[0], out var major) && major >= (this == Chrome ? 138 : 148);

        internal static Func<BrowserTranslation, bool> BrowserSupported;
        internal volatile string RequestedPair;
        HashSet<string> unavailable = new HashSet<string>();
        internal bool Unavailable(string pair) { lock (sync) return Alive && unavailable.Contains(pair); }
        internal Func<bool> StartBackground;
        internal event Action ReadyChanged;
        internal List<string> Prepared() => (Settings.Load().Get(preparedKey) as List<object> ?? new List<object>())
            .OfType<string>().Where(supported.Contains).ToList();
        // An interrupted download can already be present on the first background poll.
        // Persist the verified pair even when the page reports no change after approval.
        internal void RememberReady(string source, string target)
        {
            lock (sync)
            {
                var pair = source + "-" + target;
                if (!Alive || !ready.Any(p => p[0] == source && p[1] == target))
                    throw new InvalidOperationException("Browser disconnected during setup.");
                var pairs = Prepared();
                if (pairs.Contains(pair)) return;
                pairs.Add(pair);
                Settings.UpdateExisting(new JsonObject { [preparedKey] = pairs });
            }
        }

        public List<string[]> OfferedPairs()
        {
            lock (sync) if (Alive) return ready.ToList();
            if (BrowserSupported?.Invoke(this) == false) return new List<string[]>();
            return Prepared().Select(ParsePair).ToList();
        }

        internal void Disconnect()
        {
            lock (sync) { IdleAfterCancel = false; worker = null; ready.Clear(); job?.Result.TrySetResult(null); }
        }

        public bool EnsureReady(string source, string target)
        {
            if (Pairs().Any(p => p[0] == source && p[1] == target)) return true;
            if (!Prepared().Contains(source + "-" + target) || StartBackground?.Invoke() != true) return false;
            // 専用プロファイルのブラウザーを裏で起動してから、ページがつながるまで待つ（Edge は初回の起動が遅い）。
            var deadline = DateTime.UtcNow.AddSeconds(15);
            lock (sync)
            {
                while (!Alive || !ready.Any(p => p[0] == source && p[1] == target))
                {
                    var remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero) return false;
                    Monitor.Wait(sync, remaining);
                }
                return true;
            }
        }

        bool Alive => worker != null && DateTime.UtcNow - lastPoll < Lifetime;
        internal volatile bool DesktopEnabled;
        internal volatile bool ClosingBackground;
        internal volatile bool Acquiring;
        internal volatile string AbortToken;
        internal volatile bool IdleAfterCancel;
        internal DateTime IdleUntil;
        internal volatile JsonObject Acquisition;
        public bool Enabled => Acquiring || IdleAfterCancel || DesktopEnabled || AppEnv.Get(Engine.ToUpperInvariant() + "_TRANSLATION") == "1" || Prepared().Count > 0;
        public bool Connected { get { lock (sync) return Alive; } }
        public List<string[]> Pairs() { lock (sync) return Alive ? ready.ToList() : new List<string[]>(); }

        public JsonObject Poll(JsonObject data)
        {
            if (!(data.Get("worker") is string id) || !Guid.TryParseExact(id, "N", out _))
                throw new ArgumentException("Invalid browser worker.");
            lock (sync)
            {
                if (ClosingBackground && Equals(data.Get("background"), true))
                    return new JsonObject { ["close"] = true };
                if (Equals(data.Get("disconnect"), true))
                {
                    if (worker == id) Disconnect();
                    return new JsonObject();
                }
                if (Alive && worker != id) return new JsonObject { ["busy"] = true };
                var wasAlive = Alive;
                var previousPairs = wasAlive ? ready.Select(p => string.Join("-", p)).ToList() : new List<string>();
                worker = id;
                lastPoll = DateTime.UtcNow;
                var pairs = data.Get("pairs") as List<object> ?? new List<object>();
                if (data.Get("unavailable") is List<object> blocked)
                    unavailable = new HashSet<string>(blocked.OfType<string>());
                else if (!wasAlive) unavailable.Clear();
                var currentPairs = supported.Where(p => pairs.Contains(p)).ToList();
                bool changed = !wasAlive || !previousPairs.SequenceEqual(currentPairs);
                ready = currentPairs.Select(ParsePair).ToList();
                if ((DesktopEnabled || StartBackground != null) && Equals(data.Get("recordSetup"), true) && changed)
                {
                    var previous = Prepared();

                    if (!previous.SequenceEqual(currentPairs))
                    {
                        try { Settings.UpdateExisting(new JsonObject { [preparedKey] = currentPairs }); }
                        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                        { Log.Write($"could not save {Name} translation preparation: " + error.Message); }
                    }
                }
                Monitor.PulseAll(sync);
                if (changed) ReadyChanged?.Invoke();
                if (Acquiring && Equals(data.Get("background"), true))
                    Acquisition = data.Get("acquisition") as JsonObject;
                if (Equals(data.Get("background"), true))
                {
                    if (AbortToken != null) return new JsonObject { ["abort"] = AbortToken };
                    if (IdleAfterCancel && DateTime.UtcNow >= IdleUntil) IdleAfterCancel = false;
                    if (!Acquiring && !IdleAfterCancel && currentPairs.Count == 0)
                        return new JsonObject { ["close"] = true };
                }
                // 訳している間にページが送る生存確認（keepalive）には、ジョブも準備の依頼も渡さない（ページは応答を読まない）
                if (Equals(data.Get("keepalive"), true)) return new JsonObject();
                var direction = RequestedPair;
                if (direction != null && !Equals(data.Get("background"), true) && !Equals(data.Get("preparing"), true))
                {
                    RequestedPair = null;
                    return new JsonObject { ["setup"] = ParsePair(direction) };
                }
                if (job != null && job.Worker == id)
                {
                    if (Equals(data.Get("job"), job.Id) && job.Sent)
                    {
                        if (data.Get("answer") is string answer && !string.IsNullOrWhiteSpace(answer))
                            job.Result.TrySetResult(answer);
                        else
                        {
                            // ブラウザーが返した失敗の理由（Translator API の例外名と文）を、API の応答とログに出す。
                            if (data.Get("error") is string reason && reason.Length > 0)
                                job.Error = reason.Length > 300 ? reason.Substring(0, 300) : reason;
                            job.Result.TrySetResult(null);
                        }
                    }
                    if (!job.Sent)
                    {
                        job.Sent = true;
                        return new JsonObject { ["id"] = job.Id, ["source"] = job.Source, ["target"] = job.Target, ["text"] = job.Text };
                    }
                }
                return new JsonObject();
            }
        }

        /// <summary>Chrome のページは1行ずつ訳すので、待つ時間を行数に合わせて延ばす（1行 3 秒の余裕。実測は 15 行で約 1.2 秒。上限 2 分）。</summary>
        internal TimeSpan AnswerTimeout(string text)
        {
            var lines = this == Chrome ? text.Split('\n').Count(line => line.Trim().Length > 0) : 1;
            return TimeSpan.FromSeconds(Math.Min(120, 17 + 3 * Math.Max(1, lines)));
        }

        public string Translate(string source, string target, string text, bool retry = true)
        {
            Job pending;
            lock (sync)
            {
                if (!Alive || !ready.Any(p => p[0] == source && p[1] == target))
                    throw new InvalidOperationException($"Open the {Name} translation page and prepare this direction.");
                if (job != null) throw new InvalidOperationException($"{Name} translation is busy.");
                job = pending = new Job { Source = source, Target = target, Text = text, Worker = worker };
            }
            try
            {
                // If a tab disappeared without pagehide, never retry a job already handed to the browser.
                if (retry && !pending.Result.Task.Wait(Lifetime))
                {
                    bool stale;
                    lock (sync)
                    {
                        stale = !pending.Sent && job == pending && (!Alive || worker != pending.Worker);
                        if (stale) job = null;
                    }
                    if (stale)
                    {
                        if (EnsureReady(source, target)) return Translate(source, target, text, false);
                        throw new InvalidOperationException($"{Name} translation disconnected.");
                    }
                }
                if (!pending.Result.Task.Wait(AnswerTimeout(text)))
                    throw new InvalidOperationException($"{Name} translation did not answer. Keep its tab open.");
                var translation = pending.Result.Task.Result;
                if (translation != null) return translation;
                if (pending.Error != null) Log.Write($"{Name} translation failed: {pending.Error}");
                throw new InvalidOperationException($"{Name} translation failed." + (pending.Error == null ? "" : " " + pending.Error));
            }
            finally { lock (sync) if (job == pending) job = null; }
        }

        /// <summary>/engines の browsers に出す状態（導入・版・準備した方向・接続中か）。</summary>
        public JsonObject Status(Func<BrowserTranslation, string> executable = null)
        {
            var path = (executable ?? (b => b.Executable()))(this);
            var status = new JsonObject
            {
                ["name"] = Product, ["installed"] = path != null, ["version"] = Version(path), ["api"] = "Translator API",
                ["on_device"] = true, ["prepared"] = OfferedPairs().Select(p => (object)new List<object> { p[0], p[1] }).ToList(),
                ["connected"] = Connected, ["sources"] = Sources.Cast<object>().ToList(), ["targets"] = new List<object> { "ja", "en" },
            };
            if (path == null) status["reason"] = $"{Product} is not installed.";
            return status;
        }
    }
}
