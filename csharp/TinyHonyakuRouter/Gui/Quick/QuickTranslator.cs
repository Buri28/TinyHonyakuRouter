// ホットキー翻訳・「クリップボードを翻訳」の流れ（文字の取得・翻訳・ポップアップへの表示）。
// 翻訳は Translator.Handle（POST /translate と同じ処理）を直接呼ぶので、待ち受けを止めている間も動く。source は auto、
// target は日本語と判定した文なら en、それ以外は ja。メイン画面で選んでいるエンジンを先に使う（その方向のモデルが無ければ、
// 既定の解決に任せる。失敗しても別のエンジンへは切り替えない）。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Gui.Quick
{
    /// <summary>ほかのアプリの文字を別のスレッドで訳し、1つの QuickPopup に出す（Python 版の QuickTranslator）。
    /// 依頼ごと（とウィンドウを閉じたとき）に世代番号を増やし、古い世代の結果は捨てる。</summary>
    sealed class QuickTranslator
    {
        public int Generation;
        public QuickPopup Popup;
        readonly Control invoker;
        public object Lock = new object();  // 同時に訳すのは1件まで（内蔵翻訳は1件ずつ）

        // 試験で差し替える
        public Func<string> CopySelection = () => NativeInput.CopySelection();
        public Func<string> ReadClipboard = NativeInput.ReadClipboardText;
        public Func<JsonObject, (int Status, JsonObject Fields)> Translate = request => Translator.Handle(request);
        /// <summary>メイン画面が設定する：409 のとき、ダウンロードを聞く（offers, reason, retry）。null ならエラーを出すだけ。</summary>
        public Action<List<DownloadOffer>, string, Action> OfferHandler;
        public Func<string, string, string, List<DownloadOffer>> FindOffers = (source, target, text) => ModelDownload.OffersFor(source, target, null, text);
        /// <summary>メイン画面で選んでいるエンジンとモデル（無ければ null）。</summary>
        public Func<(string Engine, string Model)?> Preferred = () => null;
        public Func<string, string, (string Engine, string Model)?, (string Engine, string Model)?> Choose =
            (source, target, prefer) => Engines.Choose(source, target, prefer, onlyPrefer: true);
        public Func<Point> Cursor = () => NativeInput.CursorPosition();

        public QuickTranslator(Control invoker) { this.invoker = invoker; }

        public QuickPopup Window()
        {
            if (Popup == null || Popup.IsDisposed)
            {
                Popup = new QuickPopup();
                Popup.Closed2 += Cancel;
            }
            return Popup;
        }

        public void Cancel() => Generation++;

        public void Retranslate()
        {
            if (Popup != null && !Popup.IsDisposed) Popup.Retranslate();
        }

        public void FromSelection() => Start(() => CopySelection(), "quick.no_selection");

        public void FromClipboard() => Start(() => ReadClipboard(), "quick.clipboard_empty");

        public sealed class Payload
        {
            public Point Anchor;
            public string Message, Error, Text;
            public JsonObject Result;
            public List<DownloadOffer> Offers;
        }

        public void Start(Func<string> getText, string emptyKey, Point? anchor = null)
        {
            Generation++;
            var generation = Generation;
            var at = anchor ?? Cursor();
            (string Engine, string Model)? prefer;
            try { prefer = Preferred(); }  // 画面のスレッドで、別のスレッドを始める前に読む
            catch (Exception) { prefer = null; }
            new Thread(() => Work(generation, at, prefer, getText, emptyKey)) { IsBackground = true, Name = "quick translate" }.Start();
        }

        void Work(int generation, Point anchor, (string Engine, string Model)? prefer, Func<string> getText, string emptyKey)
        {
            string text;
            try { text = getText(); }
            catch (Exception error)  // クリップボードが使用中
            {
                Emit(generation, new Payload { Anchor = anchor, Error = error.Message });
                return;
            }
            if (string.IsNullOrEmpty(text) || Py.Strip(text).Length == 0)
            {
                Emit(generation, new Payload { Anchor = anchor, Message = I18n.Tr(emptyKey) });
                return;
            }
            if (Utf8Length(text) > Hotkeys.MaxTextBytes)
            {
                Emit(generation, new Payload { Anchor = anchor, Message = I18n.Tr("quick.too_long") });
                return;
            }
            Emit(generation, new Payload { Anchor = anchor, Message = I18n.Tr("quick.translating") });
            int status;
            JsonObject fields;
            string target;
            lock (Lock)
            {
                if (generation != Generation) return;  // 待つ間に置き換わった：エンジンを無駄に動かさない
                target = Hotkeys.AutoTarget(text);
                var request = new JsonObject { ["source"] = "auto", ["target"] = target, ["text"] = text };
                try
                {
                    if (prefer != null)
                    {
                        var source = Language.Detect(text);
                        if (source == "zh" && BrowserTranslation.For(prefer.Value.Engine) != null)
                            source = Language.ChineseVariant(text);
                        var chosen = source != target ? Choose(source, target, prefer) : null;
                        if (chosen != null)
                        {
                            request["engine"] = chosen.Value.Engine;
                            request["model"] = chosen.Value.Model;
                        }
                    }
                    (status, fields) = Translate(request);
                }
                catch (Exception error)
                {
                    (status, fields) = (500, new JsonObject { ["error"] = error.Message });
                }
            }
            if (status == 200)
            {
                var result = new JsonObject();
                foreach (var pair in fields) result[pair.Key] = pair.Value;
                result["target"] = target;
                Emit(generation, new Payload { Anchor = anchor, Result = result });
                return;
            }
            var payload = new Payload { Anchor = anchor, Error = fields.Get("error") as string is string e && e.Length > 0 ? ScreenError.Text(e) : $"HTTP {status}" };
            if (status == 409 && OfferHandler != null)
            {
                List<DownloadOffer> offers;
                try { offers = FindOffers(Language.Detect(text), target, text); }
                catch (Exception) { offers = new List<DownloadOffer>(); }
                if (offers.Count > 0)
                {
                    payload.Offers = offers;
                    payload.Text = text;
                }
            }
            Emit(generation, payload);
        }

        static int Utf8Length(string text)
        {
            // surrogatepass と同じく、対になっていないサロゲートも 3 バイトと数える
            var total = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c < 0x80) total += 1;
                else if (c < 0x800) total += 2;
                else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { total += 4; i++; }
                else total += 3;
            }
            return total;
        }

        void Emit(int generation, Payload payload)
        {
            try
            {
                if (invoker.IsHandleCreated && !invoker.IsDisposed) invoker.BeginInvoke(new Action(() => Deliver(generation, payload)));
            }
            catch (InvalidOperationException) { }  // 終了の途中
        }

        public void Deliver(int generation, Payload payload)
        {
            if (generation != Generation) return;  // 古い依頼（か、その間に閉じた）
            if (payload.Offers != null && payload.Offers.Count > 0 && OfferHandler != null)
            {
                // 使えるモデルが無い：ダウンロードを聞く（「ダウンロード」を押すまで何も取得しない）。
                // 取得が終わったら、同じ文字を同じ位置でもう一度訳す。
                if (Popup != null && Popup.Visible) Popup.Close();
                var text = payload.Text;
                var anchor = payload.Anchor;
                OfferHandler(payload.Offers, payload.Error, () => Start(() => text, "quick.no_selection", anchor));
                return;
            }
            var popup = Window();
            var first = !popup.Visible;
            if (first)
            {
                popup.Anchor = payload.Anchor;
                // このアプリのモーダルのダイアログ（モデル管理・メッセージ）が開いている間も操作できるよう、その持ち主にする。
                var modal = Application.OpenForms.Cast<Form>().LastOrDefault(f => f.Modal && f.Visible && f != popup);
                try { popup.Owner = modal; }
                catch (ArgumentException) { popup.Owner = null; }
                // WinForms は持ち主のフォームを破棄すると持たれているフォームも破棄する。ダイアログが閉じる前に持ち主を外す
                if (popup.Owner != null)
                {
                    FormClosedEventHandler release = null;
                    release = (s, e) => { ((Form)s).FormClosed -= release; if (!popup.IsDisposed && popup.Owner == s) popup.Owner = null; };
                    popup.Owner.FormClosed += release;
                }
            }
            if (payload.Result != null) popup.ShowResult(payload.Result.Get("translation") as string, ResultInfo(payload.Result));
            else popup.ShowMessage(payload.Message ?? payload.Error);
            if (first) popup.OpenAt(payload.Anchor);
        }

        /// <summary>result_info：訳文の下の小さな行「エンジン / モデル · 原文の言語 → 翻訳先の言語（· キャッシュから）」。</summary>
        public static string ResultInfo(JsonObject fields)
        {
            string Name(object code)
            {
                switch (code as string)
                {
                    case "en": return I18n.Tr("quick.lang_en");
                    case "ja": return I18n.Tr("quick.lang_ja");
                    case "zh": return I18n.Tr("quick.lang_zh");
                    default: return code is string other ? Language.Name(other) : Py.Str(code);
                }
            }
            var pair = $"{Name(fields.Get("source"))} → {Name(fields.Get("target"))}";
            var engine = fields.Get("engine");
            var info = engine is string e && e.Length > 0 || (engine != null && !(engine is string))
                ? $"{Py.Str(engine)} / {Py.Str(fields.Get("model"))} · {pair}"
                : I18n.Tr("quick.same_language", ("pair", pair));
            if (fields.Get("cached") is bool cached && cached) info += " · " + I18n.Tr("quick.cached");
            return info;
        }
    }
}
