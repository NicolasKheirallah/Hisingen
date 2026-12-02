param(
    [string] $Command,
    [string[]] $CommandArguments = @(),
    [ValidateRange(0, 1800)]
    [int] $WaitSeconds = 0,
    [switch] $Status
)

$ErrorActionPreference = 'Stop'
if (-not $Status -and [string]::IsNullOrWhiteSpace($Command)) {
    throw 'Specify -Command or use -Status.'
}

$gitDirectory = git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$lockPath = if ($env:HISINGEN_WINDOWS_BUILD_LANE_PATH) {
    [System.IO.Path]::GetFullPath($env:HISINGEN_WINDOWS_BUILD_LANE_PATH)
} else {
    Join-Path $gitDirectory 'hisingen-windows-build-lane.lock'
}
$ownerPath = "$lockPath.owner"
$lockParent = Split-Path -Parent $lockPath
if ($lockParent) { [System.IO.Directory]::CreateDirectory($lockParent) | Out-Null }

function Read-Owner {
    if (-not [System.IO.File]::Exists($ownerPath)) { return $null }
    $fields = @{}
    foreach ($line in [System.IO.File]::ReadAllLines($ownerPath)) {
        $separator = $line.IndexOf('=')
        if ($separator -gt 0) { $fields[$line.Substring(0, $separator)] = $line.Substring($separator + 1) }
    }
    return $fields
}

function Get-ProcessState([string] $processId, [string] $startTicks) {
    if (-not $processId -or $processId -notmatch '^\d+$' -or -not $startTicks -or $startTicks -notmatch '^\d+$') {
        return 'unknown'
    }
    try { $process = Get-Process -Id ([int]$processId) -ErrorAction Stop }
    catch { return 'dead' }
    $actualTicks = $process.StartTime.ToUniversalTime().Ticks
    $expectedTicks = [long]$startTicks
    if ([Math]::Abs($actualTicks - $expectedTicks) -le [TimeSpan]::FromSeconds(2).Ticks) { return 'alive' }
    return 'dead'
}

function Get-OwnerState($owner) {
    if ($null -eq $owner) { return 'free' }
    if (-not $owner.ContainsKey('pid') -or -not $owner.ContainsKey('pidStartTicks') -or -not $owner.ContainsKey('childPid')) {
        return 'unknown'
    }
    $wrapper = Get-ProcessState $owner.pid $owner.pidStartTicks
    $child = if ($owner.childPid -eq 'starting') {
        'unknown'
    } elseif ($owner.childPid -eq 'none') {
        'dead'
    } else {
        Get-ProcessState $owner.childPid $owner.childStartTicks
    }
    if ($wrapper -eq 'alive' -or $child -eq 'alive') { return 'live' }
    if ($wrapper -eq 'unknown' -or $child -eq 'unknown') { return 'unknown' }
    return 'stale'
}

function Write-Owner($owner) {
    $temporary = "$ownerPath.$PID.tmp"
    $lines = foreach ($key in @('pid', 'pidStartTicks', 'childPid', 'childStartTicks', 'token', 'session', 'worktree', 'command', 'startedUtc')) {
        "$key=$($owner[$key])"
    }
    [System.IO.File]::WriteAllLines($temporary, [string[]]$lines, [System.Text.UTF8Encoding]::new($false))
    [System.IO.File]::Move($temporary, $ownerPath, $true)
}

function Show-Owner($owner) {
    if ($null -eq $owner) {
        Write-Output '  (owner record not available)'
        return
    }
    foreach ($key in @('pid', 'childPid', 'session', 'worktree', 'command', 'startedUtc')) {
        if ($owner.ContainsKey($key)) { Write-Output "  ${key}=$($owner[$key])" }
    }
}

