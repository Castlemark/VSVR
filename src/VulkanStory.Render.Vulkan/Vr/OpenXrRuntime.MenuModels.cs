using Silk.NET.Core;
using Silk.NET.OpenXR;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using XrAction = Silk.NET.OpenXR.Action;

namespace VulkanStory.Render.Vulkan.Vr;

internal sealed unsafe partial class OpenXrRuntime
{
    private static readonly string[] MenuModelExtensions =
        ["XR_EXT_uuid", "XR_EXT_render_model", "XR_EXT_interaction_render_model"];
    private const int MaxMenuModelBytes = 16 * 1024 * 1024;
    private const string MenuBatteryExtension = "XR_EXT_interaction_profile_battery_state_display";
    private bool menuBatteryEnabled;
    private ulong frameControllerProfilePath;
    private bool menuModelExtensionsEnabled, menuModelsDirty = true;
    private XrAction menuModelAction;
    private ulong rightHandPath;
    private readonly MenuModel?[] menuModels = new MenuModel?[2];
    private readonly ulong[] failedMenuModelIds = new ulong[16];
    private int failedMenuModelCount;

    private sealed record MenuModel(ulong Id, RenderModelEXT Handle, Space Space, byte[] Glb, string[] NodeNames)
    {
        public readonly RenderModelNodeStateEXT[] NodeStates = new RenderModelNodeStateEXT[NodeNames.Length];
        public readonly bool[] NodeVisibility = new bool[NodeNames.Length];
        public readonly XrGripPose?[] NodePoses = new XrGripPose?[NodeNames.Length];
        public bool StateErrorLogged;
        public bool InvalidNodePoseLogged;
        public long NextBatteryQuery;
        public float? BatteryLevel;
        public bool BatteryErrorLogged;
    }

    // Not yet in the Silk.NET OpenXR binding. Matches XrBatteryStateDisplayEXT in sdk/openxr.
    [StructLayout(LayoutKind.Sequential)]
    private struct MenuBatteryState
    {
        public StructureType Type;
        public void* Next;
        public ulong StateFlags;
        public float BatteryLevel;
    }

    private delegate* unmanaged<Session, InteractionRenderModelIdsEnumerateInfoEXT*, uint, uint*, ulong*, Result> enumerateMenuModels;
    private delegate* unmanaged<Session, RenderModelCreateInfoEXT*, RenderModelEXT*, Result> createMenuModel;
    private delegate* unmanaged<RenderModelEXT, Result> destroyMenuModel;
    private delegate* unmanaged<RenderModelEXT, InteractionRenderModelTopLevelUserPathGetInfoEXT*, ulong*, Result> menuModelPath;
    private delegate* unmanaged<RenderModelEXT, RenderModelPropertiesGetInfoEXT*, RenderModelPropertiesEXT*, Result> menuModelProperties;
    private delegate* unmanaged<Session, RenderModelSpaceCreateInfoEXT*, Space*, Result> createMenuModelSpace;
    private delegate* unmanaged<Session, RenderModelAssetCreateInfoEXT*, RenderModelAssetEXT*, Result> createMenuModelAsset;
    private delegate* unmanaged<RenderModelAssetEXT, RenderModelAssetDataGetInfoEXT*, RenderModelAssetDataEXT*, Result> menuModelAssetData;
    private delegate* unmanaged<RenderModelAssetEXT, Result> destroyMenuModelAsset;
    private delegate* unmanaged<RenderModelAssetEXT, RenderModelAssetPropertiesGetInfoEXT*, RenderModelAssetPropertiesEXT*, Result> menuModelAssetProperties;
    private delegate* unmanaged<RenderModelEXT, RenderModelStateGetInfoEXT*, RenderModelStateEXT*, Result> menuModelState;

    private nint MenuModelProc(string name)
    {
        PfnVoidFunction function = default;
        return GazeCallSucceeded(api.GetInstanceProcAddr(instance, name, &function)) ? (nint)function.Handle : 0;
    }

