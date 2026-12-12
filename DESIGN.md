# Tiny Honyaku Router 設計メモ

TinyHonyakuRouter は、利用者が選んだ翻訳エンジンやモデルに依頼を振り分ける翻訳ハブ（ルーター）である。Windows 上のローカルサーバーとして動かし、MyBeatSaberStats や MapMemo などが共通 API で自動翻訳を依頼できる構成を想定する。

## 選択と同意の方針

- 利用者がエンジンを選び、そのエンジンがモデルの選択に対応していればモデルも選ぶ。
- モデルの取得前に、モデル名・取得元・見込み容量を示す。取得を開始するのは、利用者が明示的に承認した後に限る。
  - 実装：GUI の確認ダイアログ（エンジン・モデル名・取得元・見込み容量・保存先。既定と Esc は「キャンセル」）で「ダウンロード」を押した後だけ取得する。API（`POST /translate`）からの依頼では取得せず、これまでどおり 409 を返す（GUI が起動していれば、取得できるモデルがある翻訳方向では GUI で承認を求める）。MOD など自分の画面で承認を求めるアプリは、その画面で利用者が承認した後に `POST /download` で取得を頼む（下の「MOD からの依頼」）。詳しくは下の「モデルのダウンロード（GUI の承認の後だけ）」。
  - 取得に失敗しても別のエンジンへ自動で切り替えない（理由を表示するだけ）。
- 公式外部 API を採用する場合は、翻訳本文の送信先、必要な認証、無料枠の有無と課金条件を示し、利用者が明示的に有効化した場合に限って使う。

## 翻訳エンジンとモデルの候補

| 候補 | 利用方法と検討点 |
| --- | --- |
| Ollama と TranslateGemma | 導入済みの Ollama を通じて TranslateGemma で翻訳する。既存モデルは、それぞれに対応する実行環境を通じて再利用する。 |
| MTranServer | 別途起動されたサーバーに翻訳を依頼する。オンラインの MTranServer は、翻訳依頼を受けただけで不足モデルを自動取得することがある。単純な中継では取得前の承認を保証できないため、採用判断にはこの制約を含める。 |
| 軽量な内蔵翻訳 | 当初の候補だった CTranslate2＋OPUS-MT（英日・日英）と Firefox/Bergamot（英日）は、現在はそれぞれ専用のモデルを使って CPU 上で翻訳できる。 |
| 公式外部 API | Google Cloud Translation などを拡張候補とする。採用時は外部送信に関する上記の同意方針を適用する。 |

## 構成と導入順の案

待ち受けは既定でループバックに限定し、同じ PC のアプリから依頼を受ける案とする。ローカル翻訳に失敗した場合は呼び出し元へ失敗を返し、外部 API に自動で切り替えない案とする。

最初に共通 API と導入済みローカルエンジンへの接続を検討する。その後、内蔵翻訳と公式外部 API を段階的に評価する。初版で対応するエンジンとモデルの範囲は未確定である。

## 関連作業の状況

- **MyBeatSaberStats・MapMemo の TinyHonyakuRouter 連携（実装済み）**　上記「アプリからの使い方」。
- **#524（実装済み）**　MyBeatSaberStats と MapMemo には Ollama 連携とモデル取得前の確認がある。
- **#525（進行中）**　MTranServer のモデル取得前確認は別タスクで扱っている。

## 実装済みの初版

（初版は Python 3 と Node.js で動かしていた。2026-12-09 に C# 版の exe に置き換え、Python 版は消した。下の「C# 版への移行」。）内蔵翻訳は exe が WebView2 の中で Bergamot（WASM）を動かす。内蔵モデルは Firefox の英日 intgemm 版で、導入済みの展開済みファイルを直接読む。置き場所は次の順で決める（`builtin_dir`）。(1) 環境変数 `TINYHONYAKUROUTER_BERGAMOT_DIR` があればそのフォルダ。(2) MTranServer の `en_ja`（`TINYHONYAKUROUTER_MTRAN_MODEL_DIR`\en_ja。既定 `%USERPROFILE%\.config\mtran\models\en_ja`）か、自分のモデルフォルダ（ctranslate2 のモデルと同じ場所の `bergamot-en-ja`。既定 `%USERPROFILE%\.config\tinyhonyakurouter\models\bergamot-en-ja`）に4ファイルがそろっていれば、その場所（この順）。(3) そろっていなければ、MTranServer が入っていれば MTranServer の `en_ja`、無ければ自分のモデルフォルダ（#72）。ダウンロードもこの場所に置く。ただし自分のモデルフォルダに取得途中のファイル（一時ファイル `.<名前>.*.part` を含む）があれば、MTranServer を後から入れても自分のフォルダで続きを取得する（取り残さないため）。MTranServer が入っているかは、モデルフォルダの親に MTranServer 自身の `server` か `logs` フォルダがあるか、MTranServer が取得したモデル（`*\manifest.json`）があるかで判断する（`mtran_installed`）。モデルフォルダだけでは判断しない（旧版の TinyHonyakuRouter が内蔵モデル用に `.config\mtran\models\en_ja` を作っていたため）。「モデル管理」の「共有フォルダーのモデル」は MTranServer の `en_ja` にあるときだけ出す。4ファイルは次のとおり。

- model.enja.intgemm.alphas.bin
- lex.50.50.enja.s2t.bin
- srcvocab.enja.spm
- trgvocab.enja.spm

`TinyHonyakuRouter.exe` を起動する（トレイの「終了」で終わる）。待受は 127.0.0.1:8766。内蔵翻訳は WebView2 を開いたまま持ち、最後の依頼から 5 分使われなければ閉じてメモリを返す（「C# 版への移行」の「構成」）。同時実行は1件まで。Ollama を選ぶ場合は同じ PC の 11434 番で Ollama が動作し、translategemma:4b が導入済みであることが必要。

PowerShell から利用可能なエンジン、モデル、言語方向を確認し、英語を日本語に翻訳する例。

```powershell
$base = 'http://127.0.0.1:8766'
(Invoke-RestMethod "$base/engines").engines | ConvertTo-Json -Depth 6
$request = @{engine='builtin'; model='bergamot-en-ja'; source='en'; target='ja'; text='The sky is blue.'}
Invoke-RestMethod "$base/translate" -Method Post -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes(($request | ConvertTo-Json)))
```

Ollama では同じリクエストの engine を `ollama`、model を `translategemma:4b` にする。英日・日英に対応。成功時は `translation`、失敗時は `error` を返す。不正入力は 400、未導入は 409、未対応の選択は 422、実行失敗は 502、内蔵翻訳の処理中は 503。API の依頼ではモデル取得・外部翻訳・失敗時のエンジン切替は行わない（モデルの取得は GUI で利用者が承認したときだけ。下の「モデルのダウンロード（GUI の承認の後だけ）」）。

## アプリからの使い方（MyBeatSaberStats・MapMemo など）

アプリは `POST http://127.0.0.1:8766/translate` に `{"source":"auto","target":"ja","text":"..."}` を送るだけでよい。

