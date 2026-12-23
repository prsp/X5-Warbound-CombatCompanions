# X5 Warbound – Friendly AI Players (Core Keeper Mod)

Standalone, offline-first friendly AI companion mod for **Core Keeper 1.3.1.3**. The published Workshop configuration is **Steam Workshop-safe** and does not require enabling **Skip Safety Checks**.

Deploys up to **4 AI companions** — `Tank`, `Fighter`, `Mage`, and `Ranger` — in the hosted world, each with independent character data, inventory, equipment, skills, appearance, and combat behavior.

X5 Warbound is designed for solo players who want a complete local AI squad: companions can fight, gather resources, fish, travel with the Host, manage a configured home base, and interact through role-based dialogue. It does not require Node.js, an external AI bridge, API keys, or a hosted LLM service.

## Worldwide Localization

**14 built-in languages + Auto (15 modes)** are included, with no separate language packs or DLC. Full UI and game-term translation covers English, Thai, Simplified Chinese, Traditional Chinese, Japanese, Korean, Russian, German, French, Italian, Brazilian Portuguese, Spanish, Polish, and Ukrainian.

The language setting can follow Core Keeper's selected language automatically, with the operating-system language as fallback. The Cfg header includes a language control for cycling through modes and resetting to Auto.

## Wiki & Guides

| Guide | Description |
|---|---|
| [Quick Start & HUD](docs/Quick-Start-and-HUD.md) | Getting started, HUD, Cfg, party controls, skills, inventory, and equipment |
| [Autonomous Base Steward](docs/Base-Steward-Mode.md) | Base pin/radius, autonomous chores, production quotas, and raw-material reserves |
| [Field Assists](docs/Field-Assists.md) | Mining, forage, and stance-aware gathering while exploring |
| [Fishing Assist](docs/Fishing-Assist.md) | Host-stance Fishing Assist, fishing positions, priorities, and safeguards |
| [Mobility & Vehicle Escort](docs/Mobility-and-Vehicle-Escort.md) | Mount Squad, Hookshot traversal, Recall, and vehicle following |
| [Character Customization, Gear & Skills](docs/Character-Customization-and-Gear.md) | Appearance, Vanity, naming, inventory, slot locks, Talent trees, and durability |
| [Party Banter & X5 AI Chatter](docs/Party-Banter-and-X5-Chatter.md) | Roleplay dialogue, speech bubbles, companion replies, and teachable chat rules |
| [Chat Commands](docs/Commands.md) | Host-only chat commands, selectors, aliases, and examples |
| [Compatibility & Safety](docs/Compatibility-and-Safety.md) | Workshop safety, X5MultiPet boundaries, Quick Stack filters, localization, and release checks |
| [Steam Workshop BBCode — EN](docs/Steam-Workshop-BBCode-EN.txt) | English Workshop description source |
| [Steam Workshop BBCode — TH](docs/Steam-Workshop-BBCode-TH.txt) | Thai Workshop description source |

## Implemented Features

### 1. Standalone Local AI Squad

- Up to four companions: Tank, Fighter, Mage, and Ranger.
- Local/offline AI; no external server, Node.js, AI bridge, API key, or LLM.
- Combat assistance, boss-attack avoidance, role-appropriate weapon use, food buffs, and potion use.
- Summoning Tome auto-cast with minion-cap awareness and swap-back behavior.
- Independent companion inventory, equipment, skills, and appearance.

### 2. Autonomous Base Steward

- Assign companions to work independently at a configured base.
- Set a per-world base pin and choose a **16 / 24 / 32 tile** work radius.
- Safe crop harvesting, replanting, watering, and watering-can refills.
- Batch furnace smelting and Table Saw processing.
- Auto cooking that avoids interrupting a pot used by the Host.
- Ranch collection, Feeding Tray refills, and base item sweeping.
- Safe Wood / Coral / Gleam branch harvesting with mother-stump protection.
- Smart Quick Stack, shortage alerts, and base defense.
- Production stock caps with an **80% resume threshold**, plus raw-food and raw-wood safety reserves.

