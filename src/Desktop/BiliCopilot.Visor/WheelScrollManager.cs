using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BiliCopilot.Visor;

/// <summary>
/// 鼠标滚轮速度管理器
/// </summary>
public sealed class WheelScrollManager : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Func<uint?> _read;
    private readonly Func<uint, bool> _write;
    private readonly Timer? _timer;
    private uint _expectedSpeed;
    private (uint Original, uint Applied)? _change;
    private bool _entered;
    private bool _disposed;
    private DateTime _lastProcessDetectionTime = DateTime.MinValue;
    private readonly TimeSpan _autoExitTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 是否启用滚动加速
    /// </summary>
    public bool IsEnabled
    {
        get;
        set
        {
            lock (_gate)
            {
                field = value;
                if (!value)
                {
                    Restore();
                }
            }
        }
    }

    public WheelScrollManager()
        : this(GetWheelSpeed, SetWheelSpeed)
    {
        _timer = new Timer(Poll, null, Timeout.Infinite, Timeout.Infinite);
    }

    internal WheelScrollManager(Func<uint?> read, Func<uint, bool> write)
    {
        _read = read;
        _write = write;
    }

    /// <summary>
    /// 初始化管理器
    /// </summary>
    public void Initialize(int expectedSpeed, bool enabled = true)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            UpdateSpeed(expectedSpeed);
            IsEnabled = enabled;
            _timer?.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>
    /// 更新速度设置
    /// </summary>
    public void UpdateSpeed(int expectedSpeed)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedSpeed);
        lock (_gate)
        {
            if (_expectedSpeed != expectedSpeed)
            {
                Restore();
                _expectedSpeed = (uint)expectedSpeed;
            }
        }
    }

    /// <summary>
    /// 检查并调整滚动速度
    /// </summary>
    private void Poll(object? state)
    {
        try
        {
            var processes = Process.GetProcessesByName("BiliCopilot.UI");
            if (processes.Length == 0)
            {
                CheckAndAdjust(false);

                // 检查是否需要自动退出
                if (_lastProcessDetectionTime == DateTime.MinValue)
                {
                    // 首次检测到没有进程，开始计时
                    _lastProcessDetectionTime = DateTime.Now;
                    Console.WriteLine($"No BiliCopilot processes found. Will auto-exit in {_autoExitTimeout.TotalMinutes} minutes if not detected.");
                }
                else
                {
                    // 检查是否超过 5 分钟
                    var elapsed = DateTime.Now - _lastProcessDetectionTime;
                    if (elapsed >= _autoExitTimeout)
                    {
                        Console.WriteLine($"No BiliCopilot processes detected for {_autoExitTimeout.TotalMinutes} minutes. Exiting...");
                        Environment.Exit(0);
                    }
                    else
                    {
                        var remaining = _autoExitTimeout - elapsed;
                        Console.WriteLine($"No process. Time until auto-exit: {remaining.TotalSeconds:F0} seconds.");
                    }
                }

                return;
            }

            // 检测到进程，重置计时器
            if (_lastProcessDetectionTime != DateTime.MinValue)
            {
                Console.WriteLine("BiliCopilot process detected. Reset auto-exit timer.");
                _lastProcessDetectionTime = DateTime.MinValue;
            }

            try
            {
                CheckAndAdjust(IsEnabled && ShouldAccelerateScroll(processes));
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error in CheckAndAdjust: {ex.Message}");
        }
    }

    /// <summary>
    /// 检查是否应该加速滚动：窗口有焦点且鼠标在窗口内
    /// </summary>
    private static bool ShouldAccelerateScroll(Process[] processes)
    {
        // 获取当前前台窗口
        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == IntPtr.Zero)
        {
            return false;
        }

        // 获取鼠标位置
        if (!GetCursorPos(out var cursorPos))
        {
            return false;
        }

        foreach (var process in processes)
        {
            try
            {
                if (process.MainWindowHandle != IntPtr.Zero)
                {
                    // 检查窗口是否可见
                    if (IsWindowVisible(process.MainWindowHandle))
                    {
                        // 检查窗口或其子窗口是否有焦点
                        if (IsWindowOrChildFocused(process.MainWindowHandle, foregroundWindow))
                        {
                            // 检查鼠标是否在窗口内
                            if (IsCursorInWindow(process.MainWindowHandle, cursorPos))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch
            {
                // 进程可能已经退出或窗口已关闭
            }
        }

        return false;
    }

    /// <summary>
    /// 检查窗口或其子窗口是否有焦点
    /// </summary>
    private static bool IsWindowOrChildFocused(IntPtr windowHandle, IntPtr foregroundWindow)
    {
        if (windowHandle == foregroundWindow)
        {
            return true;
        }

        // 检查前台窗口是否是该窗口的子窗口
        var parent = foregroundWindow;
        while (parent != IntPtr.Zero)
        {
            parent = GetParent(parent);
            if (parent == windowHandle)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 检查鼠标是否在窗口内
    /// </summary>
    private static bool IsCursorInWindow(IntPtr windowHandle, POINT cursorPos)
    {
        if (!GetWindowRect(windowHandle, out var rect))
        {
            return false;
        }

        return cursorPos.X >= rect.Left && cursorPos.X <= rect.Right &&
               cursorPos.Y >= rect.Top && cursorPos.Y <= rect.Bottom;
    }

    /// <summary>
    /// 同一次窗口聚焦期间只加速一次。用户中途改值时放弃恢复，直到离开后再进入。
    /// </summary>
    internal void CheckAndAdjust(bool inActiveWindow)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (!IsEnabled || !inActiveWindow)
            {
                Restore();
                return;
            }

            if (_change is { } change)
            {
                if (_read() is { } current && current != change.Applied)
                {
                    _change = null;
                }

                return;
            }

            if (_entered || _read() is not { } original)
            {
                return;
            }

            _entered = true;
            if (original > 0 && original < _expectedSpeed && _write(_expectedSpeed))
            {
                _change = (original, _expectedSpeed);
            }
        }
    }

    private void Restore()
    {
        if (_change is { } change)
        {
            var current = _read();
            if (current is null || (current == change.Applied && !_write(change.Original)))
            {
                return;
            }

            _change = null;
        }

        _entered = false;
    }

    private static uint? GetWheelSpeed()
        => SystemParametersInfo(SPI_GETWHEELSCROLLLINES, 0, out var lines, 0) ? lines : null;

    private static bool SetWheelSpeed(uint lines)
        => SystemParametersInfo(SPI_SETWHEELSCROLLLINES, lines, IntPtr.Zero, SPIF_SENDCHANGE);

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            Restore();
        }
    }

    #region P/Invoke

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const uint SPI_GETWHEELSCROLLLINES = 0x0068;
    private const uint SPI_SETWHEELSCROLLLINES = 0x0069;
    private const uint SPIF_SENDCHANGE = 0x02;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SystemParametersInfo(
        uint uiAction,
        uint uiParam,
        out uint pvParam,
        uint fWinIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SystemParametersInfo(
        uint uiAction,
        uint uiParam,
        IntPtr pvParam,
        uint fWinIni);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    #endregion
}
