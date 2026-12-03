using Vintagestory.Client;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    internal int CurrentTargetId { get; set; } = PassDeclaration.DefaultFramebuffer;
    internal PassDeclaration? StatedPass { get; set; }
    internal long StatedDraws { get; private set; }
    private readonly HashSet<int> reportedDrawRefusals = new();
    private string? lastStatedDrawRefusal;

    private bool RecordStatedDraw(VAO? mesh, int instances, int[]? starts, int[]? sizes, int groups, bool requirePipeline = false)
    {
        var renderer = RequireDevice();
        lastStatedDrawRefusal = null;
        if (mesh is not null && (mesh.VaoId == 0 || mesh.Disposed)) return false;
        if (StatedProgram <= 0) { RejectSceneDraw("stated draw has no program"); return false; }
        int id = mesh is null ? 0 : MeshHandle(mesh);
        RuntimeStats.drawCallsCount++;
        PassDeclaration? declaration = StatedPass?.FramebufferId == CurrentTargetId ? StatedPass : StageDrawDeclaration();
        bool splitItems = SeparatesGridItems;
        bool stereoShelf = MirrorsStereoShelf(CurrentTargetId);
        if (stereoShelf)
            SetShelfItemProjection(renderer, shelfLeftProjection);
        bool drawn = StatedDraw.Record(renderer, Stated, StatedProgram, CurrentTargetId,
            id, instances, starts, sizes, groups, out string? refusal, declaration, requirePipeline);
        if (splitItems && drawn)
            RecordSeparatedShelfDraw(renderer, id, instances, starts, sizes, groups, requirePipeline);
        else if (stereoShelf && drawn)
        {
            SetShelfItemProjection(renderer, shelfRightProjection);
            bool mirrorDrawn = StatedDraw.Record(renderer, Stated, StatedProgram, stereoShelfTarget,
                id, instances, starts, sizes, groups, out string? mirrorRefusal, requirePipeline: requirePipeline,
                blendTarget: CurrentTargetId);
            if (mirrorDrawn) { StatedDraws++; RuntimeStats.drawCallsCount++; }
            else RefuseStereoShelf(StatedProgram, mirrorRefusal ?? "alternate draw did not record");
        }
        else if (stereoShelf || splitItems) RefuseStereoShelf(StatedProgram, refusal ?? "primary draw did not record");
        if (drawn && MirrorsHotbarItems(CurrentTargetId))
            RecordHotbarStereoDraw(renderer, Stated, CurrentTargetId, StatedProgram, id, instances,
                starts, sizes, groups, requirePipeline, allowProjection: true);
        lastStatedDrawRefusal = refusal;
        if (drawn) { StatedDraws++; return true; }
        RuntimeStats.drawCallsCount--;
        RejectSceneDraw("stated draw: " + (refusal ?? "no refusal detail"));
        if (refusal != null && reportedDrawRefusals.Add(StatedProgram))
            Console.Error.WriteLine("VulkanStory: draw of program #" + StatedProgram + " dropped: " + refusal);
        return false;
    }
    internal void RenderMesh(MeshRef mesh)
    {
        var renderer = RequireDevice();
        RuntimeStats.drawCallsCount++;
        var vao = (VAO)mesh;
        if (vao.VaoId == 0 || vao.Disposed)
            throw new ArgumentException(vao.VaoId == 0 ? "Fatal: Trying to render an uninitialized mesh" : "Fatal: Trying to render a disposed mesh");
        RuntimeStats.drawCallsCount--; // Retained stated helper counts only draws it records.
        if (VrMapAnnotationCapture.TryRecord(this, renderer)) return;
        bool motion = BeginAnimatedMotionWrite() || BeginRigidEntityMotionWrite(mesh);
        try { RecordStatedDraw(vao, 1, null, null, 0); }
        finally { if (motion) EndMotionWrite(); }
    }
    internal void RenderMesh(MeshRef mesh, int[] starts, int[] sizes, int groups, bool useSsbo)
    {
        RequireDevice();
        // Pools draw even when culling left no ranges; GL's MultiDrawElements treats that as a no-op, not a refused scene draw.
        if (groups <= 0) return;
        // SSBO storage/index selection is part of the retained mesh's native layout.
        if (TryDrawChunkPoolNative((VAO)mesh, starts, sizes, groups)) return;
        if (TryDrawDecalPoolNative(mesh, starts, sizes, groups)) return;
        bool motion = BeginAnimatedMotionWrite() || BeginRigidEntityMotionWrite(mesh);
        try { RecordStatedDraw((VAO)mesh, 1, starts, sizes, groups); }
        finally { if (motion) EndMotionWrite(); }
    }
    /// <summary>Draws the adapter-owned mesh with the requested instance count and the current retained render state.</summary>
    /// <param name="mesh">Owned original mesh reference.</param>
    /// <param name="quantity">Instance count passed to the backend draw.</param>
    internal void RenderMeshInstanced(MeshRef mesh, int quantity)
    {
        RequireDevice();
        bool motion = false;
        if (quantity > 0 && aoTemporal?.EntityMotion.Enabled == true && aoTemporal.State.JitterActive &&
            Vintagestory.Client.NoObf.ShaderProgramBase.CurrentShaderProgram is { PassName: "instanced" } program &&
            program.HasUniform("prevProjectionMatrix"))
        {
            aoTemporal.InstanceMotion.ApplyPassUniforms(program);
            motion = BeginMotionWrite(aoTemporal);
        }
        try { if (quantity > 0) RecordStatedDraw((VAO)mesh, quantity, null, null, 0); }
        finally { if (motion) EndMotionWrite(); }
    }
    internal void RenderFullscreenTriangle(MeshRef mesh) => RecordStatedDraw(null, 1, null, null, 0);
}
