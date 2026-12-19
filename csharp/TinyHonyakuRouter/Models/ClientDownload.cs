// 呼び出し元のアプリ（MapMemo などの MOD）が自分の画面で承認したモデルの取得。Windows の画面は出さない。
// 依頼は HttpApi の POST /download（ClientHeader 付き）だけ。状態は GET /download で返す。同時に1件（ModelDownload.Run の印を共有）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Models
{
    static class ClientDownload
    {
        static readonly object sync = new object();
        static string state = "idle", offerId, model, message, language = "en";
        static long done;
        static long? total;
        static DownloadCancel cancel;
        static Thread worker;
        static bool closed;

        /// <summary>試験で差し替える：取得の本体（取得の印は Start が取り、終わったら Work が返す）。</summary>
        public static Func<string, Action<long, long?>, DownloadCancel, string> Run = Execute;
        internal static Action<BrowserTranslation, string, string, Action<long, long?>, DownloadCancel> BrowserSetup;

        static string Execute(string id, Action<long, long?> progress, DownloadCancel cancel)
        {
            if (!ModelDownload.IsSetup(id)) return ModelDownload.Execute(id, progress, cancel);
            var parts = id.Split(':');
            cancel.Check();
            if (parts[0] == "browser")
            {
                var setup = BrowserSetup ?? throw new DownloadCancelled();
                setup(BrowserTranslation.For(parts[1]), parts[2], parts[3], progress, cancel);
            }
            else
            {
                try { LibreRuntime.Acquire(parts[1], parts[2], progress, cancel); }
                catch (Exception ex) when (!(ex is DownloadError) && !(ex is DownloadCancelled))
                {
                    Log.Write("LibreTranslate setup: " + ex);
                    throw new DownloadError("LibreTranslate setup failed. Check the connection and disk space or choose another engine.");
                }
            }
            cancel.Check();
            return "Ready";
        }
        /// <summary>取得が終わった（成功した）とき。GUI がエンジン一覧を更新する。取得のスレッドから呼ぶ。</summary>
        public static event Action Succeeded;
        /// <summary>取得を始めた（true）・終えた（false）とき。GUI のダウンロードのボタンを押せなくする。どのスレッドからも呼ぶ。</summary>
        public static event Action<bool> ActiveChanged;

        public static bool Active
        {
            get { lock (sync) return state == "running"; }
        }

        /// <summary>offer の JSON（MOD の画面に出す。文は language の言語）。</summary>
        public static JsonObject OfferJson(DownloadOffer offer) => new JsonObject
        {
            ["id"] = offer.Id, ["engine"] = offer.Engine, ["model"] = offer.Model,
            ["source"] = offer.Id.StartsWith("browser:") ? BrowserTranslation.For(offer.Engine).Product :
                offer.Id.StartsWith("libre:") && LibreRuntime.Managed ? "LibreTranslate (Router managed)" : offer.Source,
            ["background"] = true,
            ["size"] = offer.Size, ["destination"] = offer.Destination,
        };

        public static List<object> OffersJson(List<DownloadOffer> offers) => offers.Select(o => (object)OfferJson(o)).ToList();

        /// <summary>今の状態（GET /download）。</summary>
        public static JsonObject State()
        {
            lock (sync)
            {
                return new JsonObject
                {
                    ["state"] = state, ["id"] = offerId, ["model"] = model, ["done"] = done,
                    ["percent"] = offerId?.StartsWith("browser:") == true && total == 100 ? (object)done : null,
                    ["total"] = total.HasValue ? (object)total.Value : null, ["message"] = message,
                };
            }
        }

        /// <summary>取得を始める。(状態コード, 応答)。202 で始めた。400 は知らない id、409 はほかの取得が進行中。</summary>
        public static (int, JsonObject) Start(string id, string ui)
        {
            ui = ui == "ja" ? "ja" : "en";
            DownloadOffer offer;
            using (I18n.Use(ui))
            {
                try { offer = ModelDownload.OfferById(id ?? ""); }
                catch (ArgumentException) { return (400, new JsonObject { ["error"] = "Unknown download id" }); }
            }
            DownloadCancel current;
            Thread thread;
            lock (sync)
            {
                // 取得の印は GUI の取得と共有する。ここで取り、取れなければ断る（202 の後に busy で失敗させない）。
                if (closed || state == "running" || !ModelDownload.TryHold())
                    using (I18n.Use(ui)) return (409, new JsonObject { ["error"] = I18n.Tr("download.err.busy") });
                state = "running";
                offerId = offer.Id;
                model = offer.Model;
                message = null;
                done = 0;
                total = null;
                language = ui;
                current = cancel = new DownloadCancel();
                thread = worker = new Thread(() => Work(offer, current)) { IsBackground = true, Name = "client download" };
            }
            Notify(true);
            thread.Start();
            return (202, State());
        }

        static void Notify(bool running)
        {
            try { ActiveChanged?.Invoke(running); }
            catch (Exception error) { Log.Write("client download: " + error); }
        }

        static void Work(DownloadOffer offer, DownloadCancel current)
        {
            string outcome, text;
            using (I18n.Use(language))
            {
                var stopped = offer.UsesMtran ? I18n.Tr("download.stopped_mtran") : I18n.Tr("download.stopped");
                try
                {
                    text = Run(offer.Id, (received, size) =>
                    {
                        lock (sync)
                        {
                            done = received;
                            total = size;
                        }
                    }, current);
                    outcome = "ok";
                }
                catch (DownloadCancelled) { outcome = "stopped"; text = stopped; }
                catch (DownloadError error) { outcome = "failed"; text = I18n.Tr("download.failed", ("error", error.Message)); }
                catch (Exception error)  // 思わぬ失敗：それでも状態を終わらせる
                {
                    outcome = "failed";
                    text = I18n.Tr("download.failed", ("error", $"{error.GetType().Name}: {error.Message}"));
                    Log.Write("client download: " + error);
                }
                if (current.IsSet && outcome == "failed") { outcome = "stopped"; text = stopped; }
            }
            ModelDownload.Release();
            lock (sync)
            {
                state = outcome;
                message = text;
            }
            Notify(false);
            if (outcome == "ok")
            {
                try { Succeeded?.Invoke(); }
                catch (Exception error) { Log.Write("client download: " + error); }
            }
        }

        /// <summary>中止（POST /download/cancel）。進行中でなければ何もしない。</summary>
        public static void Cancel()
        {
            DownloadCancel current;
            lock (sync) current = state == "running" ? cancel : null;
            current?.Cancel();
        }

        /// <summary>アプリの終了：進んでいる取得を止め、一時ファイルを消すのを最大 wait 秒待つ。</summary>
        public static void Shutdown(double wait = 5.0)
        {
            Thread thread;
            lock (sync)
            {
                closed = true;  // これ以降の POST /download は断る
                thread = state == "running" ? worker : null;
            }
            if (thread == null) return;
            Cancel();
            thread.Join(TimeSpan.FromSeconds(wait));
        }

        /// <summary>試験用：状態を始めに戻す。</summary>
        internal static void Reset()
        {
            lock (sync)
            {
                state = "idle";
                offerId = model = message = null;
                done = 0;
                total = null;
                cancel = null;
                worker = null;
                closed = false;
            }
            Run = Execute;
        }
    }
}
