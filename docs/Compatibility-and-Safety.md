# Compatibility & Safety

แนวทางความปลอดภัยของ X5 Warbound (CombatCompanions) สำหรับ Core Keeper **1.3.1.3**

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
- การมี `using HarmonyLib` / `[HarmonyPatch]` ใน Source ไม่ได้แปลว่ามี runtime Reflection หรือสร้าง Harmony instance เอง

รอบ Localization นี้ตรวจสอบการทำงานโดยปิด Skip Safety Checks แล้ว: **0 errors, 0 runtime Reflection และ 0 runtime Harmony instance/API use**. ก่อนเผยแพร่ทุกครั้งควรตรวจ assembly ที่จะอัปโหลดจริงอีกครั้ง อย่าใช้เพียงข้อความใน README เป็นหลักฐานแทนไฟล์ Release

## Worldwide Localization

ระบบ Localization ในตัวรองรับ **14 ภาษา + Auto รวม 15 โหมด** โดยไม่ต้องติดตั้ง language pack หรือ DLC แยกต่างหาก ครอบคลุมการแปล UI และคำศัพท์ภายในเกม:

- English (EN), Thai (TH), Simplified Chinese (ZH-CN), Traditional Chinese (ZH-TW)
- Japanese (JA), Korean (KO), Russian (RU), German (DE)
- French (FR), Italian (IT), Brazilian Portuguese (PT-BR), Spanish (ES)
- Polish (PL), Ukrainian (UK), and Auto

- โหมด Auto ซิงก์ตามภาษาที่เลือกใน Core Keeper แบบ real time และใช้ภาษาของระบบปฏิบัติการเป็น fallback
- ปุ่มเลือกภาษาอยู่ที่แถบหัวหน้า Cfg: Left-Click เพื่อวนเลือกทั้ง 15 โหมด; Right-Click เพื่อรีเซ็ตกลับ Auto
- โหมดภาษาที่เลือกบันทึกใน Local `PlayerPrefs`
- กล่องคำอธิบาย Skill Perk ขยายความสูงประมาณ **2.4 เท่า** รองรับหลายบรรทัดและการตัดบรรทัดที่เหมาะกับภาษาไทย/CJK
- Dynamic bonus-value formatting ช่วยจัดรูปแบบค่าโบนัสปัจจุบันและขั้นถัดไปให้อ่านได้โดยไม่ถูกตัด

Localization เป็น display layer เท่านั้น ไม่เปลี่ยนสตริงเกาหลีที่ใช้เป็นข้อมูลตัดสินใจภายใน AI

## Host-only & Local Persistence

- Chat command dispatcher ทำงานเฉพาะ Host ในโลกที่ Host เป็นผู้เปิด
- `requiredOn: 0` หมายถึงไม่บังคับให้ Client ทุกคนติดตั้งม็อด
- การเปิด/ปิดสมาชิกต่อโลกใช้ Local `PlayerPrefs` key `CombatCompanions_Members_<worldId>`
- Mine / Food / Fish assist preferences และ Manual Slot Lock ถูกเก็บใน Local `PlayerPrefs` แยกตาม Companion ID
- Talent tree data แยกตาม World ID และชื่อ Companion และซิงก์กลับ CharacterData

## Party Banter & X5 AI Chatter

The current source includes two local conversation systems:

- **Party Banter** uses event-driven dialogue pools for spawn greeting, idle/exploration, hunger, combat engage/swarm, boss engage/low HP, near-death, revive, mining, fishing, foraging, Quick Stack, mount, and Hookshot.
- Normal global speech cooldown is **15 seconds**; urgent speech uses **6 seconds**. Event-specific chance/cooldown values are supplied by each event. World-state scans are throttled to **1 Hz per agent**.
- A companion-to-companion reply has a **45%** chance when enabled for that event, with a **2.3–3.2 second** delay and one pending party reply at a time.
- Overhead bubbles use role colors, remain visible for about **3.8 seconds**, and fade during the final **0.5 seconds**.
- **X5 AI Chatter** processes normal Host chat, has a **2-second** response cooldown, queues a reply after **0.65–1.15 seconds**, and holds one pending response at a time.
- Taught Chatter rules are stored locally in PlayerPrefs as JSON (maximum **200** rules). Clipboard sharing serializes the rule data with the X5CHAT1: prefix.
- Chat ON/OFF is shared by Party Banter and X5 AI Chatter. Disabling it clears the pending party-banter reply.

No external AI API or hosted chatbot is used. Custom taught replies are player-authored text and are not automatically translated. The implementation uses local dialogue/rule matching and variable substitution.

See [Party Banter & X5 AI Chatter](Party-Banter-and-X5-Chatter.md) for the full behavior and [Chat Commands](Commands.md) for syntax.

## X5MultiPet Integration Boundary

ช่วงช่อง `[27, 30)` เป็นพื้นที่สงวนของ X5MultiPet:

- ห้ามอ่าน เขียน ย้าย หรือใช้เป็นพื้นที่ฝาก/สำรองไอเทม
- Smart Quick Stack มี guard สำหรับช่วงสงวนนี้บน non-AI entity และไม่ฝากของจาก Host
- Fishing Assist และ Talent helper มี guardrail ไม่ให้แตะช่วงช่องดังกล่าว
- UI และ Inventory ของ Warbound ต้องแยกจาก `CharacterWindowUI` และ `playerInventoryUI`

## DURABILITY-LOCK

