using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal static class OpenXrFramePolicy
{
    private static ProcessRuntime? runtime;

    internal static void Bind(ProcessRuntime owner)
    {
        if (runtime != null) throw new InvalidOperationException("OpenXR frame routing already has an owner.");
        runtime = owner;
    }
    internal static void Unbind(ProcessRuntime owner)
    {
        if (ReferenceEquals(runtime, owner)) runtime = null;
    }

    private static bool TrySession(out GameRenderSession session)
    {
        session = null!;
        return runtime?.Routing.RoutingEnabled == true && ScreenManager.Platform is ClientPlatformWindows platform &&
            runtime.TrySession(platform, out session);
    }

    internal static bool IsRunning => TrySession(out var session) && session.OpenXrRunning;

    // Stock lift and speed read Pitch directly. Scope the override to ApplyFlying
    // rather than rewriting each read, and restore the exact object even on throw.
    internal readonly record struct GlideScope(EntityPos Position, float Original);

    internal static void BeginGlide(Entity __1, EntityPos __2, EntityControls __3, out GlideScope? __state)
    {
        __state = null;
        if (!__3.Gliding || __1.World is not ClientMain client || !ReferenceEquals(client.EntityPlayer, __1) ||
            !TryEyeSession(out var session) || !session.Input.Input.OwnsGameplay(client) ||
            session.Input.Input.GlidePitch is not { } pitch) return;
        __state = new GlideScope(__2, __2.Pitch);
        __2.Pitch = pitch;
    }

    internal static void EndGlide(GlideScope? __state)
    {
        if (__state is { } scope) scope.Position.Pitch = scope.Original;
    }

    // Stock OnFrame skips body rotation without desktop mouse capture.
    internal static void ApplyPlayerFacing(EntityPlayer ___entityPlayer)
    {
        if (TrySession(out var session) && session.OpenXrRunning)
            session.Input.Input.ApplyPlayerFacing(___entityPlayer);
    }

    internal static bool IsRightEye() => TrySession(out var session) && session.OpenXrEye == 1;
    internal static bool AdvanceLogicalFrame() => !IsRightEye();
    internal static int FrameCounterStep() => IsRightEye() ? 0 : 1;

    internal static bool UpdatePoolView(MeshDataPoolMasterManager pool, float dt, float[] modelView, float[] shadow)
    {
        if (!IsRightEye()) return true;
        // Only the view changes; the delayed-removal queues advance once per frame.
        pool.currentDt = dt;
        pool.currentModelViewMatrix = modelView;
        pool.shadowMVPMatrix = shadow;
        return false;
    }

    internal static void Animate(IAnimationManager animator, float dt)
    {
        if (AdvanceLogicalFrame()) animator.OnClientFrame(dt);
    }

    internal static bool RenderStockScreen(ScreenManager screen, float dt, Action<ScreenManager, float> render)
    {
        if (!TrySession(out var session) || session.OpenXrEye >= 0 || session.OpenXrScreenReplay ||
            session.Device.OpenXr is not { } xr) return true;
        // Loading uses MinimalGui. Looking up the regular program in ShaderRegistry here would create it.
        bool worldGuiReady = ShaderPrograms.Gui is { ProgramId: > 0, LoadError: false, Disposed: false };
        return !session.TryRenderOpenXr(screen, dt, render, worldGuiReady, xr.ShouldRender);
    }

    internal static bool RunStockGameLoop(ClientMain client)
    {
        // Zero dt avoids stock time advancement, but is not a side-effect contract for mods.
        if (!IsRightEye())
        {
            if (GameRenderSession.StereoTemporalCaptureEnabled && TryEyeSession(out var session))
                session.ObserveWorldAdvance();
            return true;
        }
        client.MainRenderLoop(0);
        return false;
    }

    internal static bool TryEyeSession(out GameRenderSession session) =>
        TrySession(out session) && session.OpenXrEye >= 0;

    internal static void RenderShadowStage(ClientMain client, EnumRenderStage stage, float delta)
    {
        if (TrySession(out var session) && session.OpenXrEye >= 0)
            session.RenderOpenXrShadowStage(client, stage, delta);
        else
            client.TriggerRenderStage(stage, delta);
    }
}
