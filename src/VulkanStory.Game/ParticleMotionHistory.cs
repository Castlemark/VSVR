using System.Runtime.CompilerServices;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

/// <summary>Tracks rendered particle transforms by spawn identity, independently of pool order and worker-buffer reuse.</summary>
/// <remarks>
/// Producer postfixes associate each pooled particle spawn with a fresh token and write that
/// token beside its original instance-buffer slot. Mesh upload copies tokens and current
/// position/scale/direction before the producer buffer is reused. Render preparation advances
/// history by temporal frame identity and returns a separate GPU instance stream. Weak tables
/// follow particle, producer-array and mesh lifetimes; per-mesh samples retain spawn tokens
/// only until they expire from rendered history. Mutable entries have no independent locking:
/// callers must preserve the original producer-to-upload handoff, and upload/render access to
/// one mesh must remain serialized by the session owner.
/// </remarks>
internal static class ParticleMotionHistory
{
    /// <summary>Identity of the current spawn occupying one pooled particle object; respawn replaces the token.</summary>
    private sealed class Spawn { internal object Token = new(); }
    /// <summary>Producer-slot identities stored beside one original four-float instance array.</summary>
    /// <param name="count">Number of complete four-float instance records in the original array.</param>
    private sealed class BufferTokens(int count) { internal readonly object?[] Tokens = new object?[count]; }
    /// <summary>Current and previous uploaded transforms for one spawn token.</summary>
    /// <remarks>Frame stamps rotate once per rendered frame, so repeated draws compare with the preceding frame rather than an earlier draw in the same frame.</remarks>
    private sealed class Sample
    {
        internal float[] State = new float[10], Previous = new float[10];
        internal long Frame = -1, PreviousFrame = -1;
        internal int Flags, PreviousFlags;
    }
    /// <summary>Copied upload data, token-keyed rendered samples and reusable GPU payload owned by one original mesh.</summary>
    /// <remarks>
    /// Current contains ten transform floats (position, scale and direction) produced by
    /// the original CPU particle update. Payload retains eleven vertex-input floats.
    /// These arrays are CPU storage; the renderer copies Payload into its separately owned
    /// previous-particle vertex buffer before the next preparation can overwrite it.
    /// </remarks>
    private sealed class MeshHistory
    {
        internal float[] Current = [];
        internal object?[] Tokens = [];
        internal int[] Flags = [];
        internal int UploadedCount;
        internal readonly ConditionalWeakTable<TemporalFrameState, RenderHistory> Views = new();
        internal int ValidCount;
    }

    private sealed class RenderHistory
    {
        internal readonly Dictionary<object, Sample> Samples = new();
        internal readonly List<object> Expired = new();
        internal long Frame = -1;
        internal float[] Payload = [];
    }
    private static readonly ConditionalWeakTable<ParticleGeneric, Spawn> Spawns = new();
    private static readonly ConditionalWeakTable<float[], BufferTokens> Buffers = new();
    private static readonly ConditionalWeakTable<MeshRef, MeshHistory> Meshes = new();

    /// <summary>Changes identity when a pooled particle is spawned again.</summary>
    /// <param name="particle">Original pooled particle whose new spawn must not inherit the previous occupant's motion.</param>
    /// <remarks>Called after the original spawn operation. The weak association retains no particle beyond its original lifetime.</remarks>
    internal static void Spawned(ParticleGeneric particle) => Spawns.GetValue(particle, _ => new Spawn()).Token = new object();

    /// <summary>Records the identity paired with one original producer's four-float instance record.</summary>
    /// <param name="particle">Original particle contributing the just-written instance.</param>
    /// <param name="buffer">Original producer mesh buffer containing position xyz and scalar scale in CustomFloats.</param>
    /// <param name="position">Float cursor after the original producer advanced past its four-float record; the recorded slot is position divided by four minus one.</param>
    /// <remarks>Missing float storage, cursors before the first complete record and slots outside the array are ignored. The caller retains producer-buffer ownership.</remarks>
    internal static void Produced(ParticleGeneric particle, MeshData buffer, int position)
    {
        if (buffer.CustomFloats?.Values is not { } values || position < 4) return;
        var tokens = Buffers.GetValue(values, value => new BufferTokens(value.Length / 4));
        int index = position / 4 - 1;
        if ((uint)index < tokens.Tokens.Length) tokens.Tokens[index] = Spawns.GetValue(particle, _ => new Spawn()).Token;
    }

