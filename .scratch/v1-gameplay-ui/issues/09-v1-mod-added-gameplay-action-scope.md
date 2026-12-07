# V1 mod-added gameplay action scope
Type: grilling
Status: resolved
Blocked by: 2

## Question
Which mod-added gameplay actions must V1 support in VR, and must each supported action offer both native tracked-controller interaction and remappable controller bindings? Decide general mod-action compatibility versus selected integrations; keep mod-provided UI as the separate question in V1 menus and dialogs.

## Answer
## Decision
Mod-added gameplay actions are out of scope for V1. V1 does not guarantee VR support for arbitrary actions added by mods, and this decision does not require a general VR action API for third-party mods.

Examples discussed to make the boundary concrete: XSkills registers an extra `R` hotkey to switch to its skill hotbar (`https://github.com/Xandu93/VSMods`, `mods/xskills/src/XSkills.cs`); CarryCapacity adds a context-dependent carry action requiring sneak + held right-click with empty hands (`https://github.com/copygirl/CarryCapacity`). Neither custom behavior is required to have VR controls in V1. Current repository inspection also found no general bridge from arbitrary registered mod hotkeys to OpenXR bindings or gesture mappings (`src/VulkanStory.Game/HotkeyRegistrationConsumerPatches.cs`, `src/VulkanStory.Game/Input/SdlGamepadInput.cs`, `src/VulkanStory.Game/Input/ControllerSettingsDialog.cs`). These examples illustrate action shapes, not promises about mod version compatibility or popularity.

Preserve supported VR input through the vanilla action path when a mod changes the effect of a vanilla action; V1 does not guarantee that the mod's custom behavior will be represented correctly. Mod-provided UI is not excluded by this decision and remains for `V1 menus and dialogs`.

No new tickets, dependencies, fog graduations, or invalidations are proposed. This decision classifies mod-added gameplay actions as out of scope; the ticket itself resolves the scope question and remains on the route. No code, game, build, or tests were run.

User input: Let's define the scope
