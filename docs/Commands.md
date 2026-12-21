# Chat Commands

คำสั่งใช้ได้จาก **Host เท่านั้น** ขณะ Host อยู่ในโลกที่ตัวเองเป็นผู้เปิด หากเข้าร่วมโลกของผู้อื่น คำสั่งจะไม่ถูกดักและส่งต่อเป็นแชตปกติ

## รูปแบบคำสั่ง

```text
/ai [tank|fighter|mage|ranger|all] on|off|fight|stop|recall|status
/ai [tank|fighter|mage|ranger] mine [on|off]
/ai [tank|fighter|mage|ranger] forage|food [on|off]
/ai hud [on|off]
```

ชื่อสมาชิกใช้ได้ทั้ง Role Name และ ID:

| Role | Selector ID |
|---|---|
| Tank | `tank` / `claude` |
| Fighter | `fighter` / `gpt` |
| Mage | `mage` / `gemini` |
| Ranger | `ranger` / `grok` |
| ทุกคน | `all` |

## คำสั่งที่รองรับ

| คำสั่ง | การทำงาน |
|---|---|
| `/ai` | แสดงสถานะสมาชิกทั้งหมด |
| `/ai <member> on` | เปิดใช้งาน Companion |
| `/ai <member> off` | ปิด Companion |
| `/ai all on` | เปิดใช้งานสมาชิกทั้งหมด |
| `/ai all off` | ปิดสมาชิกทั้งหมด |
| `/ai <member> fight` | เปิด Combat Assist: ติดตาม Host และต่อสู้กับศัตรู |
| `/ai <member> stop` | หยุดและเข้าสู่ Idle; ใช้ `fight` เพื่อกลับมาติดตาม |
| `/ai recall` | เรียก Companion ที่ Online กลับหา Host |
| `/ai <member> status` | แสดงสถานะสมาชิกที่ระบุ |
| `/ai status` | แสดงสถานะสมาชิกทั้งหมด |
| `/ai <member> mine` | สลับ Mining Assist |
| `/ai <member> mine on` / `off` | เปิด/ปิด Mining Assist |
| `/ai <member> forage` | สลับ Forage Assist |
| `/ai <member> forage on` / `off` | เปิด/ปิด Forage Assist |
| `/ai <member> food` | Alias ของ `forage` |
| `/ai hud` | สลับการแสดง HUD |
| `/ai hud on` / `off` | เปิด/ปิด HUD |

หากไม่ระบุสมาชิก คำสั่งที่ต้องใช้สมาชิกจะเลือก Default Agent (Tank/Claude เป็นตัวเลือกแรก และจะใช้สมาชิกที่อยู่ในโลกตามกฎของ Source)

## คำสั่งที่ยังไม่รองรับ

| คำสั่ง/ฟังก์ชัน | สถานะ |
|---|---|
| `/ai fish` | ยังไม่มี Fishing Assist |
| `/ai fishing` | ยังไม่มี Fishing Assist |
| `/ai all mine` / `food` / `fish` | ยังไม่มี Master Assist command |
| `/ai dismiss all` | ไม่มีคำสั่งนี้ใน Dispatcher ปัจจุบัน |
| `/ai reset hud` | ยังไม่มีคำสั่งนี้ |

คำสั่งทดสอบ/วินิจฉัยบางรายการถูกจำกัดด้วย test switch และไม่ถือเป็นคำสั่งผู้เล่นทั่วไป จึงไม่รวมไว้ในตารางคำสั่งหลัก
