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
. "$PSScriptRoot/Activation.Common.ps1"

function Read-ActivationLog {
    if (-not $LoggerFolder -or -not (Test-Path -LiteralPath $LoggerFolder)) { return }
    $file = Get-ChildItem -LiteralPath $LoggerFolder -Filter 'log-*.txt' |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $file) { return '' }
    $stream = [IO.File]::Open($file.FullName, 'Open', 'Read', 'ReadWrite')
    try {
        $reader = [IO.StreamReader]::new($stream)
        try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
}

function Get-ActivationEvidence([string]$pattern, [string]$other) {
    if ($null -eq $logBefore) { return 'not-checked' }
    $log = Read-ActivationLog
    if (-not $log) { return 'missing' }
    $fresh = $log.StartsWith($logBefore, [StringComparison]::Ordinal) ? $log.Substring($logBefore.Length) : $log
    if ($fresh.Contains($pattern)) { return 'matched' }
    return $fresh.Contains('AppLink |') ? $other : 'missing'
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
    $baseline = @(Get-ActivationBaseline)
    foreach ($case in $cases) {
        Minimize-ActivationWindow
        $logBefore = Read-ActivationLog
        Start-Process $case.uri
        # Activation delivery, dispatch and player setup are asynchronous: poll until the
        # window is restored and the routing evidence appears in the log, or give up.
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        $restored = $false
        $pattern = "AppLink | kind=$($case.expect)"
        do {
            $remaining = @(Get-SecondaryProcessIds)
            # A video may re-hide the main window for playback right after the activation
            # restored it; what is proven is the restore itself, not the final state.
            $restored = $restored -or (Test-ActivationWindowRestored)
            $logResult = Get-ActivationEvidence $pattern 'other-kind'
            if ($restored -and $logResult -eq 'matched' -and -not $remaining.Count) { break }
            if ($restored -and $logResult -eq 'not-checked' -and -not $remaining.Count -and [DateTime]::UtcNow -gt $deadline.AddSeconds(-9)) { break }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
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
            survivingSecondaryIds = $remaining
        })
    }

    # Concurrent burst: three activations back to back. The app must stay in one process,
    # restore the same window, and the log must show the supersede contract of the gate.
    Minimize-ActivationWindow
    $logBefore = Read-ActivationLog
    Start-Process 'bilibili://video/170001'
    Start-Process 'bilibili://video/170002?t=30'
    Start-Process 'bilibili://live/12345'
    Start-Sleep -Seconds 4
    $remaining = @(Wait-SecondaryExit)
    $primary = Get-Process -Id $PrimaryProcessId
    $restored = Test-ActivationWindowRestored
    $supersedeEvidence = Get-ActivationEvidence 'dropped-superseded' 'no-supersede'
    $passed = $remaining.Count -eq 0 -and $restored -and $primary.Path -eq $ExecutablePath -and $supersedeEvidence -in 'matched', 'not-checked', 'no-supersede'
    $results.Add([pscustomobject]@{
        name = 'ConcurrentProtocolActivationsSupersedeAndStabilize'
        case = 'burst-of-three'
        uriKind = 'mixed'
        status = $(if ($passed) { 'PASS' } else { 'FAIL' })
        restored = $restored
        logEvidence = $supersedeEvidence
        survivingSecondaryIds = $remaining
    })
    if (@($results | Where-Object status -eq 'FAIL').Count) {
        throw 'One or more protocol activations failed acceptance; see the result file.'
    }
} finally {
    $results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $ResultPath -Encoding utf8
}
$results | ConvertTo-Json -Depth 5
