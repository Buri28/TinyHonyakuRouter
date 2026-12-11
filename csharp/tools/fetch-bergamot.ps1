<#
.SYNOPSIS
  Bergamot（npm の @browsermt/bergamot-translator 0.4.9）の tarball を取得し、sha512 で照合してから取り出す。
.DESCRIPTION
  C# 版のビルドが exe の bergamot\ に写す worker 3ファイルを用意する。Node.js・npm・package.json は使わない。
  照合する値（$Integrity）は npm が lock ファイルに記録する integrity と同じもの。版を変えるときは3つの値を一緒に変え、
  THIRD_PARTY_NOTICES.md と build-release.ps1 のライセンス文の取得元も見直す。
  -Destination を省くと csharp\out\bergamot-<版>（Git の対象外）に取り出す。取り出し済みで照合の印が同じなら何もしない。
  取り出した worker のフォルダを1行で出力する（csproj の BergamotWorker の既定もこのフォルダ）。
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File csharp\tools\fetch-bergamot.ps1
#>
[CmdletBinding()]
param([string]$Destination = "")
$ErrorActionPreference = "Stop"

$Version = "0.4.9"
$Tarball = "https://registry.npmjs.org/@browsermt/bergamot-translator/-/bergamot-translator-0.4.9.tgz"
$Integrity = "sha512-bNuuCwM/JnsIYQCKXcYKFT4Qc5vLMoB8Nbvz8ReIgs7xzebK8Sa+R8iEK8mLvNBe/WaZ6zrPaUQilLsRT/ea8Q=="

if (-not $Destination) { $Destination = Join-Path $PSScriptRoot "..\out\bergamot-$Version" }
$Destination = [IO.Path]::GetFullPath($Destination)
$marker = Join-Path $Destination ".integrity"
$workers = @("translator-worker.js", "bergamot-translator-worker.js", "bergamot-translator-worker.wasm")
$ready = (Test-Path -LiteralPath $marker) -and ([IO.File]::ReadAllText($marker) -eq $Integrity) -and
    -not @($workers | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Destination "worker\$_")) })
if (-not $ready) {
    if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
    New-Item -ItemType Directory -Path $Destination | Out-Null
    $tgz = Join-Path $Destination "bergamot.tgz"
    & curl.exe --fail --silent --show-error --location --retry 2 --output $tgz $Tarball
    if ($LASTEXITCODE -ne 0) { throw "curl.exe exited with code $LASTEXITCODE" }
    $sha512 = [Security.Cryptography.SHA512]::Create()
    try { $digest = [Convert]::ToBase64String($sha512.ComputeHash([IO.File]::ReadAllBytes($tgz))) } finally { $sha512.Dispose() }
    if ("sha512-$digest" -ne $Integrity) {
        Remove-Item -LiteralPath $Destination -Recurse -Force
        throw "Bergamot checksum mismatch"
    }
    # Windows' own tar (bsdtar): a GNU tar first on PATH (Git Bash) reads "C:" as a remote host.
    & (Join-Path $env:SystemRoot "System32\tar.exe") -xzf $tgz -C $Destination --strip-components 1
    if ($LASTEXITCODE -ne 0) { throw "tar.exe exited with code $LASTEXITCODE" }
    Remove-Item -LiteralPath $tgz
    $missing = @($workers | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Destination "worker\$_")) })
    if ($missing) { throw "Bergamot $Version has no worker\$($missing -join ', ')" }
    [IO.File]::WriteAllText($marker, $Integrity)
}
Write-Output (Join-Path $Destination "worker")
