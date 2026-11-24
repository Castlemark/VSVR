using System;
using System.Collections.Generic;
using System.Diagnostics;
using Silk.NET.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

using Buffer = Silk.NET.Vulkan.Buffer;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace VulkanStory.Render.Vulkan.Core;

/// <summary>Where a uniform upload landed in the ring buffer.</summary>
internal readonly record struct RingAllocation(Buffer Buffer, uint Offset, IntPtr Pointer);

/// <summary>The logical frame shared by all submissions while recording it.</summary>
internal sealed class LatencySubmitTag
{
    public ulong FrameId;
}

/// <summary>
/// One frame's worth of transient GPU state.
///
/// Everything here is reset wholesale rather than freed piecemeal: the command
/// pool, and the bump cursor into this slot's slice of the shared uniform ring. A
/// slot is only reused once the Frame timeline says the GPU has finished the
/// last submission that used it (<see cref="FrameRing.BeginFrame" /> waits for that).
///
/// The slot's frame command buffer is submitted together with the open upload
/// batch (<see cref="UploadManager" />), batch first, in one SubmitInfo that
/// signals both timelines: uploads recorded since the last submission run before
/// the frame that uses them, and nothing waits for them.
///
/// A frame may be submitted in parts (<see cref="SubmitPartial" />, for a
/// readback that has to see the frame's work so far). Every command buffer
/// carries its own Frame timeline value, and all of them stay in this slot: the
/// uniform cursor keeps counting, so snapshots taken before a partial submit stay
/// valid after it.
/// </summary>
internal sealed unsafe class FrameSlot : IDisposable
{
    private readonly VulkanContext _context;
    private readonly FrameTimeline _timeline;
    private readonly UploadManager _uploads;
    private readonly ulong _alignment;
    private readonly ulong _regionStart;
    private readonly ulong _regionSize;
    private readonly VulkanBuffer _uniformRing;
    private readonly LatencySubmitTag _latency;
    // Allocated once and recycled: resetting the pool returns every one of them
    // to the initial state, where it can be begun again.
    private readonly List<CommandBuffer> _commandBuffers = new();
    private int _commandBuffersUsed;
    private ulong _cursor;
    private bool _disposed;
    private bool _frameCommands;

    /// <summary>The slot's position in the ring.</summary>
    public int Index { get; }

    /// <summary>Owned command pool for this reusable in-flight frame slot.</summary>
    public CommandPool CommandPool { get; }
    /// <summary>Current frame-slot recording command buffer.</summary>
    public CommandBuffer CommandBuffer { get; private set; }

    /// <summary>The Frame timeline value the command buffer being recorded signals when submitted.</summary>
    public ulong FrameValue { get; private set; }

    /// <summary>
    /// The value of this slot's newest accepted submission, 0 before the first.
    /// The next frame to use the slot waits for it.
    /// </summary>
    public ulong LastSignalledValue { get; private set; }

    /// <summary>Partial submissions in the current frame.</summary>
    public int PartialSubmits { get; private set; }

