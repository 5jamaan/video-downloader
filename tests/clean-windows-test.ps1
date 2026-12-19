$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class WinFormsFields
{
    private delegate bool EnumProc(IntPtr window, IntPtr context);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr context);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr context);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")]
    private static extern int GetDlgCtrlID(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern IntPtr ReadMessage(IntPtr window, uint message, IntPtr size, StringBuilder buffer, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern IntPtr WriteMessage(IntPtr window, uint message, IntPtr unused, string text, uint flags, uint timeout, out IntPtr result);

    private static string Read(IntPtr window)
    {
        var buffer = new StringBuilder(4096);
        IntPtr result;
        if (ReadMessage(window, 0x000D, (IntPtr)buffer.Capacity, buffer, 2, 2000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("The edit control did not respond to WM_GETTEXT.");
        return buffer.ToString();
    }

    public static IntPtr Find(IntPtr parent, string value, bool multiline)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(parent, delegate(IntPtr window, IntPtr context) {
            if (!IsWindowVisible(window))
                return true;
            var name = new StringBuilder(128);
            GetClassName(window, name, name.Capacity);
            string className = name.ToString();
            if (className != "Edit" && !className.StartsWith("WindowsForms10.EDIT.", StringComparison.Ordinal))
                return true;
            int style = GetWindowLong(window, -16);
            if ((style & 0x800) != 0 || ((style & 4) != 0) != multiline || Read(window) != value)
                return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static void Set(IntPtr window, string value)
    {
        IntPtr result;
        if (WriteMessage(window, 0x000C, IntPtr.Zero, value, 2, 2000, out result) == IntPtr.Zero ||
            result == IntPtr.Zero || Read(window) != value)
            throw new InvalidOperationException("The value did not reach the WinForms edit control.");
    }

    public static IntPtr FindWindow(int processId, string caption)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr window, IntPtr context) {
            int owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != processId || !IsWindowVisible(window) || Read(window) != caption)
                return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static IntPtr FindButton(IntPtr parent, string caption)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(parent, delegate(IntPtr window, IntPtr context) {
            if (!IsWindowVisible(window) || Read(window) != caption)
                return true;
            if (IsWindowEnabled(window))
                found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static void Click(IntPtr button)
    {
        // BN_CLICKED is the same command notification the native button sends to its parent.
        if (!IsWindowEnabled(button) ||
            !PostMessage(GetParent(button), 0x0111, (IntPtr)(GetDlgCtrlID(button) & 0xFFFF), button))
            throw new InvalidOperationException("Could not invoke the application button.");
    }
}
'@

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
        $edit = [WinFormsFields]::Find($app.MainWindowHandle, $defaultFolder, $false)
        if ($edit -ne [IntPtr]::Zero) { $edit }
    }
    [WinFormsFields]::Set($folder, $destination)
    $links = Wait-Until 'video links field is accessible' 20 {
        $edit = [WinFormsFields]::Find($app.MainWindowHandle, '', $true)
        if ($edit -ne [IntPtr]::Zero) { $edit }
    }
    [WinFormsFields]::Set($links, $url)
    $review = Wait-Until 'startup tool check enables link review' 840 {
        $button = [WinFormsFields]::FindButton($app.MainWindowHandle, 'Review links')
        if ($button -ne [IntPtr]::Zero) { $button }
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

    [WinFormsFields]::Click($review)
    $reviewWindow = Wait-Until 'review dialog opens' 40 {
        $window = [WinFormsFields]::FindWindow($app.Id, 'Approve download')
        if ($window -ne [IntPtr]::Zero) { $window }
    }
    if ([WinFormsFields]::Find($reviewWindow, $destination, $false) -eq [IntPtr]::Zero) {
        throw 'The review screen did not carry over the selected destination.'
    }
    $approve = Wait-Until 'approve and start button is ready' 30 {
        $button = [WinFormsFields]::FindButton($reviewWindow, 'Approve and start')
        if ($button -ne [IntPtr]::Zero) { $button }
    }
    [WinFormsFields]::Click($approve)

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
