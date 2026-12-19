param([switch]$Kaldir)

$ErrorActionPreference = 'Stop'
$hostName = 'com.videoindirici.brave'
$registryPaths = @(
    ('HKCU:\Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\' + $hostName)
    ('HKCU:\Software\Google\Chrome\NativeMessagingHosts\' + $hostName)
)
$manifestPath = Join-Path $PSScriptRoot ('dist\' + $hostName + '.json')

if ($Kaldir) {
    foreach ($registryPath in $registryPaths) {
        $current = Get-Item -LiteralPath $registryPath -ErrorAction SilentlyContinue
        if ($current -and $current.GetValue('') -eq $manifestPath) {
            Remove-Item -LiteralPath $registryPath
        }
    }
    if (Test-Path -LiteralPath $manifestPath) {
        Remove-Item -LiteralPath $manifestPath
    }
    'Brave bağlantısı kaldırıldı. Eklentiyi brave://extensions sayfasından kaldırabilirsin.'
    return
}

$appPath = Join-Path $PSScriptRoot 'dist\VideoIndirici.exe'
$bridgePath = Join-Path $PSScriptRoot 'dist\VideoIndirici.Tarayici.exe'
if (-not (Test-Path -LiteralPath $appPath -PathType Leaf) -or
    -not (Test-Path -LiteralPath $bridgePath -PathType Leaf)) {
    & (Join-Path $PSScriptRoot 'derle.ps1') | Out-Null
}
$extensionPath = Join-Path $PSScriptRoot 'brave-eklentisi'
$extension = Get-Content -LiteralPath (Join-Path $extensionPath 'manifest.json') -Raw | ConvertFrom-Json
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $digest = $sha.ComputeHash([Convert]::FromBase64String($extension.key))
} finally {
    $sha.Dispose()
}
$id = -join $(foreach ($value in $digest[0..15]) {
    [char](97 + ($value -shr 4))
    [char](97 + ($value -band 15))
})
$native = @{
    name = $hostName
    description = 'Video Indirici'
    path = $bridgePath
    type = 'stdio'
    allowed_origins = @("chrome-extension://$id/")
}
[IO.File]::WriteAllText($manifestPath, ($native | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
# Brave also uses Chromium’s Chrome-specific fallback key on Windows.
foreach ($registryPath in $registryPaths) {
    $null = New-Item -Path $registryPath -Force
    Set-Item -LiteralPath $registryPath -Value $manifestPath
}
"Brave bağlantısı hazır. Eklenti klasörü: $extensionPath"
