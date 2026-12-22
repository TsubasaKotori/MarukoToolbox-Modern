param(
    [Parameter(Mandatory = $true)][string]$Dir
)

# Shrink the publish folder:
#   1) drop debug symbols
#   2) keep only the Simplified Chinese satellite resources (English lives in the neutral resources.pri)
#   3) drop the extra locale folders shipped by the Windows App SDK
$keepDirs = @('Assets', 'licenses', 'zh-CN', 'en-us', 'Microsoft.UI.Xaml', 'NpuDetect', 'runtimes')
$keepPri = 'resources.language-zh-hans.pri'

$root = (Resolve-Path $Dir).Path.TrimEnd('\')
$removedFiles = 0
$removedDirs = 0

Get-ChildItem -Path $root -Recurse -File -Filter *.pdb | ForEach-Object {
    Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue
    $removedFiles++
}

Get-ChildItem -Path $root -File -Filter 'resources.language-*.pri' |
    Where-Object { $_.Name -ne $keepPri } |
    ForEach-Object {
        Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue
        $removedFiles++
    }

Get-ChildItem -Path $root -Directory | ForEach-Object {
    if ($keepDirs -notcontains $_.Name) {
        Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
        $removedDirs++
    }
}

$files = (Get-ChildItem -Path $root -Recurse -File | Measure-Object).Count
Write-Host "trim: removed $removedFiles files / $removedDirs dirs, left $files files"
