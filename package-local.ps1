param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist\release-candidate'),
    [string]$InnoCompiler
)

$ErrorActionPreference = 'Stop'
$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $out | Out-Null
$extension = Join-Path $PSScriptRoot 'browser-extension'
$version = (Get-Content -Raw -LiteralPath (Join-Path $extension 'manifest.json') | ConvertFrom-Json).version
$stem = "VideoDownloader-$version"
$stage = Join-Path $out ($stem + '-portable')
if (Test-Path -LiteralPath $stage) {
    throw "The staging folder already exists. Use a fresh -OutputDirectory to build a new candidate."
}
New-Item -ItemType Directory -Path $stage | Out-Null
& (Join-Path $PSScriptRoot 'derle.ps1') -OutputDirectory $stage | Out-Host
Copy-Item -LiteralPath $extension -Destination (Join-Path $stage 'browser-extension') -Recurse
$docs = 'README.md', 'README.tr.md', 'THIRD_PARTY_NOTICES.md', 'PRIVACY.md', 'LICENSE', 'CHANGELOG.md'
foreach ($file in $docs) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $stage
}
Compress-Archive -LiteralPath $stage -DestinationPath (Join-Path $out ($stem + '-Portable.zip'))

$source = Join-Path $out ($stem + '-source')
New-Item -ItemType Directory -Path $source | Out-Null
$sourceItems = 'src', 'browser-host', 'browser-extension', 'assets', 'locales', 'installer', 'tests',
    'CONTRIBUTING.md', 'derle.ps1', 'browser-setup.ps1', 'motoru-guncelle.ps1', 'package-local.ps1', '.gitignore'
foreach ($item in $sourceItems + $docs) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $item) -Destination $source -Recurse
}
Compress-Archive -LiteralPath $source -DestinationPath (Join-Path $out ($stem + '-Source.zip'))

if ($InnoCompiler) {
    & $InnoCompiler "/DStage=$stage" "/DProductVersion=$version" "/O$out" (Join-Path $PSScriptRoot 'installer\VideoDownloader.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Windows setup compilation failed.' }
}
Get-ChildItem -LiteralPath $out -File |
    Where-Object { $_.Extension -in '.zip', '.exe' } |
    Sort-Object Name |
    ForEach-Object { "$( (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant() )  $($_.Name)" } |
    Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Encoding ascii
Write-Output $out
