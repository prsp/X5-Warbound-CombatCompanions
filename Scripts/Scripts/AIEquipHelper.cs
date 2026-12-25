// AIEquipHelper — interactive equipment & gear swapping for AI companions.
// Provides item metadata (icon sprite, rarity color, durability bar), safe drag-and-drop
// detection from Core Keeper's UIMouse (read-only reflection, never mutates CharacterWindowUI
// or X5MultiPet), and atomic server-side swaps via UIActionBuffer (Inventory.Create.Swap).
using System;
using System.Collections.Generic;
using Inventory;
using Unity.Entities;
using UnityEngine;

internal static class AIEquipHelper
{
    internal readonly struct SlotDef
    {
        public readonly string Label;
        public readonly bool IsHand;
        public readonly int TargetSlot;
        public readonly ObjectType RequiredType;

        public SlotDef(string label, bool isHand, int targetSlot, ObjectType requiredType)
        {
            Label = label;
            IsHand = isHand;
            TargetSlot = targetSlot;
            RequiredType = requiredType;
        }
    }

    internal struct SlotVisual
    {
        public ObjectID ItemId;
        public int Variation;
        public string Name;
        public Sprite Icon;
        public Color RarityColor;
        public bool HasDurability;
        public float DurabilityRatio; // 0..1
        public int Amount;
        public int MaxDurability;
    }

    internal readonly struct Candidate
    {
        public readonly Entity SourceEntity;
        public readonly int SourceSlot;
        public readonly string SourceTag;   // "AI" or "You"
        public readonly string DisplayName;
        public readonly ObjectID ItemId;
        public readonly int Variation;
        public readonly Sprite Icon;
        public readonly Color RarityColor;

        public Candidate(Entity sourceEntity, int sourceSlot, string sourceTag, string displayName, ObjectID itemId, int variation, Sprite icon, Color rarityColor)
        {
            SourceEntity = sourceEntity;
            SourceSlot = sourceSlot;
            SourceTag = sourceTag;
            DisplayName = displayName;
            ItemId = itemId;
            Variation = variation;
            Icon = icon;
            RarityColor = rarityColor;
        }
    }

    internal readonly struct DragState
    {
        public readonly bool IsHolding;
        public readonly ObjectID ItemId;
        public readonly int Variation;
        public readonly int Amount;
        public readonly int SourceSlot;
        public readonly Entity SourceEntity;
        public readonly Sprite Icon;
        public readonly string Name;

        public DragState(bool isHolding, ObjectID itemId, int variation, int amount, int sourceSlot, Entity sourceEntity, Sprite icon, string name)
        {
            IsHolding = isHolding;
            ItemId = itemId;
            Variation = variation;
            Amount = amount;
            SourceSlot = sourceSlot;
            SourceEntity = sourceEntity;
            Icon = icon;
            Name = name;
        }
    }

    // Direct ObjectInfo.icon access (zero System.Reflection).

    internal static List<SlotDef> GetSlots(World server, Entity companion)
    {
        var list = new List<SlotDef>(10);
        if (server == null || !server.IsCreated || companion == Entity.Null) return list;
        var em = server.EntityManager;
        if (!em.Exists(companion) || !em.HasComponent<EquipmentCD>(companion)) return list;

        EquipmentCD eq = em.GetComponentData<EquipmentCD>(companion);
        if (em.HasBuffer<EquipmentPresetsBuffer>(companion) && em.HasComponent<ActiveEquipmentPresetCD>(companion))
        {
            var presets = em.GetBuffer<EquipmentPresetsBuffer>(companion, true);
            int active = em.GetComponentData<ActiveEquipmentPresetCD>(companion).Value;
            if (active >= 0 && active < presets.Length) eq = presets[active].equipment;
        }

        int handSlot = 0;
        if (em.HasComponent<EquippedObjectCD>(companion))
        {
            int cur = em.GetComponentData<EquippedObjectCD>(companion).equippedSlotIndex;
            if (cur >= 0 && cur < 10) handSlot = cur;
        }

        // Indexed order kept consistent:
        // 0=Hand, 1=Helm, 2=Chest, 3=Legs, 4=Neck, 5=Ring1, 6=Ring2, 7=Offhand, 8=Bag, 9=Lantern
        list.Add(new SlotDef("Hand", true, handSlot, default(ObjectType)));
        list.Add(new SlotDef("Helm", false, eq.helmSlotIndex, ObjectType.Helm));
        list.Add(new SlotDef("Chest", false, eq.breastSlotIndex, ObjectType.BreastArmor));
        list.Add(new SlotDef("Legs", false, eq.pantsSlotIndex, ObjectType.PantsArmor));
        list.Add(new SlotDef("Neck", false, eq.necklaceSlotIndex, ObjectType.Necklace));
        list.Add(new SlotDef("Ring 1", false, eq.ring1SlotIndex, ObjectType.Ring));
        list.Add(new SlotDef("Ring 2", false, eq.ring2SlotIndex, ObjectType.Ring));
        list.Add(new SlotDef("Offhand", false, eq.offHandIndex, ObjectType.Offhand));
        list.Add(new SlotDef("Bag", false, eq.bagIndex, ObjectType.Bag));
        list.Add(new SlotDef("Lantern", false, eq.lanternIndex, ObjectType.Lantern));
        return list;
    }

