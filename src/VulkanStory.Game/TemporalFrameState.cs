// Direct temporal-state migration; baseline 386e0d05386d0b228b439d09aeca851428f7bbf3.
// Source: sources/VintagestoryApi/Client/Render/OptimumTemporalFrame.cs in the retained repo.
// Owned by the game session; no injected API members or process-wide frame singleton.
using System;
using System.Runtime.CompilerServices;
using Vintagestory.API.MathTools;
using Vintagestory.API.Client;
using VulkanStory.Contracts;

#nullable disable

namespace VulkanStory.Game
{
    /// <summary>
    /// Why TAA history is invalid for a frame: a resize reallocates targets,
    /// while a teleport only requires history to be discarded.
    /// </summary>
    public enum EnumTemporalResetReason
    {
        None = 0,
        WorldLoad,
        Dimension,
        Teleport,
        Rebase,
        Resize,
        ShaderReload,
        FovChange,
        RenderScale,
        Toggle,
        Screenshot,
        /// <summary>A frame advanced without <see cref="TemporalFrameState.CaptureCameraPosition" />:
        /// the next capture would span two frames, so the history is dropped instead.</summary>
        CameraHistoryLost
    }

    /// <summary>
    /// The camera views the temporal contract captures. Each one has its own
    /// projection matrix and its own previous projection, because a motion vector
    /// written by a draw under the hand FOV must be reprojected through the hand
    /// FOV of the previous frame, not the world one.
    /// </summary>
    public enum EnumTemporalView
    {
        /// <summary>The world FOV set by <c>Reset3DProjection</c>.</summary>
        World = 0,
        /// <summary>The first-person hand FOV (EntityPlayerShapeRenderer's HandRenderFov).</summary>
        Hand = 1
    }

    /// <summary>
    /// Every uniform the vertex-warp functions read, snapshotted so a motion-vector
    /// writer can evaluate the warp twice: once with this frame's state and once
    /// with the previous frame's. The counters wrap (DefaultShaderUniforms.Update
    /// takes them modulo 6000), so the previous value must be stored rather than
    /// derived from the current value minus a delta.
    /// </summary>
    public struct TemporalWarpState
    {
        public float TimeCounter;
        public float WindWaveCounter;
        public float WindWaveCounterHighFreq;
        public float WaterWaveCounter;
        public float WindSpeed;
        /// <summary>DefaultShaderUniforms.GlobalWorldWarp.</summary>
        public float GlobalWarpIntensity;
        public float GlitchWaviness;
        public float WindWaveIntensity;
        public float WaterWaveIntensity;
        public int PerceptionEffectId;
        public float PerceptionEffectIntensity;

        /// <summary>Copies the original game deformation uniforms into a frame value, preserving wrapped counters.</summary>
        /// <param name="u">Original default uniforms; null returns the zero/default snapshot.</param>
        /// <returns>Current warp values independent of later uniform mutation.</returns>
        public static TemporalWarpState FromUniforms(DefaultShaderUniforms u)
        {
            TemporalWarpState state = default(TemporalWarpState);
            if (u == null) return state;

            state.TimeCounter = u.TimeCounter;
            state.WindWaveCounter = u.WindWaveCounter;
            state.WindWaveCounterHighFreq = u.WindWaveCounterHighFreq;
            state.WaterWaveCounter = u.WaterWaveCounter;
            state.WindSpeed = u.WindSpeed;
            state.GlobalWarpIntensity = u.GlobalWorldWarp;
            state.GlitchWaviness = u.GlitchWaviness;
            state.WindWaveIntensity = u.WindWaveIntensity;
            state.WaterWaveIntensity = u.WaterWaveIntensity;
            state.PerceptionEffectId = u.PerceptionEffectId;
            state.PerceptionEffectIntensity = u.PerceptionEffectIntensity;
            return state;
        }
    }

    /// <summary>
    /// Read-only view of the current temporal frame.
    ///
    /// Deliberately a companion interface rather than new members on IRenderAPI:
    /// every mod that implements IRenderAPI would break if the interface grew.
    /// Consumers reach it through the session's temporal owner.
    ///
    /// The float[16] matrices are the live per-frame arrays, not copies; treat them
    /// as read-only and copy before keeping them past the frame.
    /// </summary>
    public interface ITemporalFrameContext
    {
        /// <summary>Increments once per rendered frame.</summary>
        long FrameIndex { get; }

