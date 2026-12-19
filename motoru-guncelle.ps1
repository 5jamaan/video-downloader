$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$headers = @{ 'User-Agent' = 'VideoIndirici-Windows'; 'Accept' = 'application/vnd.github+json' }
$release = Invoke-RestMethod -Uri 'https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest' -Headers $headers -TimeoutSec 30
$architecture = $env:PROCESSOR_ARCHITEW6432
if (-not $architecture) { $architecture = $env:PROCESSOR_ARCHITECTURE }
$assetName = switch ($architecture) {
    'ARM64' { 'yt-dlp_arm64.exe' }
    'x86' { 'yt-dlp_x86.exe' }
    default { 'yt-dlp.exe' }
}
$asset = $release.assets | Where-Object name -eq $assetName | Select-Object -First 1
if (-not $asset -or $asset.digest -notmatch '^sha256:([a-fA-F0-9]{64})$' -or
    $asset.browser_download_url -notlike 'https://github.com/yt-dlp/yt-dlp/releases/download/*') {
    throw 'Resmî yt-dlp dosyası veya SHA-256 doğrulama değeri bulunamadı.'
}
$expectedHash = $Matches[1]
$tools = Join-Path $PSScriptRoot 'dist\tools'
New-Item -ItemType Directory -Path $tools -Force | Out-Null
$destination = Join-Path $tools 'yt-dlp.exe'
$temporary = Join-Path $tools ([Guid]::NewGuid().ToString() + '.download')
try {
    Invoke-WebRequest -UseBasicParsing -Uri $asset.browser_download_url -Headers @{ 'User-Agent' = 'VideoIndirici-Windows' } -OutFile $temporary -TimeoutSec 120
    if ((Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash -ne $expectedHash) {
        throw 'İndirilen yt-dlp dosyasının SHA-256 değeri eşleşmedi.'
    }
    if (Test-Path -LiteralPath $destination) {
        [IO.File]::Replace($temporary, $destination, $null)
    } else {
        [IO.File]::Move($temporary, $destination)
    }
    "yt-dlp $($release.tag_name) hazır. $destination"
} finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
}