    public FrameSlot(VulkanContext context, FrameTimeline timeline, UploadManager uploads, VulkanBuffer uniformRing,
        ulong regionStart, ulong regionSize, int index = 0, LatencySubmitTag? latency = null)
    {
        _latency = latency ?? new LatencySubmitTag();
        _context = context;
        _timeline = timeline;
        _uploads = uploads;
        _uniformRing = uniformRing;
        _regionStart = regionStart;
        _regionSize = regionSize;
        _alignment = FrameRing.OffsetAlignment(context.Capabilities);
        Index = index;

        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            QueueFamilyIndex = context.GraphicsQueueFamily,
            Flags = CommandPoolCreateFlags.TransientBit,
        };
        VulkanResult.Check(context.Api.CreateCommandPool(context.Device, &poolInfo, null, out CommandPool commandPool),
            "vkCreateCommandPool for a frame slot");
        CommandPool = commandPool;
    }

    /// <summary>
    /// Recycles the slot for a frame whose first command buffer signals
    /// <paramref name="frameValue" />. The caller has already waited for the last
    /// submission that used the slot, so resetting the pool is legal.
    /// </summary>
    public void Begin(ulong frameValue)
    {
        VulkanResult.Check(_context.Api.ResetCommandPool(_context.Device, CommandPool, 0),
            "vkResetCommandPool for a frame slot");
        _cursor = 0;
        _commandBuffersUsed = 0;
        PartialSubmits = 0;
        FrameValue = frameValue;
        StartCommandBuffer();
    }

    private static long s_recordingSerials;

    /// <summary>
    /// Unique across every slot and every begin of <see cref="CommandBuffer" />: a
    /// recycled handle gets a new serial, so state remembered per command buffer
    /// (<see cref="DynamicStateCache" />) never outlives the recording it describes.
    /// </summary>
    public ulong RecordingSerial { get; private set; }

    /// <summary>
    /// A wait every slot shares: the next submission of frame commands waits on it
    /// at ALL_COMMANDS, then clears it. See <see cref="FrameRing.GateNextFrameSubmit" />.
    /// </summary>
    internal SubmitGate? Gate { get; set; }

    /// <summary>A later command buffer of this slot's frame began recording (slot index, buffer, frame commands).</summary>
    public Action<int, CommandBuffer, bool>? CommandsStarted { get; set; }

    /// <summary>The current command buffer is about to end for submission (slot index, buffer).</summary>
    public Action<int, CommandBuffer>? CommandsEnding { get; set; }

    private CommandBuffer BeginPooledCommandBuffer(string purpose)
    {
        Vk api = _context.Api;
        CommandBuffer commandBuffer;
        if (_commandBuffersUsed < _commandBuffers.Count)
        {
            commandBuffer = _commandBuffers[_commandBuffersUsed];
        }
        else
        {
            var allocateInfo = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = CommandPool,
                Level = CommandBufferLevel.Primary,
                CommandBufferCount = 1,
            };
            VulkanResult.Check(api.AllocateCommandBuffers(_context.Device, &allocateInfo, &commandBuffer),
                "vkAllocateCommandBuffers for " + purpose);
            _commandBuffers.Add(commandBuffer);
        }
        _commandBuffersUsed++;

        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        VulkanResult.Check(api.BeginCommandBuffer(commandBuffer, &begin),
            "vkBeginCommandBuffer for " + purpose);
        return commandBuffer;
    }

    private void StartCommandBuffer(bool frameCommands = true)
    {
        bool later = _commandBuffersUsed > 0;
        CommandBuffer commandBuffer = BeginPooledCommandBuffer("a frame slot");
        RecordingSerial = (ulong)System.Threading.Interlocked.Increment(ref s_recordingSerials);
        CommandBuffer = commandBuffer;
        _frameCommands = frameCommands;
        // The frame's first buffer is marked by the caller once the slot is its own.
        if (later) CommandsStarted?.Invoke(Index, commandBuffer, frameCommands);
        // The present command buffer is not the frame's: an upload recorded while
        // it is open goes into the batch, which rides the present submission.
        if (frameCommands) _uploads.OnFrameCommandsStarted(commandBuffer);
    }

    /// <summary>
    /// Bump-allocates uniform space in this slot's region of the shared ring.
    /// Returns false when the region is exhausted, which the caller reports
    /// rather than crashing on.
    /// </summary>
    public bool TryAllocateUniforms(int size, out RingAllocation allocation)
    {
        ulong aligned = (_cursor + _alignment - 1) / _alignment * _alignment;
        if (aligned + (ulong)size > _regionSize)
        {
            allocation = default;
            return false;
        }

        ulong absolute = _regionStart + aligned;
        allocation = new RingAllocation(
            _uniformRing.Handle, (uint)absolute, _uniformRing.Mapped + (int)absolute);
        _cursor = aligned + (ulong)size;
        return true;
    }

    /// <summary>
    /// Submits what the frame has recorded so far and continues in a new command
    /// buffer of this slot, under a newly reserved Frame value. Nothing waits and
    /// nothing is reset. The caller closes any open rendering scope first (and
    /// must not have an occlusion query open). Returns the value just signalled.
    /// </summary>
    public ulong SubmitPartial()
    {
        ulong submitted = FrameValue;
        Submit(default, default, default, 0);
        PartialSubmits++;
        FrameValue = _timeline.ReserveFrame();
        StartCommandBuffer();
        return submitted;
    }

    /// <summary>Ends one part of a frame with a DX12 fence handoff and continues
    /// recording. The wait is consumed at TRANSFER before shared images are used.</summary>
    public ulong SubmitExternalPartial(Semaphore sharedFence, ulong waitValue, ulong signalValue)
    {
        ulong submitted = FrameValue;
        Submit(default, default, default, 0, sharedFence, waitValue, signalValue);
        PartialSubmits++;
        FrameValue = _timeline.ReserveFrame();
        StartCommandBuffer();
        return submitted;
    }

    /// <summary>
    /// Closes the frame's command buffer and submits it (Submit A), signalling the
    /// Frame timeline to <see cref="FrameValue" />. Nothing waits. Returns the value
    /// signalled, which the present submission waits on.
    ///
    /// Every frame that begins must end here: a reserved Frame value that is never
    /// signalled holds back every deferred destruction recorded at or after it.
    /// </summary>
    public ulong EndFrameAndSubmit(XrFramePacing? pacing = null)
    {
        ulong submitted = FrameValue;
        Submit(default, default, default, 0, pacing: pacing);
        VulkanStats.NoteUniformRingUse(_cursor, _regionSize);
        return submitted;
    }

    /// <summary>
    /// After <see cref="EndFrameAndSubmit" /> and a successful acquire: starts the
    /// present command buffer (Submit B) in this slot under a newly reserved Frame
    /// value.
    /// </summary>
    public CommandBuffer BeginPresentCommands()
    {
        FrameValue = _timeline.ReserveFrame();
        StartCommandBuffer(frameCommands: false);
        return CommandBuffer;
    }

    /// <summary>
    /// Submits the present command buffer (Submit B): waits on the Frame timeline
    /// at <paramref name="renderValue" /> (TRANSFER and COLOR_ATTACHMENT_OUTPUT) and on the
    /// acquire semaphore at <paramref name="acquireStage" /> (TRANSFER or
    /// COLOR_ATTACHMENT_OUTPUT, never ALL_COMMANDS); signals the binary present
    /// semaphore and the Frame timeline. Returns the Frame value signalled.
    /// </summary>
    public ulong SubmitPresent(Semaphore acquireSemaphore, PipelineStageFlags acquireStage,
        ulong renderValue, Semaphore presentSemaphore)
    {
        PresentWaitStages.RequireAcquireStage(acquireStage);
        ulong submitted = FrameValue;
        Submit(acquireSemaphore, acquireStage, presentSemaphore, renderValue);
        return submitted;
    }

    /// <summary>
    /// Submits a Vulkan-to-DX12 handoff. The previous DX12 completion is waited
    /// on before touching imported images; the new fence value is signalled once
    /// all image copies and external ownership releases have completed.
    /// </summary>
    public ulong SubmitExternalPresent(ulong renderValue, Semaphore sharedFence,
        ulong previousDx12Value, ulong readyForDx12Value)
    {
        if (sharedFence.Handle == 0 || readyForDx12Value == 0 ||
            readyForDx12Value <= previousDx12Value)
            throw new ArgumentOutOfRangeException(nameof(readyForDx12Value));
        ulong submitted = FrameValue;
        Submit(default, default, default, renderValue, sharedFence,
            previousDx12Value, readyForDx12Value);
        return submitted;
    }

    /// <param name="waitSemaphore">A binary semaphore to wait on (the acquire semaphore), or none.</param>
    /// <param name="waitStage">The stage <paramref name="waitSemaphore" /> is waited on at.</param>
    /// <param name="signalSemaphore">A binary semaphore to signal (the present semaphore), or none.</param>
    /// <param name="frameWaitValue">A frame timeline value to wait on using the renderer's presentation frame-wait stage mask, or zero to omit the wait.</param>
    /// <param name="externalSemaphore">Borrowed external timeline semaphore used for the optional GPU wait and signal.</param>
    /// <param name="externalWaitValue">External completion value to wait for before shared-image ownership acquisition, or zero to omit the wait.</param>
    /// <param name="externalSignalValue">External timeline value to signal after this submission completes, or zero to omit the signal.</param>
    private void Submit(Semaphore waitSemaphore, PipelineStageFlags waitStage, Semaphore signalSemaphore,
        ulong frameWaitValue, Semaphore externalSemaphore = default,
        ulong externalWaitValue = 0, ulong externalSignalValue = 0, XrFramePacing? pacing = null)
    {
        Vk api = _context.Api;
        CommandBuffer commandBuffer = CommandBuffer;
        CommandsEnding?.Invoke(Index, commandBuffer);
        VulkanResult.Check(api.EndCommandBuffer(commandBuffer), "vkEndCommandBuffer for a frame submission");

        int waitCapacity = (_frameCommands ? Gate?.Count ?? 0 : 0) + 3;
        Semaphore* waits = stackalloc Semaphore[waitCapacity];
        ulong* waitValues = stackalloc ulong[waitCapacity];
        PipelineStageFlags* waitStages = stackalloc PipelineStageFlags[waitCapacity];
        uint waitCount = 0;
        // A present submission is not frame work: the gate waits for the frame's own
        // first submission, which the present copies already follow on this queue.
        if (_frameCommands && Gate is { } gate)
        {
            while (gate.TryTake(out Semaphore gateSemaphore, out ulong gateValue))
            {
                waits[waitCount] = gateSemaphore;
                waitValues[waitCount] = gateValue;
                waitStages[waitCount] = PipelineStageFlags.AllCommandsBit;
                waitCount++;
            }
        }
        if (waitSemaphore.Handle != 0)
        {
            waits[waitCount] = waitSemaphore;
            waitValues[waitCount] = 0;
            waitStages[waitCount] = waitStage;
            waitCount++;
        }
        if (frameWaitValue != 0)
        {
            waits[waitCount] = _timeline.Frame;
            waitValues[waitCount] = frameWaitValue;
            waitStages[waitCount] = PresentWaitStages.FrameWait;
            waitCount++;
        }
        if (externalWaitValue != 0)
        {
            waits[waitCount] = externalSemaphore;
            waitValues[waitCount] = externalWaitValue;
            // The shared-image acquire is a queue-family ownership operation.
            // Without ownership-transfer-use-all-stages, it has no defined
            // pipeline stage; TRANSFER alone does not order it after this wait.
            waitStages[waitCount] = PipelineStageFlags.AllCommandsBit;
            waitCount++;
        }

        // Binary present semaphore first (its value is ignored), then the Frame
        // timeline, then the Transfer timeline when an upload batch rides along.
        Semaphore* signals = stackalloc Semaphore[4];
        ulong* signalValues = stackalloc ulong[4];
        CommandBuffer* commandBuffers = stackalloc CommandBuffer[2];

        // The queue is shared with the swapchain's present and between-frames
        // upload submissions; see QueueLock. Counted as a wait like any other.
        long submitStart = VulkanStats.WaitStart();
        // The upload lock is held from taking the batch to the submit, so no
        // upload can land in a batch that is already closed, and Transfer values
        // reach the queue in the order they were reserved.
        _uploads.EnterSubmit();
        try
        {
            uint signalCount = 0;
            if (signalSemaphore.Handle != 0)
            {
                signals[signalCount] = signalSemaphore;
                signalValues[signalCount] = 0;
                signalCount++;
            }
            signals[signalCount] = _timeline.Frame;
            signalValues[signalCount] = FrameValue;
            signalCount++;
            if (externalSignalValue != 0)
            {
                signals[signalCount] = externalSemaphore;
                signalValues[signalCount] = externalSignalValue;
                signalCount++;
            }

            uint commandBufferCount = 0;
            bool uploads = _uploads.TakeOpenBatchLocked(out CommandBuffer uploadCommands, out ulong transferValue);
            if (uploads)
            {
                // First: it runs before the frame command buffer that samples what it wrote.
                commandBuffers[commandBufferCount++] = uploadCommands;
                signals[signalCount] = _timeline.Transfer;
                signalValues[signalCount] = transferValue;
                signalCount++;
            }
            commandBuffers[commandBufferCount++] = commandBuffer;

            var timelineInfo = new TimelineSemaphoreSubmitInfo
            {
                SType = StructureType.TimelineSemaphoreSubmitInfo,
                WaitSemaphoreValueCount = waitCount,
                PWaitSemaphoreValues = waitCount == 0 ? null : waitValues,
                SignalSemaphoreValueCount = signalCount,
                PSignalSemaphoreValues = signalValues,
            };

            var submit = new SubmitInfo
            {
                SType = StructureType.SubmitInfo,
                PNext = &timelineInfo,
                CommandBufferCount = commandBufferCount,
                PCommandBuffers = commandBuffers,
                WaitSemaphoreCount = waitCount,
                PWaitSemaphores = waitCount == 0 ? null : waits,
                PWaitDstStageMask = waitCount == 0 ? null : waitStages,
                SignalSemaphoreCount = signalCount,
                PSignalSemaphores = signals,
            };

            lock (_context.QueueLock)
            {
                if (signalSemaphore.Handle != 0)
                {
                    // Submit B releases the swapchain image to PRESENT_SRC with a
                    // synchronization-2 barrier. Name the present semaphore's
                    // ALL_COMMANDS signal scope explicitly so it includes that
                    // layout transition before vkQueuePresentKHR waits on it.
                    SubmitPresentWithSynchronization2(api, waits, waitValues, waitStages, waitCount,
                        commandBuffers, commandBufferCount, signals, signalValues, signalCount);
                }
                else
                {
                    if (pacing is not null)
                    {
                        pacing.Sample.RenderTimelineValue = FrameValue;
                        pacing.Sample.SubmitEnter = Stopwatch.GetTimestamp();
                    }
                    var result = api.QueueSubmit(_context.GraphicsQueue, 1, &submit, default(Fence));
                    if (pacing is not null) pacing.Sample.SubmitExit = Stopwatch.GetTimestamp();
                    VulkanResult.Check(result, "vkQueueSubmit for a frame");
                }
            }
            if (uploads) _timeline.NoteTransferSubmitted(transferValue);
            _uploads.OnFrameCommandsSubmittedLocked();
        }
        finally
        {
            _uploads.ExitSubmit();
        }
        VulkanStats.NoteWait(WaitSite.QueueSubmit, submitStart);
        _timeline.NoteFrameSubmitted(FrameValue);
        LastSignalledValue = FrameValue;
        LastSubmittedFrameId = _latency.FrameId;
    }

    private void SubmitPresentWithSynchronization2(Vk api, Semaphore* waits, ulong* waitValues,
        PipelineStageFlags* waitStages, uint waitCount, CommandBuffer* commandBuffers,
        uint commandBufferCount, Semaphore* signals, ulong* signalValues, uint signalCount)
    {
        SemaphoreSubmitInfo* waitInfos = stackalloc SemaphoreSubmitInfo[(int)waitCount];
        for (uint i = 0; i < waitCount; i++)
        {
            waitInfos[i] = new SemaphoreSubmitInfo
            {
                SType = StructureType.SemaphoreSubmitInfo,
                Semaphore = waits[i],
                Value = waitValues[i],
                StageMask = (PipelineStageFlags2)(ulong)waitStages[i],
            };
        }

        CommandBufferSubmitInfo* commandInfos = stackalloc CommandBufferSubmitInfo[(int)commandBufferCount];
        for (uint i = 0; i < commandBufferCount; i++)
        {
            commandInfos[i] = new CommandBufferSubmitInfo
            {
                SType = StructureType.CommandBufferSubmitInfo,
                CommandBuffer = commandBuffers[i],
            };
        }

        SemaphoreSubmitInfo* signalInfos = stackalloc SemaphoreSubmitInfo[(int)signalCount];
        for (uint i = 0; i < signalCount; i++)
        {
            signalInfos[i] = new SemaphoreSubmitInfo
            {
                SType = StructureType.SemaphoreSubmitInfo,
                Semaphore = signals[i],
                Value = signalValues[i],
                StageMask = PipelineStageFlags2.AllCommandsBit,
            };
        }

        var submit = new SubmitInfo2
        {
            SType = StructureType.SubmitInfo2,
            WaitSemaphoreInfoCount = waitCount,
            PWaitSemaphoreInfos = waitCount == 0 ? null : waitInfos,
            CommandBufferInfoCount = commandBufferCount,
            PCommandBufferInfos = commandInfos,
            SignalSemaphoreInfoCount = signalCount,
            PSignalSemaphoreInfos = signalInfos,
        };
        VulkanResult.Check(api.QueueSubmit2(_context.GraphicsQueue, 1, &submit, default(Fence)),
            "vkQueueSubmit2 for a present frame");
    }

    /// <summary>The frame associated with LastSignalledValue, including partial submits.</summary>
    public ulong LastSubmittedFrameId { get; private set; }

    /// <summary>Bytes consumed within this frame slot's uniform-ring region.</summary>
    public ulong UniformBytesUsed => _cursor;
    /// <summary>Byte capacity assigned to this frame slot's uniform-ring region.</summary>
    public ulong UniformCapacity => _regionSize;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _context.Api.DestroyCommandPool(_context.Device, CommandPool, null);
    }
}

