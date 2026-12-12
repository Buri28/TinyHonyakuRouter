// Windows 版 ZIP に同梱する辞書（exe の隣の dictionaries\Beat Saber 日本語.json）。MyBeatSaberStats・MapMemo の導入処理が呼ぶ
// --setup-startup（Program.SetupStartup）の中で、利用者の辞書フォルダへ写し、新規の導入（IsNewInstall）なら選ぶ。
// --setup-startup を呼ぶのはこの2つの導入処理だけなので、これを導入元の目印にする。ZIP を自分で展開して起動した人は「なし」（RecordNone）。
// 一度だけ行い（設定に dictionary_set_by_setup を書く）、利用者が後で選び直した辞書や「なし」は変えない。
// アップデートで同梱の辞書に語が増えたときは、起動のときに利用者の辞書へその語だけを足す（MergeNewKeys）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Data
{
    static class BundledDictionary
    {
        /// <summary>同梱する辞書の名前（リポジトリの dictionaries\ と ZIP の dictionaries\ にある）。</summary>
        public const string Name = "Beat Saber 日本語.json";

        /// <summary>導入処理が辞書を一度扱ったことを示す設定のキー。</summary>
        public const string SetupMarker = "dictionary_set_by_setup";

        /// <summary>この PC でまだ使っていないか。設定も翻訳キャッシュも無い（0.1.1 までは、設定を変えずに使うとキャッシュだけができた）。</summary>
        static bool IsNewInstall => !File.Exists(AppEnv.SettingsFile) && !File.Exists(AppEnv.CacheFile);

        /// <summary>exeFolder\dictionaries\Beat Saber 日本語.json を辞書フォルダへ写し（同じ名前があれば上書きしない）、
        /// 新規の導入（IsNewInstall）のときだけそれを選ぶ。
        /// 戻り値はログ用の結果（already-set、または copied／kept に選んだときは「, selected」）。
        /// 読めない設定・写せないファイルは例外（呼ぶ側がログに残し、自動起動の結果は変えない）。</summary>
        public static string SetupOnce(string exeFolder)
        {
            // 設定を読めないときは何もしない（Settings.Load は読めないと空を返し、Update が設定を置き換えてしまう）。
            var settings = Settings.LoadExisting();
            if (Equals(settings.Get(SetupMarker), true)) return "already-set";

            var source = Path.Combine(exeFolder, "dictionaries", Name);
            var target = Path.Combine(AppEnv.DictionaryDir, Name);
            var copied = false;
            if (!File.Exists(target))  // 利用者が同じ名前で作った・直した辞書は残す
            {
                if (!File.Exists(source)) throw new FileNotFoundException($"{source} is not in the package", source);
                Directory.CreateDirectory(AppEnv.DictionaryDir);
                File.Copy(source, target, overwrite: false);
                copied = true;
            }
            // 新規の導入でなければ、選んだ辞書や「なし」（記録が無いものも）を変えない。
            // 選択と記録は1回で書く（書いている途中で読めなくなっても、設定を置き換えない。Settings.UpdateExisting）。
            var changes = new JsonObject();
            var selected = IsNewInstall;
            if (selected) changes["dictionary"] = Name;
            changes[SetupMarker] = true;
            // 写した辞書の項目は取り込み済みとして覚える（後で利用者が消した項目を MergeNewKeys が戻さないように）
            if (copied) changes[KnownKeysSetting] = KeyList(Dictionary.Read(source).Replacements.Keys);
            Settings.UpdateExisting(changes);
            return (copied ? "copied" : "kept") + (selected ? ", selected" : "");
        }

        /// <summary>ふつうの起動のたびに呼ぶ。設定に dictionary が無ければ「なし」（null）と書く：自分で展開して使い始めた人が、
        /// 後で MyBeatSaberStats・MapMemo から導入しても「なし」のままにする。導入処理が選んだ辞書・利用者の選択は変えない。
        /// 読めない設定は IOException で、書き換えない（呼ぶ側がログに残す）。</summary>
        public static void RecordNone()
        {
            if (!Settings.LoadExisting().ContainsKey("dictionary")) Settings.UpdateExisting(new JsonObject { ["dictionary"] = null });
        }

        /// <summary>同梱の辞書から取り込み済みの語（キー）の一覧を覚える設定のキー。</summary>
        public const string KnownKeysSetting = "bundled_dictionary_keys";

        static List<object> KeyList(IEnumerable<string> keys) => keys.Cast<object>().ToList();

        /// <summary>同梱の辞書の訳で置き換えた語と、そのときの訳を覚える設定のキー（{"語": "訳"}）。</summary>
        public const string OverwrittenSetting = "bundled_dictionary_overwritten";

        /// <summary>同梱の辞書の隣に置く、利用者の辞書の既にある語を置き換える語の一覧（1行1語。「#」の行と空の行は読まない）。</summary>
        public const string OverwriteName = "Beat Saber 日本語.overwrite.txt";

        /// <summary>起動のたびに呼ぶ。exeFolder\dictionaries の同梱の辞書を、辞書フォルダの同じ名前の辞書（利用者の辞書）に取り込む。
        /// - 前に取り込んだ後で増えた語は、利用者の辞書に無いときだけ末尾に足す（ある語の訳は変えない）。取り込んだ語は設定に覚え、
        ///   利用者が後で消した語は戻さない（覚えが無いとき＝この仕組みより前に入れた人は、同梱の語のうち無いものをすべて足す）。
        /// - 隣の OverwriteName に書いた語は、利用者の辞書にあれば同梱の訳で置き換える。語と訳の組ごとに1回だけ
        ///   （設定に覚え、利用者が後で直した訳は戻さない。同梱の訳が変わったら、もう一度置き換える）。消した語は戻さない。
        ///   利用者が辞書の編集で「保護」にした語（ProtectedSetting）は置き換えない。
        /// 辞書フォルダにその辞書が無ければ何もしない（消した人に作り直さない）。
        /// 戻り値はログ用の結果。読めない辞書・設定は例外（呼ぶ側がログに残す）。</summary>
        public static string MergeNewKeys(string exeFolder)
        {
            var source = Path.Combine(exeFolder, "dictionaries", Name);
            if (!File.Exists(source)) return "no-bundle";
            var target = Path.Combine(AppEnv.DictionaryDir, Name);
            if (!File.Exists(target)) return "no-user-copy";
            var settings = Settings.LoadExisting();
            // 覚えの値の型が違う（手で直した・別の版）ときは、消した語を戻したり直した訳を置き換えたりしないよう、何もしない
            var remembered = StringList(settings, KnownKeysSetting);
            var known = new HashSet<string>(remembered ?? new List<string>(), StringComparer.Ordinal);
            var overwritten = StringMap(settings, OverwrittenSetting) ?? new JsonObject();
            // 利用者が「保護」にした語は置き換えず、覚えもしない
            var guarded = new HashSet<string>(StringList(settings, ProtectedSetting) ?? new List<string>(), StringComparer.Ordinal);
            var bundle = Dictionary.Read(source);
            var fresh = bundle.Replacements.Where(pair => !known.Contains(pair.Key)).ToList();
            var listed = OverwriteKeys(Path.Combine(exeFolder, "dictionaries", OverwriteName)).ToList();
            // 同梱の辞書に無い語（書き間違い）はログに出す
            var unknown = listed.Where(key => !bundle.Replacements.ContainsKey(key)).ToList();
            var note = unknown.Count > 0 ? ", not in the bundle: " + string.Join(", ", unknown) : "";
            var forced = listed
                .Where(key => bundle.Replacements.ContainsKey(key) && !guarded.Contains(key)
                              && !Equals(overwritten.Get(key), bundle.Replacements.Get(key)))
                .ToList();
            if (fresh.Count == 0 && forced.Count == 0) return "up-to-date" + note;

            var user = Dictionary.Read(target);
            if (user.SourceTerms) throw new DictionaryException($"{target} is a source_terms dictionary");
            var added = 0;
            foreach (var pair in fresh)
            {
                if (user.Replacements.ContainsKey(pair.Key)) continue;  // 利用者の訳を残す
                user.Replacements[pair.Key] = pair.Value;
                added++;
            }
            var replaced = 0;
            foreach (var key in forced)
            {
                var value = bundle.Replacements.Get(key);
                overwritten[key] = value;
                if (!user.Replacements.ContainsKey(key) || Equals(user.Replacements.Get(key), value)) continue;  // 消した語は戻さない
                user.Replacements[key] = value;
                replaced++;
            }
            if (added + replaced > 0)
            {
                var stage = Path.Combine(AppEnv.DictionaryDir, "tmp" + Guid.NewGuid().ToString("N").Substring(0, 8));
                try
                {
                    File.WriteAllBytes(stage, new UTF8Encoding(false).GetBytes(Dictionary.ToJson(user.Replacements) + "\n"));
                    File.Replace(stage, target, null);
                }
                finally { try { File.Delete(stage); } catch (Exception) { } }
            }
            foreach (var pair in bundle.Replacements) known.Add(pair.Key);
            // 覚えは同梱の辞書の順、前の版にだけあった語はその後ろ（消えた語も、また同梱されたときに戻さない）
            var order = bundle.Replacements.Keys.Concat(remembered ?? new List<string>()).Distinct(StringComparer.Ordinal);
            var changes = new JsonObject { [KnownKeysSetting] = KeyList(order) };
            if (forced.Count > 0) changes[OverwrittenSetting] = overwritten;
            Settings.UpdateExisting(changes);
            return $"added {added}, replaced {replaced}" + note;
        }

        /// <summary>設定の語の配列。無い（null）なら null、配列でない・文字列でない要素があれば IOException（設定を書き換えない）。</summary>
        static List<string> StringList(JsonObject settings, string key)
        {
            var value = settings.Get(key);
            if (value == null) return null;
            if (!(value is List<object> list) || list.Any(item => !(item is string)))
                throw new IOException($"{key} in {AppEnv.SettingsFile} is not a list of words");
            return list.Cast<string>().ToList();
        }

        /// <summary>設定の {"語": "訳"}。無い（null）なら null、形が違えば IOException（設定を書き換えない）。</summary>
        static JsonObject StringMap(JsonObject settings, string key)
        {
            var value = settings.Get(key);
            if (value == null) return null;
            if (!(value is JsonObject map) || map.Any(pair => !(pair.Value is string)))
                throw new IOException($"{key} in {AppEnv.SettingsFile} is not an object of words");
            return map;
        }

        /// <summary>利用者が辞書の編集で「保護」にした語（同梱の訳に置き換えない）を覚える設定のキー（語の配列）。</summary>
        public const string ProtectedSetting = "bundled_dictionary_protected";

        /// <summary>保護した語。設定が読めない・形が違うときは IOException（辞書の編集は保護を変えられなくする）。</summary>
        public static HashSet<string> LoadProtected() =>
            new HashSet<string>(StringList(Settings.LoadExisting(), ProtectedSetting) ?? new List<string>(), StringComparer.Ordinal);

        /// <summary>保護した語を書く。設定が読めないときは IOException で、設定を置き換えない（ほかの設定を消さない）。</summary>
        public static void SaveProtected(IEnumerable<string> keys) =>
            Settings.UpdateExisting(new JsonObject { [ProtectedSetting] = KeyList(keys.Distinct(StringComparer.Ordinal)) });

        /// <summary>辞書の名前が同梱の辞書か（Windows のファイル名と同じく大文字小文字を区別しない）。</summary>
        public static bool IsBundled(string name) => string.Equals(name, Name, StringComparison.OrdinalIgnoreCase);

        /// <summary>OverwriteName の語。ファイルが無ければ空（その版は置き換えない）。</summary>
        static IEnumerable<string> OverwriteKeys(string path)
        {
            if (!File.Exists(path)) return Enumerable.Empty<string>();
            return File.ReadAllLines(path, new UTF8Encoding(false))
                .Select(line => line.Trim().TrimStart('﻿'))
                .Where(line => line.Length > 0 && !line.StartsWith("#"))
                .Distinct(StringComparer.Ordinal);
        }
    }
}
