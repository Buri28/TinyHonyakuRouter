<#
.SYNOPSIS
  Windows x64 版（C# 版の exe）の ZIP を dist に作る。
.DESCRIPTION
  csharp\TinyHonyakuRouter（.NET Framework 4.8・WinForms・WebView2）を dotnet build で作り、
  exe、WebView2 の DLL 3つ、Bergamot の worker と動かすページ、言語の判定に使う CLD2（cld2.js・cld2.wasm）、
  同梱の辞書、文書だけを ZIP に入れる。
  同梱の辞書はリポジトリ直下の dictionaries\Beat Saber 日本語.json（正本。毎回これを写す）を
  dictionaries\ に入れる。MyBeatSaberStats・MapMemo の導入処理が呼ぶ --setup-startup が一度だけ写し、新規の導入なら選ぶ。
  隣の Beat Saber 日本語.overwrite.txt（アップデートで利用者の辞書の既にある語を同梱の訳に置き換える語。1行1語）も入れる。
  そこに書いた語が同梱の辞書に無ければ（書き間違い）、ビルドを止める。
  Bergamot の worker は csharp\tools\fetch-bergamot.ps1 が npm レジストリから @browsermt/bergamot-translator 0.4.9 の
  tarball を取り、そこに書いた sha512 で照合してから取り出す（Node.js・npm・package.json は使わない）。
  CLD2 は csharp\tools\fetch-cld2.ps1 が MTranServer の固定したコミットから取り、sha256 で照合する。
  ビルドには .NET SDK（dotnet）とインターネット接続（Bergamot・CLD2 とライセンス文の取得）が必要。
  配布先では Python、Node.js、npm の導入は不要（WebView2 ランタイムは OS のものを使う）。
  OPUS-MT の追加部品とモデルは入れない（別配布。DESIGN.md「OPUS-MT の配布ファイルの作り方」）。
  版の番号はリポジトリ直下の version.json。-Version を指定すると version.json をその版にしてから作る。
  アプリからの更新（Core\AppUpdate.cs）は、タグ v<版>・この ZIP の名前・exe の版が揃ったリリースだけを使う。版は 1.2.3 の形にする。
  -OutputDir で ZIP の置き場所を変えられる（既定は dist。公開済みの ZIP を上書きしないための試しのビルドなど）。
  GitHub へのタグ付け・Release 作成は行わない。
.EXAMPLE
  .\build-release.ps1 -Version 0.2.0
#>
[CmdletBinding()]
param([string]$Version = "", [string]$OutputDir = "")
$ErrorActionPreference = "Stop"

function Invoke-Checked {
    param([string]$Executable, [string[]]$Arguments)
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Executable exited with code $LASTEXITCODE" }
}

function Get-ReleaseFile {
    param([string]$Url, [string]$Destination)
    Invoke-Checked curl.exe @("--fail", "--silent", "--show-error", "--location", "--retry", "2",
        "--output", $Destination, $Url)
}

