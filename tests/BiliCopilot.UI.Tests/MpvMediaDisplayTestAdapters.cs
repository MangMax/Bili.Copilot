namespace Microsoft.UI.Dispatching
{
    public sealed partial class DispatcherQueue
    {
        public DispatcherQueueTimer MediaTimer { get; } = new();
        public DispatcherQueueTimer CreateTimer() => MediaTimer;
        public bool TryEnqueue(Action callback) => TryEnqueue(DispatcherQueuePriority.Low, callback);
    }

    public sealed class DispatcherQueueTimer
    {
        private bool _running;
        public TimeSpan Interval { get; set; }
        public event Action<DispatcherQueueTimer, object>? Tick;
        public void Start() => _running = true;
        public void Stop() => _running = false;
        public void Fire() { if (_running) Tick?.Invoke(this, EventArgs.Empty); }
    }
}

namespace Richasy.MpvKernel
{
    public enum MpvFormat { Int64 }
    // Success/Unavailable 供小窗比例适配器读取播放属性；LoadingFailed 供播放失败路径使用。
    public enum MpvError { Success, Unavailable, LoadingFailed, Http403, Http404, Http500, TlsError, VoInitFailed, AoInitFailed, Unsupported, UnknownFormat, NothingToPlay }
    public struct MpvNode { public long IntegerValue; }
    public sealed class MpvInteropHandle
    {
        public Dictionary<string, long> Properties { get; } = new();
        public Action<string>? Reading { get; set; }

        // mpv 内嵌弹幕引擎适配：字符串属性、命令与外挂字幕轨的最小可编排模型。
        public Dictionary<string, string> StringProperties { get; } = new();
        public List<string[]> Commands { get; } = new();
        public List<(string Id, string File)> Tracks { get; } = new();
        public int NextTrackId = 100;

        public void SyncTrackListProperties()
        {
            StringProperties["track-list/count"] = Tracks.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var stale = StringProperties.Keys
                .Where(k => k.StartsWith("track-list/", StringComparison.Ordinal) && k != "track-list/count")
                .ToArray();
            foreach (var key in stale)
            {
                StringProperties.Remove(key);
            }

            for (var index = 0; index < Tracks.Count; index++)
            {
                var prefix = $"track-list/{index}/";
                StringProperties[prefix + "type"] = "sub";
                StringProperties[prefix + "external-filename"] = Tracks[index].File;
                StringProperties[prefix + "id"] = Tracks[index].Id;
            }
        }
    }
    public static class MpvNative
    {
        public static MpvError GetProperty(MpvInteropHandle handle, string name, MpvFormat format, out MpvNode node)
        {
            handle.Reading?.Invoke(name);
            var found = handle.Properties.TryGetValue(name, out var value);
            node = new() { IntegerValue = value };
            return found ? MpvError.Success : MpvError.Unavailable;
        }

        public static string? GetPropertyString(MpvInteropHandle handle, string name)
        {
            handle.SyncTrackListProperties();
            return handle.StringProperties.TryGetValue(name, out var value) ? value : null;
        }

        public static MpvError SetPropertyString(MpvInteropHandle handle, string name, string value)
        {
            handle.StringProperties[name] = value;
            return MpvError.Success;
        }

        public static MpvError SetCommand(MpvInteropHandle handle, string[] arguments)
        {
            handle.Commands.Add(arguments);
            switch (arguments[0])
            {
                case "sub-add":
                    handle.Tracks.Add(((handle.NextTrackId++).ToString(System.Globalization.CultureInfo.InvariantCulture), arguments[1]));
                    break;
                case "sub-remove":
                    handle.Tracks.RemoveAll(track => track.Id == arguments[1]);
                    break;
                default:
                    break;
            }

            return MpvError.Success;
        }
    }
}

namespace Richasy.MpvKernel.Core
{
    public sealed class MpvClient
    {
        public MpvInteropHandle Handle { get; } = new();
        public bool IsDisposed { get; set; }
        public event EventHandler? ReachFileLoading;
        public event EventHandler? ReachFileLoaded;
        public event EventHandler? ReachFileEnd;
        public MpvError GetProperty(string name, out long value)
        {
            Handle.Reading?.Invoke(name);
            var found = Handle.Properties.TryGetValue(name, out var integer);
            value = integer;
            return found ? MpvError.Success : MpvError.Unavailable;
        }
        public string? GetPropertyString(string name)
            => IsDisposed ? null : MpvNative.GetPropertyString(Handle, name);
        public MpvError SetPropertyString(string name, string value)
            => IsDisposed ? MpvError.Unavailable : MpvNative.SetPropertyString(Handle, name, value);
        public MpvError Command(params string[] arguments)
            => IsDisposed ? MpvError.Unavailable : MpvNative.SetCommand(Handle, arguments);
        public void Loading() => ReachFileLoading?.Invoke(this, EventArgs.Empty);
        public void Loaded() => ReachFileLoaded?.Invoke(this, EventArgs.Empty);
        public void End() => ReachFileEnd?.Invoke(this, EventArgs.Empty);
        public void SetOutput(long entry, long width, long height, long rotation = 0, long position = 0)
        {
            // mpv exposes the playing slot separately from its lifetime-unique entry ID.
            Handle.Properties["playlist-playing-pos"] = position;
            Handle.Properties[$"playlist/{position}/id"] = entry;
            Handle.Properties["video-out-params/dw"] = width;
            Handle.Properties["video-out-params/dh"] = height;
            Handle.Properties["video-out-params/rotate"] = rotation;
        }
    }
}
