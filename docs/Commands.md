# Chat Commands

คำสั่ง `/ai` ใช้ได้จาก **Host เท่านั้น** ขณะ Host อยู่ในโลกที่ตัวเองเป็นผู้เปิด หากเข้าร่วมโลกของผู้อื่น คำสั่งจะไม่ถูกดักและปล่อยเป็นแชตปกติ

## รูปแบบคำสั่งหลัก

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
/ai teach [tank|fighter|mage|ranger|all] <question> = <reply1> | <reply2>
/ai unteach [role] <question>
/ai teachlist [role]
/ai teachclear
```

สมาชิกใช้ Role Name หรือ Selector ID:

| Role | Selector ID |
|---|---|
| Tank | `tank` / `claude` |
| Fighter | `fighter` / `gpt` |
| Mage | `mage` / `gemini` |
| Ranger | `ranger` / `grok` |
| ทุกคน | `all` |

หากไม่ระบุสมาชิก คำสั่งจะใช้ Default Agent: Tank/Claude เมื่ออยู่ในโลก มิฉะนั้นเลือกสมาชิกตัวแรกที่อยู่ในโลก; ถ้าไม่มีใคร Online จะ fallback เป็น Tank/Claude

## คำสั่งที่รองรับ

| คำสั่ง | การทำงาน |
|---|---|
| `/ai` หรือ `/ai status` | แสดงสถานะสมาชิกทั้งหมด |
| `/ai <member> on` | Spawn / เปิดใช้งาน Companion |
| `/ai <member> off` | Dismiss Companion |
| `/ai all on` | เปิดใช้งานสมาชิกทั้งหมด |
| `/ai all off` | ปิดสมาชิกทั้งหมด |
| `/ai <member> fight` | เปิด Combat Assist: ติดตาม Host และต่อสู้ |
| `/ai <member> stop` | หยุดและเข้าสู่ Idle; ใช้ `fight` เพื่อกลับมาติดตาม |
| `/ai recall` | เรียก Companion ที่ Online ทุกตัวกลับหา Host |
| `/ai <member> status` | แสดงสถานะสมาชิกที่ระบุ |
| `/ai <member> mine [on|off]` | เปิด/ปิด หรือสลับ Mining Assist |
| `/ai <member> food [on|off]` | เปิด/ปิด หรือสลับ Food / Forage Assist |
| `/ai <member> fish [on|off]` | เปิด/ปิด หรือสลับ Fishing Assist |
| `/ai <member> stack` | Smart Quick Stack สำหรับ Companion ที่เลือก |
| `/ai all stack` | เรียก Quick Stack operation สำหรับทั้งปาร์ตี้ |
| `/ai <member> perk auto` | จัดสรรแต้ม Talent อัตโนมัติให้ Companion ที่เลือก |
| `/ai <member> perk reset` | Reset แต้ม Talent ของ Companion ที่เลือกโดยไม่เสียเหรียญ |
| `/ai all perk auto` | Auto-Perk ให้สมาชิกที่ Online ทั้งปาร์ตี้ |
| `/ai all perk reset` | Reset แต้ม Talent ของสมาชิกที่ Online ทั้งปาร์ตี้โดยไม่เสียเหรียญ |
| `/ai hud [on|off]` | สลับ/กำหนดการแสดง HUD bar |
| `/ai chat [on|off]` | เปิด/ปิด Party Banter และ X5 AI Chatter |
| `/ai steward` | เปิดหน้า Autonomous Base Steward controls |
| `/ai teach [role] <question> = <reply1> \| <reply2>` | สอนกฎถาม-ตอบ; ไม่ระบุ role จะใช้กับทุกคน |
| `/ai unteach [role] <question>` | ลบกฎตาม trigger; ระบุ role เพื่อจำกัดขอบเขต |
| `/ai teachlist [role]` | แสดงกฎที่สอนไว้ (เลือกกรองตาม role ได้) |
| `/ai teachclear` | ลบกฎที่สอนไว้ทั้งหมด |

### Base Steward Controls

`/ai steward` เปิดหน้าควบคุม Base Steward ใน Cfg โดยการตั้งค่ารายละเอียดอยู่ที่ **Cfg → ⌂ Base**:

- ตั้ง Base Pin และยืนยันตำแหน่ง
- เลือกรัศมีทำงาน 16 / 24 / 32 tiles
- กำหนดงานให้ Companion ที่ต้องการ
- เปิดหน้า Quotas เพื่อตั้ง Production Stock Caps และ Raw Material Safety Reserves

การตั้งค่าตำแหน่งและรัศมีฐานถูกบันทึกแยกตาม World

### Aliases และพฤติกรรมเพิ่มเติม

- `food` เป็น alias ของ `forage`
- `fish` มี alias `fishing`
- `stack` มี alias `quickstack`
- `perk` มี alias `perks`
- `fight` มี aliases `follow`, `combat`, `assist`
- `recall` มี alias `tp`
- คำสั่งที่ระบุ `all` จะส่งไปยังสมาชิกที่ Online สำหรับคำสั่งที่ต้องทำงานกับตัวละคร; `on/off` ใช้จัดการสมาชิกทั้งหมด
- `/ai all stack` และ `/ai all perk` มีเส้นทางประมวลผลแบบ party-level
- `/ai hud` เป็นการตั้งค่าระดับ HUD ของผู้เล่น ไม่ใช่คำสั่งราย Companion
- `/ai chat` และ `/ai banter` เป็นการตั้งค่าระดับปาร์ตี้; ใช้ Host โดยไม่ระบุสมาชิก
- X5 AI Chatter เก็บกฎสูงสุด 200 รายการใน Local PlayerPrefs; ดู [Party Banter & X5 AI Chatter](Party-Banter-and-X5-Chatter.md)

## ตัวอย่าง

```text
/ai tank fish on
/ai all fish on
/ai ranger food on
/ai mage perk auto
/ai all perk auto
/ai all perk reset
/ai fighter stack
/ai all stack
/ai all fight
/ai hud off
/ai chat off
/ai steward
/ai teach all hello | hi = Hey, {host}! | Welcome back!
/ai teach tank help me = I'm on my way, {host}!
/ai teachlist tank
/ai unteach tank help me
/ai teachclear
```

## Planned / ไม่ใช่คำสั่งที่มีใน Dispatcher

- Radial Command Wheel
- Tactical Stances

คำสั่งทดสอบ/วินิจฉัยบางรายการใน Dispatcher ถูกจำกัดด้วย Test Switch และไม่ใช่คำสั่งผู้เล่นทั่วไป จึงไม่รวมไว้ในรายการคำสั่งหลัก
