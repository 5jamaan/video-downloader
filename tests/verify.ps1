$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path (Join-Path $root 'dist') ('test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $out | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$sources = (Get-ChildItem (Join-Path $root 'src') -Filter '*.cs').FullName
$exe = Join-Path $out 'Smoke.exe'
$icon = Join-Path $root 'assets\video-indirici.ico'
$catalog = Join-Path $root 'locales\tr.json'
& $compiler /nologo /target:exe /main:VideoIndirici.Smoke /platform:anycpu /codepage:65001 "/out:$exe" "/win32icon:$icon" `
    "/resource:$catalog,VideoIndirici.tr.json" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll $sources (Join-Path $PSScriptRoot 'Smoke.cs')
if ($LASTEXITCODE) { throw 'Desktop smoke test compilation failed.' }
& $exe
if ($LASTEXITCODE) { throw 'Desktop smoke test failed.' }
foreach ($file in (Get-ChildItem (Join-Path $root 'browser-extension') -Filter '*.js')) {
    & node.exe --check $file.FullName
    if ($LASTEXITCODE) { throw "Extension syntax check failed: $($file.Name)" }
}
& node.exe (Join-Path $PSScriptRoot 'extension-smoke.cjs')
if ($LASTEXITCODE) { throw 'Extension smoke test failed.' }