function New-ReleaseZip {
    param([string]$Destination, [string]$Root, [string[]]$Files)
    $pending = "$Destination.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        $zip = [IO.Compression.ZipFile]::Open($pending, "Create")
        try {
            [Array]::Sort($Files, [StringComparer]::Ordinal)
            foreach ($file in $Files) {
                $entry = $zip.CreateEntry($file.Replace('\', '/'), "Optimal")
                $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $inputFile = [IO.File]::OpenRead((Join-Path $Root $file))
                try {
                    $outputFile = $entry.Open()
                    try { $inputFile.CopyTo($outputFile) } finally { $outputFile.Dispose() }
                } finally { $inputFile.Dispose() }
            }
        } finally { $zip.Dispose() }
        if (Test-Path -LiteralPath $Destination) {
            [IO.File]::Replace($pending, $Destination, [NullString]::Value)
        } else {
            [IO.File]::Move($pending, $Destination)
        }
    } finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
    }
    $hash = (Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "Created: $Destination ($($Files.Count) files)  sha256=$hash"
}

function New-WindowsRelease {
    param([string]$Destination, [string]$Version)
    $distRoot = (Resolve-Path -LiteralPath $dist).Path
    $work = Join-Path $distRoot (".win-build-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $work | Out-Null
    try {
        # Bergamot: the npm tarball, checked against its sha512 integrity by fetch-bergamot.ps1 (which also
        # holds the version). Its worker files are built into the exe's bergamot folder.
        $package = Join-Path $work "bergamot"
        $fetched = & (Join-Path $PSScriptRoot "csharp\tools\fetch-bergamot.ps1") -Destination $package
        $bergamot = [pscustomobject]@{ version = ((Get-Content -LiteralPath (Join-Path $package "package.json") -Raw) | ConvertFrom-Json).version }
        if ($bergamot.version -ne "0.4.9") { throw "Update the Windows notices for Bergamot $($bergamot.version)" }

        # CLD2 (language detection, WebAssembly): MTranServer's build at a pinned commit, checked against
        # the sha256 values in fetch-cld2.ps1.
        $cld2 = & (Join-Path $PSScriptRoot "csharp\tools\fetch-cld2.ps1") -Destination (Join-Path $work "cld2")

        # The C# version (.NET Framework 4.8, WinForms, x64). The project leaves out the WPF DLL of
        # WebView2 and runtimes\ after the build.
        $app = Join-Path $work "TinyHonyakuRouter"
        Invoke-Checked dotnet @("build", (Join-Path $PSScriptRoot "csharp\TinyHonyakuRouter"), "-c", "Release",
            "-o", $app, "--nologo", "-v:q", "-p:Version=$Version", "-p:BergamotWorker=$package\worker\", "-p:Cld2Folder=$cld2\")
        Copy-Item -LiteralPath (Join-Path $package "package.json") -Destination (Join-Path $app "bergamot")
        Copy-Item -LiteralPath LICENSE,THIRD_PARTY_NOTICES.md,DESIGN.md -Destination $app
        # The bundled dictionary: always the repository copy (the user edits it there).
        $dictionaries = Join-Path $app "dictionaries"
        New-Item -ItemType Directory -Path $dictionaries | Out-Null
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "dictionaries\$bundledDictionary"),
            (Join-Path $PSScriptRoot "dictionaries\$bundledOverwrite") -Destination $dictionaries

        $licenses = Join-Path $app "licenses"
        New-Item -ItemType Directory -Path $licenses | Out-Null
        $project = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot "csharp\TinyHonyakuRouter\TinyHonyakuRouter.csproj") -Raw)
        $webView2Version = @($project.Project.ItemGroup.PackageReference | Where-Object { $_.Include -eq "Microsoft.Web.WebView2" })[0].Version
        $packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE ".nuget\packages" }
        $webView2 = Join-Path $packages "microsoft.web.webview2\$webView2Version"
        Copy-Item -LiteralPath (Join-Path $webView2 "LICENSE.txt") -Destination (Join-Path $licenses "WebView2-SDK-LICENSE.txt")
        Copy-Item -LiteralPath (Join-Path $webView2 "NOTICE.txt") -Destination (Join-Path $licenses "WebView2-SDK-NOTICE.txt")
        $bergamotSource = "https://raw.githubusercontent.com/browsermt/bergamot-translator/8cc5d0495479c9ec56eafafd6bcd7fb5b929ca98"
        Get-ReleaseFile "$bergamotSource/LICENSE" (Join-Path $licenses "Bergamot-MPL-2.0.txt")
        # The libraries built into the wasm, at the commits Bergamot pins (submodules of 8cc5d04 and of marian-dev).
        $marian = "https://raw.githubusercontent.com/browsermt/marian-dev/e88c1aa5d5c5622cb52c7df09fbb7c3d7f4b5b5a"
        $sentencePiece = "https://raw.githubusercontent.com/browsermt/sentencepiece/3ffdc0065a03cadd9d0e5e123aaf9b6ea7ffb05d"
        $wasmNotices = [ordered]@{
            "Marian-MIT.txt" = "$marian/LICENSE.md"
            "YAML-cpp-MIT.txt" = "$marian/src/3rd_party/yaml-cpp/LICENSE"
            "Pathie-LICENSE.txt" = "$marian/src/3rd_party/pathie-cpp/LICENSE"
            "spdlog-MIT.txt" = "$marian/src/3rd_party/spdlog/LICENSE"
            "CLI11-LICENSE.txt" = "$marian/src/3rd_party/CLI/LICENSE"
            "cnpy-MIT.txt" = "$marian/src/3rd_party/cnpy/LICENSE"
            "phf-MIT.txt" = "$marian/src/3rd_party/phf/LICENSE"
            "onnxjs-MIT.txt" = "https://raw.githubusercontent.com/abhi-agg/onnxjs/dfefde914fcc79b4c0f9eafcfc97e4b606af700e/LICENSE"
            "Eigen-MPL-2.0.txt" = "https://raw.githubusercontent.com/abhi-agg/eigen-git-mirror/fff37f4ca0397af9ed7e04f3bd6b893a1ea2b08e/COPYING.MPL2"
            "SentencePiece-Apache-2.0.txt" = "$sentencePiece/LICENSE"
            "Abseil-Apache-2.0.txt" = "$sentencePiece/third_party/absl/LICENSE"
            "Darts-clone-LICENSE.txt" = "$sentencePiece/third_party/darts_clone/LICENSE"
            "esaxx-MIT.txt" = "$sentencePiece/third_party/esaxx/LICENSE"
            "Protobuf-lite-LICENSE.txt" = "$sentencePiece/third_party/protobuf-lite/LICENSE"
            "intgemm-MIT.txt" = "https://raw.githubusercontent.com/kpu/intgemm/be3053515a8a04d19c6959a370eaf8b5a6eab686/LICENSE"
            "ssplit-LICENSE.txt" = "https://raw.githubusercontent.com/browsermt/ssplit-cpp/49fde6df7ee9199aedb9571be800448192e3515c/LICENSE.md"
            "PCRE2-LICENSE.txt" = "https://raw.githubusercontent.com/PCRE2Project/pcre2/pcre2-10.39/LICENCE"
            "Emscripten-LICENSE.txt" = "https://raw.githubusercontent.com/emscripten-core/emscripten/3.1.8/LICENSE"
            "libcxx-LICENSE.txt" = "https://raw.githubusercontent.com/emscripten-core/emscripten/3.1.8/system/lib/libcxx/LICENSE.TXT"
            "musl-MIT.txt" = "https://raw.githubusercontent.com/emscripten-core/emscripten/3.1.8/system/lib/libc/musl/COPYRIGHT"
        }
        foreach ($notice in $wasmNotices.GetEnumerator()) {
            Get-ReleaseFile $notice.Value (Join-Path $licenses $notice.Key)
        }
        # CLD2: Apache-2.0 for CLD2 itself (the LICENSE next to the build, the same file as Firefox's
        # toolkit/components/translations/cld2/LICENSE). Its MPL-2.0 wrapper (post.js, cldapp.cc, cld.idl) has
        # the same text as Bergamot-MPL-2.0.txt, and the Emscripten runtime, libc++abi and musl the same texts
        # as the files above (identical in Emscripten 3.1.8 and 4.0.0); THIRD_PARTY_NOTICES.md points to them.
        $cld2License = Join-Path $licenses "CLD2-Apache-2.0.txt"
        Get-ReleaseFile "https://raw.githubusercontent.com/xxnuo/MTranServer/88010e9aa79414f8f5b6afd1a3a5522716dca927/src/lib/cld2/LICENSE" $cld2License
        if ((Get-FileHash -LiteralPath $cld2License).Hash -ne "98B1A733074BE19497FE3EA0CAA4FEC895E82420EC2F182091A7889CEC2A36A3") {
            throw "The CLD2 LICENSE changed; check THIRD_PARTY_NOTICES.md"
        }
        # fmt (cppformat), bundled in spdlog as details/format.h, has its license only in the header comment.
        $formatHeader = Join-Path $work "format.h"
        Get-ReleaseFile "$marian/src/3rd_party/spdlog/details/format.h" $formatHeader
        $formatText = [IO.File]::ReadAllText($formatHeader)
        $formatEnd = $formatText.IndexOf("*/")
        $formatAuthor = $formatText.IndexOf("Victor Zverovich")
        if (-not $formatText.StartsWith("/*") -or $formatEnd -lt 0 -or $formatAuthor -lt 0 -or $formatAuthor -gt $formatEnd) {
            throw "The license comment of spdlog\details\format.h was not found"
        }
        [IO.File]::WriteAllText((Join-Path $licenses "fmt-BSD-2-Clause.txt"),
            $formatText.Substring(2, $formatEnd - 2).Trim() + "`n", [Text.UTF8Encoding]::new($false))

        # Only these files go into the ZIP: the exe and its config, the three WebView2 DLLs (not the WPF
        # one, not runtimes\), the Bergamot worker and the page that runs it, CLD2, the bundled dictionary and the documents.
        $expected = @("TinyHonyakuRouter.exe", "TinyHonyakuRouter.exe.config",
            "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll",
            "bergamot\host.html", "bergamot\host.js", "bergamot\translator-worker.js",
            "bergamot\bergamot-translator-worker.js", "bergamot\bergamot-translator-worker.wasm", "bergamot\package.json",
            "bergamot\cld2.js", "bergamot\cld2.wasm",
            "LICENSE", "THIRD_PARTY_NOTICES.md", "DESIGN.md", "dictionaries\$bundledDictionary", "dictionaries\$bundledOverwrite",
            "licenses\WebView2-SDK-LICENSE.txt", "licenses\WebView2-SDK-NOTICE.txt", "licenses\Bergamot-MPL-2.0.txt",
            "licenses\fmt-BSD-2-Clause.txt", "licenses\CLD2-Apache-2.0.txt") +
            @($wasmNotices.Keys | ForEach-Object { "licenses\$_" })
        $files = @(Get-ChildItem -LiteralPath $app -Recurse -File | ForEach-Object { $_.FullName.Substring($app.Length + 1) })
        $unexpected = @($files | Where-Object { $_ -notin $expected })
        $missing = @($expected | Where-Object { $_ -notin $files })
        if ($unexpected -or $missing) {
            throw "Unexpected Windows ZIP contents. Extra: $($unexpected -join ', ')  Missing: $($missing -join ', ')"
        }
        foreach ($worker in @("translator-worker.js", "bergamot-translator-worker.js", "bergamot-translator-worker.wasm")) {
            $built = (Get-FileHash -LiteralPath (Join-Path $app "bergamot\$worker")).Hash
            if ($built -ne (Get-FileHash -LiteralPath (Join-Path $package "worker\$worker")).Hash) {
                throw "The built bergamot\$worker is not the checked Bergamot $($bergamot.version) file"
            }
        }
        foreach ($name in @("cld2.js", "cld2.wasm")) {
            if ((Get-FileHash -LiteralPath (Join-Path $app "bergamot\$name")).Hash -ne (Get-FileHash -LiteralPath (Join-Path $cld2 $name)).Hash) {
                throw "The built bergamot\$name is not the checked CLD2 file"
            }
        }
        # The uninstaller keeps any packaged path whose contents the user has since replaced.
        $uninstall = [ordered]@{}
        foreach ($file in $files) {
            if ($file -ne "TinyHonyakuRouter.exe") {
                $uninstall[$file] = (Get-FileHash -LiteralPath (Join-Path $app $file)).Hash.ToLowerInvariant()
            }
        }
        $manifest = "TinyHonyakuRouter.package.json"
        [IO.File]::WriteAllText((Join-Path $app $manifest), ($uninstall | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
        $files += $manifest
        New-ReleaseZip $Destination $app $files
        $expanded = ($files | ForEach-Object { (Get-Item -LiteralPath (Join-Path $app $_)).Length } | Measure-Object -Sum).Sum
        $exe = (Get-Item -LiteralPath (Join-Path $app "TinyHonyakuRouter.exe")).Length
        Write-Host ("Windows ZIP: {0:N0} bytes; expanded {1:N0} bytes in {2} files (exe {3:N0} bytes)" -f
            (Get-Item -LiteralPath $Destination).Length, $expanded, $files.Count, $exe)
    } finally {
        $resolvedWork = (Resolve-Path -LiteralPath $work).Path
        if ([IO.Path]::GetDirectoryName($resolvedWork) -eq $distRoot -and
            [IO.Path]::GetFileName($resolvedWork) -match '^\.win-build-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $resolvedWork -Recurse -Force
        }
    }
}

Set-Location $PSScriptRoot
$versionPath = Join-Path $PSScriptRoot "version.json"
if ($Version) {
    if ($Version -notmatch '^\d+(\.\d+)*$') { throw "Version must look like 1.2.3: $Version" }
    $versionJson = "{`r`n  `"version`": `"$Version`"`r`n}`r`n"
    [IO.File]::WriteAllText($versionPath, $versionJson, [Text.UTF8Encoding]::new($false))
} else {
    $versionJson = [IO.File]::ReadAllText($versionPath)
}
$current = ($versionJson | ConvertFrom-Json).version
if ($current -notmatch '^\d+(?:\.\d+)*(?:[-_.]?(?:alpha|a|beta|b|pre|preview|rc|c)[-_.]?\d*)?$') {
    throw "Invalid version in version.json: $current"
}
# The dictionary bundled with the Windows version (dictionaries\ of the repository and of the ZIP).
$bundledDictionary = "Beat Saber 日本語.json"
# The words of the bundled dictionary an update replaces in the user's copy (one per line; BundledDictionary.MergeNewKeys).
$bundledOverwrite = "Beat Saber 日本語.overwrite.txt"
$bundledWords = (Get-Content -LiteralPath (Join-Path $PSScriptRoot "dictionaries\$bundledDictionary") -Raw -Encoding UTF8 | ConvertFrom-Json).PSObject.Properties.Name
$unknownWords = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot "dictionaries\$bundledOverwrite") -Encoding UTF8 |
    ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith("#") } | Where-Object { $bundledWords -cnotcontains $_ })
if ($unknownWords) { throw "Words in $bundledOverwrite are not in ${bundledDictionary}: $($unknownWords -join ', ')" }
$dist = if ($OutputDir) { $OutputDir } else { Join-Path $PSScriptRoot "dist" }
New-Item -ItemType Directory -Force $dist | Out-Null
$dist = (Resolve-Path -LiteralPath $dist).Path  # .NET resolves relative paths against the process folder
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
New-WindowsRelease (Join-Path $dist "Windows-TinyHonyakuRouter-$current.zip") $current
