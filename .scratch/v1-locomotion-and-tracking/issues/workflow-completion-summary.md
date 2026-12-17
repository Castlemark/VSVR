# V1 locomotion and tracking

## Delivered

- **Movement:** Standing room-scale walking and joystick travel work together under stock physics. Players can adjust Lean Distance, choose Controller Facing or Player Facing, and remap 45-degree snap turns.
- **Posture and tracking:** Physical crouch and held sneak work together. Sneak shading and per-eye obstruction masks provide visual feedback. Tracking recovery discards missed movement.
- **Controls:** Steam Frame bindings, menu shortcuts and conflict previews were expanded. Text focus preserves physical sneak, and Controller Layouts flags unavailable game hotkeys without deleting assignments.

## Verification

- **Simulated stereo:** `loco-v1-au` passed 38/38 checks in each of four runs, twice at 90 Hz and twice at 120 Hz. On clear, level ground, a held lean caused no drift, a 60 cm step moved the player 60 cm, and a 50 cm step added 50 cm to joystick travel.
- **Dialogs:** `loco-v1-at` passed 33/33 checks. The final change controlled replay terrain and starting motion without changing gameplay physics.
- **Final review:** No blocking findings at `36aeae5`.

## Caveats

- **Hardware:** Step detection and the final Lean Distance still need headset tuning. The final candidate was packaged but not deployed.
- **Scope:** Standing single-player play with matching controllers and snap turns only. Avatar animation belongs to a later workflow.