    /// <summary>Copies producer identities and actual uploaded position/scale/direction before a worker can reuse its buffer.</summary>
    /// <param name="mesh">Original mesh receiving the instance update; its weak association owns the copied history.</param>
    /// <param name="data">Producer output with four floats and twelve custom bytes per instance; the first four bytes encode normalized direction.</param>
    /// <remarks>
    /// Called at the mesh-update boundary before backend upload. Copies only records supported
    /// by the float count, token capacity and byte-array capacity. Scalar scale is repeated for
    /// all three GPU scale components. Missing/unrecognized producer storage discards existing
    /// mesh history. The copied arrays no longer depend on subsequent worker writes;
    /// the original handoff must prevent concurrent mutation while the copy is in progress.
    /// </remarks>
    internal static void Uploaded(MeshRef mesh, MeshData data)
    {
        if (data.CustomFloats?.Values is not { } floats || !Buffers.TryGetValue(floats, out var identities) ||
            data.CustomBytes?.Values is not { } bytes)
        {
            Meshes.Remove(mesh);
            return;
        }
        int count = Math.Min(data.CustomFloats.Count / 4, Math.Min(identities.Tokens.Length, bytes.Length / 12));
        var history = Meshes.GetValue(mesh, _ => new MeshHistory());
        if (history.Current.Length < count * 10) Array.Resize(ref history.Current, Math.Max(count * 10, history.Current.Length * 2));
        if (history.Tokens.Length < count) Array.Resize(ref history.Tokens, Math.Max(count, history.Tokens.Length * 2));
        if (history.Flags.Length < count) Array.Resize(ref history.Flags, Math.Max(count, history.Flags.Length * 2));
        if (history.UploadedCount > count) Array.Clear(history.Tokens, count, history.UploadedCount - count);
        history.UploadedCount = count;
        Array.Copy(identities.Tokens, history.Tokens, count);
        for (int i = 0; i < count; i++)
        {
            int target = i * 10;
            history.Flags[i] = data.Flags is { } flags && i < flags.Length ? flags[i] : 0;
            Array.Copy(floats, i * 4, history.Current, target, 3);
            history.Current[target + 3] = history.Current[target + 4] = history.Current[target + 5] = floats[i * 4 + 3];
            for (int j = 0; j < 4; j++) history.Current[target + 6 + j] = bytes[i * 12 + j] / 255f;
        }
    }

    /// <summary>Returns previous rendered instance state, invalidating new/revived/missing/reset particles.</summary>
    /// <param name="mesh">Original uploaded mesh whose copied particle identities and state should be consumed.</param>
    /// <param name="quantity">Nonnegative instance count for this draw; missing uploaded records invalidate the entire payload.</param>
    /// <param name="frame">Session temporal state supplying the current rendered-frame index and history reset flag.</param>
    /// <returns>
    /// Borrowed array of eleven floats per instance, with all records invalid when mesh
    /// history is absent or the requested count exceeds it. Each record contains previous position xyz, previous
    /// scale xyz, previous direction xyzw and a final validity value of zero or one.
    /// </returns>
    /// <remarks>
    /// Render-thread use only. A valid token must have been sampled in the immediately preceding
    /// rendered frame and the current temporal frame must not reset history. Invalid records
    /// repeat current uploaded state with validity zero. Samples older than the preceding frame
    /// are removed once per new frame. Consume or copy the returned array before another Prepare
    /// call for this mesh; repeated draws reuse its storage while retaining the same previous frame.
    /// GPU allocation, upload and retirement belong to the renderer, not this CPU history owner.
    /// </remarks>
    internal static ReadOnlySpan<float> Prepare(MeshRef mesh, int quantity, TemporalFrameState frame)
    {
        var upload = Meshes.GetValue(mesh, _ => new MeshHistory());
        var history = upload.Views.GetValue(frame, _ => new RenderHistory());
        int floats = checked(quantity * 11);
        if (history.Payload.Length < floats) Array.Resize(ref history.Payload, Math.Max(floats, history.Payload.Length * 2));
        upload.ValidCount = 0;
        if (quantity > upload.UploadedCount)
        {
            Array.Clear(history.Payload);
            return history.Payload.AsSpan(0, floats);
        }
        if (history.Frame != frame.FrameIndex)
        {
            history.Expired.Clear();
            foreach (var entry in history.Samples)
                if (entry.Value.Frame < frame.FrameIndex - 1) history.Expired.Add(entry.Key);
            foreach (var key in history.Expired) history.Samples.Remove(key);
            history.Frame = frame.FrameIndex;
        }
        for (int i = 0; i < quantity; i++)
        {
            object? token = upload.Tokens[i];
            Sample? sample = null;
            if (token != null && !history.Samples.TryGetValue(token, out sample))
                history.Samples[token] = sample = new Sample();
            if (sample != null && sample.Frame != frame.FrameIndex)
            {
                (sample.State, sample.Previous) = (sample.Previous, sample.State);
                sample.PreviousFrame = sample.Frame;
                sample.PreviousFlags = sample.Flags;
                sample.Frame = frame.FrameIndex;
            }
            bool valid = !frame.Reset && sample is { PreviousFrame: >= 0 } && sample.PreviousFrame == frame.FrameIndex - 1 &&
                sample.PreviousFlags == upload.Flags[i];
            if (sample != null) sample.Flags = upload.Flags[i];
            if (valid) upload.ValidCount++;
            if (sample != null) Array.Copy(upload.Current, i * 10, sample.State, 0, 10);
            float[] selected = valid ? sample!.Previous : sample?.State ?? upload.Current;
            int sourceOffset = sample == null ? i * 10 : 0;
            Array.Copy(selected, sourceOffset, history.Payload, i * 11, 10);
            history.Payload[i * 11 + 10] = valid ? 1f : 0f;
        }
        return history.Payload.AsSpan(0, floats);
    }
    internal static int ValidInstances(MeshRef mesh) => Meshes.TryGetValue(mesh, out var history) ? history.ValidCount : 0;
}
