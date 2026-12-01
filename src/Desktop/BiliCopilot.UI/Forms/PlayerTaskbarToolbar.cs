using System.Runtime.InteropServices;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using WinUIEx.Messaging;

namespace BiliCopilot.UI.Forms;

internal sealed partial class PlayerTaskbarToolbar : IDisposable
{
    private const uint InProcessServer = 1;
    private const int ReleaseSlot = 2;
    private const int HrInitSlot = 3;
    private const int AddButtonsSlot = 15;
    private const int UpdateButtonsSlot = 16;
    private static readonly Guid TaskbarListClass = new("56FDF344-FD6D-11D0-958A-006097C9A090");
    private static readonly Guid TaskbarList3Interface = new("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF");
    private static readonly uint TaskbarButtonCreated = PInvoke.RegisterWindowMessage("TaskbarButtonCreated");

    private readonly HWND _window;
    private readonly Action<PlaybackAction> _onClick;
    private readonly WindowMessageMonitor _monitor;
    private bool _taskbarReady;
    private PlaybackState _state;
    private PlaybackState? _publishedState;

    internal PlayerTaskbarToolbar(HWND window, Action<PlaybackAction> onClick)
    {
        _window = window;
        _onClick = onClick;
        _monitor = new(window);
        _monitor.WindowMessageReceived += OnWindowMessageReceived;
    }

    public void Dispose()
    {
        _monitor.WindowMessageReceived -= OnWindowMessageReceived;
        _monitor.Dispose();
    }

    internal void Update(PlaybackState state)
    {
        _state = state;
        Publish();
    }

    private void OnWindowMessageReceived(object? sender, WindowMessageEventArgs args)
    {
        var message = args.Message;
        if (TaskbarButtonCreated != 0 && message.MessageId == TaskbarButtonCreated)
        {
            // Explorer can recreate the taskbar button during this window's lifetime.
            _taskbarReady = true;
            _publishedState = null;
            Publish();
            return;
        }

        if (message.MessageId != PInvoke.WM_COMMAND || (ushort)(message.WParam >> 16) != PInvoke.THBN_CLICKED)
        {
            return;
        }

        var action = (PlaybackAction)(ushort)message.WParam;
        if (action is PlaybackAction.Previous or PlaybackAction.SeekBackward or PlaybackAction.PlayPause
            or PlaybackAction.SeekForward or PlaybackAction.Next)
        {
            args.Handled = true;
            _onClick(action);
        }
    }

    private void Publish()
    {
        var state = _state;
        if (!_taskbarReady || _publishedState == state)
        {
            return;
        }

        Span<THUMBBUTTON> buttons = stackalloc THUMBBUTTON[5];
        buttons.Clear();
        try
        {
            buttons[0] = CreateButton(PlaybackAction.Previous, "Previous", StringNames.PlayPrevious, state.CanGoPrevious, state.ShowNavigation);
            buttons[1] = CreateButton(PlaybackAction.SeekBackward, "SeekBackward", StringNames.TaskbarSeekBackward, state.CanSeek, state.ShowSeekButtons);
            buttons[2] = CreateButton(PlaybackAction.PlayPause, state.IsPlaying ? "Pause" : "Play", state.IsPlaying ? StringNames.Pause : StringNames.Play, state.CanToggle);
            buttons[3] = CreateButton(PlaybackAction.SeekForward, "SeekForward", StringNames.TaskbarSeekForward, state.CanSeek, state.ShowSeekButtons);
            buttons[4] = CreateButton(PlaybackAction.Next, "Next", StringNames.PlayNext, state.CanGoNext, state.ShowNavigation);

            foreach (var button in buttons)
            {
                if (button.hIcon.IsNull)
                {
                    return;
                }
            }

            if (SubmitButtons(_window, buttons, add: !_publishedState.HasValue))
            {
                _publishedState = state;
            }
        }
        finally
        {
            foreach (var button in buttons)
            {
                if (!button.hIcon.IsNull)
                {
                    PInvoke.DestroyIcon(button.hIcon);
                }
            }
        }
    }

    private static unsafe HICON LoadIcon(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Taskbar", name + ".ico");
        fixed (char* file = path)
        {
            var handle = PInvoke.LoadImage(default, file, GDI_IMAGE_TYPE.IMAGE_ICON, 0, 0,
                IMAGE_FLAGS.LR_LOADFROMFILE | IMAGE_FLAGS.LR_DEFAULTSIZE);
            return new(handle.Value);
        }
    }

    private static THUMBBUTTON CreateButton(PlaybackAction action, string icon, StringNames tooltip, bool enabled, bool visible = true)
    {
        var button = new THUMBBUTTON
        {
            dwMask = THUMBBUTTONMASK.THB_ICON | THUMBBUTTONMASK.THB_TOOLTIP | THUMBBUTTONMASK.THB_FLAGS,
            iId = (uint)action,
            dwFlags = !visible ? THUMBBUTTONFLAGS.THBF_HIDDEN
                : enabled ? THUMBBUTTONFLAGS.THBF_ENABLED : THUMBBUTTONFLAGS.THBF_DISABLED,
        };
        var text = ResourceToolkit.GetLocalizedString(tooltip);
        text.AsSpan().CopyTo(button.szTip.AsSpan());
        button.hIcon = LoadIcon(icon);
        return button;
    }

    private static unsafe bool SubmitButtons(HWND window, ReadOnlySpan<THUMBBUTTON> buttons, bool add)
    {
        if (CoCreateInstance(in TaskbarListClass, 0, InProcessServer, in TaskbarList3Interface, out var taskbar) < 0)
        {
            return false;
        }

        // Use the Windows SDK ITaskbarList3 vtable directly for Native AOT.
        var vtable = *(nint**)taskbar;
        try
        {
            var initialize = (delegate* unmanaged[Stdcall]<nint, int>)vtable[HrInitSlot];
            if (initialize(taskbar) < 0)
            {
                return false;
            }

            fixed (THUMBBUTTON* nativeButtons = buttons)
            {
                var count = (uint)buttons.Length;
                if (add)
                {
                    var addButtons = (delegate* unmanaged[Stdcall]<nint, HWND, uint, THUMBBUTTON*, int>)vtable[AddButtonsSlot];
                    return addButtons(taskbar, window, count, nativeButtons) >= 0;
                }

                var updateButtons = (delegate* unmanaged[Stdcall]<nint, HWND, uint, THUMBBUTTON*, int>)vtable[UpdateButtonsSlot];
                return updateButtons(taskbar, window, count, nativeButtons) >= 0;
            }
        }
        finally
        {
            var release = (delegate* unmanaged[Stdcall]<nint, uint>)vtable[ReleaseSlot];
            _ = release(taskbar);
        }
    }

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);

    internal enum PlaybackAction : ushort
    {
        Previous = 1,
        SeekBackward,
        PlayPause,
        SeekForward,
        Next,
    }

    internal readonly record struct PlaybackState(
        bool IsPlaying, bool CanToggle, bool ShowNavigation, bool CanGoPrevious, bool CanGoNext, bool ShowSeekButtons, bool CanSeek);
}
