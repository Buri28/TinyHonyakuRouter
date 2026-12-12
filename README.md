# TinyHonyakuRouter

Windowsで動く翻訳中継アプリです。\
Bergamotを使用した内蔵エンジンがありローカル翻訳ができます。\
翻訳する文章は外部に送信しません。\
訳文の言葉を置き換える辞書を作って使えます。\
Beat Saberの用語(日本語)を変換する「Beat Saber 日本語.json」を同梱しています。

私の制作したMyBeatSaberStats・MapMemo の翻訳エンジンとしても使用できます。

## 対応している翻訳エンジン／翻訳アプリ

- 内蔵（Bergamot）：英語→日本語と、スペイン語・フランス語・韓国語など 57 言語→英語（日本語へは英語を経由します）。アプリの中で動きます。
- ctranslate2（OPUS-MT）：英語→日本語・日本語→英語・中国語→日本語。\
  追加部品とモデルは、使うときに GitHub のリリース（`opus-mt-v1`）からダウンロードします。
- MTranServer：別に起動した MTranServer に依頼を送ります。
- Ollama：別に起動した Ollama の translategemma:4b に依頼を送ります。

Beat Saber の MyBeatSaberStats と MapMemo は、翻訳エンジンに「TinyHonyakuRouter」を選ぶとこのアプリを使います。

## 動作環境

- Windows 10（1809 以降）/ 11 x64
- .NET Framework 4.8
- WebView2 ランタイム（Windows 11 には最初から入っています。入っていない PC では、内蔵翻訳と、英語・日本語・中国語以外の言語の判定が動きません）

## 導入方法

### MyBeatSaberStats・MapMemo から入れる

MyBeatSaberStats の「TinyHonyakuRouter を導入」（英語の表示では「Install TinyHonyakuRouter」）、\
MapMemo の設定の「Install TinyHonyakuRouter」を押すと、\
確認の後に Windows 版の ZIP を `%LOCALAPPDATA%\TinyHonyakuRouter\app` に入れて起動します。\
入れた後のボタンは「TinyHonyakuRouter を起動」「Start TinyHonyakuRouter」になります。\
MyBeatSaberStats の導入処理には Python 3（`py.exe` と Tk）が要ります。\
MapMemo はゲームの中の画面で確認と進み具合を出します。

- 初めて入れたときに、ログイン時の自動起動を登録します（自分で解除した後は、入れ直しても登録し直しません）。
- 新しく入れたときは、「Beat Saber 日本語.json」辞書を辞書フォルダーへ写して選びます（一度だけ）。すでに設定がある場合や、後で「なし」や別の辞書にした場合は、その選択を変えません。

### ZIP を手で展開する

