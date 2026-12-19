param(
    [ValidateSet('Chrome', 'Firefox', 'Edge', 'Brave')]
    [string[]]$Browser = @('Chrome', 'Firefox', 'Edge', 'Brave'),
    [Alias('Kaldir')]
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'
$hostName = 'com.videoindirici.desktop'
$appDir = Join-Path $PSScriptRoot 'dist'
$bridge = Join-Path $appDir 'VideoIndirici.Tarayici.exe'
$roots = @{
    Chrome = 'Software\Google\Chrome'
    Firefox = 'Software\Mozilla'
    Edge = 'Software\Microsoft\Edge'
    Brave = 'Software\BraveSoftware\Brave-Browser'
}

if (!$Remove -and !(Test-Path -LiteralPath $bridge -PathType Leaf)) {
    & (Join-Path $PSScriptRoot 'derle.ps1') | Out-Null
}

$extension = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'browser-extension\manifest.json') -Raw | ConvertFrom-Json
$chromeOrigin = 'chrome-extension://odejacbcicodpmmacnbimpkmlhheofoe/'

function Remove-Registration($Path, $Manifest) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($Path, $true)
    if ($key) {
        try {
            if ($key.GetValue('') -ieq $Manifest) { $key.DeleteValue('') }
        } finally { $key.Dispose() }
    }
}

foreach ($name in $Browser) {
    $folder = if ($name -eq 'Firefox') { Join-Path $appDir 'firefox-native' } else { $appDir }
    $manifestPath = Join-Path $folder ($hostName + '.json')
    $registryPath = $roots[$name] + '\NativeMessagingHosts\' + $hostName
    if ($Remove) {
        Remove-Registration $registryPath $manifestPath
        if ($name -ne 'Firefox') {
            $legacy = 'com.videoindirici.brave'
            Remove-Registration ($roots[$name] + '\NativeMessagingHosts\' + $legacy) (Join-Path $appDir ($legacy + '.json'))
        }
        continue
    }

    $manifest = @{ name = $hostName; description = 'Video Downloader'; path = $bridge; type = 'stdio' }
    if ($name -eq 'Firefox') {
        $manifest.allowed_extensions = @($extension.browser_specific_settings.gecko.id)
    } else {
        $manifest.allowed_origins = @($chromeOrigin)
    }
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($registryPath)
    try { $key.SetValue('', $manifestPath) } finally { $key.Dispose() }
    Write-Output "$name connected. Load the extension from browser-extension and test the desktop connection."
}