        /// <summary>True while the jitter window is open: from Advance() until the resolve has run.</summary>
        bool JitterActive { get; }

        /// <summary>The sub-pixel offset actually applied this frame, in render pixels. Zero while the window is closed.</summary>
        Vec2f JitterPx { get; }

        /// <summary>The previous frame's applied jitter, in render pixels.</summary>
        Vec2f PrevJitterPx { get; }

        /// <summary>The Halton offset for this frame index, whether or not it is applied.</summary>
        Vec2f JitterSequencePx { get; }

        /// <summary>Current scene render width in pixels, before display-resolution reconstruction.</summary>
        int RenderWidth { get; }
        /// <summary>Current scene render height in pixels, before display-resolution reconstruction.</summary>
        int RenderHeight { get; }

        /// <summary>The unjittered projection last loaded for the given view this frame.</summary>
        float[] GetProjection(EnumTemporalView view);
        /// <summary>The unjittered projection that view had in the previous frame.</summary>
        float[] GetPrevProjection(EnumTemporalView view);
        /// <summary>Whether the view was actually set up this frame (the hand view is absent in third person).</summary>
        bool IsViewCaptured(EnumTemporalView view);

        /// <summary>
        /// The view the projection matrix currently loaded belongs to: whatever
        /// <c>Set3DProjection</c> last recorded. A draw issued now is under this
        /// FOV, so its previous position has to go through the same view's
        /// previous projection - which is how the first-person hands, drawn under
        /// their own FOV between two <c>Set3DProjection</c> calls, are told apart
        /// from the world without every call site having to opt in.
        /// </summary>
        EnumTemporalView ActiveView { get; }

        /// <summary>Current unjittered column-major world camera matrix; live owner storage, read only.</summary>
        float[] CameraMatrix { get; }
        /// <summary>Previous unjittered world camera matrix; live owner storage, read only.</summary>
        float[] PrevCameraMatrix { get; }
        /// <summary>Current camera matrix with the origin-relative convention used by scene shaders; live owner storage.</summary>
        float[] CameraMatrixOrigin { get; }
        /// <summary>Previous origin-relative camera matrix; live owner storage.</summary>
        float[] PrevCameraMatrixOrigin { get; }

        /// <summary>Current minus previous EntityPlayer.CameraPos, differenced in double precision.</summary>
        Vec3f CameraPosDelta { get; }

        /// <summary>DefaultShaderUniforms.PlayerPos: the camera relative to the slowly rebased reference position.</summary>
        Vec3f Playerpos { get; }
        /// <summary>Previous player/camera position relative to the retained world reference.</summary>
        Vec3f PrevPlayerpos { get; }

        /// <summary>Current scene deformation uniforms captured for motion writers.</summary>
        TemporalWarpState Warp { get; }
        /// <summary>Previous frame deformation uniforms, preserving wrapped counters.</summary>
        TemporalWarpState PrevWarp { get; }

        /// <summary>Whether temporal history must be discarded for the current frame.</summary>
        bool Reset { get; }
        /// <summary>Reason selected for the current history reset, or None.</summary>
        EnumTemporalResetReason ResetReason { get; }

        /// <summary>Current camera near clipping distance in game units.</summary>
        float ZNear { get; }
        /// <summary>Current camera far clipping distance in game units.</summary>
        float ZFar { get; }
        /// <summary>Current world field of view in the original camera convention.</summary>
        float Fov { get; }
        /// <summary>Current rendered-frame time in milliseconds.</summary>
        float DeltaTimeMs { get; }
    }

    /// <summary>
    /// The per-frame temporal contract: one engine-owned superset of the data every
    /// temporal consumer needs (jitter, camera constants and their previous values,
    /// warp state, reset reason), rotated once per frame by <see cref="Advance" />.
    ///
    /// A single mutable instance rather than a fresh record per frame: it lives on
    /// the render thread only and is read by shader-uniform setters in the hot path,
    /// so it must not allocate per frame.
    /// </summary>
    public sealed class TemporalFrameState : ITemporalFrameContext
    {
        /// <summary>Camera movement above this many blocks in one frame is a teleport, not motion.</summary>
        public const double TeleportThresholdBlocks = 8.0;

