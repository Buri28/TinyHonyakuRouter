// OPUS-MT の追加部品とモデルの取得元が無いとき（Windows 版の ZIP だけ。opus-mt は別配布）は、取得の候補に出さない。
using System;
using System.IO;
using System.Linq;
using TinyHonyakuRouter.Models;

namespace TinyHonyakuRouter.Tests
{
    public static partial class Tests
    {
        public static void OpusOffersNeedADownloadSource()
        {
            // 試験の exe の隣に opus-mt があると、取得元ありになる（試験の出力には置かない）
            var local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "opus-mt", ModelDownload.OpusArchiveName);
            Check.True(!File.Exists(local), "no opus-mt next to the test exe");
            Check.True(!ModelDownload.OpusSourceAvailable, "no source");
            Check.True(!ModelDownload.OffersFor("zh", "ja").Any(o => o.Engine == "ctranslate2"), "no zh-ja offer without a source");
            Check.True(!ModelDownload.OffersFor("ja", "en", "ctranslate2").Any(), "no ja-en offer without a source");
            var row = new StorageRow { Engine = "ctranslate2", Model = ModelDownload.OpusAddonId };
            Check.True(ModelDownload.StorageOffer(row) == null, "no add-on download in model management");
            row = new StorageRow { Engine = "ctranslate2", Model = "opus-mt-zh-ja" };
            Check.True(ModelDownload.StorageOffer(row) == null, "no model download in model management");

            var source = Path.Combine(EnvScope.Current.Root, "opus-source");
            Environment.SetEnvironmentVariable("TINYHONYAKUROUTER_OPUS_MT_SOURCE", source);
            Check.True(ModelDownload.OpusSourceAvailable, "source from the environment");
            Check.True(ModelDownload.OffersFor("zh", "ja").Any(o => o.Engine == "ctranslate2" && o.Source == source), "zh-ja offer");
            Check.True(ModelDownload.StorageOffer(row) != null, "model download in model management");
        }
    }
}