DURABILITY-LOCK ป้องกัน Durability ของอุปกรณ์/อาวุธ/เครื่องมือในช่องที่ติดตามไม่ให้ลดต่ำกว่าค่าที่บันทึกไว้:

- เป็นการป้องกันการลด Durability ไม่ใช่ระบบซ่อมไอเทม หรือเติม Durability ให้เต็ม
- เมื่อมีการ Equip / Unequip / Swap / Move ไอเทม ต้อง invalidate lock ของช่องที่เกี่ยวข้องก่อนสร้าง lock ใหม่
- Summon Tome swap และ Quick Stack ต้องเรียก invalidation สำหรับช่องที่เปลี่ยน
- ห้ามระบบ Inventory, Quick Stack หรือ Assist ทำให้ lock ของไอเทมเดิมถูกนำไปใช้กับไอเทมใหม่

## Implemented: Smart Filtered Quick Stack & Slot Lock

Smart Quick Stack เป็นการฝากทางเดียวจากกระเป๋า Companion ไปยังกล่องใกล้เคียง:

- ระยะค้นหากล่อง: **10 tiles**
- เริ่มตรวจจากช่องกระเป๋า Companion ตั้งแต่ slot `10` ขึ้นไป; ไม่ย้าย Hotbar
- ฝากเฉพาะไอเทมที่มีกองชนิด/Variation เดียวกันอยู่ในกล่องเป้าหมายแล้ว
- เติม Stack ที่ยังไม่เต็มก่อน; หาก Stack เดิมเต็ม ใช้ช่องว่างในกล่องที่มีไอเทมชนิดนั้นอยู่
- ข้ามกล่องที่ Host กำลังเปิดอยู่
- Quick Stack All ใช้แผนจำลองความจุกล่องร่วมกันทั้งปาร์ตี้ก่อนย้าย ลดความเสี่ยง Stack overflow และไอเทมตกพื้น

### 8-layer protected keep filter

1. Manual Slot Lock
2. Weapons, tools และ mining tools
3. Equipment, accessories, bags, lanterns, pets และไอเทมที่ไม่ Stackable
4. Potions, elixirs และ healing consumables
5. Cooked food
6. Emergency raw food — เก็บกองอาหารดิบที่ใหญ่ที่สุดไว้อย่างน้อยหนึ่งกอง หากไม่มี Cooked Food
7. Torches และแหล่งกำเนิดแสงแบบวางได้
8. Arrows, ammunition, bombs และ explosives

### Manual Slot Lock

- Middle-click หรือ Shift + Left-click บนช่องใน Bag เพื่อสลับ Lock
- ช่องที่ล็อกแสดงเครื่องหมาย `L`
- Lock ถูกบันทึกแยกตาม Companion ID ใน Local `PlayerPrefs`
- Quick Stack จะข้ามช่องที่ถูกล็อก

## Other Implemented Systems

- **Fishing Assist:** Host-stance detection, fishing spot/stand reservations, bag-full and threat checks; ดู [Fishing Assist](Fishing-Assist.md)
- **Real Skill Talent Trees:** ใช้ 12 vanilla skill trees, manual allocation, free reset และ role-based Auto-Perk
- **Summon Tome Auto-Cast:** ใช้ `ObjectType.SummoningWeapon`, อ่าน Max Minions จริงจาก Condition Effects และคืน Tome ไปช่องเดิมหลัง swap จาก Bag

## Integration Guardrails — ห้ามแตะ

1. ห้ามแก้หรือ Hook เพื่อเปลี่ยนพฤติกรรมของ `AIGrave`
2. ห้ามแก้ `CharacterWindowUI`
3. ห้ามแก้ `playerInventoryUI`
4. ห้ามอ่าน/เขียน/ย้าย/สงวน X5MultiPet slots `[27, 30)`
5. ต้องรักษา DURABILITY-LOCK เมื่อมีการ Equip, Swap, Move หรือฝากไอเทม
6. Localization ต้องจำกัดอยู่ที่ display layer; ห้ามเปลี่ยนสตริงเกาหลีหลังบ้านที่ใช้กับ AI logic

## Planned Features

ยังไม่ใช่ฟีเจอร์ใน Source ปัจจุบัน:

- Radial Command Wheel
- Tactical Stances

## Release Checklist

- [ ] ตรวจ `skipSafetyChecks: 0` และ `requiredOn: 0` ใน Workshop asset ที่จะเผยแพร่
- [ ] ตรวจ IL/runtime references: 0 runtime Reflection และ 0 runtime Harmony instance/API use
- [ ] ยืนยันว่าใช้ declarative `[HarmonyPatch]` เท่านั้น
- [ ] ยืนยันว่าไม่มีการเข้าถึง X5MultiPet slots `[27, 30)`
- [ ] ทดสอบ DURABILITY-LOCK หลัง Equip / Unequip / Inventory Move / Quick Stack / Summon swap
- [ ] ทดสอบเปิดร่วมกับ X5MultiPet
- [ ] ทดสอบ Fish / Food / Mine พร้อมกันและระหว่าง Combat
- [ ] ทดสอบ Talent save หลัง Dismiss / Spawn และเข้าโลกใหม่
- [ ] ทดสอบภาษา Auto และภาษา override ทั้ง 14 ภาษา รวมถึงการวนโหมดจาก Cfg
- [ ] ทดสอบข้อความ Perk หลายบรรทัด โดยเฉพาะภาษาไทยและ CJK
- [ ] ทดสอบใน Core Keeper 1.3.1.3
