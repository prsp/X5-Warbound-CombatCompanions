# Quick Start & HUD

คู่มือ X5 Warbound สำหรับ Core Keeper **1.3.1.3** อ้างอิง Source ล่าสุดบน `main`

## เริ่มใช้งาน

1. เปิดโลกในฐานะ **Host** — คำสั่งแชต `/ai` รับจาก Host ของโลกเท่านั้น
2. เปิดสมาชิกด้วย `/ai <member> on` หรือใช้ **Spawn All** ในหน้า Cfg
3. ใช้ `/ai <member> fight` หรือ **Fight All** เพื่อเปิด Combat Assist
4. คลิกชื่อสมาชิกบน HUD เพื่อเปิดหน้า Skills / Equipment / Bag
5. ใช้ `/ai <member> stop` หรือ **Stop All** เพื่อหยุด และ `/ai recall` / **Recall All** เพื่อเรียกกลับ

| HUD tab | Chat selector | Role |
|---|---|---|
| Tank | `tank` / `claude` | Tank |
| Fighter | `fighter` / `gpt` | Fighter |
| Mage | `mage` / `gemini` | Mage |
| Ranger | `ranger` / `grok` | Ranger |

## Companion HUD

- แถบด้านบนมีปุ่มของ Tank / Fighter / Mage / Ranger พร้อมแถบ HP ของสมาชิกที่ Online
- คลิกชื่อสมาชิกเพื่อเลือก/ยกเลิกการเลือกและเปิดแผงข้อมูล
- ปุ่ม `Cfg` เปิดศูนย์บัญชาการปาร์ตี้
- ปุ่ม `-` / `+` ซ่อนหรือแสดงแถบ HUD
- Grip ด้านซ้ายลากเพื่อย้ายตำแหน่ง; คลิกขวาที่ Grip เพื่อคืนตำแหน่งเริ่มต้น
- ตำแหน่งและสถานะ HUD ถูกเก็บใน Local `PlayerPrefs`
- เมื่อเปิด Inventory (`TAB`) แถบ HUD ยังแสดงได้ตามกติกา visibility ของ UI

## Skills — Real Talent Trees

ระบบ Skill Talent ใช้ข้อมูล Talent Tree ของเกมจริงบน ServerWorld:

- มี **12 สายสกิล**; แต่ละสายมี **8 โหนด**
- ได้แต้ม Talent ตามกติกาเกม: **1 แต้มต่อทุก 5 Skill Levels**
- คลิกชื่อสกิลในแท็บ **Skills** เพื่อเปิดผังโหนดของสกิลนั้น
- คลิกโหนดที่ปลดล็อกแล้วเพื่อจัดสรรแต้มทีละขั้น; แต่ละโหนดอัปได้สูงสุด 5 Rank และ Tier ต้องผ่านแต้มที่กำหนด
- **Auto-Perk** จัดแต้มให้อัตโนมัติตามบทบาทของ Companion
- **Reset** คืนแต้มของสกิลนั้นฟรี; ไม่หักเหรียญจาก Host
- **Auto-Perk All (+N)** ใน Cfg กระจายแต้มที่ยังไม่ใช้ให้สมาชิกที่ Online
- ข้อมูล Talent แยกตาม World ID และชื่อ Companion และซิงก์กลับ CharacterData / Local `PlayerPrefs`

## Party · Settings (Cfg)

หน้า Cfg รวมคำสั่งควบคุมทีมไว้ในที่เดียว

### Master Assist Toggles

| ปุ่ม | การทำงาน |
|---|---|
| `All Mine` | เปิด/ปิด Mining Assist ให้สมาชิกทั้งสี่ |
| `All Food` | เปิด/ปิด Food / Forage Assist ให้สมาชิกทั้งสี่ |
| `All Fish` | เปิด/ปิด Fishing Assist ให้สมาชิกทั้งสี่ |

### Per-Companion Matrix

แต่ละแถวควบคุมสมาชิกหนึ่งตัว:

| Control | การทำงาน |
|---|---|
| `Join / Off` | Spawn หรือ Dismiss สมาชิก |
| `Fight / Stop` | เปิดหรือหยุด Combat Assist |
| `Mine` | สลับ Mining Assist รายตัว |
| `Food` | สลับ Forage Assist รายตัว |
| `Fish` | สลับ Fishing Assist รายตัว |

### Party Batch Actions

| ปุ่ม | การทำงาน |
|---|---|
| `Spawn All` | Spawn สมาชิกที่ยังไม่ Active |
| `Fight All` | ให้สมาชิกที่ Online เข้าสู่ Combat Assist |
| `Stop All` | หยุด Combat Assist ของสมาชิกที่ Online |
| `Dismiss All` | Dismiss สมาชิกที่ Active |
| `Recall All` | เรียกสมาชิกที่ Online กลับหา Host |
| `Reset HUD` | คืนตำแหน่ง HUD เป็นค่าเริ่มต้น |

