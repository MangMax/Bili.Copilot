# Dot-sourced by both activation tests. Use only the selected executable and window.
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ActivationAcceptanceWindow {
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
'@

function Get-TestProcesses {
    Get-Process -Name BiliCopilot.UI -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $ExecutablePath }
}

function Get-ActivationBaseline {
    if ((Get-Process -Id $PrimaryProcessId).Path -ne $ExecutablePath) {
        throw 'Primary process does not match the explicit acceptance executable.'
    }
    [uint32]$owner = 0
    [ActivationAcceptanceWindow]::GetWindowThreadProcessId($MainWindowHandle, [ref]$owner) | Out-Null
    if ($owner -ne $PrimaryProcessId) { throw 'Window does not belong to the selected acceptance process.' }
    Get-TestProcesses | ForEach-Object Id
}

function Minimize-ActivationWindow {
    [ActivationAcceptanceWindow]::ShowWindow($MainWindowHandle, 6) | Out-Null
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    while (-not [ActivationAcceptanceWindow]::IsIconic($MainWindowHandle)) {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Could not establish the minimized precondition.' }
        Start-Sleep -Milliseconds 100
    }
}

function Test-ActivationWindowRestored {
    [ActivationAcceptanceWindow]::IsWindowVisible($MainWindowHandle) -and
        -not [ActivationAcceptanceWindow]::IsIconic($MainWindowHandle)
}

function Get-SecondaryProcessIds {
    Get-TestProcesses | Where-Object { $_.Id -notin $baseline } | ForEach-Object Id
}

function Wait-SecondaryExit {
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $ids = @(Get-SecondaryProcessIds)
        if (-not $ids.Count) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    $ids
}
