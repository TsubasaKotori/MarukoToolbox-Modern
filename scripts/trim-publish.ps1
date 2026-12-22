param(
    [Parameter(Mandatory = $true)][string]$Dir
)
$ErrorActionPreference = 'Stop'

# Safety guard: refuse to touch arbitrary folders, drive roots, system directories, or source roots.
if (-not (Test-Path -LiteralPath $Dir -PathType Container)) {
    throw "trim-publish: target directory does not exist: $Dir"
}

$root = (Resolve-Path -LiteralPath $Dir).Path.TrimEnd('\')
$driveRoot = [System.IO.Path]::GetPathRoot($root).TrimEnd('\')
if ($root -eq $driveRoot) {
    throw "trim-publish: refusing to run on drive root: $root"
}
if (Test-Path -LiteralPath (Join-Path $root 'MarukoToolbox.csproj')) {
    throw "trim-publish: refusing to run on repository source root: $root"
}
if (-not (Test-Path -LiteralPath (Join-Path $root 'MarukoToolbox.exe') -PathType Leaf)) {
    throw "trim-publish: refusing to run — MarukoToolbox.exe not found in $root"
}

# Shrink the publish folder:
#   1) drop debug symbols
#   2) keep only the Simplified Chinese satellite resources (English lives in the neutral resources.pri)
#   3) drop extra locale folders shipped by Windows App SDK
$keepDirs = @('Assets', 'licenses', 'zh-CN', 'en-us', 'Microsoft.UI.Xaml', 'NpuDetect', 'runtimes', 'tools')
$keepPri = 'resources.language-zh-hans.pri'

$removedFiles = 0
$removedDirs = 0

Get-ChildItem -LiteralPath $root -Recurse -File -Filter *.pdb | ForEach-Object {
    Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
    $removedFiles++
}

Get-ChildItem -LiteralPath $root -File -Filter 'resources.language-*.pri' |
    Where-Object { $_.Name -ne $keepPri } |
    ForEach-Object {
        Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
        $removedFiles++
    }

Get-ChildItem -LiteralPath $root -Directory | ForEach-Object {
    if ($keepDirs -notcontains $_.Name) {
        Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
        $removedDirs++
    }
}

$files = (Get-ChildItem -LiteralPath $root -Recurse -File | Measure-Object).Count
Write-Host "trim: removed $removedFiles files / $removedDirs dirs, left $files files"