    private void CreateMenuModelAction(ActionSet set)
    {
        enumerateMenuModels = (delegate* unmanaged<Session, InteractionRenderModelIdsEnumerateInfoEXT*, uint, uint*, ulong*, Result>)MenuModelProc("xrEnumerateInteractionRenderModelIdsEXT");
        createMenuModel = (delegate* unmanaged<Session, RenderModelCreateInfoEXT*, RenderModelEXT*, Result>)MenuModelProc("xrCreateRenderModelEXT");
        destroyMenuModel = (delegate* unmanaged<RenderModelEXT, Result>)MenuModelProc("xrDestroyRenderModelEXT");
        menuModelPath = (delegate* unmanaged<RenderModelEXT, InteractionRenderModelTopLevelUserPathGetInfoEXT*, ulong*, Result>)MenuModelProc("xrGetRenderModelPoseTopLevelUserPathEXT");
        menuModelProperties = (delegate* unmanaged<RenderModelEXT, RenderModelPropertiesGetInfoEXT*, RenderModelPropertiesEXT*, Result>)MenuModelProc("xrGetRenderModelPropertiesEXT");
        createMenuModelSpace = (delegate* unmanaged<Session, RenderModelSpaceCreateInfoEXT*, Space*, Result>)MenuModelProc("xrCreateRenderModelSpaceEXT");
        createMenuModelAsset = (delegate* unmanaged<Session, RenderModelAssetCreateInfoEXT*, RenderModelAssetEXT*, Result>)MenuModelProc("xrCreateRenderModelAssetEXT");
        menuModelAssetData = (delegate* unmanaged<RenderModelAssetEXT, RenderModelAssetDataGetInfoEXT*, RenderModelAssetDataEXT*, Result>)MenuModelProc("xrGetRenderModelAssetDataEXT");
        destroyMenuModelAsset = (delegate* unmanaged<RenderModelAssetEXT, Result>)MenuModelProc("xrDestroyRenderModelAssetEXT");
        menuModelAssetProperties = (delegate* unmanaged<RenderModelAssetEXT, RenderModelAssetPropertiesGetInfoEXT*, RenderModelAssetPropertiesEXT*, Result>)MenuModelProc("xrGetRenderModelAssetPropertiesEXT");
        menuModelState = (delegate* unmanaged<RenderModelEXT, RenderModelStateGetInfoEXT*, RenderModelStateEXT*, Result>)MenuModelProc("xrGetRenderModelStateEXT");
        ulong right;
        if (enumerateMenuModels == null || createMenuModel == null || destroyMenuModel == null ||
            menuModelPath == null || menuModelProperties == null || createMenuModelSpace == null ||
            createMenuModelAsset == null || menuModelAssetData == null || destroyMenuModelAsset == null ||
            menuModelAssetProperties == null || menuModelState == null ||
            !GazeCallSucceeded(api.StringToPath(instance, "/user/hand/right", &right)))
        {
            Console.WriteLine("[VulkanStory] OpenXR controller model functions are unavailable.");
            return;
        }
        rightHandPath = right;

        ulong* paths = stackalloc ulong[2] { leftHandPath, rightHandPath };
        var info = new ActionCreateInfo { Type = StructureType.ActionCreateInfo,
            ActionType = ActionType.PoseInput, CountSubactionPaths = 2, SubactionPaths = paths };
        "controller_model_pose"u8.CopyTo(new Span<byte>(info.ActionName, 64));
        "Controller model pose"u8.CopyTo(new Span<byte>(info.LocalizedActionName, 128));
        XrAction action;
        if (GazeCallSucceeded(api.CreateAction(set, &info, &action)))
            menuModelAction = action;
        else
            Console.WriteLine("[VulkanStory] OpenXR controller model action could not be created.");
    }

