# X5 Warbound – Friendly AI Players (Core Keeper Mod)

Standalone, offline-first friendly AI companion mod for **Core Keeper 1.3.1.3**. The published Workshop configuration is **Steam Workshop-safe** and does not require enabling **Skip Safety Checks**.

Deploys up to **4 AI companions** — `Tank`, `Fighter`, `Mage`, and `Ranger` — in the hosted world, each with independent character data, inventory, equipment, skills, and combat behavior.

## Worldwide Localization

**All-in-one 14-language localization + Auto (15 modes)** is built in, with no separate language packs or DLC. Full UI and game-term translation covers English, Thai, Simplified Chinese, Traditional Chinese, Japanese, Korean, Russian, German, French, Italian, Brazilian Portuguese, Spanish, Polish, and Ukrainian.

The language setting automatically syncs with Core Keeper's selected language in real time, with the operating-system language as fallback. In the **Cfg header**, Left-Click the language control to cycle through all 15 modes; Right-Click resets it to **Auto**.

The skill perk description panel is expanded to approximately **2.4× its previous height**, with multi-line wrapping designed for Thai and CJK text. Dynamic bonus-value formatting keeps current and next-rank values readable without cutting off long descriptions.

## Wiki

| Guide | Description |
|---|---|
| [Quick Start & HUD](docs/Quick-Start-and-HUD.md) | Companion HUD, Skills/Talent Trees, Party Settings (Cfg), and inventory controls |
| [Fishing Assist](docs/Fishing-Assist.md) | Host-stance Fishing Assist, Fish ON behavior, and safeguards |
| [Chat Commands](docs/Commands.md) | Host-only chat commands, selectors, aliases, and batch targets |
| [Compatibility & Safety](docs/Compatibility-and-Safety.md) | Workshop safety, X5MultiPet boundaries, Quick Stack filters, localization, and release checks |
| [Steam Workshop BBCode — EN](docs/Steam-Workshop-BBCode-EN.txt) | English Workshop description source |
| [Steam Workshop BBCode — TH](docs/Steam-Workshop-BBCode-TH.txt) | Thai Workshop description source |

## Implemented Features

- **Party · Settings (Cfg):** master Mine/Food/Fish toggles, per-companion matrix, Quick Stack All, Auto-Perk All, party batch actions, and language selection.
- **Worldwide Localization:** 14 built-in languages plus Auto; no separate language packs or DLC required.
- **Expanded Multi-line Perk Descriptions:** approximately 2.4× taller, Thai/CJK-safe wrapping, and dynamic current/next-rank bonus-value formatting.
- **Interactive Real Skill Talent Trees:** all 12 vanilla skill trees, 8 nodes per tree, manual allocation, free reset, role-based Auto-Perk, and per-world/per-companion persistence.
- **Summon Tome Auto-Cast & Swap-Back:** detects summoning weapons, casts while combat conditions allow, respects the actual minion cap, and restores a tome pulled from the bag to its original slot.
- **Smart Filtered Quick Stack & Manual Slot Lock:** one-way deposit from companion backpacks into nearby matching chests, protected-item filters, shared capacity planning, and persistent per-companion slot locks.
- **Fishing Assist (Fish ON):** companions mirror the Host's fishing stance, reserve separate fishing positions, and yield to combat and higher-priority actions.
- **Mining / Food Assist:** per-companion Mine and Food/Forage toggles.
- **DURABILITY-LOCK:** prevents protected equipment and hotbar tools from losing durability; this is not an auto-repair feature.
- **X5MultiPet coexistence:** Warbound keeps its UI separate and respects the reserved inventory range `[27, 30)`.

## Host Chat Commands

```text
/ai [tank|fighter|mage|ranger|all] on|off|fight|stop|recall|status
/ai [tank|fighter|mage|ranger|all] mine [on|off]
/ai [tank|fighter|mage|ranger|all] food [on|off]
/ai [tank|fighter|mage|ranger|all] fish [on|off]
/ai [tank|fighter|mage|ranger|all] stack
/ai [tank|fighter|mage|ranger|all] perk [auto|reset]
/ai hud [on|off]
```

`food` is an alias for Forage Assist. `stack` deposits from the selected companion; `/ai all stack` runs the party Quick Stack operation. `/ai all perk auto|reset` applies the party-wide perk action.

See [Chat Commands](docs/Commands.md) for the exact behavior and examples.

## Living Party — Party Banter & X5 AI Chatter

Companions react to world and party events with role-based dialogue, overhead speech bubbles, and occasional two-companion reply chains. The event set includes joining, hunger, combat and boss phases, low Host HP, revive, mining, fishing, foraging, Quick Stack, mounts, and Hookshot.

**X5 AI Chatter** lets the Host teach custom question/reply rules in Cfg → Teach, direct rules to a role or the whole party, preview replies, and exchange rule packs through the clipboard. Custom rules are saved locally; no external AI API is required.

See [Party Banter & X5 AI Chatter](docs/Party-Banter-and-X5-Chatter.md), [Quick Start & HUD](docs/Quick-Start-and-HUD.md), and [Chat Commands](docs/Commands.md).

## Planned Features

The following remain future work and are **not described as implemented** in the current source:

- Radial Command Wheel
- Tactical Stances

## Workshop Safety & Build Notes

- Published Workshop asset: `skipSafetyChecks: 0` and `requiredOn: 0`.
- **0 runtime Reflection** and **0 runtime Harmony instance/API use** are the intended verified build constraints. Patches are declared with `[HarmonyPatch]` attributes for loader discovery; this does not mean the mod has no declarative Harmony patch declarations.
- The repository's build notes record successful Roslyn compilation and IL verification. Re-check the actual packaged assembly and Workshop asset for every release.
- Host-only command handling; companion participation and assist preferences are stored locally through `PlayerPrefs`.

## Credits & License

- Adapted from [Core Keeper AI Companions](https://github.com/Luminous-Moa/corekeeper-ai-companions) by Luminous-Moa (MIT License). See [LICENSE](LICENSE).
- Unofficial community mod built with Pugstorm's Core Keeper ModSDK.