1. [リリースページ](https://github.com/Buri28/TinyHonyakuRouter/releases)から `Windows-TinyHonyakuRouter-<版>.zip` を取得し、フォルダーにすべて展開します。
2. `TinyHonyakuRouter.exe` を起動します。
3. ログイン時に起動したいときは、トレイのアイコンを右クリックして「ログイン時に自動起動」を選びます。

手で展開した場合、辞書の初期値は「なし」です。\
同梱の `dictionaries\Beat Saber 日本語.json` を使うには、[辞書](#辞書)の手順で追加します。

### 更新する

新しい版があると、メインウィンドウ右上のボタンが色付きの「v<新しい版> に更新」に変わり、トレイのメニューにも同じ項目が出ます。

1. 「v<新しい版> に更新」を押します。
2. 確認ウィンドウで「更新」を押します。ダウンロード中は「キャンセル」で中止できます。
3. アプリが自動で終了し、新しい版で起動し直します。

アプリのフォルダーの場所・設定・辞書・キャッシュ・モデル・自動起動はそのまま残ります。\
更新できなかったときは元の版に戻り、理由が表示されます。

新しい版があるかは、起動時と1日ごとに GitHub のリリースで確認します。「v<版> · 更新」を押すと、その場で確認できます。

v0.1.1 以前を使っている場合や、アプリから更新できない場合は、手動で入れ替えます。

1. [リリースページ](https://github.com/Buri28/TinyHonyakuRouter/releases)から新しい ZIP を取得し、別のフォルダーに展開します。
2. 古い版をトレイから「終了」し、新しい `TinyHonyakuRouter.exe` を起動します。
3. 自動起動を使っている場合は、新しい版のトレイから「ログイン時に自動起動」を選び直します。

MyBeatSaberStats・MapMemo から入れた場合は、旧版を終了してから、導入先の `%LOCALAPPDATA%\TinyHonyakuRouter\app` に新しい ZIP を展開して本体を入れ替えます。両アプリの起動ボタンはこのフォルダーの exe を開きます。

## モデル

ZIP に翻訳モデルは同梱していません。
必要なモデルが無ければ、確認ウィンドウにモデル名・取得元・見込み容量・保存先が表示されます。

「ダウンロード」を押したときだけ取得します。「モデル管理」の未ダウンロードの行からも取得できます。\
API の依頼だけでは取得しません。

| エンジン | 保存先 |
| --- | --- |
| 内蔵 | MTranServer の `en_ja` か `%USERPROFILE%\.config\tinyhonyakurouter\models\bergamot-en-ja`。そろったモデルがあるほうを使い、どちらにも無ければ、MTranServer が入っていれば前者、無ければ後者に取得します |
| 内蔵（〇〇語→英語） | `%USERPROFILE%\.config\tinyhonyakurouter\models\bergamot-<言語>-en`（スペイン語なら `bergamot-es-en`）。Mozilla のモデルがある 57 言語を、使う言語だけ取得します |
| ctranslate2 | 追加部品は `%USERPROFILE%\.config\tinyhonyakurouter\addons\opus-mt\1`、モデルは `%USERPROFILE%\.config\tinyhonyakurouter\models\<モデル名>` |
| MTranServer | MTranServer のモデルフォルダー（既定 `%USERPROFILE%\.config\mtran\models`） |
| Ollama | Ollama が管理するフォルダー |

ctranslate2 の追加部品とモデルは、承認すると [GitHub のリリース（opus-mt-v1）](https://github.com/Buri28/TinyHonyakuRouter/releases/tag/opus-mt-v1) から取得します。

MTranServer と Ollama を使う場合は、それぞれ別に入れて起動しておきます。

## 使い方

### メインウィンドウ

エンジン・モデル・翻訳方向を選び、原文を入れて「翻訳」を押します。\
結果は「訳文・エラー」に表示されます。選んだ内容は次回の起動時にも引き継がれます。

ほかのアプリからエンジンを指定せずに依頼された場合も、ここで選んだエンジンを使います。モデルは翻訳元の言語に合わせて選びます。\
「停止」「起動」で翻訳 API の待ち受けを切り替えます。

### トレイとホットキー

ウィンドウの × を押すとトレイにしまいます。トレイアイコンを右クリックすると、次の操作ができます。

- 「v<新しい版> に更新」（新しい版があるときのみ）
- 「画面を表示」
- 「クリップボードを翻訳」
- 「ログイン時に自動起動」
- 「自動起動を解除」（登録しているときのみ）
- 「アンインストール」
- 「終了」

「アンインストール」を選ぶと確認が表示されます。既定ではダウンロード済みモデルを保持します。
確認画面のチェックボックスを選ぶと、TinyHonyakuRouter 専用の `models` フォルダーにあるモデルと OPUS-MT ランタイムを削除します。旧版で取得したモデルも対象です。
設定・辞書と、MTranServer・Ollama などの共有モデルや別途指定した保存先は保持します。

ほかのアプリで文字を選んで **Ctrl+Alt+T** を押すと、カーソルのそばに訳文が出ます。日本語は英語に、それ以外は日本語に訳します。

メインウィンドウで選んだエンジンを使います。選んだエンジンにその翻訳方向のモデルが無ければ、ほかの使えるエンジンに切り替えます。

### 辞書

メインウィンドウの「辞書」で、訳文の言葉を置き換える辞書を選べます。「新規作成」「編集」で辞書を作成・変更できます。

同梱の辞書など、既存のファイルを使う場合は次の手順で追加します。

1. 「辞書フォルダー」を押して `%USERPROFILE%\.config\tinyhonyakurouter\dictionaries` を開きます。
2. 辞書ファイルをフォルダーに置き、「辞書を更新」を押します。
3. メインウィンドウの「辞書」で追加したファイルを選びます。

辞書フォルダーに「Beat Saber 日本語.json」がある場合、新しい版を起動すると、同梱の辞書で増えた語が末尾に追加されます。自分で消した語は戻りません。

既存の訳は、配布側が誤訳を修正した項目に限り、同梱の訳に一度置き換わります。自分の訳を残したい項目は「編集」の「保護」にチェックを付けます。

### キャッシュと設定

同じ依頼の訳はキャッシュに保存し、次回からはエンジンを呼ばずに返します。
「キャッシュ」欄で有効・無効と容量上限を設定でき、「消去」で保存済みの訳をすべて消せます。

「⚙ 設定」では表示言語（自動・日本語・English）と、ホットキー翻訳の有効・無効やキーの割り当てを変更できます。表示言語が「自動」の場合は OS の設定に従います。

設定・辞書・キャッシュは `%USERPROFILE%\.config\tinyhonyakurouter` にあります。アプリのフォルダーを入れ替えても残ります。

## 翻訳 API

待ち受けは `http://127.0.0.1:8766` です（メインウィンドウにはポート番号を省いて表示します）。同じ PC からアクセスできます。

- `GET /health` は動作確認用です。`{"ok": true, "service": "tinyhonyakurouter"}` を返します。
- `GET /engines` は各エンジンのモデル・翻訳方向・利用可否（`available`）・利用できない理由（`error`）を返します。\
  `default` はメインウィンドウで選んでいるエンジンとモデルです。未選択なら `null` です。実際の翻訳では、翻訳元の言語に合うモデルを使います。
- `POST /translate` は翻訳を実行します。

`POST /translate` の必須項目は次の3つです。

| 項目 | 指定する値 |
| --- | --- |
| `source` | `en`、`ja`、`zh`、`auto`、または `es`・`fr`・`de`・`ru`・`ko` など Mozilla のモデルがある言語のコード |
| `target` | `en` または `ja` |
| `text` | 原文 |

`engine` と `model` は両方を指定するか、両方を省きます。省くとメインウィンドウで選んでいるエンジンを使います。

### PowerShell から翻訳する

```powershell
$body = @{
    source = 'auto'
    target = 'ja'
    text = 'The sky is blue.'
} | ConvertTo-Json

Invoke-RestMethod 'http://127.0.0.1:8766/translate' `
    -Method Post `
    -ContentType 'application/json; charset=utf-8' `
    -Body ([Text.Encoding]::UTF8.GetBytes($body))
```

内蔵翻訳のモデルが入っていれば、次のように返ります。

```json
{
  "translation": "空は青い。",
  "engine": "builtin",
  "model": "bergamot-en-ja",
  "source": "en",
  "cached": false
}
```

`source` は実際に使った翻訳元の言語です。`auto` を指定した場合は判定した言語を返します。\
`cached` はキャッシュから返した場合に `true` になります。

英語・日本語・中国語以外の文は、翻訳元の言語からまず英語に訳します。
日本語に訳す場合は、続けて英語から日本語に翻訳します。`pivot` に最初の翻訳のエンジンとモデルが入り、`engine` と `model` には英語から日本語への翻訳に使ったものが入ります。

`source` に `auto` を指定し、翻訳先と同じ言語だと判定した場合は、原文をそのまま返します。このとき `engine` と `model` は `null` です。

### エラー

失敗すると、`error` に理由が入ります。

| 状態コード | 理由 |
| --- | --- |
| 400 | 依頼の形式や指定に誤りがある |
| 409 | 使えるエンジンやモデルが無い（翻訳元から英語に訳すモデルが未取得の場合を含む） |
| 422 | 選んだエンジン・翻訳方向・辞書では訳せない、または対応モデルが無い言語 |
| 502 | エンジンや辞書の処理に失敗した |
| 503 | 内蔵翻訳または ctranslate2 が別の依頼を処理中 |

## ライセンス

[LICENSE](LICENSE) と、同梱しているほかのソフトウェアのライセンス・取得するモデルの使用条件をまとめた [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) を見てください。
