// メイン画面の更新：新しい版の確認（起動のときと1日ごと。別のスレッド）、右上のボタンとトレイの表示、確認・ダウンロード・終了。
// ファイルの差し替えは Core\AppUpdate.cs。
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Gui.Common;
using TinyHonyakuRouter.Gui.Dialogs;
using TinyHonyakuRouter.Models;

namespace TinyHonyakuRouter.Gui
{
    sealed partial class MainWindow
    {
        // トレイに常駐し続けるので、起動のときだけでなく1日ごとに確かめる。ログインの直後はネットワークがまだ無いことが多いので、失敗したら早めにもう一度
        const int UpdateInterval = 24 * 60 * 60 * 1000, UpdateRetry = 10 * 60 * 1000;
        readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer();
        UpdateRelease newVersion;      // 見つかった新しい版
        bool checkingUpdate, askingUpdate;
        Action<UpdateRelease, string> updateAsked;  // 確認の結果を待っている、利用者の操作
        DownloadCancel updateCheck, updateCancel;
        Thread updateWorker;
        System.Windows.Forms.Timer updateWait;  // 開いているウィンドウが閉じるのを待っている間
        string updateReady;                     // そのとき、展開し終えた作業フォルダー
        internal DownloadProgressDialog UpdateProgress;

        /// <summary>試験で差し替える：確認、更新するフォルダー、差し替え役の起動。</summary>
        internal static Func<DownloadCancel, UpdateRelease> FindUpdate = AppUpdate.Check;
        internal static string UpdateFolder = Path.GetDirectoryName(Application.ExecutablePath);
        internal static Action<string, Version, bool> LaunchUpdate = AppUpdate.Launch;

        void StartUpdateChecks()
        {
            updateTimer.Tick += (s, e) => CheckForUpdate(null);
            CheckForUpdate(null);
        }

        /// <summary>別のスレッドで確かめる。失敗は記録するだけで、画面には出さない。done は利用者が押したとき：結果（見つかった版か失敗）を渡す。</summary>
        internal void CheckForUpdate(Action<UpdateRelease, string> done)
        {
            updateAsked = done ?? updateAsked;
            ShowUpdateState();
            if (checkingUpdate) return;  // 進んでいる確認の結果を使う
            checkingUpdate = true;
            updateTimer.Stop();
            var cancel = updateCheck = new DownloadCancel();
            new Thread(() =>
            {
                UpdateRelease found = null;
                string failure = null;
                try { found = FindUpdate(cancel); }
                catch (Exception error)
                {
                    failure = error is DownloadError ? error.Message : $"{error.GetType().Name}: {error.Message}";
                    if (!cancel.IsSet) Log.Write("update check: " + failure);
                }
                Post(() =>
                {
                    checkingUpdate = false;
                    if (Quitting) return;
                    if (failure == null) newVersion = found;
                    updateTimer.Interval = failure == null ? UpdateInterval : UpdateRetry;
                    updateTimer.Start();
                    var asked = updateAsked;
                    updateAsked = null;
                    ShowUpdateState();
                    ShowStatus();
                    asked?.Invoke(found, failure);
                });
            }) { IsBackground = true, Name = "update check" }.Start();
        }

        void ShowUpdateState()
        {
            var checking = updateAsked != null;
            var found = newVersion != null;
            UpdateButton.Text = checking ? I18n.Tr("update.button_checking")
                : found ? I18n.Tr("update.button_new", ("version", newVersion.Version)) : I18n.Tr("update.button", ("version", Version));
            UpdateButton.Enabled = !checking;
            tips.SetToolTip(UpdateButton, I18n.Tr(found ? "update.tip_new" : "update.tip"));
            Theme.Highlight(UpdateButton, found);
            updateAction.Visible = updateSeparator.Visible = found;
            if (found) updateAction.Text = I18n.Tr("update.button_new", ("version", newVersion.Version));
        }

        /// <summary>右上のボタンとトレイのメニュー。新しい版があれば更新を勧め、無ければ確かめて結果を知らせる。</summary>
        void UpdateClicked(bool fromTray)
        {
            if (UpdateProgress != null) { UpdateProgress.Activate(); return; }
            if (askingUpdate) return;
            if (newVersion != null) { OfferUpdate(fromTray); return; }
            CheckForUpdate((found, failure) =>
            {
                if (askingUpdate || UpdateProgress != null) return;
                if (found != null) OfferUpdate(fromTray);
                else if (failure != null) AskUpdate(fromTray, I18n.Tr("update.check_failed", ("error", failure)), MessageBoxIcon.Warning);
                else ShowUpdateBox(fromTray, I18n.Tr("update.latest", ("version", Version)), MessageBoxIcon.Information, 0, I18n.Tr("dialog.close"));
            });
        }

        /// <summary>知らせて、押したボタンの番号を返す。最後のボタンが Esc・×。</summary>
        int ShowUpdateBox(bool fromTray, string text, MessageBoxIcon icon, int defaultButton, params string[] buttons)
        {
            var owner = Visible ? this : null;
            askingUpdate = true;
            try
            {
                using (var box = new MessageDialog(owner, I18n.Tr("update.title"), text, null, icon, buttons, defaultButton, buttons.Length - 1))
                {
                    if (fromTray || owner == null) PlaceAtTray(box);
                    box.ShowDialog(owner);
                    return box.Clicked;
                }
            }
            finally { askingUpdate = false; }
        }

