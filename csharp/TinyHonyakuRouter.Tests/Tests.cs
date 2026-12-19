using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Data;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;
using static TinyHonyakuRouter.Tests.Helpers;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        static string Root => EnvScope.Current.Root;

        static void UseSettings(string folder = null)
        {
            folder = folder ?? Path.Combine(Root, "settings");
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_SETTINGS", Path.Combine(folder, "settings.json"));
        }

        // ---- 共有の表（tests/fixtures/shared。Python 版は tests/test_shared_tables.py）

        public static void DetectLanguageTable()
        {
            var table = Table("detect_language.json");
            foreach (List<object> row in List(table["detect"]))
                Check.Equal(row[1], Language.Detect((string)row[0]), (string)row[0]);
            foreach (List<object> row in List(table["auto_target"]))
                Check.Equal(row[1], Language.AutoTarget((string)row[0]), (string)row[0]);
        }

        static JsonObject Reference(string name) => (JsonObject)Table("python_reference.json")[name];

        public static void JapaneseKanjiBitmapMatchesPython()
        {
            // Python 版の _japanese_kanji（cp932・shift_jis_2004）が U+3400〜U+9FFF で出した '0'/'1' の列（python_reference.json に
            // sha256 と '1' の数を保存）と、埋め込んだ表を読んだ結果が一致する
            var reference = Reference("japanese_kanji");
            var mine = new string(Enumerable.Range(0x3400, 0xA000 - 0x3400).Select(c => Language.IsJapaneseKanji((char)c) ? '1' : '0').ToArray());
            Check.Equal(((JsonNumber)reference["ones"]).Raw, mine.Count(c => c == '1').ToString(), "ones");
            Check.Equal((string)reference["sha256"], Sha256Hex(Encoding.ASCII.GetBytes(mine)), "kanji table differs from Python");
            Check.True(Language.IsJapaneseKanji('漢') && Language.IsJapaneseKanji('語') && !Language.IsJapaneseKanji('们'), "samples");
        }

        static string Sha256Hex(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        public static void EnvTable()
        {
            foreach (JsonObject row in List(Table("env.json")["cases"]))
            {
                Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_" + (string)row["name"], null);
                foreach (var pair in (JsonObject)row["set"]) Environment.SetEnvironmentVariable(pair.Key, (string)pair.Value);
                Check.Equal(row["expected"], AppEnv.Get((string)row["name"], (string)row["default"]), Json.Serialize(row["set"], false));
                foreach (var pair in (JsonObject)row["set"]) Environment.SetEnvironmentVariable(pair.Key, null);
            }
        }

        public static void I18nTable()
        {
            var table = Table("i18n.json");
            foreach (List<object> row in List(table["resolve"]))
                Check.Equal(row[2], I18n.Resolve(row[0] is JsonNumber n ? (object)n.Raw : row[0], (string)row[1]), Json.Serialize(row, false));
            foreach (List<object> row in List(table["normalize"]))
                Check.Equal(row[1], I18n.NormalizeChoice(row[0]), Json.Serialize(row, false));
            try
            {
                foreach (List<object> row in List(table["tr"]))
                {
                    I18n.SetLanguage((string)row[0]);
                    var values = ((JsonObject)row[2]).Select(p => (p.Key, p.Value)).ToArray();
                    Check.Equal(row[3], I18n.Tr((string)row[1], values), (string)row[1]);
                }
            }
            finally { I18n.SetLanguage("ja"); }
        }

        public static void I18nStringsHaveBothLanguages()
        {
            // Resources\strings.json が正本。Python 版の test_i18n.py の test_every_key_has_both_languages と同じ確かめ方
            Check.True(I18n.Strings.Count > 100, "strings loaded");
            foreach (var entry in I18n.Strings)
            {
                Check.Equal("en,ja", string.Join(",", entry.Value.Keys.OrderBy(k => k)), entry.Key);
                Check.True(entry.Value.Values.All(v => v.Length > 0), entry.Key + " empty");
                var fields = entry.Value.ToDictionary(p => p.Key, p => string.Join(",", Regex.Matches(p.Value, @"{(\w+)}").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x)));
                Check.Equal(fields["ja"], fields["en"], entry.Key + " fields");
                Check.True(!Regex.IsMatch(entry.Value["en"], "[\u3040-\u30ff\u4e00-\u9fff]"), entry.Key + " has Japanese in en");
            }
            // \u30bd\u30fc\u30b9\u306e Tr("\u30ad\u30fc") \u306e\u30ad\u30fc\u304c strings.json \u306b\u3042\u308b\uff08\u6587\u8a00\u3092\u6d88\u3057\u305f\u3068\u304d\u306b\u3001\u4f7f\u3063\u3066\u3044\u308b\u30ad\u30fc\u3092\u6d88\u3057\u3066\u3044\u306a\u3044\u304b\uff09
            var source = Path.Combine(Program.Repo, "csharp", "TinyHonyakuRouter");
            var used = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part == "obj" || part == "bin"))
                .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\bTr\(\s*""([A-Za-z0-9_.]+)""\s*[,)]").Cast<Match>().Select(m => m.Groups[1].Value))
                .Distinct().ToList();
            Check.True(used.Count > 100, "Tr keys found: " + used.Count);
            var missing = used.Where(k => !I18n.Strings.ContainsKey(k)).ToList();
            Check.True(missing.Count == 0, "keys used but not in strings.json: " + string.Join(", ", missing));
            // 組み立てて使うキー（MainWindow の "status." + State）
            foreach (var state in new[] { "running", "stopped", "start_failed" })
                Check.True(I18n.Strings.ContainsKey("status." + state), "status." + state);
        }

        public static void CacheFillTable()
        {
            var table = Table("cache_fill.json");
            foreach (List<object> row in List(table["fill"]))
            {
                var (bar, percent) = TranslationCache.Fill(long.Parse(((JsonNumber)row[0]).Raw), int.Parse(((JsonNumber)row[1]).Raw));
                Check.Equal(int.Parse(((JsonNumber)row[2]).Raw), bar, "bar " + row[0]);
                Check.Equal(double.Parse(((JsonNumber)row[3]).Raw, System.Globalization.CultureInfo.InvariantCulture), percent, "percent " + row[0]);
            }
            foreach (List<object> row in List(table["format"]))
                Check.Equal(row[1], TranslationCache.FormatSize(long.Parse(((JsonNumber)row[0]).Raw)), "format " + row[0]);
        }

        static Dictionary LoadDictionary(object content, bool bom)
        {
            var path = Path.Combine(AppEnv.DictionaryDir, "d.json");
            if (File.Exists(path)) File.Delete(path);
            if (content != null)
            {
                var bytes = Encoding.UTF8.GetBytes((string)content);
                if (bom) bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(bytes).ToArray();
                File.WriteAllBytes(path, bytes);
            }
            return Dictionary.Load("d.json");
        }

        public static void DictionaryTable()
        {
            UseSettings();
            Directory.CreateDirectory(AppEnv.DictionaryDir);
            var table = Table("dictionary.json");
            foreach (JsonObject row in List(table["load"]))
            {
                string kind, message = null;
                try { kind = LoadDictionary(row["content"], Equals(row.Get("bom"), true)).SourceTerms ? "source_terms" : "replace"; }
                catch (DictionaryException error) { kind = "error"; message = error.Message; }
                Check.Equal(row["kind"], kind, Json.Serialize(row["content"], false));
                if (row.ContainsKey("message")) Check.Equal(row["message"], message, Json.Serialize(row["content"], false));
            }
            foreach (JsonObject row in List(table["apply"]))
                Check.Equal(row["expected"], Dictionary.Apply((string)row["translation"], LoadDictionary(row["content"], false)), (string)row["translation"]);
            foreach (JsonObject row in List(table["mark"]))
            {
                var (marked, terms, prefix) = Dictionary.MarkSourceTerms((string)row["text"], LoadDictionary(row["content"], false));
                Check.Equal(row["marked"], marked, (string)row["text"]);
                Check.Equal(row["prefix"], prefix, (string)row["text"]);
                Check.Equal(Json.Serialize(row["terms"], false),
                            Json.Serialize(new JsonObjectFrom(terms).Value, false), "terms " + row["text"]);
            }
            foreach (JsonObject row in List(table["restore"]))
            {
                var terms = ((JsonObject)row["terms"]).ToDictionary(p => p.Key, p => (string)p.Value);
                Check.Equal(row["expected"], Dictionary.RestoreSourceTerms((string)row["translation"], terms, (string)row["prefix"]), (string)row["translation"]);
            }
            foreach (List<object> row in List(table["names"]))
                Check.Equal(row[1], Dictionary.IsName(row[0] is JsonNumber n ? (object)n.Raw.Length : row[0]), Json.Serialize(row[0], false));
        }

        sealed class JsonObjectFrom
        {
            public JsonObject Value = new JsonObject();
            public JsonObjectFrom(Dictionary<string, string> source) { foreach (var p in source) Value[p.Key] = p.Value; }
        }

        public static void BuiltinDirTable()
        {
            foreach (JsonObject row in List(Table("builtin_dir.json")["cases"]))
            {
                using (var scope = new EnvScope())
                {
                    string F(object text) => ((string)text).Replace("{root}", scope.Root).Replace('/', '\\');
                    foreach (var folder in List(row.Get("mkdir") ?? new List<object>())) Directory.CreateDirectory(F(folder));
                    foreach (var file in List(row.Get("files") ?? new List<object>()))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(F(file)));
                        File.WriteAllBytes(F(file), new byte[0]);
                    }
                    foreach (var folder in List(row.Get("complete") ?? new List<object>()))
                    {
                        Directory.CreateDirectory(F(folder));
                        foreach (var (name, size) in Engines.BuiltinFiles)
                            using (var stream = File.Create(Path.Combine(F(folder), name))) stream.SetLength(size);
                    }
                    foreach (var folder in List(row.Get("partial") ?? new List<object>()))
                    {
                        Directory.CreateDirectory(F(folder));
                        File.WriteAllBytes(Path.Combine(F(folder), ".model.enja.intgemm.alphas.bin.abc.zst.part"), new byte[] { 1 });
                    }
                    foreach (var pair in (JsonObject)(row.Get("env") ?? new JsonObject())) Environment.SetEnvironmentVariable(pair.Key, F(pair.Value));
                    Check.Equal(Path.GetFullPath(F(row["expected"])).ToLowerInvariant(), Path.GetFullPath(Engines.BuiltinDir()).ToLowerInvariant(), (string)row["name"]);
                }
            }
        }

        // ---- JSON（Python の json と同じ読み書き）

        public static void JsonMatchesPython()
        {
            // Python の json.dumps(json.loads(文書), ensure_ascii=…) が出したバイト列（python_reference.json）と同じになる。
            // invalid は Python の json.loads が受け付けなかった文書
            var reference = Reference("json");
            var rows = List(reference["dumps"]);
            Check.Equal(18, rows.Count, "rows");
            foreach (JsonObject row in rows)
            {
                var document = (string)row["document"];
                var ascii = (bool)row["ascii"];
                var actual = BitConverter.ToString(PairAware(Json.Serialize(Json.Parse(document), ascii))).Replace("-", "").ToLowerInvariant();
                Check.Equal((string)row["hex"], actual, document + (ascii ? " ascii" : ""));
            }
            Check.Equal(17, List(reference["invalid"]).Count, "invalid documents");
            foreach (string document in List(reference["invalid"]))
                Check.Throws<JsonException>(() => Json.Parse(document), Py.Repr(document));
        }

        static byte[] PairAware(string text)
        {
            var bytes = new List<byte>();
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    bytes.AddRange(Encoding.UTF8.GetBytes(text.Substring(i, 2)));
                    i++;
                }
                else if (char.IsSurrogate(c))
                {
                    bytes.Add((byte)(0xE0 | (c >> 12)));
                    bytes.Add((byte)(0x80 | ((c >> 6) & 0x3F)));
                    bytes.Add((byte)(0x80 | (c & 0x3F)));
                }
                else bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
            }
            return bytes.ToArray();
        }

        // ---- 設定（知らないキーを残す。Python の update_settings と同じバイト列になる）

        public static void SettingsUpdateKeepsUnknownKeysLikePython()
        {
            // Python 版の update_settings・save_ui_language・save_default を同じ順に呼んだ後の settings.json（python_reference.json）
            var reference = Reference("settings_update");
            var cs = Path.Combine(Root, "cs");
            Directory.CreateDirectory(cs);
            File.WriteAllText(Path.Combine(cs, "settings.json"), (string)reference["original"], new UTF8Encoding(false));
            UseSettings(cs);
            Settings.Update("dictionary", "日本語.json");
            Settings.SaveUiLanguage("en");
            Settings.SaveDefault("builtin", "bergamot-en-ja");
            var actual = File.ReadAllBytes(Path.Combine(cs, "settings.json"));
            Check.Equal((string)reference["expected"], Encoding.UTF8.GetString(actual), "settings.json");
            Check.Equal("settings.json", string.Join(",", Directory.GetFiles(cs).Select(Path.GetFileName)), "no temporary file left");
        }

        public static void SettingsDefaultsAndEachOther()
        {
            UseSettings();
            Check.Equal("True,50", string.Join(",", Settings.LoadCache().Enabled, Settings.LoadCache().MaxMb), "defaults");
            Check.Equal("auto", Settings.LoadUiLanguage(), "ui default");
            Check.True(Settings.LoadDefault() == null, "no default");
            Settings.SaveDefault("ollama", Engines.OllamaModel);
            Settings.SaveCache(false, 20);
            Check.Equal("ollama", Settings.LoadDefault().Value.Engine, "default kept");
            Settings.SaveDefault("builtin", "bergamot-en-ja");
            Check.Equal("False,20", string.Join(",", Settings.LoadCache().Enabled, Settings.LoadCache().MaxMb), "cache kept");
            Check.Equal("{\"default\": {\"engine\": \"builtin\", \"model\": \"bergamot-en-ja\"}, \"cache\": {\"enabled\": false, \"max_mb\": 20}}",
                        File.ReadAllText(AppEnv.SettingsFile), "file");
            foreach (var (content, enabled, max) in new[]
            {
                ("{\"cache\": {\"enabled\": \"yes\", \"max_mb\": 0}}", true, 50), ("{\"cache\": {\"enabled\": false, \"max_mb\": 10241}}", false, 50),
                ("{\"cache\": {\"max_mb\": 5.0}}", true, 50), ("{\"cache\": {\"max_mb\": true}}", true, 50), ("{\"cache\": {\"max_mb\": 10240}}", true, 10240),
                ("{\"cache\": []}", true, 50), ("[1]", true, 50), ("not json", true, 50), ("\ufeff{\"cache\": {\"max_mb\": 3}}", true, 50),
            })
            {
                File.WriteAllText(AppEnv.SettingsFile, content, new UTF8Encoding(false));
                Check.Equal($"{enabled},{max}", string.Join(",", Settings.LoadCache().Enabled, Settings.LoadCache().MaxMb), content);
            }
            File.WriteAllText(AppEnv.SettingsFile, "{\"ui_language\": \"xx\", \"dictionary\": \"../x.json\", \"default\": {\"engine\": 1, \"model\": \"m\"}}");
            Check.Equal("auto", Settings.LoadUiLanguage(), "broken ui");
            Check.True(Settings.LoadDictionaryName() == null, "bad dictionary name");
            Check.True(Settings.LoadDefault() == null, "bad default");
        }

        public static void FailedSettingsSaveKeepsPrevious()
        {
            UseSettings();
            Settings.Update("cache", new JsonObject { ["enabled"] = false, ["max_mb"] = 100 });
            Settings.Update("dictionary", "previous.json");
            var before = File.ReadAllBytes(AppEnv.SettingsFile);
            File.SetAttributes(AppEnv.SettingsFile, FileAttributes.ReadOnly);
            try
            {
                Check.Throws<IOException>(() => Settings.Update("dictionary", "new.json"), "read-only settings");
            }
            finally { File.SetAttributes(AppEnv.SettingsFile, FileAttributes.Normal); }
            Check.True(before.SequenceEqual(File.ReadAllBytes(AppEnv.SettingsFile)), "settings unchanged");
            Check.Equal("settings.json", string.Join(",", Directory.GetFiles(AppEnv.SettingsDir).Select(Path.GetFileName)), "no temporary file left");
        }

        // ---- キャッシュ（test_cache.py・test_cache_usage.py の検査）

        static CacheKey Key(string text, string engine = "e", string model = "m") => new CacheKey(engine, model, "en", "ja", text);

        public static void CacheLruEviction()
        {
            UseSettings();
            var cache = new TranslationCache();
            var keys = Enumerable.Range(0, 4).Select(i => Key("t" + i)).ToArray();
            long size = keys[0].Values.Sum(v => Encoding.UTF8.GetByteCount((string)v)) + 10;
            foreach (var key in keys.Take(3)) cache.Put(key, new string('x', 10), size * 3);
            cache.Get(keys[0]);  // 最近使ったので、keys[1] がいちばん古い
            cache.Put(keys[3], new string('x', 10), size * 3);
            Check.True(cache.Get(keys[1]) == null, "oldest removed");
            foreach (var key in new[] { keys[0], keys[2], keys[3] }) Check.Equal(new string('x', 10), cache.Get(key), "kept");
            Check.Equal((size * 3, 3L), cache.Usage(), "usage");
            cache.Trim(size);
            Check.Equal(1L, cache.Usage().Count, "trim");
            Check.Equal(new string('x', 10), cache.Get(keys[3]), "newest kept");
        }

        public static void CacheLoweringLimitTrims()
        {
            UseSettings();
            var cache = new TranslationCache();
            cache.Put(Key("a"), new string('x', 1 << 20), 50L << 20);
            cache.Put(Key("b"), new string('y', 100), 50L << 20);
            Settings.SaveCache(true, 1);
            Check.Equal(1L, cache.Usage().Count, "count");
            Check.Equal(new string('y', 100), cache.Get(Key("b")), "b");
        }

        public static void CacheTooLargeIsNotStoredAndModelIsPartOfKey()
        {
            UseSettings();
            var cache = new TranslationCache();
            cache.Put(Key("big"), new string('z', 100), 10);
            Check.Equal((0L, 0L), cache.Usage(), "too large");
            cache.Put(Key("Hello", "ollama", "other:1b"), "別モデルの訳", 1 << 20);
            Check.True(cache.Get(Key("Hello", "ollama", Engines.OllamaModel)) == null, "other model");
            Check.Equal("別モデルの訳", cache.Get(Key("Hello", "ollama", "other:1b")), "same model");
        }

        public static void CacheNulAndUnicodeKeys()
        {
            UseSettings();
            var cache = new TranslationCache();
            var text = "map\0source-terms-v1\0__THR0__ 😀 é";
            cache.Put(Key(text), "訳\0文", 1 << 20);
            Check.Equal("訳\0文", cache.Get(Key(text)), "nul");
            Check.True(cache.Get(Key("map")) == null, "prefix does not match");
            Check.Equal((long)(Encoding.UTF8.GetByteCount("e" + "m" + "en" + "ja" + text + "訳\0文")), cache.Usage().Bytes, "size in UTF-8 bytes");
        }

        public static void CacheClearAndBrokenFile()
        {
            UseSettings();
            var cache = new TranslationCache();
            cache.Put(Key("a"), "1", 1 << 20);
            cache.Put(Key("b"), "2", 1 << 20);
            Check.Equal(2L, cache.Usage().Count, "two");
            cache.Clear();
            Check.Equal((0L, 0L), cache.Usage(), "cleared");
            File.WriteAllBytes(cache.Path, Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("not a database", 100))));
            Check.Throws<SqliteException>(() => cache.Get(Key("a")), "broken file");
            cache.Clear();
            Check.Equal((0L, 0L), cache.Usage(), "usable again");
        }

        public static void CacheWaitsForAnotherWriter()
        {
            // ほかのプロセス（Python 版など）が書いている間も、待ってから読み書きする（すぐ失敗しない）
            UseSettings();
            var cache = new TranslationCache();
            cache.Put(Key("a"), "1", 1 << 20);
            var locked = new ManualResetEventSlim();
            var writer = new Thread(() =>
            {
                using (var other = new SqliteConnection(cache.Path, 10000))
                {
                    other.Execute("BEGIN IMMEDIATE");
                    locked.Set();
                    Thread.Sleep(1500);
                    other.Execute("COMMIT");
                }
            });
            writer.Start();
            locked.Wait();
            Check.Equal("1", cache.Get(Key("a")), "get while another writer holds the lock");
            cache.Put(Key("b"), "2", 1 << 20);
            Check.Equal(2L, cache.Usage().Count, "put while another writer held the lock");
            writer.Join();
        }

        public static void CacheChangedEvents()
        {
            UseSettings();
            var cache = new TranslationCache(Path.Combine(Root, "c.sqlite3"));
            var calls = 0;
            Action listener = () => calls++;
            Action broken = () => throw new InvalidOperationException("listener failed");
            TranslationCache.Changed += listener;
            TranslationCache.Changed += broken;
            try
            {
                cache.Put(Key("a"), "x", 1 << 20);
                Check.Equal(1, calls, "put");
                cache.Trim(1 << 20);
                Check.Equal(1, calls, "trim without removal");
                cache.Trim(1);
                Check.Equal(2, calls, "trim with removal");
                cache.Clear();
                Check.Equal(3, calls, "clear");
            }
            finally
            {
                TranslationCache.Changed -= listener;
                TranslationCache.Changed -= broken;
            }
        }

        public static void PythonCacheIsReadableAndBack()
        {
            // Python 版が作ったキャッシュ（python_cache.sqlite3。3件）を読み、Python 版と同じ使用量を数え、書き足せる。
            // 逆向き（C# 版が作ったものを Python 版が読む）は Python 版を消したので確かめない（同じファイルを書き足して読めることで代える）
            var reference = Reference("cache");
            UseSettings();
            Directory.CreateDirectory(Path.GetDirectoryName(AppEnv.CacheFile));
            File.Copy(Path.Combine(Program.Shared, (string)reference["file"]), AppEnv.CacheFile);
            var cache = new TranslationCache();
            var usage = List(reference["usage"]);
            Check.Equal(((JsonNumber)usage[0]).Raw + "," + ((JsonNumber)usage[1]).Raw, cache.Usage().Bytes + "," + cache.Usage().Count, "usage like Python");
            // cache_model は Python 版と同じ形（モデル名@model.bin の sha256 の先頭 12 文字.後処理の版）。Python 版が訳したときの
            // opus-mt-ja-en は 2026-12-11 に原本からの変換に替えたので sha256 が違い、その訳は今のモデルでは返さない
            var oldModel = (string)reference["cache_model"];
            Check.Equal("opus-mt-ja-en@7b0ff2195d9a.2", oldModel, "cache_model of the Python version");
            var model = (string)OpusModels.CacheModel("ctranslate2", "opus-mt-ja-en");
            Check.Equal("opus-mt-ja-en@e96d00966af7." + OpusModels.OutputVersion, model, "cache_model of the current model");
            // Chrome は行ごとに訳す前の（2行目以降が抜けた）訳を返さない。Edge のキーは変えない
            Check.Equal("default@lines1", OpusModels.CacheModel("chrome", "default"), "cache_model of Chrome");
            Check.Equal("default", OpusModels.CacheModel("edge", "default"), "cache_model of Edge");
            Check.Equal(TimeSpan.FromSeconds(26), BrowserTranslation.Chrome.AnswerTimeout("a\r\n\n b\n c\n  "), "Chrome waits per line");
            Check.Equal(TimeSpan.FromSeconds(120), BrowserTranslation.Chrome.AnswerTimeout(string.Join("\n", Enumerable.Repeat("x", 60))), "Chrome wait limit");
            Check.Equal(TimeSpan.FromSeconds(20), BrowserTranslation.Edge.AnswerTimeout("a\nb\nc"), "Edge waits once");
            Check.Equal("訳", cache.Get(Key("Hello", "ollama", Engines.OllamaModel)), "python entry");
            Check.Equal("__THR0__だ", cache.Get(Key("map\0source-terms-v1\0__THR0__ 😀", "builtin", "bergamot-en-ja")), "nul entry");
            Check.Equal("Hello", cache.Get(new CacheKey("ctranslate2", oldModel, "ja", "en", "こんにちは")), "cache_model");
            Check.Equal(null, cache.Get(new CacheKey("ctranslate2", model, "ja", "en", "こんにちは")), "no entry of the old model");
            cache.Put(Key("C# から", "mtran", "default"), "From C#", 1 << 20);
            Check.Equal("From C#", new TranslationCache().Get(Key("C# から", "mtran", "default")), "C# entry in the Python file");
            Check.Equal(4L, new TranslationCache().Usage().Count, "4 entries");
        }

        // ---- 二重起動の防止（test_single_instance.py と同じ取り決め）

        public static void SingleInstanceNotifiesTheFirst()
        {
            var name = "TinyHonyakuRouter-test-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            using (var first = SingleInstance.Acquire(0, nameOverride: name))
            {
                Check.True(first != null, "first");
                var shown = new ManualResetEventSlim();
                var quit = new ManualResetEventSlim();
                first.ShowRequested += shown.Set;
                first.QuitRequested += quit.Set;
                Check.True(SingleInstance.Acquire(0, show: false, nameOverride: name) == null, "second (startup)");
                Check.True(!shown.Wait(500), "no show for --startup");
                Check.True(SingleInstance.Acquire(0, nameOverride: name) == null, "second");
                Check.True(shown.Wait(3000), "show requested");
                Check.True(SingleInstance.NotifyExisting(name, "quit"), "quit sent");
                Check.True(quit.Wait(3000), "quit requested");
            }
            using (var again = SingleInstance.Acquire(0, nameOverride: name))
                Check.True(again != null, "free after the first closed");
        }

        // ---- Python 版の文字の扱い

        public static void PyHelpers()
        {
            Check.Equal("a", Py.Strip("\u3000\x1c a \u2028\x85"), "strip");
            Check.Equal("\u200b", Py.Strip(" \u200b "), "zero width is not space");
            foreach (var (text, ok, value) in new[] { ("8766", true, 8766L), (" +8_766 ", true, 8766L), ("-5", true, -5L), ("8__7", false, 0L), ("_1", false, 0L), ("", false, 0L), ("１２", true, 12L), ("1.0", false, 0L) })
            {
                Check.Equal(ok, Py.TryParseInt(text, out var parsed), "int " + text);
                if (ok) Check.Equal(value, parsed, "int value " + text);
            }
            Check.Equal("'a.json'", Py.Repr("a.json"), "repr");
            Check.Equal("\"it's\"", Py.Repr("it's"), "repr quote");
            Check.Equal("'C:\\\\x'", Py.Repr("C:\\x"), "repr backslash");
            Check.Equal("C:\\a\\b", Py.PathText("C:/a//b/./"), "path");
            Check.Equal(".", Py.PathText(""), "empty path");
        }
    }
}
