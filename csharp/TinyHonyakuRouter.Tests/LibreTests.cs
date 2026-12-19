using System;
using System.IO;
using System.Collections.Generic;
using TinyHonyakuRouter.Util;
using System.Linq;
using TinyHonyakuRouter.Core;
using TinyHonyakuRouter.Models;
using TinyHonyakuRouter.Translation;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        public static void LibreComparisonCacheControl()
        {
            Check.Equal("no-cache", LibreTranslation.CacheControl(false, "Bearer test"));
            Check.True(LibreTranslation.CacheControl(true, "Bearer test") == null, "normal");
            Check.True(LibreTranslation.CacheControl(false, null) == null, "external");
        }

        public static void LibreExternalOfferChecksServer()
        {
            var languages = new List<object> { new JsonObject() };
            using (var server = new MockServer((method, path, body, stream) => MockServer.Reply(stream, 200, languages)))
            {
                const string url = "TINYHONYAKUROUTER_LIBRETRANSLATE_URL";
                var original = Environment.GetEnvironmentVariable(url);
                var prepare = ModelDownload.PrepareLibre;
                try
                {
                    ModelDownload.PrepareLibre = (from, to, cancel) => "";
                    Environment.SetEnvironmentVariable(url, $"http://127.0.0.1:{server.Port}");
                    List<DownloadOffer> Offers() => ModelDownload.ExternalOffers("en", "ja", LibreTranslation.Engine);
                    Check.Equal(0, Offers().Count, "unrecognized server");
                    languages.Clear();
                    Check.Equal(0, Offers().Count, "no language information");
                    languages.Add(new JsonObject { ["code"] = "ja", ["targets"] = new List<object> { "en" } });
                    using (I18n.Use("en"))
                    {
                        Check.True(Offers().Single().Model.Contains("setup required"), "reverse only");
                        try
                        {
                            LibreRuntime.Acquire("en", "ja", null, new DownloadCancel());
                            throw new Exception("External model installation should be refused");
                        }
                        catch (DownloadError error)
                        {
                            Check.True(error.Message.Contains("External LibreTranslate") &&
                                error.Message.Contains("Choose another engine"), "in-game explanation");
                        }
                        languages.Add(new JsonObject { ["code"] = "en", ["targets"] = new List<object> { "ja" } });
                        Check.True(Offers().Single().Model.Contains("(ready)"), "requested direction");
                        LibreRuntime.Acquire("en", "ja", null, new DownloadCancel());
                    }
                }
                finally
                {
                    ModelDownload.PrepareLibre = prepare;
                    Environment.SetEnvironmentVariable(url, original);
                }
            }
        }

        public static void LibreOwnershipAndRetry()
        {
            var folder = Path.Combine(AppEnv.SettingsDir, "libretranslate");
            Check.True(!LibreRuntime.Installed && !Directory.Exists(folder), "no installation on probe");
            Directory.CreateDirectory(folder);
            var foreign = Path.Combine(folder, "foreign");
            File.WriteAllText(foreign, "keep");
            Check.Throws<IOException>(LibreRuntime.Install, "unmanaged directory");
            ModelStorage.RemoveLocalModelData();
            Check.Equal("keep", File.ReadAllText(foreign));
            Check.True(!LibreRuntime.Running, "no process");
        }

        public static void LibreDirectionAndRemoval()
        {
            var root = Path.Combine(AppEnv.SettingsDir, "libretranslate");
            Directory.CreateDirectory(Path.Combine(root, "rt"));
            File.WriteAllText(Path.Combine(root, ".owner"), "TinyHonyakuRouter-LibreTranslate-1");
            File.WriteAllText(Path.Combine(root, "rt", "python.exe"), "");
            File.WriteAllText(Path.Combine(root, "libre.py"), "");
            File.WriteAllText(Path.Combine(root, ".files"), ".owner\nrt\\python.exe\nlibre.py");
            var pair = LibreRuntime.Models.First();
            Check.Equal("en-ja", pair.Pair);
            Check.True(pair.Bytes > 0, "model size");
            Directory.CreateDirectory(pair.Folder);
            File.WriteAllText(Path.Combine(pair.Folder, ".router"), "model.bin");
            File.WriteAllText(Path.Combine(pair.Folder, "model.bin"), "");
            File.WriteAllText(Path.Combine(pair.Folder, "keep.txt"), "keep");
            var retired = Path.Combine(root, "models", "ru-en");
            Directory.CreateDirectory(retired);
            File.WriteAllText(Path.Combine(retired, ".router"), "model.bin");
            File.WriteAllText(Path.Combine(retired, "model.bin"), "");
            File.WriteAllText(Path.Combine(retired, "keep.txt"), "keep");
            Check.True(!LibreRuntime.Models.Any(m => m.Pair == "ru-en"), "retired model is no longer offered");
            Check.True(LibreRuntime.Managed && !LibreRuntime.Running, "stopped");
            Check.Equal("en-ja", string.Join("-", LibreTranslation.Pairs().Single()));
            LibreRuntime.Configure(LibreRuntime.AutoKey, false);
            Check.Equal(0, LibreTranslation.Pairs().Count);
            Check.Throws<InvalidOperationException>(() => LibreRuntime.Endpoint(), "manual start only");
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_LIBRETRANSLATE_URL", "http://example.org");
            Check.True(!LibreRuntime.Managed, "explicit URL priority");
            Check.Throws<InvalidOperationException>(() => LibreTranslation.Pairs(), "reject remote URL");
            var token = Guid.NewGuid().ToString("N");
            var stale = Path.Combine(root, token + ".ready");
            File.WriteAllText(stale, "12345");
            File.WriteAllText(Path.Combine(root, "server"), $"2147483647 1 {token}");
            ModelStorage.RemoveLocalModelData();
            Check.True(!File.Exists(stale), "stale control files removed");
            Check.True(!LibreRuntime.Installed && !pair.Present && !File.Exists(Path.Combine(pair.Folder, "model.bin")), "removed");
            Check.Equal("keep", File.ReadAllText(Path.Combine(pair.Folder, "keep.txt")));
            Check.True(!File.Exists(Path.Combine(retired, "model.bin")), "retired model removed");
            Check.Equal("keep", File.ReadAllText(Path.Combine(retired, "keep.txt")));
        }
    }
}
