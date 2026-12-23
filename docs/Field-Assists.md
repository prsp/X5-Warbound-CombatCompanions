# Stance-Aware Field Assists

X5 Warbound includes field-assist routines that react to what the Host is doing. These are separate from Base Steward work and can help the party gather resources while exploring.

## Mining Assist

When the Host uses a mining tool against a mineable wall, companions with Mine Assist enabled can spread out and help mine nearby ore veins.

Behavior and safeguards:
- Companions look for nearby mineable targets around the Host's mining activity.
- They spread across available targets rather than intentionally occupying the same position.
- Mining Assist is not intended to break player-built structures.
- Combat and other higher-priority survival actions can interrupt gathering.

Enable or disable Mine Assist per companion from the Cfg party controls, or use:

```text
/ai <tank|fighter|mage|ranger|all> mine on
/ai <tank|fighter|mage|ranger|all> mine off
```

## Forage Assist

Forage Assist helps collect eligible wild plants and berries encountered during exploration.

- Enable or disable it per companion.
- The Host can use the party Cfg controls to toggle Food / Forage Assist for the team.
- The chat command uses `food` as the player-facing alias:

```text
/ai <tank|fighter|mage|ranger|all> food on
/ai <tank|fighter|mage|ranger|all> food off
```

Forage is a field-gathering assist. It is distinct from the Base Steward's crop-plot farming routine.

## Fishing Assist

Fishing Assist mirrors the Host's fishing stance. See the dedicated [Fishing Assist](Fishing-Assist.md) guide for detection rules, fishing-spot reservations, action priorities, and troubleshooting.

Quick controls:

```text
/ai <tank|fighter|mage|ranger|all> fish on
/ai <tank|fighter|mage|ranger|all> fish off
```

## Priority & Practical Behavior

Field assists do not force a companion to gather continuously. Combat, threats, survival needs, and following the Host can take priority. A companion may pause an assist when its conditions are no longer valid.

Assist preferences are configured per companion and stored locally.

## Related Guides

- [Quick Start & HUD](Quick-Start-and-HUD.md)
- [Fishing Assist](Fishing-Assist.md)
- [Chat Commands](Commands.md)
- [Autonomous Base Steward](Base-Steward-Mode.md)
