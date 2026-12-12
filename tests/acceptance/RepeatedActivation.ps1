param(
    [Parameter(Mandatory)][string]$PackageFamilyName,
    [Parameter(Mandatory)][string]$ExecutablePath,
    [Parameter(Mandatory)][int]$PrimaryProcessId,
    [Parameter(Mandatory)][long]$MainWindowHandle,
    [Parameter(Mandatory)][string]$ResultPath,
    [ValidateRange(1, 100)][int]$Cycles = 1
)

# Run against an explicitly selected, already launched acceptance package.
# Observe real activation, window restoration and process lifetime; never read app data.
$ErrorActionPreference = 'Stop'
$ExecutablePath = [IO.Path]::GetFullPath($ExecutablePath)
. "$PSScriptRoot/Activation.Common.ps1"

$results = [Collections.Generic.List[object]]::new()
try {
    $baseline = @(Get-ActivationBaseline)
    for ($cycle = 1; $cycle -le $Cycles; $cycle++) {
        # A restored window proves this activation was delivered, even if the
        # secondary exits too quickly to appear in a process enumeration.
        Minimize-ActivationWindow
        Start-Process explorer.exe -WindowStyle Hidden -ArgumentList "shell:AppsFolder\${PackageFamilyName}!App"
        # Give packaged activation time to start and then require its secondary to leave.
        Start-Sleep -Seconds 2
        $remaining = @(Wait-SecondaryExit)
        $primary = Get-Process -Id $PrimaryProcessId
        $restored = Test-ActivationWindowRestored
        $passed = $remaining.Count -eq 0 -and $restored -and $primary.Path -eq $ExecutablePath
        $results.Add([pscustomobject]@{
            name = 'RepeatedActivationRestoresSameWindowAndExitsSecondary'
            cycle = $cycle
            status = $(if ($passed) { 'PASS' } else { 'FAIL' })
            primaryProcessId = $PrimaryProcessId
            mainWindowHandle = $MainWindowHandle
            restored = $restored
            survivingSecondaryIds = $remaining
        })
        if (-not $passed) { throw 'Activation left a secondary process or failed to restore the original window.' }
    }
} finally {
    $results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $ResultPath -Encoding utf8
}
$results | ConvertTo-Json -Depth 5
