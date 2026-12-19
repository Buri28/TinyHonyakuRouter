# TinyHonyakuRouter

Windows で動く翻訳中継アプリです。\
Bergamot を使用した内蔵エンジンで、**ローカル翻訳** ができます。\
ローカル翻訳では、翻訳する文章を外部に送信しません。

訳文の言葉を置き換える辞書を作って使えます。\
Beat Saber の用語（日本語）を変換する「Beat Saber 日本語.json」を同梱しています。

私の制作した MyBeatSaberStats・MapMemo の翻訳エンジンとしても使用できます。

## インストール

Windows 10（1809 以降）または Windows 11 の x64 環境で動作します。\
.NET Framework 4.8 と WebView2 ランタイムが必要です。

- **単体で使用する場合**は、[リリースページ](https://github.com/Buri28/TinyHonyakuRouter/releases/latest)から `Windows-TinyHonyakuRouter-` で始まる ZIP をダウンロードし、すべて展開して `TinyHonyakuRouter.exe` を起動します。
- **MyBeatSaberStats** では「TinyHonyakuRouter を導入」を押します。導入には Python 3（`py.exe` と Tk）が必要です。
- **MapMemo** では設定の「Install TinyHonyakuRouter」を押します。

MyBeatSaberStats・MapMemo から初めて導入すると、ログイン時の自動起動と「Beat Saber 日本語.json」が設定されます。

## 翻訳方法

1. メインウィンドウでエンジン・モデル・翻訳方向を選択します。
2. 原文を入力して「翻訳」を押します。
3. モデルの取得を求められたら、取得元と容量を確認して「ダウンロード」を押します。

「モデル比較」を押すと、同じ原文を複数のエンジンで翻訳し、訳文を並べて確認できます。\
「Google 翻訳で開く」を押すと、ブラウザーが開き、原文が Google 翻訳に送信されます。

### 他のアプリで選択した文章を翻訳する

文章を選択して **Ctrl+Alt+T** を押すと、カーソルの近くに訳文が表示されます。\
日本語は英語に、それ以外の言語は日本語に翻訳します。\
コピー済みの文章は、タスクトレイの「クリップボードを翻訳」から翻訳できます。

メインウィンドウの × を押すとタスクトレイに格納されます。\
アプリを終了するには、トレイアイコンを右クリックして「終了」を選択します。

## 翻訳エンジンとモデル

翻訳モデルは必要なものだけダウンロードできます。\
「モデル管理」で取得状況や使用容量を確認できます。

| エンジン | 対応言語・準備 |
| --- | --- |
| 内蔵（Bergamot） | 英語→日本語、韓国語・フランス語など 57 言語→英語。日本語への翻訳には英語を経由できます。 |
| ctranslate2（OPUS-MT） | 英語→日本語、日本語→英語、中国語→日本語。初回に追加部品とモデルを取得します。 |
| Chrome・Edge | ブラウザーの内蔵翻訳で日本語・英語に翻訳します。対応言語はブラウザーによって異なります。 |
| LibreTranslate | 「モデル管理」から導入するか、同じ PC で起動しているサーバーに接続します。 |
| MTranServer | 同じ PC にインストールして起動します。 |
| Ollama | 同じ PC で Ollama を起動し、`translategemma:4b` を使用します。 |

### Chrome・Edge

エンジンで Chrome または Edge を選択し、専用の画面で翻訳元と翻訳先を指定して「取得」を押します。\
準備が完了したら画面を閉じても、翻訳時に専用プロファイルで自動起動します。

### LibreTranslate

1. 「モデル管理」→「LibreTranslate」→「インストール」を押します。
2. 停止中に、必要な翻訳方向の「ダウンロード」を押します。英語→日本語と日本語→英語は個別に取得します。
3. 「取得済み」と表示されたら「起動」を押し、管理画面を閉じます。

![英語から日本語へのモデルを取得した LibreTranslate の管理画面](docs/libretranslate.png)

「インストール」を押すと、LibreTranslate と専用の Python 実行環境を自動でダウンロードします。\
英語→日本語のモデルを含めたディスク使用量は約 544 MB です。

既存のサーバーに接続する場合は、サーバーを起動して「エンジン一覧を更新」を押します。\
既定の接続先は `http://127.0.0.1:5000` です。

## 辞書

「辞書」で使用する辞書を選択します。「新規作成」「編集」で用語を登録できます。

ZIP から手動で導入した場合、辞書の初期設定は「なし」です。\
同梱の辞書は次の手順で追加できます。

1. 「辞書フォルダー」を押します。
2. 開いたフォルダーに、ZIP 内の `dictionaries\Beat Saber 日本語.json` をコピーします。
3. 「辞書を更新」を押し、「辞書」で「Beat Saber 日本語.json」を選択します。

アプリの更新時には、同梱辞書に追加された用語が取り込まれます。\
自分で登録した訳を更新時に保持するには、「編集」で「保護」にチェックを付けます。

## キャッシュと設定

翻訳結果はエンジン・モデル・翻訳方向ごとに保存され、同じ文章を再度翻訳するときに使用されます。\
「キャッシュ」の「一覧」で原文や訳文を検索し、個別に削除できます。「消去」で全件を削除できます。

「設定」では表示言語、ホットキー、画面の明るさ、アクセント色を変更できます。

![表示言語、ホットキー、画面の色の設定](docs/settings-appearance.png)

設定・辞書・キャッシュの保存先は `%USERPROFILE%\.config\tinyhonyakurouter` です。

## 更新とアンインストール

新しいバージョンがある場合は、メインウィンドウ右上またはタスクトレイから更新できます。\
v0.1.1 以前から更新する場合は、アプリを終了し、新しい ZIP を展開して本体を入れ替えます。\
MyBeatSaberStats・MapMemo からの導入先は `%LOCALAPPDATA%\TinyHonyakuRouter\app` です。

タスクトレイの「アンインストール」では、専用モデルと実行環境も削除するか選択できます。\
設定・辞書・共有モデルは保持されます。

## 他のアプリから翻訳する（API）

同じ PC から `http://127.0.0.1:8766` に接続できます。

| リクエスト | 内容 |
| --- | --- |
| `GET /health` | 起動状態の確認 |
| `GET /engines` | エンジン・モデル・対応言語の確認 |
| `POST /translate` | 翻訳の実行 |

### PowerShell で日本語に翻訳する例

```powershell
$body = @{ source = 'auto'; target = 'ja'; text = 'The sky is blue.' } | ConvertTo-Json
Invoke-RestMethod 'http://127.0.0.1:8766/translate' -Method Post `
    -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
```

`source` は翻訳元の言語コードまたは `auto`（自動判定）、`target` は `ja`（日本語）または `en`（英語）です。\
訳文は応答の `translation` に入ります。

`engine` と `model` を省略すると、メインウィンドウの選択を優先します。\
Chrome・Edge・LibreTranslate を指定する場合は、`engine` に `chrome`・`edge`・`libretranslate` のいずれか、`model` に `default` を指定します。

## ライセンス

TinyHonyakuRouter 本体は [MIT ライセンス](LICENSE) です。\
ライブラリや翻訳モデルの出典と利用条件は [第三者ライセンス情報](THIRD_PARTY_NOTICES.md) を参照してください。
