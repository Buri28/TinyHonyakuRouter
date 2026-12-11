<#
.SYNOPSIS
  内蔵翻訳で英語へ訳せる言語の一覧（csharp\TinyHonyakuRouter\Resources\bergamot_models.json）を、Mozilla の一覧から作り直す。
.DESCRIPTION
  Mozilla Remote Settings の translations-models-v2 の記録（Firefox が翻訳モデルを取る一覧）を1回取り、
  ビルドした TinyHonyakuRouter.exe の BergamotModels.Select（アプリが取得のときに使うのと同じ選び方）で
  「〇〇語→英語」の組を選んで書き出す。アプリはこの一覧を exe に埋め込み、利用者が承認した取得のときに読んだ一覧で置き換える。
  -Records に保存済みの記録（records の応答の JSON）を渡すと、取得せずにそれを使う。
  -Exe を省くと csharp\out\dev-app、無ければ csharp\out\TinyHonyakuRouter の exe を使う（先にビルドしておく）。
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File csharp\tools\update-bergamot-models.ps1
#>
[CmdletBinding()]
param([string]$Records = "", [string]$Exe = "")
$ErrorActionPreference = "Stop"

$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "..\.."))
if (-not $Exe) {
    $Exe = Join-Path $root "csharp\out\dev-app\TinyHonyakuRouter.exe"
    if (-not (Test-Path -LiteralPath $Exe)) { $Exe = Join-Path $root "csharp\out\TinyHonyakuRouter\TinyHonyakuRouter.exe" }
}
$url = "https://firefox.settings.services.mozilla.com/v1/buckets/main/collections/translations-models-v2/records"
if (-not $Records) {
    $Records = Join-Path ([IO.Path]::GetTempPath()) ("translations-models-v2-" + [guid]::NewGuid().ToString("N") + ".json")
    & curl.exe --fail --silent --show-error --location --retry 2 --output $Records $url
    if ($LASTEXITCODE -ne 0) { throw "curl.exe exited with code $LASTEXITCODE" }
}
$assembly = [Reflection.Assembly]::LoadFrom($Exe)
$flags = [Reflection.BindingFlags]"Static, Public, NonPublic"
$json = $assembly.GetType("TinyHonyakuRouter.Util.Json")
$models = $assembly.GetType("TinyHonyakuRouter.Translation.BergamotModels")
$data = $json.GetMethod("Parse", $flags).Invoke($null, @([IO.File]::ReadAllText($Records, [Text.Encoding]::UTF8)))
$selected = $models.GetMethod("Select", $flags).Invoke($null, [object[]]@(,$data.get_Item("data")))
$pairType = $assembly.GetType("TinyHonyakuRouter.Translation.BergamotPair")
$list = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($pairType))
foreach ($item in $selected) { $list.Add($item.Item1) }
if ($list.Count -lt 10) { throw "Only $($list.Count) languages were selected" }
$catalog = $models.GetMethod("ToJson", $flags).Invoke($null, [object[]]@(,$list))
$serialize = $json.GetMethod("Serialize", $flags)
# 1行に1言語（差分を読みやすく）
$lines = foreach ($pair in $catalog.get_Item("pairs")) { "  " + $serialize.Invoke($null, [object[]]@($pair, $false)) }
$text = "{`n `"source`": " + $serialize.Invoke($null, @($catalog.get_Item("source"), $false)) +
    ",`n `"fetched`": `"" + (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd") + "`",`n `"pairs`": [`n" + ($lines -join ",`n") + "`n ]`n}`n"
$output = Join-Path $root "csharp\TinyHonyakuRouter\Resources\bergamot_models.json"
[IO.File]::WriteAllText($output, $text, [Text.UTF8Encoding]::new($false))
Write-Host "Wrote $output ($($list.Count) languages: $((@($list) | ForEach-Object { $_.From }) -join ' '))"
