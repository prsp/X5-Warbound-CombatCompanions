# X5 Warbound – Friendly AI Players (Core Keeper Mod)

Standalone, offline-first friendly AI companion mod for **Core Keeper 1.3.1.3** (Steam Workshop-safe build, **no Skip Safety Checks required**).

Drops up to **4 AI companions** (`Tank`, `Fighter`, `Mage`, `Ranger`) into your hosted world as local Netcode thin-client players with independent inventories, equipment grids, skills, and combat AI.

## Wiki

| Guide | Description |
|---|---|
| [Quick Start & HUD](docs/Quick-Start-and-HUD.md) | Getting started, Companion HUD, saved settings, and planned Party Settings |
| [Fishing Assist](docs/Fishing-Assist.md) | Fishing Assist design and implementation status |
| [Chat Commands](docs/Commands.md) | Host chat commands and aliases |
| [Compatibility & Safety](docs/Compatibility-and-Safety.md) | Workshop safety requirements, integration guardrails, and planned Quick Stack |

> **Documentation status:** The Wiki distinguishes implemented behavior from planned or not-yet-implemented features. In particular, Party Settings (Cfg), Fishing Assist, and Smart Filtered Quick Stack are not documented as released features unless their implementation is present in the current source.

## Features

- **Steam Workshop-safe (`skipSafetyChecks=False`)**: No `System.Reflection` or `HarmonyLib.Harmony` runtime references; uses declarative `[HarmonyPatch]` and safe managed shims (`WarboundShims.cs`).
- **Per-world persistence via `PlayerPrefs`**: Companion character data, inventories, skills, starter weapon markers, and enabled world members persist across game restarts.
- **Mining / Forage Assist**: Host commands can toggle mining and forage assistance per companion.
- **Mage / Ranged Mana Support**: Staff weapons (`ConsumesManaCD`) are supported as ranged candidates with `ManaCD` checks and automatic mana-recovery swap-back; `MiningPick` / `Sledge` are kept as fallback only.
- **Host-side Connect Notice Rewrite**: Rewrites the host-side `<Host> connected.` notice to the AI companion's name on spawn.
- **Tab-Only Draggable HUD**: Separate companion information panel; compatible with `X5MultiPet` (separate UI).

## Chat Commands (Host only)

```text
/ai [tank|fighter|mage|ranger|all] on|off|fight|stop|recall|status
/ai [tank|fighter|mage|ranger] mine [on|off]
/ai [tank|fighter|mage|ranger] forage|food [on|off]
/ai hud [on|off]
```

See [Commands](docs/Commands.md) for details and unsupported/planned commands.

## Build Notes

- Compiled and verified with Unity Roslyn `csc.dll` (`EXIT: 0 | ERRORS: 0`).
- IL verified with `Mono.Cecil` (only `System.Reflection.DefaultMemberAttribute` and declarative `HarmonyLib.HarmonyPatch`).

## Credits & License

- Adapted from [Core Keeper AI Companions](https://github.com/Luminous-Moa/corekeeper-ai-companions) by Luminous-Moa (MIT License). See [LICENSE](LICENSE).
- Unofficial community mod built with Pugstorm's Core Keeper ModSDK.
