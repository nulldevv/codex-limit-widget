$ErrorActionPreference = 'Stop'

$frameworkName = if ([Environment]::Is64BitOperatingSystem) { 'Framework64' } else { 'Framework' }
$frameworkPath = Join-Path $env:WINDIR "Microsoft.NET\$frameworkName\v4.0.30319"
$compilerPath = Join-Path $frameworkPath 'csc.exe'
$visualBasicPath = Join-Path $frameworkPath 'Microsoft.VisualBasic.dll'
$sources = @('CodexLimitWidget.cs', 'ConnectionDialog.cs', 'Providers.cs', 'ClaudeStatus.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$iconPath = Join-Path $PSScriptRoot 'assets\codex-limits.ico'
$distPath = Join-Path $PSScriptRoot 'dist'
$exePath = Join-Path $distPath 'CodexLimitWidget.exe'

New-Item -ItemType Directory -Path $distPath -Force | Out-Null
& $compilerPath /nologo /target:winexe /optimize+ /codepage:65001 `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
    /reference:System.Net.Http.dll /reference:System.Security.dll `
    "/reference:$visualBasicPath" "/win32icon:$iconPath" "/out:$exePath" $sources
if ($LASTEXITCODE -ne 0) {
    throw "Widget build failed with exit code $LASTEXITCODE."
}

Get-Item -LiteralPath $exePath