/// <summary>
/// Rotates through a small number of frame slots, paced by the Frame timeline.
///
/// Two in flight is the default: enough to keep the GPU fed while the CPU records
/// the next frame, few enough that input latency stays close to what the OpenGL
/// path had. Frame generation will want a third later.
///
/// Frames use the slots in turn. Before a frame starts, it waits for the newest
/// Frame value its slot signalled: the end of the frame that last used it (or of
/// that frame's last partial submission). Without partial submissions that is
/// frame <c>n - FramesInFlight</c>. That wait is the only CPU wait the ring makes
/// in steady state.
///
/// The uniform ring is one buffer for the whole ring rather than one per slot,
/// with each slot bump-allocating inside its own slice. That is what lets
/// descriptor sets be written once and reused forever: the set names the buffer,
/// and the per-draw offset travels as a dynamic offset instead. A buffer per slot
/// would mean rewriting every set every frame, which is the cost this design
/// exists to avoid.
/// </summary>
internal sealed class FrameRing : IDisposable
{
    private readonly FrameSlot[] _slots;
    private readonly VulkanBuffer _uniformRing;
    private readonly FrameTimeline _timeline;
    private readonly RetireQueue _retired;
    private readonly UploadManager _uploads;
    private readonly VulkanAllocator _allocator;
    private readonly LatencySubmitTag _latency = new();
    private int _index = -1;
    private bool _disposed;

