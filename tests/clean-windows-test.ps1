$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

function Wait-Until {
    param([string]$Description, [int]$Seconds, [scriptblock]$Probe)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $result = & $Probe
        if ($result) {
            Write-Host ('PASS {0} ({1:N1}s)' -f $Description, $timer.Elapsed.TotalSeconds)
            return $result
        }
        Start-Sleep -Seconds 1
    } while ($timer.Elapsed.TotalSeconds -lt $Seconds)
    throw "Timed out waiting for $Description."
}

function Find-Control {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Name)
    $match = New-Object System.Windows.Automation.PropertyCondition (
        [System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $match)
}

function Find-EditableValue {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Value)
    $match = New-Object System.Windows.Automation.PropertyCondition (
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Edit)
    foreach ($candidate in $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $match)) {
        $pattern = $null
        if ($candidate.Current.IsEnabled -and !$candidate.Current.IsOffscreen -and
            $candidate.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern) -and
            !$pattern.Current.IsReadOnly -and $pattern.Current.Value -eq $Value) {
            $candidate
        }
    }
}

function Find-ReviewButton {
    param([System.Windows.Automation.AutomationElement]$Main, [int]$ProcessId)
    $button = Find-Control $Main 'Approve and start'
    if ($button) { return $button }
    $match = New-Object System.Windows.Automation.PropertyCondition (
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    $desktop = [System.Windows.Automation.AutomationElement]::RootElement
    foreach ($window in $desktop.FindAll([System.Windows.Automation.TreeScope]::Children, $match)) {
        $button = Find-Control $window 'Approve and start'
        if ($button) { return $button }
    }
}

function Set-ControlValue {
    param([System.Windows.Automation.AutomationElement]$Element, [string]$Value)
    $pattern = $Element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($Value)
    if ($pattern.Current.Value -ne $Value) { throw 'The value did not reach the application control.' }
}

function Invoke-Button {
    param([System.Windows.Automation.AutomationElement]$Element)
    $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

$os = Get-CimInstance Win32_OperatingSystem
Write-Host "$($os.Caption), build $($os.BuildNumber), runner image $env:ImageVersion"
$appDir = Join-Path $env:LOCALAPPDATA 'Programs\Video Downloader'
$profileDir = Join-Path $env:LOCALAPPDATA 'VideoIndirici'
if ((Test-Path -LiteralPath $appDir) -or (Test-Path -LiteralPath $profileDir)) {
    throw 'The Windows user already has an installation or application profile.'
}
Write-Host 'PASS fresh installation directory and application profile'

$work = Join-Path $env:RUNNER_TEMP 'video-downloader-clean-test'
$destination = Join-Path $work 'downloads'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
$installer = Join-Path $work 'VideoDownloader-1.5.0-Setup.exe'
$installLog = Join-Path $work 'install.log'
$installerUrl = 'https://github.com/5jamaan/video-downloader/releases/download/v1.5.0-beta/VideoDownloader-1.5.0-Setup.exe'
Invoke-WebRequest -UseBasicParsing -Uri $installerUrl -OutFile $installer -TimeoutSec 60
if ((Get-FileHash -LiteralPath $installer).Hash -ne '476e9caeabc7ff3a3bdd0e6333b2df0a81ba5a5f2e677377baa2e8784b195692') {
    throw 'The installer does not match the published beta checksum.'
}
Write-Host 'PASS downloaded release installer SHA-256'

$fixture = Join-Path $PSScriptRoot 'fixtures'
$expected = (Get-FileHash -LiteralPath (Join-Path $fixture 'first-download.mp4')).Hash
$python = (Get-Command python.exe -CommandType Application | Select-Object -First 1).Source
$url = 'http://127.0.0.1:18769/first-download.mp4'
$server = $null
$app = $null
$main = $null
try {
    $setup = Start-Process -FilePath $installer -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/LANG=english',
        ('/LOG="' + $installLog + '"')) -Wait -PassThru
    $exe = Join-Path $appDir 'VideoIndirici.exe'
    if ($setup.ExitCode -ne 0 -or !(Test-Path -LiteralPath $exe) -or !(Test-Path -LiteralPath (Join-Path $appDir 'browser-extension\manifest.json'))) {
        throw "The published installer failed (exit $($setup.ExitCode))."
    }
    if (Test-Path -LiteralPath (Join-Path $appDir 'tools')) { throw 'The installer unexpectedly bundled media tools.' }
    Write-Host 'PASS Windows install to its default per-user directory'

    $server = Start-Process -FilePath $python -ArgumentList @('-m','http.server','18769','--bind','127.0.0.1',
        '--directory', ('"' + $fixture + '"')) -PassThru
    $null = Wait-Until 'local media fixture is reachable' 20 {
        try { (Invoke-WebRequest -Method Head -Uri $url -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 }
        catch { $false }
    }

    $oldPath = $env:Path
    try {
        $env:Path = "$env:WINDIR\System32;$env:WINDIR"
        $app = Start-Process -FilePath $exe -PassThru
    } finally { $env:Path = $oldPath }

    $main = Wait-Until 'desktop window opens' 45 {
        $app.Refresh()
        if ($app.HasExited) { throw "The desktop app exited with code $($app.ExitCode)." }
        if ($app.MainWindowHandle -ne 0) {
            [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        }
    }
    $defaultFolder = Join-Path $env:USERPROFILE 'Downloads'
    $folder = Wait-Until 'download folder field is accessible' 20 {
        $named = Find-Control $main 'Download folder'
        if ($named) { $named } else { Find-EditableValue $main $defaultFolder | Select-Object -First 1 }
    }
    Set-ControlValue $folder $destination
    $links = Wait-Until 'video links field is accessible' 20 {
        $named = Find-Control $main 'Video links'
        if ($named) { $named } else { Find-EditableValue $main '' | Select-Object -First 1 }
    }
    Set-ControlValue $links $url
    $review = Wait-Until 'startup tool check enables link review' 840 {
        $control = Find-Control $main 'Review links'
        if ($control -and $control.Current.IsEnabled) { $control }
    }
    $ytDlp = Join-Path $appDir 'tools\yt-dlp.exe'
    if (!(Test-Path -LiteralPath $ytDlp)) { throw 'Startup did not install a managed yt-dlp.' }
    $engineVersion = & $ytDlp --version
    if ($LASTEXITCODE) { throw 'Managed yt-dlp failed to run.' }
    Write-Host "PASS managed yt-dlp $engineVersion"
    $ffmpeg = Get-ChildItem -LiteralPath (Join-Path $appDir 'tools') -Filter 'ffmpeg.exe' -Recurse | Select-Object -First 1
    $ffprobe = Get-ChildItem -LiteralPath (Join-Path $appDir 'tools') -Filter 'ffprobe.exe' -Recurse | Select-Object -First 1
    if ($ffmpeg -and $ffprobe) {
        Write-Host "PASS managed FFmpeg and ffprobe $($ffmpeg.Directory.Name)"
    } else {
        Write-Warning 'The first-run check did not provision both optional FFmpeg tools.'
    }

    Invoke-Button $review
    $approve = Wait-Until 'review dialog opens' 40 { Find-ReviewButton $main $app.Id }
    $parent = [System.Windows.Automation.TreeWalker]::RawViewWalker.GetParent($approve)
    while ($parent -and $parent.Current.ControlType -ne [System.Windows.Automation.ControlType]::Window) {
        $parent = [System.Windows.Automation.TreeWalker]::RawViewWalker.GetParent($parent)
    }
    if (!$parent -or !(Find-EditableValue $parent $destination)) {
        throw 'The review screen did not carry over the selected destination.'
    }
    Invoke-Button $approve

    $queuePath = Join-Path $profileDir 'kuyruk.json'
    $job = Wait-Until 'first download is recorded as complete' 150 {
        if (!(Test-Path -LiteralPath $queuePath)) { return }
        try { $queue = Get-Content -LiteralPath $queuePath -Raw | ConvertFrom-Json }
        catch [System.IO.IOException] { return }
        $current = $queue.Jobs | Where-Object Address -eq $url | Select-Object -First 1
        if ($current.State -eq 'Failed') { throw "The first download failed: $($current.Status)" }
        if ($current.State -eq 'Complete' -and @($current.Files).Count -eq 1) { $current }
    }
    $file = Get-Item -LiteralPath $job.Files[0]
    if ($file.DirectoryName -ne $destination -or (Get-FileHash -LiteralPath $file.FullName).Hash -ne $expected) {
        throw 'The downloaded file did not match the original video and selected folder.'
    }
    Write-Host "PASS first download $($file.Name) matches the fixture SHA-256"
} catch {
    if (Test-Path -LiteralPath $installLog) { Get-Content -LiteralPath $installLog -Tail 15 }
    if ($main) {
        $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
            ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -First 70
    }
    throw
} finally {
    if ($app -and !$app.HasExited) {
        $null = $app.CloseMainWindow()
        if (!$app.WaitForExit(5000)) { Stop-Process -Id $app.Id -Force }
    }
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id }
}
