# Quick Start & HUD

คู่มือ X5 Warbound สำหรับ Core Keeper **1.3.1.3** อ้างอิงฟีเจอร์ที่ระบุในเอกสาร Release ปัจจุบัน

## เริ่มใช้งาน

1. เปิดโลกในฐานะ **Host** — คำสั่งแชต `/ai` รับจาก Host ของโลกเท่านั้น
2. เปิดสมาชิกด้วย `/ai <member> on` หรือใช้ **Spawn All** ในหน้า Cfg
3. ใช้ `/ai <member> fight` หรือ **Fight All** เพื่อเปิด Combat Assist
4. คลิกชื่อสมาชิกบน HUD เพื่อเปิดหน้า Skills / Equipment / Bag
5. ใช้ `/ai <member> stop` หรือ **Stop All** เพื่อหยุด และ `/ai recall` / **Recall All** เพื่อเรียกกลับ
6. เปิด **Cfg → ⌂ Base** หรือใช้ `/ai steward` เพื่อกำหนดพื้นที่และงานดูแลฐาน

| HUD tab | Chat selector | Role |
|---|---|---|
| Tank | `tank` / `claude` | Tank |
| Fighter | `fighter` / `gpt` | Fighter |
| Mage | `mage` / `gemini` | Mage |
| Ranger | `ranger` / `grok` | Ranger |

## Companion HUD

- แถบ HUD มีปุ่ม Tank / Fighter / Mage / Ranger พร้อมแถบ HP ของสมาชิกที่ Online
- คลิกชื่อสมาชิกเพื่อเลือก/ยกเลิกการเลือกและเปิดแผงข้อมูล
- ปุ่ม `Cfg` เปิดศูนย์บัญชาการปาร์ตี้
- ปุ่ม `-` / `+` ซ่อนหรือแสดงแถบ HUD
- Grip ด้านซ้ายลากเพื่อย้ายตำแหน่ง; คลิกขวาที่ Grip เพื่อคืนตำแหน่งเริ่มต้น
- ตำแหน่งและสถานะ HUD ถูกเก็บใน Local `PlayerPrefs`
- เมื่อเปิด Inventory (`TAB`) แถบ HUD ยังแสดงได้ตามกติกา visibility ของ UI
- HUD และ Speech Bubbles ปรับการตัดบรรทัดเพื่อรองรับข้อความหลายภาษา รวมถึงไทยและ CJK

## Party Controls & Modes

หน้า Cfg รวมคำสั่งควบคุมทีมไว้ในที่เดียว:

- Spawn / Dismiss สมาชิกแยกตัวหรือทั้งทีม
- เปิด/หยุด Combat Assist และ Recall สมาชิก
- เปิด/ปิด Mine, Food / Forage และ Fish Assist รายตัวหรือทั้งทีม
- Quick Stack All และ Auto-Perk All
- เปิด/ปิด Party Banter และ X5 AI Chatter
- เลือกภาษา UI และบทสนทนา

## Base Steward

เปิด **Cfg → ⌂ Base** หรือใช้ `/ai steward`.

- ตั้ง Base Pin ด้วยขั้นตอนยืนยัน 2 จังหวะ
- เลือกรัศมี 16 / 24 / 32 tiles
- มอบหมายงานให้ Companion แต่ละคนแยกอิสระ
- เปิด **Quotas** เพื่อกำหนดเพดานผลผลิตและวัตถุดิบสำรอง
- การตั้งค่าฐานถูกบันทึกแยกตาม World

ดู [Autonomous Base Steward](Base-Steward-Mode.md) สำหรับรายละเอียดงานและระบบโควตา

## Skills — Real Talent Trees

ระบบ Skill Talent ใช้ข้อมูล Talent Tree ของเกมจริง:

- มี **12 สายสกิล**; แต่ละสายมี **8 โหนด**
- ได้แต้ม Talent ตามกติกาเกม: **1 แต้มต่อทุก 5 Skill Levels**
- คลิกชื่อสกิลในแท็บ **Skills** เพื่อเปิดผังโหนด
- คลิกโหนดที่ปลดล็อกแล้วเพื่อจัดสรรแต้มทีละขั้น; แต่ละโหนดอัปได้สูงสุด 5 Rank และ Tier ต้องผ่านแต้มที่กำหนด
- **Auto-Perk** จัดแต้มให้อัตโนมัติตามบทบาทของ Companion
- **Reset** คืนแต้มของสกิลนั้นฟรี; ไม่หักเหรียญจาก Host
- **Auto-Perk All (+N)** ใน Cfg กระจายแต้มที่ยังไม่ใช้ให้สมาชิกที่ Online

