using Silk.NET.Vulkan;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private int godRayTileProgram, godRayRowProgram, godRayColumnProgram;
    private int godRayTiles, godRayRows, godRayIntegral, godRayMaskWidth, godRayMaskHeight;

    internal int BuildGodRayMask(int scene, int glow)
    {
        if (!SupportsGodRayMask(TextureOf(scene), sceneColor: true) || TextureOf(glow) is not { } source ||
            !SupportsGodRayMask(source) ||
            source.State.AddressU is not (SamplerAddressMode.ClampToEdge or SamplerAddressMode.Repeat) ||
            source.State.AddressV is not (SamplerAddressMode.ClampToEdge or SamplerAddressMode.Repeat))
            throw new InvalidOperationException("Stereo god-ray mask requires single-level RGBA8 or RGBA16F scene color and RGBA8 glow with compatible samplers.");
        int width = ((int)source.Width + 31) / 32, height = ((int)source.Height + 31) / 32;
        if (width != godRayMaskWidth || height != godRayMaskHeight)
        {
            foreach (int id in new[] { godRayTiles, godRayRows, godRayIntegral })
                if (id != 0) DeleteTexture(id);
            godRayTiles = CreateStorageTexture(width, height, Format.R32Sfloat);
            godRayRows = CreateStorageTexture(width, height, Format.R32Sfloat);
            godRayIntegral = CreateStorageTexture(width, height, Format.R32Sfloat);
            (godRayMaskWidth, godRayMaskHeight) = (width, height);
        }

        if (godRayTileProgram == 0)
            godRayTileProgram = CreateGodRayMaskProgram("xr_godray_mask_tiles", """
                #version 450
                layout(local_size_x=16, local_size_y=16) in;
                layout(set=0,binding=0) uniform sampler2D glow;
                layout(set=0,binding=1,r32f) writeonly uniform image2D tiles;
                shared uint occupied[256];
                void main() {
                    ivec2 tile = ivec2(gl_WorkGroupID.xy);
                    ivec2 p = tile * 32 + ivec2(gl_LocalInvocationID.xy) * 2;
                    ivec2 size = textureSize(glow, 0);
                    uint hit = 0;
                    for (int y = 0; y < 2; ++y)
                        for (int x = 0; x < 2; ++x) {
                            ivec2 q = p + ivec2(x, y);
                            if (all(lessThan(q, size)) && texelFetch(glow, q, 0).g != 0.0) hit = 1;
                        }
                    uint lane = gl_LocalInvocationIndex;
                    occupied[lane] = hit;
                    barrier();
                    for (uint stride = 128; stride > 0; stride >>= 1) {
                        if (lane < stride) occupied[lane] |= occupied[lane + stride];
                        barrier();
                    }
                    if (lane == 0) imageStore(tiles, tile, vec4(float(occupied[0])));
                }
                """);
        if (godRayRowProgram == 0)
            godRayRowProgram = CreateGodRayMaskProgram("xr_godray_mask_rows", GodRayMaskScan.Replace("SCAN_COLUMNS", "0"));
        if (godRayColumnProgram == 0)
            godRayColumnProgram = CreateGodRayMaskProgram("xr_godray_mask_columns", GodRayMaskScan.Replace("SCAN_COLUMNS", "1"));
        if (godRayTileProgram == 0 || godRayRowProgram == 0 || godRayColumnProgram == 0 ||
            !RecordGodRayMask("xr_godray_mask_tiles", godRayTileProgram, glow, godRayTiles, (uint)width, (uint)height) ||
            !RecordGodRayMask("xr_godray_mask_rows", godRayRowProgram, godRayTiles, godRayRows, (uint)((height + 31) / 32), 1) ||
            !RecordGodRayMask("xr_godray_mask_columns", godRayColumnProgram, godRayRows, godRayIntegral, (uint)((width + 31) / 32), 1))
            throw new InvalidOperationException("Could not build the stereo god-ray mask.");
        return godRayIntegral;
    }

    private static bool SupportsGodRayMask(VulkanTexture? texture, bool sceneColor = false) =>
        texture is { Width: <= 8192, Height: <= 8192, MipLevels: 1 } &&
        (texture.Format == Format.R8G8B8A8Unorm || sceneColor && texture.Format == Format.R16G16B16A16Sfloat) &&
        texture.State is { BaseLevel: 0, CompareEnable: false, MaxAnisotropy: <= 1 } state &&
        state.MinFilter == state.MagFilter;

    private int CreateGodRayMaskProgram(string name, string source) =>
        CreateComputeProgram(source, name, [new(0, ComputeSlotKind.Sampled), new(1, ComputeSlotKind.Storage)]);

    private bool RecordGodRayMask(string name, int program, int source, int destination, uint x, uint y) =>
        RecordComputePass(new ComputePassDeclaration
        {
            Name = name,
            ProgramId = program,
            Bindings = [new(0, source, ComputeAccess.Sampled), new(1, destination, ComputeAccess.StorageWrite)],
            Dispatches = [ComputeDispatch.Explicit(x, y, 1)],
        });

    // Throwaway diagnostic: isolated fragment replay with an MRT tally and GPU reduction.
    // No fragment storage feature, shared layout change or per-pixel host readback.
    private int LinkGodRayDiagnostic(string name)
    {
        // The native pack supplies the code and ABI; these sources identify the stages.
        ShaderStageDefinition vertex = new() { Type = ShaderStageType.VertexShader, Code = "#version 330\nvoid main(){gl_Position=vec4(0.0);}" };
        ShaderStageDefinition fragment = new() { Type = ShaderStageType.FragmentShader, Code = "#version 330\nvoid main(){}" };
        if (!CompileShader(vertex) || !CompileShader(fragment))
            throw new InvalidOperationException("Could not stage shader identities for " + name);
        return LinkProgram(new ShaderProgramDefinition(name, vertex, fragment, null, null));
    }

    internal object CaptureGodRayCoverage(int stockProgram, int stockTarget, int stockColor, int scene, int glow,
        int mask, int width, int height, Action<NativePipeline> writeUniforms)
    {
        const string name = "godrays-coverage-probe";
        const int patch = 16, grid = 12, atlas = grid * patch, counters = 10;
        if (OpenXr is not SimulatedXrRuntime || TerrainEyeIndex is not (0 or 1) || !_frameActive)
            throw new InvalidOperationException("The god-ray coverage probe requires an active simulated stereo eye.");
        if (_gpuTimestamps != null)
            throw new InvalidOperationException("Do not collect GPU timestamps in the god-ray coverage run.");
        if (!_programs.TryGetValue(stockProgram, out var stock) || !stock.IsNative ||
            _nativeShaders?.Manifest.FindProgram(name) == null)
            throw new InvalidOperationException("Coverage requires stock native god rays and the staged probe shader.");
        var rayTexture = TextureOf(stockColor) ?? throw new InvalidOperationException("Missing god-ray target.");
        if (width < atlas || height < atlas || width != (int)rayTexture.Width || height != (int)rayTexture.Height)
            throw new InvalidOperationException($"Coverage requires a matching god-ray target of at least {atlas} by {atlas} pixels.");
        var glowTexture = TextureOf(glow)!; // Already checked by BuildGodRayMask.
        var sampler = glowTexture.State;
        var subgroup = new PhysicalDeviceSubgroupProperties { SType = StructureType.PhysicalDeviceSubgroupProperties };
        var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &subgroup };
        _context.Api.GetPhysicalDeviceProperties2(_context.PhysicalDevice, &properties);
        const SubgroupFeatureFlags required = SubgroupFeatureFlags.BasicBit | SubgroupFeatureFlags.BallotBit;
        if ((subgroup.SupportedStages & ShaderStageFlags.FragmentBit) == 0 ||
            (subgroup.SupportedOperations & required) != required)
            throw new InvalidOperationException("Coverage requires fragment subgroup basic and ballot operations.");
        _context.Api.GetPhysicalDeviceFormatProperties(_context.PhysicalDevice, Format.R32G32B32A32Sfloat,
            out FormatProperties tallyFormat);
        const FormatFeatureFlags tallyFeatures = FormatFeatureFlags.ColorAttachmentBit | FormatFeatureFlags.SampledImageBit;
        if ((tallyFormat.OptimalTilingFeatures & tallyFeatures) != tallyFeatures)
            throw new InvalidOperationException("Coverage requires a sampleable RGBA32F color attachment.");

        int program = 0, reduce = 0, framebuffer = 0, replay = 0, tally = 0, result = 0;
        try
        {
            program = LinkGodRayDiagnostic(name);
            if (!_programs.TryGetValue(program, out var linked) || !linked.IsNative)
                throw new InvalidOperationException("Could not link the native god-ray coverage shader.");

            framebuffer = CreateFramebuffer(atlas, atlas);
            replay = _textures.Create(atlas, atlas, rayTexture.Format);
            tally = _textures.Create(atlas, atlas, Format.R32G32B32A32Sfloat);
            AttachFramebufferTextureLevel(framebuffer, 0x8CE0, replay, 0);
            AttachFramebufferTextureLevel(framebuffer, 0x8CE1, tally, 0);
            var targets = NativeTargetFormats(framebuffer, 3) ?? throw new InvalidOperationException("Missing coverage MRT formats.");
            var pipeline = RequestNativePipeline(new NativePipelineDescription
            {
                ProgramId = program, PassName = name, Targets = targets,
                Blend = [AttachmentBlend.Default, AttachmentBlend.Default],
                Cull = CullModeFlags.None, Topology = PrimitiveTopology.TriangleList,
                DepthTest = false, DepthWrite = false,
            }, out string refusal) ?? throw new InvalidOperationException("Coverage pipeline: " + refusal);

            int[] reads = [scene, glow, mask];
            NativeTexture[] bindings = [new(pipeline.Sampler("inputTexture"), scene),
                new(pipeline.Sampler("glowParts"), glow), new(pipeline.Sampler("rayMask"), mask)];
            if (!bindings[0].Sampler.IsPresent || !bindings[1].Sampler.IsPresent ||
                !bindings[2].Sampler.IsPresent || !pipeline.Uniform("useRayMask").IsPresent)
                throw new InvalidOperationException("The coverage shader does not expose the stock mask and inputs.");
            static int[] PatchOrigins(int extent)
            {
                var origins = new int[grid];
                for (int i = 0; i < grid; ++i)
                {
                    int start = i * extent / grid;
                    int end = (i + 1) * extent / grid;
                    origins[i] = start + (end - start - patch) / 2;
                }
                return origins;
            }
            int[] xs = PatchOrigins(width), ys = PatchOrigins(height);
            var pass = new NativePassDescription
            {
                Name = name, FramebufferId = framebuffer, ColorSlots = 3, Reads = reads,
                ClearSlots = 2, ViewportWidth = width, ViewportHeight = height,
            };
            if (!BeginNativePass(pass))
                throw new InvalidOperationException("Coverage pass: " + NativeDrawRefusal);
            for (int y = 0; y < grid; y++)
                for (int x = 0; x < grid; x++)
                {
                    pass.ViewportX = x * patch - xs[x];
                    pass.ViewportY = y * patch - ys[y];
                    pass.Scissor = new Rect2D(new Offset2D(x * patch, y * patch), new Extent2D(patch, patch));
                    writeUniforms(pipeline);
                    if (!DrawNativeFullscreen(pipeline, bindings, requirePipeline: true))
                        throw new InvalidOperationException("Coverage draw: " + NativeDrawRefusal);
                }
            EndNativePass();

            result = CreateStorageTexture(counters, 1, Format.R32Sfloat);
            reduce = CreateGodRayMaskProgram(name + "-sum", GodRayCoverageSum);
            if (reduce == 0 || !RecordGodRayMask(name + "-sum", reduce, tally, result, 1, 1))
                throw new InvalidOperationException("Could not reduce god-ray coverage tallies.");
            byte[] data = ReadBackLevel0(TextureOf(result)!);
            int[] count = new int[counters];
            for (int i = 0; i < count.Length; i++)
                count[i] = checked((int)BitConverter.ToSingle(data, i * sizeof(float)));
            if (count[0] != atlas * atlas || count[1] + count[2] != count[0] ||
                count[3] + count[4] + count[5] > count[2] || count[6] < count[2] ||
                count[6] > count[2] * 181 || count[7] > count[6] || count[9] > count[8] || count[8] > count[6] ||
                (count[2] > 0 && count[8] == 0))
                throw new InvalidOperationException("Invalid god-ray coverage totals.");
            bool repeatX = sampler.AddressU == SamplerAddressMode.Repeat, repeatY = sampler.AddressV == SamplerAddressMode.Repeat;
            return new
            {
                eye = TerrainEyeIndex, width, height, patch, grid, xs, ys, subgroupSize = subgroup.SubgroupSize,
                sceneFormat = TextureOf(scene)!.Format.ToString(), glowFormat = glowTexture.Format.ToString(),
                outputFormat = rayTexture.Format.ToString(), glowAddressU = sampler.AddressU.ToString(),
                glowAddressV = sampler.AddressV.ToString(), glowFilter = sampler.MinFilter.ToString(),
                sampledRays = count[0], maskRejectedRays = count[1], survivorRays = count[2],
                edgeFallbackRays = count[3] + count[4] + count[5],
                edgeXOnly = count[3], edgeYOnly = count[4], edgeBoth = count[5],
                repeatEdgeFallbackRays = (repeatX ? count[3] : 0) + (repeatY ? count[4] : 0) +
                                         (repeatX || repeatY ? count[5] : 0),
                survivorLaneTaps = count[6], exactZeroLaneTaps = count[7],
                activeSubgroupTaps = count[8], allActiveLanesZeroSubgroupTaps = count[9],
            };
        }
        finally
        {
            EndNativePass();
            if (framebuffer != 0) DeleteFramebuffer(framebuffer);
            if (replay != 0) DeleteTexture(replay);
            if (tally != 0) DeleteTexture(tally);
            if (result != 0) DeleteTexture(result);
            if (reduce != 0) DeleteComputeProgram(reduce);
            if (program != 0) DeleteProgram(program);
            _targets.Bind(Commands, stockTarget);
        }
    }

    private const string GodRayCoverageSum = """
        #version 450
        layout(local_size_x=1) in;
        layout(set=0,binding=0) uniform sampler2D tally;
        layout(set=0,binding=1,r32f) writeonly uniform image2D result;
        void main() {
            uint c[10] = uint[10](0,0,0,0,0,0,0,0,0,0);
            ivec2 size = textureSize(tally, 0);
            for (int y = 0; y < size.y; ++y)
                for (int x = 0; x < size.x; ++x) {
                    uvec3 p = uvec3(texelFetch(tally, ivec2(x,y), 0).rgb);
                    c[0] += uint(p.x != 0u);
                    c[1] += uint(p.x == 1u);
                    c[2] += uint((p.x & 2u) != 0u);
                    uint edge = p.x >> 2;
                    if (edge >= 1u && edge <= 3u) ++c[2u + edge];
                    c[6] += p.y & 255u;
                    c[7] += p.y >> 8;
                    c[8] += p.z & 255u;
                    c[9] += p.z >> 8;
                }
            for (int i = 0; i < 10; ++i)
                imageStore(result, ivec2(i,0), vec4(float(c[i])));
        }
        """;

    private const string GodRayMaskScan = """
        #version 450
        layout(local_size_x=32) in;
        layout(set=0,binding=0) uniform sampler2D inputs;
        layout(set=0,binding=1,r32f) writeonly uniform image2D outputImage;
        void main() {
            ivec2 size = imageSize(outputImage);
            int scan = int(gl_GlobalInvocationID.x);
            bool columns = SCAN_COLUMNS != 0;
            if (scan >= (columns ? size.x : size.y)) return;
            // Tile counts and their sums are exact in R32_SFLOAT at the supported extents.
            float sum = 0.0;
            for (int i = 0; i < (columns ? size.y : size.x); ++i) {
                ivec2 p = columns ? ivec2(scan, i) : ivec2(i, scan);
                sum += texelFetch(inputs, p, 0).r;
                imageStore(outputImage, p, vec4(sum));
            }
        }
        """;
}
