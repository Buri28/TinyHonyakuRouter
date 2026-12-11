// ホットキー翻訳のキーの扱い（もとの Python 版と同じ動き）。翻訳の流れは QuickTranslator.cs。
// - ホットキーはメインのウィンドウに RegisterHotKey（MOD_NOREPEAT 付き）で登録し、WndProc で WM_HOTKEY を受ける。
//   修飾キーが離されるのを待って SendInput で Ctrl+C を送り、クリップボードのシーケンス番号の変化を最大 0.5 秒待つ。
//   クリップボードは元に戻さない。
// - 設定 hotkey：{"enabled": true, "key": "Ctrl+Alt+T"}（既定）。キーは Qt の QKeySequence の PortableText と同じ書き方。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Gui.Quick
{
    static class Hotkeys
    {
        public const string SettingsKey = "hotkey";
        public const string DefaultKey = "Ctrl+Alt+T";
        public const int MaxTextBytes = 65536;  // API の依頼の本文と同じ上限

        public const int ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;
        public const int WmHotkey = 0x0312;
        public const int HotkeyId = 0x5148;
        public const int ErrorHotkeyAlreadyRegistered = 1409;

        static readonly Dictionary<string, int> Modifiers = new Dictionary<string, int>
        {
            ["ctrl"] = ModControl, ["alt"] = ModAlt, ["shift"] = ModShift, ["meta"] = ModWin, ["win"] = ModWin,
        };

        public static readonly Dictionary<string, int> NamedKeys = new Dictionary<string, int>
        {
            ["space"] = 0x20, ["pgup"] = 0x21, ["pgdown"] = 0x22, ["end"] = 0x23, ["home"] = 0x24, ["left"] = 0x25,
            ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["ins"] = 0x2D, ["insert"] = 0x2D, ["del"] = 0x2E,
            ["delete"] = 0x2E, ["pause"] = 0x13, ["print"] = 0x2C,
        };

        /// <summary>parse_hotkey："Ctrl+Alt+T" → (Win32 の修飾キー, 仮想キー)。使えなければ null。
        /// 英数字・F1〜F24・いくつかの名前のキー。Ctrl・Alt・Win のどれかが要る（Shift だけ・修飾キー無しは不可）。</summary>
        public static (int Mods, int Vk)? Parse(object value)
        {
            if (!(value is string text)) return null;
            var parts = text.Split('+').Select(Py.Strip).ToList();
            if (parts.Count < 2 || parts.Any(p => p.Length == 0)) return null;
            var mods = 0;
            foreach (var part in parts.Take(parts.Count - 1))
            {
                if (!Modifiers.TryGetValue(part.ToLowerInvariant(), out var flag) || (mods & flag) != 0) return null;
                mods |= flag;
            }
            if ((mods & (ModControl | ModAlt | ModWin)) == 0) return null;
            var key = parts[parts.Count - 1].ToLowerInvariant();
            int vk;
            if (key.Length == 1 && ((key[0] >= 'a' && key[0] <= 'z') || (key[0] >= '0' && key[0] <= '9'))) vk = char.ToUpperInvariant(key[0]);
            else if (key[0] == 'f' && key.Length > 1 && key.Substring(1).All(c => c >= '0' && c <= '9')
                     && int.TryParse(key.Substring(1), out var number) && number >= 1 && number <= 24) vk = 0x6F + number;
            else if (NamedKeys.TryGetValue(key, out var named)) vk = named;
            else return null;
            return (mods, vk);
        }

        /// <summary>load_hotkey：壊れた値・無い値は既定に戻す。</summary>
        public static (bool Enabled, string Key) Load()
        {
            var enabled = true;
            var key = DefaultKey;
            if (Settings.Load().Get(SettingsKey) is JsonObject data)
            {
                if (data.Get("enabled") is bool flag) enabled = flag;
                if (Parse(data.Get("key")) != null) key = (string)data.Get("key");
            }
            return (enabled, key);
        }

        /// <summary>save_hotkey：1つのキーだけを書き換える（default・cache・ui_language は残る）。</summary>
        public static void Save(bool enabled, string key)
        {
            if (Parse(key) == null) throw new ArgumentException(key);
            Settings.Update(SettingsKey, new JsonObject { ["enabled"] = enabled, ["key"] = key });
        }

        static readonly string[] Order = { "Ctrl", "Alt", "Shift", "Meta" };

        /// <summary>Qt の書き方にそろえる（修飾キーは Ctrl・Alt・Shift・Meta の順、キーの名前は Qt の PortableText）。</summary>
        public static string Normalize(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var parts = text.Split('+').Select(Py.Strip).ToList();
            if (parts.Count < 2 || parts.Any(p => p.Length == 0)) return text;
            var mods = parts.Take(parts.Count - 1).Select(p =>
            {
                var lower = p.ToLowerInvariant();
                return lower == "win" || lower == "meta" ? "Meta" : lower.Length > 0 ? char.ToUpperInvariant(lower[0]) + lower.Substring(1) : p;
            }).ToList();
            var key = parts[parts.Count - 1];
            var lowerKey = key.ToLowerInvariant();
            var names = new Dictionary<string, string>
            {
                ["space"] = "Space", ["pgup"] = "PgUp", ["pgdown"] = "PgDown", ["end"] = "End", ["home"] = "Home",
                ["left"] = "Left", ["up"] = "Up", ["right"] = "Right", ["down"] = "Down", ["ins"] = "Ins", ["insert"] = "Ins",
                ["del"] = "Del", ["delete"] = "Del", ["pause"] = "Pause", ["print"] = "Print",
            };
            if (names.TryGetValue(lowerKey, out var name)) key = name;
            else if (key.Length == 1) key = key.ToUpperInvariant();
            else if (lowerKey[0] == 'f' && lowerKey.Substring(1).All(char.IsDigit)) key = "F" + lowerKey.Substring(1);
            return string.Join("+", mods.OrderBy(m => Array.IndexOf(Order, m) < 0 ? 9 : Array.IndexOf(Order, m)).Concat(new[] { key }));
        }

        /// <summary>display_key：Windows での書き方（日本語・英語で同じ）。Win キーは Qt の名前 Meta ではなく Win と出す。</summary>
        public static string Display(string key) =>
            string.Join("+", Normalize(key).Split('+').Select(part => part == "Meta" ? "Win" : part));

        /// <summary>auto_target と同じ（日本語と判定した文は en、それ以外は ja）。</summary>
        public static string AutoTarget(string text) => Language.AutoTarget(text);
    }

    /// <summary>Win32 の呼び出し（ホットキー・キーの送信・クリップボード・前面化）。</summary>
    static class NativeInput
    {
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

        [StructLayout(LayoutKind.Sequential)]
        struct GuiThreadInfo
        {
            public int Size, Flags;
            public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public int Left, Top, Right, Bottom;
        }

        /// <summary>このスレッドでメニュー（訳文の右クリックのメニューなど）が開いているか（Qt の activePopupWidget の代わり）。</summary>
        public static Func<bool> MenuOpen = () =>
        {
            var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            return GetGUIThreadInfo(GetCurrentThreadId(), ref info) && (info.Flags & (0x4 | 0x10)) != 0;  // GUI_INMENUMODE・GUI_POPUPMENUMODE
        };

        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hwnd, int id, int mods, int vk);
        [DllImport("user32.dll", SetLastError = true)] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr handle);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr process);
        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder buffer, int size, out int needed);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint attach, uint to, bool on);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

        [StructLayout(LayoutKind.Sequential)]
        struct KeyboardInput
        {
            public ushort Vk, Scan;
            public uint Flags, Time;
            public UIntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MouseInput
        {
            public int Dx, Dy;
            public uint MouseData, Flags, Time;
            public UIntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion
        {
            [FieldOffset(0)] public KeyboardInput Keyboard;
            [FieldOffset(0)] public MouseInput Mouse;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Input
        {
            public uint Type;
            public InputUnion Union;
        }

        const int VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkLWin = 0x5B, VkRWin = 0x5C, VkC = 0x43;
        const int VkLButton = 0x01, VkRButton = 0x02, VkMButton = 0x04, VkEscape = 0x1B;
        const uint KeyUp = 0x2, CfUnicodeText = 13;

        /// <summary>register_hotkey：成功なら 0、失敗なら Win32 のエラー番号。</summary>
        public static Func<IntPtr, int, int, int> Register = (hwnd, mods, vk) =>
            RegisterHotKey(hwnd, Hotkeys.HotkeyId, mods | Hotkeys.ModNoRepeat, vk) ? 0 : Math.Max(1, Marshal.GetLastWin32Error());

        public static Action<IntPtr> Unregister = hwnd => UnregisterHotKey(hwnd, Hotkeys.HotkeyId);

        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        /// <summary>input_state：(マウスのボタンが押されている, Esc が押されている)。カーソルが読めない
        /// （このプロセスのデスクトップが表示されていない）ときは null。</summary>
        public static Func<(bool Pressed, bool Escape)?> State = () =>
        {
            if (!GetCursorPos(out _)) return null;
            return (Down(VkLButton) || Down(VkRButton) || Down(VkMButton), Down(VkEscape));
        };

        public static Func<Point> CursorPosition = () => Cursor.Position;

        static uint Send(IEnumerable<(int Vk, bool Up)> events)
        {
            var inputs = events.Select(e => new Input
            {
                Type = 1,
                Union = new InputUnion { Keyboard = new KeyboardInput { Vk = (ushort)e.Vk, Flags = e.Up ? KeyUp : 0 } },
            }).ToArray();
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input)));
        }

        /// <summary>send_copy：前面のアプリへ Ctrl+C を送る。ホットキーの修飾キーが離されるのを最大 0.6 秒待ち、
        /// まだ押されていれば Ctrl を押した後に離す（間にキーが入るので、Alt・Win だけを離したときのメニューは開かない）。</summary>
        static void SendCopy(double waitRelease = 0.6)
        {
            int[] held = { VkMenu, VkShift, VkLWin, VkRWin };
            var deadline = DateTime.UtcNow.AddSeconds(waitRelease);
            while (DateTime.UtcNow < deadline && held.Concat(new[] { VkControl }).Any(Down)) Thread.Sleep(20);
            var events = new List<(int, bool)> { (VkControl, false) };
            events.AddRange(held.Where(Down).Select(vk => (vk, true)));
            events.AddRange(new[] { (VkC, false), (VkC, true), (VkControl, true) });
            Send(events);
        }

        /// <summary>クリップボードの文字（無ければ ""）。ほかのアプリが開いている間は少し待ってやり直す。</summary>
        public static string ReadClipboardText()
        {
            var opened = false;
            for (var i = 0; i < 25; i++)
            {
                if (OpenClipboard(IntPtr.Zero)) { opened = true; break; }
                Thread.Sleep(20);
            }
            if (!opened) throw new InvalidOperationException(I18n.Tr("quick.clipboard_busy"));
            try
            {
                var handle = GetClipboardData(CfUnicodeText);
                if (handle == IntPtr.Zero) return "";
                var pointer = GlobalLock(handle);
                if (pointer == IntPtr.Zero) return "";
                try
                {
                    var chars = (int)((ulong)GlobalSize(handle) / 2);
                    var text = Marshal.PtrToStringUni(pointer, chars);
                    var end = text.IndexOf('\0');
                    return end >= 0 ? text.Substring(0, end) : text;
                }
                finally { GlobalUnlock(handle); }
            }
            finally { CloseClipboard(); }
        }

        /// <summary>copy_selection：前面のアプリの選択を写して返す（写らなければ ""。前からある内容は使わない）。</summary>
        public static string CopySelection(double timeout = 0.5)
        {
            var before = GetClipboardSequenceNumber();
            SendCopy();
            var deadline = DateTime.UtcNow.AddSeconds(timeout);
            while (DateTime.UtcNow < deadline)
            {
                if (GetClipboardSequenceNumber() != before)
                {
                    Thread.Sleep(30);  // 全部の形式を書き終えるのを待つ
                    return ReadClipboardText();
                }
                Thread.Sleep(10);
            }
            return "";
        }

        static string DesktopName(uint thread)
        {
            var handle = GetThreadDesktop(thread);
            var buffer = new StringBuilder(256);
            if (handle == IntPtr.Zero || !GetUserObjectInformation(handle, 2, buffer, buffer.Capacity * 2, out _)) return null;
            return buffer.ToString();
        }

        /// <summary>force_activate：Windows が普通の前面化を断ったとき、前面のウィンドウが同じデスクトップにある場合だけ前面に出す。</summary>
        public static bool ForceActivate(IntPtr hwnd)
        {
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero || foreground == hwnd) return false;
            var other = GetWindowThreadProcessId(foreground, IntPtr.Zero);
            var mine = GetCurrentThreadId();
            var name = DesktopName(mine);
            if (other == 0 || name == null || DesktopName(other) != name) return false;
            AttachThreadInput(mine, other, true);
            try { return SetForegroundWindow(hwnd); }
            finally { AttachThreadInput(mine, other, false); }
        }

        [DllImport("user32.dll")] public static extern bool EnableWindow(IntPtr hwnd, bool enable);
    }

    /// <summary>設定したホットキーをウィンドウに登録する（Python 版の Hotkey）。</summary>
    sealed class Hotkey
    {
        readonly Func<IntPtr> window;
        public string Registered { get; private set; }

        public Hotkey(Func<IntPtr> window) { this.window = window; }

        /// <summary>("off" | "ok" | "failed" | "invalid", エラー番号)。前のキーは外してから登録する。</summary>
        public (string State, int Error) Apply(bool enabled, string key)
        {
            Unregister();
            if (!enabled) return ("off", 0);
            var parsed = Hotkeys.Parse(key);
            if (parsed == null) return ("invalid", 0);
            var error = NativeInput.Register(window(), parsed.Value.Mods, parsed.Value.Vk);
            if (error != 0) return ("failed", error);
            Registered = key;
            return ("ok", 0);
        }

        public void Unregister()
        {
            if (Registered == null) return;
            NativeInput.Unregister(window());
            Registered = null;
        }
    }
}
