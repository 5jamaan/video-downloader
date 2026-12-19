param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'Windows .NET Framework C# derleyicisi bulunamadı.'
}

$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $out | Out-Null
$sources = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' |
    ForEach-Object FullName
$exe = Join-Path $out 'VideoIndirici.exe'
$icon = Join-Path $PSScriptRoot 'assets\video-indirici.ico'
$catalog = Join-Path $PSScriptRoot 'locales\tr.json'
& $compiler /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 "/out:$exe" "/win32icon:$icon" `
    "/resource:$catalog,VideoIndirici.tr.json" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll $sources
if ($LASTEXITCODE -ne 0) { throw 'Derleme başarısız.' }
$bridge = Join-Path $out 'VideoIndirici.Tarayici.exe'
& $compiler /nologo /target:exe /platform:anycpu /optimize+ /codepage:65001 "/out:$bridge" `
    "/resource:$catalog,VideoIndirici.tr.json" /reference:System.Web.Extensions.dll (Join-Path $PSScriptRoot 'src\BrowserProtocol.cs') (Join-Path $PSScriptRoot 'src\Ui.cs') `
    (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'browser-host') -Filter '*.cs' | ForEach-Object FullName)
if ($LASTEXITCODE -ne 0) { throw 'Tarayıcı bağlantısı derlenemedi.' }
Get-Item -LiteralPath $exe | Select-Object -ExpandProperty FullName