        private const int ViewCount = 2;

        private readonly float[][] projection = new float[ViewCount][];
        private readonly float[][] projectionPrev = new float[ViewCount][];
        private readonly bool[] viewCaptured = new bool[ViewCount];
        private readonly bool[] viewCapturedPrev = new bool[ViewCount];

        private readonly float[] cameraMatrix = new float[16];
        private readonly float[] cameraMatrixPrev = new float[16];
        private readonly float[] cameraMatrixOrigin = new float[16];
        private readonly float[] cameraMatrixOriginPrev = new float[16];
        private readonly float[] inverseCameraOrigin = new float[16];
        private ulong renderFrameId;
        internal ulong RenderedFrameId => renderFrameId;

        /// <summary>
        /// Scratch for the jittered projection handed out by
        /// ClientMain.CurrentProjectionMatrix. Owned here so ClientMain needs no
        /// injected field, and separate from ClientMain's shared tmpMatrix so a
        /// caller that reads the modelview matrix in between does not overwrite it.
        /// </summary>
        private readonly float[] jitteredScratch = new float[16];

        private readonly Vec3d cameraPos = new Vec3d();
        private readonly Vec3d cameraPosPrev = new Vec3d();
        private readonly Vec3d referencePos = new Vec3d();
        private bool hasCameraPos;
        private bool hasReferencePos;

        private EnumTemporalResetReason pendingReset;
        private bool jitterActive;
        private readonly Vec2f appliedJitterPx = new Vec2f();
        private bool cameraCapturedThisFrame;

        // FG alone opens the motion-write window without a temporal resolve.
        // Its projection must remain unjittered; TAA and upscalers opt in.
        public bool JitterMagnitudeEnabled { get; set; } = true;

        public TemporalFrameState()
        {
            for (int i = 0; i < ViewCount; i++)
            {
                projection[i] = new float[16];
                projectionPrev[i] = new float[16];
            }
        }

        /// <inheritdoc />
        public long FrameIndex { get; private set; }

        /// <inheritdoc />
        public Vec2f JitterPx { get; } = new Vec2f();
        /// <inheritdoc />
        public Vec2f PrevJitterPx { get; } = new Vec2f();
        /// <inheritdoc />
        public Vec2f JitterSequencePx { get; } = new Vec2f();

        /// <summary>Selected raster-sequence phase count for the latest advance, retained after the jitter window closes.</summary>
        internal int JitterPhaseCount { get; private set; }
        internal int JitterPhase { get; private set; }

        /// <summary>
        /// Opens and closes the jitter window. Setting it also updates
        /// <see cref="JitterPx" />, so the contract always reports the offset that
        /// was really applied: closed window means (0,0), which is what a motion
        /// vector or a reprojection has to assume.
        /// </summary>
        public bool JitterActive
        {
            get { return jitterActive; }
            set
            {
                jitterActive = value;
                JitterPx.X = value && JitterMagnitudeEnabled ? JitterSequencePx.X : 0f;
                JitterPx.Y = value && JitterMagnitudeEnabled ? JitterSequencePx.Y : 0f;
                if (value) { appliedJitterPx.X = JitterPx.X; appliedJitterPx.Y = JitterPx.Y; }
            }
        }

        /// <inheritdoc />
        public int RenderWidth { get; private set; }
        /// <inheritdoc />
        public int RenderHeight { get; private set; }

        /// <inheritdoc />
        public float[] CameraMatrix => cameraMatrix;
        /// <inheritdoc />
        public float[] PrevCameraMatrix => cameraMatrixPrev;
        /// <inheritdoc />
        public float[] CameraMatrixOrigin => cameraMatrixOrigin;
        /// <inheritdoc />
        public float[] PrevCameraMatrixOrigin => cameraMatrixOriginPrev;

        /// <inheritdoc />
        public Vec3f CameraPosDelta { get; } = new Vec3f();

        /// <inheritdoc />
        public Vec3f Playerpos { get; } = new Vec3f();
        /// <inheritdoc />
        public Vec3f PrevPlayerpos { get; } = new Vec3f();