    internal static List<SlotDef> GetVanitySlots(World server, Entity companion)
    {
        var list = new List<SlotDef>(3);
        if (server == null || !server.IsCreated || companion == Entity.Null) return list;
        var em = server.EntityManager;
        if (!em.Exists(companion) || !em.HasComponent<VanitySlotsCD>(companion)) return list;
        var vs = em.GetComponentData<VanitySlotsCD>(companion);
        list.Add(new SlotDef("Helm", false, vs.helmVanitySlotIndex, ObjectType.Helm));
        list.Add(new SlotDef("Chest", false, vs.breastVanitySlotIndex, ObjectType.BreastArmor));
        list.Add(new SlotDef("Legs", false, vs.pantsVanitySlotIndex, ObjectType.PantsArmor));
        return list;
    }

    internal static string ItemDisplayName(ObjectID id)
    {
        if (id == ObjectID.None) return "None";
        try
        {
            string tr = I2.Loc.LocalizationManager.GetTranslation("Items/" + id, overrideLanguage: "English");
            if (!string.IsNullOrEmpty(tr)) return tr;
        }
        catch { }
        return id.ToString();
    }

    internal static Sprite GetItemIcon(ObjectID id, int variation)
    {
        if (id == ObjectID.None) return null;
        try
        {
            var info = PugDatabase.GetObjectInfo(id, variation);
            if (info != null && info.icon != null) return info.icon;
        }
        catch { }
        return null;
    }

    internal static Color GetRarityColor(ObjectID id, int variation)
    {
        if (id == ObjectID.None) return new Color(.48f, .35f, .20f, .85f);
        try
        {
            var info = PugDatabase.GetObjectInfo(id, variation);
            if (info != null)
            {
                switch (info.rarity)
                {
                    case Rarity.Uncommon: return new Color(.35f, .88f, .38f, 1f);
                    case Rarity.Rare: return new Color(.32f, .64f, 1f, 1f);
                    case Rarity.Epic: return new Color(.78f, .38f, .96f, 1f);
                    case Rarity.Legendary: return new Color(1f, .68f, .20f, 1f);
                    default: return new Color(.72f, .64f, .52f, 1f);
                }
            }
        }
        catch { }
        return new Color(.72f, .64f, .52f, 1f);
    }