    public FrameRing(VulkanContext context, int framesInFlight = 2, ulong uniformRingSize = 32 * 1024 * 1024,
        ulong stagingPerSlot = UploadManager.DefaultStagingPerSlot)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framesInFlight);
        ulong alignment = OffsetAlignment(context.Capabilities);
        ulong regionSize = uniformRingSize / (ulong)framesInFlight / alignment * alignment;
        if (regionSize == 0) throw new ArgumentOutOfRangeException(nameof(uniformRingSize), "Each frame needs an aligned uniform region.");
        _allocator = context.Allocator;
        _slots = new FrameSlot[framesInFlight];
        FrameTimeline? timeline = null;
        UploadManager? uploads = null;
        VulkanBuffer? uniformRing = null;
        try
        {
            _timeline = timeline = new FrameTimeline(context);
            _retired = new RetireQueue(_timeline);
            _uploads = uploads = new UploadManager(context, _timeline, _retired, framesInFlight, stagingPerSlot);
            // Per-frame dynamic data: the ReBAR class, falling through to host memory
            // (counted and logged) when the cap or the device says no.
            // Storage usage too: a rewritten program's named blocks read their per-draw
            // snapshot from here as std140 storage buffers (shared layout, set 2).
            _uniformRing = uniformRing = new VulkanBuffer(context, uniformRingSize,
                BufferUsageFlags.UniformBufferBit | BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                MemoryPoolClass.ReBar);
            for (int i = 0; i < framesInFlight; i++)
            {
                _slots[i] = new FrameSlot(context, _timeline, _uploads, _uniformRing, regionSize * (ulong)i, regionSize, i,
                    _latency);
                _slots[i].Gate = _gate;
            }
        }
        catch
        {
            // No work has been submitted during construction.
            for (int i = _slots.Length - 1; i >= 0; i--) _slots[i]?.Dispose();
            uniformRing?.Dispose();
            uploads?.Dispose();
            timeline?.Dispose();
            throw;
        }
    }

    /// <summary>Number of reusable frame slots retained by this ring.</summary>
    public int FramesInFlight => _slots.Length;

    /// <summary>
    /// What every submit of this ring is tagged with (seam S4). The device sets
    /// the backend once and the frame id once per frame; the slots read it.
    /// </summary>
    public LatencySubmitTag Latency => _latency;

    /// <summary>
    /// Every ring offset is a legal uniform and storage buffer offset: both limits are
    /// powers of two, so the larger is a multiple of the smaller.
    /// </summary>
    internal static ulong OffsetAlignment(VulkanCapabilities capabilities) =>
        Math.Max(1UL, Math.Max(capabilities.MinUniformBufferOffsetAlignment, capabilities.MinStorageBufferOffsetAlignment));

    /// <summary>The Frame and Transfer timelines every submission signals.</summary>
    public FrameTimeline Timeline => _timeline;

    private readonly SubmitGate _gate = new();

    /// <summary>
    /// Makes the next frame submission wait on the GPU until <paramref name="semaphore" />
    /// reaches <paramref name="value" />. Used to keep another API's work on this GPU from
    /// running concurrently with the next frame (XeSS-FG's DX12 interpolation). The value
    /// must be signalled eventually, or the queue stalls. Distinct timelines accumulate;
    /// repeated waits on the same timeline retain its highest requested value.
    /// </summary>
    public void GateNextFrameSubmit(Semaphore semaphore, ulong value) => _gate.Set(semaphore, value);

    /// <summary>Drops a gate no submission has taken yet.</summary>
    public void ClearSubmitGate() => _gate.Clear();

    /// <summary>Drops only the unsubmitted wait belonging to this timeline.</summary>
    public void ClearSubmitGate(Semaphore semaphore) => _gate.Clear(semaphore);

    /// <summary>Installs command-buffer start and end hooks on every slot (GPU timestamps).</summary>
    public void SetCommandHooks(Action<int, CommandBuffer, bool>? started, Action<int, CommandBuffer>? ending)
    {
        foreach (FrameSlot slot in _slots)
        {
            slot.CommandsStarted = started;
            slot.CommandsEnding = ending;
        }
    }

    /// <summary>The upload batches every submission of this ring carries first.</summary>
    public UploadManager Uploads => _uploads;

    /// <summary>The buffer every uniform descriptor points at.</summary>
    public Buffer UniformBuffer => _uniformRing.Handle;

    /// <summary>Currently acquired frame slot; access requires an active ring frame.</summary>
    public FrameSlot Current => _index < 0
        ? throw new InvalidOperationException("BeginFrame has not been called yet")
        : _slots[_index];

    /// <summary>
    /// Starts the next frame: reserves its first Frame value, waits for the last
    /// submission of the frame that used its slot before, destroys whatever the
    /// timelines say is no longer referenced, and recycles the slot.
    /// </summary>
    public FrameSlot BeginFrame()
    {
        int index = (_index + 1) % _slots.Length;
        FrameSlot slot = _slots[index];

        ulong frameValue = _timeline.ReserveFrame();
        _timeline.WaitForFrame(slot.LastSignalledValue, WaitSite.FramePacing);
        _retired.Collect();
        // After the retirements: blocks they emptied start their empty-frame count.
        _allocator.AdvanceFrame();

        _index = index;
        slot.Begin(frameValue);
        return slot;
    }

    /// <summary>
    /// Submits the current frame's work so far and keeps recording it in the same
    /// slot; see <see cref="FrameSlot.SubmitPartial" />.
    /// </summary>
    public ulong SubmitPartial() => Current.SubmitPartial();

    /// <summary>Submits a partial frame with shared external timeline waits/signals while preserving frame identity.</summary>
    public ulong SubmitExternalPartial(Semaphore sharedFence, ulong waitValue,
        ulong signalValue) => Current.SubmitExternalPartial(sharedFence, waitValue, signalValue);

    /// <summary>Ends and submits the current frame (Submit A). Pairs with every BeginFrame. Returns its last Frame value.</summary>
    public ulong EndFrame(XrFramePacing? pacing = null) => Current.EndFrameAndSubmit(pacing);

    /// <summary>Starts the present command buffer; see <see cref="FrameSlot.BeginPresentCommands" />.</summary>
    public CommandBuffer BeginPresentCommands() => Current.BeginPresentCommands();

    /// <summary>Submits the present command buffer (Submit B); see <see cref="FrameSlot.SubmitPresent" />.</summary>
    public ulong SubmitPresent(Semaphore acquireSemaphore, PipelineStageFlags acquireStage,
        ulong renderValue, Semaphore presentSemaphore) =>
        Current.SubmitPresent(acquireSemaphore, acquireStage, renderValue, presentSemaphore);

    /// <summary>Submits copied images to the DX12 fence timeline.</summary>
    public ulong SubmitExternalPresent(ulong renderValue, Semaphore sharedFence,
        ulong previousDx12Value, ulong readyForDx12Value) =>
        Current.SubmitExternalPresent(renderValue, sharedFence,
            previousDx12Value, readyForDx12Value);

    /// <summary>
    /// Queues a resource for destruction once the GPU is done with it.
    ///
    /// Safe from any thread. The game's VAO and UBO finalizers call Dispose from
    /// the finalizer thread, so this cannot assume it is on the render thread;
    /// destruction happens at a later BeginFrame, which is.
    ///
    /// The resource is keyed on the newest Frame and Transfer values reserved so
    /// far (every command that could still name it carries one of them or an
    /// older one) and destroyed at the first frame start after both completed.
    /// </summary>
    public void DeferDeletion(IDisposable resource) => _retired.Retire(resource);

    /// <summary>Resources awaiting frame/transfer completion before disposal.</summary>
    public int PendingDeletionCount => _retired.PendingCount;

    /// <summary>Completes accepted work and frees its retired resources before replacement allocation.</summary>
    /// <remarks>The caller first submits any commands still recording. Unsubmitted retirement values stay queued.</remarks>
    internal void CollectCompletedRetirements()
    {
        RequireResourceLifetime();
        _timeline.WaitForFrame(_timeline.FrameSignalled, WaitSite.DeviceWaitIdle);
        _timeline.WaitForTransfer(_timeline.TransferSignalled, WaitSite.DeviceWaitIdle);
        _retired.Collect();
    }

    /// <summary>Rejects cleanup after the retirement queue retained a terminal release failure.</summary>
    internal void RequireResourceLifetime() => _retired.RequireLifetime();

    /// <summary>Teardown only: release vendor handles before their runtime is shut down.</summary>
    public int DrainRetirements()
    {
        RequireResourceLifetime();
        // Device idle covers every submitted frame. A command buffer still being recorded
        // cannot reach the GPU, so its retired resources may be destroyed as well.
        // Unlike Dispose, a failed wait must not fall through: the caller (NGX
        // shutdown) would release a feature a running evaluate still names and then
        // shut the runtime down under it. The failure was already reported; the
        // throw keeps the retired resources queued and stops that shutdown.
        if (!_timeline.WaitForSignalledFramesAtTeardown() ||
            !_timeline.WaitForSignalledTransfersAtTeardown())
        {
            throw new InvalidOperationException(
                "The Frame and Transfer timelines did not drain before teardown; retired resources stay queued.");
        }
        int pending = _retired.PendingCount;
        _retired.DisposeAll();
        return pending;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        RequireResourceLifetime();
        if (_disposed) return;
        _disposed = true;

        // Callers normally wait for the device to go idle first (VulkanDevice.Dispose
        // does); this covers the ones that did not, such as a test unwinding from a
        // failed assert. The last submission may still name everything below. The
        // wait never throws: a lost device is reported there and the ring is still
        // destroyed rather than leaked behind _disposed.
        _timeline.WaitForSignalledFramesAtTeardown();
        _uploads.Dispose();
        _retired.DisposeAll();
        foreach (FrameSlot slot in _slots) slot.Dispose();
        _uniformRing.Dispose();
        _timeline.Dispose();
    }
}