        /// <inheritdoc />
        public TemporalWarpState Warp { get; private set; }
        /// <inheritdoc />
        public TemporalWarpState PrevWarp { get; private set; }

        /// <inheritdoc />
        public bool Reset { get; private set; }
        /// <inheritdoc />
        public EnumTemporalResetReason ResetReason { get; private set; }

        /// <summary>See <see cref="ITemporalFrameContext.ActiveView" />.</summary>
        public EnumTemporalView ActiveView { get; private set; }

        /// <inheritdoc />
        public float ZNear { get; private set; }
        /// <inheritdoc />
        public float ZFar { get; private set; }
        /// <inheritdoc />
        public float Fov { get; private set; }
        /// <inheritdoc />
        public float DeltaTimeMs { get; private set; }

        public float[] GetProjection(EnumTemporalView view) => projection[(int)view];
        public float[] GetPrevProjection(EnumTemporalView view) => projectionPrev[(int)view];
        public bool IsViewCaptured(EnumTemporalView view) => viewCaptured[(int)view];
        /// <summary>Checks whether the specified view was captured in the previous rendered frame.</summary>
        /// <param name="view">World or hand camera identity.</param>
        /// <returns>True when previous view data exists for this camera identity.</returns>
        public bool WasViewCaptured(EnumTemporalView view) => viewCapturedPrev[(int)view];

        internal void AdvanceForFrame(ulong frameId, float deltaTimeMs, int width, int height,
            float renderScale, float near, float far, float fov, DefaultShaderUniforms uniforms,
            bool openJitterWindow, bool applyJitterMagnitude, int? jitterPhaseCountOverride = null,
            int? jitterPhaseOverride = null)
        {
            if (frameId == 0 || frameId <= renderFrameId)
                throw new InvalidOperationException("Temporal history must advance once for a new rendered frame.");
            JitterMagnitudeEnabled = applyJitterMagnitude;
            AdvanceCore(deltaTimeMs, width, height, renderScale, near, far, fov, uniforms,
                jitterPhaseCountOverride, jitterPhaseOverride);
            JitterActive = openJitterWindow;
            renderFrameId = frameId;
        }

        /// <summary>Borrows current/previous world camera arrays and provider constants for the owning frame.</summary>
        /// <param name="motionValid">Complete scene producer eligibility determined by the game owner.</param>
        /// <param name="canGenerate">Generation eligibility determined by pause/producer state.</param>
        /// <returns>Camera/provider snapshot referring to owner storage until the next advance.</returns>
        internal GameTemporalFrame Snapshot(bool motionValid, bool canGenerate)
        {
            bool captured = cameraCapturedThisFrame && IsViewCaptured(EnumTemporalView.World);
            bool inverseValid = captured && Mat4f.Invert(inverseCameraOrigin, cameraMatrixOrigin) != null;
            var provider = new TemporalProviderFrame(appliedJitterPx.X, appliedJitterPx.Y,
                Reset, DeltaTimeMs, ZNear, ZFar, Fov, Playerpos.X, Playerpos.Y, Playerpos.Z,
                inverseValid ? inverseCameraOrigin : ReadOnlyMemory<float>.Empty);
            // Keep the jitter actually used by this frame even after resolve
            // closes the draw jitter window. Provider data must describe its inputs.
            return new GameTemporalFrame(renderFrameId, captured, motionValid && captured,
                canGenerate && captured && inverseValid, provider, cameraMatrixOrigin,
                GetProjection(EnumTemporalView.World), cameraMatrixOriginPrev,
                GetPrevProjection(EnumTemporalView.World), CameraPosDelta.X, CameraPosDelta.Y, CameraPosDelta.Z);
        }

        /// <summary>
        /// Marks the history invalid for the next frame. Safe to call several times
        /// before the next <see cref="Advance" />; the first non-None reason wins,
        /// so the earliest cause is the one reported.
        /// </summary>
        public void RequestReset(EnumTemporalResetReason reason)
        {
            if (reason == EnumTemporalResetReason.None) return;
            if (pendingReset == EnumTemporalResetReason.None) pendingReset = reason;
        }