- `source` は `en` / `ja` / `zh` / `auto`。`auto` は、まず英単語（ASCII の英字の連なり。`http://`・`https://` で始まる URL は空白か ASCII 以外の文字の手前まで数えない）の数がかな・漢字（中国語の漢字も含む）の字数の2倍より多ければ `en`（英語の文に日本語の名前などが少し混ざっただけのもの。MyBeatSaberStats の譜面の説明の「Original song by 楽音」を含む英文を `ja` と判定し、訳さずに返していた）。そうでなければ、かながあれば `ja`。かなが無く漢字があるときは、日本語の漢字（cp932 か JIS X 0213。`剝`・`鷗` も含む）に無い字（`运`・`题` などの簡体字）か、日本語でまず使わない繁体字（`這們說麼嗎沒呢妳`）が1字でもあれば `zh`、無ければ `ja`。どちらも無ければ `en`（ハングルは `ko`、タイ文字は `th`）。`en` と判定した文は、さらに CLD2 で言語を判定する（下の「CLD2 による言語の判定」）。漢字だけの日本語（`東方紅魔郷` など）は `ja` のまま。この字を含まない繁体字の中国語と、`么`・`开`・`关` のように JIS X 0213 にもある簡体字だけの文は `ja` と判定される。`auto` で中国語と判定しても、翻訳先が `en` なら中国語を判定する前と同じく `ja` として扱う（中国語は日本語にだけ訳す）。`source` に `zh` を指定して翻訳先が `en` なら 422。中国語→日本語のモデルが無いときの 409 は `No available engine` で始めない（MyBeatSaberStats がこの文字を見ると、中国語を訳せない Ollama の準備を勧めるため）。
- `engine` と `model` は省略できる（片方だけは 400）。省略すると、GUI のメイン画面で今選んでいるエンジンを使い（モデルは翻訳元の言語に合わせる：選んだモデルがその方向を扱えなければ、同じエンジンのその方向のモデル）、エンジンの一覧ができる前は前回選んだもの（settings.json の `default`。エンジン・モデルの欄を選び直したときに保存する）を使う。保存した選択が一覧にあれば画面もそれに戻す（起動時に止まっていたエンジンも、「エンジン一覧を更新」で戻る）。未選択か、そのエンジンにその方向の使えるモデルが無ければ、保存した選択 → builtin → mtran → ollama → ctranslate2 の順で、その翻訳方向に対応する利用可能なものを使う。これは既定の解決で、失敗時の別エンジンへの切替ではない。その翻訳方向をそもそも扱えないエンジン（中国語なら ctranslate2 以外）は、動いているかの確認もしない。使えるものが無ければ 409。
- `source` には Mozilla のモデルがある言語のコード（`es`・`fr`・`de`・`ru`・`ko`・`zh-Hans` など。大文字小文字は問わない）も書ける。一覧に無く、取得済みのモデルのフォルダも無いコードは 400（フォルダ名に使えない文字を含むものも 400）。
- 成功時は `translation` に加えて、実際に使った `engine`・`model`・`source` を返す。英語を経由したときの `engine`・`model` は英語→翻訳先の段のもので、`pivot`（`engine`・`model`・`source`・`target`）に〇〇語→英語の段を返す。
- `GET /health` は軽い死活確認（`{"ok":true,"service":"tinyhonyakurouter"}`）。`GET /engines` は `default`（エンジンを省いた依頼で最初に使う、GUI で選んでいるエンジンとモデル。未選択は null）も返す。
- 既定の保存先は `%USERPROFILE%\.config\tinyhonyakurouter\settings.json`（環境変数 `TINYHONYAKUROUTER_SETTINGS` で変更）。試験用に `TINYHONYAKUROUTER_PORT` で待受ポートを変えられる（クライアントは 8766 固定）。
- 翻訳先は英語と日本語のみ（それ以外は 400）。中国語は翻訳元だけで、使えるのは中国語→日本語（ctranslate2 の opus-mt-zh-ja。無ければ英語を経由する。下の「CLD2 による言語の判定」）。ほかの言語（スペイン語など、Mozilla のモデルがある 57 言語）は翻訳元だけで、内蔵翻訳の〇〇語→英語のモデルで訳す（日本語へは英語を経由する）。
- MyBeatSaberStats は設定の翻訳エンジン「TinyHonyakuRouter」、MapMemo は設定の Translation Engine「TinyHonyakuRouter」で使う。MyBeatSaberStats ではモデル取得の確認を TinyHonyakuRouter 側の画面で行う。MapMemo は MOD で Windows の画面を操作できないため、ゲームの中の画面で確認する（下の「モデルのダウンロード」の「MOD からの依頼」）。使えるモデルが無く 409 になる依頼は、取得できるモデルがある翻訳方向（英→日・日→英・中→日・〇〇語→英・〇〇語→日）なら、GUI が起動していれば TinyHonyakuRouter の確認ダイアログでダウンロードを聞き、答えを待ってから返す（下の「モデルのダウンロード（GUI の承認の後だけ）」の「API からの依頼」）。
- MyBeatSaberStats・MapMemo の導入処理（MyBeatSaberStats は `resources\tinyhonyakurouter_setup.py`。MapMemo は 2026-12-10 から C# の `MapMemo\Networking\TinyHonyakuRouterInstaller.cs` で、確認・進み具合・中止をゲームの中の画面で行い、Python を使わない）は、リリースの Windows 版の ZIP（`Windows-TinyHonyakuRouter-<版>.zip`。GitHub が公開する sha256 と照合する。ソース版の ZIP と OPUS-MT の追加部品の ZIP は選ばない）を、確認の後に `%LOCALAPPDATA%\TinyHonyakuRouter\app` に展開する（exe と `bergamot\host.html` などが無い ZIP は断る）。`app\TinyHonyakuRouter.exe` があれば入れ直さずに起動だけ行う。`app` があって exe が無いときは、中身に触れずに止める（消すか名前を変えてからやり直すよう伝える）。起動は `TinyHonyakuRouter.exe --startup`（トレイだけ。ウィンドウを出さない）。新しく導入したときは `TinyHonyakuRouter.exe --setup-startup` を呼び、exe が自動起動を登録して settings.json に `startup_registered_by_setup: true` を記録する。この記録があれば、再導入・更新でも自動起動に触れない（利用者が解除した状態を保つ）。スタートアップに TinyHonyakuRouter.lnk が既にあれば書き換えない。MapMemo の「Install／Start TinyHonyakuRouter」と MyBeatSaberStats の「導入／起動」の切り替えは、`app\TinyHonyakuRouter.exe` があれば導入済み（起動）とする。リリースには OPUS-MT の追加部品の ZIP を載せない（以前に配った導入処理は `TinyHonyakuRouter` で始まる最初の ZIP を選ぶため）。
- 同梱の辞書：Windows 版の ZIP は `dictionaries\Beat Saber 日本語.json` を持つ（正本はリポジトリ直下の `dictionaries\Beat Saber 日本語.json`。`build-release.ps1` が毎回これを写す）。`--setup-startup` を呼ぶのは MyBeatSaberStats・MapMemo の導入処理だけなので、これを導入元の目印にする（導入元の名前は受け取らない）。`--setup-startup` は、自動起動の処理の前に、これを辞書フォルダ（`%USERPROFILE%\.config\tinyhonyakurouter\dictionaries`）へ写し（同じ名前のファイルがあれば上書きしない）、新規の導入（settings.json も翻訳キャッシュも無い）のときだけ `"Beat Saber 日本語.json"` を選ぶ（設定がすでにある環境や、`null`＝「なし」・別の辞書は変えない。2026-12-12 から、Windows の表示言語では分けない）。扱ったら `dictionary_set_by_setup: true` を記録し、記録があれば再導入・更新では何もしない（利用者が後で「なし」にしたり辞書を消したりした状態を保つ）。同梱のファイルが無い・写せない・設定が読めないときは、選ばず記録もせず（その後の起動で「なし」になる。次の導入では写すだけで選ばない）、ログに `setup-dictionary:` で残す。写した後に設定へ書けなかったときは、写した辞書だけが残る。選択と記録は1回で書き、書く直前に設定が読めなくなっていれば書かない（`Settings.UpdateExisting`）。自動起動の結果（標準出力の `registered`・`kept`、終了コード 0／6／7）は変わらない。ZIP を手で展開しただけでは `--setup-startup` が呼ばれないので、辞書は入らず「なし」になる。ふつうの起動は、`dictionary` キーが無ければ `null`（「なし」）と記録する（`BundledDictionary.RecordNone`）ので、後で MyBeatSaberStats・MapMemo から導入しても「なし」のままになる。
- 同梱の辞書の更新（2026-12-11。`BundledDictionary.MergeNewKeys`。ふつうの起動のたびに、画面を出す前に行う。失敗はログに `merge-dictionary:` で残し、起動は続ける）：辞書フォルダに同じ名前の辞書があるときだけ、exe の隣の同梱の辞書を取り込む（無ければ作らない。消した人に作り直さない）。
  - 追加：取り込み済みの語（settings.json の `bundled_dictionary_keys`。`--setup-startup` で写したときにも書く）に無い同梱の語を、利用者の辞書に無いときだけ末尾に足す。ある語の訳は変えない。利用者が消した語・同梱から消えた語は、覚えに残るので戻さない。覚えが無い（この仕組みより前に入れた）ときは、同梱の語のうち無いものをすべて足す。
  - 上書き：同梱の辞書の隣の `Beat Saber 日本語.overwrite.txt`（1行1語。`#` の行と空の行は読まない。正本はリポジトリ直下の `dictionaries\`、`build-release.ps1` が ZIP に入れる）に書いた語は、利用者の辞書にあれば同梱の訳に置き換える。語と訳の組ごとに1回だけ（`bundled_dictionary_overwritten` に `{"語": "訳"}` で覚える。利用者が後で直した訳は戻さず、同梱の訳を変えたときにもう一度置き換える）。利用者が消した語は足さない。
  - 保護：辞書の編集で同梱の辞書（`Beat Saber 日本語.json`）を開いたときだけ「保護」の列を出す。チェックした語（`bundled_dictionary_protected`）は上書きしない。覚えもしないので、保護を外すと、その語と訳の組をまだ置き換えていなければ、その時の同梱の訳で置き換える。辞書ファイルの形は変えない。保護の印は辞書より先に書き、書けなければ辞書も保存しない。設定が読めないときは保護の列を変えられなくする（設定を置き換えない）。
  - 覚え（`bundled_dictionary_keys`・`bundled_dictionary_overwritten`・`bundled_dictionary_protected`）の値の形が違うときは、何も書き換えずにログに残す（消した語を戻したり、直した訳を置き換えたりしないように）。`overwrite.txt` に同梱の辞書に無い語があれば、ログに `not in the bundle:` で出す（`build-release.ps1` はビルドを止める）。
  - 書き戻しは辞書の編集と同じ書き方（`Dictionary.ToJson`。インデント 2・LF）で、一時ファイルから `File.Replace` で置き換える。
- 設定・辞書・翻訳キャッシュ・モデルは `%USERPROFILE%\.config` 側にあるので、導入処理は触れない。以前の導入処理が足していた Node.js と Bergamot（#73）は取得しない（Bergamot は Windows 版の ZIP に入っている）。

## CLD2 による言語の判定

英語・日本語・中国語以外の文（2026-12-10）。英語へは〇〇語→英語のモデル1つで、日本語へは〇〇語→英語→日本語と英語を経由して訳す（英語→日本語の段は、英語の文と同じ選び方のエンジン。辞書はこの段にだけ使う）。

- **判定**：上の「アプリからの使い方」の規則（かな→`ja`、漢字の字形→`zh`/`ja`、英単語の多い混在→`en`、URL は数えない）を先に使い、それで `en` になった文（ラテン文字・キリル文字など）だけを CLD2 に渡す（URL を除いた文）。CLD2 が確かな判定（`isReliable`）で、1位の言語が 50% 以上のときだけその言語にし、それ以外（短い文・判定できない文・`un`）は今までどおり `en`。CLD2 の `iw`→`he`、`no`→`nb`、`zh`→`zh-Hans`、`zh-Hant`、`sr-ME`→`sr` に読み替える。CLD2 が動かない（WebView2 ランタイムが無いなど）ときは `en`。判定は WebView2 の中で動かし（`host.js` の `detect`。内蔵翻訳と同じ WebView2 で、最後の依頼から 5 分で閉じる。そのため内蔵翻訳を使わない利用者でも、`auto` の英語の文が届くと WebView2 が起動する）、同じ文の結果を 64 件まで覚える。判定は WebView2 の起動とほかの訳の待ちを含めて 15 秒まで待ち（`BuiltinHost.DetectLimit`）、失敗・時間切れなら `en` として扱い、その後 60 秒は CLD2 を使わない（英語の依頼を毎回止めない）。
- **訳せない言語**：判定した言語に Mozilla のモデルが無ければ、取得を勧めずに 422「この言語（〇〇語・コード）は訳せません。訳せるモデルがありません」を返す（`translate.unsupported_language`）。
- **中国語**：日本語へは opus-mt-zh-ja を先に使い、無ければ英語を経由する（中国語→英語は `zh-Hans` か `zh-Hant`。入っているほう、どちらも無ければ CLD2 の判定で選ぶ。判定できなければ `zh-Hans`）。翻訳先が英語の中国語の文は、今までどおり日本語の文として扱う（中国語は日本語にだけ訳す）。
- **モデル**：Firefox が使う Remote Settings の `translations-models-v2` の〇〇語→英語の記録。言語の一覧は `csharp\tools\update-bergamot-models.ps1` が配布元の記録から作る `Resources\bergamot_models.json`（exe に埋め込む。2026-12-10 は 57 言語）。選び方は Firefox と同じ：Android だけの記録（`filter_expression` が `env.appinfo.OS == 'Android'`）は除き、リリース向け（空か `!= 'Android'`）の最も新しい版、無ければ Nightly だけの版（`nn` の 3.0a1 など）。種類ごとに `last_modified` の新しい記録を使い、model・lex・vocab（または srcvocab・trgvocab）がそろわない版は使わない。取得するときは配布元の記録を読み直して選び直し、選んだ一覧をモデルのフォルダの `bergamot-models.json` に保存する（次からはこちらを使う）。
- **保存先**：`%USERPROFILE%\.config\tinyhonyakurouter\models\bergamot-<言語>-en`（`TINYHONYAKUROUTER_OPUS_MT_DIR` があればその下）。取得は英日の内蔵モデルと同じ照合（`attachment.hash`・`decompressedHash`・大きさ）をし、最後に `manifest.json`（版・ファイル名・sha256）を書く。翻訳にはマニフェストのファイルがそろっているものだけを使う。WebView2 の中には最大 3 組のモデルを読み込み、古いものから外す。
- **取得の勧め**：409 になったとき、確認ダイアログ（メイン画面の「翻訳」・ホットキー・API からの依頼）と MOD の `downloads` に、〇〇語→英語と英語→日本語をまとめた候補（id は `bergamot-es-en+builtin` のように `+` でつなぐ。見込み容量は部品ごとと合計）を並べる。英語→日本語が使えれば〇〇語→英語だけ。「モデル管理」には言語ごとの行（`bergamot-es-en（スペイン語 → 英語）`）があり、ダウンロード・削除ができる。
- **CLD2 の取得元**：MTranServer（xxnuo/MTranServer）の `src/lib/cld2` をコミット 88010e9 で固定し、`csharp\tools\fetch-cld2.ps1` が sha256 で照合して取得する（cld2.wasm 1,121,167 バイト・cld2.js 19,589 バイト。Windows 版の ZIP で約 0.9 MB 増える）。Firefox の `toolkit/components/translations/cld2` と同じ CLD2（CLD2Owners/cld2 cffbd73）・同じ包む部分・同じ `LICENSE` で、Firefox のものは asm.js（cld-worker.js と 1.1 MB の .mem）なのに対し、MTranServer のものは WebAssembly で、取得元のファイルがリポジトリにあって固定のコミットで取り直せる（再現できる）ため選んだ。どちらも Emscripten の版は記録されていない。ライセンスは CLD2 が Apache-2.0、包む部分が MPL-2.0、Emscripten の実行時コード・libc++abi・musl（`THIRD_PARTY_NOTICES.md`）。
- **試験**：`LanguageTests.cs`（判定の規則と CLD2 の順・確かでない判定・実際の CLD2 で es/fr/de/ru/ko/vi/th/ar と ja/en/zh・英語経由・中国語の経由・409 と取得案・訳せない言語・配布元の記録の選び方・取得と照合）、契約試験の `test_other_languages`（`source` に `es`・`auto`、`downloads`）。

## 翻訳結果のキャッシュ

`POST /translate` で、成功した翻訳を保存し、同じ依頼にはエンジンを呼ばずに返す。builtin・mtran・ollama のすべてに効く。

- キーは (エンジン, モデル, 翻訳元, 翻訳先, 原文)。モデルが違えば別の結果として扱う。英語を経由した訳は、〇〇語→英語と英語→翻訳先の段を別々に保存する（応答の `cached` は両方がキャッシュからのときだけ `true`）。照合は入力の検証、`auto` の言語判定、同じ言語の分岐、既定エンジンの解決の後に行う。
- 保存するのは成功した翻訳だけ。エラー・空の結果・内蔵翻訳の処理中（503）は保存しない。
- 応答には `cached`（キャッシュから返したら `true`、エンジンを呼んだら `false`）を足す。既存のフィールドは変えない。
- 保存先は設定ファイルと同じフォルダの `translation_cache.sqlite3`。再起動後も残る。
- 設定は設定ファイルの `cache`（`{"enabled": true, "max_mb": 50}` が既定）。`default` と `cache` は互いを消さずに保存する。
- 容量は保存した文字列（キーと訳文）の UTF-8 のバイト数で数える。上限を超えたら、最後に使ってから最も長く経ったものから消す。ヒットすると最終使用時刻を更新する。上限を下げたときも、その場で超えた分を消す。
- GUI の「キャッシュ」欄で、使う／使わない、容量上限（MB）、使用量を表示し、「消去」で全件を消す。
- 使用量は進捗バーと「使用量: 12.3 MB / 50 MB（24.6%・120 件）」の形で示す。バーの分母は容量上限（MB）の設定値。上限を超えている間（上限を下げて消す前など）はバーを満杯で止め、割合は 100% を超えた値をそのまま出す。
- 使用量の集計は別スレッドで行い、画面を止めない。翻訳の保存（他のアプリからの API 依頼も含む）・消去・上限の変更で古いものを消したときに `TranslationCache.listeners` で通知し、0.2 秒まとめてから集計し直す。上限を変えたときは、直前の集計値で割合をその場で描き直す。
- MTranServer 側のキャッシュは前提にしていない（未確認）。

## Windows GUI とタスクトレイ

### アプリからの更新（2026-12-12。`Core\AppUpdate.cs`・`Gui\MainWindow.Update.cs`）

流れは JumpDrill の `Update.exe` と MyBeatSaberStats の更新に揃えた。別の更新用 exe は配らず、自分の exe の写しを使う。

- **確認**：起動のときと24時間ごと（失敗したら10分後）に、別のスレッドで GitHub のリリースの一覧を取る。失敗はログに残すだけで、画面には出さない。結果を知らせるのは「v<版> · 更新」を押したときだけ。
- **対象のリリース**：タグが `v1.2.3` の形（数値で比べる）で、下書き・プレリリースではなく、`Windows-TinyHonyakuRouter-<タグと同じ版>.zip` があるもの。`opus-mt-v1` などのモデル・追加部品のリリースは数えない。
- **取得**：`<アプリ>\.update\<id>\` に ZIP を取り、GitHub が公開する sha256 と大きさで照合して展開する。フォルダーの外へ出る名前の項目、必要なファイルの不足、exe の版の食い違いがあれば使わない。
- **差し替え**：辞書の編集などのモーダルのウィンドウが開いていれば、閉じるのを待つ。自分の exe の写しを `--apply-update` で起動してアプリを終える。写しは、アプリの終了を待ち、全部のファイルが書き換えられることを確かめ、元のファイルを `backup\` に写してから差し替える（exe は最後）。前の版の一覧（`TinyHonyakuRouter.package.json`）にあって新しい版に無いファイルは、内容が変わっていなければ消す。それ以外のファイルには触れない。その後、新しい版を `--updated`（画面をしまっていたら `--startup` も）で起動する。
- **失敗**：差し替えか新しい版の起動に失敗したら `backup\` から戻し（exe が最初）、元の版を起動して理由を出す。差し替えや戻す処理の途中で止まったときは、次の起動で元に戻す。`.update` は次に起動したアプリが消す。
- **自動で更新しないとき**：ハッシュが公開されていない、フォルダーに書き込めない、`TinyHonyakuRouter.package.json` が無い（開発用のビルドなど）。理由と手で入れ替える手順を出す。
- **試験用の環境変数**：`TINYHONYAKUROUTER_UPDATE_SOURCE`（リリースの一覧の URL。ループバックだけ。`0` で確認しない）、`TINYHONYAKUROUTER_THEME`（`light`・`dark`）。
- **リリースのとき**：`build-release.ps1` が作る ZIP を名前を変えずに、`v<版>` のリリースに載せる。版は `1.2.3` の3つの数にする。

### Windows 10（1809 以降）/ 11 x64 版の使い方

- **起動**　`Windows-TinyHonyakuRouter-<版>.zip` をフォルダーにすべて展開し、`TinyHonyakuRouter.exe` を開く。Python、Node.js、npm の事前導入や PATH 設定は不要。内蔵翻訳のモデルは、初回に既存のダウンロード確認から取得する。導入済みのモデルがあればそのまま使う。
- **自動起動の登録と解除**　ZIP を展開しただけでは未登録（MyBeatSaberStats・MapMemo から導入したときは、初回の導入時に登録される。「アプリからの使い方」）。トレイアイコンを右クリックして「ログイン時に自動起動」を選ぶと、現在の Windows ユーザーのスタートアップフォルダー（`shell:startup`）に `TinyHonyakuRouter.lnk` を登録する。次回ログイン時はトレイと翻訳 API が起動する。ウィンドウを表示するにはトレイの「画面を表示」を選ぶか、exe を通常どおり開く。「自動起動を解除」はこのショートカットを削除する。登録と解除に管理者権限は不要で、解除後も今のアプリは動き続ける。
- **フォルダーを移動した場合**　トレイから「終了」し、移動先の exe を開く。自動起動を使う場合は「ログイン時に自動起動」を選び直し、ショートカットのリンク先を更新する。
- **更新**　新しい版があると、メインウィンドウ右上のボタンがアクセント色の「v<新しい版> に更新」に変わり、トレイのメニューの先頭にも出る。押して確認すると、ダウンロード・差し替え・起動し直しまで行う（下の「アプリからの更新」）。v0.1.1 以前と、自動で更新できないときは手で入れ替える：新版の Windows 用 ZIP を別のフォルダーに展開し、旧版をトレイから終了して、新版の exe を開く。自動起動が必要なら新版から登録し直し、不要になった旧版フォルダーを削除する。
- **削除**　「自動起動を解除」してトレイから「終了」し、展開したフォルダーを削除する。展開先を先に削除した場合は、`shell:startup` 内の `TinyHonyakuRouter.lnk` を削除する。
- 設定、辞書、キャッシュは以前のソース版と同じ `%USERPROFILE%\.config\tinyhonyakurouter`、モデルは従来の各エンジンの保存先を使う。環境変数で指定済みの保存先も引き続き使う。展開先の移動・入れ替え・削除をしても、これらのデータは別フォルダーに残る。

### 画面の使い方と開発時の起動

開発中は `csharp.bat` で C# 版をビルドして起動する（.NET SDK とインターネット接続が要る。初回に `csharp\tools\fetch-bergamot.ps1` が Bergamot の worker を npm レジストリから取得して sha512 で照合し、`csharp\out\bergamot-0.4.9` に置く。`dist\opus-mt` があれば OPUS-MT の取得元に使う）。

「停止」「起動」で待受を切り替える。ポート使用中は起動失敗を表示し、使用中のプロセスは停止しない。停止前に始まった内蔵翻訳が終わるまでは、再び起動しても内蔵翻訳は 503 を返す。別の TinyHonyakuRouter を使用中なら、その所有者が停止した後で「起動」を押す。

エンジン・モデル・翻訳方向を選び、原文を入力して「翻訳」を押す。訳文と API エラーは下段に表示する。導入済みモデルの変更は「エンジン一覧を更新」で反映する。

メインウィンドウの上部は2行で、1行目に状態と接続先（「稼働中」「停止中」「起動失敗」と `(http://127.0.0.1)`。ポート番号は出さない）、2行目にホットキー（使えるキー・オフ・登録できないとき・使えないキー）を出す。

ウィンドウの × でトレイに格納する。API は同じ接続先で利用できる。通知領域の TinyHonyakuRouter アイコン（隠れている場合は ∧ の中）をダブルクリックするか、右クリックして「画面を表示」を選ぶ。「クリップボードを翻訳」は下の「ホットキー翻訳とクリップボード翻訳」。「終了」で画面と自身のサーバーを終了する。起動中に exe を通常起動すると既存のウィンドウを表示し、自動起動（`--startup`）が重なったときは表示状態を変えず、いずれも 2 つ目のプロセスは終了する（`SingleInstance.cs`、名前付きパイプ `TinyHonyakuRouter-<ポート>`）。

ウィンドウ・タスクバー・トレイのアイコン（紺〜青の丸角に白抜きの「A ⇄ あ」）は画像ファイルを持たず、起動時に `Gui\AppIcon.cs` で 16〜256px を描画している。

### 辞書の設定と切り替え

- メイン画面の辞書欄で「新規作成」を押し、辞書名と「置換前」「置換後」を入力して保存する。例えば Beat Saber 辞書に「地図」→「マップ」を登録できる。作成した辞書は自動で選択され、次の翻訳から適用される。
- 選択中の訳文置換辞書は「編集」で開く。セルをダブルクリックして変更し、「行を追加」「選択行を削除」で項目を増減する。「保存」で反映し、「キャンセル」で変更を破棄する。
- メイン画面の「辞書フォルダー」を開き、UTF-8 の `.json` を辞書ごとに置く。保存先は設定ファイルと同じフォルダ内の `dictionaries`（既定は `%USERPROFILE%\.config\tinyhonyakurouter\dictionaries`）。
- 訳文の表記を置換する場合は、従来どおり `{"青い": "空色だ"}` のように書く。試用できる2ファイルは `tests/fixtures/dictionaries` にある。
- 英日翻訳で原文の語句に訳語を指定する場合は、`{"source_terms": {"map": "マップ", "world map": "ワールドマップ"}}` のように書く。原文の単語境界で照合するので、`map` は `(map)` に一致し、`roadmap` や `maps` の一部には一致しない。
- 「辞書を更新」を押し、「辞書」の一覧からファイルを選ぶ。選択は即時に保存され、次の翻訳から有効になる。「なし」を選ぶと通常の翻訳に戻る。
- メイン画面・ショートカット・API のどの経路でも、キャッシュの有無にかかわらず選択中の辞書を適用する。原文指定では一致箇所を目印にして翻訳し、訳文内の目印に指定訳語を入れる。エンジンが目印を保持できなかった場合は翻訳エラーを表示する。同じ言語の自動判定で原文を返す場合は、そのまま返す。
- 大文字と小文字を区別して文字列を照合し、同じ位置で重なる場合は長い語を優先する。置換した文字列は再置換しない。選択中のファイルを読めない場合は訳文欄にエラーが出る。ファイルを直すか、別の辞書または「なし」を選ぶ。
- MyBeatSaberStats・MapMemo の導入処理で Windows 版を新しく入れたときは、「Beat Saber 日本語.json」（Beat Saber の用語を直す訳文置換辞書）が辞書フォルダに入り、選ばれる（一度だけ。ZIP を手で展開したときは「なし」。詳しくは「アプリからの使い方（MyBeatSaberStats・MapMemo など）」）。選択を「なし」や別の辞書にすれば、その後の更新でも変わらない。同じ名前の辞書を直していれば上書きしない。

## ホットキー翻訳とクリップボード翻訳

ほかのアプリの文字を、メイン画面を開かずに翻訳する。処理は `Gui\Quick`。

- **ホットキー（既定 Ctrl+Alt+T）**：ほかのアプリで文字を選んで押すと、SendInput で Ctrl+C を送り、クリップボードのシーケンス番号が変わるのを最大 0.5 秒待ってから文字を読む。ホットキーの修飾キーが押されたままだと Ctrl+C が別の操作になるので、最大 0.6 秒離されるのを待ち、まだ押されていれば Ctrl を押した後に離す（間にキーが入るので、Alt・Win だけを離したときのメニューは開かない）。クリップボードは元に戻さない（選んだ文字が残る）。0.5 秒で変わらなければ「文字が選ばれていません」を出す（前からある内容は使わない）。
- **トレイの「クリップボードを翻訳」**（「画面を表示」の下）：今のクリップボードの文字を同じ処理で訳す。文字が無ければ「クリップボードに文字がありません」。
- 翻訳は `Translator.Handle`（`POST /translate` と同じ処理を関数にしたもの）を直接呼ぶので、サーバーを停止している間でも動く。`source` は `auto`、`target` は日本語と判定した文なら `en`、それ以外（英語・中国語）なら `ja`（`auto_target`。サーバーの auto 判定 `detect_language` と同じ規則）。メイン画面で選んでいるエンジンを最初に使う（選んだモデルがその方向を扱えなければ、同じエンジンのその方向のモデル。ctranslate2 は英日・日英が別のモデル）。そのエンジンにその方向の使えるモデルが無いとき（サーバー停止中で一覧が空のときも）は、既定の解決（前回選んだもの → builtin → mtran → ollama → ctranslate2）に任せる。失敗しても別のエンジンへ切り替えない。翻訳キャッシュ・辞書も API と同じに効く。文字は API の上限と同じ 64 KB まで。
- 翻訳は別スレッドで行い、同時には1件ずつ（内蔵翻訳は1件までのため）。
- **訳文のウィンドウ**：枠の無い、常に手前の小さなウィンドウを、依頼した時のマウスカーソルのそば（右下。はみ出すときは反対側）に、画面の作業領域に収めて出す。幅は 480 px まで、高さは作業領域の半分まで（長文はスクロール）。翻訳中は「翻訳中…」、終わったら訳文（選択・コピー可）と小さく「エンジン / モデル · 原文の言語 → 翻訳先の言語」（キャッシュから返したときは「· キャッシュから」）、「コピー」「閉じる」。エラーは API の `error` をそのまま（英語のまま）出す。色はシステムのライト・ダークに従う。
- Esc・「閉じる」・ウィンドウの外のクリック（ウィンドウが非アクティブになる）で閉じる。Windows がウィンドウをアクティブにしなかった場合のために、出ている間は 50 ms ごとにマウスボタンと Esc を見て、新しく押されたマウスボタンがウィンドウの外なら、または Esc が新しく押されたら閉じる（カーソル位置が読めないとき＝別のデスクトップが表示中のときは見ない）。アクティブにならないときは、前面のウィンドウが同じデスクトップにある場合に限り AttachThreadInput で前面に出す。
- ウィンドウは1つだけ使い、出ている間に次の翻訳をしたら中身を置き換える。依頼ごとに世代番号を増やし（閉じたときも増やす）、古い世代の結果は捨てる。
- **設定**：「⚙ 設定」の「ホットキー翻訳」で、使う／使わないとキーを変える。保存先は設定ファイルの `hotkey`（`{"enabled": true, "key": "Ctrl+Alt+T"}` が既定。キーは QKeySequence の PortableText）。`update_settings` で保存するので、`default`・`cache`・`ui_language` などほかのキーは消えない。キーは Ctrl・Alt・Win のどれかと、英数字・F1〜F24・Space などの組み合わせだけ（Shift だけ・修飾キー無しは不可）。ダイアログを開いている間はホットキーを外し（今のキーを入力欄で押せるように）、閉じたら登録し直す。
- **登録**：起動時にメイン画面のウィンドウへ RegisterHotKey（MOD_NOREPEAT 付き）で登録し、WM_HOTKEY はメイン画面の `WndProc` で受ける（トレイに隠れていても動く）。登録に失敗したら（ほかのアプリが使用中など）、メイン画面の状態表示の2行目（赤字。Win32 のエラー番号付き。直し方はツールチップ）とトレイの通知で知らせ、起動は続ける。終了時・設定の変更時は UnregisterHotKey する。
- トレイの「終了」は、訳文のウィンドウを閉じてから、メニューの処理が終わった後で終了する（訳文のウィンドウが開いてアクティブなままメニューの中から終了すると、終了しないことがあった）。

## 画面の表示言語

GUI の文言（メイン画面・ボタン・ツールチップ・ダイアログ・エラーと状態の表示・トレイ・モデル管理・アップデート）は日本語と英語に対応する。文言はすべて `csharp\TinyHonyakuRouter\Resources\strings.json`（正本）にまとめ、`I18n.Tr("キー")` で引く。

- 右上の「⚙ 設定」の「表示言語」で「自動（OS に従う）」「日本語」「English」から選ぶ。既定は自動。
- 自動は Windows の表示言語（`GetUserDefaultUILanguage`）が `ja-*` なら日本語、それ以外は英語。
- 選んだ値は設定ファイルの `ui_language`（`auto` / `ja` / `en`）に保存し、次回の起動でも使う。OK を押すとその場で画面に反映する（再起動は不要）。
- 翻訳の言語（API の `source` / `target`）は変えない。API の応答（`error` など）は呼び出し元のアプリとの取り決めなので英語のまま返し、GUI の「訳文・エラー」にもそのまま表示する。
- 文言を足すときは `strings.json` に `ja` と `en` の両方を書く（C# の試験 `I18nStringsHaveBothLanguages` が、両方そろっているか・差し込む項目が同じか・`en` に日本語が残っていないかを検査する）。

## MTranServer エンジン

engine は `mtran`、model は `default`（英日・日英）。MTranServer 5.7.1 の `GET /health`、`POST /translate`（`{"from","to","text","html"}` → `{"result"}`）を確認済み。トークンは `Authorization: Bearer`。

設定は環境変数で、起動前に指定する（未指定なら既定値）。

- `TINYHONYAKUROUTER_MTRAN_URL`：既定 `http://127.0.0.1:8989`。ループバック（127.0.0.1 / localhost）の http のみ。
- `TINYHONYAKUROUTER_MTRAN_TOKEN`：MTranServer 側で `MT_API_TOKEN` を設定した場合のトークン。
- `TINYHONYAKUROUTER_MTRAN_MODEL_DIR`：MTranServer のモデルフォルダ。既定 `%USERPROFILE%\.config\mtran\models`。

MTranServer は翻訳依頼だけで不足モデルを取得する（`model` に `accurate` を送ると大きなモデルの取得も始まることを確認）。そのため TinyHonyakuRouter は、モデルフォルダに `en_ja` / `ja_en`（`manifest.json` と `model.onnx` があり、`*.download` が無い）が準備済みの方向だけを依頼し、`model` は送らない。未準備は 409 で、取得は行わない。サーバー停止・トークン拒否は 502 で理由を返し、`/engines` では `available: false` と理由を返す（他のエンジンは影響を受けない）。

GUI で利用者が承認したときだけ、TinyHonyakuRouter がその方向の短い翻訳の依頼（`model` は送らない）を送って MTranServer に取得させる（下の「モデルのダウンロード（GUI の承認の後だけ）」）。API の依頼では従来どおり取得しない。

前提：フォルダ名・ファイル構成（`manifest.json`、`model.onnx`、`*.download`）は手元の MTranServer 5.7.1 のフォルダを観察した結果で、公式文書の記載ではない。Docker などで保存先が違う場合は `TINYHONYAKUROUTER_MTRAN_MODEL_DIR` を合わせること（食い違うと、未取得でも依頼が飛び取得が始まる）。

未確認：ループバック以外の MTranServer、MT_API_TOKEN 設定時の実サーバーでの認証（模擬サーバーでのみ確認）、フォルダ名 `en_ja` 形式が他版でも同じか。

## モデルのダウンロード（GUI の承認の後だけ）

翻訳用のモデルが無いとき、GUI で利用者が承認した後に限って取得する（処理は `ModelDownload.cs`・`OpusDownload.cs`）。API（`POST /translate`）・MyBeatSaberStats・MapMemo からの依頼だけでは取得しない（GUI が起動していれば、次のとおり GUI で承認を求める）。

- **MOD からの依頼**（2026-12-10）：MapMemo などゲームの中で動くアプリは、Windows の確認ダイアログを押せない。依頼にヘッダー `X-TinyHonyakuRouter-Downloads`（値は文の言語 `en` / `ja`。無い・ほかの値は `en`）を付けると、`POST /translate` が 409 になっても確認ダイアログを出さず、応答に `downloads`（下の `OffersFor` と同じ並びの取得案。`id`・`engine`・`model`・`source`・`size`・`destination`。文はヘッダーの言語）を足して返す。アプリは自分の画面でこれらを示し、利用者が選んで承認した後だけ `POST /download`（`{"id": 取得案の id}`）を送る。取得は別スレッドで進み、すぐ 202 を返す（知らない id は 400、ほかの取得が進行中なら 409）。状態は `GET /download`（`state` は `idle`・`running`・`ok`・`failed`・`stopped`、`done`・`total`（分からなければ null）・`model`・`message`）、中止は `POST /download/cancel`。`GET /download?source=en&target=ja` はその方向の取得案（`downloads`）も返す（MapMemo の設定画面の確認ボタン）。`POST /download`・`/download/cancel` はヘッダーが無いと 403、`Origin` ヘッダーがある（ブラウザのページから送られた）ときも 403（独自ヘッダーはブラウザでは事前確認が要り、この待ち受けは OPTIONS に答えないので、ページからは送れない）。取得の処理と「同時に1件」は GUI と共有し（`ModelDownload.Run`）、成功したら GUI のエンジン一覧を更新する。トレイの「終了」で進行中の取得を中止する。処理は `ClientDownload.cs`、試験は `ClientDownloadTests.cs`。確認：試験用ポートの exe と一時フォルダで、ヘッダー付きの 409 が `downloads` を返し exe のウィンドウが出ないこと、承認後に配布元から内蔵モデルを取得（34.9 MB）して英日翻訳できることを確かめた（`verification\mod-download-20261210\e2e.py`）。
- **API からの依頼**：MyBeatSaberStats・MapMemo などから届いた依頼が、使えるモデルが無く 409 になるとき、その翻訳方向（`auto` は判定した言語）で取得できるモデル（`ModelDownload.OffersFor`。この PC だけで済む builtin・ctranslate2 を先に、別のアプリが要る MTranServer・Ollama を後に並べる。英→日は内蔵・ctranslate2・MTranServer・Ollama、日→英は内蔵が無いので ctranslate2・MTranServer・Ollama、中→日は英語を経由する内蔵の候補や opus-mt-zh-ja。MTranServer は入っていなければ（`mtran_installed` でも無く、動いてもいない）出さず、Ollama は動いておらず exe（`%LOCALAPPDATA%\Programs\Ollama\ollama.exe` か PATH）も無ければ出さない。エンジンを指定した依頼ならそのエンジンだけ。取得するモデルが内蔵翻訳用だけの候補を先頭に置き、最初から選んでおく。それ以外の候補の順にはメイン画面で選んでいるエンジンを反映する）が1件以上あれば、GUI が起動していれば確認ダイアログ（常に手前。メイン画面がトレイに隠れていても出る）でダウンロードを聞く。ダイアログの文は3行で、1行目に文の言語名を入れる（「{言語名}を検出しましたが、翻訳に使用できるモデルが見つかりません。」「以下のモデルをダウンロードしますか？」「ダウンロード後に翻訳を行います。」。`download.intro_api`。中国語も同じ形）。「理由:」の行は出さない（本文と重なるため）。`auto` で中国語と判定して翻訳先が `en` の文は、サーバーと同じく日本語の文として日→英のモデルを並べる（言語名を出さず、1行目は「翻訳に使用できるモデルが見つかりません。」。`download.intro_api_unknown`）。取得できるモデルが無いときは聞かない。直前（60 秒以内）にダウンロードが成功していれば、その間に 409 になった依頼とみてもう一度だけ翻訳し、そうでなければ（実行環境が無い・エンジンが止まっているなど）409 をそのまま返す（もう一度エンジンを確かめて待たせないため）。依頼はその答えを待ち、「ダウンロード」を押して取得が終わればその文を翻訳して 200 で返す。「キャンセル」なら 409 で「断られた」旨（`No available engine` で始めない）を、「中止」や失敗なら 409 で「止まったか失敗した」旨を返し、どちらも同じ候補（並んだモデルの組。英→日と日→英は別の組なので、それぞれ聞く）については 10 分間は聞かずに同じ答えを返す（MyBeatSaberStats は譜面の説明を開くたびに自動で翻訳を頼むため）。ただし MyBeatSaberStats の譜面説明の下の「再試行」を押した依頼はヘッダー `X-TinyHonyakuRouter-Ask-Download: 1` を付け、この間でも聞き直す（断った記録を消してダイアログを出す。同じ候補のダイアログが開いていれば、その答えを待つ。キャンセルすれば、また 10 分間は聞かない）。譜面の選択・一覧の更新・右クリックの翻訳には付けない。取得が終わると、待っていた依頼は順に翻訳する（ローカルの翻訳は同時に1件なので、503 の間は最大 120 秒まで待ってやり直す）。同時に届いた依頼は1つのダイアログの答えを共有する。答えと取得を待つのは 230 秒まで（MyBeatSaberStats は 250 秒で待つのをやめる）で、過ぎたら 409 で「終わってから再試行」と返す（ダイアログと取得は続く）。GUI 自身の依頼（メイン画面の「翻訳」）はヘッダー `X-TinyHonyakuRouter-GUI` を付け、従来どおり GUI 側で確認する。試験用の `TINYHONYAKUROUTER_API_DOWNLOAD_PROMPT=0` のときは聞かずに 409。
- **opus-mt-en-ja**：以前取得していた craftwise/ct2-opus-mt-en-ja-int8 は、SentencePiece の2ファイルが Helsinki-NLP/opus-mt-en-jap（聖書の文で学習）と同じ大きさで、「blue sky」が「する と , もろもろ の 天 が 下 っ て き て ,」になった（2026-12-08、利用者の画面と実際の出力で確認）。そのため配布元（object.pouta.csc.fi の Tatoeba-MT-models、eng-jpn opus-2021-02-18、289.1 MB の zip。Helsinki-NLP/opus-tatoeba-en-ja と同じモデル）のものを、opus-mt-zh-ja と同じ手順で変換する（Python 版は利用者の PC で変換していた。C# 版は配布準備のときに `csharp\tools\stage_opus_models.py` で変換し、変換済みのファイルを取得する）。語彙は両言語で共通の Marian YAML 1つなので、CTranslate2 の読み込み処理をそのまま使い、同じものを両側に渡す。変換後の5ファイルは 2回の変換で一致したので sha256 を固定した（変換後 85.8 MB）。同じ配布元の opus+bt-2021-04-10 も比べたが、「Wikipedia の閲覧日」のような文を足すことがあり採らなかった。この系統の英日モデルは訳の質に限りがある（Tatoeba の BLEU 15.7）。旧ファイルは sha256 が合わないので「未ダウンロード」になり、取り直すと上書きする。
- **opus-mt-ja-en**：以前は Hugging Face の craftwise/ct2-opus-mt-ja-en-int8 の変換済みファイルをそのまま取得していたが、そのリポジトリにはライセンスの指定が無く再配布の根拠が無いため、2026-12-11 に配布元（object.pouta.csc.fi の OPUS-MT-models、ja-en opus-2019-12-18、280.6 MB の zip。CC BY 4.0。Helsinki-NLP/opus-mt-ja-en と同じモデル）から opus-mt-en-ja と同じ手順で変換するように替えた。変換後の5ファイルは 2回の変換で一致した（変換後 83.3 MB）。5つの文で旧ファイルと訳が一致した。モデルが変わったので、旧ファイルで訳したキャッシュは使わない（キャッシュのキーの sha256 が変わる）。
- **訳の後処理（ctranslate2）**：config.json の `add_source_eos` が true のモデル（CTranslate2 4.x で変換した英日・日英・中日。3つとも）には `</s>` を足さない（二重に付けると「blue sky」が「青」になった）。日本語への訳は、かな・漢字・全角文字どうしの間の空白を取り除く（英数字の前後の空白は残す）。キャッシュのキーのモデル名には、固定した model.bin の sha256 の先頭と後処理の版（`Resources\tables.json` の `opus_output_version`）を付け、モデルや後処理を変えたら前の訳を返さない。
- **opus-mt-zh-ja**：Hugging Face の Helsinki-NLP/opus-mt-tc-big-zh-ja とその CTranslate2 変換は、中国語の文を日本語の語彙で読むため訳が「⁇」になる（2026-12-08、ooeoeo/opus-mt-tc-big-zh-ja-ct2-float16 で確認）。そのため配布元（object.pouta.csc.fi の Tatoeba-MT-models、776.4 MB の zip）から元の Marian 版を取得し、sha256 を照合してから、モデル（.npz）・語彙・SentencePiece を取り出して照合し、CTranslate2（int8）に変換する（`csharp\tools\stage_opus_models.py` の `convert_marian`。語彙は1行1語なので CTranslate2 の読み込み処理をその間だけ差し替える。以下の一時ファイル・中止・確認の記述は、利用者の PC で変換していた Python 版のもの）。変換結果は CTranslate2 4.9.2 では毎回同じ（2回の変換で一致）なので、6ファイルの sha256 も固定し、合わなければ置かない。変換後は 221.8 MB。作業中は保存先と同じ models フォルダに一時ファイル（`.opus-mt-zh-ja.*`）を作り、zip を取り出した後で消すので一時的に約 1.6 GB を使う。変換は途中で止められない（「中止」は変換が終わってから効く）。中断やアプリの終了で残った一時ファイルは、次の取得の前と GUI の起動時に消す。確認（2026-12-08）：配布元から取得・変換（74 秒）し、`pc游戏FORTUNE ARTERIAL (命运动脉）主题曲` → `PCゲーム『FORTUNE ARTERIAL』主題歌`。同じ固定版で作った PyInstaller の exe でも変換・翻訳できた。

- **勧める場所**：(1) メイン画面の「翻訳」と、ホットキー・クリップボードの翻訳で、409（`No available engine`、またはモデル未導入）が返ったとき。その翻訳方向で取得できるモデルを並べた確認ダイアログを出す（エンジンを指定した依頼ならそのエンジンだけ）。使えるエンジンが1つも無いときも「翻訳」は押せ、エンジンを省いた依頼（`source` は `auto`）を送って 409 を受ける。(2)「モデル管理」（モデルの保存場所）の「未ダウンロード」の行の「ダウンロード」ボタン（内蔵は、4ファイルの一部しか無いときも出す。足りないファイルだけを取得する）。行の並びは builtin・ctranslate2（追加部品と3モデル）・MTranServer の2方向・Ollama。MTranServer・Ollama が入っていない・動いていないときは、ボタンの代わりに「取得」欄へ「未インストール」「停止中」を出す（ツールチップに入れ方・起動してから「更新」を押す旨）。Ollama が動いていないときの「ディスク使用量」は「—」（容量が分からないだけで失敗ではないので「取得失敗」と出さない。Ollama が答えたのに一覧が読めないときだけ「取得失敗」）。内蔵のモデルは、自分のモデルフォルダ（`bergamot-en-ja`）にあるときだけ「削除対象」で、削除は4ファイルと取得途中の一時ファイルだけを消し、ほかのファイルが無ければフォルダも消す。MTranServer の `en_ja` と共有しているとき（消すと MTranServer の英日も使えなくなる）と、`TINYHONYAKUROUTER_BERGAMOT_DIR` で指定したフォルダのときは消さない。内蔵は Bergamot の実行環境（WebView2 ランタイムと exe の隣の `bergamot\`）が無いと翻訳に使えないので、409 からは勧めない。
- **確認ダイアログ**：エンジン・モデル名・取得元（URL）・見込み容量・保存先を出し、候補が複数なら1つ選ぶ。ボタンは「ダウンロード」「キャンセル」で、既定と Esc は「キャンセル」。「ダウンロード」を押すまで、どこにも何も送らない（Ollama・MTranServer が動いているかの確認も、押した後に行う）。
- **進み具合**：別スレッドで取得し、親を持たない別ウィンドウ（モーダルではない。始めたウィンドウを閉じても残り、「モデル管理」を開いていても「中止」を押せる。「モデル管理」はメイン画面に対してだけモーダル）に割合（全体の大きさが分かるとき）か受け取った量を出す。「中止」で止める。終わったら結果か失敗の理由を表示したまま「閉じる」に変わる。成功するとエンジン一覧を更新し、409 から始まった場合は同じ依頼をもう一度翻訳する（ホットキー・クリップボードは同じ文字を同じ位置で）。
- **同時に1件まで**：進行中は確認ダイアログ（開いたままのものも含む）の「ダウンロード」と「モデル管理」の「ダウンロード」ボタンを押せない（`ModelDownload.Run` も2件目を断る）。成功の後のエンジン一覧の更新は、メイン画面で依頼が動いていればその完了を待ってから行う。サーバーを止めたときと一覧の取得に失敗したときは、もう一度の翻訳を取りやめる。
- **終了**：トレイの「終了」で進行中の取得を中止し、最大 5 秒待って一時ファイルを消す。消せなかった内蔵の一時ファイルは、次の取得の始めに消す。
- **失敗**：理由を表示するだけで、別のエンジンへは切り替えない。

エンジンごとの取得：

| エンジン | 取得元 | 見込み容量 | 保存先 | 方法 |
| --- | --- | --- | --- | --- |
| Ollama（translategemma:4b） | https://ollama.com/library/translategemma:4b（Ollama が取得） | 約 3.3 GB（ollama.com の表示、2026-12-07 確認） | Ollama が管理するフォルダー | Ollama の `POST /api/pull`（`stream: true`）。各層の `completed / total` の合計で割合を出す。「中止」は接続を閉じる。Ollama が動いていなければ（`GET /api/version` が失敗）取得せず「Ollama を起動してから再試行してください」。 |
| MTranServer（en_ja・ja_en） | MTranServer が決める（5.7.1 の手元の `manifest.json` では Mozilla の `firefox-settings-attachments.cdn.mozilla.net`） | 不明 | `TINYHONYAKUROUTER_MTRAN_MODEL_DIR`\<方向> | 下記 |
| 内蔵（Bergamot 英日 intgemm） | Mozilla Remote Settings `https://firefox.settings.services.mozilla.com/v1/buckets/main/collections/translations-models-v2/records`（添付ファイルは `capabilities.attachments.base_url` = `https://firefox-settings-attachments.cdn.mozilla.net/`） | 展開後 49.6 MB（4ファイルの合計。圧縮で配られ、2026-12-07 の通信量は 34.9 MB） | 上の「実装済みの初版」の置き場所（MTranServer があればその `en_ja`、無ければ `%USERPROFILE%\.config\tinyhonyakurouter\models\bergamot-en-ja`） | 下記 |

- **MTranServer**：5.7.1 には HTTP でモデルを取得させる API が無い（公式の README・API.md と、起動中のサーバーの Swagger 文書 `/docs/` に載る経路を確認。取得は CLI の `--download` だけ）。README には Firefox のモデルは「使う方向を一度ずつ試す」と準備できるとある。そのため承認の後にだけ、`GET /health` で動いていることを確かめ、その方向の短い翻訳の依頼（`{"from","to","text","html"}`。`model` は送らない。`accurate` は大きなモデルの取得を始めるので絶対に送らない）を送って取得させる。進み具合はモデルフォルダの `*.download` の大きさの合計（全体の大きさは分からないので受け取った量だけ）。容量は公式の記載が無いため「不明」と出す。「中止」は待つのをやめて接続を閉じるだけで、MTranServer 側の取得が続くかは未確認（画面にもそう出す）。依頼が成功しても `manifest.json` と `model.onnx` がそろっていなければ失敗とする。
- **内蔵**：Firefox が使う Remote Settings の `translations-models-v2` から、英→日・名前が4ファイルのどれか・展開後の大きさ（`decompressedSize`）が `FILES` の値と同じ記録を選ぶ（複数あれば `last_modified` が新しいもの）。大きさが違う版しか無ければ、読めないので取得しない。添付ファイル（zstd）を保存先のフォルダに一時ファイル（`.<名前>.*.zst.part`。`*.download` は MTranServer の取得中の印なので使わない）で受け取り、記録の `attachment.size`・`attachment.hash`（sha256）と照合する。`Zstd.cs`（自前の zstd の展開。Python 版は Node.js の `zlib.zstdDecompressSync` を使っていた）で展開し、`decompressedSize`・`decompressedHash`（sha256）と照合してから置く。どれかが合わなければ置かない（一時ファイルは消す）。既存のファイルは上書きしない：同じ名前で大きさが合うファイルはそのまま使い、大きさが違うファイルがあれば取得をやめて理由を出す。置くときも、間に現れたファイルは置き換えない。取得元は https のみで、リダイレクト先も同じに確かめる（試験用の `TINYHONYAKUROUTER_BERGAMOT_SOURCE` だけは、ループバックの http を受け付ける）。
- 使用条件：内蔵モデルは MPL-2.0（mozilla/translations の README「The model files are distributed under the MPL 2.0 license」。モデルを置いていた旧リポジトリ mozilla/firefox-translations-models もライセンスは MPL-2.0 で、README に「Models are deployed to Remote Settings to be delivered to Firefox」とある。2026-12-07 確認）。TinyHonyakuRouter はモデルを同梱・再配布せず、利用者の PC で配布元から取得する。THIRD_PARTY_NOTICES.md にも記録。
- 確認（2026-12-07）：内蔵は、配布元から試験用のフォルダへ1回取得し（34.9 MB、4ファイルとも sha256 が手元の既存ファイルと一致）、その場所で英日翻訳できた。Ollama・MTranServer は本物のモデルを落とさず、模擬のサーバーで確かめた（今は C# の試験 `DownloadTests.cs`）。
- 試験用の設定：`TINYHONYAKUROUTER_OLLAMA_PORT`（Ollama の待受ポート。既定 11434。ループバックのみ）、`TINYHONYAKUROUTER_BERGAMOT_SOURCE`（Remote Settings の `/v1` の URL）。どちらも模擬のサーバーを使う試験のためのもの。
- 未確認：ループバック以外の MTranServer、MTranServer が取得の途中で接続を切られたときに取得を続けるか、内蔵モデルを MTranServer と同じ `en_ja` フォルダに置いたときに MTranServer の動作に影響があるか（MTranServer があるときの保存先は従来から同じフォルダ）。
- 確認（2026-12-08）：MTranServer のモデルフォルダが無い状態で、MyBeatSaberStats の導入処理で入れたソース版（同梱の Node.js を使い、PATH に Node.js は無い）が、自分のモデルフォルダへ内蔵モデルを取得し、英日翻訳できた。

## ビルドと配布

ソース版（Python 版）の ZIP とアプリ内アップデート（`updater.py`）は、Python 版と一緒に 2026-12-09 にやめた。配布するのは Windows 版の ZIP（C# 版の exe）だけ。C# 版には 2026-12-12 に、アプリからの更新を作り直した（上記「アプリからの更新」）。

- ビルドは .NET SDK（`dotnet`）とインターネット接続（Bergamot とライセンス文の取得）がある Windows x64 で、PowerShell から `.\build-release.ps1 -Version 0.2.0` を実行する。版の番号はリポジトリ直下の `version.json`（版の指定を省くとその版を使う）。`dist\Windows-TinyHonyakuRouter-0.2.0.zip` を作る。`-OutputDir <フォルダ>` で置き場所を変えられる（公開済みの ZIP を上書きせずに試すとき）。`build.bat` からも同じビルドを実行できる（`build.bat`、`build.bat 0.2.0`、`build.bat 0.2.0 -OutputDir <フォルダ>`）。ビルドはローカルで完結し、リリースのタグは `version.json` の版に `v` を付ける。同じソースから作り直すと、同じ sha256 の ZIP になる（2026-12-09 に2回作って確認）。
- Windows 版の ZIP は `csharp\TinyHonyakuRouter` を `dotnet build`（Release、`-p:Version=<版>`）で作り、次だけを入れる（ほかのファイルがあればビルドを止める）：`TinyHonyakuRouter.exe`・`TinyHonyakuRouter.exe.config`、WebView2 の DLL 3つ（`Microsoft.Web.WebView2.Core.dll`・`Microsoft.Web.WebView2.WinForms.dll`・`WebView2Loader.dll`。`Microsoft.Web.WebView2.Wpf.dll` と `runtimes\` は入れない）、`bergamot\`（Bergamot の worker 3つ・版を示す `package.json`・それを動かすページ `host.html`・`host.js`）、同梱の辞書、文書（`LICENSE`・`THIRD_PARTY_NOTICES.md`・`DESIGN.md`・`licenses\`）。Bergamot は `csharp\tools\fetch-bergamot.ps1` が npm レジストリから `@browsermt/bergamot-translator` 0.4.9 の tgz を取得し、そこに書いた sha512（以前の `package-lock.json` の `integrity` と同じ値）と照合してから取り出し、その worker を入れる（Node.js・npm・`node_modules` は使わない。開発用のビルドの `csharp.bat`・`csharp\test.bat` も同じ道具で `csharp\out\bergamot-0.4.9` に取り出したものを使う）。OPUS-MT の追加部品とモデルは入れない（別配布。「OPUS-MT の配布ファイルの作り方」）。大きさは「進み具合」の「配布」。
- 試験：`csharp\test.bat`（「C# 版への移行」の「進み具合」の「試験」）。

### フォルダの構成

- 直下：ビルド用の `build.bat`・`build-release.ps1`、開発時の起動用の `csharp.bat`、版を書いた `version.json`、文書（`README.md`・`DESIGN.md`・`LICENSE`・`THIRD_PARTY_NOTICES.md`）、同梱の辞書の正本（`dictionaries\`）。変更の記録（CHANGELOG）は初めて公開するときに作る。
- `csharp`：アプリ本体（`TinyHonyakuRouter`）、その試験（`TinyHonyakuRouter.Tests`・`test.bat`）、OPUS-MT の追加部品のネイティブ DLL（`native\opus`）、配布用の道具（`tools`）。
- `csharp\TinyHonyakuRouter` の中は、フォルダーと名前空間（`TinyHonyakuRouter.<フォルダー>`）をそろえて分ける（2026-12-11）。直下は起動の `Program.cs` だけ。
  - `Core`：環境変数と保存先（`AppEnv`）・ログ・設定・表示言語（`I18n`）・二重起動の防止・自動起動。
  - `Translation`：エンジンの一覧と呼び出し（`Engines`）・1件の翻訳（`Translator`）・言語の判定・MTranServer と Ollama への中継（`Relays.cs`）・内蔵翻訳（`BuiltinHost`・`BergamotModels`）・ctranslate2 の追加部品（`OpusRuntime`）。
  - `Models`：モデルの取得（`ModelDownload`・`OpusDownload`・MOD からの取得 `ClientDownload`）とモデル管理の一覧（`ModelStorage`）。
  - `Api`：翻訳 API の待ち受け（`HttpApi`）。
  - `Data`：辞書・同梱の辞書・翻訳キャッシュと、それが使う SQLite。
  - `Util`：JSON・Python 版と同じ結果にする関数（`Py`）・zstd の展開・ローカルへの HTTP（`LocalHttp`）。
  - `Gui`：メインウィンドウとアイコン。`Gui\Common` は色・並べ方・部品・ダイアログの土台、`Gui\Dialogs` はモデル管理・ダウンロード・設定・辞書の編集、`Gui\Quick` はホットキー翻訳・「クリップボードを翻訳」。
  - `Resources`（埋め込む表）と `web`（内蔵翻訳のページ）。
- `tests`：C# 版に HTTP 越しに流す契約の試験（`test_http_contract.py`）と、C# の試験も使う表（`fixtures`）。`dist`：ビルドの出力。`verification`：画面確認などの作業用（どちらも配布物に入らない）。

## CTranslate2＋OPUS-MT の内蔵翻訳

「モデル管理」で ctranslate2 の opus-mt-en-ja（英日）、opus-mt-ja-en（日英）または opus-mt-zh-ja（中日）の「ダウンロード」を押し（取得元が無いときは出ない。「C# 版への移行」の「ctranslate2」）、配布元・容量・保存先を確認して取得する。取得後はメイン画面でそのエンジンとモデルを選ぶ。CPU 上の CTranslate2 と SentencePiece（追加部品の `OpusMtNative.dll`）がローカルで処理し、MTranServer は不要。API でも同じ engine・model を指定できる。API は未準備のモデルを取得しない。

既定の保存先は `%USERPROFILE%\.config\tinyhonyakurouter\models\<モデル名>`。設定ファイルを移した場合はその親フォルダーの models に従う。`TINYHONYAKUROUTER_OPUS_MT_DIR` で models の場所を指定できる。手動配置する場合は確認画面に示す固定リビジョンから model.bin、config.json、shared_vocabulary.json、source.spm、target.spm をモデル別フォルダーに置く（大きさと sha256 は `Resources\tables.json` と同じでなければ使わない）。

## C# 版への移行

展開後の容量（Windows 版で約 260 MB。内訳は Node.js 87 MB、ctranslate2 系 97 MB、PySide6 44 MB、Python 27 MB）を減らすため、C#（.NET Framework 4.8 ＋ WinForms ＋ WebView2）で作り直す方針が決まった（#582 の質問 #74）。作り直しに進む前に、Node.js を使わずに builtin が動くかを試作で確かめた（`csharp/prototype`。2026-12-11 に消した。下の「試作の結果」）。2026-12-09 に移し終え、Python 版（`src`）・ソース版の ZIP・Python 版だけの試験を消した（消す前の状態は Git の最初のコミット 0df666b）。

### 決まったこと（2026-12-08、質問 #75・#76）

- C# 版の作り直しを始める。下の「進める順番」で進め、移し終えるまで Python 版を残す。常駐中のメモリ（約 875 MB）と、閉じた後の1文目の遅さ（約 0.6 秒）は承知のうえで進める。
- ctranslate2（OPUS-MT の英日・日英・中日）は、使う人だけが後からダウンロードする追加部品にする（下の「各エンジンの扱い」の案 B）。

### 試作の結果（2026-12-08）

試作のソースと測定結果（`csharp\prototype`）は 2026-12-11 に消した（Git の最初のコミット 0df666b にある）。

- **作り**：WinForms の exe が見えない WebView2（`CoreWebView2Controller.IsVisible = false`）を作り、仮想ホストに割り当てた Bergamot の `worker` フォルダ（npm の 0.4.9 をそのままコピー。3ファイルとも sha256 が `node_modules` と同じ）から `translator-worker.js` を本物の WebWorker として起動する。呼び方は当時の Node.js 版（`bergamot.cjs`）と同じ（`initialize({})` → `loadTranslationModel` → `translate`。ネイティブ intgemm は使わない）。モデル4ファイルはページで `fetch` して worker へ移譲（transfer）する。C# とページは `PostWebMessageAsJson` と `WebMessageReceived` でやり取りする。
- **モデル**：この PC の `%USERPROFILE%\.config\mtran\models\en_ja` は空で、`...\tinyhonyakurouter\models\bergamot-en-ja` も無かったため、`verification\download-20261207\real-bergamot\en_ja`（4ファイルの大きさが `FILES` と一致）を使った。
- **訳の一致**：9文（`The sky is blue.`、`Hello, world.`、2文を含む文、`\n` の改行を含む文、`\r\n` の改行を含む文などと、1文目の再訳）を訳した。同じ文字列をバイトのまま `node bergamot.cjs` に渡した訳（Node.js 24.15.0。Windows 版と同じ版）とは、C# 版の 3 回とも9文すべて一致した。今のアプリの経路（`run_engine("builtin", ...)`）とは、`\r\n` の文以外の8文が一致した（`\r\n` の文を除いた8文版でも、5＋3 回の実行で毎回一致）。例：`The sky is blue.` → `空は青い。`、`Line one.\nLine two.` → `1行。\n2行。`。
- **改行の差**：`run_engine` は stdin をテキストモードで書くので、Windows では `\n` が `\r\n` になって node に渡り、出力の `\r\n` は `\n` に戻る。このため `\n` の文は C# 版と同じ訳になる。`\r\n` の文（Windows のクリップボードなど）は `\r\r\n` として渡り、今のアプリは `1行。\n\n2行。` と空行を1つ増やして返す。C# 版は `1行。\r\n2行。` を返す。C# 版では、Bergamot に渡す前に `\r\n` と `\r` を `\n` にそろえ、訳文も `\n` で返すことにする（今の `\n` の文と同じ結果になり、空行が増える今の不具合は無くなる）。
- **時間**（見えないデスクトップで実行。WebView2 のデータフォルダが既にある状態の 10 回：`cs2`〜`cs5`・`cst1`〜`cst3`・`v2-1`〜`v2-3`）：
  - WebView2 の起動 280〜296 ms、Bergamot の初期化とモデルの読み込み 187〜232 ms、1文目の訳 175〜205 ms。exe の起動から1文目の訳が出るまで 771〜875 ms。
  - データフォルダを消した直後の1回目（`cs1`）：起動 311 ms、読み込み 249 ms、1文目 277 ms、exe の起動から 947 ms。
  - 2文目以降：12〜54 ms。文の長さだけでは決まらない（44 文字の fox の文が、83 文字の文より遅い回が多い）。
  - 動いている exe の中で WebView2 を閉じ（332〜351 ms。ブラウザのプロセスが終わるまで）、作り直して1文目を訳すまで 623〜649 ms（`v2-1`〜`v2-3`）。
  - 今の Node.js 版は依頼ごとに node を起動してモデルを読み直すので、毎回 388〜416 ms かかる。
- **メモリ**（9文を訳した後。`v2-1`〜`v2-3`）：
  - exe と WebView2 の6プロセスの今のワーキングセットの合計 874〜878 MB、プライベートの合計 886〜889 MB。プロセスごとのピークの単純な合計は 898〜903 MB。Chromium のプロセスどうしで共有するページを重ねて数えるので、実際より大きめの値である。
  - プロセスごとの今の値（ピーク）：Renderer（wasm が動く）568〜571 MB（588〜591 MB）、Browser 約 110 MB（113〜114 MB）、GPU 約 70 MB、Utility 約 42 MB と 24 MB、exe 約 60 MB。
  - WebView2 を閉じた後は exe だけになり、約 61 MB。
  - モデルを worker へコピーで渡した版（`cs1`〜`cs5`）は合計 922〜932 MB で、移譲（`cst1`〜`cst3` は 874〜880 MB）にして約 50 MB 減った。
  - 今の Node.js 版は、1回の依頼のピーク（maxRSS。Windows ではピークのワーキングセット）が 624〜626 MB。依頼が終われば解放する。同じ「ピーク」で比べると、Bergamot が動くプロセスは C# 版（Renderer 588〜591 MB）と Node.js 版でほぼ同じで、C# 版は WebView2 のほかのプロセスの分（約 250 MB）と exe の分が加わる。
- **容量**：配布に要るファイルは exe・`exe.config`・`Microsoft.Web.WebView2.Core.dll`・`Microsoft.Web.WebView2.WinForms.dll`・`WebView2Loader.dll`（x64）・Bergamot の3ファイル・ページの2ファイルで、合計 6,237,208 バイト（約 5.9 MB。今の試作のビルドで数えた）。うち wasm が 5.2 MB。ビルドが出す `Microsoft.Web.WebView2.Wpf.dll` と `runtimes\` は不要。WebView2 ランタイムは OS のもの（この PC は 158.0.4370.61）を使い、配布物に入れない。実行時に WebView2 のデータフォルダ（約 10 MB）ができる。
- **止まったとき**：host.html を開けない・WebView2 のプロセスが止まる・worker のエラーのときは、待っている依頼を全てエラーで終える。答えが無いときは、Python 版の `timeout=120` と同じく 120 秒で打ち切る。
- 見えないデスクトップで起動したため、ユーザーの画面には出ていない（前面のウィンドウの記録で、起動したプロセスが一度も前面に出ていないことを確認）。

### 構成

- **exe 1つ**：.NET Framework 4.8 の WinForms（x64）。Python・Node.js・PySide6 を使わない。配布物は exe と WebView2 の DLL 3つ、Bergamot の `worker`、`package.json`（Bergamot の版を示す）、文書。
- **トレイ**：`NotifyIcon`。メニューは今と同じ（画面を表示・クリップボードを翻訳・ログイン時に自動起動・終了）。× でトレイに格納する。アイコンは今と同じ絵柄（紺〜青の丸角に白抜きの「A ⇄ あ」）を起動時に描く。
- **ホットキー**：今と同じ `RegisterHotKey`（MOD_NOREPEAT 付き）をメインのウィンドウに登録し、`WndProc` で WM_HOTKEY を受ける。修飾キーが離されるのを待って `SendInput` で Ctrl+C を送り、クリップボードのシーケンス番号の変化を待つ処理（`quick_translate.py`）をそのまま移す。設定の `hotkey.key` は今 QKeySequence の PortableText なので、同じ文字列を読み書きできる変換を作る。
- **ポップアップ**：枠の無い常に手前の `Form`。カーソルのそば・作業領域に収める・幅 480 px・高さは作業領域の半分まで・Esc と外のクリックで閉じる・世代番号で古い結果を捨てる、を今と同じにする。
- **HTTP API**：今と同じ 127.0.0.1:8766（`TINYHONYAKUROUTER_PORT` で変更）。`GET /health`（`{"ok":true,"service":"tinyhonyakurouter"}`）、`GET /engines`、`POST /translate`、状態コード（400・409・422・502・503）と応答の項目（`translation`・`engine`・`model`・`source`・`cached`・`error`）を変えない。待ち受けは `TcpListener` を 127.0.0.1 に結び、必要な分だけの HTTP/1.1 を自分で読む案とする。`HttpListener` は http.sys の URL 予約や Host の照合に左右される（この PC では試していない）ため使わない。
- **builtin の常駐**：WebView2 は起動したまま持ち、2文目以降を 12〜54 ms で返す。その代わり常駐する間は上の合計で約 880 MB を使うので、最後の依頼から一定時間（例：5 分）使われなければ WebView2 を閉じて解放し（exe だけの約 61 MB に戻る）、次の依頼で作り直す。作り直した後の1文目は 623〜649 ms で、今の Node.js 版（388〜416 ms）より遅い。間を空けて1文ずつ訳す使い方では今より遅くなるので、閉じるまでの時間はこの差を見て決める。同時に訳すのは今と同じ1件までで、処理中は 503 を返す。GPU のプロセスを止める起動引数（`--disable-gpu`）で 70 MB ほど減らせる見込みだが、未確認。WebView2 のデータフォルダは `%LOCALAPPDATA%\TinyHonyakuRouter\WebView2` に置く。
- **WebView2 ランタイムが無い PC**：この PC（Windows 11）には入っていた。ほかの Windows 10／11 で入っているかは、この作業では確かめていない。無い場合は、builtin を「使えない」として理由を出し（今の「Bergamot runtime is not installed」と同じ 409）、ほかのエンジンは動かす。
- **設定**：`%USERPROFILE%\.config\tinyhonyakurouter\settings.json` をそのまま読み書きする。`update_settings` と同じく、知らないキーを消さずに1つのキーだけ書き換える。JSON は .NET Framework に入っている `JavaScriptSerializer` を使い、追加の DLL を入れない。環境変数（`TINYHONYAKUROUTER_*`）も同じにする。
- **キャッシュ**：同じ `translation_cache.sqlite3` を同じ表の形で使う。.NET Framework には SQLite が無いので、Windows 10 以降に入っている `%SystemRoot%\System32\winsqlite3.dll`（この PC で 1.2 MB）を P/Invoke で呼ぶ案と、`System.Data.SQLite` などを同梱する案がある。容量を増やさない前者を先に試す。
- **辞書**：`dictionaries\*.json`（訳文の置換と `source_terms`）を同じ形式・同じ照合（大文字小文字を区別、長い語を優先、再置換しない、目印で原文を守る）で扱う。
- **表示言語**：`i18n.py` の `STRINGS` を同じキーのまま C# に移し、`ui_language`（`auto`／`ja`／`en`）も同じに扱う。
- **そのほか**：二重起動の防止（`single_instance.py`）、ログイン時の自動起動（`windows_startup.py` の `shell:startup` のショートカット。リンク先を exe にする）、モデルのダウンロード（GUI の承認の後だけ。一時ファイルで受け取って照合し、照合済みのファイルは取り直さない、という今の動きも同じ）、モデル管理を移す。ソース版のアプリ内アップデート（`updater.py`）は exe 版には無いので移さず、今の exe 版と同じ「リリースページを開く」にする。

### 各エンジンの扱い

- **builtin**：試作のとおり WebView2 の worker で動かす。モデルの置き場所の決め方（`builtin_dir`。試作は主な3か所しか見ていないので、本番では `TINYHONYAKUROUTER_MTRAN_MODEL_DIR`・`OPUS_MT_DIR`・`SETTINGS` も含めて環境変数ごとの表をテストで照合する）、4ファイルの大きさの確認、取得の手順は今と同じ。Node.js と `bergamot.cjs` は要らなくなる。
- **MTranServer**：HTTP の中継なのでそのまま移す（127.0.0.1／localhost の URL だけを許す、トークン、`mtran_ready` のモデルのフォルダの確認、未準備なら取得させずに 409）。
- **Ollama**：同じく 127.0.0.1:11434 への HTTP をそのまま移す（`/api/tags`、translategemma:4b、取得は GUI の承認の後だけ）。
- **ctranslate2（OPUS-MT の英日・日英・中日）**：使う人だけが後からダウンロードする追加部品にする（決定。検討した案 A〜E のうち B）。builtin は英→日だけなので、日→英と中→日はこの追加部品か、MTranServer・Ollama が受け持つ。
  - **中身**：CTranslate2 4.9.2（CPU、Ruy）と SentencePiece 0.2.3 を Windows x64 の `OpusMtNative.dll` に静的リンクする。ZIP には DLL とライセンスを入れる。
  - **大きさ**：モデルを除き、Windows x64 に必要な実行ファイル・依存 DLL を含めて比較した。埋め込み Python 3.12.10 方式は ZIP 48,576,123 B、展開 137,897,681 B。ネイティブ方式は ZIP 1,890,622 B、展開 4,904,865 B。配布 ZIP の容量を優先し、ネイティブ方式を採用した。
  - **置き場所**：追加部品は `%USERPROFILE%\.config\tinyhonyakurouter\addons\opus-mt\1`、モデルは従来と同じ `models` に置く。
  - **モデルの表と照合は C# が持つ**：モデルの名前・方向・ファイルの大きさと sha256・`OUTPUT_VERSION` は `csharp\TinyHonyakuRouter\Resources\tables.json`（正本。もとは Python 版の `MODELS` から作った）。取得元の URL と元のファイルの sha256 は `csharp\tools\stage_opus_models.py`。モデル一覧・取得案・`/engines`・ファイルのサイズと SHA-256 の照合は C# が行う。翻訳キャッシュには `model.bin` の SHA-256 の先頭 12 文字と `OUTPUT_VERSION` を含める。
  - **取得**：「モデル管理」で取得元・容量・保存先を提示し、承認後に必要な部品とモデルを取得する。配布工程で英日と中日の Marian モデルを int8 に変換し、日英を含む全モデルを照合して ZIP とは別に並べる。C# は追加部品 ZIP とモデルの全ファイルを照合してから配置する。
  - **API の依頼と 409**：API の依頼では取得しない。追加部品が無いときは 409（エラーの文は「CTranslate2 add-on is not installed」の形で、追加部品が無いことを示す）。今と同じく、409 になった依頼は GUI が起動していれば取得を尋ね（`offers_for`）、その候補に追加部品も含める。承認されれば取得して訳し直す。追加部品が無い間も、opus-mt のモデルの一覧は「未導入」として出し、ダウンロードの操作もできるようにする（今は `RUNTIME_ERROR` のとき取得案を出さないので、ここは変える）。
  - **呼び方**：C# から DLL の C ABI を呼び、行ごとに SentencePiece で分割・復元する。256 トークンごとの推論、出力上限 512、EOS の付け方、日本語の空白除去は Python 版にそろえる。内蔵翻訳と同時実行枠を共有し、処理中は 503 を返す。
  - **動作の照合**：3 方向の固定モデルのファイルサイズと SHA-256 を照合し、同じ入力 2 文ずつで埋め込み Python 版と C# 版の出力が一致した。Windows 付属 DLL だけを参照することを PE のインポート表で確認した。
  - **更新と削除**：追加部品の版を保存先に含める。モデル管理で追加部品を削除した後も、導入済みのモデルは保持する。

#### OPUS-MT の配布ファイルの作り方

CTranslate2 の `v4.9.2` をサブモジュール込みで `ct2` に、SentencePiece の `v0.2.3` を `spm` に取得する。同じ場所に nlohmann/json `v3.11.2` の `LICENSE.MIT` を `nlohmann-json-LICENSE.MIT` として置く。LLVM-MinGW の Windows x64 UCRT 版の `bin` と Ninja を PATH に入れる。

```powershell
cmake -S csharp/native/opus -B <build> -G Ninja -DCMAKE_C_COMPILER=clang -DCMAKE_CXX_COMPILER=clang++ -DCMAKE_BUILD_TYPE=Release '-DCMAKE_POLICY_VERSION_MINIMUM=3.5' '-DCMAKE_CXX_FLAGS=-DO_NONBLOCK=0' '-DCT2_SOURCE_DIR=<sources>/ct2' '-DSPM_SOURCE_DIR=<sources>/spm'
cmake --build <build> --target OpusMtNative
py -3.12 csharp/tools/package_opus_addon.py --build <build> --sources <sources> --toolchain <llvm-mingw> --output dist/opus-mt
py -3.12 csharp/tools/stage_opus_models.py dist/opus-mt
dotnet build csharp/TinyHonyakuRouter -c Release
```

`dist/opus-mt` に追加部品 ZIP とモデル 3 ディレクトリを作る。`csharp.bat` で起動すると、このディレクトリからモデル管理で取得できる。手元のファイルから取得したいときは、同じディレクトリを exe の隣に置くか、`TINYHONYAKUROUTER_OPUS_MT_SOURCE` に絶対パスを指定する（何もしなければ下の GitHub のリリースから取得する）。既定の取得元は GitHub のリリース `https://github.com/Buri28/TinyHonyakuRouter/releases/download/opus-mt-v1`。リリースの添付ファイルはフォルダーを持てないので、URL の取得元ではモデルのファイルを `<モデル名>.<ファイル名>`（例：`opus-mt-en-ja.model.bin`）の名前で置く（フォルダーの取得元は `<モデル名>/<ファイル名>` のまま）。添付ファイルは `csharp/tools/stage_opus_release.py <dist\opus-mt> <出力>` が `dist/opus-mt` から作る。環境変数に別の URL を指定するときも同じ名前で置く。Marian 変換を行うビルド環境には Python 3.12 と ctranslate2 4.9.2・sentencepiece 0.2.3・numpy 2.5.5・pyyaml 6.0.4 を用意する。`stage_opus_models.py` はほかのファイルを読み込まずに動き、`--check` を付けると変換せずに置いてあるファイルの大きさと sha256 だけを照合する（2026-12-09：一時フォルダで3つとも取得・変換し、全ファイルの sha256 が `tables.json` と `dist\opus-mt` の既存のファイルと一致した）。

### MyBeatSaberStats・MapMemo の導入処理への影響

2026-12-09 に下のとおり変えた（順番の 7。動きは上の「アプリからの使い方」）。以前の `tinyhonyakurouter_setup.py`（MyBeatSaberStats は `resources\`、MapMemo は `MapMemo\Resources\` に埋め込みリソースとして同じものを持つ）は、ソース版の ZIP を `%LOCALAPPDATA%\TinyHonyakuRouter\app` に展開し、Node.js と Bergamot を足し、インストール済みの Python モジュール（`tinyhonyakurouter`・`windows_startup`）を読み込んで自動起動を登録し、`python tinyhonyakurouter.py` で起動していた。exe 版に変えて次が変わった。

- **取得する ZIP**：リリースの中から `Windows-TinyHonyakuRouter-<版>.zip` を選ぶ（`ASSET`）。ハッシュの確認は GitHub の sha256 のまま。手元の ZIP を選ぶときの `LOCAL_SHA256` は、`LOCAL_VERSION`（今は 0.1.0）の Windows 版の ZIP のもの（`build-release.ps1` が表示する sha256）に変えた。リリースする版の ZIP を作ったら、この2つを2つの導入処理で同じに書き換える。
- **Node.js と Bergamot の追加**（`runtime_missing`・`add_runtime`・`ensure_runtime`）：外した。Bergamot は ZIP に入る。
- **起動**：`TinyHonyakuRouter.exe --startup`（作業フォルダーは `app`）。待ち受けと `/health` は同じなので、起動の確認（`ready()`）はそのまま使う（15 秒まで待つ）。
- **自動起動の登録**（`enable_startup`）：exe に起動引数 `--setup-startup` を足し（`Program.SetupStartup`・`WindowsStartup.SetupOnce`）、導入処理はそれを呼ぶだけにした。画面を出さずに、`startup_registered_by_setup` があれば何もしない→ショートカットが無ければ登録→記録、の順で行い、結果（`registered`・`kept`）を標準出力に書く。settings.json があって読めない（ほかのプログラムが開いている・JSON が壊れている）ときは、登録も記録もしない（利用者が解除した自動起動を登録し直さないため）。終了コードは 0 成功、6 登録できなかった、7 登録したが記録できなかった（理由は UTF-8 で標準エラー出力。導入処理は警告を出して起動へ進む）。試験では `TINYHONYAKUROUTER_STARTUP_DIR`（C# 版だけの試験用）でショートカットの場所を変える。
- **導入済みの判定**：`app\TinyHonyakuRouter.exe` があるかどうかだけで決める（setup.py の `exe_installed()`、MyBeatSaberStats の `setup_label()`、MapMemo の `TinyHonyakuRouterInstaller.Installed`）。
- **ソース版からの入れ替え**：最初は、以前の導入処理で入れたソース版を `app-source` へ移して Windows 版に入れ替え、自動起動を `--moved-from` で exe に向け直す処理を持っていた。リリース前でソース版を使う利用者がいないため、同じ日に導入処理と exe の両方から外した。
- **Python が要るか**：MyBeatSaberStats の導入処理は Python のまま（MyBeatSaberStats は Python のアプリ）。MapMemo は 2026-12-10 に導入処理を C#（`TinyHonyakuRouterInstaller.cs`）へ移し、`tinyhonyakurouter_setup.py` を持たなくなった。Windows のダイアログや Python の画面を出さず、ゲームの中の確認ダイアログ（版・ZIP の名前・取得元・大きさ（SHA-256 を確かめる）・導入先・初回は自動起動を登録すること）で「Install」を押した後だけ取得する。ZIP の選び方・sha256 の照合・exe と `bergamot\host.html` の有無・`app` に exe が無ければ触れない・`--setup-startup`→`--startup` の順は setup.py と同じ。取得はいったん `.install-<GUID>` に展開してから `app` へ移し、中止・失敗では消す。手元の ZIP（`LOCAL_SHA256`）は使わず、GitHub のリリースだけを使う（リリースが無いときは HTTP 404 の旨を画面に出す）。試験用に `TINYHONYAKUROUTER_INSTALL_ROOT`（導入先）と `TINYHONYAKUROUTER_RELEASE_API`（ループバックの URL だけ受け付ける）で差し替えられる。
- **試験**：MyBeatSaberStats の `tests/test_tinyhonyakurouter_setup.py`（exe の ZIP の選び方・中身の確認・Node.js を取らないこと・`--setup-startup` の呼び方と失敗・断ったとき・exe の無い `app` に触れないこと）と、MapMemo の `tests/Translation`（2026-12-10 から C# の導入処理を、模擬のリリースで 404・ZIP の選び方・sha256 の違い・Windows 版でない ZIP・ZIP の外へ出る名前・正しい導入と進み具合・exe の無い `app`・中止の順に試す）を直した。C# の試験に `StartupTests.cs`（`--setup-startup` の登録・残す・記録の失敗）を足した。作った ZIP で、一時フォルダーの中で導入から翻訳までを通す確かめ方は「進み具合」の「配布」。

### 進み具合（2026-12-09）

下の「進める順番」の 1〜8 を終えた（6 は #591、7・8 は 2026-12-09）。8 で同じ依頼を両方に送って比べた後、Python 版（`src`）・ソース版の ZIP（`update_targets.json`・`-SourceOnly`）・`gui.bat`・`run.bat`・`pytest.ini`・`package.json`・`package-lock.json`・Python 版だけの試験を消した。

- **置き場所**：`csharp\TinyHonyakuRouter`（本体。.NET Framework 4.8 の WinForms・x64。追加の DLL は WebView2 の `Microsoft.Web.WebView2.Core.dll`・`Microsoft.Web.WebView2.WinForms.dll`・`WebView2Loader.dll` だけで、`Microsoft.Web.WebView2.Wpf.dll` と `runtimes\` はビルドの後に除く）、`csharp\TinyHonyakuRouter.Tests`（試験）、`csharp\tools`（Bergamot の worker の取得と、OPUS-MT の追加部品とモデルの配布ファイルを作る道具）、`csharp\test.bat`（ビルドと試験をまとめて流す）。出力は `csharp\out\`（`.gitignore` に追加）。
- **埋め込む表**：画面の文言（`strings.json`）、日本語の漢字の判定（`japanese_kanji.bin`。U+3400〜U+9FFF の1文字1ビット、3,456 バイト）、ctranslate2 のモデルの名前・方向・ファイルの sha256 と `OUTPUT_VERSION`（`tables.json`）は `csharp\TinyHonyakuRouter\Resources\` が正本で、exe に埋め込む。もとは Python 版から生成していた（`generate_tables.py`。Python 版と一緒に消した）。直すときはここを直接直す。Python 版を消すときに不要になった文言（ソース版のアップデート・Node.js の取得・利用者の PC での変換だけが使っていた 51 件）を消した。
- **作ったもの**
  - 土台：設定の読み書き（1つのキーだけを書き換え、知らないキーは値も順も残す。書き方は Python の `json.dumps` と同じで、同じ書き換えをした Python 版とバイトまで同じになることを試験で確かめた。ただし数は書かれた文字のまま書き戻すので、Python が書き直す形（`1E5`・`1.50`・`-0` など）の数があるときだけ、Python 版は `100000.0`・`1.5`・`0` に書き換え、C# 版は元のまま残す）、環境変数（`TINYHONYAKUROUTER_*`）、二重起動の防止、言語判定、辞書、表示言語（`ui_language`）。
  - JSON：DESIGN の案の `JavaScriptSerializer` ではなく、自前の小さな読み書き（`Json.cs`）にした。Python の `json` と同じ受け付け方（`NaN`、対になっていないサロゲートの `\u` を受け付け、制御文字・BOM・余分な文字は受け付けない）・同じ書き方（区切り `, ` と `: `、`ensure_ascii`）にでき、設定ファイルの知らない数値を書かれた文字のまま書き戻せるため。追加の DLL は無い。
  - 二重起動の防止：Python 版の GUI と同じ名前付きパイプ（`\\.\pipe\TinyHonyakuRouter-<ポート>`）に `show` を送る。同時の起動は名前付きミューテックスで1つずつにする（Python 版の `QLockFile` の代わり）。Python 版の GUI が動いていれば C# 版は知らせて終わり、逆も同じ（パイプは Qt の `QLocalSocket` が開けるよう読み書き両用・インスタンス数の制限なしにした。Python 版の `notify_existing`・`acquire` を C# 版に向ける試験で確かめた）。同時の起動の順番決めは、C# 版はミューテックス、Python 版は `QLockFile` で別々なので、両方をほぼ同時に起動したときに2つとも残る余地はある。`--startup` は `show` を送らない。試験と後片付けのために `--quit`（同じパイプに `quit` を送る）を足した。
  - HTTP API：`TcpListener`（127.0.0.1、`SO_EXCLUSIVEADDRUSE`）。応答は Python 版と同じく HTTP/1.0 で、1回答えたら閉じる。`Expect: 100-continue` には Python 版と同じく 100 を返さない。読まなかった本文が残ったまま閉じると Windows が接続をリセットして相手が応答を読めないことがあったので、送信を閉じてから残りを読み捨てて閉じる。応答の本文は Python 版とバイトまで同じ（例：`{"ok": true, "service": "tinyhonyakurouter"}`）。
  - builtin：試作と同じ作り。依頼のスレッドから画面のスレッドへ渡し、WebView2 は最後の依頼から 5 分で閉じる（`TINYHONYAKUROUTER_BUILTIN_IDLE_SECONDS` で変えられる。試験用）。モデルのフォルダが変わったら作り直す。訳せなかった・答えなかったときは WebView2 を閉じて次の依頼で作り直す。`\r\n` と `\r` は `\n` にそろえてから渡す。WebView2 ランタイムが無い・`bergamot\` のファイルが無いときは「Bergamot runtime is not installed」の 409。
  - キャッシュ：`winsqlite3.dll` を P/Invoke で呼ぶ。文字列は Python の `sqlite3` と同じく UTF-8 で長さを付けて渡すので、NUL を含むキー（辞書の原文指定のキー）もそのまま読み書きできる。最終使用時刻は Python の `time.time_ns()` と同じ尺度。
  - MTranServer・Ollama：Python 版と同じ依頼・同じエラーの文（プロキシは通さない）。
  - ctranslate2：一覧にはモデルを「CTranslate2 add-on is not installed」として出し、依頼は 409（未対応のモデル・方向は今と同じ 422）。Python 版がキャッシュに入れた ctranslate2 の訳は、Python 版と同じくキャッシュから返す。
  - 画面（順番の 5。2026-12-09）：Python 版の画面（`tinyhonyakurouter_gui.pyw`・`quick_translate.py`）を、構成・配置・文言・表示言語（日本語と英語）を同じにして移した。メインウィンドウ（`Gui\MainWindow.cs`）、トレイ（表示・クリップボードを翻訳・スタートアップの登録／解除・終了。× でトレイにしまう）、アイコン（紺から青の角丸の四角に白の「A ⇄ あ」。`Gui\AppIcon.cs`）、ホットキー（`RegisterHotKey`）と小さな訳文のウィンドウ（当時の `QuickTranslate.cs`。今は `Gui\Quick`）、モデル管理（フォルダを開くを含む）、ダウンロードの確認・進み具合（API の 409 のときの確認も）、設定、辞書の編集（当時の `Gui\Dialogs.cs`。今は `Gui\Dialogs` と `Gui\Common\DialogBase.cs`）。ホットキーとクリップボードの翻訳は、Python 版と同じくメインウィンドウで選んでいるエンジンを先に使う。
  - アップデート：Python 版の更新の画面（`updater.py`）は移さず、初めは手動更新の手順とリリースページだけを出していた。2026-12-12 にアプリから更新できるようにした（「アプリからの更新」）。
  - 内蔵モデルの取得：Remote Settings の添付ファイルは zstd で圧縮されている。Python 版は Node.js で展開していたが、C# 版は Node.js を持たないので、zstd の展開を自前で持つ（`Zstd.cs`。辞書なし。展開後は大きさと sha256 で照合する）。
  - ctranslate2：追加部品（順番の 6）が無い間も、モデル管理に追加部品と3つのモデルを「未ダウンロード」として出し、承認の後に追加部品とモデルを取得・照合する（「各エンジンの扱い」）。Python 版がキャッシュに入れた ctranslate2 の訳は、追加部品が無くてもキャッシュから返す（Python 版と同じ）。取得元は、環境変数 `TINYHONYAKUROUTER_OPUS_MT_SOURCE`、exe の隣の `opus-mt`（追加部品の ZIP があるとき）、既定の GitHub のリリース（タグ `opus-mt-v1`）の順に使う。
  - 待ち受けのポートを使えないとき：Python 版の GUI と同じく、画面に理由（ポートを使用中など）を出してアプリは動き続ける（ポートを使っているプロセスは止めない）。以前の「終了コード 2 で終わる」はやめた。ログは `%LOCALAPPDATA%\TinyHonyakuRouter\TinyHonyakuRouter.log`。
  - DPI：`app.manifest` でシステムの DPI に合わせる（Qt と同じ大きさになる）。.NET Framework の `Form.DeviceDpi` は 96 のままなので、大きさはデスクトップの DPI から計算する（`Ui.S`）。
  - 画面の確認（2026-12-09）：Python 版と C# 版の各画面を日本語・英語で見えないデスクトップに開いて撮り、並べて比べた（`verification\gui5`。Git の対象外）。見えるデスクトップで撮ったメインウィンドウと画素まで同じ（両版とも差 0）。残る違い：容量上限の数値欄（WinForms の上下ボタン）、ctranslate2 の追加部品の文と候補が無いこと（順番の 6）、Python 版はソースから動かしているので「更新を再確認」が出ること、Qt の確認ダイアログは折り返しの文の高さを多めに取って縦に広いこと。UI Automation では WinForms のボタンが Pane に見える（確認の道具はウィンドウのメッセージで押す）。
  - 試験用の環境変数（C# 版だけ）：`TINYHONYAKUROUTER_DATA_DIR`（WebView2 のデータとログの場所。既定 `%LOCALAPPDATA%\TinyHonyakuRouter`）、`TINYHONYAKUROUTER_BUILTIN_IDLE_SECONDS`、`TINYHONYAKUROUTER_API_DOWNLOAD_PROMPT=0`（API の 409 で画面に確認を出さない。`test_http_contract.py` が使う。出すと最大 230 秒待つため）。
- **配布**（順番の 7。2026-12-09）：`build-release.ps1` が Windows 版の ZIP を C# 版で作る（中身は上の「ビルドと配布」）。0.1.0 で作った ZIP は約 2.3 MB、展開後は約 6.7 MB（28 ファイル。どちらもこの文書を含むので、文書を直すと数バイト変わる）。うち文書（`LICENSE`・`THIRD_PARTY_NOTICES.md`・`DESIGN.md`・`licenses\`）を除く本体は 6,509,555 バイト（約 6.5 MB。目標の約 7 MB 以内）で、wasm が 5,174,294 バイト、exe が 295,936 バイト、WebView2 の DLL 3つが 937,504 バイト。以前の Python 版の Windows 版の ZIP（100,766,322 バイト）の約 2%。作った ZIP で、一時フォルダー（`LOCALAPPDATA`・`USERPROFILE`・スタートアップのフォルダー・待ち受けのポートを別にし、利用者の TinyHonyakuRouter・設定・スタートアップには触れない）の中で、MyBeatSaberStats の導入処理を使って導入→自動起動の登録→起動→`/health`→英日の翻訳（builtin）を通し、ソース版（`app\src`・自動起動・`.config` の設定・辞書・キャッシュ・OPUS-MT のモデル）から入れ替えたときに、`.config` の中身が変わらずに使われること（キャッシュの訳を返す・辞書を当てる・モデルを使える）と、自動起動が exe に向け直されることを確かめた（`verification\setup-e2e`。Git の対象外）。ソース版からの入れ替えは後に外した（上の「MyBeatSaberStats・MapMemo の導入処理への影響」）。
- **Python 版と違うところ**：`\r\n` の文の builtin の訳（Python 版は空行が1つ増える。上の「試作の結果」）。ctranslate2 の訳が一部の文で違う（下の「Python 版との比較」。追加部品の DLL は int8 の行列計算に Ruy を使い、Python の ctranslate2 4.9.2 の wheel は oneDNN を使うため。処理の手順は同じ。2026-12-09 の質問 #77 で、DLL を oneDNN で作り直さずにこのままにすると決まった）。エラーの文のうち、Python の例外の文をそのまま出しているもの（辞書の JSON が読めないときの理由など）は、近い文にしたが同じではない（ファイルが無いときの `[Errno 2] No such file or directory: '…'` は同じにした）。
- **Python 版との比較**（順番の 8。2026-12-09、Python 版を消す前）：同じ一時の設定・別のポートで両方を起動し、同じ依頼を送った。
  - builtin（`compare_builtin.py`。試作と同じ9文）：9文すべて一致（`\r\n` の文は Python 版に `\n` の文を送った訳と一致）。同時の3件はどちらも 200 が1件・503 が2件。閉じた後に WebView2 のプロセスが残らず、作り直した後も同じ訳。Python 版がキャッシュに入れた訳を C# 版がキャッシュから返した。
  - 全体（`verification\compare_all.py`。builtin・ctranslate2 の英日・日英・中日・`auto`・エラーの経路の 53 件）：50 件が状態・応答の本文まで一致し、`/engines` も一致。違った3件はどれも ctranslate2：`The sky is blue.`（英日。Python 版「空は青く」、C# 版「空は青」）、同じ英文 40 回の長文（英日）、同じ和文 40 回の長文（日英。指定と `auto` の2件）。C# を通さずに追加部品の DLL を直接呼んでも「空は青」になり、ログは int8 の計算が Ruy（Python の wheel は oneDNN）だった。モデル（利用者のフォルダのものを読むだけ）・`max_decoding_length`・256 トークンごとの分割・`</s>` の付け方は同じ。
  - HTTP の契約の試験 28 件（C# 版）が通った。
- **試験**（`csharp\test.bat`。契約の試験には pytest の入った Python 3 が要る。`.venv\Scripts\python.exe` が無ければ `py -3`）
  - 共有の表 `tests\fixtures\shared\*.json`（言語判定・辞書・環境変数・`builtin_dir` の置き場所 25 例（新旧の環境変数ごと）・表示言語・使用量の表示）を `csharp\TinyHonyakuRouter.Tests` で確かめる。以前は Python 版を子プロセスで呼んで照合していた6件（漢字の表・文言・JSON の読み書き・設定の書き換え・キャッシュの読み書き・表が古くないか）は、Python 版を消す前に Python 版が出した値を `python_reference.json` と `python_cache.sqlite3`（Python 版が作ったキャッシュ）に保存し、それと照合する形にした。表が古くないかの試験（`generate_tables --check`）は表を正本にしたので消し、文言の試験は Python 版との照合をやめて両方の言語がそろっているかだけを見る。C# 版が作ったキャッシュを Python 版が読む照合は、Python 版が無いのでやめ、Python 版が作ったファイルに C# 版が書き足して読めることで代えた。
  - `tests\test_http_contract.py`：別のポートで起動した C# 版の exe（`TINYHONYAKUROUTER_TEST_EXE`。無ければ理由を出して止まる）に、模擬の Ollama・MTranServer をつないで、応答の項目・状態コード・文・キャッシュ・中継・二重起動・使用中のポート・`--quit` を確かめる（25 件。Python 版の GUI が C# 版を見つける試験は、Python 版を消したので外した）。
  - 画面の試験（順番の 5）：`test_quick_translate.py`・`test_model_download.py`・`test_model_storage.py`・`test_single_instance.py`・`test_gui_icon.py` の検査を `csharp\TinyHonyakuRouter.Tests`（`GuiTests.cs`・`DownloadTests.cs`）に移した。常に前面のウィンドウやトレイのアイコンを出すので、試験の exe は自分を見えないデスクトップで起動し直して動く（`--run <コマンド>` で、ほかのコマンドも見えないデスクトップで動かせる。`test.bat` は契約の試験をこれで動かす）。2026-12-09（Python 版を消した後）：C# の試験 114 件と契約の試験 25 件がすべて通った。ソース版からの入れ替えの試験を外した後は C# の試験 113 件と契約の試験 25 件がすべて通った。
- **まだ確かめていないこと**：WebView2 ランタイムが無い PC での動き（この PC には入っている）。

### 進める順番とテストの移し方

1. C# の土台：設定の読み書き（知らないキーを残す）、環境変数、二重起動の防止、言語判定（`detect_language`）、辞書。今の Python のテストのうち、入力と出力だけを見るもの（`test_chinese.py` の言語判定、辞書、`test_i18n.py` のキーのそろい）を、同じ入出力の表を使う C# のテスト（MSTest か、MapMemo の `tests` と同じ小さなコンソールの試験）に移す。
2. HTTP API と builtin：`TcpListener` の待ち受けと WebView2 の builtin。`test_api.py` の応答の形と状態コードの検査は、HTTP 越しに調べるものなので、`TINYHONYAKUROUTER_PORT` を変えた C# 版の exe に向けて同じ検査を流せるようにする（Python のテストを残して、C# 版にも当てる）。builtin の訳は試作と同じく Node.js 版との突き合わせを入れる。
3. キャッシュ：`winsqlite3.dll` で同じファイルを読み書きする。`test_cache.py`・`test_cache_usage.py` の容量・削除の順・使用量の検査を移す。Python 版が作ったキャッシュをそのまま読めることも確かめる。
4. MTranServer と Ollama：模擬のサーバーを使う今のテストを、C# の exe に向けて流す。
5. GUI・トレイ・ホットキー・ポップアップ・モデル管理・ダウンロード：`test_quick_translate.py`・`test_model_download.py`・`test_model_storage.py`・`test_single_instance.py`・`test_gui_icon.py` の検査を移し、見えないデスクトップでの画面確認を足す。
6. ctranslate2 の追加部品：ZIP と展開後の容量を比較し、採用したネイティブ DLL をモデル管理から取得・照合・削除できるようにする。配布工程で変換したモデルの SHA-256 を `MODELS` と照合する。実際の DLL で英日・日英・中日の出力を Python 版と比較し、未導入の 409、非対応方向の 422、処理中の 503、`cache_model` を試験する。
7. 配布と導入処理：ビルドの手順を C# 版に変え、MyBeatSaberStats・MapMemo の `tinyhonyakurouter_setup.py` を exe 版に変える。ソース版から移るときに設定・辞書・キャッシュ・モデルが引き継がれることを確かめる。（ソース版からの入れ替えは、利用者がいないため 2026-12-09 に外した）
8. 移し終えるまで Python 版を残し、同じ依頼を両方に送って結果を比べる。`test_updater.py` はソース版の更新なので、Python 版をやめるときに一緒に外す。（2026-12-09 に済み。結果は「進み具合」の「Python 版との比較」）
