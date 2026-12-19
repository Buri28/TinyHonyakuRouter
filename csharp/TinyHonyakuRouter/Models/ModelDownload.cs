// 利用者が GUI で承認した後だけのモデルの取得。もとの Python 版と同じ動き・同じ文。
// POST /translate そのものは取得しない（モデルが無ければ 409）。GUI がまず取得案（エンジン・モデル・取得元・見込み容量・保存先）を
// 出し、「ダウンロード」を押した後にだけ Run を呼ぶ。それまではどこにも何も送らない。
// - Ollama：POST /api/pull（stream）で translategemma:4b。Ollama が動いていること。
// - MTranServer：5.7.1 にはモデルを取得させる HTTP API が無いので、その方向の短い翻訳の依頼を送って取得させる。
//   "model" は送らない（"accurate" は大きなモデルの取得を始める）。進み具合は方向のフォルダの *.download の大きさ。
// - 内蔵（Bergamot 英日 intgemm）：Firefox と同じ Mozilla Remote Settings の translations-models-v2 から4ファイル。
//   添付ファイル（zstd）と展開後の sha256・大きさを照合してから置く。既存のファイルは上書きしない。
// - 内蔵（Bergamot 〇〇語→英）：同じ一覧から、その言語の記録を BergamotModels.Select で選び、同じ照合をして
//   bergamot-<言語>-en に置き、最後に manifest.json を書く（そろうまで使わない）。読んだ一覧は訳せる言語の一覧として保存する。
// - 〇〇語→日本語は英語を経由するので、〇〇語→英と英→日の取得を1つの取得案（id を + でつなぐ）にまとめて、順に取得する。
//   Python 版は Node.js で展開したが、C# 版は Zstd.cs で展開する。
// - ctranslate2：版を固定した追加部品と照合済みのモデルを取得する。
// 同時に1件だけ（2件目は DownloadError）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Models
{
    /// <summary>利用者に見せる文の付いた失敗。</summary>
    sealed class DownloadError : Exception
    {
        public DownloadError(string message) : base(message) { }
    }

    /// <summary>「中止」で止まった。</summary>
    sealed class DownloadCancelled : Exception
    {
        public DownloadCancelled() : base("cancelled") { }
    }

    /// <summary>「中止」で立てる。登録した接続を閉じ、読み待ちをすぐ終わらせる。</summary>
    sealed class DownloadCancel
    {
        readonly object sync = new object();
        readonly List<Action> closers = new List<Action>();
        volatile bool set;

        public bool IsSet => set;

        public void Add(Action close)
        {
            bool now;
            lock (sync)
            {
                closers.Add(close);
                now = set;
            }
            if (now) Quiet(close);
        }

        public void Cancel()
        {
            List<Action> list;
            lock (sync)
            {
                set = true;
                list = closers.ToList();
            }
            foreach (var close in list) Quiet(close);
        }

        public void Check()
        {
            if (set) throw new DownloadCancelled();
        }

        static void Quiet(Action close)
        {
            try { close(); } catch (Exception) { }
        }
    }

    sealed class DownloadOffer
    {
        public string Id, Engine, Model, Source, Size, Destination;
        /// <summary>置くファイルの大きさの見込み（分からなければ null）。まとめた取得案の合計に使う。</summary>
        public long? Bytes;
        /// <summary>まとめた取得案の各部分（1つの取得なら null）。</summary>
        public List<DownloadOffer> Parts;
        /// <summary>MTranServer に取得させる部分があるか（中止の文を MTranServer 用にする。まとめた取得案の一部でも）。</summary>
        public bool UsesMtran => Engine == Engines.MtranEngine || (Parts?.Any(part => part.Engine == Engines.MtranEngine) ?? false);
    }

    static partial class ModelDownload
    {
        public static string OllamaPage => "https://ollama.com/library/" + Engines.OllamaModel;
        public const string BergamotSourceDefault = "https://firefox.settings.services.mozilla.com/v1";
        public const string BergamotCollection = "/buckets/main/collections/translations-models-v2/records";
        static readonly Dictionary<string, string> MtranSamples = new Dictionary<string, string> { ["en"] = "Hello.", ["ja"] = "こんにちは。" };
        const int Chunk = 1 << 16;
        static int active;

        /// <summary>format_size：Ollama のページと同じ 1000 ごとの単位（"3.3 GB"）。</summary>
        public static string FormatSize(long size)
        {
            double amount = size;
            foreach (var unit in new[] { "B", "KB", "MB", "GB" })
            {
                if (amount < 1000 || unit == "GB")
                    return unit == "B" ? $"{(long)amount} B" : amount.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + unit;
                amount /= 1000;
            }
            return size + " B";
        }

        public static bool Busy => Volatile.Read(ref active) != 0;

        /// <summary>取得と同じ印を取り、その間は取得を始めさせない（モデルの削除に使う）。取れなければ false。</summary>
        public static bool TryHold() => Interlocked.CompareExchange(ref active, 1, 0) == 0;

        public static void Release() => Volatile.Write(ref active, 0);

        // ---- 取得案

        public static string BergamotSource => AppEnv.Get("BERGAMOT_SOURCE", BergamotSourceDefault).TrimEnd('/');

        public static DownloadOffer BuiltinOffer() => new DownloadOffer
        {
            Id = "builtin", Engine = "builtin", Model = Engines.BuiltinModel,
            Source = I18n.Tr("download.source_builtin", ("url", BergamotSource + BergamotCollection)),
            Size = I18n.Tr("download.size_builtin", ("size", FormatSize(Engines.BuiltinFiles.Sum(f => f.Size)))),
            Bytes = Engines.BuiltinFiles.Sum(f => f.Size),
            Destination = Py.PathText(Engines.BuiltinDir()),
        };

        /// <summary>内蔵翻訳の「〇〇語→英語」のモデル（Mozilla の一覧に無い言語は null）。</summary>
        public static DownloadOffer BergamotOffer(string from)
        {
            var pair = BergamotModels.Find(from);
            if (pair == null) return null;
            var size = pair.Files.Sum(f => f.Size);
            return new DownloadOffer
            {
                Id = pair.Name, Engine = "builtin", Model = pair.Name,
                Source = I18n.Tr("download.source_builtin", ("url", BergamotSource + BergamotCollection)),
                Size = I18n.Tr("download.size_bergamot", ("download", FormatSize(pair.Files.Sum(f => f.Download))), ("size", FormatSize(size))),
                Bytes = size,
                Destination = Py.PathText(BergamotModels.Folder(pair.From)),
            };
        }

        /// <summary>順に取得する取得案を1つにまとめる（〇〇語→英と英→日）。id は + でつなぐ。</summary>
        public static DownloadOffer Combine(params DownloadOffer[] parts)
        {
            var known = parts.All(p => p.Bytes != null);
            var sizes = string.Join(Environment.NewLine, parts.Select(p => p.Model + ": " + p.Size));
            return new DownloadOffer
            {
                Id = string.Join("+", parts.Select(p => p.Id)),
                Engine = string.Join(" + ", parts.Select(p => p.Engine).Distinct()),
                Model = string.Join(" + ", parts.Select(p => p.Model)),
                Source = string.Join(Environment.NewLine, parts.Select(p => p.Source).Distinct()),
                Size = known ? sizes + Environment.NewLine + I18n.Tr("download.size_total", ("size", FormatSize(parts.Sum(p => p.Bytes.Value)))) : sizes,
                Bytes = known ? parts.Sum(p => p.Bytes.Value) : (long?)null,
                Destination = string.Join(Environment.NewLine, parts.Select(p => p.Destination).Distinct()),
                Parts = parts.ToList(),
            };
        }

        public static DownloadOffer MtranOffer(string source, string target)
        {
            var direction = source + "_" + target;
            string url, modelDir;
            try
            {
                var settings = Mtran.Read();
                url = $"http://{settings.Host}:{settings.Port}";
                modelDir = settings.ModelDir;
            }
            catch (MtranException)
            {
                url = AppEnv.Get("MTRAN_URL", "http://127.0.0.1:8989");
                modelDir = AppEnv.MtranModelRoot;
            }
            return new DownloadOffer
            {
                Id = "mtran:" + direction, Engine = Engines.MtranEngine, Model = $"{Engines.MtranModel} / {direction}",
                Source = I18n.Tr("download.source_mtran", ("url", url)), Size = I18n.Tr("download.size_unknown"),
                Destination = Py.PathText(Path.Combine(modelDir, direction)),
            };
        }

        public static DownloadOffer OllamaOffer() => new DownloadOffer
        {
            Id = "ollama", Engine = "ollama", Model = Engines.OllamaModel,
            Source = I18n.Tr("download.source_ollama", ("url", OllamaPage)), Size = I18n.Tr("download.size_ollama"),
            Destination = I18n.Tr("download.dest_ollama"),
        };

        static readonly string[][] MtranPairs = { new[] { "en", "ja" }, new[] { "ja", "en" } };

        internal static Func<BrowserTranslation, string, string, DownloadCancel, string> PrepareBrowser;

        internal static Func<string, string, DownloadCancel, string> PrepareLibre;
        static string Direction(string from, string to, bool ready) => from + " → " + to + (ready ? (I18n.Current == "ja" ? "（準備済み）" : " (ready)") :
                    (I18n.Current == "ja" ? "（モデル未準備）" : " (setup required)"));

        internal static bool IsSetup(string id) => id?.StartsWith("browser:", StringComparison.Ordinal) == true
            || id?.StartsWith("libre:", StringComparison.Ordinal) == true;

        static DownloadOffer LibreOffer(string from, string to)
        {
            if (PrepareLibre == null || from == null || from == to || (to != "ja" && to != "en")) return null;
            try
            {
                if (!LibreTranslation.CanProbe()) return null;
                var managed = LibreRuntime.Managed;
                var model = LibreRuntime.Models.FirstOrDefault(m => m.Source == from && m.Target == to);
                if (managed && model == null) return null;
                var pairs = LibreTranslation.Pairs(out var identified);
                if (!identified) return null;
                var ready = pairs.Any(p => p[0] == from && p[1] == to);
                if (!ready && model == null) return null;
                return new DownloadOffer {
                    Id = $"libre:{from}:{to}", Engine = LibreTranslation.Engine,
                    Model = Direction(from, to, ready),
                    Source = ready ? "LibreTranslate" : managed
                        ? LibreRuntime.T("LibreTranslate の設定画面で準備してください", "Prepare in LibreTranslate settings")
                        : LibreRuntime.T("接続先の LibreTranslate にモデルを追加してください", "Add the model on the LibreTranslate server"),
                    Size = managed && !model.Present ? FormatSize(model.Bytes) : "0 B",
                    Destination = managed ? model.Folder : "LibreTranslate"
                };
            }
            catch (Exception ex) { Log.Write("LibreTranslate probe: " + ex.Message); return null; }
        }

        static DownloadOffer BrowserOffer(BrowserTranslation browser, string from, string to)
        {
            var pair = from + "-" + to;
            if (browser == null || !browser.Supports(from, to) || BrowserTranslation.BrowserSupported?.Invoke(browser) != true
                || browser.Unavailable(pair)) return null;
            var ready = browser.OfferedPairs().Any(p => p[0] == from && p[1] == to);
            var ja = I18n.Current == "ja";
            return new DownloadOffer {
                Id = $"browser:{browser.Engine}:{from}:{to}", Engine = browser.Engine,
                Model = Direction(from, to, ready),
                Source = ready ? browser.Product : browser.Product + (ja ? " で「取得」を押してください" : " - click the download button in the browser"),
                Size = ready ? "0 B" : (ja ? "ブラウザーで管理" : "Managed by browser"),
                Destination = browser.Name + (ja ? " 翻訳専用プロファイル" : " translation profile")
            };
        }

        public static List<DownloadOffer> ExternalOffers(string source, string target, string engine = null, string text = null)
        {
            var offers = OffersFor(source, target, engine, text);
            if ((engine == null || engine == LibreTranslation.Engine) &&
                LibreOffer(Translator.NormalizeSource(source), target) is DownloadOffer libre) offers.Add(libre);
            if (source == "zh") source = string.IsNullOrEmpty(text) ? "zh-Hans" : Language.ChineseVariant(text);
            foreach (var browser in BrowserTranslation.All)
            {
                if (engine != null && engine != browser.Engine) continue;
                var offer = BrowserOffer(browser, browser.Normalize(source), target);
                if (offer != null) offers.Add(offer);
            }
            return offers;
        }

        public static DownloadOffer OfferById(string id)
        {
            if (id.StartsWith("libre:", StringComparison.Ordinal))
            {
                var tokens = id.Split(':');
                if (tokens.Length == 3 && LibreOffer(tokens[1], tokens[2]) is DownloadOffer libre) return libre;
                throw new ArgumentException(id);
            }
            if (id.StartsWith("browser:", StringComparison.Ordinal))
            {
                var parts = id.Split(':');
                if (parts.Length == 4 && BrowserOffer(BrowserTranslation.For(parts[1]), parts[2], parts[3]) is DownloadOffer offer)
                    return offer;
                throw new ArgumentException(id);
            }
            if (id.Contains("+"))
            {
                var parts = id.Split('+');
                if (parts.Length < 2 || parts.Any(part => part.Length == 0 || IsSetup(part))) throw new ArgumentException(id);
                return Combine(parts.Select(OfferById).ToArray());
            }
            if (id == "builtin") return BuiltinOffer();
            var bergamot = BergamotModels.Pairs.FirstOrDefault(pair => pair.Name == id);
            if (bergamot != null) return BergamotOffer(bergamot.From);
            if (id == "ollama") return OllamaOffer();
            if (id == OpusAddonId) return OpusOffer(null);
            var opus = OpusModels.All.FirstOrDefault(model => model.Name == id);
            if (opus != null) return OpusOffer(opus);
            if (id.StartsWith("mtran:"))
            {
                var pair = id.Substring(6).Split('_');
                if (pair.Length == 2 && MtranPairs.Any(p => p[0] == pair[0] && p[1] == pair[1])) return MtranOffer(pair[0], pair[1]);
            }
            throw new ArgumentException(id);
        }

        /// <summary>builtin_missing：内蔵のモデルのファイル（実行環境ではなく）が足りない。</summary>
        public static bool BuiltinMissing() => !Engines.BuiltinComplete(Engines.BuiltinDir());

        /// <summary>offers_for：source → target を訳せるようにするモデル（409 の後の確認で並べる）。
        /// 手元の確認と /engines と同じ状態の確認だけをする（取得の依頼はしない）。engine を渡すとそのエンジンだけ。
        /// 英語を経由して訳す方向（〇〇語→ja、opus-mt-zh-ja の無い zh→ja）は、〇〇語→en と en→ja の足りないものをまとめて勧める
        /// （engine は en→ja の段に使う）。取得するモデルが内蔵翻訳用だけの候補を先に並べる。text は中国語の簡体字・繁体字を見分けるのに使う。</summary>
        public static List<DownloadOffer> OffersFor(string source, string target, string engine = null, string text = null)
        {
            if (BrowserTranslation.For(engine) != null || source == null || target == null) return new List<DownloadOffer>();
            var normalized = Translator.NormalizeSource(source);
            if (normalized == null || !(target == "en" || target == "ja")) return new List<DownloadOffer>();
            source = normalized;
            var offers = source == "zh" || !Translator.ViaEnglish(source, target) ? DirectOffers(source, target, engine) : new List<DownloadOffer>();
            if (Translator.ViaEnglish(source, target) && BuiltinHost.RuntimeProblem() == null)
            {
                var middle = source == "zh" ? Translator.ChineseViaEnglish(text ?? "") : source;
                var firstReady = BergamotModels.Ready(middle) != null;
                var first = firstReady ? null : BergamotOffer(middle);
                // 1段目を用意できなければ、2段目だけを取っても訳せない
                if (firstReady || first != null)
                {
                    var secondReady = Engines.Choose("en", target, Engines.Selection) != null;
                    if (secondReady)
                    {
                        if (first != null) offers.Add(first);
                    }
                    else offers.AddRange(DirectOffers("en", target, engine).Select(second => first == null ? second : Combine(first, second)));
                }
            }
            return offers.OrderByDescending(offer => offer.Engine == "builtin").ToList();
        }

        static List<DownloadOffer> DirectOffers(string source, string target, string engine)
        {
            var offers = new List<DownloadOffer>();
            // 内蔵翻訳の「〇〇語→英語」（実行環境が無ければ取っても使えない）
            if ((engine == null || engine == "builtin") && target == "en" && source != "ja" && source != "zh"
                && BergamotModels.Ready(source) == null && BuiltinHost.RuntimeProblem() == null)
            {
                var offer = BergamotOffer(source);
                if (offer != null) offers.Add(offer);
            }
            // Bergamot の実行環境が無ければ、ファイルを取ってもこの翻訳には使えない。
            if ((engine == null || engine == "builtin") && source == "en" && target == "ja" && BuiltinMissing()
                && Engines.BuiltinProblem() != Engines.BuiltinRuntimeMissing)
                offers.Add(BuiltinOffer());
            // 並びは、この PC だけで済むもの（builtin・ctranslate2）が先、別のアプリが要るもの（MTranServer・Ollama）が後
            if ((engine == null || engine == "ctranslate2") && OpusSourceAvailable)
                offers.AddRange(OpusModels.All.Where(m => m.Source == source && m.Target == target && OpusRuntime.Problem(m) != null)
                    .Select(OpusOffer));
            if ((engine == null || engine == Engines.MtranEngine) && MtranPairs.Any(p => p[0] == source && p[1] == target))
            {
                try
                {
                    var modelDir = Mtran.Read().ModelDir;
                    // MTranServer が入っていなければ、取得できないので勧めない
                    if (!Mtran.Ready(modelDir, source, target) && Mtran.Present()) offers.Add(MtranOffer(source, target));
                }
                catch (MtranException) { }  // URL の設定が誤り：それを通しては何も取れない
            }
            if ((engine == null || engine == "ollama") && new[] { source, target }.OrderBy(x => x).SequenceEqual(new[] { "en", "ja" }))
            {
                bool installed, present = true;
                try { installed = Ollama.Installed().Contains(Engines.OllamaModel); }
                catch (OllamaException error)
                {
                    // 動いていない：exe があれば勧め、承認の後に起動を頼む。exe も無ければ勧めない
                    installed = false;
                    present = !error.Unreachable || Ollama.ExeFound();
                }
                if (!installed && present) offers.Add(OllamaOffer());
            }
            // エンジンを省いた依頼では、同じ優先度の中でメイン画面で選んでいるエンジンを先にする。
            var selected = engine == null ? Engines.Selection?.Engine : null;
            if (selected != null)
                offers = offers.Where(o => o.Engine == selected).Concat(offers.Where(o => o.Engine != selected)).ToList();
            return offers;
        }

        /// <summary>storage_offer：モデル管理の「未ダウンロード」の行の取得案（無ければ null）。内蔵は4ファイルの一部しか無いときも出す。</summary>
        public static DownloadOffer StorageOffer(StorageRow row)
        {
            if (!string.IsNullOrEmpty(row.Error) || !string.IsNullOrEmpty(row.Unavailable)) return null;
            if (row.Engine == "builtin" && row.Model != Engines.BuiltinModel)
            {
                var pair = BergamotModels.Pairs.FirstOrDefault(p => p.Name == row.Model);
                return pair != null && BergamotModels.Ready(pair.From) == null ? BergamotOffer(pair.From) : null;
            }
            if (row.Engine == "ctranslate2")
            {
                if (!OpusSourceAvailable) return null;
                if (row.Model == OpusAddonId) return OpusRuntime.Installed ? null : OpusOffer(null);
                var opus = OpusModels.All.FirstOrDefault(m => m.Name == row.Model);
                return opus != null && OpusRuntime.Problem(opus) != null ? OpusOffer(opus) : null;
            }
            if (row.Engine == "builtin") return BuiltinMissing() ? BuiltinOffer() : null;
            if (row.Size != null) return null;
            if (row.Engine == "ollama" && row.Model == Engines.OllamaModel) return OllamaOffer();
            if (row.Engine == Engines.MtranEngine)
            {
                var direction = Py.Strip(row.Model.Split('/').Last());
                try { return OfferById("mtran:" + direction); }
                catch (ArgumentException) { return null; }
            }
            return null;
        }

        // ---- 取得

        /// <summary>承認の後に取得する。progress(受け取った量, 全体の大きさか null) はこのスレッドから呼ぶ。
        /// 利用者に見せる文を返す。失敗は DownloadError、中止は DownloadCancelled。</summary>
        public static string Run(string offerId, Action<long, long?> progress, DownloadCancel cancel)
        {
            if (Interlocked.CompareExchange(ref active, 1, 0) != 0) throw new DownloadError(I18n.Tr("download.err.busy"));
            try
            {
                return Execute(offerId, progress, cancel);
            }
            finally
            {
                Volatile.Write(ref active, 0);
            }
        }

        /// <summary>Run の中身。取得の印（TryHold）は呼ぶ側が取り、終わったら Release する（ClientDownload は依頼を受けた時点で印を取る）。</summary>
        public static string Execute(string offerId, Action<long, long?> progress, DownloadCancel cancel)
        {
            {
                if (IsSetup(offerId))
                {
                    var offer = OfferById(offerId);
                    var parts = offer.Id.Split(':');
                    if (offer.Engine == LibreTranslation.Engine)
                        return PrepareLibre?.Invoke(parts[1], parts[2], cancel) ?? throw new DownloadCancelled();
                    return PrepareBrowser?.Invoke(BrowserTranslation.For(offer.Engine), parts[2], parts[3], cancel)
                        ?? throw new DownloadError(I18n.Tr("download.err.unknown"));
                }
                if (offerId.Contains("+"))
                {
                    // まとめた取得案：順に取得する（進み具合は前の部分の分を足して出す）
                    var messages = new List<string>();
                    long before = 0;
                    foreach (var part in offerId.Split('+'))
                    {
                        if (part.Length == 0) throw new DownloadError(I18n.Tr("download.err.unknown"));
                        long last = 0;
                        var offset = before;
                        messages.Add(Execute(part, (done, total) =>
                        {
                            last = done;
                            progress(offset + done, total == null ? (long?)null : offset + total.Value);
                        }, cancel));
                        before += last;
                    }
                    return string.Join(Environment.NewLine, messages);
                }
                if (offerId == "ollama") return PullOllama(progress, cancel);
                var bergamot = BergamotModels.Pairs.FirstOrDefault(pair => pair.Name == offerId);
                if (bergamot != null) return FetchBergamot(bergamot.From, progress, cancel);
                if (offerId == "builtin") return FetchBuiltin(progress, cancel);
                if (offerId == OpusAddonId) return FetchOpus(null, progress, cancel);
                var opus = OpusModels.All.FirstOrDefault(model => model.Name == offerId);
                if (opus != null) return FetchOpus(opus, progress, cancel);
                if (offerId.StartsWith("mtran:"))
                {
                    var pair = offerId.Substring(6).Split('_');
                    if (pair.Length == 2 && MtranPairs.Any(p => p[0] == pair[0] && p[1] == pair[1]))
                        return PrepareMtran(pair[0], pair[1], progress, cancel);
                }
                throw new DownloadError(I18n.Tr("download.err.unknown"));
            }
        }

        static HttpWebRequest Local(string host, int port, string path, string method, int timeoutSeconds)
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
            return request;
        }

        static HttpWebResponse Respond(HttpWebRequest request)
        {
            try { return (HttpWebResponse)request.GetResponse(); }
            catch (WebException error) when (error.Response is HttpWebResponse failed) { return failed; }
        }

        static string PullOllama(Action<long, long?> progress, DownloadCancel cancel)
        {
            try { Ollama.Ping(); }
            catch (OllamaException) { throw new DownloadError(I18n.Tr("download.err.ollama_not_running")); }
            cancel.Check();
            var request = Local("127.0.0.1", AppEnv.OllamaPort, "/api/pull", "POST", 300);
            request.ContentType = "application/json";
            cancel.Add(request.Abort);
            var parts = new Dictionary<string, (long Done, long Total)>();
            JsonObject last = new JsonObject();
            try
            {
                var body = Encoding.UTF8.GetBytes(Json.Serialize(new JsonObject { ["model"] = Engines.OllamaModel, ["stream"] = true }, true));
                request.ContentLength = body.Length;
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                using (var response = Respond(request))
                {
                    if ((int)response.StatusCode != 200)
                        throw new DownloadError(I18n.Tr("download.err.http", ("status", (int)response.StatusCode)));
                    using (var reader = new StreamReader(response.GetResponseStream(), new UTF8Encoding(false)))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            cancel.Check();
                            if (Py.Strip(line).Length == 0) continue;
                            last = Json.Parse(line) as JsonObject ?? throw new JsonException("not an object");
                            var error = last.Get("error");
                            if (error != null && !(error is bool b && !b) && !(error is string s && s.Length == 0))
                                throw new DownloadError(Py.Str(error));
                            if (last.Get("digest") is string digest && last.Get("total") is JsonNumber totalNumber
                                && totalNumber.IsInteger && totalNumber.TryGetInt64(out var total) && total > 0)
                            {
                                long done = last.Get("completed") is JsonNumber c && c.IsInteger && c.TryGetInt64(out var value) ? value : 0;
                                parts[digest] = (done, total);
                                progress(parts.Values.Sum(p => p.Done), parts.Values.Sum(p => p.Total));
                            }
                        }
                    }
                }
            }
            catch (Exception error) when (error is WebException || error is IOException || error is JsonException
                                          || error is ProtocolViolationException || error is ObjectDisposedException)
            {
                cancel.Check();
                throw new DownloadError(error.Message.Length > 0 ? error.Message : error.GetType().Name);
            }
            cancel.Check();
            if (!Equals(last.Get("status"), "success")) throw new DownloadError(I18n.Tr("download.err.incomplete"));
            return I18n.Tr("download.done", ("model", Engines.OllamaModel));
        }

        static string PrepareMtran(string source, string target, Action<long, long?> progress, DownloadCancel cancel, int pollMs = 500)
        {
            (string Host, int Port, string Token, string ModelDir) settings;
            try
            {
                settings = Mtran.Read();
                Mtran.Health();
            }
            catch (MtranException) { throw new DownloadError(I18n.Tr("download.err.mtran_not_running")); }
            var direction = source + "_" + target;
            var folder = Path.Combine(settings.ModelDir, direction);
            if (Mtran.Ready(settings.ModelDir, source, target)) return I18n.Tr("download.done", ("model", direction));
            cancel.Check();
            // "model" は送らない（サーバーの既定）。"accurate" は大きな HY-MT3 の取得を始める。
            var body = Encoding.UTF8.GetBytes(Json.Serialize(new JsonObject
            {
                ["from"] = source, ["to"] = target, ["text"] = MtranSamples[source], ["html"] = false,
            }, false));
            var request = Local(settings.Host, settings.Port, "/translate", "POST", 3600);
            request.ContentType = "application/json; charset=utf-8";
            if (settings.Token.Length > 0) request.Headers[HttpRequestHeader.Authorization] = "Bearer " + settings.Token;
            cancel.Add(request.Abort);
            int? status = null;
            Exception failure = null;
            var worker = new Thread(() =>
            {
                try
                {
                    request.ContentLength = body.Length;
                    using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                    using (var response = Respond(request))
                    using (var stream = response.GetResponseStream())
                    {
                        var buffer = new byte[8192];
                        var total = 0;
                        int read;
                        while (total < (1 << 20) && (read = stream.Read(buffer, 0, buffer.Length)) > 0) total += read;
                        status = (int)response.StatusCode;
                    }
                }
                catch (Exception error) { failure = error; }
            }) { IsBackground = true, Name = "mtran prepare" };
            worker.Start();
            try
            {
                while (worker.IsAlive)
                {
                    worker.Join(pollMs);
                    cancel.Check();
                    progress(PartialSize(folder), null);
                }
            }
            finally
            {
                try { request.Abort(); } catch (Exception) { }
            }
            cancel.Check();
            if (failure != null) throw new DownloadError(I18n.Tr("download.err.mtran_failed", ("error", failure.Message)));
            if (status == 401 || status == 403) throw new DownloadError(I18n.Tr("download.err.mtran_token"));
            if (status != 200) throw new DownloadError(I18n.Tr("download.err.http", ("status", Py.Str(status))));
            if (!Mtran.Ready(settings.ModelDir, source, target))
                throw new DownloadError(I18n.Tr("download.err.mtran_not_ready", ("folder", Py.PathText(folder))));
            return I18n.Tr("download.done", ("model", direction));
        }

        static long PartialSize(string folder)
        {
            try { return Directory.EnumerateFiles(folder, "*.download").Sum(path => new FileInfo(path).Length); }
            catch (Exception) { return 0; }
        }

        // ---- 内蔵（Mozilla Remote Settings）

        /// <summary>check_url：https だけ（試験用の http はループバックのときだけ）。</summary>
        public static string CheckUrl(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) throw new DownloadError(I18n.Tr("download.err.bad_url", ("url", url)));
            var host = uri.Host.Trim('[', ']').ToLowerInvariant();
            var loopback = host == "127.0.0.1" || host == "localhost" || host == "::1";
            if (!(uri.Scheme == "https" || (uri.Scheme == "http" && loopback)))
                throw new DownloadError(I18n.Tr("download.err.bad_url", ("url", url)));
            return url;
        }

        /// <summary>GET。転送先も CheckUrl で確かめる（https から http へは行かない）。</summary>
        static HttpWebResponse Open(string url, int timeoutSeconds, DownloadCancel cancel)
        {
            for (var hops = 0; hops < 10; hops++)
            {
                CheckUrl(url);
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.AllowAutoRedirect = false;
                request.Timeout = timeoutSeconds * 1000;
                request.ReadWriteTimeout = timeoutSeconds * 1000;
                request.UserAgent = "TinyHonyakuRouter";
                cancel.Add(request.Abort);
                HttpWebResponse response;
                try { response = (HttpWebResponse)request.GetResponse(); }
                catch (WebException error) when (error.Response is HttpWebResponse failed)
                {
                    var reason = $"HTTP Error {(int)failed.StatusCode}: {failed.StatusDescription}";  // 閉じた後は読めない
                    failed.Dispose();
                    cancel.Check();
                    throw new DownloadError(I18n.Tr("download.err.source", ("error", reason)));
                }
                catch (WebException error)
                {
                    cancel.Check();
                    throw new DownloadError(I18n.Tr("download.err.source", ("error", error.Message)));
                }
                var status = (int)response.StatusCode;
                if (status >= 300 && status < 400 && response.Headers["Location"] is string location)
                {
                    response.Dispose();
                    url = new Uri(new Uri(url), location).ToString();
                    continue;
                }
                if (status != 200)
                {
                    response.Dispose();
                    throw new DownloadError(I18n.Tr("download.err.source", ("error", $"HTTP Error {status}")));
                }
                return response;
            }
            throw new DownloadError(I18n.Tr("download.err.source", ("error", "too many redirects")));
        }

        internal static object GetJson(string url, DownloadCancel cancel, int timeoutSeconds = 60)
        {
            var response = Open(url, timeoutSeconds, cancel);
            try
            {
                using (response)
                using (var stream = response.GetResponseStream())
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[Chunk];
                    int read;
                    while (memory.Length < (32 << 20) && (read = stream.Read(buffer, 0, buffer.Length)) > 0) memory.Write(buffer, 0, read);
                    return Json.Parse(new UTF8Encoding(false, true).GetString(memory.ToArray()));
                }
            }
            catch (Exception error) when (error is WebException || error is IOException || error is JsonException
                                          || error is DecoderFallbackException || error is ObjectDisposedException)
            {
                cancel.Check();
                throw new DownloadError(I18n.Tr("download.err.source", ("error", error.Message)));
            }
        }

        static readonly Regex Hex64 = new Regex("^[0-9a-f]{64}$");

        static bool IsPositiveInt(object value, out long number)
        {
            number = 0;
            return value is JsonNumber n && n.IsInteger && n.TryGetInt64(out number) && number > 0;
        }

        static bool NumberEquals(object value, long expected) =>
            value is JsonNumber n && double.TryParse(n.Raw, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d) && d == expected;

        static double Number(object value) =>
            value is JsonNumber n && double.TryParse(n.Raw, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;

        /// <summary>choose_records：ファイルごとに、英→日・展開後の大きさが BuiltinFiles と同じ記録のうち新しいもの。</summary>
        public static Dictionary<string, JsonObject> ChooseRecords(object records)
        {
            var chosen = new Dictionary<string, JsonObject>();
            var list = records as List<object> ?? new List<object>();
            foreach (var (name, size) in Engines.BuiltinFiles)
            {
                var matches = new List<JsonObject>();
                foreach (var item in list)
                {
                    if (!(item is JsonObject record) || !(record.Get("attachment") is JsonObject attachment)) continue;
                    if (Equals(record.Get("name"), name) && Equals(record.Get("sourceLanguage"), "en")
                        && Equals(record.Get("targetLanguage"), "ja") && NumberEquals(record.Get("decompressedSize"), size)
                        && record.Get("decompressedHash") is string expanded && Hex64.IsMatch(expanded)
                        && attachment.Get("hash") is string hash && Hex64.IsMatch(hash)
                        && IsPositiveInt(attachment.Get("size"), out _)
                        && attachment.Get("location") is string location && location.Length > 0)
                        matches.Add(record);
                }
                if (matches.Count == 0) throw new DownloadError(I18n.Tr("download.err.no_record", ("name", name), ("size", size)));
                chosen[name] = matches.OrderByDescending(r => Number(r.Get("last_modified"))).First();
            }
            return chosen;
        }

        /// <summary>existing_state："missing"・"ok"（大きさの合う通常のファイル。そのまま使う）・"conflict"。</summary>
        static string ExistingState(string path, long size)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException) { return "missing"; }
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return "conflict";
            return new FileInfo(path).Length == size ? "ok" : "conflict";
        }

        static string FetchBuiltin(Action<long, long?> progress, DownloadCancel cancel)
        {
            var folder = Engines.BuiltinDir();
            RemoveLeftovers(folder);
            var todo = new List<string>();
            foreach (var (name, size) in Engines.BuiltinFiles)
            {
                var state = ExistingState(Path.Combine(folder, name), size);
                if (state == "conflict") throw new DownloadError(I18n.Tr("download.err.exists", ("path", Py.PathText(Path.Combine(folder, name)))));
                if (state == "missing") todo.Add(name);
            }
            if (todo.Count == 0) return I18n.Tr("download.done", ("model", Engines.BuiltinModel));
            var source = BergamotSource;
            var info = GetJson(source + "/", cancel);
            string baseUrl = null;
            if (info is JsonObject i && i.Get("capabilities") is JsonObject capabilities
                && capabilities.Get("attachments") is JsonObject attachments)
                baseUrl = attachments.Get("base_url") as string;
            if (baseUrl == null) throw new DownloadError(I18n.Tr("download.err.source", ("error", "capabilities.attachments.base_url")));
            var data = GetJson(source + BergamotCollection, cancel);
            var records = ChooseRecords((data as JsonObject)?.Get("data"));
            var total = todo.Sum(name => long.Parse(((JsonNumber)((JsonObject)records[name]["attachment"])["size"]).Raw));
            long done = 0;
            progress(0, total);
            Directory.CreateDirectory(folder);
            foreach (var name in todo)
            {
                var record = records[name];
                var attachment = (JsonObject)record["attachment"];
                var url = CheckUrl(baseUrl.TrimEnd('/') + "/" + ((string)attachment["location"]).TrimStart('/'));
                string packed = null, expanded = null;
                try
                {
                    packed = Temporary(folder, name, ".zst.part");
                    done = DownloadFile(url, packed, long.Parse(((JsonNumber)attachment["size"]).Raw), (string)attachment["hash"],
                                        attachment.Get("filename") as string ?? url, done, total, progress, cancel);
                    expanded = Temporary(folder, name, ".part");
                    Expand(packed, expanded, cancel);
                    var expectedSize = Engines.BuiltinFiles.First(f => f.Name == name).Size;
                    if (new FileInfo(expanded).Length != expectedSize || Sha256(expanded) != (string)record["decompressedHash"])
                        throw new DownloadError(I18n.Tr("download.err.hash", ("name", name)));
                    Place(expanded, Path.Combine(folder, name));
                }
                finally
                {
                    foreach (var path in new[] { packed, expanded })
                        if (path != null)
                            try { File.Delete(path); } catch (Exception) { }
                }
            }
            return I18n.Tr("download.done", ("model", Engines.BuiltinModel));
        }

        /// <summary>内蔵翻訳の「〇〇語→英語」を取得する。最新の一覧からその言語の記録を選び、照合して置き、最後に manifest.json を書く。</summary>
        static string FetchBergamot(string from, Action<long, long?> progress, DownloadCancel cancel)
        {
            var name = BergamotPair.ModelName(from, "en");
            var folder = BergamotModels.Folder(from);
            if (BergamotModels.Ready(from) != null) return I18n.Tr("download.done", ("model", name));
            RemoveLeftoversAll(folder);
            var source = BergamotSource;
            var info = GetJson(source + "/", cancel);
            string baseUrl = null;
            if (info is JsonObject i && i.Get("capabilities") is JsonObject capabilities
                && capabilities.Get("attachments") is JsonObject attachments)
                baseUrl = attachments.Get("base_url") as string;
            if (baseUrl == null) throw new DownloadError(I18n.Tr("download.err.source", ("error", "capabilities.attachments.base_url")));
            var data = GetJson(source + BergamotCollection, cancel);
            var selected = BergamotModels.Select((data as JsonObject)?.Get("data"));
            // 読んだ一覧を、訳せる言語の一覧として残す（残せなくても取得は続ける）
            try { BergamotModels.SaveCatalog(selected.Select(item => item.Pair).ToList()); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Log.Write("bergamot catalog: " + error.Message); }
            var chosen = selected.FirstOrDefault(item => item.Pair.From == from);
            if (chosen.Pair == null) throw new DownloadError(I18n.Tr("download.err.no_language", ("name", name)));
            var pair = chosen.Pair;
            var todo = new List<BergamotFile>();
            foreach (var file in pair.Files)
            {
                var state = ExistingState(Path.Combine(folder, file.Name), file.Size);
                if (state == "conflict") throw new DownloadError(I18n.Tr("download.err.exists", ("path", Py.PathText(Path.Combine(folder, file.Name)))));
                if (state == "missing") todo.Add(file);
            }
            var total = todo.Sum(file => file.Download);
            long done = 0;
            progress(0, total);
            Directory.CreateDirectory(folder);
            var hashes = new Dictionary<string, string>();
            foreach (var file in pair.Files)
            {
                var record = chosen.Records[file.Name];
                if (!todo.Contains(file))
                {
                    // 前の取得で置いたファイル（大きさが同じ）：中身も照合してから使う
                    var existing = Sha256(Path.Combine(folder, file.Name));
                    if (existing != (string)record["decompressedHash"])
                        throw new DownloadError(I18n.Tr("download.err.exists", ("path", Py.PathText(Path.Combine(folder, file.Name)))));
                    hashes[file.Name] = existing;
                    continue;
                }
                var attachment = (JsonObject)record["attachment"];
                var url = CheckUrl(baseUrl.TrimEnd('/') + "/" + ((string)attachment["location"]).TrimStart('/'));
                string packed = null, expanded = null;
                try
                {
                    packed = Temporary(folder, file.Name, ".zst.part");
                    done = DownloadFile(url, packed, file.Download, (string)attachment["hash"], attachment.Get("filename") as string ?? url,
                                        done, total, progress, cancel);
                    expanded = Temporary(folder, file.Name, ".part");
                    Expand(packed, expanded, cancel);
                    var hash = Sha256(expanded);
                    if (new FileInfo(expanded).Length != file.Size || hash != (string)record["decompressedHash"])
                        throw new DownloadError(I18n.Tr("download.err.hash", ("name", file.Name)));
                    Place(expanded, Path.Combine(folder, file.Name));
                    hashes[file.Name] = hash;
                }
                finally
                {
                    foreach (var path in new[] { packed, expanded })
                        if (path != null)
                            try { File.Delete(path); } catch (Exception) { }
                }
            }
            cancel.Check();
            try { BergamotModels.WriteManifest(folder, pair, hashes); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new DownloadError(I18n.Tr("download.err.place", ("path", Py.PathText(Path.Combine(folder, BergamotModels.ManifestFile))), ("error", error.Message)));
            }
            return I18n.Tr("download.done", ("model", name));
        }

        /// <summary>Bergamot の言語のフォルダの、中断した取得の一時ファイル（.&lt;名前&gt;.*.part）を消す。</summary>
        public static void RemoveLeftoversAll(string folder)
        {
            string[] paths;
            try { paths = Directory.GetFiles(folder, ".*.part"); }
            catch (Exception) { return; }
            foreach (var path in paths)
                try { File.Delete(path); } catch (Exception) { }
        }

        /// <summary>中断した取得の一時ファイル（Temporary が作る名前だけ）を消す。</summary>
        public static void RemoveLeftovers(string folder)
        {
            string[] paths;
            try { paths = Directory.GetFiles(folder); }
            catch (Exception) { return; }
            foreach (var path in paths)
            {
                var name = Path.GetFileName(path);
                if (name.EndsWith(".part") && Engines.BuiltinFiles.Any(f => name.StartsWith("." + f.Name + ".")))
                    try { File.Delete(path); } catch (Exception) { }
            }
        }

        /// <summary>一時ファイル（.名前.乱数.拡張子）。*.download は MTranServer の取得中の印なので使わない。</summary>
        static string Temporary(string folder, string name, string suffix)
        {
            for (var i = 0; ; i++)
            {
                var path = Path.Combine(folder, "." + name + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + suffix);
                try
                {
                    using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
                    return path;
                }
                catch (IOException) when (i < 10 && File.Exists(path)) { }
            }
        }

        internal static long DownloadFile(string url, string path, long expectedSize, string expectedHash, string label, long done,
                                 long total, Action<long, long?> progress, DownloadCancel cancel)
        {
            long size = 0;
            string digest;
            var response = Open(url, 60, cancel);
            try
            {
                using (response)
                using (var stream = response.GetResponseStream())
                using (var output = new FileStream(path, FileMode.Create, FileAccess.Write))
                using (var sha = SHA256.Create())
                {
                    var buffer = new byte[Chunk];
                    while (true)
                    {
                        cancel.Check();
                        var read = stream.Read(buffer, 0, buffer.Length);
                        if (read <= 0) break;
                        size += read;
                        if (size > expectedSize) throw new DownloadError(I18n.Tr("download.err.hash", ("name", label)));
                        sha.TransformBlock(buffer, 0, read, null, 0);
                        output.Write(buffer, 0, read);
                        progress(done + size, total);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    digest = Hex(sha.Hash);
                }
            }
            catch (Exception error) when (error is WebException || error is IOException || error is ObjectDisposedException)
            {
                cancel.Check();
                throw new DownloadError(I18n.Tr("download.err.source", ("error", error.Message)));
            }
            // A cancelled HTTP read can also return EOF instead of throwing.
            cancel.Check();
            if (size != expectedSize || digest != expectedHash) throw new DownloadError(I18n.Tr("download.err.hash", ("name", label)));
            return done + size;
        }

        static void Expand(string packed, string expanded, DownloadCancel cancel)
        {
            cancel.Check();
            try
            {
                var bytes = File.ReadAllBytes(packed);
                using (var output = new FileStream(expanded, FileMode.Create, FileAccess.Write))
                    Zstd.Decompress(bytes, output, () => cancel.IsSet);
            }
            catch (OperationCanceledException) { throw new DownloadCancelled(); }
            catch (Exception error) when (error is ZstdException || error is IOException || error is OverflowException)
            {
                throw new DownloadError(I18n.Tr("download.err.expand", ("error", error.Message)));
            }
        }

        public static string Sha256(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return Hex(sha.ComputeHash(stream));
        }

        static string Hex(byte[] bytes) => string.Concat(bytes.Select(b => b.ToString("x2")));

        /// <summary>照合したファイルを置く。間に現れたファイルは置き換えない。</summary>
        static void Place(string stage, string target)
        {
            try { File.Move(stage, target); }
            catch (IOException) when (File.Exists(target) || Directory.Exists(target))
            {
                throw new DownloadError(I18n.Tr("download.err.exists", ("path", Py.PathText(target))));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new DownloadError(I18n.Tr("download.err.place", ("path", Py.PathText(target)), ("error", error.Message)));
            }
        }
    }
}
