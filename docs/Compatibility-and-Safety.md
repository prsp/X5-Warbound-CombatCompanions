# Compatibility & Safety

แนวทางความปลอดภัยของ X5 Warbound (CombatCompanions) สำหรับ Core Keeper **1.3.1.3**.

## Steam Workshop Safety

ค่าที่ตรวจพบใน Workshop asset `CombatCompanions.asset`:

| Setting | Current value |
|---|---|
| `skipSafetyChecks` | `0` — ไม่ต้องเปิด Skip Safety Checks |
| `requiredOn` | `0` — Host เป็นผู้จัดการ Companion; ไม่บังคับให้ผู้เล่นทุกคนติดตั้ง |
| `disableHarmonyPatching` | `0` — declarative patching เปิดใช้งานผ่าน Loader |

Build constraint ที่โปรเจกต์ระบุและต้องคงไว้:

- **0 runtime Reflection** — ไม่ใช้ `System.Reflection` เพื่อค้นหา/เรียก method แบบ runtime
- **0 runtime Harmony instance/API use** — ไม่สร้างหรือจัดการ Harmony instance เอง
- ใช้ declarative `[HarmonyPatch]` attributes ให้ PugMod Loader ค้นพบและ apply patch

ก่อนเผยแพร่ทุกครั้งควรตรวจ assembly ที่จะอัปโหลดจริงอีกครั้ง อย่าใช้เพียงข้อความใน README เป็นหลักฐานแทนไฟล์ Release

## Supported Game & Integration

- Target game version documented by this release: **Core Keeper 1.3.1.3**.
- X5 Warbound is designed for Host-led worlds and uses `requiredOn: 0`.
- X5MultiPet coexistence is supported. Warbound must respect the reserved inventory range `[27, 30)` and keep its UI separate from X5MultiPet.
- Do not assume compatibility with unrelated third-party mods unless they have been tested separately.

## Worldwide Localization

ระบบ Localization ในตัวรองรับ **14 ภาษา + Auto รวม 15 โหมด** โดยไม่ต้องติดตั้ง language pack หรือ DLC แยกต่างหาก ครอบคลุม English, Thai, Simplified Chinese, Traditional Chinese, Japanese, Korean, Russian, German, French, Italian, Brazilian Portuguese, Spanish, Polish, Ukrainian และ Auto.

- โหมด Auto ซิงก์ตามภาษาที่เลือกใน Core Keeper และใช้ภาษาของระบบปฏิบัติการเป็น fallback
- ปุ่มเลือกภาษาอยู่ที่แถบหัวหน้า Cfg
- HUD, Speech Bubbles และข้อความ UI รองรับการตัดบรรทัดหลายภาษา รวมถึงภาษาไทยและ CJK
- Custom chatter replies ที่ผู้เล่นเขียนเองจะไม่ถูกแปลอัตโนมัติ

## Host-only & Local Persistence

- Chat command dispatcher ทำงานเฉพาะ Host ในโลกที่ Host เป็นผู้เปิด
- `requiredOn: 0` หมายถึงไม่บังคับให้ Client ทุกคนติดตั้งม็อด
- Companion preferences and supported settings are stored locally through `PlayerPrefs`.
- Base pin and work radius are saved per world.
- Mine / Food / Fish assist preferences and Manual Slot Lock are stored per companion.
- Talent data is maintained per world and companion.

## Base Steward Safety

Base Steward works within a configured base pin and radius (16 / 24 / 32 tiles).

Documented safeguards include:
- Farming avoids base floors, rugs, and sprinklers.
- Wood harvesting targets grown branches and protects mother-root stumps with layered checks.
- Cooking avoids interrupting a Cooking Pot currently used by the Host.
- The base sweeper keeps clear of the immediate Host area.
- Base defense can interrupt chores when hostile creatures enter the perimeter.
- Production quotas pause output at the configured cap and resume at 80% of the cap.
- Raw food and raw wood safety reserves protect configured minimum stock.

## Party Banter & X5 AI Chatter

The current feature set includes role-based dialogue, overhead speech bubbles, companion reply chains, and player-taught chat rules.

- X5 AI Chatter supports up to **200** local rules.
- Supported variables: `{host}`, `{me}`, `{hp}`, and `{hunger}`.
- No external AI API or hosted chatbot is used.
- Custom taught replies are player-authored and are not automatically translated.

See [Party Banter & X5 AI Chatter](Party-Banter-and-X5-Chatter.md).

## DURABILITY-LOCK

DURABILITY-LOCK protects tracked durability values for equipped gear and tools. It is **not** an auto-repair system and does not restore already-broken items.

## Smart Filtered Quick Stack & Slot Lock

Smart Quick Stack is a one-way deposit from companion backpacks into nearby matching chests. Manual Slot Lock protects selected slots from being deposited.

- Middle-click or Shift + Left-click on a Bag slot toggles Lock.
- Locked slots display `L`.
- Protected items and the X5MultiPet reserved range must remain excluded from deposit behavior.

## Release Checklist

- [ ] Verify `skipSafetyChecks: 0` and `requiredOn: 0` in the Workshop asset being published.
- [ ] Verify the packaged assembly and intended runtime constraints.
- [ ] Verify no access to X5MultiPet slots `[27, 30)`.
- [ ] Test DURABILITY-LOCK after Equip / Unequip / Inventory Move / Quick Stack / Summon swap.
- [ ] Test the mod with X5MultiPet enabled.
- [ ] Test Mine / Food / Fish assists during exploration and combat.
- [ ] Test Base Steward farming, smelting, sawing, cooking, ranch collection, wood harvesting, Quick Stack, quotas, and defense.
- [ ] Test base pin and radius persistence across world sessions.
- [ ] Test all 14 language modes and Auto, including Thai/CJK wrapping.
- [ ] Test in Core Keeper 1.3.1.3.
