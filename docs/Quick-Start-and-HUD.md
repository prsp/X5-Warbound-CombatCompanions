# Quick Start & HUD

คู่มือสำหรับ X5 Warbound บน Core Keeper **1.3.1.3** อ้างอิง Source ปัจจุบันของ branch `main`

> **สถานะเอกสาร:** ปุ่มและคำสั่งที่ระบุว่า Implemented มีอยู่ในโค้ดปัจจุบัน ส่วน `Cfg`, Party Settings Matrix และ Batch Actions ยังไม่พบ implementation ใน `main` จึงระบุเป็น Planned / Not Implemented

## เริ่มใช้งาน

1. เปิดโลกแบบ **Host** — คำสั่งแชต `/ai` รับจาก Host เท่านั้น
2. เปิดใช้งาน Companion ที่ต้องการด้วย `/ai <member> on`
3. ใช้ `/ai <member> fight` เพื่อให้ Companion ติดตามและต่อสู้
4. ใช้ `/ai <member> status` หรือ `/ai status` เพื่อตรวจสถานะ
5. ใช้ `/ai <member> stop` เพื่อพักการติดตาม/ต่อสู้ และ `/ai recall` เพื่อเรียก Companion กลับ

สมาชิกทั้งสี่:

| HUD tab | Chat selector | บทบาท |
|---|---|---|
| Tank | `tank` หรือ `claude` | Companion 1 |
| Fighter | `fighter` หรือ `gpt` | Companion 2 |
| Mage | `mage` หรือ `gemini` | Companion 3 |
| Ranger | `ranger` หรือ `grok` | Companion 4 |

## HUD Bar

แถบด้านบนเป็น IMGUI panel แยกจากหน้าต่าง Inventory ของเกม

| ส่วน | การทำงาน |
|---|---|
| Tank / Fighter / Mage / Ranger | เลือก Companion เพื่อดูข้อมูลของสมาชิก |
| HP strip | แสดงแถบ HP ของ Companion ที่ Online |
| `-` / `+` | ซ่อนหรือแสดง HUD |
| Grip ด้านซ้าย | ลากเพื่อย้ายตำแหน่ง |
| Right-click ที่ Grip | คืนตำแหน่ง HUD เป็นค่าเริ่มต้น |

- HUD ซ่อนเมื่อเปิด Map หรือ Pause Menu
- เมื่อเปิด Inventory ด้วย `TAB` แถบด้านบนยังแสดงได้ แม้ปิด HUD ไว้
- แผงรายละเอียดเปิดใช้งานร่วมกับ Inventory (`TAB`) และแสดงข้อมูล Skills, Equipment และ Bag
- คลิกแท็บ Companion เพื่อเลือก/ยกเลิกการเลือกสมาชิก

## Party · Settings (Cfg)

**ยังไม่มีหน้าต่าง `Party · Settings (Cfg)` ใน Source ปัจจุบัน**

รายการต่อไปนี้เป็นสเปกที่ต้องทำก่อนจึงจะใช้งานได้:

| รายการที่วางแผน | ความหมาย |
|---|---|
| Master Assist Toggles | `All Mine / All Food / All Fish` ควบคุม Assist ของสมาชิกเป็นกลุ่ม |
| Per-Companion Matrix | เปิด/ปิด Assist แยกตาม Companion |
| `Spawn All` | เปิดใช้งานสมาชิกทั้งหมด |
| `Fight All` | สั่งสมาชิกที่ Online เข้าสู่ Combat Assist |
| `Stop All` | สั่งสมาชิกที่ Online หยุดและเข้า Idle |
| `Dismiss All` | ปิดสมาชิกทั้งหมด |
| `Recall All` | เรียกสมาชิกที่ Online กลับหา Host |
| `Reset HUD` | คืนตำแหน่ง/สถานะ HUD ตามค่าเริ่มต้น |

ระหว่างที่ยังไม่มี Cfg ให้ใช้ Chat Commands ตาม [Commands](Commands.md)

## การบันทึกค่า (PlayerPrefs)

ค่าที่ Source ปัจจุบันบันทึกด้วย Unity `PlayerPrefs`:

| ค่า | Key / รูปแบบ |
|---|---|
| สมาชิกที่เปิดใช้งานในแต่ละโลก | `CombatCompanions_Members_<worldId>` — รายชื่อ ID คั่นด้วย comma |
| สถานะ HUD | `CombatCompanions_HudEnabled` |
| มีตำแหน่ง HUD แบบกำหนดเอง | `CombatCompanions_HasPos` |
| ตำแหน่ง X / Y ของ HUD | `CombatCompanions_BarX`, `CombatCompanions_BarY` |

การเปลี่ยนค่าจะเรียก `PlayerPrefs.Save()` เพื่อบันทึกทันที ค่าการเปิดใช้งาน Companion แยกตาม World ID ส่วนตำแหน่งและการแสดง HUD เป็นค่าฝั่งเครื่องผู้เล่น

## เอกสารที่เกี่ยวข้อง

- [Commands](Commands.md)
- [Fishing Assist](Fishing-Assist.md)
- [Compatibility & Safety](Compatibility-and-Safety.md)