### 3. Stance-Aware Field Assists

- **Mine Assist:** helps mine nearby ore when the Host is actively mining.
- **Forage Assist:** gathers eligible wild plants and berries.
- **Fish Assist:** mirrors the Host's fishing stance and reserves separate fishing positions.

### 4. HUD, Gear, Skills & Appearance

- Movable companion HUD with live HP and party controls.
- Party Cfg controls for individual and batch actions, assist toggles, and base management.
- Equipment and Bag management, drag-and-drop gear, and manual slot locks.
- Twelve vanilla Talent trees with eight nodes each, manual allocation, free reset, and role-based Auto-Perk.
- Appearance customization for hair, eyes, skin, outfits, Vanity, and companion names.

### 5. Mobility & Vehicle Escort

- Mount Squad behavior.
- Hookshot traversal for gaps and difficult terrain.
- Auto-Teleport recovery and Host Recall.
- Escort behavior while the Host uses boats, rail carts, supported vehicles, or mounts.

### 6. Keep-Inventory & Durability Protection

- Companion grave recovery that restores the companion's items and cleans up its grave marker.
- Anti-duplication safeguards during recovery.
- DURABILITY-LOCK protects tracked equipment and tools from durability loss; it does not repair already-broken items.

### 7. Roleplay Banter & X5 AI Chatter

- Four role-based companion personalities.
- Event-driven dialogue and overhead speech bubbles.
- Occasional companion-to-companion reply chains.
- Player-taught question/reply rules, up to **200** rules, with `{host}`, `{me}`, `{hp}`, and `{hunger}` variables.
- Clipboard copy/paste for sharing chatter rule packs.

### 8. Localization & Workshop Safety

- 14 built-in languages plus Auto.
- Host-only command handling and local companion preferences.
- Published Workshop settings: `skipSafetyChecks: 0` and `requiredOn: 0`.
- Designed to coexist with **X5MultiPet** while respecting its reserved inventory range `[27, 30)`.

## Host Chat Commands

```text
/ai [tank|fighter|mage|ranger|all] on|off|fight|stop|recall|status
/ai [tank|fighter|mage|ranger|all] mine [on|off]
/ai [tank|fighter|mage|ranger|all] food [on|off]
/ai [tank|fighter|mage|ranger|all] fish [on|off]
/ai [tank|fighter|mage|ranger|all] stack
/ai [tank|fighter|mage|ranger|all] perk [auto|reset]
/ai hud [on|off]
/ai chat [on|off]
/ai steward
```

`food` is the player-facing alias for Forage Assist. `stack` deposits from the selected companion; `/ai all stack` runs the party Quick Stack operation. `/ai all perk auto|reset` applies the party-wide perk action. `/ai steward` opens the Base Steward controls.

See [Chat Commands](docs/Commands.md) for exact syntax and examples.

## Planned Features

The following remain future work and are **not described as implemented** in the current documentation:

- Radial Command Wheel.
- Tactical Stances.

## Workshop Safety & Build Notes

- Published Workshop asset: `skipSafetyChecks: 0` and `requiredOn: 0`.
- **0 runtime Reflection** and **0 runtime Harmony instance/API use** are intended verified build constraints. Patches are declared with `[HarmonyPatch]` attributes for loader discovery; this does not mean the mod has no declarative Harmony patch declarations.
- Re-check the actual packaged assembly and Workshop asset for every release.
- Host-only command handling; companion participation and assist preferences are stored locally through `PlayerPrefs`.

## Credits & License

- Adapted from [Core Keeper AI Companions](https://github.com/Luminous-Moa/corekeeper-ai-companions) by Luminous-Moa (MIT License). See [LICENSE](LICENSE).
- Unofficial community mod built with Pugstorm's Core Keeper ModSDK.
