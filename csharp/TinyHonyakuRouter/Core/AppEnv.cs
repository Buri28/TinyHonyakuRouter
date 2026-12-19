// 環境変数と保存先（もとの Python 版の env・ADDRESS・SETTINGS_FILE・opus_folder・mtran_model_root ほか）。
// Python 版は一部を読み込み時に決めるが、C# 版は呼ぶたびに読む（動いている間に環境変数は変わらないので結果は同じ）。
using System;
using System.IO;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Core
{
    static class AppEnv
    {
        /// <summary>TINYHONYAKUROUTER_&lt;name&gt; を読む。無ければ fallback。</summary>
        public static string Get(string name, string fallback = null) =>
            Environment.GetEnvironmentVariable("TINYHONYAKUROUTER_" + name) ?? fallback;

        /// <summary>OLLAMA_PORT が数字でないときのエラー文の始まり（画面では ScreenError が置き換える）。</summary>
        public const string BadOllamaPort = "TINYHONYAKUROUTER_OLLAMA_PORT is not a port number";

        static int Port(string name, int fallback)
        {
            var text = Get(name);
            if (text == null) return fallback;
            if (!Py.TryParseInt(text, out var port) || port < 0 || port > 65535)
                throw new InvalidOperationException($"TINYHONYAKUROUTER_{name} is not a port number: {text}");
            return (int)port;
        }

        /// <summary>待ち受けのポート（試験のときだけ TINYHONYAKUROUTER_PORT で変える）。</summary>
        public static int ApiPort => Port("PORT", 8766);

        /// <summary>ローカルの Ollama のポート（試験で模擬のサーバーを使うときだけ変える）。</summary>
        public static int OllamaPort => Port("OLLAMA_PORT", 11434);

        public static string Home => Py.Home();

        public static string SettingsFile =>
            Get("SETTINGS") ?? Path.Combine(Home, ".config", "tinyhonyakurouter", "settings.json");

        public static string SettingsDir => ParentOf(SettingsFile);

        public static string DictionaryDir => Path.Combine(SettingsDir, "dictionaries");

        public static string CacheFile => Path.Combine(SettingsDir, "translation_cache.sqlite3");

        /// <summary>ctranslate2 のモデルと自分の内蔵モデル（bergamot-en-ja）のフォルダ。</summary>
        public static string OpusFolder(string model) =>
            Path.Combine(Get("OPUS_MT_DIR") ?? Path.Combine(SettingsDir, "models"), model);

        public static string MtranModelRoot =>
            EmptyIsCurrent(Get("MTRAN_MODEL_DIR")) ?? Path.Combine(Home, ".config", "mtran", "models");

        /// <summary>TINYHONYAKUROUTER_BERGAMOT_DIR（空なら指定なし）。</summary>
        public static string BergamotFixedDir
        {
            get { var value = Get("BERGAMOT_DIR"); return string.IsNullOrEmpty(value) ? null : value; }
        }

        /// <summary>C# 版だけが使うフォルダ（WebView2 のデータとログ）。試験では TINYHONYAKUROUTER_DATA_DIR で分ける。</summary>
        public static string DataDir =>
            Get("DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                            "TinyHonyakuRouter");

        public static string WebView2Dir => Path.Combine(DataDir, "WebView2");

        /// <summary>builtin（WebView2）を最後の依頼から閉じるまでの秒数。既定 300 秒。試験のときだけ変える。</summary>
        public static double BuiltinIdleSeconds
        {
            get
            {
                var text = Get("BUILTIN_IDLE_SECONDS");
                return text != null && double.TryParse(text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0 ? seconds : 300;
            }
        }

        // Python の Path("") は "."（今のフォルダ）。
        static string EmptyIsCurrent(string value) => value == null ? null : value.Length == 0 ? "." : value;

        /// <summary>Path(x).parent と同じ（区切りの無い名前なら "."）。</summary>
        public static string ParentOf(string path)
        {
            var parent = Path.GetDirectoryName(Py.PathText(path));
            return string.IsNullOrEmpty(parent) ? "." : parent;
        }
    }
}
