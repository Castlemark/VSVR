using Silk.NET.Vulkan;
using System.Runtime.InteropServices;
using VulkanStory.Render.Vulkan.Core;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    // Right visibility isn't known when the left body is submitted. Retain its
    // expected right inputs, not a reference to the mutable UBO or program shadow.
    internal sealed class EntityView
    {
        internal byte[] Record = [], Push = [], Pose = [], PreviousPose = [];
        internal int Layer;
    }

    private ReadOnlySpan<byte> EntityBlock(string name) =>
        _clientUniformBuffers.BoundBlocks.TryGetValue(name, out int handle) &&
        _clientUniformBuffers.Buffers.TryGetValue(handle, out var buffer) ? buffer.Shadow : default;

    internal bool MatchesEntityView(EntityView view, int program, int target, bool motion)
    {
        var source = _programs[program];
        return terrainLayers[view.Layer].Formats!.Equals(NativeTargetFormats(target, uint.MaxValue)) &&
            source.UniformShadow.AsSpan().SequenceEqual(view.Record) &&
            source.PushShadow.AsSpan().SequenceEqual(view.Push) &&
            EntityBlock("Animation").SequenceEqual(view.Pose) &&
            (!motion || EntityBlock("AnimationPrev").SequenceEqual(view.PreviousPose));
    }

    private long EntityLayerBytes(int target)
    {
        var scene = _targets.Get(target)!;
        var formats = NativeTargetFormats(target, uint.MaxValue)!;
        return 2L * scene.Width * scene.Height * (4 + formats.ColorFormats.Sum(f => f switch
        {
            Format.Undefined => 0,
            Format.R16G16B16A16Sfloat => 8,
            _ => 4
        }));
    }

    internal string? PrepareEntityView(EntityView view, NativePipeline stock, int target, int layer,
        bool motion, WorldEyeInputs right, ref long budget, out NativePipeline? pipeline, out int framebuffer)
    {
        pipeline = null;
        framebuffer = 0;
        var source = stock.Program;
        string variant = NativeVariantOf(stock.ProgramId);
        if (!source.IsNative || variant.Contains("ALLOWDEPTHOFFSET=1") || variant.Contains("USEOIT=1") ||
            source.PushShadow == null || EntityBlock("Animation").IsEmpty ||
            (motion && EntityBlock("AnimationPrev").IsEmpty))
            return "custom, depth-offset, OIT or missing pose";
        // The layer stores the closest surviving cutout, not a stack of
        // translucent surfaces. Keep fades and flicker on the scene blend path.
        Span<byte> color = stackalloc byte[16], model = stackalloc byte[64], value = stackalloc byte[4];
        if (!CopyWorldUniform(source, "renderColor", "vec4", color) || BitConverter.ToSingle(color[12..]) != 1 ||
            !CopyWorldUniform(source, "glitchFlicker", "int", value) ||
            (BitConverter.ToInt32(value) > 0 && (!CopyWorldUniform(source, "glitchEffectStrength", "float", value) ||
                BitConverter.ToSingle(value) > 0)) ||
            !CopyWorldUniform(source, "modelMatrix", "mat4", model) ||
            !CopyWorldUniform(source, "viewDistance", "float", value))
            return "translucent, flickering or unknown material";
        float x = BitConverter.ToSingle(model[48..]), z = BitConverter.ToSingle(model[56..]);
        if (MathF.Sqrt(x * x + z * z) + 4 >= .75f * BitConverter.ToSingle(value))
            return "distance fade";
        if (!PrepareOpaqueViews(stock.ProgramId, target, uint.MaxValue, out int stereo))
            return "incompatible native shader or target";
        long bytes = EntityLayerBytes(target);
        if (bytes > budget) return "ordered layer memory limit";

        static void Save(ref byte[] destination, ReadOnlySpan<byte> data)
        {
            if (destination.Length != data.Length) destination = new byte[data.Length];
            data.CopyTo(destination);
        }
        Save(ref view.Record, source.UniformShadow);
        Save(ref view.Push, source.PushShadow);
        Save(ref view.Pose, EntityBlock("Animation"));
        if (motion) Save(ref view.PreviousPose, EntityBlock("AnimationPrev"));

        bool Expect(string name, float[] values)
        {
            if (!source.Interface.MembersByName.TryGetValue(name, out var member) || member.Size != 64) return false;
            MemoryMarshal.AsBytes(values.AsSpan(0, 16)).CopyTo(view.Record.AsSpan(member.Offset, 64));
            return true;
        }
        if (!Expect("viewMatrix", right.View) || !Expect("projectionMatrix", right.Projection) ||
            (motion && (!Expect("prevViewMatrix", right.PreviousView) || !Expect("prevProjectionMatrix", right.PreviousProjection))))
            return "nonstandard matrix layout";

        view.Layer = layer;
        framebuffer = AcquireTerrainLayer(layer, target, uint.MaxValue);
        pipeline = RequestNativePipeline(new NativePipelineDescription
        {
            ProgramId = stereo, VertexLayoutId = stock.Description.VertexLayoutId,
            Targets = NativeTargetFormats(framebuffer, uint.MaxValue)!,
            DepthTest = true, DepthWrite = true, Blend = OpaqueLayerWrites
        }, out string error);
        if (pipeline == null) return error;
        budget -= bytes;
        pipeline.Program.SetUniform(0, source.UniformShadow);
        source.PushShadow.CopyTo(pipeline.Program.PushShadow!, 0);
        BindRightWorld(pipeline, right);
        return null;
    }
}
