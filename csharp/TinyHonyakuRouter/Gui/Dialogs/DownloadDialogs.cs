// モデルのダウンロードの確認と進み具合のダイアログ、その流れを受け持つ DownloadController。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Models;

namespace TinyHonyakuRouter.Gui.Dialogs
{
    /// <summary>取得するもの（エンジン・モデル・取得元・見込み容量・保存先）を出す。既定のボタンと Esc は「キャンセル」。
    /// 「ダウンロード」を押すまで何も送らない。</summary>
    sealed class DownloadConfirmDialog : DialogBase
    {
        public readonly List<DownloadOffer> Offers;
        readonly bool compact;
        public readonly List<RadioButton> Choices = new List<RadioButton>();
        public readonly Label Note;
        public readonly Button Download, Cancel;
        public readonly Dictionary<string, Control> Fields = new Dictionary<string, Control>();

        public DownloadConfirmDialog(List<DownloadOffer> offers, string reason = null, bool busy = false, string intro = null)
        {
            Offers = offers;
            compact = offers.Exists(o => ModelDownload.IsSetup(o.Id));
            var choicesPanel = compact && offers.Count > 1 ? Ui.Column(new Padding(0)) : null;
            Text = I18n.Tr("download.title");
            var column = Ui.Column();
            Ui.Add(column, Ui.Wrapping(intro ?? (reason != null ? I18n.Tr("download.intro") : I18n.Tr("download.intro_storage"))));
            if (!string.IsNullOrEmpty(reason)) Ui.Add(column, Ui.Wrapping(I18n.Tr("download.reason", ("error", reason))));
            if (offers.Count > 1) Ui.Add(column, Ui.Wrapping(I18n.Tr("download.choose")));
            if (choicesPanel != null) Ui.Add(column, choicesPanel);
            for (var index = 0; index < offers.Count; index++)
            {
                var offer = offers[index];
                if (offers.Count > 1)
                {
                    // 選択肢は別々の枠にあるので、1つだけ選べるよう自分でそろえる
                    var choice = new RadioButton { Text = $"{offer.Engine} / {offer.Model}", AutoSize = true, Checked = index == 0, UseMnemonic = false, AutoCheck = false };
                    choice.Click += (s, e) => Choose((RadioButton)s);
                    Choices.Add(choice);
                    if (compact) Ui.Add(choicesPanel, choice);
                }
                if (compact && index > 0) continue;
                var box = new FitGroup();
                var inner = Ui.Column(new Padding(0));
                if (!compact && offers.Count > 1) Ui.Add(inner, Choices[index]);
                var form = Ui.Form();
                foreach (var (key, value) in new[] { ("download.engine", offer.Engine), ("download.model", offer.Model),
                                                     ("download.source", offer.Source), ("download.size", offer.Size),
                                                     ("download.destination", offer.Destination) })
                {
                    var field = Ui.Wrapping(value);
                    field.Name = "download." + key.Split('.')[1];
                    if (index == 0 || !Fields.ContainsKey(field.Name)) Fields[field.Name] = field;
                    Ui.FormRow(form, Ui.Label(I18n.Tr(key)), field);
                }
                Ui.Add(inner, form);
                box.Controls.Add(inner);
                inner.Dock = DockStyle.Fill;
                Ui.Add(column, box);
            }
            Note = Ui.Wrapping();
            Ui.Add(column, Note);
            Download = Ui.Button(I18n.Tr("download.start"), (s, e) => { DialogResult = DialogResult.OK; Close(); });
            Cancel = Ui.Button(I18n.Tr("download.cancel"), (s, e) => { DialogResult = DialogResult.Cancel; Close(); });
            Ui.Add(column, Ui.Row(null, Download, Cancel));
            AcceptButton = Cancel;
            CancelButton = Cancel;
            FitTo(column, 520);
            if (compact)
            {
                column.AutoScroll = true;
                Shown += (s, e) => MaximumSize = Screen.FromControl(this).WorkingArea.Size;
            }
            SetBusy(busy);
            Shown += (s, e) => Cancel.Focus();
        }

