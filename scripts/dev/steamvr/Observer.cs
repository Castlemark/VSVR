using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

// Windows x64, Valve openvr_capi.h 89a78f2224fae83a99334ee87609be92daed17f1.
static unsafe class Observer
{
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    struct Timing
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Index;
        [FieldOffset(8)] public uint Presents;
        [FieldOffset(20)] public uint Flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 112)]
    struct Totals
    {
        [FieldOffset(0)] public uint Pid;
        [FieldOffset(4)] public uint Presents;
        [FieldOffset(8)] public uint Dropped;
        [FieldOffset(12)] public uint Reprojected;
        [FieldOffset(60)] public uint Submits;
    }

    public static void Run(int pid, string path)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new ArgumentException("Supply an absolute path to an existing Windows x64 openvr_api.dll.");
        using var game = Process.GetProcessById(pid);
        var dll = NativeLibrary.Load(path);
        try
        {
            var init = (delegate* unmanaged<int*, int, byte*, uint>)NativeLibrary.GetExport(dll, "VR_InitInternal2");
            var shutdown = (delegate* unmanaged<void>)NativeLibrary.GetExport(dll, "VR_ShutdownInternal");
            var get = (delegate* unmanaged<byte*, int*, nint*>)NativeLibrary.GetExport(dll, "VR_GetGenericInterface");
            int error = 0;
            init(&error, 3, null); // VRApplication_Background
            if (error != 0) throw new InvalidOperationException($"OpenVR background init: {error}");
            try
            {
                fixed (byte* name = "FnTable:IVRCompositor_029"u8)
                {
                    var table = get(name, &error);
                    if (error != 0 || table == null) throw new InvalidOperationException($"IVRCompositor_029: {error}");
                    while (!game.HasExited)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(Read(table, (uint)pid)));
                        if (game.WaitForExit(50)) break;
                    }
                }
            }
            finally { shutdown(); }
        }
        finally { NativeLibrary.Free(dll); }
    }

    static Poll Read(nint* table, uint pid)
    {
        var timings = (delegate* unmanaged<Timing*, uint, uint>)table[11];
        var stats = (delegate* unmanaged<Totals*, uint, void>)table[13];
        var focus = (delegate* unmanaged<uint>)table[24];
        var renderer = (delegate* unmanaged<uint>)table[25];
        var enabled = (delegate* unmanaged<byte>)table[45];
        var supported = (delegate* unmanaged<byte>)table[46];
        var start = Stopwatch.GetTimestamp();
        uint scene = focus(), last = renderer();
        Totals totals = default;
        Timing* history = stackalloc Timing[128];
        history[0].Size = (uint)sizeof(Timing);
        uint count = 0;
        bool support = false, active = false;
        if (scene == pid && last == pid)
        {
            support = supported() != 0;
            active = enabled() != 0;
            stats(&totals, (uint)sizeof(Totals));
            count = timings(history, 128);
            if (count > 128) throw new InvalidDataException("Invalid history length");
            scene = focus();
            last = renderer();
            if (scene != pid || last != pid) count = 0;
        }
        long end = Stopwatch.GetTimestamp();
        var frames = new Frame[count];
        for (int i = 0; i < count; i++) frames[i] = new(history[i].Index, history[i].Flags, history[i].Presents);
        return new(start, end, scene, last, support, active,
            new(totals.Pid, totals.Submits, totals.Presents, totals.Reprojected, totals.Dropped), frames);
    }
}
