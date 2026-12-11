# TinyHonyakuRouter

Windowsで動く翻訳中継アプリです。  
Bergamotを使用した内蔵エンジンがありローカル翻訳ができます。  
翻訳する文章は外部に送信しません。  
訳文の言葉を置き換える辞書を作って使えます。   
Beat Saberの用語(日本語)を変換する「Beat Saber 日本語.json」を同梱しています。

私の制作したMyBeatSaberStats・MapMemo の翻訳エンジンとしても使用できます。  

## 対応している翻訳エンジン／翻訳アプリ
- 内蔵（Bergamot）：英語→日本語と、スペイン語・フランス語・韓国語など 57 言語→英語（日本語へは英語を経由します）。アプリの中で動きます。
- ctranslate2（OPUS-MT）：英語→日本語・日本語→英語・中国語→日本語。追加部品とモデルの配布元はまだ決まっておらず、今は Windows 版の ZIP だけでは使えません。
- MTranServer：別に起動した MTranServer に依頼を送ります。
- Ollama：別に起動した Ollama の translategemma:4b に依頼を送ります。

Beat Saber の MyBeatSaberStats と MapMemo は、翻訳エンジンに「TinyHonyakuRouter」を選ぶとこのアプリを使います。

## 動作環境

- Windows 10（1809 以降）/ 11 x64
- .NET Framework 4.8
- WebView2 ランタイム（Windows 11 には最初から入っています。入っていない PC では、内蔵翻訳と、英語・日本語・中国語以外の言語の判定が動きません）

## 導入方法

### MyBeatSaberStats・MapMemo から入れる

MyBeatSaberStats の「TinyHonyakuRouter を導入」（英語の表示では「Install TinyHonyakuRouter」）、  
MapMemo の設定の「Install TinyHonyakuRouter」を押すと、  
確認の後に Windows 版の ZIP を `%LOCALAPPDATA%\TinyHonyakuRouter\app` に入れて起動します。  
入れた後のボタンは「TinyHonyakuRouter を起動」「Start TinyHonyakuRouter」になります。  
MyBeatSaberStats の導入処理には Python 3（`py.exe` と Tk）が要ります。  
MapMemo はゲームの中の画面で確認と進み具合を出します。

- 初めて入れたときに、ログイン時の自動起動を登録します（自分で解除した後は、入れ直しても登録し直しません）。
- Windows の表示言語が日本語なら、「Beat Saber 日本語.json」辞書を辞書フォルダーへ写して選びます（一度だけ。後で「なし」や別の辞書にした選択は変えません）。

### ZIP を手で展開する

1. リリースページ（https://github.com/Buri28/TinyHonyakuRouter/releases ）から `Windows-TinyHonyakuRouter-<版>.zip` を取得し、フォルダーにすべて展開します。
2. `TinyHonyakuRouter.exe` を起動します。
3. ログイン時に起動したいときは、トレイのアイコンを右クリックして「ログイン時に自動起動」を選びます。

手で展開した場合、辞書は自動では選ばれません。ZIP の中の `dictionaries\Beat Saber 日本語.json` を使うときは、下の「辞書」のとおり辞書フォルダーに置いて選びます。

更新はメインウィンドウの「v<版> · 更新」に手順が出ます。新しい ZIP を別のフォルダーに展開し、古いほうをトレイから「終了」して、新しい exe を起動します。自動起動を使っているときは、新しいほうのトレイから「ログイン時に自動起動」を選び直します。MyBeatSaberStats・MapMemo から入れたものは `%LOCALAPPDATA%\TinyHonyakuRouter\app` にあり、MyBeatSaberStats・MapMemo のボタンはここの exe を起動します。

## モデル

ZIP には翻訳のモデルを入れていません。初めて翻訳するときにモデルが無ければ、確認のウィンドウにモデル名・取得元・見込み容量・保存先が出ます。「ダウンロード」を押したときだけ、配布元から取得します。「モデル管理」の未ダウンロードの行の「ダウンロード」からも取得できます。API の依頼だけでは取得しません。

| エンジン | 保存先 |
| --- | --- |
| 内蔵 | MTranServer の `en_ja` か `%USERPROFILE%\.config\tinyhonyakurouter\models\bergamot-en-ja`。そろったモデルがあるほうを使い、どちらにも無ければ、MTranServer が入っていれば前者、無ければ後者に取得します |
| 内蔵（〇〇語→英語） | `%USERPROFILE%\.config\tinyhonyakurouter\models\bergamot-<言語>-en`（スペイン語なら `bergamot-es-en`）。Mozilla のモデルがある 57 言語を、使う言語だけ取得します |
| ctranslate2 | 追加部品は `%USERPROFILE%\.config\tinyhonyakurouter\addons\opus-mt\1`、モデルは `%USERPROFILE%\.config\tinyhonyakurouter\models\<モデル名>` |
| MTranServer | MTranServer のモデルフォルダー（既定 `%USERPROFILE%\.config\mtran\models`） |
| Ollama | Ollama が管理するフォルダー |