        public void Choose(RadioButton chosen)
        {
            foreach (var choice in Choices) choice.Checked = choice == chosen;
            if (!compact) return;
            var offer = Chosen();
            Fields["download.engine"].Text = offer.Engine;
            Fields["download.model"].Text = offer.Model;
            Fields["download.source"].Text = offer.Source;
            Fields["download.size"].Text = offer.Size;
            Fields["download.destination"].Text = offer.Destination;
        }

        /// <summary>ほかのダウンロードが進んでいる間は「ダウンロード」を押せない（同時に1件まで）。</summary>
        public void SetBusy(bool busy)
        {
            if (IsDisposed) return;
            Download.Enabled = !busy;
            Note.Text = busy ? I18n.Tr("download.busy_note") : I18n.Tr("download.note");
            Note.Tag = busy ? "error" : null;
            Note.ForeColor = busy ? Theme.Error : Theme.Text;
        }

        public DownloadOffer Chosen()
        {
            if (Choices.Count == 0) return Offers[0];
            return Offers[Choices.FindIndex(choice => choice.Checked)];
        }
    }

    /// <summary>進んでいる取得と「中止」。結果（失敗の理由）は閉じるまで残る。モーダルではない（ほかの画面は使える）。</summary>
    sealed class DownloadProgressDialog : DialogBase
    {
        public readonly Label Heading, Detail;
        public readonly Bar Progress;
        public readonly Button Button;
        public bool Running = true;
        public event Action StopRequested;

        public DownloadProgressDialog(DownloadOffer offer)
            : this(I18n.Tr("download.progress_title"), I18n.Tr("download.progress_of", ("engine", offer.Engine), ("model", offer.Model)),
                   I18n.Tr("download.stop")) { }

        public DownloadProgressDialog(string title, string heading, string stop)
        {
            Text = title;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            var column = Ui.Column();
            Heading = Ui.Wrapping(heading);
            Ui.Add(column, Heading);
            Progress = new Bar { Maximum = 0 };
            Ui.Add(column, Progress);
            Detail = Ui.Wrapping(I18n.Tr("download.progress_waiting"));
            Ui.Add(column, Detail);
            Button = Ui.Button(stop, (s, e) => Pressed());
            Ui.Add(column, Ui.Row(null, Button));
            FitTo(column, 460);
            FormClosing += (s, e) => { if (Running) e.Cancel = true; };
        }

        public void Pressed()
        {
            if (Running)
            {
                Button.Enabled = false;
                Detail.Text = I18n.Tr("download.stopping");
                StopRequested?.Invoke();
            }
            else Close();
        }

        public void ShowProgress(long done, long? total)
        {
            if (!Running || !Button.Enabled) return;
            if (total is long size && size > 0)
            {
                Progress.Maximum = 1000;
                Progress.Value = (int)Math.Min(1000, done * 1000 / size);
                var percent = Math.Min(100.0, done * 100.0 / size).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                Detail.Text = I18n.Tr("download.progress_bytes", ("done", ModelDownload.FormatSize(done)),
                                      ("total", ModelDownload.FormatSize(size)), ("percent", percent));
            }
            else
            {
                Progress.Maximum = 0;
                Detail.Text = I18n.Tr("download.progress_received", ("done", ModelDownload.FormatSize(done)));
            }
        }

        /// <summary>ほかのアプリの依頼で始めた取得（閉じるまで手前に保ち、終わったら点滅で知らせる）。</summary>
        public bool External;

