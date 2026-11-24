using Silk.NET.Vulkan;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

// Retained native mesh cache/fixed-state comparisons; baseline 386e0d05386d0b228b439d09aeca851428f7bbf3.
internal sealed partial class GameGraphicsAdapter
{
    private sealed class NativeMeshPass
    {
        public NativeMeshPass(string passName, string[] uniforms, string[] samplers)
        {
            PassName = passName;
            UniformNames = uniforms;
            SamplerNames = samplers;
            Uniforms = new NativeUniform[uniforms.Length];
            Samplers = new NativeSamplerSlot[samplers.Length];
        }

        public string PassName { get; }
        public string[] UniformNames { get; }
        public string[] SamplerNames { get; }

        /// <summary>Resolved once per pipeline, never by name per draw.</summary>
        public NativeUniform[] Uniforms;
        public NativeSamplerSlot[] Samplers;

        public NativePipeline? Pipeline;
        public RenderTargetFormats? Formats;
        public int LayoutId = -1;
        public bool Reported;

        public void Adopt(NativePipeline pipeline, RenderTargetFormats formats, int layoutId)
        {
            Pipeline = pipeline;
            Formats = formats;
            LayoutId = layoutId;
            for (int i = 0; i < UniformNames.Length; i++) Uniforms[i] = pipeline.Uniform(UniformNames[i]);
            for (int i = 0; i < SamplerNames.Length; i++) Samplers[i] = pipeline.Sampler(SamplerNames[i]);
        }
    }

    /// <summary>
    /// The pipeline for one mesh program against one target and one mesh shape, rebuilt only
    /// when the program was relinked, the target's formats changed or the mesh's layout did.
    /// </summary>
    /// <param name="pass">Per-pass cache and pre-resolved uniform/sampler slots.</param>
    /// <param name="program">Original shader program whose backend identifier selects code.</param>
    /// <param name="formats">
    /// The draw's target formats for its selected colour slots, as the caller already read them
    /// through <see cref="VulkanDevice.NativeTargetFormats" />.
    /// </param>
    /// <param name="layoutId">Retained vertex layout identifier.</param>
    /// <param name="description">Requested fixed draw state, completed with program/layout/target formats.</param>
    /// <param name="reuseDescription">The caller will edit the description again; retain a copy on a cache miss.</param>
    /// <returns>Matching live pipeline, or null after pipeline refusal.</returns>
    private NativePipeline? NativeMeshPipelineFor(NativeMeshPass pass, ShaderProgramBase program,
        RenderTargetFormats formats, int layoutId, NativePipelineDescription description, bool reuseDescription = false)
    {
        if (pass.Pipeline != null && pass.Pipeline.ProgramId == program.ProgramId &&
            formats.Equals(pass.Formats) && pass.LayoutId == layoutId &&
            SameFixedState(pass.Pipeline.Description, description) && RequireDevice().IsNativePipelineLive(pass.Pipeline))
        {
            return pass.Pipeline;
        }

        description.ProgramId = program.ProgramId;
        description.PassName = pass.PassName;
        description.VertexLayoutId = layoutId;
        description.Targets = formats;

        NativePipeline? pipeline = RequireDevice().RequestNativePipeline(description, out string error, reuseDescription);
        if (pipeline == null)
        {
            if (!pass.Reported)
            {
                pass.Reported = true;
                platform!.Logger.Warning("VulkanStory: no native pipeline for '{0}': {1}", pass.PassName, error);
            }
            pass.Pipeline = null;
            return null;
        }

        pass.Reported = false;
        pass.Adopt(pipeline, formats, layoutId);
        return pipeline;
    }

    /// <summary>
    /// Whether two descriptions ask for the same fixed state, which is what makes the cached
    /// pipeline of a <see cref="NativeMeshPass" /> usable for the next draw through it.
    ///
    /// Without this the one-entry cache answered any request for the same program, target and
    /// mesh shape with the pipeline it happened to build first: the aiming reticle's 0.5 and
    /// 1.0 line widths would then both rasterize at whichever came first, and a system that
    /// turns blending on and off between draws would blend both or neither. The device's own
    /// table keys on all of it (NativePipelineCacheKey), so falling through to
    /// <see cref="VulkanDevice.RequestNativePipeline" /> costs a dictionary lookup, not a
    /// pipeline.
    /// </summary>
    private static bool SameFixedState(NativePipelineDescription cached, NativePipelineDescription wanted)
    {
        if (cached.DepthTest != wanted.DepthTest || cached.DepthWrite != wanted.DepthWrite ||
            cached.StencilTest != wanted.StencilTest ||
            !StencilStateKey.Same(cached.StencilFront, wanted.StencilFront) ||
            !StencilStateKey.Same(cached.StencilBack, wanted.StencilBack) ||
            cached.BlendConstants != wanted.BlendConstants ||
            cached.RasterizerDiscard != wanted.RasterizerDiscard ||
            cached.DepthCompare != wanted.DepthCompare || cached.Cull != wanted.Cull ||
            cached.FrontFace != wanted.FrontFace || cached.Topology != wanted.Topology ||
            cached.PolygonMode != wanted.PolygonMode || cached.SamplesBoundDepth != wanted.SamplesBoundDepth ||
            !cached.LineWidth.Equals(wanted.LineWidth) || cached.Blend.Length != wanted.Blend.Length)
        {
            return false;
        }
        for (int i = 0; i < cached.Blend.Length; i++)
        {
            if (!cached.Blend[i].Equals(wanted.Blend[i])) return false;
        }
        return true;
    }

    private readonly Dictionary<(string Name, int Target), string> nativeTargetPassNames = new();

    private string NativeTargetPassName(string name, int target)
    {
        var key = (name, target);
        if (nativeTargetPassNames.TryGetValue(key, out string? expanded)) return expanded;
        if (nativeTargetPassNames.Count >= 256) nativeTargetPassNames.Clear();
        expanded = name + "/" + target;
        nativeTargetPassNames.Add(key, expanded);
        return expanded;
    }

    /// <summary>
    /// A native pass drawn with the stated viewport: what the client last set through
    /// glViewport, which a framebuffer bind does not change.
    /// </summary>
    /// <param name="name">Pass name the declaration coalesces on.</param>
    /// <param name="framebufferId">Backend target identifier.</param>
    /// <param name="colorSlots">Colour slots the pass writes.</param>
    /// <param name="reads">Textures the pass samples.</param>
    /// <param name="flags">Pass scheduling flags.</param>
    /// <param name="reuse">Optional caller-owned description, not in use by an open pass.</param>
    /// <returns>The filled description; the caller hands it to BeginNativePass.</returns>
    private NativePassDescription StatedViewportPass(string name, int framebufferId, uint colorSlots, int[] reads,
        PassFlags flags, NativePassDescription? reuse = null)
    {
        Rect2D viewport = Stated.Viewport;
        var pass = reuse ?? new NativePassDescription();
        pass.Name = name;
        pass.FramebufferId = framebufferId;
        pass.ColorSlots = colorSlots;
        pass.Reads = reads;
        pass.Flags = flags;
        pass.ViewportX = viewport.Offset.X;
        pass.ViewportY = viewport.Offset.Y;
        pass.ViewportWidth = (int)viewport.Extent.Width;
        pass.ViewportHeight = (int)viewport.Extent.Height;
        return pass;
    }
}
