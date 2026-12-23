# Mobility & Vehicle Escort

This guide describes X5 Warbound's companion travel and follow features for Core Keeper **1.3.1.3**.

## Overview

Mobility features help companions keep up with the Host across difficult terrain and while using supported forms of transport.

## Mount Squad

Companions can use mounts and follow the Host as a traveling group. This allows the party to move together instead of leaving companions behind on foot.

## Hookshot Traversal

Companions can use the Hookshot to cross gaps and navigate terrain that would otherwise interrupt normal following.

## Auto-Teleport & Recall

Warbound includes recovery behavior for companions that become separated from the Host:
- Auto-Teleport helps a companion recover its position when normal path following cannot keep up.
- Recall lets the Host call online companions back.

Use the party HUD or the Host chat command:

```text
/ai recall
```

## Vehicle Escort

Auto-Escort supports following the Host while traveling with:
- Boats.
- Minecarts / rail carts.
- Supported vehicles.
- Mounts.

The follow behavior includes handling for route obstacles such as wall edges that can otherwise leave a companion stuck behind.

## Practical Notes

- Travel behavior is situational; terrain, access, and current AI priorities can affect whether a companion can follow immediately.
- Combat and urgent survival behavior can interrupt travel.
- Recall is available when companions need to regroup.

## Related Guides

- [Quick Start & HUD](Quick-Start-and-HUD.md)
- [Chat Commands](Commands.md)
- [Field Assists](Field-Assists.md)
