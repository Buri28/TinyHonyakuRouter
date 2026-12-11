// 内蔵翻訳（Bergamot）の「〇〇語→英語」のモデル。英語を経由して日本語にも訳す（〇〇語→en と en→ja の2回）。
// 訳せる言語の一覧は、Mozilla Remote Settings の translations-models-v2 の記録から作る：
// - Resources/bergamot_models.json（csharp/tools/update-bergamot-models.ps1 が取得した一覧から作る。exe に埋め込む）
// - 利用者が承認した取得のときに読んだ一覧（モデルフォルダの bergamot-models.json。あればこちらを使う）
// 記録の選び方（Select）は Firefox と同じく、Android だけのものを除き、通常版で使えるもの（無ければ nightly 用）のうち版の新しいもの。
// 英→日（bergamot-en-ja）は今までどおり Engines.BuiltinFiles と Engines.BuiltinDir で扱う（ここでは扱わない）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Translation
{
    /// <summary>WebView2 の Bergamot に読み込ませる1方向のモデル（ファイルの順は model, lex, vocab...）。</summary>
    sealed class BergamotLoad
    {
        public string From, To, Folder;
        public string[] Files;
        /// <summary>読み込み済みかを見分ける印（フォルダとファイルの大きさ・更新時刻）。取り直したモデルは読み直す。</summary>
        public string Signature;

        public static BergamotLoad Create(string from, string to, string folder, string[] files)
        {
            var signature = new StringBuilder(Path.GetFullPath(folder));
            foreach (var name in files)
            {
                var info = new FileInfo(Path.Combine(folder, name));
                signature.Append('|').Append(name).Append(':').Append(info.Exists ? info.Length : -1)
                         .Append(':').Append(info.Exists ? info.LastWriteTimeUtc.Ticks : 0);
            }
            return new BergamotLoad { From = from, To = to, Folder = folder, Files = files, Signature = signature.ToString() };
        }
    }

    /// <summary>CLD2 の判定（言語コードは CLD2 のもの。iw・no・zh・zh-Hant・un など）。</summary>
    sealed class Cld2Guess
    {
        public string Code;
        public int Percent;
        public bool Reliable;

        public static Cld2Guess FromJson(JsonObject detection)
        {
            var languages = detection.Get("languages") as List<object>;
            var first = languages?.OfType<JsonObject>().FirstOrDefault();
            var percent = first?.Get("percent") is JsonNumber number && number.TryGetInt64(out var value) ? (int)value : 0;
            return new Cld2Guess
            {
                Code = detection.Get("language") as string ?? "un",
                Percent = first != null && Equals(first.Get("code"), detection.Get("language")) ? percent : 0,
                Reliable = detection.Get("reliable") is bool reliable && reliable,
            };
        }
    }

    sealed class BergamotFile
    {
        public string Name, Type;
        /// <summary>展開後の大きさと、配られる（zstd で圧縮した）大きさ。</summary>
        public long Size, Download;
    }

    sealed class BergamotPair
    {
        public string From, To, Version;
        public List<BergamotFile> Files = new List<BergamotFile>();

        public string Name => ModelName(From, To);

        public static string ModelName(string from, string to) => $"bergamot-{from}-{to}";

        /// <summary>Bergamot に渡す順（model, lex, vocab か srcvocab・trgvocab）。</summary>
        public string[] LoadOrder() => BergamotModels.LoadOrder(Files.Select(f => (f.Name, f.Type)));
    }

    static class BergamotModels
    {
        public const string CatalogFile = "bergamot-models.json";
        public const string ManifestFile = "manifest.json";
        static readonly object sync = new object();
        static List<BergamotPair> pairs;
        static string pairsFrom;

        /// <summary>試験で差し替える（null なら埋め込みの一覧と取得のときに読んだ一覧）。</summary>
        public static List<BergamotPair> Override;

        /// <summary>モデルを置くフォルダ（ctranslate2 のモデルと同じ場所の bergamot-&lt;from&gt;-en）。</summary>
        public static string Folder(string from, string to = "en") => AppEnv.OpusFolder(BergamotPair.ModelName(from, to));

        static string LocalCatalog => AppEnv.OpusFolder(CatalogFile);

        /// <summary>英語へ訳せる言語（日本語を除く。英語と日本語の間は今までのエンジンで訳す）の一覧。</summary>
        public static List<BergamotPair> Pairs
        {
            get
            {
                if (Override != null) return Override;
                lock (sync)
                {
                    var local = LocalCatalog;
                    if (pairs != null && pairsFrom == local) return pairs;
                    List<BergamotPair> loaded = null;
                    try
                    {
                        if (File.Exists(local)) loaded = Parse(Json.Parse(File.ReadAllText(local, Encoding.UTF8)));
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is JsonException
                                                  || error is InvalidCastException || error is FormatException)
                    {
                        loaded = null;  // 壊れていれば埋め込みの一覧
                    }
                    if (loaded == null || loaded.Count == 0) loaded = LoadBundledCatalog();
                    pairsFrom = local;
                    return pairs = loaded;
                }
            }
        }

        internal static List<BergamotPair> LoadBundledCatalog()
        {
            using (var stream = typeof(BergamotModels).Assembly.GetManifestResourceStream("bergamot_models.json"))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return Parse(Json.Parse(reader.ReadToEnd()));
        }

        /// <summary>取得のときに読んだ一覧を保存する（次からその一覧で訳せる言語を決める）。</summary>
        public static void SaveCatalog(List<BergamotPair> fetched)
        {
            if (fetched.Count == 0) return;
            var path = LocalCatalog;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            var stage = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";
            File.WriteAllText(stage, Json.Serialize(ToJson(fetched), false), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(stage, path, null);
            else File.Move(stage, path);
            lock (sync) pairs = null;
        }

        public static JsonObject ToJson(List<BergamotPair> list) => new JsonObject
        {
            ["source"] = ModelDownload.BergamotSourceDefault + ModelDownload.BergamotCollection,
            ["pairs"] = list.Select(pair => (object)new JsonObject
            {
                ["from"] = pair.From, ["to"] = pair.To, ["version"] = pair.Version,
                ["files"] = pair.Files.Select(file => (object)new JsonObject
                {
                    ["name"] = file.Name, ["type"] = file.Type, ["size"] = file.Size, ["download"] = file.Download,
                }).ToList(),
            }).ToList(),
        };

        static long Long(object value) => long.Parse(((JsonNumber)value).Raw, CultureInfo.InvariantCulture);

        public static List<BergamotPair> Parse(object data) =>
            ((List<object>)((JsonObject)data)["pairs"]).Cast<JsonObject>().Select(pair => new BergamotPair
            {
                From = (string)pair["from"], To = (string)pair["to"], Version = pair.Get("version") as string ?? "",
                Files = ((List<object>)pair["files"]).Cast<JsonObject>().Select(file => new BergamotFile
                {
                    Name = (string)file["name"], Type = (string)file["type"], Size = Long(file["size"]), Download = Long(file["download"]),
                }).ToList(),
            }).Where(pair => IsSafeName(pair.From) && pair.To == "en" && pair.Files.All(f => IsSafeName(f.Name))
                             && LoadOrder(pair.Files.Select(f => (f.Name, f.Type))) != null).ToList();

        /// <summary>フォルダ名・ファイル名に使ってよい名前（英数字・-・.・_ だけで、.. を含まない）。</summary>
        public static bool IsSafeName(string name) =>
            !string.IsNullOrEmpty(name) && name.Length < 200 && Regex.IsMatch(name, "^[A-Za-z0-9][A-Za-z0-9._-]*$") && !name.Contains("..");

        public static string[] LoadOrder(IEnumerable<(string Name, string Type)> files)
        {
            var list = files.ToList();
            string One(string type) => list.Count(f => f.Type == type) == 1 ? list.Single(f => f.Type == type).Name : null;
            var model = One("model");
            var lex = One("lex");
            if (model == null || lex == null) return null;
            var vocab = One("vocab");
            if (vocab != null && list.Count == 3) return new[] { model, lex, vocab };
            var source = One("srcvocab");
            var target = One("trgvocab");
            if (source != null && target != null && list.Count == 4) return new[] { model, lex, source, target };
            return null;
        }

        /// <summary>一覧のその言語（大文字・小文字は区別しない）。無ければ null。</summary>
        public static BergamotPair Find(string from) =>
            from == null ? null : Pairs.FirstOrDefault(p => string.Equals(p.From, from, StringComparison.OrdinalIgnoreCase));

        /// <summary>英語へ訳せる言語のコード（一覧の綴り）。</summary>
        public static IEnumerable<string> Languages => Pairs.Select(p => p.From);

        // ---- 取得したモデル（フォルダの manifest.json）

        /// <summary>取得が終わったモデル：manifest.json があり、そこに書いたファイルがその大きさでそろっている。</summary>
        public static BergamotLoad Ready(string from, string to = "en")
        {
            if (!IsSafeName(from) || !IsSafeName(to)) return null;  // API の source をそのままフォルダ名にしない
            var folder = Folder(from, to);
            try
            {
                var manifest = ReadManifest(folder);
                if (manifest == null) return null;
                foreach (var (name, _, size) in manifest.Value.Files)
                {
                    var info = new FileInfo(Path.Combine(folder, name));
                    if (!info.Exists || info.Length != size || (info.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                }
                return BergamotLoad.Create(from, to, folder, manifest.Value.Order);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException
                                          || error is NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>取得したモデルのある言語（一覧から消えた言語も、フォルダにあれば使う）。</summary>
        public static List<string> Installed()
        {
            var found = new List<string>();
            try
            {
                var root = AppEnv.OpusFolder("");
                if (!Directory.Exists(root)) return found;
                foreach (var folder in Directory.EnumerateDirectories(root, "bergamot-*-en"))
                {
                    var name = Path.GetFileName(folder);
                    var from = name.Substring("bergamot-".Length, name.Length - "bergamot-".Length - "-en".Length);
                    if (IsSafeName(from) && Ready(from) != null) found.Add(from);
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException) { }
            return found.OrderBy(code => code, StringComparer.Ordinal).ToList();
        }

        public static (List<(string Name, string Type, long Size)> Files, string[] Order, string Version)? ReadManifest(string folder)
        {
            var path = Path.Combine(folder, ManifestFile);
            if (!File.Exists(path)) return null;
            JsonObject data;
            try { data = Json.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject; }
            catch (JsonException) { return null; }
            if (!(data?.Get("files") is List<object> items)) return null;
            var files = new List<(string, string, long)>();
            foreach (var item in items)
            {
                if (!(item is JsonObject file) || !(file.Get("name") is string name) || !IsSafeName(name) || !(file.Get("type") is string type)
                    || !(file.Get("size") is JsonNumber size) || !size.TryGetInt64(out var length)) return null;
                files.Add((name, type, length));
            }
            var order = LoadOrder(files.Select(f => (f.Item1, f.Item2)));
            if (order == null) return null;
            return (files, order, data.Get("version") as string ?? "");
        }

        public static void WriteManifest(string folder, BergamotPair pair, Dictionary<string, string> hashes)
        {
            var data = new JsonObject
            {
                ["from"] = pair.From, ["to"] = pair.To, ["version"] = pair.Version,
                ["files"] = pair.Files.Select(file => (object)new JsonObject
                {
                    ["name"] = file.Name, ["type"] = file.Type, ["size"] = file.Size, ["sha256"] = hashes[file.Name],
                }).ToList(),
            };
            var path = Path.Combine(folder, ManifestFile);
            var stage = Path.Combine(folder, "." + ManifestFile + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part");
            File.WriteAllText(stage, Json.Serialize(data, false), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(stage, path, null);
            else File.Move(stage, path);
        }

        // ---- Mozilla の記録から選ぶ

        static readonly Regex VersionPattern = new Regex(@"^(\d+)\.(\d+)(?:a(\d+))?$");

        /// <summary>版の大小（3.1 &gt; 3.0 &gt; 3.0a1）。読めない版は最も小さい。</summary>
        public static int CompareVersions(string a, string b)
        {
            long Key(string text)
            {
                var match = VersionPattern.Match(text ?? "");
                if (!match.Success) return -1;
                var alpha = match.Groups[3].Success ? long.Parse(match.Groups[3].Value) : 9999;
                return long.Parse(match.Groups[1].Value) * 100000000 + long.Parse(match.Groups[2].Value) * 10000 + Math.Min(alpha, 9999);
            }
            return Key(a).CompareTo(Key(b));
        }

        /// <summary>記録の filter_expression を、Windows の通常版で使うもの（2）・nightly だけのもの（1）・使わないもの（0）に分ける。</summary>
        public static int FilterRank(string filter)
        {
            var text = (filter ?? "").Trim();
            if (text.Length == 0 || text == "env.appinfo.OS != 'Android'") return 2;
            if (text == "env.channel == 'default' || env.channel == 'nightly'") return 1;
            return 0;
        }

        static readonly Regex Hex64 = new Regex("^[0-9a-f]{64}$");

        /// <summary>一覧（Remote Settings の data）から、各言語→英語の記録の組を選ぶ。ファイル名 → 記録。</summary>
        public static List<(BergamotPair Pair, Dictionary<string, JsonObject> Records)> Select(object data)
        {
            var result = new List<(BergamotPair, Dictionary<string, JsonObject>)>();
            var usable = (data as List<object> ?? new List<object>()).OfType<JsonObject>().Where(record =>
                record.Get("sourceLanguage") is string from && IsSafeName(from) && Equals(record.Get("targetLanguage"), "en")
                && from != "ja" && from != "en"
                && record.Get("name") is string name && IsSafeName(name) && record.Get("fileType") is string
                && record.Get("decompressedHash") is string expanded && Hex64.IsMatch(expanded)
                && record.Get("decompressedSize") is JsonNumber size && size.TryGetInt64(out var s) && s > 0
                && record.Get("attachment") is JsonObject attachment && attachment.Get("hash") is string hash && Hex64.IsMatch(hash)
                && attachment.Get("size") is JsonNumber packed && packed.TryGetInt64(out var p) && p > 0
                && attachment.Get("location") is string location && location.Length > 0
                && FilterRank(record.Get("filter_expression") as string) > 0).ToList();
            foreach (var language in usable.GroupBy(r => (string)r["sourceLanguage"]).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var groups = language.GroupBy(r => (Version: r.Get("version") as string ?? "", Rank: FilterRank(r.Get("filter_expression") as string)))
                    .OrderByDescending(g => g.Key.Rank).ThenByDescending(g => g.Key.Version, Comparer<string>.Create(CompareVersions));
                foreach (var group in groups)
                {
                    // 同じ種類が複数あれば新しいもの
                    var byType = group.GroupBy(r => (string)r["fileType"])
                        .Select(g => g.OrderByDescending(r => r.Get("last_modified") is JsonNumber n && double.TryParse(n.Raw, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out var d) ? d : 0).First()).ToList();
                    var pair = new BergamotPair
                    {
                        From = language.Key, To = "en", Version = group.Key.Version,
                        Files = byType.Select(r => new BergamotFile
                        {
                            Name = (string)r["name"], Type = (string)r["fileType"], Size = Long(r["decompressedSize"]),
                            Download = Long(((JsonObject)r["attachment"])["size"]),
                        }).OrderBy(f => f.Name, StringComparer.Ordinal).ToList(),
                    };
                    if (pair.LoadOrder() == null) continue;  // そろっていない組は使わない
                    result.Add((pair, byType.ToDictionary(r => (string)r["name"], r => r)));
                    break;
                }
            }
            return result;
        }
    }
}
