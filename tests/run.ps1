# Windows PowerShell 5.1 or PowerShell 7. Optionally point SecondTempRoot at an
# existing scratch folder on another local disk to exercise cross-drive copies.
param([string]$SecondTempRoot)
$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitOperatingSystem -or [Environment]::OSVersion.Platform -ne 'Win32NT') {
    throw 'These tests require 64-bit Windows with .NET Framework 4.8.'
}
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $fx 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) { throw "Missing $compiler" }
$src = Join-Path (Split-Path -Parent $PSScriptRoot) 'src'
$seed = 'wv-' + [Guid]::NewGuid().ToString('N')
$parents = @([IO.Path]::GetTempPath())
if ($SecondTempRoot) { $parents += $SecondTempRoot }
$scratch = @()
try {
    foreach ($parent in $parents) {
        $folder = Get-Item -LiteralPath $parent
        if (-not ($folder -is [IO.DirectoryInfo]) -or $folder.FullName -notmatch '^[A-Za-z]:\\') {
            throw 'Choose an existing local directory for scratch files.'
        }
        $path = Join-Path $folder.FullName $seed
        if (Test-Path -LiteralPath $path) { throw 'Scratch directory already exists.' }
        $scratch += [IO.Directory]::CreateDirectory($path).FullName
    }
    $exe = Join-Path $scratch[0] 'Checks.exe'
    $other = if ($scratch.Count -gt 1) { $scratch[1] } else { $scratch[0] }

    # Compile a separate entry point. SteamSession.cs is deliberately excluded.
    $names = 'Backup', 'App', 'Browser', 'Covers', 'Dialogs', 'FolderPicker', 'GifPlayer',
             'Jobs', 'Library', 'Paths', 'SteamLocator', 'Transfer', 'Viewer'
    $sources = foreach ($name in $names) { Join-Path $src ($name + '.cs') }
    $sources += Join-Path $PSScriptRoot 'Checks.cs'
    $flags = @('/nologo', '/codepage:65001', '/platform:x64', '/target:exe', '/optimize+',
               '/main:WallVault.Checks', "/out:$exe", "/lib:$fx\WPF",
               "/resource:$(Join-Path $src 'Main.xaml'),Main.xaml",
               '/r:WindowsBase.dll,PresentationCore.dll,PresentationFramework.dll,System.Xaml.dll,System.Core.dll,System.Drawing.dll,System.Xml.dll,System.IO.Compression.dll,System.Runtime.Serialization.dll')
    & $compiler @flags @sources
    if ($LASTEXITCODE -ne 0) { throw 'Self-test compilation failed.' }
    & $exe $other
    if ($LASTEXITCODE -ne 0) { throw 'Self-tests failed.' }
} finally {
    foreach ($path in $scratch) {
        $resolved = (Resolve-Path -LiteralPath $path).ProviderPath
        if ($resolved -ne $path -or [IO.Path]::GetFileName($resolved) -ne $seed) {
            throw 'Unexpected scratch path. Cleanup skipped.'
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