        /// <summary>自動で進められないときの知らせ。リリースページを開ける。</summary>
        void AskUpdate(bool fromTray, string text, MessageBoxIcon icon, string page = ReleasePage)
        {
            if (ShowUpdateBox(fromTray, text, icon, 1, I18n.Tr("update.open_page"), I18n.Tr("dialog.close")) == 0) OpenUrl(page);
        }

        void OfferUpdate(bool fromTray)
        {
            var release = newVersion;
            var blocked = AppUpdate.Blocked(UpdateFolder, release);
            if (blocked != null)
            {
                AskUpdate(fromTray, I18n.Tr("update.manual", ("reason", blocked), ("version", release.Version)), MessageBoxIcon.Information, release.Page);
                return;
            }
            var text = I18n.Tr("update.confirm", ("version", release.Version), ("current", Version), ("size", ModelDownload.FormatSize(release.Size)));
            int choice;
            while ((choice = ShowUpdateBox(fromTray, text, MessageBoxIcon.Information, 1, I18n.Tr("update.notes"), I18n.Tr("update.start"),
                                           I18n.Tr("settings.cancel"))) == 0) OpenUrl(release.Page);
            if (choice != 1 || Quitting) return;
            if (Downloads.Active) UpdateFailed(fromTray, I18n.Tr("update.err.model_download"));
            else RunUpdate(release, fromTray);
        }

        void RunUpdate(UpdateRelease release, bool fromTray)
        {
            var cancel = updateCancel = new DownloadCancel();
            var dialog = UpdateProgress = new DownloadProgressDialog(I18n.Tr("update.title"), I18n.Tr("update.progress", ("version", release.Version)),
                                                                    I18n.Tr("settings.cancel"));
            dialog.StopRequested += cancel.Cancel;
            if (fromTray || !Visible) PlaceAtTray(dialog);
            dialog.Show();
            var folder = UpdateFolder;
            updateWorker = new Thread(() =>
            {
                string work = null, failure = null;
                try { work = AppUpdate.Prepare(folder, release, (done, total) => Post(() => UpdateProgress?.ShowProgress(done, total)), cancel); }
                catch (DownloadCancelled) { }
                catch (Exception error)
                {
                    Log.Write("update: " + error);
                    failure = error is DownloadError || error is UpdateError ? error.Message : $"{error.GetType().Name}: {error.Message}";
                }
                Post(() => Prepared(release, fromTray, work, cancel.IsSet ? null : failure));
            }) { IsBackground = true, Name = "update" };
            updateWorker.Start();
        }

        void Prepared(UpdateRelease release, bool fromTray, string work, string failure)
        {
            if (work != null && !Quitting && !updateCancel.IsSet && !Downloads.Active && Application.OpenForms.Cast<Form>().Any(form => form.Modal))
            {
                // 辞書の編集などを、保存する前に終わらせない
                updateReady = work;
                UpdateProgress.Detail.Text = I18n.Tr("update.waiting");
                var timer = updateWait = new System.Windows.Forms.Timer { Interval = 300 };
                timer.Tick += (s, e) =>
                {
                    timer.Dispose();
                    updateReady = null;
                    Prepared(release, fromTray, work, null);
                };
                timer.Start();
                return;
            }
            if (work != null && (Quitting || updateCancel.IsSet || Downloads.Active))
            {
                // 受け取り終えた直後の「キャンセル」と、その間に始まったモデルのダウンロード（終了で中止させない）
                AppUpdate.RemoveWork(work);
                work = null;
                if (!Quitting && !updateCancel.IsSet) failure = I18n.Tr("update.err.model_download");
            }
            if (work != null)
            {
                UpdateProgress.Button.Enabled = false;
                UpdateProgress.Detail.Text = I18n.Tr("update.restarting");
                UpdateProgress.Refresh();
                try
                {
                    LaunchUpdate(work, release.Version, !Visible);
                    CloseUpdateProgress();
                    QuitApp();
                    return;
                }
                catch (UpdateError error)
                {
                    Log.Write("update: " + error);
                    failure = error.Message;
                }
            }
            CloseUpdateProgress();
            if (failure != null && !Quitting) UpdateFailed(fromTray, failure);
        }

        void UpdateFailed(bool fromTray, string reason) =>
            AskUpdate(fromTray, I18n.Tr("update.failed", ("error", reason)), MessageBoxIcon.Warning);

        void CloseUpdateProgress()
        {
            var dialog = UpdateProgress;
            UpdateProgress = null;
            dialog.Running = false;
            dialog.Close();
            dialog.Dispose();
        }

        /// <summary>アプリの終了：確認と取得を止め、途中のファイルを消すのを待つ。</summary>
        void StopUpdate()
        {
            updateTimer.Stop();
            updateCheck?.Cancel();
            updateCancel?.Cancel();
            updateWorker?.Join(5000);
            updateWait?.Dispose();
            if (updateReady != null) AppUpdate.RemoveWork(updateReady);
            updateReady = null;
        }

        /// <summary>画面を出さずに更新した後の知らせ。</summary>
        public void NotifyUpdated() =>
            Tray.ShowBalloonTip(8000, I18n.Tr("update.title"), I18n.Tr("update.done", ("version", Version)), ToolTipIcon.Info);
    }
}