        /// <summary>
        /// Rotates current-to-previous, increments the frame index, computes this
        /// frame's Halton jitter and decides whether the history survives. Called
        /// once per frame, immediately after DefaultShaderUniforms.Update and before
        /// the Before render stage, so every pass in the frame sees one consistent
        /// snapshot.
        ///
        /// The camera position and <c>playerpos</c> are deliberately NOT captured
        /// here: PlayerCamera.OnBeforeRenderFrame3D writes both from inside the
        /// Before render stage, which runs after this call, so reading them here
        /// would snapshot the previous frame's values and hand every writer a
        /// camera delta and a previous playerpos one frame out of step with the
        /// camera matrices frozen later in the frame. <see cref="CaptureCameraPosition" />
        /// does that half, next to <see cref="CaptureCamera" />.
        /// </summary>
        /// <param name="deltaTimeMs">Elapsed rendered-frame time in milliseconds, published to temporal consumers.</param>
        /// <param name="renderWidth">Current internal scene width in pixels, used to normalize jitter and detect resize resets.</param>
        /// <param name="renderHeight">Current internal scene height in pixels, used to normalize jitter and detect resize resets.</param>
        /// <param name="renderScale">The renderer's render scale (1 = native). The jitter
        /// sequence gets more phases the more the image is upscaled.</param>
        /// <param name="zNear">Current original camera near clipping distance.</param>
        /// <param name="zFar">Current original camera far clipping distance.</param>
        /// <param name="fov">Current world-camera field of view in the original camera convention.</param>
        /// <param name="uniforms">Current original deformation uniforms to copy after rotating the preceding frame's warp state.</param>
        public void Advance(
            float deltaTimeMs,
            int renderWidth,
            int renderHeight,
            float renderScale,
            float zNear,
            float zFar,
            float fov,
            DefaultShaderUniforms uniforms)
        {
            AdvanceCore(deltaTimeMs, renderWidth, renderHeight, renderScale, zNear, zFar, fov, uniforms, null);
        }

        private void AdvanceCore(float deltaTimeMs, int renderWidth, int renderHeight,
            float renderScale, float zNear, float zFar, float fov, DefaultShaderUniforms uniforms,
            int? jitterPhaseCountOverride, int? jitterPhaseOverride = null)
        {
            if (jitterPhaseCountOverride.HasValue && jitterPhaseCountOverride.Value <= 0)
                throw new ArgumentOutOfRangeException(nameof(jitterPhaseCountOverride));
            int phaseCount = jitterPhaseCountOverride ??
                Math.Max(1, TemporalMath.JitterPhaseCount(renderScale > 0f ? 1f / renderScale : 1f));
            if (JitterPhaseCount != 0 && JitterPhaseCount != phaseCount)
                RequestReset(EnumTemporalResetReason.Toggle);

            // --- rotate current -> previous -------------------------------------
            // The jitter the previous frame really rendered with. JitterPx is
            // zeroed when the jitter window closes, so it cannot be used here.
            PrevJitterPx.X = appliedJitterPx.X;
            PrevJitterPx.Y = appliedJitterPx.Y;
            appliedJitterPx.X = 0f;
            appliedJitterPx.Y = 0f;
            // A frame that advanced without a camera capture leaves cameraPos
            // one frame stale: the next capture would difference across two
            // frames while the history was rendered with a zero delta.
            if (FrameIndex > 0 && hasCameraPos && !cameraCapturedThisFrame)
            {
                RequestReset(EnumTemporalResetReason.CameraHistoryLost);
            }
            cameraCapturedThisFrame = false;
            for (int i = 0; i < ViewCount; i++)
            {
                Array.Copy(projection[i], projectionPrev[i], 16);
                viewCapturedPrev[i] = viewCaptured[i];
                viewCaptured[i] = false;
            }
            ActiveView = EnumTemporalView.World;
            Array.Copy(cameraMatrix, cameraMatrixPrev, 16);
            Array.Copy(cameraMatrixOrigin, cameraMatrixOriginPrev, 16);
            PrevPlayerpos.Set(Playerpos.X, Playerpos.Y, Playerpos.Z);
            // The camera position rolls here even though it is captured later in
            // the frame, so CaptureCameraPosition can be called more than once
            // and still difference against the previous frame rather than
            // against its own earlier call.
            cameraPosPrev.Set(cameraPos);
            PrevWarp = Warp;

            FrameIndex++;

            // --- this frame's constants -----------------------------------------
            DeltaTimeMs = deltaTimeMs;
            ZNear = zNear;
            ZFar = zFar;
            Fov = fov;
            Warp = TemporalWarpState.FromUniforms(uniforms);
            // Zeroed here and filled by CaptureCameraPosition, so a frame that
            // never reaches the capture reports no camera movement rather than
            // repeating the previous frame's.
            CameraPosDelta.Set(0f, 0f, 0f);

            EnumTemporalResetReason reason = pendingReset;
            pendingReset = EnumTemporalResetReason.None;

            int prevWidth = RenderWidth;
            int prevHeight = RenderHeight;
            RenderWidth = Math.Max(1, renderWidth);
            RenderHeight = Math.Max(1, renderHeight);
            if (prevWidth != 0 && (prevWidth != RenderWidth || prevHeight != RenderHeight) &&
                reason == EnumTemporalResetReason.None)
            {
                reason = EnumTemporalResetReason.Resize;
            }

            ResetReason = reason;
            Reset = reason != EnumTemporalResetReason.None;

            // --- jitter ----------------------------------------------------------
            JitterPhaseCount = phaseCount;
            int phase = JitterPhase = jitterPhaseOverride ?? (int)(FrameIndex % phaseCount);
            double jx = TemporalMath.Halton(phase + 1, 2) - 0.5;
            double jy = TemporalMath.Halton(phase + 1, 3) - 0.5;
            // Halton(2,3) never lands on (0.5, 0.5), but a zero offset would make a
            // frame contribute no new sub-pixel sample at all, so it is excluded by
            // construction rather than by luck.
            if (jx == 0.0 && jy == 0.0) jx = 0.25;
            JitterSequencePx.X = (float)jx;
            JitterSequencePx.Y = (float)jy;
            JitterPx.X = jitterActive && JitterMagnitudeEnabled ? JitterSequencePx.X : 0f;
            JitterPx.Y = jitterActive && JitterMagnitudeEnabled ? JitterSequencePx.Y : 0f;
            if (jitterActive) { appliedJitterPx.X = JitterPx.X; appliedJitterPx.Y = JitterPx.Y; }
        }

