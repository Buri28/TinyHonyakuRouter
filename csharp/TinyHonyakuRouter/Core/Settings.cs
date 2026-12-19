// 設定ファイル（settings.json）の読み書き。もとの Python 版の load_settings・update_settings ほかと同じ。
// 1つのキーだけを書き換え、知らないキーは値も順も変えずに残す。書き方は Python の json.dumps(data) と同じ。
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Core
{
    static class Settings
    {
        // 読むときもロックする（依頼のスレッドが、GUI の書き換え中のファイルを読まないように）。
        static readonly object Lock = new object();
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public const int CacheMaxMb = 10240;

        /// <summary>設定ファイル全体（無い・読めないときは空）。</summary>
        public static JsonObject Load()
        {
            lock (Lock)
            {
                try
                {
                    // Python は encoding="utf-8" で読むので、BOM 付きは JSON として読めず空になる（同じにする）。
                    var text = StrictUtf8.GetString(File.ReadAllBytes(AppEnv.SettingsFile));
                    return Json.Parse(text) as JsonObject ?? new JsonObject();
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException
                                              || error is JsonException || error is ArgumentException
                                              || error is NotSupportedException)
                {
                    return new JsonObject();
                }
            }
        }

        /// <summary>1つのキーだけを置き換え、ほかは残す（default と cache が互いを消さない）。</summary>
        public static void Update(string key, object value)
        {
            lock (Lock)
            {
                var data = Load();
                data[key] = value;
                Write(data);
            }
        }

        /// <summary>いくつかのキーを1回で置き換え、ほかは残す。Update と違い、設定ファイルがあって読めない（開かれている・
        /// JSON のオブジェクトでない）ときは IOException にして書かない（導入処理が利用者の設定を置き換えないように）。</summary>
        public static void UpdateExisting(JsonObject changes)
        {
            lock (Lock)
            {
                var data = LoadExisting();
                foreach (var change in changes) data[change.Key] = change.Value;
                Write(data);
            }
        }

        /// <summary>設定ファイル全体。無ければ空。あって読めないときは IOException（Load は空を返す）。</summary>
        public static JsonObject LoadExisting()
        {
            lock (Lock)
            {
                var file = AppEnv.SettingsFile;
                if (!File.Exists(file)) return new JsonObject();
                try
                {
                    return Json.Parse(StrictUtf8.GetString(File.ReadAllBytes(file))) as JsonObject
                           ?? throw new IOException($"{file} is not a JSON object");
                }
                catch (Exception error) when (error is JsonException || error is ArgumentException)
                {
                    throw new IOException($"{file} could not be read: {error.Message}", error);
                }
            }
        }

        static void Write(JsonObject data)
        {
            var file = Path.GetFullPath(AppEnv.SettingsFile);
            var folder = Path.GetDirectoryName(file);
            Directory.CreateDirectory(folder);
            var stage = Path.Combine(folder, "tmp" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                File.WriteAllBytes(stage, Encoding.UTF8.GetBytes(Json.Serialize(data, ensureAscii: true)));
                // Python の Path.replace（MoveFileExW の MOVEFILE_REPLACE_EXISTING）と同じ。
                if (!MoveFileEx(stage, file, MoveFileReplaceExisting))
                    throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
            finally
            {
                try { File.Delete(stage); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        const int MoveFileReplaceExisting = 1;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string existing, string target, int flags);

        /// <summary>メイン画面で最後に選び直したエンジンとモデル（次の起動で画面の一覧ができる前の依頼と、一覧の初期選択に使う）。無ければ null。</summary>
        public static (string Engine, string Model)? LoadDefault()
        {
            if (Load().Get("default") is JsonObject data && data.Get("engine") is string engine
                && data.Get("model") is string model && Array.IndexOf(RemovedEngines, engine) < 0)
                return (engine, model);
            return null;
        }

        /// <summary>削除したエンジン。保存値に残っていても無いものとして扱い、既定の選び方に戻す。</summary>
        static readonly string[] RemovedEngines = { "firefox" };

        public static void SaveDefault(string engine, string model) =>
            Update("default", new JsonObject { ["engine"] = engine, ["model"] = model });

        public static string LoadUiLanguage() => I18n.NormalizeChoice(Load().Get(I18n.SettingsKey));

        public static void SaveUiLanguage(string choice) => Update(I18n.SettingsKey, I18n.NormalizeChoice(choice));

        /// <summary>画面の色（"theme": {"mode": system・dark・light, "accent": プリセットの名前か "#rrggbb"}）。無い・読めない値は既定（dark・cyan）。</summary>
        public static (string Mode, string Accent) LoadTheme()
        {
            var data = Load().Get("theme") as JsonObject;
            return (Gui.Common.Theme.NormalizeMode(data?.Get("mode")), Gui.Common.Theme.NormalizeAccent(data?.Get("accent")));
        }

        public static void SaveTheme(string mode, string accent) =>
            Update("theme", new JsonObject { ["mode"] = Gui.Common.Theme.NormalizeMode(mode), ["accent"] = Gui.Common.Theme.NormalizeAccent(accent) });

        public static string LoadDictionaryName()
        {
            var name = Load().Get("dictionary") as string;
            return Dictionary.IsName(name) ? name : null;
        }

        public static (bool Enabled, int MaxMb) LoadCache()
        {
            bool enabled = true;
            int maxMb = 50;
            if (Load().Get("cache") is JsonObject data)
            {
                if (data.Get("enabled") is bool flag) enabled = flag;
                if (data.Get("max_mb") is JsonNumber number && number.TryGetInt64(out var size) && size >= 1
                    && size <= CacheMaxMb)
                    maxMb = (int)size;
            }
            return (enabled, maxMb);
        }

        public static void SaveCache(bool enabled, int maxMb)
        {
            Update("cache", new JsonObject { ["enabled"] = enabled, ["max_mb"] = maxMb });
            new TranslationCache().Trim((long)maxMb << 20);
        }
    }
}
