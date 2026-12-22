param(
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string]$MakePri
)
$ErrorActionPreference = 'Stop'

# Merge the app's compiled XAML (.xbf) with the WinUI framework resource maps into resources.pri.
# Without the framework maps merged in, XamlControlsResources throws a stowed exception at startup.
$app = (Resolve-Path -LiteralPath $AppDir).Path
if (-not (Test-Path -LiteralPath $MakePri)) { throw "makepri.exe not found: $MakePri" }

$stage = Join-Path $env:TEMP ("maruko-pri-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {
    Get-ChildItem -LiteralPath $app -Filter *.xbf -File | Copy-Item -Destination $stage -Force
    foreach ($pri in @('Microsoft.UI.Xaml.Controls.pri', 'Microsoft.UI.pri')) {
        $src = Join-Path $app $pri
        if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $stage -Force }
    }
    $cfg = Join-Path $stage 'priconfig.xml'
    $out = Join-Path $app 'resources.pri'
    & $MakePri createconfig /cf $cfg /dq en-US /o *> $null
    & $MakePri new /pr $stage /cf $cfg /of $out /in Application /o *> $null
    if (-not (Test-Path -LiteralPath $out)) { throw 'makepri did not produce resources.pri' }
    Write-Host ("resources.pri {0:N0} bytes" -f (Get-Item -LiteralPath $out).Length)
}
finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}