        /// <summary>
        /// Captures the camera position and <c>playerpos</c> for the frame, and
        /// with them the camera delta every motion-vector writer reprojects a
        /// static surface by, plus the two reset causes that only these values
        /// can reveal: a teleport and a reference-position rebase.
        ///
        /// Called after the Before render stage has run, because that is where
        /// PlayerCamera writes both - together with <see cref="CaptureCamera" />,
        /// so the translation and the rotation of the previous camera belong to
        /// the same frame. Calling it from <see cref="Advance" /> would pair a
        /// one-frame-stale delta with an up-to-date previous view matrix, and the
        /// difference between the two shows up as motion on every static surface
        /// whenever the camera's speed changes.
        ///
        /// Safe to call more than once per frame: the roll happened in Advance,
        /// so a second call recomputes the same delta from the same previous
        /// position.
        /// </summary>
        /// <param name="cameraPosIn">EntityPlayer.CameraPos, differenced in double
        /// precision. May be null before a world is loaded.</param>
        /// <param name="uniforms">The shader uniforms, for playerpos and the
        /// reference position the warp noise is sampled against.</param>
        public void CaptureCameraPosition(Vec3d cameraPosIn, DefaultShaderUniforms uniforms)
        {
            EnumTemporalResetReason reason = ResetReason;
            cameraCapturedThisFrame = true;

            if (uniforms != null && uniforms.PlayerPos != null)
            {
                Playerpos.Set(uniforms.PlayerPos.X, uniforms.PlayerPos.Y, uniforms.PlayerPos.Z);
            }

            if (cameraPosIn != null)
            {
                if (hasCameraPos)
                {
                    double dx = cameraPosIn.X - cameraPosPrev.X;
                    double dy = cameraPosIn.Y - cameraPosPrev.Y;
                    double dz = cameraPosIn.Z - cameraPosPrev.Z;
                    CameraPosDelta.Set((float)dx, (float)dy, (float)dz);
                    if (dx * dx + dy * dy + dz * dz > TeleportThresholdBlocks * TeleportThresholdBlocks)
                    {
                        reason = EnumTemporalResetReason.Teleport;
                    }
                }
                else
                {
                    CameraPosDelta.Set(0f, 0f, 0f);
                    hasCameraPos = true;
                }
                cameraPos.Set(cameraPosIn);
            }
            else
            {
                CameraPosDelta.Set(0f, 0f, 0f);
                hasCameraPos = false;
            }

            Vec3d reference = uniforms?.playerReferencePos;
            if (reference != null)
            {
                if (hasReferencePos)
                {
                    if (reference.X != referencePos.X || reference.Y != referencePos.Y || reference.Z != referencePos.Z)
                    {
                        if (reason == EnumTemporalResetReason.None) reason = EnumTemporalResetReason.Rebase;
                    }
                }
                else hasReferencePos = true;
                referencePos.Set(reference);
            }
            else hasReferencePos = false;

            ResetReason = reason;
            Reset = reason != EnumTemporalResetReason.None;
            if (Reset) CameraPosDelta.Set(0f, 0f, 0f);
        }

