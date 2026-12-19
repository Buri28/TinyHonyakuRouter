# Third-Party Notices

TinyHonyakuRouter 本体は MIT ライセンス（`LICENSE`）です。Windows 用 ZIP に含まれる第三者のソフトウェアと対応ソースを以下に示します。ライセンス本文は ZIP 内の `licenses/` にあります。\
アプリ本体、辞書、`bergamot/host.html`・`host.js`・`browser-translation.html`・`browser-translation.js` は TinyHonyakuRouter のファイルです。

## Windows 版 ZIP に同梱するもの

| 名前 | 版 | ライセンスと対応するソース |
|---|---|---|
| Microsoft.Web.WebView2（`Microsoft.Web.WebView2.Core.dll`・`Microsoft.Web.WebView2.WinForms.dll`・`WebView2Loader.dll`） | 1.0.4370.26 | NuGet パッケージ付属の BSD 形式のライセンス（`licenses/WebView2-SDK-LICENSE.txt`）と第三者の通知（`licenses/WebView2-SDK-NOTICE.txt`）。[NuGet パッケージ 1.0.4370.26](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26) |
| @browsermt/bergamot-translator（`bergamot/` の worker 3 ファイルと `package.json`） | 0.4.9 | MPL-2.0（`licenses/Bergamot-MPL-2.0.txt`）と、WASM に含まれるライブラリの条件（下の表）。[npm パッケージ 0.4.9](https://www.npmjs.com/package/@browsermt/bergamot-translator/v/0.4.9)、[対応するソース](https://github.com/browsermt/bergamot-translator/tree/8cc5d0495479c9ec56eafafd6bcd7fb5b929ca98) |
| CLD2（言語の判定。`bergamot/cld2.js`・`bergamot/cld2.wasm`） | CLD2Owners/cld2 cffbd73（MTranServer 88010e9 の WebAssembly ビルド） | CLD2 本体は Apache-2.0（`licenses/CLD2-Apache-2.0.txt`）。包む部分と WASM に含まれるライブラリは下の表。[取得元（MTranServer 88010e9 の `src/lib/cld2`）](https://github.com/xxnuo/MTranServer/tree/88010e9aa79414f8f5b6afd1a3a5522716dca927/src/lib/cld2)、[CLD2 のソース](https://github.com/CLD2Owners/cld2/tree/cffbd73e131353ca23de449b3b1a5182028a85a1) |

WASM（`bergamot-translator-worker.wasm`）には次のライブラリが入っています（Bergamot が固定するコミットのもの。wasm 内のソースのパスと型名で確かめました）。ライセンス本文は `licenses/` の右の名前のファイルです。

| 名前 | ライセンス | `licenses/` のファイル |
|---|---|---|
| Marian（browsermt/marian-dev e88c1aa） | MIT | `Marian-MIT.txt` |
| yaml-cpp | MIT | `YAML-cpp-MIT.txt` |
| Pathie | BSD-2-Clause | `Pathie-LICENSE.txt` |
| spdlog | MIT | `spdlog-MIT.txt` |
| fmt（cppformat。spdlog の `details/format.h`） | BSD-2-Clause（ファイル冒頭のコメント） | `fmt-BSD-2-Clause.txt` |
| CLI11 | BSD-3-Clause | `CLI11-LICENSE.txt` |
| cnpy | MIT | `cnpy-MIT.txt` |
| phf | MIT | `phf-MIT.txt` |
| onnxjs（abhi-agg/onnxjs dfefde9。wasm 用の行列積） | MIT | `onnxjs-MIT.txt` |
| Eigen（onnxjs が含むもの） | MPL-2.0 | `Eigen-MPL-2.0.txt` |
| sse_mathfun（Marian の `3rd_party/sse_mathfun.h`） | zlib（ファイル冒頭のコメント。バイナリでの表示は求められないため本文は入れない） | なし |
| SentencePiece（browsermt/sentencepiece 3ffdc00） | Apache-2.0 | `SentencePiece-Apache-2.0.txt` |
| Abseil（SentencePiece が含むもの） | Apache-2.0 | `Abseil-Apache-2.0.txt` |
| Darts-clone（同） | BSD-3-Clause | `Darts-clone-LICENSE.txt` |
| esaxx（同） | MIT | `esaxx-MIT.txt` |
| Protocol Buffers lite（同） | BSD-3-Clause | `Protobuf-lite-LICENSE.txt` |
| intgemm（kpu/intgemm be30535） | MIT | `intgemm-MIT.txt` |
| ssplit-cpp（browsermt/ssplit-cpp 49fde6d） | Apache-2.0（LGPL-2.1 の `nonbreaking_prefixes` はライブラリに含まれず、同梱もしない） | `ssplit-LICENSE.txt` |
| PCRE2 10.39 | BSD-3-Clause（バイナリの再配布の例外の記載付き） | `PCRE2-LICENSE.txt` |
| Emscripten 3.1.8 の実行時コード | MIT または NCSA | `Emscripten-LICENSE.txt` |
| libc++（Emscripten 3.1.8。libc++abi も名前のほかは同じ条文） | Apache-2.0 WITH LLVM-exception（旧来の NCSA・MIT の条文も併記） | `libcxx-LICENSE.txt` |
| musl libc（Emscripten 3.1.8。`Emscripten-LICENSE.txt` が案内する `system/lib/libc/musl/COPYRIGHT`） | MIT | `musl-MIT.txt` |

CLD2 の WASM（`cld2.wasm`）と読み込み用の JS（`cld2.js`）には次のものが入っています。取得元のフォルダは Firefox の `toolkit/components/translations/cld2` を写したもので（`moz.yaml`・`LICENSE` が同じ）、Makefile で Emscripten を使って作ったものです。Emscripten の版は記録されていません（wasm 内のソースのパス `emscripten/system/lib/libcxxabi` と、`cld2.js` の生成コードで確かめました）。Emscripten の実行時コード・libc++abi・musl のライセンス本文は 3.1.8 と 4.0.0 で同じなので、上の表と同じファイルを示します。

| 名前 | ライセンス | `licenses/` のファイル |
|---|---|---|
| CLD2（CLD2Owners/cld2 cffbd73。`internal/`・`public/`） | Apache-2.0（各ファイル冒頭「Copyright 2013 Google Inc.」と、取得元フォルダの `LICENSE`「Unless otherwise specified, files in this directory are licensed under the Apache 2.0 license」） | `CLD2-Apache-2.0.txt` |
| 包む部分（Firefox の `cldapp.cc`・`post.js`・`cld.idl`・`Makefile`。`cld.cpp`・`cld.js` はこれから Emscripten が生成） | MPL-2.0（各ファイル冒頭） | `Bergamot-MPL-2.0.txt`（MPL-2.0 の本文） |
| Emscripten の実行時コード | MIT または NCSA | `Emscripten-LICENSE.txt` |
| libc++abi（Emscripten の `system/lib/libcxxabi`） | Apache-2.0 WITH LLVM-exception | `libcxx-LICENSE.txt`（libc++ と名前のほかは同じ条文） |
| musl libc（Emscripten の `system/lib/libc/musl`） | MIT | `musl-MIT.txt` |

CLD2 は `csharp/tools/fetch-cld2.ps1` が上記コミットから取得し、そこに記した sha256 で照合します。取得元の選び方は `DESIGN.md`「CLD2 による言語の判定」にあります。

Bergamot のソース取得時はサブモジュールを含めます（`git submodule update --init --recursive`）。WASM 用ビルド設定は上記コミットの `CMakeLists.txt` と `wasm/`、Emscripten の版は npm パッケージの `package.json` にあります。Windows 版 ZIP は npm パッケージから JS/WASM を取得します（`csharp/tools/fetch-bergamot.ps1` に記した sha512 で照合）。

次は OS のものを使い、Windows 版 ZIP には入れません：.NET Framework 4.8、Microsoft Edge WebView2 ランタイム、`winsqlite3.dll`（翻訳キャッシュ）。OPUS-MT の追加部品（CTranslate2・SentencePiece）とモデルも Windows 版 ZIP には入れず、別に配布します（下の「CTranslate2 と OPUS-MT」）。

以前の Windows 版 ZIP（Python 版を PyInstaller でまとめたもの。CPython・Qt・Node.js などを同梱）は作らなくなりました。

## 開発用ツール（配布物に含めない）

ソース版 ZIP と Python 版は 2026-12-09 に廃止しました。C# 版の HTTP の契約試験（`csharp/test.bat` が流す `tests/test_http_contract.py`）は pytest とその依存を、OPUS-MT のモデルを配布用に変換する道具（`csharp/tools/stage_opus_models.py`）は ctranslate2・sentencepiece・numpy・pyyaml を使います（`DESIGN.md`「OPUS-MT の配布ファイルの作り方」）。

| 名前 | 版 | ライセンス | 配布元 |
|---|---|---|---|
| pytest | 9.2.0 | MIT | https://pypi.org/project/pytest/ |
| pluggy | 1.7.0 | MIT | https://pypi.org/project/pluggy/ |
| iniconfig | 2.3.1 | MIT | https://pypi.org/project/iniconfig/ |
| packaging | 26.4 | Apache-2.0 OR BSD-2-Clause | https://pypi.org/project/packaging/ |
| colorama | 0.4.6 | BSD-3-Clause（同梱の LICENSE.txt の条文） | https://pypi.org/project/colorama/ |
| Pygments | 2.21.0 | BSD-2-Clause | https://pypi.org/project/Pygments/ |
| ctranslate2 | 4.9.2 | MIT | https://pypi.org/project/ctranslate2/ |
| sentencepiece | 0.2.3 | Apache-2.0 | https://pypi.org/project/sentencepiece/ |
| numpy | 2.5.5 | BSD-3-Clause AND 0BSD AND MIT AND Zlib AND CC0-1.0 | https://pypi.org/project/numpy/ |
| PyYAML | 6.0.4 | MIT | https://pypi.org/project/PyYAML/ |

ライセンスは .venv の dist-info/METADATA（License-Expression、無い場合は License または Classifier）と、ある場合は同梱の LICENSE で確かめました。pip 23.2.1 など venv 標準のものは記載していません。ほかに .NET SDK（`dotnet build`。WebView2 の NuGet パッケージを取得）、Bergamot とライセンス文の取得・展開に Windows 付属の `curl.exe`・`tar.exe`、OPUS-MT の追加部品のビルドに CMake・Ninja・LLVM-MinGW を使います。これらは配布物に入りません（LLVM-MinGW の実行時ライブラリは追加部品の DLL に静的にリンクするため、そのライセンスを追加部品 ZIP に入れます）。

## 外部で別途用意するもの（TinyHonyakuRouter は同梱・再配布しない）

| 名前 | 用途 | ライセンス |
|---|---|---|
| 内蔵翻訳のモデルファイル（Firefox の英日 intgemm 版。model.enja.intgemm.alphas.bin など） | 利用者が配置するか、GUI で承認すると Mozilla Remote Settings（https://firefox.settings.services.mozilla.com/v1/buckets/main/collections/translations-models-v2/records）から取得（既定 %USERPROFILE%\.config\mtran\models\en_ja） | MPL-2.0（mozilla/translations の README「The model files are distributed under the MPL 2.0 license」。2026-12-07 確認） |
| 内蔵翻訳の〇〇語→英語のモデル（Firefox のもの。`bergamot-es-en` など 57 言語。言語の一覧は `csharp/TinyHonyakuRouter/Resources/bergamot_models.json`） | 利用者が GUI で承認すると、上と同じ Mozilla Remote Settings から言語ごとに取得（既定 %USERPROFILE%\.config\tinyhonyakurouter\models\bergamot-<言語>-en） | MPL-2.0（同じ README。2026-12-10 確認。アーカイブ済みの mozilla/firefox-translations-models の `LICENSE` も MPL-2.0） |
| MTranServer（5.7.1 で動作確認） | 別途起動して接続 | 未確認 |
| Ollama・TranslateGemma（translategemma:4b） | 別途導入して接続 | 未確認 |
| Chrome・Microsoft Edge の内蔵翻訳 | 利用者のブラウザーを専用プロファイルで起動し、ブラウザーの Translator API を使用 | ブラウザー本体と翻訳モデルは各提供元から取得。[Chrome](https://developer.chrome.com/docs/ai/translator-api) · [Microsoft Edge](https://learn.microsoft.com/microsoft-edge/web-ai/translator-api) |

## 専用の LibreTranslate（任意で取得）

Windows x64 の専用環境は利用者の PC で組み立てます。配布 ZIP には含みません。

- [CPython 3.12.10 embeddable x64](https://www.python.org/downloads/release/python-31210/) は PSF License Version 2 ほか。付属の `rt/LICENSE.txt` を参照してください。
- LibreTranslate 1.11.0、MiniSBD 0.9.5、Argos Translate Files 1.4.4 は AGPL-3.0 です。ライセンスは取得対象の wheel に含まれる `LICENSE` で確認できます。MiniSBD の wheel に含まれる Stanford University のコードには、別途 `minisbd/modules/LICENSE.txt`（Apache-2.0）があります。[LibreTranslate 1.11.0](https://pypi.org/project/libretranslate/1.11.0/#files) · [MiniSBD 0.9.5](https://pypi.org/project/minisbd/0.9.5/#files) · [Argos Translate Files 1.4.4](https://pypi.org/project/argos-translate-files/1.4.4/#files)
- 翻訳処理には MIT ライセンスの Argos Translate LT 1.12.1 と CTranslate2 を使用します。[Argos Translate LT 1.12.1](https://pypi.org/project/argos-translate-lt/1.12.1/) · [CTranslate2](https://github.com/OpenNMT/CTranslate2)
- TinyHonyakuRouter の Python 起動スクリプトと取得一覧は、配布 ZIP と同じバージョンのソースの `csharp/TinyHonyakuRouter/Resources/libre.*` にあります。起動スクリプトは、取得した LibreTranslate を別プロセスで起動します。Windows アプリはループバック HTTP で接続します。[TinyHonyakuRouter のリリース](https://github.com/Buri28/TinyHonyakuRouter/releases)
- 依存ライブラリは PyPI から取得します。固定した配布物の URL、SHA-256、バイト数は専用フォルダーの `libre.lock`、個別のライセンスと通知は `packages` 内の各配布物を参照してください。
- 翻訳モデルは [Argos の公開一覧](https://github.com/argosopentech/argospm-index) にある argos-net.com の配布物を使用します。文分割モデルは必要に応じて MiniSBD の公式リリースから取得します。モデルごとの出典・条件は各モデルの README などを参照してください。
- `translate-ru_en-1_9.argosmodel` は専用環境の取得対象から除外しています。このモデルの README に記載されている学習データ QED は、提供元が研究目的に限定しています。[Argos の説明](https://community.libretranslate.com/t/model-licenses-for-argos-translate/2442) · [QCRI の利用条件](https://alt.qcri.org/resources/qedcorpus/)

## CTranslate2 と OPUS-MT

CPU 推論に OpenNMT/CTranslate2 と google/sentencepiece を使用する（C# 版の追加部品）。モデルは同梱せず、利用者の承認後に取得する。日本語→英語は University of Helsinki の OPUS-MT-models（ja-en opus-2019-12-18、CC-BY-4.0。ZIP に同梱の LICENSE で確認。Hugging Face の Helsinki-NLP/opus-mt-ja-en と同じモデル）、英語→日本語は同じく Tatoeba-MT-models（eng-jpn opus-2021-02-18、CC-BY-4.0）、中国語→日本語は同じく opusTCv20210807-sepvoc_transformer-big_2022-07-28（CC-BY-4.0）を、配布準備時に CTranslate2 形式に変換したもの。以前は日本語→英語に Hugging Face の craftwise/ct2-opus-mt-ja-en-int8 の変換済みファイルを使っていたが、そのリポジトリにライセンスの指定が無いため、2026-12-11 に原本からの変換に替えた。取得元の ZIP の SHA-256 は `csharp/tools/stage_opus_models.py`、変換後のファイル別の SHA-256 は `csharp/TinyHonyakuRouter/Resources/tables.json` に記載する。

追加部品 ZIP（`TinyHonyakuRouter-OPUS-MT-win-x64-v1.zip`。`csharp/tools/package_opus_addon.py` が作る）には `OpusMtNative.dll` と、TinyHonyakuRouter・CTranslate2・SentencePiece と静的にリンクしたライブラリ（cpu_features・nlohmann/json・ruy・cpuinfo・clog・spdlog・Darts-clone・libsais・Abseil・Protocol Buffers・utf8_range・half・LLVM-MinGW）のライセンスを `<名前>-LICENSE.txt` として収める。3 方向のモデルは int8 形式に変換する。追加部品 ZIP と 3 方向のモデルは GitHub のリリース（タグ `opus-mt-v1`）に別ファイルとして置き、利用者の承認後に取得する。配布元のモデルの出典と変更内容は `MODEL-NOTICES.md` に記載する。
