# Autonomous Base Steward Mode

This guide covers the Autonomous Base Steward system in X5 Warbound for Core Keeper **1.3.1.3**.

## Overview

Base Steward assigns an individual companion to work autonomously inside a configured home-base area while the Host explores elsewhere. The feature is opened from **Cfg → ⌂ Base** or with the Host chat command:

```text
/ai steward
```

The base location, work radius, and related settings are saved per world.

## Configure a Base

1. Open **Cfg → ⌂ Base**, or enter `/ai steward` as the Host.
2. Set the base center using the Base Pin control. The pin flow uses a two-step confirmation to reduce accidental changes.
3. Choose a work radius of **16, 24, or 32 tiles**.
4. Assign the desired companion to Base Steward duty.
5. Review the base controls and quota settings before leaving the area.

Base configuration is stored separately for each world.

## Autonomous Work

### Safe Farming

Stewards can:
- Harvest mature crops.
- Replant available seeds.
- Water dry crop plots.
- Refill watering cans from reachable water sources.

**Build-protection rule:** farming actions are restricted so the Steward does not dig base floors, rugs, or sprinklers.

### Batch Smelting & Sawing

Stewards can supply production stations and collect completed output:
- Move raw ore into furnaces.
- Move logs into Table Saws.
- Collect finished bars and planks in batches rather than making constant single-item trips.

### Auto Cooking

The cooking routine:
- Finds eligible raw ingredients in base storage.
- Pairs ingredients in the Cooking Pot to make meals with useful food or buff value.
- Does not interrupt a pot currently being used by the Host.
- Moves surplus cooked meals into the designated kitchen storage.

### Ranch & Base Sweeper

Stewards can:
- Collect ranch drops such as milk, wool, and eggs.
- Refill Feeding Trays.
- Collect eligible loose items inside the configured base area.

The sweeper keeps clear of the immediate player area so it does not compete with the Host for nearby dropped items.

### Safe Wood Harvest

Stewards harvest grown branches from supported farmed trees:
- Wood
- Coral
- Gleam

A three-layer protection check is used to avoid striking the mother-root stump. The intended target is the grown branch, not the base stump.

### Smart Quick Stack & Shortage Alerts

Stewards sort eligible output into matching storage in the base. The Base UI can flag shortages or storage problems, including:
- Missing or insufficient watering cans.
- Low seed availability.
- Full or unavailable chest capacity.

### Base Defense

If a hostile creature enters the base perimeter, a Steward can interrupt its current chore to defend the base. Once the threat is handled, the companion can resume its assigned work.

## Production Quotas & Safety Reserves

Open **Cfg → ⌂ Base → Quotas** to configure production limits and protected raw materials.

### Production Stock Caps

Set a maximum stock target for supported output categories:
- Cooked dishes.
- Planks.
- Farmed logs.
- Smelted bars.
- Crops.

When a category reaches its configured cap, the Steward pauses new production for that category. Production resumes when stock falls to **80% of the cap**. This hysteresis avoids repeated start/stop trips around the limit.

### Raw Material Safety Reserves

Set minimum quantities of raw food and raw wood that should remain in storage. The Steward treats these reserves as protected stock and should not consume them for cooking or sawing.

Use reserves to keep essential crafting ingredients available while still allowing the base to produce surplus goods.

## Practical Notes

- The Host can configure the base through the in-game Cfg interface.
- Base center and radius are saved per world.
- Work is limited to the configured base area and reachable stations, containers, plots, and water sources.
- A missing tool, seed, ingredient, reachable station, or available chest space can prevent a task from completing; check the Base UI shortage indicators.
- Base Steward is a work mode, not a replacement for the companion's combat and survival systems.

## Related Guides

- [Quick Start & HUD](Quick-Start-and-HUD.md)
- [Chat Commands](Commands.md)
- [Compatibility & Safety](Compatibility-and-Safety.md)