function Open-LaneLock {
    try {
        return [System.IO.File]::Open(
            $lockPath, [System.IO.FileMode]::OpenOrCreate,
            [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    }
    catch [System.IO.IOException] { return $null }
}

function Safe-OwnerValue([string] $value) {
    return ($value -replace '[\r\n=]', ' ')
}

if ($Status) {
    $stream = Open-LaneLock
    $owner = Read-Owner
    if ($null -eq $stream) {
        $state = if ($null -eq $owner) { 'live (owner record pending)' } else { Get-OwnerState $owner }
        if ($state -eq 'stale') { $state = 'live (lock held; stale owner record)' }
        Write-Output "build lane: $state claim"
        Show-Owner $owner
    } else {
        try {
            $state = Get-OwnerState $owner
            if ($state -eq 'stale') { Write-Output 'build lane: stale claim (safe to reclaim on next run)' }
            elseif ($state -eq 'unknown') { Write-Output 'build lane: unknown claim (manual process check required)' }
            elseif ($state -eq 'live') { Write-Output 'build lane: orphaned child process (wait for it to exit)' }
            else { Write-Output 'build lane: free' }
            if ($owner) { Show-Owner $owner }
        } finally { $stream.Dispose() }
    }
    exit 0
}

$timer = [System.Diagnostics.Stopwatch]::StartNew()
$session = if ($env:HISINGEN_WINDOWS_BUILD_LANE_SESSION) {
    Safe-OwnerValue $env:HISINGEN_WINDOWS_BUILD_LANE_SESSION
} else {
    Safe-OwnerValue (Split-Path -Leaf (Get-Location).Path)
}
$token = [guid]::NewGuid().ToString('N')
$exitCode = 75
$claimed = $false
$owner = $null
$stream = $null
$childStarted = $false
$commandCompleted = $false

while ($true) {
    $stream = Open-LaneLock
    if ($null -ne $stream) {
        $previous = Read-Owner
        $state = Get-OwnerState $previous
        if ($state -eq 'free' -or $state -eq 'stale') {
            if ($state -eq 'stale') {
                Write-Output 'build lane: reclaiming a claim whose wrapper and command processes are gone'
                [System.IO.File]::Delete($ownerPath)
            }
            $wrapper = [System.Diagnostics.Process]::GetCurrentProcess()
            $owner = @{
                pid = "$PID"
                pidStartTicks = "$($wrapper.StartTime.ToUniversalTime().Ticks)"
                childPid = 'starting'
                childStartTicks = ''
                token = $token
                session = $session
                worktree = Safe-OwnerValue (Get-Location).Path
                command = Safe-OwnerValue $Command
                startedUtc = [DateTimeOffset]::UtcNow.ToString('O')
            }
            Write-Owner $owner
            $claimed = $true
            break
        }

        $stream.Dispose()
        $stream = $null
        $state = if ($state -eq 'unknown') { 'unknown (manual process check required)' } else { 'busy' }
    } else {
        $previous = Read-Owner
        $state = if ($null -eq $previous) { 'busy (owner record pending)' } else { Get-OwnerState $previous }
        if ($state -eq 'stale') { $state = 'busy (lock held by another caller)' }
        if ($state -eq 'unknown') { $state = 'unknown (manual process check required)' }
    }

    $remaining = $WaitSeconds - $timer.Elapsed.TotalSeconds
    if ($remaining -le 0) {
        Write-Error -Message "Build lane is $state." -ErrorAction Continue
        Show-Owner $previous
        exit 75
    }
    Start-Sleep -Milliseconds ([Math]::Min(250, [Math]::Max(1, $remaining * 1000)))
}

try {
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $Command
    $startInfo.WorkingDirectory = (Get-Location).ProviderPath
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    foreach ($argument in $CommandArguments) { [void]$startInfo.ArgumentList.Add($argument) }
    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    if (-not $process.Start()) { throw 'Process start returned false.' }
    $childStarted = $true
    $owner.childPid = "$($process.Id)"
    $owner.childStartTicks = "$($process.StartTime.ToUniversalTime().Ticks)"
    Write-Owner $owner
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $process.WaitForExit()
    if ($stdout.Result) { [Console]::Out.Write($stdout.Result) }
    if ($stderr.Result) { [Console]::Error.Write($stderr.Result) }
    $exitCode = $process.ExitCode
    $commandCompleted = $true
    $process.Dispose()
} catch {
    $detail = if ($_.Exception.InnerException) { $_.Exception.InnerException.GetType().Name } else { 'none' }
    Write-Error -Message "Build lane command failed to start or monitor ($($_.Exception.GetType().Name), inner=$detail)." -ErrorAction Continue
    $exitCode = 1
} finally {
    if ($claimed) {
        $current = Read-Owner
        if ($current -and $current.token -eq $token) {
            $childStillLive = $childStarted -and -not $commandCompleted
            if ($childStarted -and -not $childStillLive -and $current.childPid -match '^\d+$') {
                $childStillLive = (Get-ProcessState $current.childPid $current.childStartTicks) -eq 'alive'
            }
            if ($childStillLive) {
                Write-Output 'build lane: command process remains; owner record preserved for safe retry'
            } else {
                [System.IO.File]::Delete($ownerPath)
            }
        }
    }
    if ($null -ne $stream) { $stream.Dispose() }
}

exit $exitCode