    internal override XrMenuControllerModel? MenuControllerModel(int hand)
    {
        if (!ShouldRender || terminal || lossPending || state != SessionState.Focused ||
            menuModels[hand] is not { } model || LocateMenuSpace(model.Space) is not { } pose)
            return null;
        if (model.NodeStates.Length != 0)
        {
            var info = new RenderModelStateGetInfoEXT
                { Type = StructureType.RenderModelStateGetInfoExt, DisplayTime = displayTime };
            fixed (RenderModelNodeStateEXT* nodes = model.NodeStates)
            {
                var sample = new RenderModelStateEXT { Type = StructureType.RenderModelStateExt,
                    NodeStateCount = (uint)model.NodeStates.Length, NodeStates = nodes };
                Result result = menuModelState(model.Handle, &info, &sample);
                if (!GazeCallSucceeded(result))
                {
                    if (!model.StateErrorLogged)
                        Console.WriteLine("[VulkanStory] OpenXR menu controller node state unavailable: " + result);
                    model.StateErrorLogged = true;
                    return null;
                }
            }
            for (int i = 0; i < model.NodeStates.Length; i++)
            {
                ref readonly var node = ref model.NodeStates[i];
                model.NodeVisibility[i] = node.IsVisible != 0;
                var p = node.NodePose.Position;
                model.NodePoses[i] = null;
                if (!model.NodeVisibility[i]) continue;
                if (float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z) &&
                    TryGetUnitRotation(node.NodePose.Orientation, out var orientation))
                    model.NodePoses[i] = new(new Vector3(p.X, p.Y, p.Z), orientation);
                else if (!model.InvalidNodePoseLogged)
                {
                    Console.WriteLine($"[VulkanStory] Invalid OpenXR controller node pose (hand {hand}); using the asset pose for {model.NodeNames[i]}.");
                    model.InvalidNodePoseLogged = true;
                }
            }
        }
        return new(model.Glb, pose, model.NodeNames, model.NodeVisibility, model.NodePoses, ReadMenuBattery(hand, model));
    }

    private float? ReadMenuBattery(int hand, MenuModel model)
    {
        if (!menuBatteryEnabled || frameControllerProfilePath == 0) return null;
        long now = Stopwatch.GetTimestamp();
        if (now < model.NextBatteryQuery) return model.BatteryLevel;
        model.NextBatteryQuery = now + Stopwatch.Frequency;
        model.BatteryLevel = null;
        var battery = new MenuBatteryState { Type = (StructureType)1000836000 };
        var profile = new InteractionProfileState { Type = StructureType.InteractionProfileState, Next = &battery };
        Result result = api.GetCurrentInteractionProfile(session, hand == 0 ? leftHandPath : rightHandPath, &profile);
        if (!GazeCallSucceeded(result))
        {
            if (!model.BatteryErrorLogged)
                Console.WriteLine($"[VulkanStory] OpenXR menu controller battery query failed (hand {hand}): {result}");
            model.BatteryErrorLogged = true;
            return null;
        }
        const ulong valid = 1, noBattery = 8;
        if (profile.InteractionProfile == frameControllerProfilePath &&
            (battery.StateFlags & (valid | noBattery)) == valid && battery.BatteryLevel is >= 0 and <= 1)
            model.BatteryLevel = battery.BatteryLevel;
        return model.BatteryLevel;
    }

    private void RefreshMenuModels()
    {
        menuModelsDirty = false;
        const uint capacity = 16;
        ulong* ids = stackalloc ulong[(int)capacity];
        uint count = 0;
        Result result = enumerateMenuModels(session, null, capacity, &count, ids);
        if (!GazeCallSucceeded(result) || count > capacity)
        {
            Console.WriteLine("[VulkanStory] OpenXR controller model enumeration failed: " + result);
            DestroyMenuModels();
            return;
        }
        var available = new ReadOnlySpan<ulong>(ids, (int)count);
        for (int hand = 0; hand < menuModels.Length; hand++)
            if (menuModels[hand] is { } model && !available.Contains(model.Id))
                DestroyMenuModel(hand);

        foreach (ulong id in available)
        {
            if (terminal || lossPending || (menuModels[0] != null && menuModels[1] != null)) break;
            if (menuModels[0]?.Id == id || menuModels[1]?.Id == id ||
                failedMenuModelIds.AsSpan(0, failedMenuModelCount).Contains(id)) continue;
            LoadMenuModel(id);
        }
    }

    private void LoadMenuModel(ulong id)
    {
        RenderModelEXT model = default;
        Space modelSpace = default;
        var create = new RenderModelCreateInfoEXT { Type = StructureType.RenderModelCreateInfoExt, RenderModelId = id };
        try
        {
            RequireMenuModelResult(createMenuModel(session, &create, &model), "create model");
            ulong* paths = stackalloc ulong[2] { leftHandPath, rightHandPath };
            var pathInfo = new InteractionRenderModelTopLevelUserPathGetInfoEXT
            {
                Type = StructureType.InteractionRenderModelTopLevelUserPathGetInfoExt,
                TopLevelUserPathCount = 2, TopLevelUserPaths = paths
            };
            ulong path = 0;
            RequireMenuModelResult(menuModelPath(model, &pathInfo, &path), "identify controller");
            int hand = path == leftHandPath ? 0 : path == rightHandPath ? 1 : -1;
            if (hand < 0 || menuModels[hand] != null) return;

            var properties = new RenderModelPropertiesEXT { Type = StructureType.RenderModelPropertiesExt };
            RequireMenuModelResult(menuModelProperties(model, null, &properties), "read model properties");
            var (glb, nodeNames) = ReadMenuModelAsset(properties);
            var spaceInfo = new RenderModelSpaceCreateInfoEXT
                { Type = StructureType.RenderModelSpaceCreateInfoExt, RenderModel = model };
            RequireMenuModelResult(createMenuModelSpace(session, &spaceInfo, &modelSpace), "create model space");
            menuModels[hand] = new(id, model, modelSpace, glb, nodeNames);
            model = default;
            modelSpace = default;
        }
        catch (InvalidOperationException error)
        {
            if (failedMenuModelCount < failedMenuModelIds.Length) failedMenuModelIds[failedMenuModelCount++] = id;
            Console.WriteLine("[VulkanStory] OpenXR menu controller model unavailable: " + error.Message);
        }
        finally
        {
            if (modelSpace.Handle != 0) GazeCallSucceeded(api.DestroySpace(modelSpace));
            if (model.Handle != 0) GazeCallSucceeded(destroyMenuModel(model));
        }
    }

    private (byte[] Glb, string[] NodeNames) ReadMenuModelAsset(RenderModelPropertiesEXT properties)
    {
        var info = new RenderModelAssetCreateInfoEXT
            { Type = StructureType.RenderModelAssetCreateInfoExt, CacheId = properties.CacheId };
        RenderModelAssetEXT asset = default;
        try
        {
            RequireMenuModelResult(createMenuModelAsset(session, &info, &asset), "create model asset");
            var data = new RenderModelAssetDataEXT { Type = StructureType.RenderModelAssetDataExt };
            RequireMenuModelResult(menuModelAssetData(asset, null, &data), "measure model asset");
            if (data.BufferCountOutput is < 20 or > MaxMenuModelBytes)
                throw new InvalidOperationException($"Unexpected model asset size: {data.BufferCountOutput} bytes.");
            byte[] bytes = new byte[data.BufferCountOutput];
            data.BufferCapacityInput = data.BufferCountOutput;
            fixed (byte* buffer = bytes)
            {
                data.Buffer = buffer;
                RequireMenuModelResult(menuModelAssetData(asset, null, &data), "read model asset");
            }
            if (data.BufferCountOutput != bytes.Length)
                throw new InvalidOperationException("The controller model changed size while being read.");
            return (bytes, ReadMenuModelNodeNames(asset, properties.AnimatableNodeCount));
        }
        finally
        {
            if (asset.Handle != 0) GazeCallSucceeded(destroyMenuModelAsset(asset));
        }
    }

    private string[] ReadMenuModelNodeNames(RenderModelAssetEXT asset, uint count)
    {
        if (count == 0) return [];
        if (count > 256) throw new InvalidOperationException("Controller model has too many animatable nodes.");
        var properties = stackalloc RenderModelAssetNodePropertiesEXT[(int)count];
        var info = new RenderModelAssetPropertiesEXT { Type = StructureType.RenderModelAssetPropertiesExt,
            NodePropertyCount = count, NodeProperties = properties };
        RequireMenuModelResult(menuModelAssetProperties(asset, null, &info), "read model node names");
        var names = new string[count];
        for (int i = 0; i < names.Length; i++)
        {
            var name = new ReadOnlySpan<byte>(properties[i].UniqueName, sizeof(RenderModelAssetNodePropertiesEXT));
            int end = name.IndexOf((byte)0);
            if (end <= 0) throw new InvalidOperationException("Invalid controller model node name.");
            names[i] = Encoding.UTF8.GetString(name[..end]);
        }
        return names;
    }

    private void RequireMenuModelResult(Result result, string operation)
    {
        if (!GazeCallSucceeded(result)) throw new InvalidOperationException(operation + ": " + result);
    }

    private void DestroyMenuModels()
    {
        for (int hand = 0; hand < menuModels.Length; hand++) DestroyMenuModel(hand);
    }

    private void DestroyMenuModel(int hand)
    {
        if (menuModels[hand] is not { } model) return;
        menuModels[hand] = null;
        GazeCallSucceeded(api.DestroySpace(model.Space));
        GazeCallSucceeded(destroyMenuModel(model.Handle));
    }
}