        public void ShowEnd(bool ok, string message)
        {
            Running = false;
            if (Progress.Maximum == 0) Progress.Value = 0;
            Progress.Maximum = 1000;
            if (ok) Progress.Value = 1000;
            Detail.Text = message;
            Detail.Tag = ok ? null : "error";
            Detail.ForeColor = ok ? Theme.Text : Theme.Error;
            Button.Text = I18n.Tr("download.close");
            Button.Enabled = true;
            AcceptButton = Button;
            Button.Focus();
            if (External) Front.Notify(this);
        }
    }

    /// <summary>同時に1件の取得。始めるのは DownloadConfirmDialog からだけ。別のスレッドで取得し、状態の変化を画面に知らせる。</summary>
    sealed class DownloadController
    {
        readonly Control invoker;
        bool running;
        /// <summary>取得中（この画面で始めたもの、または MOD などが POST /download で始めたもの）。</summary>
        public bool Active
        {
            get => running || ClientDownload.Active;
            set => running = value;  // 試験用
        }
        public DownloadProgressDialog Dialog;
        DownloadCancel cancel;
        public Thread Worker;
        Action onSuccess;
        Action<string, string> onEnd;
        /// <summary>最後に成功した時刻（API の依頼が直前に 409 になっていれば、もう一度訳すため）。</summary>
        public DateTime? SucceededAt;
        public Func<string, Action<long, long?>, DownloadCancel, string> Run = ModelDownload.Run;  // 試験で差し替える
        public event Action<bool> StateChanged;  // 取得の間 true
        public event Action<string, string> Ended;  // ("ok" / "failed" / "stopped", 文)

        public DownloadController(Control invoker)
        {
            this.invoker = invoker;
            // MOD などの取得の間も、確認ダイアログとモデル管理の「ダウンロード」を押せなくする
            clientListener = started => Post(() => StateChanged?.Invoke(Active));
            ClientDownload.ActiveChanged += clientListener;
        }

        readonly Action<bool> clientListener;

        /// <summary>まず聞く。開いた確認のダイアログを返す（待たない）。onEnd(outcome, message) は1回だけ、
        /// 「キャンセル」なら "declined"、取得したならその結果で呼ぶ。</summary>
        public DownloadConfirmDialog Offer(Form parent, List<DownloadOffer> offers, string reason = null, Action onSuccess = null,
                                           Action<string, string> onEnd = null, string intro = null)
        {
            var dialog = new DownloadConfirmDialog(offers, reason, Active, intro);
            Action<bool> follow = dialog.SetBusy;
            StateChanged += follow;
            var decided = false;
            var disabledParent = false;  // 自分が無効にした親だけを戻す（ほかのモーダルのダイアログで無効になっていた親はそのまま）
            dialog.FormClosed += (s, e) =>
            {
                StateChanged -= follow;
                if (disabledParent && !parent.IsDisposed) parent.Enabled = true;
                if (decided) return;
                decided = true;
                if (dialog.DialogResult != DialogResult.OK) onEnd?.Invoke("declined", "");
                else if (!Start(dialog.Chosen(), onSuccess, onEnd, external: parent == null))
                {
                    onEnd?.Invoke("failed", I18n.Tr("download.err.busy"));
                    using (var box = new MessageDialog(parent, I18n.Tr("download.title"), I18n.Tr("download.err.busy"), null,
                                                       MessageBoxIcon.Warning, new[] { "OK" }, 0, 0))
                    {
                        // 親の無いダイアログ（ほかのアプリの依頼）の答え：これもほかのアプリの後ろに隠さない
                        if (parent == null) box.Shown += (s2, e2) => Front.Keep(box);
                        box.ShowDialog(parent);
                    }
                }
                invoker.BeginInvoke(new Action(dialog.Dispose));
            };
            if (parent != null)
            {
                // Qt の open()（その親のウィンドウだけをふさぐモーダル）
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.Show(parent);
                disabledParent = parent.Enabled;
                parent.Enabled = false;
                dialog.Location = new Point(parent.Left + (parent.Width - dialog.Width) / 2, parent.Top + (parent.Height - dialog.Height) / 2);
            }
            else
            {
                // 親が無いのは、ほかのアプリ（MyBeatSaberStats など）の依頼のとき：その依頼はフォーカスのあるほかのアプリから来て、
                // メイン画面はトレイに隠れているかもしれない。閉じるまでほかのウィンドウより手前に保つ
                dialog.StartPosition = FormStartPosition.CenterScreen;
                dialog.ShowInTaskbar = true;
                dialog.TopMost = true;
                dialog.Show();
                Front.Keep(dialog);
            }
            return dialog;
        }

