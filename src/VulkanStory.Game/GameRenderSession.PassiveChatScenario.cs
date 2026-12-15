using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool PassiveChatHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_PASSIVE_CHAT_HARNESS") == "1";
    private enum ChatStep { Closed, FirstMessage, AlternateChannel, Updated, HeadTurn, CharacterTurn, Near, Thick,
        Focused, Unfocused, OverlapReference, Overlap, PointerSetup, Gesture, Pause, Settings, Leave, Menu }
    private ChatStep chatStep;
    private int chatFrames;
    private ClientMain? chatWorld;
    private HudDialogChat? stockChat;
    private ChatOverlapDialog? chatOverlap;
    private bool chatWasOpen, chatWasFocused;
    private int chatGroup;
    private float chatYaw;
    private readonly ChatEye?[] chatEyes = new ChatEye?[2];
    private readonly ChatEye?[] chatLoading = new ChatEye?[2];
    private readonly HashSet<int>[] chatPassiveInk = [[], []];
    private ChatEye[] chatBaseline = [], chatRestored = [], chatNear = [];

    private readonly record struct ChatInk(int Count, double X);
    private sealed record ChatEye(int Width, ChatInk First, ChatInk Second, int Backing, int Foreground, int PassiveInkMatches);

    private void PreparePassiveChatScenario(ClientMain world)
    {
        chatWorld = world;
        stockChat = scenarioGui!.LoadedGuis(world)!.OfType<HudDialogChat>().Single();
        chatWasOpen = stockChat.IsOpened();
        chatWasFocused = stockChat.Focused;
        chatGroup = world.currentGroupid;
        chatYaw = world.mouseYaw;
        stockChat.DoClose();
        AddChatFixtureMessage("#00FFFF", "STEREO CHAT HISTORY ALPHA");
        stockChat.DoClose(); // Do not let Auto Chat open it until the closed sample is taken.
    }

    private void AddChatFixtureMessage(string color, string text, int? group = null) =>
        chatWorld!.eventManager.TriggerNewServerChatLine(group ?? chatWorld.currentGroupid,
            $"<font color=\"{color}\">{text}</font>", EnumChatType.OthersMessage, null);

    private void SelectChatFixtureGroup(int group)
    {
        var tabs = stockChat!.Composers["chat"].GetHorizontalTabs("tabs");
        tabs.SetValue(Array.FindIndex(tabs.tabs, tab => tab.DataInt == group));
    }

    private void ConfigurePassiveChatDepth()
    {
        if (!PassiveChatHarness || chatWorld == null || chatStep >= ChatStep.Leave) return;
        bool near = chatStep >= ChatStep.Near;
        MenuPanels.DepthSettings = MenuPanels.DepthSettings with
        {
            VrPanelRaiseCm = near ? 5 : 0,
            VrPanelRecessCm = near ? 0 : 5,
            VrHudDistanceCm = StackScenarioDistanceCm,
            VrPanelThicknessCm = chatStep >= ChatStep.Thick ? 5 : 0
        };
    }

    private void CapturePassiveChatEye(int eye)
    {
        if (PassiveChatHarness && workspaceStageStarted && !headlessDone &&
            (chatFrames >= 4 || chatStep is ChatStep.Pause or ChatStep.Settings) &&
            chatStep is not (ChatStep.Leave or ChatStep.Menu))
        {
            var passiveInk = chatPassiveInk[eye];
            if (chatStep == ChatStep.Thick) passiveInk.Clear();
            var image = ReadGameplayHotbarEye(eye);
            var window = MenuPanels.PassiveChatFaceForHarness is { } face && chatStep != ChatStep.Focused
                ? HudScenarioWindow(image, eye, face, padding: .025f)
                : ((int Left, int Bottom, int Right, int Top)?)null;
            chatEyes[eye] = ScanChatEye(image, window,
                capturePassiveInk: chatStep == ChatStep.Thick ? passiveInk : null,
                comparePassiveInk: chatStep == ChatStep.Focused ? passiveInk : null);
        }
    }

    private void CapturePassiveChatLoadingEye(int eye)
    {
        if (PassiveChatHarness && !workspaceStageStarted && chatLoading[eye] == null)
            chatLoading[eye] = ScanChatEye(ReadGameplayHotbarEye(eye));
    }

    private static ChatEye ScanChatEye(TextureCaptureData image,
        (int Left, int Bottom, int Right, int Top)? window = null,
        HashSet<int>? capturePassiveInk = null, HashSet<int>? comparePassiveInk = null)
    {
        var bytes = image.Bytes!;
        int first = 0, second = 0, backing = 0, foreground = 0, passiveMatches = 0;
        long firstX = 0, secondX = 0;
        // Keep the sampling phase fixed so focused/passive masks compare the same pixels.
        for (int y = 0; y < image.Height; y += 2)
        for (int x = 0; x < image.Width; x += 2)
        {
            int offset = (y * image.Width + x) * 4;
            uint rgb = PackRgb(bytes, offset);
            int r = (int)(rgb & 255), g = (int)(rgb >> 8 & 255), b = (int)(rgb >> 16 & 255);
            if (r < 30 && g > 225 && b < 30) foreground++;
            if (window is { } region &&
                (x < region.Left || x >= region.Right || y < region.Bottom || y >= region.Top)) continue;
            if (r < 35 && g > 210 && b > 210) { first++; firstX += x; }
            if (r > 210 && g < 35 && b > 210)
            {
                second++;
                secondX += x;
                capturePassiveInk?.Add(offset);
                if (comparePassiveInk?.Contains(offset) == true) passiveMatches++;
            }
            if (Math.Abs(r - 27) <= 2 && Math.Abs(g - 32) <= 2 && Math.Abs(b - 36) <= 2)
                backing++;
        }
        return new(image.Width, new(first, firstX / (double)Math.Max(1, first)),
            new(second, secondX / (double)Math.Max(1, second)), backing, foreground, passiveMatches);
    }

    private void ObservePassiveChatScenario()
    {
        if (chatStep == ChatStep.Menu)
        {
            if (!frontEndSubmittedThisFrame || platform.IsServerRunning ||
                ClientProgram.screenManager is not { } manager || ActiveScreen(manager) is not { ShowMainMenu: true }) return;
            for (int eye = 0; eye < 2; eye++)
            {
                Device.SelectOpenXrDefaultFramebuffer(eye);
                try { RequireNoChatInk(ScanChatEye(ReadGameplayHotbarEye(eye)), "front end"); }
                finally { Device.SelectOpenXrDefaultFramebuffer(0); }
            }
            RecordChatCheck("Menu", new { eyes = 2 });
            workspaceStage = WorkspaceScenario.Done;
            FinishDialogWorkspaceScenario(null);
            return;
        }
        if (!worldPairComposedThisFrame) return;
        if (chatStep == ChatStep.Leave)
        {
            ClickHudPriorityPauseButton("OnLeaveWorld");
            chatStep = ChatStep.Menu;
            return;
        }
        chatFrames++;
        if (chatEyes.Any(sample => sample == null)) return;
        var eyes = chatEyes.Select(sample => sample!).ToArray();
        var world = chatWorld!;
        var chat = stockChat!;
        switch (chatStep)
        {
            case ChatStep.Closed:
                foreach (var sample in eyes) RequireNoChatInk(sample, "closed stock chat");
                foreach (var sample in chatLoading) RequireNoChatInk(sample ??
                    throw new InvalidOperationException("No composed loading eye was sampled."), "loading");
                RecordChatCheck("Loading", new { eyes = 2 });
                Require(chat.TryOpen(), "Stock chat did not open.");
                chat.UnFocus();
                break;
            case ChatStep.FirstMessage:
                RequireChatStereo(eyes, sample => sample.First);
                foreach (var sample in eyes) Require(sample.Second.Count < 20, "Future message appeared before delivery.");
                int alternate = chat.Composers["chat"].GetHorizontalTabs("tabs").tabs.First(tab => tab.DataInt != chatGroup).DataInt;
                AddChatFixtureMessage("#FF00FF", "STEREO CHAT CHANNEL BRAVO", alternate);
                SelectChatFixtureGroup(alternate);
                break;
            case ChatStep.AlternateChannel:
                RequireChatStereo(eyes, sample => sample.Second);
                foreach (var sample in eyes) Require(sample.First.Count < 20, "Passive chat mixed two stock channels.");
                SelectChatFixtureGroup(chatGroup);
                AddChatFixtureMessage("#FF00FF", "STEREO CHAT HISTORY BRAVO");
                break;
            case ChatStep.Updated:
                RequirePassiveChat(eyes);
                var face = MenuPanels.PassiveChatFaceForHarness ??
                    throw new InvalidOperationException("No production passive chat face.");
                var (hotbar, placement, anchor) = MenuPanels.GameplayHudFaceForHarness();
                var rowCenter = Vector3.Transform(hotbar.ControlPoint(.5f, .5f, VrControlDepth.Flat), placement);
                var chatCenter = Vector3.Transform(HudScenarioPoint(face) - anchor.Position, Quaternion.Inverse(anchor.Heading));
                Require(hotbar.Extent.Width > 0 && Math.Abs(chatCenter.X - rowCenter.X) < .01f && chatCenter.Y > rowCenter.Y,
                    "Passive chat is not centered above the hotbar.");
                chatBaseline = eyes;
                SetRowHeadYaw(.17f);
                break;
            case ChatStep.HeadTurn:
                RequirePassiveChat(eyes);
                for (int eye = 0; eye < 2; eye++)
                    Require(eyes[eye].Second.X > chatBaseline[eye].Second.X + eyes[eye].Width * .04,
                        "A head-only glance did not move the image of the character-anchored chat toward center.");
                SetRowHeadYaw(0);
                world.mouseYaw += .5f;
                break;
            case ChatStep.CharacterTurn:
                RequirePassiveChat(eyes);
                for (int eye = 0; eye < 2; eye++)
                    Require(Math.Abs(eyes[eye].Second.X - chatBaseline[eye].Second.X) < eyes[eye].Width * .02,
                        "Chat did not follow the character's turn.");
                world.mouseYaw = chatYaw;
                break;
            case ChatStep.Near:
                RequirePassiveChat(eyes);
                Require(ChatDisparity(eyes) > ChatDisparity(chatBaseline) + 2,
                    "Shared protrusion and recession did not change chat's stereo depth.");
                chatNear = eyes;
                break;
            case ChatStep.Thick:
                RequirePassiveChat(eyes);
                for (int eye = 0; eye < 2; eye++)
                    Require(eyes[eye].Backing > chatNear[eye].Backing + 30,
                        "Shared thickness did not add visible chat backing.");
                world.api.Gui.RequestFocus(chat);
                chat.Composers["chat"].FocusElement(0);
                break;
            case ChatStep.Focused:
                RequireChatStereo(eyes, sample => sample.Second);
                for (int eye = 0; eye < 2; eye++)
                {
                    var focused = eyes[eye];
                    var passive = chatPassiveInk[eye];
                    // The workspace can render larger glyphs than the passive panel.
                    // Count ink remaining at the old coordinates, not total focused ink.
                    Require(focused.PassiveInkMatches < passive.Count / 4,
                        $"Focused chat eye {eye} retained {focused.PassiveInkMatches}/{passive.Count} passive glyph samples.");
                }
                chat.UnFocus();
                break;
            case ChatStep.Unfocused:
                RequirePassiveChat(eyes);
                break;
            case ChatStep.OverlapReference:
                RequireChatStereo(eyes, sample => sample.Second);
                chatRestored = eyes;
                chatOverlap = new(world.api);
                world.RegisterDialog(chatOverlap);
                Require(chatOverlap.TryOpen(), "The unrelated overlap dialog did not open.");
                break;
            case ChatStep.Overlap:
                var mirror = Device.ReadTextureForParity(openXrMirrorTexture)
                    ?? throw new InvalidOperationException("No composed desktop mirror for the passive chat overlap.");
                var mirrorChat = ScanChatEye(mirror);
                Require(mirrorChat.First.Count > 30 && mirrorChat.Second.Count > 30 && mirrorChat.Foreground > 100,
                    $"The desktop mirror lost stock chat or its foreground dialog: {mirrorChat}.");
                RecordChatCheck("DesktopMirror", mirrorChat);
                for (int eye = 0; eye < 2; eye++)
                {
                    int ink = eyes[eye].First.Count + eyes[eye].Second.Count;
                    int beforeOverlap = chatRestored[eye].First.Count + chatRestored[eye].Second.Count;
                    Require(eyes[eye].Foreground > 100 && ink > 30 && ink < beforeOverlap * .9,
                        $"Eye {eye} did not retain partially covered passive chat behind the foreground dialog.");
                }
                // Move with respect to the already anchored workspace so the
                // chat face is closer to the controller than the button.
                ((SimulatedXrRuntime)Device.OpenXr!).SetHeadPose(new(.14f, 0, .34f), 0);
                break;
            case ChatStep.PointerSetup:
                MenuPanels.QueuePassiveOverlapSampleForHarness(chatOverlap!, chatOverlap!.Button, MenuPanels.PassiveChatFaceForHarness);
                break;
            case ChatStep.Gesture:
                Require(chatOverlap!.Clicks == 1, "Menu Pointer gesture did not reach the foreground button.");
                RemoveChatOverlap();
                SetRowHeadYaw(0);
                OpenHudPriorityPause(world);
                break;
            case ChatStep.Pause:
                foreach (var sample in eyes) RequireNoChatInk(sample, "Pause");
                ClickHudPriorityPauseButton("OpenSettingsMenu");
                break;
            case ChatStep.Settings:
                if (workspacePause!.SingleComposer.DialogName == "escapemenu" && chatFrames < 15) return;
                Require(workspacePause.SingleComposer.DialogName != "escapemenu", "Nested settings never opened.");
                foreach (var sample in eyes) RequireNoChatInk(sample, "nested settings");
                Require(workspacePause.OnEscapePressed() && !workspacePause.IsOpened(), "Stock settings did not close.");
                RestorePassiveChatScenario();
                OpenHudPriorityPause(world);
                break;
        }
        RecordChatCheck(chatStep.ToString(), eyes);
        Array.Clear(chatEyes);
        chatFrames = 0;
        chatStep++;
    }

    private static void RequireNoChatInk(ChatEye eye, string screen) =>
        Require(eye.First.Count < 20 && eye.Second.Count < 20, $"{screen} contained chat fixture colors: {eye}.");

    private static double ChatDisparity(ChatEye[] eyes) => Math.Abs(eyes[0].Second.X - eyes[1].Second.X);

    private static void RequirePassiveChat(ChatEye[] eyes)
    {
        RequireChatStereo(eyes, sample => sample.First);
        RequireChatStereo(eyes, sample => sample.Second);
    }

    private static void RequireChatStereo(ChatEye[] eyes, System.Func<ChatEye, ChatInk> marker)
    {
        foreach (var sample in eyes)
        {
            var ink = marker(sample);
            Require(ink.Count > 30, $"Missing chat artwork: {sample}.");
        }
        Require(Math.Abs(marker(eyes[0]).X - marker(eyes[1]).X) > 10, "Chat rendered with identical eye positions.");
    }

    private void RecordChatCheck(string step, object detail) =>
        workspaceChecks.Add(new { scenario = $"PassiveChat/{step}", status = "pass", detail });

    private void RemoveChatOverlap()
    {
        if (chatOverlap is not { } dialog) return;
        dialog.TryClose();
        chatWorld!.UnregisterDialog(dialog);
        dialog.Dispose();
        chatOverlap = null;
    }

    private void RestorePassiveChatScenario()
    {
        if (chatWorld is not { disposed: false } world) return;
        RemoveChatOverlap();
        if (workspacePause?.IsOpened() == true) workspacePause.TryClose();
        SetRowHeadYaw(0);
        world.mouseYaw = chatYaw;
        if (world.currentGroupid != chatGroup) SelectChatFixtureGroup(chatGroup);
        if (!chatWasOpen) stockChat!.DoClose();
        else
        {
            if (!stockChat!.IsOpened()) stockChat.TryOpen();
            if (chatWasFocused) world.api.Gui.RequestFocus(stockChat);
        }
        chatWorld = null;
    }

    private sealed class ChatOverlapDialog(ICoreClientAPI api) : GuiDialog(api)
    {
        public override string ToggleKeyCombinationCode => null!;
        internal int Clicks { get; private set; }
        internal GuiElement Button => SingleComposer.GetElement("overlap");

        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            SingleComposer = capi.Gui.CreateCompo("passive-chat-overlap-fixture", ElementBounds.Fixed(245, 180, 200, 270))
                .AddStaticCustomDraw(ElementBounds.Fixed(0, 135, 200, 135), (context, _, bounds) =>
                {
                    context.SetSourceRGB(0, 1, 0);
                    context.Rectangle(bounds.bgDrawX, bounds.bgDrawY, bounds.InnerWidth, bounds.InnerHeight);
                    context.Fill();
                })
                .AddSmallButton("Overlap", () => { Clicks++; return true; }, ElementBounds.Fixed(54, 153, 92, 35),
                    key: "overlap")
                .Compose();
        }
    }
}
