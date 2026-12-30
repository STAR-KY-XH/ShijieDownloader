param([string]$LauncherOut = '')
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($env:WINDIR)) {
    throw 'This build requires Windows and the 64-bit .NET Framework compiler.'
}
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) {
    throw ('Compiler not found: ' + $csc + '. Verify the Windows .NET Framework installation.')
}
$proj = Split-Path -Parent $MyInvocation.MyCommand.Path
$icon = Join-Path $proj 'icon.ico'
$manifest = Join-Path $proj 'app.manifest'

# --- main app ---
$out = Join-Path $proj 'Shijie.exe'
$wv2Core = Join-Path $proj 'wv2\Microsoft.Web.WebView2.Core.dll'
$wv2Win = Join-Path $proj 'wv2\Microsoft.Web.WebView2.WinForms.dll'
$repo = Split-Path -Parent $proj
$sourceLicense = Join-Path $repo 'LICENSE'
$sourceNotices = Join-Path $repo 'THIRD_PARTY_NOTICES.md'
$requiredInputs = @(
    $icon
    $manifest
    (Join-Path $proj 'Program.cs')
    $wv2Core
    $wv2Win
    (Join-Path $proj 'wv2\x64\WebView2Loader.dll')
    (Join-Path $proj 'wv2\x86\WebView2Loader.dll')
    $sourceLicense
    $sourceNotices
)
foreach ($required in $requiredInputs) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw ('Missing required build file: ' + $required)
    }
}
& $csc /nologo /target:winexe /platform:anycpu /optimize+ "/out:$out" `
    /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    /reference:System.Web.Extensions.dll "/reference:$wv2Core" "/reference:$wv2Win" `
    "/win32icon:$icon" "/win32manifest:$manifest" `
    (Join-Path $proj 'Program.cs')
if ($LASTEXITCODE -ne 0) { throw "build failed: Program.cs, exit $LASTEXITCODE" }
Write-Host "OK: $out"

# --- webview2: managed dlls must sit next to the exe or the app dies at runtime ---
Copy-Item -Force $wv2Core (Join-Path $proj 'Microsoft.Web.WebView2.Core.dll')
Copy-Item -Force $wv2Win (Join-Path $proj 'Microsoft.Web.WebView2.WinForms.dll')
# --- webview2 native loader: x64 copy next to exe, plus per-arch folders ---
Copy-Item -Force (Join-Path $proj 'wv2\x64\WebView2Loader.dll') (Join-Path $proj 'WebView2Loader.dll')
foreach ($arch in 'x64','x86') {
    New-Item -ItemType Directory -Force -Path (Join-Path $proj $arch) | Out-Null
    Copy-Item -Force (Join-Path $proj "wv2\$arch\WebView2Loader.dll") (Join-Path $proj "$arch\WebView2Loader.dll")
}

# --- launcher (single instance) ---
# NOTE: keep this file pure-ASCII; the launcher name is built from char codes so that
# powershell.exe (ANSI code page) reads it correctly.
if ([string]::IsNullOrEmpty($LauncherOut)) {
    $codes = 0x89C6, 0x754C, 0x4E0B, 0x8F7D, 0x5668
    $name = -join ($codes | ForEach-Object { [char]$_ })
    $LauncherOut = Join-Path (Split-Path -Parent $proj) ($name + '.exe')
}
$launcherSrc = Join-Path $proj 'Launcher.cs'
if (Test-Path -LiteralPath $launcherSrc) {
    & $csc /nologo /target:winexe /platform:anycpu /optimize+ "/out:$LauncherOut" `
        /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
        "/win32icon:$icon" "/win32manifest:$manifest" $launcherSrc
    if ($LASTEXITCODE -ne 0) { throw "build failed: Launcher.cs, exit $LASTEXITCODE" }
    Write-Host "OK: $LauncherOut"
}

# Keep project terms alongside the app when it is distributed without the repository root.
# The third-party template is not a completed redistribution notice.
Copy-Item -LiteralPath $sourceLicense -Destination (Join-Path $proj 'LICENSE') -Force
Copy-Item -LiteralPath $sourceNotices -Destination (Join-Path $proj 'THIRD_PARTY_NOTICES.md') -Force
Write-Warning 'Before release, verify third-party versions and redistribution terms, then complete THIRD_PARTY_NOTICES.md.'
