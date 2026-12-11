// ログイン時の自動起動（もとの Python 版と同じ）。今の Windows ユーザーのスタートアップフォルダー（shell:startup）に
// TinyHonyakuRouter.lnk を置く。リンク先はこの exe、引数は --startup、作業フォルダーは exe のフォルダー。
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Core
{
    static class WindowsStartup
    {
        public const string StartupArgument = "--startup";
        public const string ShortcutName = "TinyHonyakuRouter.lnk";

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetFolderPath(IntPtr owner, int folder, IntPtr token, int flags, StringBuilder path);

        /// <summary>試験で差し替える（利用者のスタートアップフォルダーに触れないように）。exe を試すときは
        /// 環境変数 TINYHONYAKUROUTER_STARTUP_DIR（試験用）でフォルダーを変える。</summary>
        public static Func<string> ShortcutPath = () =>
        {
            var folder = AppEnv.Get("STARTUP_DIR");
            if (!string.IsNullOrEmpty(folder)) return Path.Combine(folder, ShortcutName);
            var path = new StringBuilder(260);
            // CSIDL_STARTUP（7）は今のユーザーのフォルダー（フォルダーのリダイレクトも含む）
            var result = SHGetFolderPath(IntPtr.Zero, 7, IntPtr.Zero, 0, path);
            if (result != 0 || path.Length == 0) throw new IOException($"SHGetFolderPathW (Startup): 0x{result:X8}");
            return Path.Combine(path.ToString(), ShortcutName);
        };

        public static bool Registered()
        {
            try { return File.Exists(ShortcutPath()); }
            catch (IOException) { return true; }  // 確かめられない：解除は押せるようにする（Python 版と同じ）
        }

        /// <summary>ショートカットを作る。Explorer が起動するフォルダーの外で保存してから、古いリンクと入れ替える。</summary>
        public static void Register(string exe, string arguments = StartupArgument)
        {
            exe = Path.GetFullPath(exe);
            var path = ShortcutPath();
            var folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            var work = Path.Combine(folder, "tmp" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(work);
            try
            {
                var pending = Path.Combine(work, ShortcutName);
                var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("WScript.Shell is not available");
                object shell = null, link = null;
                try
                {
                    shell = Activator.CreateInstance(type);
                    link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { pending });
                    var linkType = link.GetType();
                    void Set(string name, object value) => linkType.InvokeMember(name, System.Reflection.BindingFlags.SetProperty, null, link, new[] { value });
                    Set("TargetPath", exe);
                    Set("WorkingDirectory", Path.GetDirectoryName(exe));
                    Set("Arguments", arguments);
                    linkType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
                }
                catch (System.Reflection.TargetInvocationException error)
                {
                    throw new IOException(error.InnerException?.Message ?? error.Message, error);
                }
                catch (COMException error)
                {
                    throw new IOException(error.Message, error);
                }
                finally
                {
                    if (link != null && Marshal.IsComObject(link)) Marshal.ReleaseComObject(link);
                    if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
                }
                if (File.Exists(path)) File.Replace(pending, path, null);
                else File.Move(pending, path);
            }
            finally
            {
                try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        public static void Unregister()
        {
            var path = ShortcutPath();
            if (File.Exists(path)) File.Delete(path);
        }

        /// <summary>今のショートカットのリンク先と引数（無ければ null）。</summary>
        public static (string Target, string Arguments)? Read()
        {
            var path = ShortcutPath();
            if (!File.Exists(path)) return null;
            var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("WScript.Shell is not available");
            object shell = null, link = null;
            try
            {
                shell = Activator.CreateInstance(type);
                link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
                var linkType = link.GetType();
                string Get(string name) => linkType.InvokeMember(name, System.Reflection.BindingFlags.GetProperty, null, link, null) as string ?? "";
                return (Get("TargetPath"), Get("Arguments"));
            }
            catch (System.Reflection.TargetInvocationException error)
            {
                throw new IOException(error.InnerException?.Message ?? error.Message, error);
            }
            catch (COMException error)
            {
                throw new IOException(error.Message, error);
            }
            finally
            {
                if (link != null && Marshal.IsComObject(link)) Marshal.ReleaseComObject(link);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
            }
        }

        /// <summary>導入処理が1回だけ自動起動を登録したことを示す設定のキー。</summary>
        public const string SetupMarker = "startup_registered_by_setup";

        /// <summary>MyBeatSaberStats の導入処理（tinyhonyakurouter_setup.py）と MapMemo の導入処理（TinyHonyakuRouterInstaller.cs）が導入の後に呼ぶ（起動引数 --setup-startup）。
        /// ログイン時の自動起動を利用者ごとに1回だけ登録し、設定に startup_registered_by_setup を書く
        /// （利用者が後で解除したら、次の導入でも登録し直さない）。利用者が自分で登録したショートカットは残す。
        /// 戻り値は registered（登録した）・kept（触れていない）。</summary>
        public static string SetupOnce(string exe)
        {
            // 設定を読めない（ほかのプログラムが開いている・壊れているなど）ときは何もしない。Settings.Load は読めないと空を返すので、
            // 続けると利用者が解除した自動起動を登録し直し、記録だけの settings.json で設定を置き換えてしまう。
            var file = AppEnv.SettingsFile;
            if (File.Exists(file))
            {
                try { Json.Parse(new System.Text.UTF8Encoding(false, true).GetString(File.ReadAllBytes(file))); }
                catch (Exception error) when (error is JsonException || error is ArgumentException)
                {
                    throw new IOException($"{file} could not be read: {error.Message}", error);
                }
            }
            if (Equals(Settings.Load().Get(SetupMarker), true)) return "kept";
            var registered = false;
            if (!File.Exists(ShortcutPath()))  // トレイなどから利用者が登録したショートカットは残す
            {
                Register(exe);
                registered = true;
            }
            try { Settings.Update(SetupMarker, true); }
            catch (Exception error) when (registered && (error is IOException || error is UnauthorizedAccessException))
            {
                throw new StartupRecordException(error.Message, error);
            }
            return registered ? "registered" : "kept";
        }
    }

    /// <summary>自動起動は登録したが、そのことを設定に書けなかった（次の導入でまた登録されうる）。</summary>
    sealed class StartupRecordException : IOException
    {
        public StartupRecordException(string message, Exception inner) : base(message, inner) { }
    }
}
