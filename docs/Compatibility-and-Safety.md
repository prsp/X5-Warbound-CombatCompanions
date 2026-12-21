# Compatibility & Safety

แนวทางความปลอดภัยสำหรับ X5 Warbound (CombatCompanions) บน Core Keeper **1.3.1.3**

## Steam Workshop-safe

เกณฑ์สำหรับ Build ที่เผยแพร่ผ่าน Steam Workshop:

| เกณฑ์ | เป้าหมาย/สถานะ |
|---|---|
| `requiredOn` | `0` — ไม่บังคับให้ผู้เล่นทุกคนติดตั้ง |
| `System.Reflection` runtime references | `0` |
| `HarmonyLib.Harmony` runtime references | `0` |
| Harmony patches | ใช้ declarative `[HarmonyPatch]` ที่ Loader ค้นพบ ไม่สร้าง Harmony instance เอง |

ค่า `requiredOn: 0` อยู่ใน Workshop asset ปัจจุบัน และ README ระบุแนวทางไม่มี Reflection/Harmony runtime references การตรวจ Release ต้องยืนยันจาก assembly ที่จะอัปโหลดจริงอีกครั้ง ไม่ใช่อาศัยข้อความในเอกสารเพียงอย่างเดียว

## Integration Guardrails — ห้ามแตะ

ข้อกำหนดเหล่านี้เป็นกฎเหล็กสำหรับการแก้ไข/เพิ่มฟีเจอร์:

1. **ห้ามแก้หรือ Hook เพื่อเปลี่ยนพฤติกรรมของ `AIGrave`** — ระบบ Grave Recovery เป็นขอบเขตแยก
2. **ห้ามแก้ `CharacterWindowUI`**
3. **ห้ามแก้ `playerInventoryUI`**
4. **ห้ามอ่าน/เขียน/ย้าย/สงวนช่อง `[27, 30)` ของ X5MultiPet** — ถือเป็นพื้นที่ที่ม็อด X5MultiPet เป็นเจ้าของ
5. **เคารพ DURABILITY-LOCK** — ห้ามระบบ Equip, Inventory, Quick Stack หรือ Assist ทำให้ lock สูญเสียความถูกต้องหรือทำให้ Durability ลดลง

### DURABILITY-LOCK

ระบบปัจจุบันติดตาม Durability ของอุปกรณ์/อาวุธ/เครื่องมือในช่องที่ป้องกันของ Companion และคืนค่าหากค่าลดลงต่ำกว่าค่าที่ล็อกไว้

- เป็นการป้องกัน Durability ลดลง ไม่ใช่ระบบซ่อมไอเทม
- การเปลี่ยน/สลับ/ย้ายไอเทมต้อง invalidate lock ของช่องนั้นก่อนสร้าง lock ใหม่
- ห้ามยกระดับเป็นการเติม Durability หรือซ่อมอัตโนมัติโดยไม่ได้ออกแบบและทดสอบแยก

## X5MultiPet Compatibility

- HUD ของ Warbound เป็น UI แยก ไม่แก้หน้าต่าง Inventory/Character ของเกม
- ห้ามใช้ช่วงช่อง `[27, 30)` ซึ่งสงวนให้ X5MultiPet
- การเพิ่มระบบ Inventory ต้องตรวจ slot ownership และทดสอบเปิดใช้ร่วมกับ X5MultiPet ทุกครั้ง

## Planned: Smart Filtered Quick Stack

**ยังเป็นสเปกต่อยอด ไม่ใช่ฟีเจอร์ที่ยืนยันว่ามีใน Release ปัจจุบัน**

เป้าหมาย: ฝากของจาก Companion/ผู้เล่นลงกล่องแบบทางเดียว พร้อมตัวกรองป้องกันของสำคัญ

ชั้นการป้องกันที่ต้องมี:

1. ของสำคัญ/Quest/Progression items
2. อุปกรณ์สวมใส่และ Loadout ที่ต้องเก็บไว้
3. เครื่องมือ/อาวุธที่ถูกใช้งานหรือมี Durability lock
4. คบเพลิง (Torches)
5. ลูกธนูและกระสุน (Arrows / Ammunition) รวมถึงระเบิด (Bombs)

ข้อกำหนดเพิ่มเติม:
- **One-way deposit:** ฝากเข้ากล่องเท่านั้น ห้ามดึงของจากกล่องกลับเข้ากระเป๋าโดยอัตโนมัติ
- ต้องตรวจ slot ownership และไม่แตะ X5MultiPet `[27, 30)`
- ต้องรักษา DURABILITY-LOCK เมื่อมีการย้าย/สลับไอเทม
- ต้องรายงานรายการที่ถูกข้ามและเหตุผล เพื่อให้ผู้เล่นตรวจสอบได้

## Release Checklist

- [ ] ตรวจ `requiredOn: 0` ใน Workshop asset ที่ใช้เผยแพร่
- [ ] ตรวจ IL/runtime references: ไม่มี `System.Reflection` และ `HarmonyLib.Harmony`
- [ ] ยืนยันว่าไม่แตะ UI ที่สงวนไว้
- [ ] ยืนยันว่าไม่มีการเข้าถึง X5MultiPet slots `[27, 30)`
- [ ] ทดสอบ Durability lock หลัง Equip / Unequip / Inventory Move
- [ ] ทดสอบเปิดร่วมกับ X5MultiPet
- [ ] ทดสอบใน Core Keeper 1.3.1.3