## Equipment, Bag & Slot Lock

- **Equipment** ใช้ดูและจัดการช่องอุปกรณ์ของ Companion
- **Bag** แสดงไอเทมในกระเป๋า พร้อมจำนวน/ค่า Durability ตามชนิดไอเทม
- คลิกขวาที่ไอเทมใน Bag เพื่อส่งไอเทมกลับ Host ตามคำสั่ง UI
- ปุ่ม **Quick Stack** ฝากไอเทมที่ผ่านตัวกรองลงกล่องใกล้ตัว
- ปุ่ม **Quick Stack All** ใน Cfg ทำงานกับสมาชิกทั้งทีม

### Manual Slot Lock

- **Middle-click** หรือ **Shift + Left-click** ที่ช่องกระเป๋าเพื่อสลับสถานะ Lock
- ช่องที่ล็อกจะแสดงตัวอักษร **L** พร้อมกรอบ/สัญลักษณ์สีทอง
- คลิกซ้ำด้วยวิธีเดิมเพื่อปลดล็อก
- สถานะล็อกบันทึกแยกตาม Companion ใน Local `PlayerPrefs`

## Appearance & Fashion

ระบบปรับแต่ง Companion รองรับ:
- ทรงผม สีตา และสีผิว
- ชุดเริ่มต้นและช่อง Vanity สำหรับแฟชั่น
- คัดลอกลุคจากตัวละคร Host
- พรีวิวตัวละครและหมุนดูได้
- ตั้งชื่อ Companion ได้อย่างอิสระ รวมถึงชื่อหลายภาษา

## Summon Combat

เมื่อ Companion อยู่ใน Combat Assist และมีศัตรูที่เข้าเงื่อนไข:

- ระบบตรวจหาอาวุธประเภท Summoning Weapon ใน Inventory
- เรียกใช้ Tome เพื่อเสก Minion ตามเพดานจริงของตัวละคร
- หาก Tome อยู่ในช่องกระเป๋า ระบบย้ายชั่วคราวไป Hotbar แล้วคืนกลับช่องเดิมหลังจบการร่าย

## Party Banter & X5 AI Chatter

- **Party Banter** ตอบสนองต่อเหตุการณ์ของ Companion และโลก เช่น การเข้าร่วมปาร์ตี้ ความหิว การต่อสู้ บอส การฟื้นคืนชีพ การขุด การตกปลา การเก็บของป่า Quick Stack การขี่พาหนะ และ Hookshot
- **Overhead Speech Bubbles** แสดงบทพูดบนหัว Companion พร้อมสีตามบทบาท
- **Two-companion replies** เพิ่มบทสนทนาโต้ตอบระหว่าง Companion
- **X5 AI Chatter** ให้ Host สอนกฎถาม-ตอบและแชร์ชุดคำสอนผ่าน Clipboard ได้ สูงสุด 200 กฎ

เปิด Teach panel จาก **Cfg → Teach** เพื่อสร้างและจัดการกฎ ดู [Party Banter & X5 AI Chatter](Party-Banter-and-X5-Chatter.md)

## Field Assists & Travel

- **Mine Assist:** ช่วยขุดสายแร่เมื่อ Host เริ่มขุด
- **Forage Assist:** เก็บพืชป่าและเบอร์รีระหว่างสำรวจ
- **Fish Assist:** Companion ตกปลาตามท่าทางของ Host
- **Mount Squad / Hookshot / Vehicle Escort:** ช่วยให้ Companion เดินทางตาม Host ผ่านภูมิประเทศและพาหนะที่รองรับ

ดู [Field Assists](Field-Assists.md), [Fishing Assist](Fishing-Assist.md), และ [Mobility & Vehicle Escort](Mobility-and-Vehicle-Escort.md)

## ข้อควรทราบ

- คำสั่งแชตเป็น **Host-only**
- Cfg, HUD, Talent, Inventory และ Character Customization เป็นระบบของ Warbound
- X5MultiPet slots `[27, 30)` เป็นช่วงสงวน ห้าม Warbound ใช้เป็นพื้นที่ฝาก/สำรองไอเทม
- DURABILITY-LOCK ป้องกัน Durability ลดลง ไม่ใช่การซ่อมไอเทมฟรี
- ดู [Compatibility & Safety](Compatibility-and-Safety.md) สำหรับขอบเขตการทำงานร่วมกับม็อดอื่นและ Release checks

## Planned Features

ยังไม่ใช่ฟีเจอร์ที่ระบุว่า Implemented:

- Radial Command Wheel
- Tactical Stances