        /// <summary>
        /// Records the unjittered projection matrix a Set3DProjection call just
        /// loaded, for the view it belongs to.
        /// </summary>
        public void RecordProjection(EnumTemporalView view, double[] matrix)
        {
            if (matrix == null) return;
            float[] dest = projection[(int)view];
            for (int i = 0; i < 16; i++) dest[i] = (float)matrix[i];
            viewCaptured[(int)view] = true;
            ActiveView = view;
        }

        /// <summary>
        /// Freezes the camera matrices for the frame: the entity view (camera at the
        /// player) and the terrain view (camera at the chunk-relative origin).
        /// </summary>
        /// <param name="cameraMatrixIn">Original full camera matrix.</param>
        /// <param name="cameraMatrixOriginIn">Original origin-relative camera matrix.</param>
        public void CaptureCamera(double[] cameraMatrixIn, double[] cameraMatrixOriginIn)
        {
            if (cameraMatrixIn != null)
            {
                for (int i = 0; i < 16; i++) cameraMatrix[i] = (float)cameraMatrixIn[i];
            }
            if (cameraMatrixOriginIn != null)
            {
                for (int i = 0; i < 16; i++) cameraMatrixOrigin[i] = (float)cameraMatrixOriginIn[i];
            }
        }

        /// <summary>
        /// Copies a projection matrix into this frame's scratch array and shears it
        /// by the current jitter. The shear matches Mat4d.Perspective's convention
        /// (clip.w = -z_view), so a static point moves by exactly JitterPx pixels.
        /// </summary>
        /// <param name="matrix">Original 16-element column-major projection; the input is not modified.</param>
        /// <returns>Borrowed float scratch projection, overwritten by the next call.</returns>
        public float[] ApplyJitterCopy(double[] matrix)
        {
            for (int i = 0; i < 16; i++) jitteredScratch[i] = (float)matrix[i];
            ApplyRasterJitter(jitteredScratch, RenderWidth, RenderHeight);
            return jitteredScratch;
        }

        /// <summary>Copies the captured projection onto the same raster grid used by scene draws.</summary>
        internal float[] CopyRasterProjection(EnumTemporalView view, int width, int height)
        {
            var matrix = (float[])projection[(int)view].Clone();
            ApplyRasterJitter(matrix, width, height);
            return matrix;
        }

        private void ApplyRasterJitter(float[] matrix, int width, int height)
        {
            matrix[8] -= (float)(2.0 * JitterPx.X / width);
            matrix[9] -= (float)(2.0 * JitterPx.Y / height);
        }

