using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Translation;
using TinyHonyakuRouter.Util;

namespace TinyHonyakuRouter.Models
{
    // ブラウザの起動やプロファイル作成を伴わない読み取り専用の一覧。
    sealed class BrowserModel
    {
        public string Browser, Model, StatusKey;
        public string[] Languages;
        public long Bytes;

        public static List<BrowserModel> Scan()
        {
            var rows = new List<BrowserModel>();
            foreach (var browser in BrowserTranslation.All)
            {
                var start = rows.Count;
                var profile = BrowserProcess.ProfileFolder(browser);
                var root = browser == BrowserTranslation.Chrome
                    ? Path.Combine(profile, "TranslateKit", "models")
                    : Path.Combine(profile, "EdgeTranslateKitLanguagePack");
                void Status(string key) => rows.Add(new BrowserModel { Browser = browser.Name, StatusKey = key });
                try
                {
                    var folder = new DirectoryInfo(root);
                    for (var dir = folder; dir != null; dir = dir.Parent)
                    {
                        if ((File.GetAttributes(dir.FullName) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException();
                        if (dir.FullName == Path.GetFullPath(profile)) break;
                    }
                    var packs = folder.GetDirectories();
                    foreach (var pack in packs.OrderBy(p => p.Name))
                    {
                        if (Linked(pack) || !Regex.IsMatch(pack.Name, @"^[a-zA-Z]{2,3}[-_][a-zA-Z]{2,3}([-_][a-zA-Z]{4})?$")) continue;
                        try
                        {
                            var row = ReadPackage(browser, pack);
                            if (row != null) rows.Add(row);
                        }
                        catch (IOException) { Status("browser.read_failed"); }
                        catch (UnauthorizedAccessException) { Status("browser.read_failed"); }
                    }
                    if (rows.Count == start) Status("browser.empty");
                }
                catch (FileNotFoundException) { Status("browser.missing"); }
                catch (DirectoryNotFoundException) { Status("browser.missing"); }
                catch (IOException) { Status("browser.read_failed"); }
                catch (UnauthorizedAccessException) { Status("browser.read_failed"); }
            }
            return rows;
        }

        static bool Linked(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) != 0;

        static IEnumerable<FileInfo> Files(DirectoryInfo folder)
        {
            foreach (var file in folder.GetFiles())
                if (!Linked(file)) yield return file;
            foreach (var child in folder.GetDirectories())
                if (!Linked(child) && !child.Name.Equals("Cache", StringComparison.OrdinalIgnoreCase))
                    foreach (var file in Files(child)) yield return file;
        }

        static BrowserModel ReadPackage(BrowserTranslation browser, DirectoryInfo pack)
        {
            // 更新中の一時フォルダー・旧版を除き、モデル本体がある最新の版を1回だけ数える。
            foreach (var version in pack.GetDirectories().Where(d => !Linked(d) && Version.TryParse(d.Name, out _))
                                         .OrderByDescending(d => new Version(d.Name)))
            {
                var files = Files(version).ToList();
                if (!files.Any(f => f.Name == "manifest.json" && f.DirectoryName == version.FullName)
                    || !files.Any(f => f.Length > 0 && (f.Extension == ".tflite" || f.Extension == ".onnx"))) continue;
                var model = pack.Name.Replace('_', '-');
                var codes = new List<string>();
                if (browser == BrowserTranslation.Edge)
                {
                    // supported_langs には未公開の言語も入る。両方向の released_langs だけを合わせる。
                    foreach (var config in files.Where(f => f.Name == "config.json" && f.Length <= 1024 * 1024))
                    {
                        try
                        {
                            var json = Json.Parse(File.ReadAllText(config.FullName)) as JsonObject;
                            if (json?.Get("released_langs") is List<object> pairs)
                                foreach (var pair in pairs.OfType<string>())
                                    codes.AddRange(pair.ToLowerInvariant().Split('-', '_').Select(LanguageCode));
                        }
                        catch (JsonException) { } // 片方向だけでも読み取れれば表示する
                    }
                }
                else
                {
                    // Chrome は言語ペアごとに順方向・逆方向の *_nmt を収録。
                    foreach (var dir in files.Where(f => f.Extension == ".tflite").Select(f => f.Directory.Name).Distinct())
                        if (dir.EndsWith("_nmt"))
                            AddChromePair(dir.Substring(0, dir.Length - 4).Replace('_', '-'));
                    if (codes.Count == 0) AddChromePair(model);

                    void AddChromePair(string pair)
                    {
                        if (pair.StartsWith("en-")) codes.Add(pair.Substring(3));
                        else if (pair.EndsWith("-en")) codes.Add(pair.Substring(0, pair.Length - 3));
                    }
                }
                return new BrowserModel
                {
                    Browser = browser.Name, Model = model, Bytes = files.Sum(f => f.Length),
                    Languages = codes.Where(c => c != "en" && c != "").Distinct()
                        .OrderBy(c => c == "ja" ? 0 : c == "ko" ? 1 : 2).ToArray()
                };
            }
            return null;
        }

        static string LanguageCode(string code)
        {
            switch (code)
            {
                case "enu": case "eng": return "en";
                case "jpn": return "ja";
                case "kor": return "ko";
                case "chs": return "zh-Hans";
                case "cht": return "zh-Hant";
                default:
                    if (code.Length == 3 && !I18n.Strings.ContainsKey("lang." + code))
                    {
                        var culture = CultureInfo.GetCultures(CultureTypes.NeutralCultures).FirstOrDefault(c =>
                            c.ThreeLetterWindowsLanguageName.Equals(code, StringComparison.OrdinalIgnoreCase) ||
                            c.ThreeLetterISOLanguageName.Equals(code, StringComparison.OrdinalIgnoreCase));
                        if (culture != null) return culture.TwoLetterISOLanguageName;
                    }
                    return code;
            }
        }
    }
}
