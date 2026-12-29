param(
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string]$MakePri,
    [string]$ManifestPath,
    [string[]]$FrameworkPriSearchDirs = @(),
    [switch]$IncludeAssets,
    [switch]$SinglePackage
)
$ErrorActionPreference = 'Stop'

# Merge the app's compiled XAML (.xbf) with the WinUI framework resource maps (and MSIX assets
# when packaging) into resources.pri. Without the framework maps merged in, XamlControlsResources
# throws a stowed exception at startup.
$app = (Resolve-Path -LiteralPath $AppDir).Path
if (-not (Test-Path -LiteralPath $MakePri -PathType Leaf)) { throw "makepri.exe not found: $MakePri" }

$id = [guid]::NewGuid().ToString('N')
$stage = Join-Path $env:TEMP ("maruko-pri-" + $id)
$cfg = Join-Path $env:TEMP ("maruko-priconfig-" + $id + ".xml")
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {
    Get-ChildItem -LiteralPath $app -Filter *.xbf -File | Copy-Item -Destination $stage -Force

    $searchDirs = @($app) + @($FrameworkPriSearchDirs | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Container) })
    foreach ($pri in @('Microsoft.UI.Xaml.Controls.pri', 'Microsoft.UI.pri', 'Microsoft.WindowsAppRuntime.pri')) {
        $found = $null
        foreach ($dir in $searchDirs) {
            $candidate = Join-Path $dir $pri
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                $found = $candidate
                break
            }
        }
        if ($found) {
            Copy-Item -LiteralPath $found -Destination $stage -Force
        }
        else {
            throw "Required WinUI framework PRI not found: $pri (searched: $($searchDirs -join '; '))"
        }
    }

    if ($IncludeAssets) {
        $srcAssets = Join-Path $app 'Assets'
        if (Test-Path -LiteralPath $srcAssets -PathType Container) {
            $dstAssets = Join-Path $stage 'Assets'
            New-Item -ItemType Directory -Path $dstAssets -Force | Out-Null
            Get-ChildItem -LiteralPath $srcAssets -Filter *.png -File | Copy-Item -Destination $dstAssets -Force
        }
    }

    $out = Join-Path $app 'resources.pri'
    $dq = if ($ManifestPath) { 'zh-CN' } else { 'en-US' }
    $prevEap = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $priOut = & $MakePri createconfig /cf $cfg /dq $dq /o 2>&1
    }
    finally {
        $ErrorActionPreference = $prevEap
    }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $cfg -PathType Leaf)) {
        $detail = ($priOut | Out-String).Trim()
        $msg = "makepri createconfig failed with exit code $LASTEXITCODE"
        if ($detail) { $msg += "`n$detail" }
        throw $msg
    }

    if ($SinglePackage) {
        # Strip <packaging> auto-split rules so all scales, unplated variants, and languages stay in one resources.pri.
        [xml]$cfgXml = Get-Content -LiteralPath $cfg -Raw -Encoding UTF8
        $packagingNode = $cfgXml.SelectSingleNode('/resources/packaging')
        if ($null -ne $packagingNode -and $null -ne $packagingNode.ParentNode) {
            [void]$packagingNode.ParentNode.RemoveChild($packagingNode)
            $cfgXml.Save($cfg)
        }
    }

    $newArgs = @('new', '/pr', $stage, '/cf', $cfg, '/of', $out, '/o')
    if ($ManifestPath) {
        $resolvedManifest = (Resolve-Path -LiteralPath $ManifestPath).Path
        $newArgs += @('/mn', $resolvedManifest)
    }
    else {
        $newArgs += @('/in', 'Application')
    }

    $prevEap = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $priOut = & $MakePri @newArgs 2>&1
    }
    finally {
        $ErrorActionPreference = $prevEap
    }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $out -PathType Leaf)) {
        $detail = ($priOut | Out-String).Trim()
        $msg = "makepri new failed with exit code $LASTEXITCODE"
        if ($detail) { $msg += "`n$detail" }
        throw $msg
    }
    Write-Host ("resources.pri {0:N0} bytes" -f (Get-Item -LiteralPath $out).Length)
}
finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $cfg -Force -ErrorAction SilentlyContinue
}
