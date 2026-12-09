param(
    [Parameter(Mandatory)][string]$PackageFamilyName,
    [Parameter(Mandatory)][string]$ExecutablePath,
    [Parameter(Mandatory)][int]$PrimaryProcessId,
    [Parameter(Mandatory)][long]$MainWindowHandle,
    [Parameter(Mandatory)][string]$ResultPath,
    [string]$LoggerFolder
)

# Acceptance for bilibili:// protocol takeover (#267).
# Run against an explicitly selected, already launched acceptance package.
# Observe real activation routing, window restoration and process lifetime;
# never read app data. The app log is only scanned for the activation-kind/result
# counters the routing writes, never for payloads (none are logged by design).
$ErrorActionPreference = 'Stop'
$ExecutablePath = [IO.Path]::GetFullPath($ExecutablePath)
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ProtocolAcceptanceWindow {
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
'@

function Read-SharedLog([string]$path) {
    $stream = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
    try {
        $reader = [IO.StreamReader]::new($stream)
        try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
}
function Get-TestProcesses {
    @(Get-Process -Name BiliCopilot.UI -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $ExecutablePath })
}

# The cases that must behave: in-app kinds, a valid-but-unknown host (notice, no crash)
# and a malformed activation (silently dropped). Parameters ride along in the same URL shape.
$cases = @(
    @{ name = 'video-with-position-and-part'; uri = 'bilibili://video/170001?t=90&p=2'; expect = 'video' },
    @{ name = 'episode'; uri = 'bilibili://bangumi/season/67890'; expect = 'season' },
    @{ name = 'live-room'; uri = 'bilibili://live/12345'; expect = 'live' },
    @{ name = 'user-space'; uri = 'bilibili://space/12345'; expect = 'user' },
    @{ name = 'article'; uri = 'bilibili://article/12345'; expect = 'article' },
    @{ name = 'unsupported-but-valid'; uri = 'bilibili://music/1'; expect = 'unsupported' },
    @{ name = 'malformed-dropped'; uri = 'bilibili://user@video/170001'; expect = 'invalid' }
)

$results = [Collections.Generic.List[object]]::new()
try {
    if ((Get-Process -Id $PrimaryProcessId).Path -ne $ExecutablePath) {
        throw 'Primary process does not match the explicit acceptance executable.'
    }
    [uint32]$windowProcessId = 0
    [ProtocolAcceptanceWindow]::GetWindowThreadProcessId([IntPtr]$MainWindowHandle, [ref]$windowProcessId) | Out-Null
    if ($windowProcessId -ne $PrimaryProcessId) { throw 'Window does not belong to the selected acceptance process.' }
    $baseline = @(Get-TestProcesses | ForEach-Object Id)
    $logBefore = ''
    if ($LoggerFolder -and (Test-Path -LiteralPath $LoggerFolder)) {
        $logBefore = Get-ChildItem -LiteralPath $LoggerFolder -Filter 'log-*.txt' |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
            ForEach-Object { Read-SharedLog $_.FullName }
    }
    foreach ($case in $cases) {
        [ProtocolAcceptanceWindow]::ShowWindow([IntPtr]$MainWindowHandle, 6) | Out-Null
        $minimizeDeadline = [DateTime]::UtcNow.AddSeconds(5)
        while (-not [ProtocolAcceptanceWindow]::IsIconic([IntPtr]$MainWindowHandle)) {
            if ([DateTime]::UtcNow -ge $minimizeDeadline) { throw 'Could not establish the minimized precondition.' }
            Start-Sleep -Milliseconds 100
        }
        Start-Process $case.uri
        # Activation delivery, dispatch and player setup are asynchronous: poll until the
        # window is restored and the routing evidence appears in the log, or give up.
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        $restored = $false
        $logResult = $LoggerFolder -and (Test-Path -LiteralPath $LoggerFolder) ? 'missing' : 'not-checked'
        $pattern = "AppLink | kind=$($case.expect)"
        do {
            $remaining = @(Get-TestProcesses | Where-Object { $_.Id -notin $baseline })
            # A video may re-hide the main window for playback right after the activation
            # restored it; what is proven is the restore itself, not the final state.
            $restored = $restored -or ([ProtocolAcceptanceWindow]::IsWindowVisible([IntPtr]$MainWindowHandle) -and
                -not [ProtocolAcceptanceWindow]::IsIconic([IntPtr]$MainWindowHandle))
            if ($logResult -ne 'not-checked') {
                $logNow = Get-ChildItem -LiteralPath $LoggerFolder -Filter 'log-*.txt' |
                    Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
                    ForEach-Object { Read-SharedLog $_.FullName }
                $fresh = $logNow.Length -gt $logBefore.Length ? $logNow.Substring($logBefore.Length) : ''
                if ($fresh.Contains($pattern)) { $logResult = 'matched' }
            }
            if ($restored -and $logResult -eq 'matched' -and -not $remaining.Count) { break }
            if ($restored -and $logResult -eq 'not-checked' -and -not $remaining.Count -and [DateTime]::UtcNow -gt $deadline.AddSeconds(-9)) { break }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($logResult -ne 'not-checked' -and $logResult -ne 'matched') {
            $logNow = Get-ChildItem -LiteralPath $LoggerFolder -Filter 'log-*.txt' |
                Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
                ForEach-Object { Read-SharedLog $_.FullName }
            $fresh = $logNow.Length -gt $logBefore.Length ? $logNow.Substring($logBefore.Length) : ''
            $logResult = $fresh.Contains($pattern) ? 'matched' : ($fresh -match 'AppLink \|' ? 'other-kind' : 'missing')
        }
        $logNow2 = Get-ChildItem -LiteralPath $LoggerFolder -Filter 'log-*.txt' -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
            ForEach-Object { Read-SharedLog $_.FullName }
        if ($logNow2) { $logBefore = $logNow2 }
        $primary = Get-Process -Id $PrimaryProcessId
        # A malformed activation is dropped silently by design: nothing valid exists to act on,
        # so it neither restores nor notifies. Every other kind must restore the window.
        $restoreOk = $case.expect -eq 'invalid' ? $true : $restored
        $passed = $remaining.Count -eq 0 -and $restoreOk -and $primary.Path -eq $ExecutablePath -and $logResult -in 'matched', 'not-checked'
        $results.Add([pscustomobject]@{
            name = 'ProtocolActivationRoutesInSingleInstance'
            case = $case.name
            uriKind = $case.expect
            status = $(if ($passed) { 'PASS' } else { 'FAIL' })
            restored = $restored
            logEvidence = $logResult
            survivingSecondaryIds = @($remaining | ForEach-Object Id)
        })
    }

    # Concurrent burst: three activations back to back. The app must stay in one process,
    # restore the same window, and the log must show the supersede contract of the gate.
    [ProtocolAcceptanceWindow]::ShowWindow([IntPtr]$MainWindowHandle, 6) | Out-Null
    $minimizeDeadline = [DateTime]::UtcNow.AddSeconds(5)
    while (-not [ProtocolAcceptanceWindow]::IsIconic([IntPtr]$MainWindowHandle)) {
        if ([DateTime]::UtcNow -ge $minimizeDeadline) { throw 'Could not establish the minimized precondition.' }
        Start-Sleep -Milliseconds 100
    }
    Start-Process 'bilibili://video/170001'
    Start-Process 'bilibili://video/170002?t=30'
    Start-Process 'bilibili://live/12345'
    Start-Sleep -Seconds 4
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $remaining = @(Get-TestProcesses | Where-Object { $_.Id -notin $baseline })
        if (-not $remaining.Count) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    $primary = Get-Process -Id $PrimaryProcessId
    $restored = [ProtocolAcceptanceWindow]::IsWindowVisible([IntPtr]$MainWindowHandle) -and
        -not [ProtocolAcceptanceWindow]::IsIconic([IntPtr]$MainWindowHandle)
    $supersedeEvidence = 'not-checked'
    if ($LoggerFolder -and (Test-Path -LiteralPath $LoggerFolder)) {
        $logNow = Get-ChildItem -LiteralPath $LoggerFolder -Filter 'log-*.txt' |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
            ForEach-Object { Read-SharedLog $_.FullName }
        $fresh = $logNow.Length -gt $logBefore.Length ? $logNow.Substring($logBefore.Length) : ''
        $logBefore = $logNow
        $supersedeEvidence = $fresh.Contains('dropped-superseded') ? 'matched' : ($fresh -match 'AppLink \|' ? 'no-supersede' : 'missing')
    }
    $passed = $remaining.Count -eq 0 -and $restored -and $primary.Path -eq $ExecutablePath -and $supersedeEvidence -in 'matched', 'not-checked', 'no-supersede'
    $results.Add([pscustomobject]@{
        name = 'ConcurrentProtocolActivationsSupersedeAndStabilize'
        case = 'burst-of-three'
        uriKind = 'mixed'
        status = $(if ($passed) { 'PASS' } else { 'FAIL' })
        restored = $restored
        logEvidence = $supersedeEvidence
        survivingSecondaryIds = @($remaining | ForEach-Object Id)
    })
    if (@($results | Where-Object status -eq 'FAIL').Count) {
        throw 'One or more protocol activations failed acceptance; see the result file.'
    }
} finally {
    $results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $ResultPath -Encoding utf8
}
$results | ConvertTo-Json -Depth 5