ctranslate2 は配布元がまだ決まっていないため、Windows 版の ZIP だけではダウンロードの候補に出ません（環境変数 `TINYHONYAKUROUTER_OPUS_MT_SOURCE` に取得元を指定したときか、exe の隣に `opus-mt\TinyHonyakuRouter-OPUS-MT-win-x64-v1.zip` があるときだけ出ます）。MTranServer と Ollama は、それぞれ別に入れて起動しておきます。

## 使い方

- **メインウィンドウ**：エンジン・モデル・翻訳方向を選び、原文を入れて「翻訳」を押すと、「訳文・エラー」に結果が出ます。ほかのアプリ（MyBeatSaberStats・MapMemo など）からのエンジンを指定しない依頼も、ここで選んでいるエンジンで訳します（モデルは翻訳元の言語に合うものを使います）。選んだものは次の起動でも残ります。「停止」「起動」で翻訳 API の待ち受けを切り替えます。
- **トレイ**：ウィンドウの × でトレイにしまいます。トレイのアイコンを右クリックすると「画面を表示」「クリップボードを翻訳」「ログイン時に自動起動」「自動起動を解除」（登録していないときは押せません）「終了」があります。
- **ホットキー翻訳**：ほかのアプリで文字を選んで Ctrl+Alt+T を押すと、カーソルのそばの小さなウィンドウに訳文が出ます。日本語の文は英語に、それ以外の文は日本語に訳します。使うエンジンはメインウィンドウで選んでいるものです（その翻訳方向のモデルが無ければ、ほかの使えるエンジンに任せます）。
- **辞書**：メインウィンドウの「辞書」で、訳文の言葉を置き換える辞書を選びます。「新規作成」「編集」で作って直せます。辞書フォルダーは `%USERPROFILE%\.config\tinyhonyakurouter\dictionaries` で、「辞書フォルダー」で開けます。ファイルを置いたら「辞書を更新」を押します。
- **同梱の辞書の更新**：辞書フォルダーに「Beat Saber 日本語.json」があれば、新しい版に入れ替えて起動したときに、同梱の辞書で増えた語だけを末尾に足します（自分で消した語は戻しません）。既にある語の訳は変えませんが、配布側が訳の誤りを直した語だけは、同梱の訳で1回置き換えます。置き換えてほしくない語は、「編集」の「保護」にチェックを付けます。
- **キャッシュ**：同じ依頼の訳は保存しておき、次からはエンジンを呼ばずに返します。「キャッシュ」欄で使う／使わない・容量上限を変え、「消去」で全部消せます。
- **設定**：「⚙ 設定」で表示言語（自動（OS に従う）・日本語・English）と、ホットキー翻訳を使うかどうかと、そのキーを変えられます。
- 設定・辞書・キャッシュは `%USERPROFILE%\.config\tinyhonyakurouter` にあります。アプリのフォルダーを入れ替えても残ります。

## 翻訳 API

待ち受けは `http://127.0.0.1:8766`（同じ PC からだけ）です。

- `GET /health`：動いているかの確認。`{"ok": true, "service": "tinyhonyakurouter"}` を返します。
- `GET /engines`：各エンジンのモデル・翻訳方向・使えるか（`available`）・使えない理由（`error`）と、メインウィンドウで選んでいるエンジンとモデル（`default`。未選択は `null`。実際の翻訳では、モデルは翻訳元の言語に合うものに替わります）を返します。
- `POST /translate`：翻訳します。`source`（`en`・`ja`・`zh`・`auto`、または `es`・`fr`・`de`・`ru`・`ko` など Mozilla のモデルがある言語のコード）、`target`（`en`・`ja`）、`text` が必須です。`engine` と `model` は両方を指定するか、両方を省きます。省くとメインウィンドウで選んでいるエンジンを使います。

PowerShell の例：

```powershell
$body = @{source='auto'; target='ja'; text='The sky is blue.'} | ConvertTo-Json
Invoke-RestMethod 'http://127.0.0.1:8766/translate' -Method Post -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
```

内蔵翻訳のモデルが入っていれば、次のように返ります。

```json
{"translation": "空は青い。", "engine": "builtin", "model": "bergamot-en-ja", "source": "en", "cached": false}
```

`source` は実際に使った翻訳元の言語（`auto` なら判定した言語）、`cached` はキャッシュから返したら `true` です。英語・日本語・中国語以外の文は、英語へは〇〇語→英語のモデルで、日本語へは英語を経由して訳し、`pivot` に〇〇語→英語の段のエンジン・モデルを返します（`engine`・`model` は英語→日本語の段のもの）。〇〇語→英語のモデルが無ければ 409、モデルの無い言語は 422 です。`source` が `auto` で翻訳先と同じ言語と判定したときは、原文をそのまま返します（`engine`・`model` は `null`）。失敗すると `error` に理由が入り、状態コードは 400（依頼の誤り）・409（使えるエンジンやモデルが無い）・422（選んだエンジン・翻訳方向・辞書では訳せない）・502（エンジンや辞書の処理に失敗した）・503（内蔵翻訳・ctranslate2 が別の依頼を処理中）になります。

## ライセンス

[LICENSE](LICENSE) と、同梱しているほかのソフトウェアのライセンス・取得するモデルの使用条件をまとめた [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) を見てください。
