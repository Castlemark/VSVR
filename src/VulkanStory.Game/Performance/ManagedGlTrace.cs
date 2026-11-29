using System.Diagnostics.Tracing;

namespace VulkanStory.Game.Performance;

[EventSource(Name = "VulkanStory-ManagedGL")]
internal sealed class ManagedGlTrace : EventSource
{
    internal static readonly ManagedGlTrace Log = new();

    [Event(1, Level = EventLevel.Informational)]
    public unsafe void Count(long snapshotId, string overload, long total)
    {
        if (!IsEnabled()) return;
        fixed (char* name = overload)
        {
            EventData* data = stackalloc EventData[3];
            data[0] = new() { DataPointer = (IntPtr)(&snapshotId), Size = sizeof(long) };
            data[1] = new() { DataPointer = (IntPtr)name, Size = (overload.Length + 1) * sizeof(char) };
            data[2] = new() { DataPointer = (IntPtr)(&total), Size = sizeof(long) };
            WriteEventCore(1, 3, data);
        }
    }

    [Event(2, Level = EventLevel.Informational)]
    public void SnapshotEnd(long snapshotId, long entries) => WriteEvent(2, snapshotId, entries);
}