ปุ่มเพิ่มเติม:
- **Quick Stack All** เรียก Smart Quick Stack ให้สมาชิกทั้งปาร์ตี้
- **Auto-Perk All (+N)** จัดสรรแต้ม Talent ที่ยังเหลือให้สมาชิกที่ Online

สถานะ Mine / Food / Fish และการล็อกช่องกระเป๋าถูกเก็บใน Local `PlayerPrefs` ตาม ID ของ Companion

## Party Banter & X5 AI Chatter

Warbound includes two local conversation features:

- **Party Banter** reacts to companion/world events such as joining, hunger, nearby enemies, boss phases, low Host HP, revive, mining, fishing, foraging, Quick Stack, mounting, and Hookshot.
- **Overhead speech bubbles** accompany banter chat lines. Bubbles are color-coded by role, auto-sized, stacked to reduce overlap, and fade after a short display.
- **Two-companion replies** can follow a banter line after a short randomized delay.
- **X5 AI Chatter** lets companions respond to normal Host chat using built-in Q&A or custom rules taught by the player.

### Open the Teach panel

1. Open **Cfg**.
2. Select **Teach** to open the X5 AI Chatter editor.
3. Choose **All** or a specific companion role.
4. Enter a trigger/question and one or more replies.
5. Separate trigger synonyms or alternative replies with |.
6. Use the variable chips to insert {host}, {me}, {hp}, or {hunger}.
7. Press **Save**; use **▶ Test** to preview a reply. Click a saved row to edit it, or use **Copy / Paste** to share a chatter pack.

Custom rules are saved locally (maximum 200). The system substitutes variables but does not automatically translate player-authored replies.

### Chat control

- Use **Chat: ON/OFF** in Cfg to enable or disable both Party Banter and X5 AI Chatter.
- Or use /ai chat on /ai chat off.
- Normal Host chat can trigger a response when a built-in or taught rule matches. Address a companion by display name or @tank, @fighter, @mage, or @ranger to direct the response when the selected rule scope allows it.

See [Party Banter & X5 AI Chatter](Party-Banter-and-X5-Chatter.md) for event coverage, matching rules, cooldowns, storage, and command details.

## Equipment & Bag

- **Equipment** ใช้ดูและจัดการช่องอุปกรณ์ของ Companion
- **Bag** แสดงไอเทมในกระเป๋า พร้อมจำนวน/ค่า Durability ตามชนิดไอเทม
- คลิกขวาที่ไอเทมใน Bag เพื่อส่งไอเทมกลับ Host ตามคำสั่ง UI
- ปุ่ม **Quick Stack** ในหน้า Bag ฝากไอเทมที่ผ่านตัวกรองลงกล่องใกล้ตัว
- ปุ่ม **Quick Stack All** ใน Cfg ทำงานกับสมาชิกทั้งทีม

### Manual Slot Lock

ล็อกช่องเพื่อป้องกันไม่ให้ Quick Stack ย้ายไอเทมในช่องนั้น:

- **Middle-click** หรือ **Shift + Left-click** ที่ช่องกระเป๋าเพื่อสลับสถานะ Lock
- ช่องที่ล็อกจะแสดงตัวอักษร **L** พร้อมกรอบ/สัญลักษณ์สีทอง
- คลิกซ้ำด้วยวิธีเดิมเพื่อปลดล็อก
- สถานะล็อกบันทึกแยกตาม Companion ใน Local `PlayerPrefs`

## Summon Combat

เมื่อ Companion อยู่ใน Combat Assist และมีศัตรูที่เข้าเงื่อนไข:

- ระบบตรวจหาอาวุธประเภท `SummoningWeapon` ใน Inventory
- เรียกใช้ Tome เพื่อเสก Minion จนถึงเพดานจริงของตัวละคร ซึ่งอ่านจาก Condition Effects ของ Companion
- หาก Tome อยู่ในช่องกระเป๋า ระบบย้ายชั่วคราวไป Hotbar แล้วคืนกลับช่องเดิมหลังจบการร่าย
- การสลับช่องจะ invalidate DURABILITY-LOCK ของช่องที่ได้รับผลกระทบก่อน

## ข้อควรทราบ

- คำสั่งแชตเป็น **Host-only**
- Cfg, HUD, Talent และ Inventory UI เป็นระบบของ Warbound แยกจากหน้าต่างหลักของเกม
- ห้ามแก้/แตะ `AIGrave`, `CharacterWindowUI`, `playerInventoryUI` หรือ X5MultiPet slots `[27, 30)`
- DURABILITY-LOCK ป้องกัน Durability ลดลง ไม่ใช่การซ่อมไอเทมฟรี

## Planned Features

ยังไม่ใช่ฟีเจอร์ใน Source ปัจจุบัน:

- Radial Command Wheel
- Tactical Stances
