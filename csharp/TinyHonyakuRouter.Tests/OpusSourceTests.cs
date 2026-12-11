// OPUS-MT の追加部品とモデルの取得元。既定は GitHub のリリース。環境変数で別のフォルダーや URL に変えられる。
using System;
using System.IO;
using System.Linq;
using TinyHonyakuRouter.Models;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        public static void OpusOffersUseTheReleaseByDefault()
        {
            // 試験の exe の隣に opus-mt があると、そちらが取得元になる（試験の出力には置かない）
            var local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "opus-mt", ModelDownload.OpusArchiveName);
            Check.True(!File.Exists(local), "no opus-mt next to the test exe");
            Check.Equal("https://github.com/Buri28/TinyHonyakuRouter/releases/download/opus-mt-v1", ModelDownload.OpusSource, "release by default");
            Check.True(ModelDownload.OpusSourceAvailable, "source by default");
            Check.True(ModelDownload.OffersFor("zh", "ja").Any(o => o.Engine == "ctranslate2" && o.Source == ModelDownload.OpusReleaseUrl), "zh-ja offer from the release");
            var row = new StorageRow { Engine = "ctranslate2", Model = ModelDownload.OpusAddonId };
            Check.True(ModelDownload.StorageOffer(row) != null, "add-on download in model management");
            row = new StorageRow { Engine = "ctranslate2", Model = "opus-mt-zh-ja" };
            Check.True(ModelDownload.StorageOffer(row) != null, "model download in model management");

            // URL の取得元は添付ファイルの名前（フォルダーなし）、フォルダーの取得元はモデルごとのフォルダー
            Check.Equal("opus-mt-en-ja.model.bin", ModelDownload.OpusAssetName(ModelDownload.OpusReleaseUrl, "opus-mt-en-ja", "model.bin"), "flat name for a URL");
            Check.Equal("opus-mt-en-ja.model.bin", ModelDownload.OpusAssetName("http://127.0.0.1:1/x", "opus-mt-en-ja", "model.bin"), "flat name for any URL");
            Check.Equal("opus-mt-en-ja/model.bin", ModelDownload.OpusAssetName(@"C:\opus-mt", "opus-mt-en-ja", "model.bin"), "folder for a folder");
            Check.Equal("opus-mt-en-ja/model.bin", ModelDownload.OpusAssetName(@"\\server\share\opus-mt", "opus-mt-en-ja", "model.bin"), "folder for a UNC path");

            var source = Path.Combine(EnvScope.Current.Root, "opus-source");
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OPUS_MT_SOURCE", source);
            Check.Equal(source, ModelDownload.OpusSource, "source from the environment");
            Check.True(ModelDownload.OffersFor("zh", "ja").Any(o => o.Engine == "ctranslate2" && o.Source == source), "zh-ja offer");
        }
    }
}