    internal static SlotVisual ReadSlotVisual(World server, Entity companion, int slot)
    {
        var v = new SlotVisual { ItemId = ObjectID.None, Name = "None", RarityColor = new Color(.48f, .35f, .20f, .85f) };
        if (server == null || !server.IsCreated || companion == Entity.Null || slot < 0) return v;
        var em = server.EntityManager;
        if (!em.Exists(companion) || !em.HasBuffer<ContainedObjectsBuffer>(companion)) return v;
        var buf = em.GetBuffer<ContainedObjectsBuffer>(companion, true);
        if (slot >= buf.Length) return v;

        var obj = buf[slot].objectData;
        if (obj.objectID == ObjectID.None) return v;

        v.ItemId = obj.objectID;
        v.Variation = obj.variation;
        v.Amount = obj.amount;
        v.Name = ItemDisplayName(obj.objectID);
        v.Icon = GetItemIcon(obj.objectID, obj.variation);
        v.RarityColor = GetRarityColor(obj.objectID, obj.variation);

        // Durability bar for non-stackable equipment/tools
        try
        {
            var info = PugDatabase.GetObjectInfo(obj.objectID, obj.variation);
            if (info != null && !info.isStackable && info.initialAmount > 0)
            {
                int maxDur = info.initialAmount;
                try
                {
                    using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<PugDatabase.DatabaseBankCD>()))
                    {
                        if (q.CalculateEntityCount() == 1)
                        {
                            var bank = q.GetSingleton<PugDatabase.DatabaseBankCD>().databaseBankBlob;
                            Entity prefab = PugDatabase.GetPrimaryPrefabEntity(obj.objectID, bank, obj.variation);
                            if (prefab == Entity.Null) prefab = PugDatabase.GetPrimaryPrefabEntity(obj.objectID, bank, 0);
                            if (prefab != Entity.Null && em.Exists(prefab) && em.HasComponent<DurabilityCD>(prefab))
                            {
                                int cdMax = em.GetComponentData<DurabilityCD>(prefab).maxDurability;
                                if (cdMax > 0) maxDur = cdMax;
                            }
                        }
                    }
                }
                catch { }
                if (maxDur > 0)
                {
                    v.HasDurability = true;
                    v.MaxDurability = maxDur;
                    v.DurabilityRatio = Mathf.Clamp01((float)obj.amount / maxDur);
                }
            }
        }
        catch { }

        return v;
    }

    internal static string SlotItemName(World server, Entity companion, int slot) => ReadSlotVisual(server, companion, slot).Name;

    internal static bool MatchesSlot(SlotDef def, ObjectID id, int variation)
    {
        if (id == ObjectID.None) return false;
        var info = PugDatabase.GetObjectInfo(id, variation);
        if (info == null) return false;
        if (def.IsHand)
        {
            string t = info.objectType.ToString();
            return AIHandCapabilities.IsWeapon(t) || AICombatDecide.DamagingTool(t) || info.objectType == ObjectType.FishingRod;
        }
        return info.objectType == def.RequiredType;
    }

    // Reads the item currently held on Core Keeper's mouse cursor directly from
    // PlayerController.mouseInventoryHandler (slot 0), then resolves its server slot/entity
    // so Inventory.Create.Swap swaps directly between the player's cursor and the AI's slot!
    internal static DragState GetHostDragState(World server)
    {
        try
        {
            if (Manager.main == null || Manager.main.player == null) return default;
            var player = Manager.main.player;
            var mh = player.mouseInventoryHandler;
            if (mh == null || mh.size <= 0) return default;

            var obj = mh.GetObjectData(0);
            if (obj.objectID == ObjectID.None) return default;

            int srcSlot = 0;
            Entity srcEntity = Entity.Null;

            // Find the exact server-side mouse/cursor inventory entity & slot index (zero logging here — called from OnGUI).
            if (server != null && server.IsCreated)
            {
                Entity host = AIBody.HostEntity(server);
                var em = server.EntityManager;
                if (host != Entity.Null && em.Exists(host) && em.HasBuffer<ContainedObjectsBuffer>(host))
                {
                    var buf = em.GetBuffer<ContainedObjectsBuffer>(host, true);
                    int matchSlot = -1;

                    // 1. Primary: CraftingCD.outputSlotIndex (cursor slot per AICraft.CursorItem, e.g. slot 50)
                    if (em.HasComponent<CraftingCD>(host))
                    {
                        int outIdx = em.GetComponentData<CraftingCD>(host).outputSlotIndex;
                        if (outIdx >= 0 && outIdx < buf.Length && buf[outIdx].objectData.objectID == obj.objectID)
                        {
                            matchSlot = outIdx;
                        }
                    }

                    // 2. Check InventoryBuffer entries of size == 1
                    if (matchSlot < 0 && em.HasBuffer<InventoryBuffer>(host))
                    {
                        var invs = em.GetBuffer<InventoryBuffer>(host, true);
                        int looseMouseMatch = -1;
                        for (int i = 0; i < invs.Length; i++)
                        {
                            var iv = invs[i];
                            if (iv.size == 1 && iv.startIndex >= 0 && iv.startIndex < buf.Length)
                            {
                                var od = buf[iv.startIndex].objectData;
                                if (od.objectID == obj.objectID)
                                {
                                    if (od.variation == obj.variation && od.amount == obj.amount)
                                    {
                                        matchSlot = iv.startIndex;
                                        break;
                                    }
                                    if (looseMouseMatch < 0) looseMouseMatch = iv.startIndex;
                                }
                            }
                        }
                        if (matchSlot < 0 && looseMouseMatch >= 0) matchSlot = looseMouseMatch;
                    }

                    // 3. Scan strictly outside main bag [mainEnd..buf.Length-1] (never touches X5MultiPet [27, 30))
                    if (matchSlot < 0)
                    {
                        int mainEnd = SafeHostScanEnd(em, host, buf.Length);
                        var eqSkip = BuildEquippedSkipSet(em, host);
                        int looseOutMatch = -1;
                        for (int i = buf.Length - 1; i >= mainEnd; i--)
                        {
                            if (eqSkip.Contains(i)) continue;
                            var od = buf[i].objectData;
                            if (od.objectID == obj.objectID)
                            {
                                if (od.variation == obj.variation && od.amount == obj.amount)
                                {
                                    matchSlot = i;
                                    break;
                                }
                                if (looseOutMatch < 0) looseOutMatch = i;
                            }
                        }
                        if (matchSlot < 0 && looseOutMatch >= 0) matchSlot = looseOutMatch;
                    }

                    if (matchSlot >= 0)
                    {
                        srcEntity = host;
                        srcSlot = matchSlot;
                    }
                    else
                    {
                        // 4. Fallback: separate 1-slot cursor inventory entity owned by host in ServerWorld
                        int hostNetId = em.HasComponent<Unity.NetCode.GhostOwner>(host) ? em.GetComponentData<Unity.NetCode.GhostOwner>(host).NetworkId : -1;
                        using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<ContainedObjectsBuffer>(), ComponentType.Exclude<PlayerGhost>(), ComponentType.Exclude<EnemyCD>()))
                        using (var ents = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        {
                            for (int i = 0; i < ents.Length; i++)
                            {
                                Entity e = ents[i];
                                if (e == host || !em.Exists(e)) continue;
                                if (AIPlayerSpikeMod.IsAiPlayer(e)) continue;
                                if (hostNetId >= 0 && em.HasComponent<Unity.NetCode.GhostOwner>(e) && em.GetComponentData<Unity.NetCode.GhostOwner>(e).NetworkId != hostNetId) continue;
                                var eb = em.GetBuffer<ContainedObjectsBuffer>(e, true);
                                if (eb.Length == 1 && eb[0].objectData.objectID == obj.objectID)
                                {
                                    srcEntity = e;
                                    srcSlot = 0;
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            return new DragState(
                true,
                obj.objectID,
                obj.variation,
                obj.amount,
                srcSlot,
                srcEntity,
                GetItemIcon(obj.objectID, obj.variation),
                ItemDisplayName(obj.objectID));
        }
        catch { return default; }
    }

    private static HashSet<int> BuildEquippedSkipSet(EntityManager em, Entity host)
    {
        var skip = new HashSet<int>();
        if (em.HasComponent<EquipmentCD>(host))
        {
            EquipmentCD eq = em.GetComponentData<EquipmentCD>(host);
            if (em.HasBuffer<EquipmentPresetsBuffer>(host) && em.HasComponent<ActiveEquipmentPresetCD>(host))
            {
                var presets = em.GetBuffer<EquipmentPresetsBuffer>(host, true);
                int active = em.GetComponentData<ActiveEquipmentPresetCD>(host).Value;
                if (active >= 0 && active < presets.Length) eq = presets[active].equipment;
            }
            if (eq.helmSlotIndex >= 0) skip.Add(eq.helmSlotIndex);
            if (eq.breastSlotIndex >= 0) skip.Add(eq.breastSlotIndex);
            if (eq.pantsSlotIndex >= 0) skip.Add(eq.pantsSlotIndex);
            if (eq.necklaceSlotIndex >= 0) skip.Add(eq.necklaceSlotIndex);
            if (eq.ring1SlotIndex >= 0) skip.Add(eq.ring1SlotIndex);
            if (eq.ring2SlotIndex >= 0) skip.Add(eq.ring2SlotIndex);
            if (eq.offHandIndex >= 0) skip.Add(eq.offHandIndex);
            if (eq.bagIndex >= 0) skip.Add(eq.bagIndex);
            if (eq.lanternIndex >= 0) skip.Add(eq.lanternIndex);
        }
        if (em.HasBuffer<EquipmentPresetsBuffer>(host))
        {
            var presets = em.GetBuffer<EquipmentPresetsBuffer>(host, true);
            for (int p = 0; p < presets.Length; p++)
            {
                var eq = presets[p].equipment;
                if (eq.helmSlotIndex >= 0) skip.Add(eq.helmSlotIndex);
                if (eq.breastSlotIndex >= 0) skip.Add(eq.breastSlotIndex);
                if (eq.pantsSlotIndex >= 0) skip.Add(eq.pantsSlotIndex);
                if (eq.necklaceSlotIndex >= 0) skip.Add(eq.necklaceSlotIndex);
                if (eq.ring1SlotIndex >= 0) skip.Add(eq.ring1SlotIndex);
                if (eq.ring2SlotIndex >= 0) skip.Add(eq.ring2SlotIndex);
                if (eq.offHandIndex >= 0) skip.Add(eq.offHandIndex);
                if (eq.bagIndex >= 0) skip.Add(eq.bagIndex);
                if (eq.lanternIndex >= 0) skip.Add(eq.lanternIndex);
            }
        }
        if (em.HasComponent<VanitySlotsCD>(host))
        {
            var vs = em.GetComponentData<VanitySlotsCD>(host);
            if (vs.helmVanitySlotIndex >= 0) skip.Add(vs.helmVanitySlotIndex);
            if (vs.breastVanitySlotIndex >= 0) skip.Add(vs.breastVanitySlotIndex);
            if (vs.pantsVanitySlotIndex >= 0) skip.Add(vs.pantsVanitySlotIndex);
        }
        return skip;
    }

    private static void LogDragMiss(World server, DragState drag)
    {
        try
        {
            var extras = new List<string>();
            if (server != null && server.IsCreated)
            {
                Entity host = AIBody.HostEntity(server);
                var em = server.EntityManager;
                if (host != Entity.Null && em.Exists(host) && em.HasBuffer<ContainedObjectsBuffer>(host))
                {
                    var buf = em.GetBuffer<ContainedObjectsBuffer>(host, true);
                    int mainEnd = SafeHostScanEnd(em, host, buf.Length);
                    int outIdx = em.HasComponent<CraftingCD>(host) ? em.GetComponentData<CraftingCD>(host).outputSlotIndex : -1;
                    for (int i = mainEnd; i < buf.Length && extras.Count < 16; i++)
                    {
                        var od = buf[i].objectData;
                        if (od.objectID != ObjectID.None) extras.Add($"{i}:{od.objectID}x{od.amount}");
                    }
                    AIPlayerSpikeMod.Log($"EQUIP-DND-MISS: held={drag.ItemId} v={drag.Variation} a={drag.Amount} outIdx={outIdx} mainEnd={mainEnd} bufLen={buf.Length} nonEmpty=[{string.Join(", ", extras)}]");
                    return;
                }
            }
            AIPlayerSpikeMod.Log($"EQUIP-DND-MISS: held={drag.ItemId} v={drag.Variation} a={drag.Amount} (host buffer unavailable)");
        }
        catch { }
    }

    private static int FindHostSlotByItem(World server, Entity host, ObjectID id, int variation)
    {
        var em = server.EntityManager;
        if (!em.Exists(host) || !em.HasBuffer<ContainedObjectsBuffer>(host)) return -1;
        var buf = em.GetBuffer<ContainedObjectsBuffer>(host, true);
        int end = SafeHostScanEnd(em, host, buf.Length);
        for (int i = 0; i < end; i++)
        {
            var o = buf[i].objectData;
            if (o.objectID == id && o.variation == variation) return i;
        }
        return -1;
    }

    // Avoid touching X5MultiPet's reserved tail slots in the host inventory.
    private static int SafeHostScanEnd(EntityManager em, Entity host, int bufLen)
    {
        int end = Math.Min(bufLen, 50);
        try { int mainEnd = AIBody.MainEnd(em, host, bufLen); if (mainEnd > 0) end = Math.Min(bufLen, mainEnd); } catch { }
        return end;
    }

    internal static List<Candidate> ListCandidates(World server, Entity companion, SlotDef def)
    {
        var results = new List<Candidate>();
        if (server == null || !server.IsCreated || companion == Entity.Null) return results;

        ScanEntity(server, companion, "AI", def, results, def.TargetSlot);

        Entity host = AIBody.HostEntity(server);
        if (host != Entity.Null && host != companion)
            ScanEntity(server, host, "You", def, results, -1);

        return results;
    }

    private static void ScanEntity(World server, Entity ent, string tag, SlotDef def, List<Candidate> outList, int excludeSlot)
    {
        var em = server.EntityManager;
        if (!em.Exists(ent) || !em.HasBuffer<ContainedObjectsBuffer>(ent)) return;
        var buf = em.GetBuffer<ContainedObjectsBuffer>(ent, true);
        int end = SafeHostScanEnd(em, ent, buf.Length);
        for (int i = 0; i < end; i++)
        {
            if (i == excludeSlot) continue;
            var obj = buf[i].objectData;
            if (!MatchesSlot(def, obj.objectID, obj.variation)) continue;
            string name = ItemDisplayName(obj.objectID);
            outList.Add(new Candidate(ent, i, tag, name, obj.objectID, obj.variation, GetItemIcon(obj.objectID, obj.variation), GetRarityColor(obj.objectID, obj.variation)));
        }
    }

    internal static bool EquipItem(World server, Entity companion, Candidate c, SlotDef def, out string status)
    {
        if (server == null || !server.IsCreated || companion == Entity.Null || def.TargetSlot < 0)
        {
            status = "Cannot equip right now.";
            return false;
        }
        bool ok = AICraft.QueueInventoryChange(server, companion, Create.Swap(c.SourceEntity, companion, c.SourceSlot, def.TargetSlot));
        if (ok)
        {
            if (c.SourceEntity == companion) AICombatCommander.InvalidateDurabilityLock(companion, c.SourceSlot);
            AICombatCommander.InvalidateDurabilityLock(companion, def.TargetSlot);
        }
        status = ok ? $"Equipped {c.DisplayName} -> {def.Label}" : "Swap queue failed.";
        AIPlayerSpikeMod.Log($"EQUIP-UI: [{status}] src={c.SourceTag}:{c.SourceSlot} ({c.ItemId}) -> dstSlot={def.TargetSlot}");
        return ok;
    }

    internal static bool TryDropHostItem(World server, Entity companion, DragState drag, SlotDef def, out string status)
    {
        status = "";
        if (!drag.IsHolding || drag.ItemId == ObjectID.None || drag.SourceEntity == Entity.Null || drag.SourceSlot < 0)
        {
            if (drag.IsHolding) LogDragMiss(server, drag);
            status = "No draggable item detected.";
            return false;
        }
        if (!MatchesSlot(def, drag.ItemId, drag.Variation))
        {
            status = $"{drag.Name} doesn't fit {def.Label}.";
            return false;
        }
        bool ok = AICraft.QueueInventoryChange(server, companion, Create.Swap(drag.SourceEntity, companion, drag.SourceSlot, def.TargetSlot));
        if (ok) AICombatCommander.InvalidateDurabilityLock(companion, def.TargetSlot);
        status = ok ? $"Swapped {drag.Name} -> {def.Label}" : "Swap queue failed.";
        AIPlayerSpikeMod.Log($"EQUIP-DND: [{status}] host:{drag.SourceSlot} ({drag.ItemId}) -> ai:{def.TargetSlot}");
        return ok;
    }

    internal static bool UnequipSlot(World server, Entity companion, SlotDef def, out string status)
    {
        if (server == null || !server.IsCreated || companion == Entity.Null || def.TargetSlot < 0)
        {
            status = "Cannot unequip right now.";
            return false;
        }
        var em = server.EntityManager;
        if (!em.Exists(companion) || !em.HasBuffer<ContainedObjectsBuffer>(companion))
        {
            status = "Inventory unavailable.";
            return false;
        }

        // Companion's own empty main bag slot (10+) first so armor/accessories don't clog hotbar (0..9).
        // When unequipping a Bag, never place it inside its own bonus slots (>= 40).
        int bagMax = def.RequiredType == ObjectType.Bag ? 40 : -1;
        int freeSlot = FindFreeSlot(em, companion, def.TargetSlot, skipHotbar: true, maxSlot: bagMax);
        Entity destEnt = companion;
        if (freeSlot < 0)
        {
            // Fallback: return to host's empty bag slot (respecting X5MultiPet reserved tail)
            Entity host = AIBody.HostEntity(server);
            if (host != Entity.Null && host != companion && em.HasBuffer<ContainedObjectsBuffer>(host))
            {
                freeSlot = FindFreeSlot(em, host, -1, skipHotbar: false, maxSlot: bagMax);
                destEnt = host;
            }
        }
        if (freeSlot < 0)
        {
            status = "No empty bag slot found.";
            return false;
        }

        bool ok = AICraft.QueueInventoryChange(server, companion, Create.Swap(companion, destEnt, def.TargetSlot, freeSlot));
        if (ok)
        {
            AICombatCommander.InvalidateDurabilityLock(companion, def.TargetSlot);
            if (destEnt == companion) AICombatCommander.InvalidateDurabilityLock(companion, freeSlot);
        }
        status = ok ? $"Unequipped {def.Label}" : "Unequip failed.";
        AIPlayerSpikeMod.Log($"EQUIP-UI: [{status}] slot={def.TargetSlot} -> {(destEnt == companion ? "AI" : "You")}:{freeSlot}");
        return ok;
    }

    internal static int GetBagEnd(World server, Entity ent)
    {
        if (server == null || !server.IsCreated || ent == Entity.Null) return 0;
        var em = server.EntityManager;
        if (!em.Exists(ent) || !em.HasBuffer<ContainedObjectsBuffer>(ent)) return 0;
        var buf = em.GetBuffer<ContainedObjectsBuffer>(ent, true);
        return SafeHostScanEnd(em, ent, buf.Length);
    }

    internal static bool TryDropToBagSlot(World server, Entity companion, DragState drag, int aiSlot, out string status)
    {
        status = "";
        if (!drag.IsHolding || drag.ItemId == ObjectID.None || drag.SourceEntity == Entity.Null || drag.SourceSlot < 0)
        {
            if (drag.IsHolding) LogDragMiss(server, drag);
            status = "No draggable item detected.";
            return false;
        }
        bool ok = AICraft.QueueInventoryChange(server, companion, Create.Swap(drag.SourceEntity, companion, drag.SourceSlot, aiSlot));
        if (ok) AICombatCommander.InvalidateDurabilityLock(companion, aiSlot);
        status = ok ? $"Moved {drag.Name} -> Bag #{aiSlot}" : "Swap queue failed.";
        AIPlayerSpikeMod.Log($"BAG-DND: [{status}] host:{drag.SourceSlot} ({drag.ItemId}) -> ai:{aiSlot}");
        return ok;
    }

    // Two-way native cursor pickup/swap for AI bag left-click (works whether cursor is empty OR holding an item).
    internal static bool TrySwapBagSlotWithHostCursor(World server, AIAgent agent, Entity companion, int aiSlot, out string status)
    {
        status = "";
        if (server == null || !server.IsCreated || companion == Entity.Null || aiSlot < 0)
        {
            status = "Cannot swap item right now.";
            return false;
        }
        var em = server.EntityManager;
        Entity host = AIBody.HostEntity(server);
        if (host == Entity.Null || host == companion || !em.Exists(host) || !em.Exists(companion) || !em.HasBuffer<ContainedObjectsBuffer>(companion))
        {
            status = "Host unavailable.";
            return false;
        }

        int bagEnd = GetBagEnd(server, companion);
        if (aiSlot >= bagEnd)
        {
            status = "Invalid bag slot.";
            return false;
        }
        var eqSkip = BuildEquippedSkipSet(em, companion);
        if (eqSkip.Contains(aiSlot))
        {
            status = "Use Equipment tab for worn gear.";
            return false;
        }

        // Resolve the host's server-side mouse cursor inventory entity & slot (zero Reflection)
        Entity cursorEnt = Entity.Null;
        int cursorSlot = -1;
        if (em.HasBuffer<ContainedObjectsBuffer>(host))
        {
            var hBuf = em.GetBuffer<ContainedObjectsBuffer>(host, true);
            if (em.HasComponent<CraftingCD>(host))
            {
                int outIdx = em.GetComponentData<CraftingCD>(host).outputSlotIndex;
                if (outIdx >= 0 && outIdx < hBuf.Length) { cursorEnt = host; cursorSlot = outIdx; }
            }
            if (cursorEnt == Entity.Null && em.HasBuffer<InventoryBuffer>(host))
            {
                var invs = em.GetBuffer<InventoryBuffer>(host, true);
                for (int i = 0; i < invs.Length; i++)
                {
                    var iv = invs[i];
                    if (iv.size == 1 && iv.startIndex >= 0 && iv.startIndex < hBuf.Length)
                    {
                        cursorEnt = host;
                        cursorSlot = iv.startIndex;
                        break;
                    }
                }
            }
        }
        if (cursorEnt == Entity.Null)
        {
            int hostNetId = em.HasComponent<Unity.NetCode.GhostOwner>(host) ? em.GetComponentData<Unity.NetCode.GhostOwner>(host).NetworkId : -1;
            using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<ContainedObjectsBuffer>(), ComponentType.Exclude<PlayerGhost>(), ComponentType.Exclude<EnemyCD>()))
            using (var ents = q.ToEntityArray(Unity.Collections.Allocator.Temp))
            {
                for (int i = 0; i < ents.Length; i++)
                {
                    Entity e = ents[i];
                    if (e == host || !em.Exists(e) || AIPlayerSpikeMod.IsAiPlayer(e)) continue;
                    if (hostNetId >= 0 && em.HasComponent<Unity.NetCode.GhostOwner>(e) && em.GetComponentData<Unity.NetCode.GhostOwner>(e).NetworkId != hostNetId) continue;
                    if (em.GetBuffer<ContainedObjectsBuffer>(e, true).Length == 1)
                    {
                        cursorEnt = e;
                        cursorSlot = 0;
                        break;
                    }
                }
            }
        }
        if (cursorEnt == Entity.Null || cursorSlot < 0)
        {
            status = "Cursor slot not ready.";
            return false;
        }

        // Skip no-op if both AI slot and cursor slot are empty
        var aiBuf = em.GetBuffer<ContainedObjectsBuffer>(companion, true);
        var curBuf = em.GetBuffer<ContainedObjectsBuffer>(cursorEnt, true);
        if (aiBuf[aiSlot].objectData.objectID == ObjectID.None && curBuf[cursorSlot].objectData.objectID == ObjectID.None)
            return false;

        bool ok = AICraft.QueueInventoryChange(server, companion, Create.Swap(cursorEnt, companion, cursorSlot, aiSlot));
        if (ok) AICombatCommander.InvalidateDurabilityLock(companion, aiSlot);
        status = ok ? $"Swapped Bag #{aiSlot}" : "Swap queue failed.";
        return ok;
    }

    internal static bool ReturnBagSlotToHost(World server, Entity companion, int aiSlot, out string status)
    {
        status = "";
        if (server == null || !server.IsCreated || companion == Entity.Null || aiSlot < 0)
        {
            status = "Cannot move item right now.";
            return false;
        }
        var em = server.EntityManager;
        Entity host = AIBody.HostEntity(server);
        if (host == Entity.Null || host == companion || !em.Exists(host) || !em.HasBuffer<ContainedObjectsBuffer>(host))
        {
            status = "Host bag unavailable.";
            return false;
        }
        int freeSlot = FindFreeSlot(em, host, -1, skipHotbar: false);
        if (freeSlot < 0)
        {
            status = "Your bag is full.";
            return false;
        }
        string name = SlotItemName(server, companion, aiSlot);
        bool ok = AICraft.QueueInventoryChange(server, companion, Create.Swap(companion, host, aiSlot, freeSlot));
        if (ok) AICombatCommander.InvalidateDurabilityLock(companion, aiSlot);
        status = ok ? $"Took {name} -> Your bag" : "Transfer failed.";
        AIPlayerSpikeMod.Log($"BAG-TAKE: [{status}] ai:{aiSlot} -> host:{freeSlot}");
        return ok;
    }

    private static int FindFreeSlot(EntityManager em, Entity ent, int excludeSlot, bool skipHotbar, int maxSlot = -1)
    {
        var buf = em.GetBuffer<ContainedObjectsBuffer>(ent, true);
        int start = skipHotbar ? 10 : 0;
        int end = SafeHostScanEnd(em, ent, buf.Length);
        if (maxSlot > 0 && maxSlot < end) end = maxSlot;
        for (int i = start; i < end; i++)
        {
            if (i == excludeSlot) continue;
            if (buf[i].objectData.objectID == ObjectID.None) return i;
        }
        return -1;
    }
}
