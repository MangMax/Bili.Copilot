// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Resolvers;
using System.Runtime.InteropServices;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// DXGI 适配器枚举：通过 COM vtable 读取显卡描述、厂商 ID 与专用显存。
/// 不用 WMI：核显的专用显存值不可靠，且查询慢.
/// </summary>
internal static partial class DxgiRenderAdapterQuery
{
    private const uint DxgiAdapterFlagSoftware = 2;
    private static readonly Lazy<DxgiAdapterEntry[]> _adapters = new(EnumerateAdapters);

    internal static RenderAdapterSelection TryQueryAdapter(string? preferredAdapterName)
        => MpvGpuAdapterPolicy.SelectAdapter(_adapters.Value, preferredAdapterName);

    internal static Task<RenderAdapterSelection> TryQueryAdapterAsync(string? preferredAdapterName)
        => Task.Run(() => TryQueryAdapter(preferredAdapterName));

    private static unsafe DxgiAdapterEntry[] EnumerateAdapters()
    {
        nint factory = 0;
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1.
            if (CreateDXGIFactory1(in iid, out factory) < 0 || factory == 0)
            {
                return [];
            }

            var factoryVtable = *(nint**)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<nint, uint, out nint, int>)factoryVtable[12];
            var results = new List<DxgiAdapterEntry>();
            for (uint index = 0; ; index++)
            {
                nint adapter = 0;
                try
                {
                    if (enumAdapters1(factory, index, out adapter) < 0 || adapter == 0)
                    {
                        break;
                    }

                    if (TryReadAdapterDescription(adapter, out var entry))
                    {
                        results.Add(entry);
                    }
                }
                finally
                {
                    Release(adapter);
                }
            }

            return [.. results];
        }
        catch (DllNotFoundException)
        {
            return [];
        }
        catch (EntryPointNotFoundException)
        {
            return [];
        }
        finally
        {
            Release(factory);
        }
    }

    private static unsafe bool TryReadAdapterDescription(nint adapter, out DxgiAdapterEntry entry)
    {
        var adapterVtable = *(nint**)adapter;
        var getDesc1 = (delegate* unmanaged[Stdcall]<nint, AdapterDescription*, int>)adapterVtable[10];
        AdapterDescription description = default;
        if (getDesc1(adapter, &description) < 0)
        {
            entry = default;
            return false;
        }

        var span = new ReadOnlySpan<char>(description.Description, 128);
        var nullIndex = span.IndexOf('\0');
        var name = (nullIndex >= 0 ? span[..nullIndex] : span).Trim().ToString();
        var isSoftware = (description.Flags & DxgiAdapterFlagSoftware) != 0 || description.VendorId == MpvRenderProfilePolicy.MicrosoftBasicVendorId;
        entry = new(name, description.VendorId, (ulong)description.DedicatedVideoMemory, isSoftware);
        return true;
    }

    private static unsafe void Release(nint instance)
    {
        if (instance != 0)
        {
            var release = (delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)instance)[2];
            _ = release(instance);
        }
    }

    [LibraryImport("dxgi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CreateDXGIFactory1(in Guid iid, out nint factory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct AdapterDescription
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubsystemId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint AdapterLuidLow;
        public int AdapterLuidHigh;
        public uint Flags;
    }
}
