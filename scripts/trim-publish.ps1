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
    throw "trim-publish: refusing to run - MarukoToolbox.exe not found in $root"
}

# Shrink the publish folder:
#   1) drop debug symbols
#   2) keep only the Simplified Chinese satellite resources (English lives in the neutral resources.pri)
#   3) drop extra locale folders shipped by Windows App SDK
#   4) drop raw framework PRI files already merged into resources.pri
$keepLocales = @('zh-CN', 'zh-Hans', 'en-us')
$keepPri = 'resources.language-zh-hans.pri'

$removedFiles = 0
$removedDirs = 0

Get-ChildItem -LiteralPath $root -Recurse -File -Filter *.pdb | ForEach-Object {
    if ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
        Write-Warning "trim-publish: skipping reparse point: $($_.FullName)"
        return
    }
    Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
    if (-not (Test-Path -LiteralPath $_.FullName)) {
        $removedFiles++
    }
}

Get-ChildItem -LiteralPath $root -File -Filter 'resources.language-*.pri' |
    Where-Object { $_.Name -ne $keepPri } |
    ForEach-Object {
        if ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
            Write-Warning "trim-publish: skipping reparse point: $($_.FullName)"
            return
        }
        Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
        if (-not (Test-Path -LiteralPath $_.FullName)) {
            $removedFiles++
        }
    }

$mergedPri = Join-Path $root 'resources.pri'
if ((Test-Path -LiteralPath $mergedPri -PathType Leaf) -and (Get-Item -LiteralPath $mergedPri).Length -gt 0) {
    foreach ($rawPri in @('Microsoft.UI.Xaml.Controls.pri', 'Microsoft.UI.pri', 'Microsoft.WindowsAppRuntime.pri')) {
        $p = Join-Path $root $rawPri
        if (Test-Path -LiteralPath $p -PathType Leaf) {
            $item = Get-Item -LiteralPath $p -Force
            if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
                Write-Warning "trim-publish: skipping reparse point: $p"
                continue
            }
            Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue
            if (-not (Test-Path -LiteralPath $p)) {
                $removedFiles++
            }
        }
    }
}

Get-ChildItem -LiteralPath $root -Directory | ForEach-Object {
    # Remove only unused BCP-47 locale satellite directories so Assets, Microsoft.UI.Xaml, tools, runtimes, etc. stay untouched.
    if (($_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]{2,8})+$') -and ($keepLocales -notcontains $_.Name)) {
        if ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
            Write-Warning "trim-publish: skipping reparse point directory: $($_.FullName)"
            return
        }
        Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
        if (-not (Test-Path -LiteralPath $_.FullName)) {
            $removedDirs++
        }
    }
}

$files = (Get-ChildItem -LiteralPath $root -Recurse -File | Measure-Object).Count
Write-Host "trim: removed $removedFiles files / $removedDirs dirs, left $files files"