        /// <summary>進み具合のウィンドウは親を持たない（始めたウィンドウ（モデル管理）を閉じても残り、メイン画面のモーダルの
        /// ダイアログが開いていても「中止」を押せる）。</summary>
        /// <param name="external">ほかのアプリの依頼で始めた取得：進み具合のウィンドウを閉じるまで手前に保つ。</param>
        public bool Start(DownloadOffer offer, Action onSuccess = null, Action<string, string> onEnd = null, bool external = false)
        {
            if (Active) return false;
            running = true;
            this.onSuccess = onSuccess;
            this.onEnd = onEnd;
            var current = cancel = new DownloadCancel();
            if (Dialog != null && !Dialog.IsDisposed)
            {
                Dialog.Running = false;
                Dialog.Close();  // 前の取得の結果
            }
            var dialog = Dialog = new DownloadProgressDialog(offer);
            dialog.StopRequested += current.Cancel;
            dialog.FormClosed += (s, e) => { if (Dialog == dialog) Dialog = null; invoker.BeginInvoke(new Action(dialog.Dispose)); };
            dialog.External = external;
            if (external) dialog.TopMost = true;
            dialog.Show();
            if (external) Front.Keep(dialog);
            StateChanged?.Invoke(true);
            var stopped = offer.UsesMtran ? I18n.Tr("download.stopped_mtran") : I18n.Tr("download.stopped");
            Worker = new Thread(() =>
            {
                string outcome, message;
                try
                {
                    message = Run(offer.Id, (done, total) => Post(() => Dialog?.ShowProgress(done, total)), current);
                    outcome = "ok";
                }
                catch (DownloadCancelled) { outcome = "stopped"; message = stopped; }
                catch (DownloadError error) { outcome = "failed"; message = I18n.Tr("download.failed", ("error", error.Message)); }
                catch (Exception error)  // 思わぬ失敗：それでも表示し、止まったままにしない
                {
                    outcome = "failed";
                    message = I18n.Tr("download.failed", ("error", $"{error.GetType().Name}: {error.Message}"));
                }
                if (current.IsSet && outcome == "failed") { outcome = "stopped"; message = stopped; }
                if (outcome == "ok") SucceededAt = DateTime.UtcNow;
                Post(() => Finish(outcome, message));
            }) { IsBackground = true, Name = "download" };
            Worker.Start();
            return true;
        }

        void Post(Action action)
        {
            try { if (invoker.IsHandleCreated && !invoker.IsDisposed) invoker.BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        /// <summary>アプリの終了：進んでいる取得を止め、一時ファイルを消すのを最大 wait 待つ。</summary>
        public void Shutdown(double wait = 5.0)
        {
            ClientDownload.ActiveChanged -= clientListener;
            if (Active && cancel != null)
            {
                cancel.Cancel();
                Worker?.Join(TimeSpan.FromSeconds(wait));
            }
        }

        public void Finish(string outcome, string message)
        {
            running = false;
            Dialog?.ShowEnd(outcome == "ok", message);
            var success = onSuccess;
            onSuccess = null;
            var ended = onEnd;
            onEnd = null;
            StateChanged?.Invoke(false);
            Ended?.Invoke(outcome, message);
            if (outcome == "ok") success?.Invoke();
            ended?.Invoke(outcome, message);
        }
    }

    // ---- 設定
}