/// <summary>Pending timeline waits for the next frame submission (FrameRing.GateNextFrameSubmit).</summary>
internal sealed class SubmitGate
{
    private readonly List<(Semaphore Semaphore, ulong Value)> _waits = new();
    internal int Count => _waits.Count;

    /// <summary>Adds a timeline wait, retaining the highest value for that semaphore.</summary>
    public void Set(Semaphore semaphore, ulong value)
    {
        if (value == 0) { Clear(semaphore); return; }
        if (semaphore.Handle == 0) throw new ArgumentException("A submit gate requires a live timeline semaphore.", nameof(semaphore));
        for (int i = 0; i < _waits.Count; i++)
            if (_waits[i].Semaphore.Handle == semaphore.Handle)
            {
                _waits[i] = (semaphore, Math.Max(_waits[i].Value, value));
                return;
            }
        _waits.Add((semaphore, value));
    }

    /// <summary>Clears all unsubmitted timeline waits.</summary>
    public void Clear() => _waits.Clear();

    /// <summary>Clears only this timeline's unsubmitted wait.</summary>
    public void Clear(Semaphore semaphore) => _waits.RemoveAll(wait => wait.Semaphore.Handle == semaphore.Handle);

    /// <summary>Consumes one pending timeline wait.</summary>
    public bool TryTake(out Semaphore semaphore, out ulong value)
    {
        if (_waits.Count == 0) { semaphore = default; value = 0; return false; }
        (semaphore, value) = _waits[^1];
        _waits.RemoveAt(_waits.Count - 1);
        return true;
    }
}
