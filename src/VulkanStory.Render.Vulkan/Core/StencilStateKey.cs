using System;
using Silk.NET.Vulkan;

namespace VulkanStory.Render.Vulkan.Core;

internal readonly struct StencilStateKey : IEquatable<StencilStateKey>
{
    private readonly StencilOpState _state;

    public StencilStateKey(in StencilOpState state) => _state = state;

    public bool Equals(StencilStateKey other) => Same(_state, other._state);

    public override bool Equals(object? obj) => obj is StencilStateKey other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_state.FailOp, _state.PassOp,
        _state.DepthFailOp, _state.CompareOp, _state.CompareMask, _state.WriteMask, _state.Reference);

    public static bool Same(in StencilOpState a, in StencilOpState b) =>
        a.FailOp == b.FailOp && a.PassOp == b.PassOp && a.DepthFailOp == b.DepthFailOp &&
        a.CompareOp == b.CompareOp && a.CompareMask == b.CompareMask &&
        a.WriteMask == b.WriteMask && a.Reference == b.Reference;
}
