<#
.SYNOPSIS
  言語の判定に使う CLD2 の WebAssembly 版（cld2.js・cld2.wasm）を、固定したコミットから取得し、sha256 で照合する。
.DESCRIPTION
  取得元は MTranServer（xxnuo/MTranServer、下の $Commit）の src/lib/cld2。Firefox の toolkit/components/translations/cld2
  （CLD2 本体は CLD2Owners/cld2 cffbd73、Apache-2.0。包む部分 cldapp.cc・post.js・cld.idl・Makefile は MPL-2.0）を
  Emscripten で WebAssembly にしたもの。選んだ理由は DESIGN.md の「CLD2 による言語の判定」。
  版を変えるときは $Commit と2つの sha256 を一緒に変え、THIRD_PARTY_NOTICES.md と build-release.ps1 のライセンス文の取得元も見直す。
  -Destination を省くと csharp\out\cld2-<コミットの先頭7文字>（Git の対象外）に置く。照合の印が同じなら何もしない。
  置いたフォルダを1行で出力する（csproj の Cld2Folder の既定もこのフォルダ）。
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File csharp\tools\fetch-cld2.ps1
#>
[CmdletBinding()]
param([string]$Destination = "")
$ErrorActionPreference = "Stop"

$Commit = "88010e9aa79414f8f5b6afd1a3a5522716dca927"
$Base = "https://raw.githubusercontent.com/xxnuo/MTranServer/$Commit/src/lib/cld2"
$Files = [ordered]@{
    "cld2.js" = "56e812e206d798d5a8a5b3316adc4538991f5fba55f17c116c13330f14c1277f"
    "cld2.wasm" = "0b3b03add54962a63165dfc3943839cd0ac07b78997f1e5d1423cdf167ad000e"
}

if (-not $Destination) { $Destination = Join-Path $PSScriptRoot ("..\out\cld2-" + $Commit.Substring(0, 7)) }
$Destination = [IO.Path]::GetFullPath($Destination)
$marker = Join-Path $Destination ".sha256"
$expected = ($Files.GetEnumerator() | ForEach-Object { "$($_.Key) $($_.Value)" }) -join "`n"

function Test-Ready {
    if (-not (Test-Path -LiteralPath $marker) -or [IO.File]::ReadAllText($marker) -ne $expected) { return $false }
    foreach ($file in $Files.GetEnumerator()) {
        $path = Join-Path $Destination $file.Key
        if (-not (Test-Path -LiteralPath $path)) { return $false }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $file.Value) { return $false }
    }
    return $true
}

if (-not (Test-Ready)) {
    if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
    New-Item -ItemType Directory -Path $Destination | Out-Null
    foreach ($file in $Files.GetEnumerator()) {
        $path = Join-Path $Destination $file.Key
        & curl.exe --fail --silent --show-error --location --retry 2 --output $path "$Base/$($file.Key)"
        if ($LASTEXITCODE -ne 0) { throw "curl.exe exited with code $LASTEXITCODE" }
        $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($hash -ne $file.Value) {
            Remove-Item -LiteralPath $Destination -Recurse -Force
            throw "CLD2 checksum mismatch: $($file.Key) $hash"
        }
    }
    [IO.File]::WriteAllText($marker, $expected)
}
Write-Output $Destination
