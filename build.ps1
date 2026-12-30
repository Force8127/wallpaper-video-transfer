#requires -Version 5.1
# Windows x64, .NET Framework 4.8. No NuGet, SDK or Steam installation required.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$fullKey = 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full'
$runtime = Get-ItemProperty -LiteralPath $fullKey -Name Release -ErrorAction SilentlyContinue
if (-not [Environment]::Is64BitOperatingSystem -or -not $runtime -or $runtime.Release -lt 528040 -or
    -not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw '需要 Windows x64、.NET Framework 4.8 或更高版本和自带的 64 位 C# 编译器。'
}

$src = Join-Path $PSScriptRoot 'src'
$quickStart = Join-Path $PSScriptRoot 'QUICKSTART.txt'
$dist = Join-Path $PSScriptRoot 'dist'
$exeName = 'VideoTransfer.exe'
$zipName = 'VideoTransfer-v2.1.0-win-x64.zip'
$hashName = 'SHA256SUMS.txt'
$sources = @(Get-ChildItem -LiteralPath $src -File -Filter '*.cs' | Sort-Object Name |
    ForEach-Object { '.\' + $_.Name })
if (-not $sources.Count) { throw 'src 中没有 C# 源文件。' }

# 先在独立目录编译和打包。只替换三个指定的成品，不清空 dist。
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
[void][System.IO.Directory]::CreateDirectory($dist)
if ((Get-Item -LiteralPath $dist -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'dist 指向了其他目录，请使用仓库中的普通文件夹。'
}
$stage = Join-Path $dist ('.build-' + [Guid]::NewGuid().ToString('N'))
$exe = Join-Path $stage $exeName
$zip = Join-Path $stage $zipName
$hashes = Join-Path $stage $hashName
[void][System.IO.Directory]::CreateDirectory($stage)
try {
    $options = @(
        '/nologo', '/codepage:65001', '/langversion:5', '/target:winexe', '/platform:x64', '/optimize+',
        "/lib:$framework\WPF",
        '/r:PresentationCore.dll,PresentationFramework.dll,WindowsBase.dll,System.Xaml.dll',
        '/r:System.IO.Compression.dll,System.Runtime.Serialization.dll,System.Core.dll,System.Drawing.dll,System.Xml.dll',
        '/win32icon:App.ico', '/resource:Main.xaml,Main.xaml', "/out:$exe"
    )
    Push-Location -LiteralPath $src
    try {
        & $compiler @options @sources
        if ($LASTEXITCODE -ne 0) { throw "C# 编译失败，退出码 $LASTEXITCODE。" }
    } finally {
        Pop-Location
    }

    $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $exe, $exeName)
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $PSScriptRoot 'LICENSE'), 'LICENSE')
        if (Test-Path -LiteralPath $quickStart -PathType Leaf) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $quickStart, 'QUICKSTART.txt')
        }
    } finally {
        $archive.Dispose()
    }
    $checksums = foreach ($path in @($zip, $exe)) {
        $digest = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        $digest + '  ' + [IO.Path]::GetFileName($path)
    }
    [IO.File]::WriteAllLines($hashes, [string[]]$checksums, [Text.Encoding]::ASCII)

    foreach ($name in @($exeName, $zipName, $hashName)) {
        $from = Join-Path $stage $name
        $to = Join-Path $dist $name
        if ([IO.File]::Exists($to)) {
            [IO.File]::Replace($from, $to, [System.Management.Automation.Language.NullString]::Value)
        } else {
            [IO.File]::Move($from, $to)
        }
        Write-Host "已生成 $to"
    }
} finally {
    foreach ($file in @($exe, $zip, $hashes)) {
        if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) }
    }
    [IO.Directory]::Delete($stage, $false)
}
