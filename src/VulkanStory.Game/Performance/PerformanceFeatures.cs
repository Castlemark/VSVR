using System.Reflection;

namespace VulkanStory.Game.Performance;

/// <summary>The 1.22.7 performance ports. Binding happens in each feature's validation, so a missing member refuses only that feature.</summary>
internal static class PerformanceFeatures
{
    internal static PerformanceFeature[] Create1227(Assembly essentials, Assembly survival) =>
    [
        ChunkVisibilityWalk.Create(),
        TerrainOcclusionCull.Create(),
        EntityOcclusionCull.Create(),
        ShadowFarFoliage.Create(),
        EntityShadowCull.Create(),
        ParticleDistanceGate.Create(),
        ParticleBudgets.Create(),
        EarlyItemMerge.Create(),
        DroppedItemCull.Create(essentials),
        UploadQueueSortSkip.Create(),
        MeshPartPool.Create(),
        ParallelChunkReads.Create(),
        WorldgenPipeline.Create(),
        AnimationLinqFree.Create(),
        FallingBlockMeshFix.Create(essentials),
        OutfitShapeCache.Create(survival),
        GuiItemRenderInfoReuse.Create(),
        WeatherWindSampleCache.Create(essentials),
        AnimatedBlockLod.Create(),
        DynamicLightSelection.Create(),
        EntityRetessellationBudget.Create(essentials),
        PathfindingNodePool.Create(),
        EntityLightBatch.Create(),
        SimdFrustumTests.Create(),
        OutfitAnimatorCache.Create(survival),
        ParallelTerrainGeneration.Create(),
        PhysicsCollections.Create(),
        ChiselMeshLod.Create(survival),
        WorldMapPageCache.Create(),
        VrMapHeightCapture.PacketObserver(),
        PerformanceTrace.Create(),
        TranslationLookupCache.Create(),
        AudioDecodeBuffers.Create(),
        ShapeParseCache.Create(survival),
        CloudCoordinateReuse.Create(essentials),
    ];
}
