// エンジンのエラー文（HTTP API が返す英語の文）を、画面に出す文へ置き換える。
// API の文は変えない。環境変数の名前は、画面を見る利用者には要らないので画面の文に入れない。
using TinyHonyakuRouter.Core;

namespace TinyHonyakuRouter.Translation
{
    static class ScreenError
    {
        // API の文の始まり → 画面の文（Resources/strings.json のキー）
        static readonly (string Start, string Key)[] Known =
        {
            (Mtran.Unreachable, "engine.err.mtran_unreachable"),
            (Mtran.TokenRejected, "download.err.mtran_token"),
            (Mtran.BadUrl, "engine.err.mtran_url"),
            (LibreTranslation.BadUrl, "engine.err.libre_url"),
            (AppEnv.BadOllamaPort, "engine.err.ollama_port"),
        };

        /// <summary>画面に出す文。置き換えるもの以外は、受け取った文のまま返す。</summary>
        public static string Text(string error)
        {
            if (error != null)
                foreach (var (start, key) in Known)
                    if (error.StartsWith(start, System.StringComparison.Ordinal)) return I18n.Tr(key);
            return error;
        }
    }
}