        /// <summary>
        /// Sets the uniforms every motion-vector writer shares (TAA P3): the render
        /// size and this frame's jitter, which turn a clip position into the pixel
        /// grid the resolve works in; the camera's own movement in double-differenced
        /// form; and the previous frame's complete warp state, so the writer can
        /// evaluate the vertex warp twice through the same code.
        ///
        /// The previous view and projection matrices are deliberately not set here:
        /// their uniform names differ per program (terrain has one modelViewMatrix,
        /// entities a separate view and model matrix) and so does the view they
        /// belong to (world FOV vs hand FOV). Each writer sets those two itself and
        /// calls this for the rest.
        ///
        /// Every uniform is guarded by <see cref="IShaderProgram.HasUniform" />:
        /// with TAA off the writers preprocess away, the names are not active, and
        /// setting one by name would throw.
        /// </summary>
        public void ApplyMotionUniforms(IShaderProgram program)
        {
            if (program == null) return;

            if (program.HasUniform("taaRenderSize")) program.Uniform("taaRenderSize", RenderWidth, RenderHeight);
            if (program.HasUniform("taaJitterPx")) program.Uniform("taaJitterPx", JitterPx.X, JitterPx.Y);
            if (program.HasUniform("cameraPosDelta")) program.Uniform("cameraPosDelta", CameraPosDelta.X, CameraPosDelta.Y, CameraPosDelta.Z);

            TemporalWarpState previous = PrevWarp;
            if (program.HasUniform("prevTimeCounter")) program.Uniform("prevTimeCounter", previous.TimeCounter);
            if (program.HasUniform("prevWindWaveCounter")) program.Uniform("prevWindWaveCounter", previous.WindWaveCounter);
            if (program.HasUniform("prevWindWaveCounterHighFreq")) program.Uniform("prevWindWaveCounterHighFreq", previous.WindWaveCounterHighFreq);
            if (program.HasUniform("prevWaterWaveCounter")) program.Uniform("prevWaterWaveCounter", previous.WaterWaveCounter);
            if (program.HasUniform("prevWindSpeed")) program.Uniform("prevWindSpeed", previous.WindSpeed);
            if (program.HasUniform("prevGlobalWarpIntensity")) program.Uniform("prevGlobalWarpIntensity", previous.GlobalWarpIntensity);
            if (program.HasUniform("prevGlitchWaviness")) program.Uniform("prevGlitchWaviness", previous.GlitchWaviness);
            if (program.HasUniform("prevWindWaveIntensity")) program.Uniform("prevWindWaveIntensity", previous.WindWaveIntensity);
            if (program.HasUniform("prevWaterWaveIntensity")) program.Uniform("prevWaterWaveIntensity", previous.WaterWaveIntensity);
            if (program.HasUniform("prevPerceptionEffectId")) program.Uniform("prevPerceptionEffectId", previous.PerceptionEffectId);
            if (program.HasUniform("prevPerceptionEffectIntensity")) program.Uniform("prevPerceptionEffectIntensity", previous.PerceptionEffectIntensity);
            if (program.HasUniform("prevPlayerpos")) program.Uniform("prevPlayerpos", PrevPlayerpos.X, PrevPlayerpos.Y, PrevPlayerpos.Z);
        }
    }

    /// <summary>
    /// Jitter sequence and projection conventions for temporal anti-aliasing.
    /// </summary>
    public static class TemporalMath
    {
        /// <summary>
        /// The Halton low-discrepancy sequence, one-indexed (Halton(0, base) is never
        /// requested - jitter sequences start at index 1).
        /// </summary>
        public static double Halton(int index, int radix)
        {
            double result = 0;
            double fraction = 1.0 / radix;
            int i = index;
            while (i > 0)
            {
                result += (i % radix) * fraction;
                i /= radix;
                fraction /= radix;
            }
            return result;
        }

        /// <summary>
        /// Number of distinct jitter offsets in the TAA jitter sequence for a given
        /// render scale: more upscaling needs more sub-pixel samples to converge.
        /// </summary>
        public static int JitterPhaseCount(float renderScale)
        {
            return (int)Math.Ceiling(8.0 * renderScale * renderScale);
        }

        /// <summary>
        /// Applies a sub-pixel projection jitter (in render pixels) to a column-major
        /// perspective matrix produced by Mat4d.Perspective, in place. Matches the
        /// convention used by the TAA jitter pass: P[8]/P[9] are the matrix's x/y
        /// oblique terms, so nudging them shifts every clip-space x/y by a fixed
        /// fraction of clip.w = -z_view, i.e. a constant pixel offset on screen.
        /// </summary>
        public static void ApplyProjectionJitter(double[] projection, double jitterX, double jitterY, double renderWidth, double renderHeight)
        {
            projection[8] -= 2.0 * jitterX / renderWidth;
            projection[9] -= 2.0 * jitterY / renderHeight;
        }
    }
}
