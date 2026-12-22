// AISmartQuickStack — One-way, filtered Quick Stack from AI companion backpacks (slot >= 10) into nearby matching chests.
//
// Strict guardrails:
//   * Never touches the Host's inventory entity, never touches X5MultiPet reserve slots [27, 30) on non-AI entities.
//   * One-way deposit only (AI backpack -> Chest). Skips any chest the host currently has open.
//   * 8-layer keep filter (Manual Slot Lock, weapons/tools, gear/unstackable, potions/heals, cooked food,
//     emergency food fallback (at least 1 stack kept if no cooked food), torches/light sources, ammo/explosives).
//   * Simulated chest capacity planner prevents 9999-stack overflow and ground drops, even across Quick Stack All.
//   * Calls AICombatCommander.InvalidateDurabilityLock on every AI slot that moves.
//   * Pure ECS + public Inventory.Create API (0 reflection, 0 Harmony).
using System;
using System.Collections.Generic;
using Inventory;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

internal static class AISmartQuickStack
{
    public const float ChestRadius = 10f;
    private const int DefaultMaxStack = 9999;
    private const int HostSafeReserveStart = 27;
    private const int HostSafeReserveEnd = 30;
    private const string LockPrefPrefix = "CombatCompanions_LockedSlots_";

    private static readonly Dictionary<string, HashSet<int>> _lockedCache = new Dictionary<string, HashSet<int>>();

    // ---- Manual Slot Lock persistence (per companion Id) ----
    private static HashSet<int> GetLockSet(string memberId)
    {
        string key = string.IsNullOrEmpty(memberId) ? "claude" : memberId;
        if (_lockedCache.TryGetValue(key, out var set)) return set;
        set = new HashSet<int>();
        try
        {
            string raw = PlayerPrefs.GetString(LockPrefPrefix + key, "");
            if (!string.IsNullOrEmpty(raw))
            {
                string[] parts = raw.Split(',');
                for (int i = 0; i < parts.Length; i++)
                    if (int.TryParse(parts[i], out int idx) && idx >= 0) set.Add(idx);
            }
        }
        catch { }
        _lockedCache[key] = set;
        return set;
    }

    private static void SaveLockSet(string memberId, HashSet<int> set)
    {
        try
        {
            string key = string.IsNullOrEmpty(memberId) ? "claude" : memberId;
            if (set.Count == 0)
            {
                PlayerPrefs.DeleteKey(LockPrefPrefix + key);
            }
            else
            {
                var list = new List<int>(set);
                list.Sort();
                PlayerPrefs.SetString(LockPrefPrefix + key, string.Join(",", list));
            }
            PlayerPrefs.Save();
        }
        catch { }
    }

    internal static bool IsSlotLocked(string memberId, int slot) => GetLockSet(memberId).Contains(slot);

    internal static bool ToggleSlotLock(string memberId, int slot)
    {
        var set = GetLockSet(memberId);
        bool nowLocked;
        if (set.Contains(slot)) { set.Remove(slot); nowLocked = false; }
        else { set.Add(slot); nowLocked = true; }
        SaveLockSet(memberId, set);
        return nowLocked;
    }

    // ---- Simulated chest state for zero-drop capacity planning ----
    private sealed class SimSlot
    {
        public ObjectID Id;
        public int Variation;
        public int Amount;
        public int MaxStack;
    }

    private sealed class SimChest
    {
        public Entity Entity;
        public float Dist;
        public int Start;
        public int End;
        public SimSlot[] Slots;

        public bool ContainsKey(ObjectID id, int variation)
        {
            for (int i = 0; i < Slots.Length; i++)
                if (Slots[i].Id == id && Slots[i].Variation == variation) return true;
            return false;
        }
    }

    private static Entity GetHostOpenChestEntity()
    {
        try
        {
            if (Manager.main != null && Manager.main.player != null && Manager.main.player.activeInventoryHandler != null)
                return Manager.main.player.activeInventoryHandler.inventoryEntity;
        }
        catch { }
        return Entity.Null;
    }

    private static List<SimChest> CollectNearbyChests(World server, float3 center, Entity host, Entity openChest)
    {
        var list = new List<SimChest>();
        var em = server.EntityManager;
        float r2 = ChestRadius * ChestRadius;

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<InventoryAutoTransferEnabledCD>(),
            ComponentType.ReadOnly<ContainedObjectsBuffer>(),
            ComponentType.ReadOnly<InventoryBuffer>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<PlayerGhost>(),
            ComponentType.Exclude<EnemyCD>(),
            ComponentType.Exclude<CanCraftObjectsBuffer>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (e == Entity.Null || e == host || e == openChest || !em.Exists(e)) continue;
                if (em.HasComponent<Disabled>(e)) continue;
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;

                float3 pos = em.GetComponentData<LocalTransform>(e).Position;
                float d2 = math.distancesq(center.xz, pos.xz);
                if (d2 > r2) continue;

                var invs = em.GetBuffer<InventoryBuffer>(e, true);
                if (invs.Length == 0 || invs[0].cantAddObjectsToInventory) continue;
                int start = math.max(0, invs[0].startIndex);
                int size = invs[0].size;
                var buf = em.GetBuffer<ContainedObjectsBuffer>(e, true);
                int end = math.min(start + size, buf.Length);
                if (end <= start) continue;

                var sim = new SimChest
                {
                    Entity = e,
                    Dist = math.sqrt(d2),
                    Start = start,
                    End = end,
                    Slots = new SimSlot[end - start]
                };
                for (int s = start; s < end; s++)
                {
                    var od = buf[s].objectData;
                    int max = DefaultMaxStack;
                    if (od.objectID != ObjectID.None)
                    {
                        var info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
                        if (info != null && !info.isStackable) max = 1;
                    }
                    sim.Slots[s - start] = new SimSlot
                    {
                        Id = od.objectID,
                        Variation = od.variation,
                        Amount = od.amount,
                        MaxStack = max
                    };
                }
                list.Add(sim);
            }
        }
        list.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        return list;
    }

    // ---- 8-Layer Protected Keep Filter ----
    private static bool ContainsAnyIgnoreCase(string s, params string[] words)
    {
        if (string.IsNullOrEmpty(s)) return false;
        for (int i = 0; i < words.Length; i++)
            if (s.IndexOf(words[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    private static bool IsTorchOrLight(string idName, string typeName) =>
        ContainsAnyIgnoreCase(idName, "Torch", "Campfire", "Lantern", "Brazier", "Lamp")
        || ContainsAnyIgnoreCase(typeName, "Lantern");

    private static bool IsAmmoOrExplosive(string idName, string typeName) =>
        ContainsAnyIgnoreCase(idName, "Arrow", "Ammo", "Bolt", "Bomb", "Explosive", "Dynamite", "Grenade")
        || ContainsAnyIgnoreCase(typeName, "Explosive", "Bomb", "Ammo");

    private static bool IsPotionOrHeal(string idName, string typeName, HashSet<(ObjectID, int)> healingSet, ObjectID id, int variation) =>
        healingSet.Contains((id, variation))
        || ContainsAnyIgnoreCase(idName, "Potion", "Elixir", "Healing", "Antidote", "Bandage")
        || ContainsAnyIgnoreCase(typeName, "Potion");

    private static bool IsCookedFood(string idName, ObjectType ot) =>
        ot == ObjectType.Eatable && (idName.StartsWith("Cooked", StringComparison.OrdinalIgnoreCase)
            || ContainsAnyIgnoreCase(idName, "Dish", "Soup", "Stew", "Pudding", "Smoothie", "Roast", "Cheese", "Wrap", "Salad", "Cake", "Pie", "Bento", "Bread", "Sushi"));

    private static bool IsProtectedItem(string memberId, int slot, ObjectDataCD od, HashSet<(ObjectID, int)> healingSet, int emergencyFoodSlot, out ObjectInfo info)
    {
        info = null;
        // Layer 1: Manual Slot Lock
        if (IsSlotLocked(memberId, slot)) return true;
        if (od.objectID == ObjectID.None) return true;

        info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
        if (info == null) return true;

        string idName = od.objectID.ToString();
        string typeName = info.objectType.ToString();

        // Layer 2: Weapons & tools (all Holdable tools + weapons + mining tools)
        if (AIHandCapabilities.IsWeapon(typeName) || AIHandCapabilities.IsMiningTool(typeName) || AIHandCapabilities.Holdable(typeName, idName))
            return true;

        // Layer 3: Gear, accessories, bags, lanterns, pets & any non-stackable item
        if (AIHandCapabilities.IsGearKind(typeName) || !info.isStackable)
            return true;

        // Layer 4: Potions / elixirs / healing consumables
        if (IsPotionOrHeal(idName, typeName, healingSet, od.objectID, od.variation))
            return true;

        // Layer 5: Cooked food
        if (IsCookedFood(idName, info.objectType))
            return true;

        // Layer 6: Emergency raw edible food fallback (keep 1 biggest stack if no cooked food on companion)
        if (slot == emergencyFoodSlot)
            return true;

        // Layer 7: Torches & placeable lights
        if (IsTorchOrLight(idName, typeName))
            return true;

        // Layer 8: Ammo / arrows / bombs / explosives
        if (IsAmmoOrExplosive(idName, typeName))
            return true;

        return false;
    }

    private struct DepositResult
    {
        public int SlotsMoved;
        public int ItemsMoved;
        public int KeptProtected;
        public HashSet<Entity> TouchedChests;
    }

    private static DepositResult RunForCompanion(World server, AIAgent agent, Entity companion, Entity host, List<SimChest> chests)
    {
        var res = new DepositResult { TouchedChests = new HashSet<Entity>() };
        if (agent == null || companion == Entity.Null || companion == host) return res;
        var em = server.EntityManager;
        if (!em.Exists(companion) || !em.HasBuffer<ContainedObjectsBuffer>(companion)) return res;

        var buf = em.GetBuffer<ContainedObjectsBuffer>(companion, true);
        int mainEnd = math.min(AIBody.MainEnd(em, companion, buf.Length), buf.Length);
        if (mainEnd <= 10) return res;

        var healingSet = new HashSet<(ObjectID, int)>();
        try
        {
            foreach (var h in AIItems.HealingInInventory(server, companion))
                healingSet.Add((h.id, h.variation));
        }
        catch { }

        // Check if companion already carries any cooked food (anywhere in 0..mainEnd-1).
        bool hasCookedFood = false;
        int emergencyFoodSlot = -1;
        int emergencyFoodAmount = -1;
        for (int s = 0; s < mainEnd; s++)
        {
            var od = buf[s].objectData;
            if (od.objectID == ObjectID.None) continue;
            var info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
            if (info == null || info.objectType != ObjectType.Eatable) continue;
            string idName = od.objectID.ToString();
            if (IsCookedFood(idName, info.objectType)) { hasCookedFood = true; break; }
            if (!AICombatArms.Hurts(server, od.objectID, od.variation) && od.amount > emergencyFoodAmount)
            {
                emergencyFoodAmount = od.amount;
                emergencyFoodSlot = s;
            }
        }
        if (hasCookedFood) emergencyFoodSlot = -1;

        float3 pos = em.HasComponent<LocalTransform>(companion) ? em.GetComponentData<LocalTransform>(companion).Position : float3.zero;
        bool isHostEntity = companion == host;

        for (int slot = 10; slot < mainEnd; slot++)
        {
            // Hard guard for [27, 30) reserve on any non-AI entity (host safety belt).
            if (isHostEntity && slot >= HostSafeReserveStart && slot < HostSafeReserveEnd) continue;

            var od = buf[slot].objectData;
            if (od.objectID == ObjectID.None || od.amount <= 0) continue;

            if (IsProtectedItem(agent.Id, slot, od, healingSet, emergencyFoodSlot, out _))
            {
                res.KeptProtected++;
                continue;
            }

            int remaining = od.amount;
            bool slotTouched = false;
            int movedFromSlot = 0;

            for (int ci = 0; ci < chests.Count && remaining > 0; ci++)
            {
                var chest = chests[ci];
                if (!chest.ContainsKey(od.objectID, od.variation)) continue;

                // Pass A: top up existing partial stacks of the exact same (objectID, variation).
                for (int si = 0; si < chest.Slots.Length && remaining > 0; si++)
                {
                    var cs = chest.Slots[si];
                    if (cs.Id != od.objectID || cs.Variation != od.variation) continue;
                    int room = cs.MaxStack - cs.Amount;
                    if (room <= 0) continue;
                    int take = math.min(remaining, room);
                    int targetSlot = chest.Start + si;
                    if (AICraft.QueueInventoryChange(server, companion, Create.MoveOrDropAmount(companion, slot, chest.Entity, targetSlot, chest.End, take, pos)))
                    {
                        cs.Amount += take;
                        remaining -= take;
                        movedFromSlot += take;
                        slotTouched = true;
                        res.TouchedChests.Add(chest.Entity);
                    }
                }

                // Pass B: if matching stack(s) in this chest are full (e.g. 9999), use empty slots inside this chest.
                for (int si = 0; si < chest.Slots.Length && remaining > 0; si++)
                {
                    var cs = chest.Slots[si];
                    if (cs.Id != ObjectID.None) continue;
                    int take = math.min(remaining, DefaultMaxStack);
                    int targetSlot = chest.Start + si;
                    if (AICraft.QueueInventoryChange(server, companion, Create.MoveOrDropAmount(companion, slot, chest.Entity, targetSlot, chest.End, take, pos)))
                    {
                        cs.Id = od.objectID;
                        cs.Variation = od.variation;
                        cs.Amount = take;
                        cs.MaxStack = DefaultMaxStack;
                        remaining -= take;
                        movedFromSlot += take;
                        slotTouched = true;
                        res.TouchedChests.Add(chest.Entity);
                    }
                }
            }

            if (slotTouched)
            {
                AICombatCommander.InvalidateDurabilityLock(companion, slot);
                res.SlotsMoved++;
                res.ItemsMoved += movedFromSlot;
            }
        }
        return res;
    }

    internal static string QuickStackOne(World server, AIAgent agent)
    {
        if (server == null || !server.IsCreated || agent == null) return "World not ready.";
        Entity host = AIBody.HostEntity(server);
        Entity companion = AIPlayerSpikeMod.ServerPlayerOf(agent);
        if (companion == Entity.Null || companion == host || !server.EntityManager.Exists(companion))
            return $"{agent.Name} is not in the world.";

        float3 center = server.EntityManager.HasComponent<LocalTransform>(companion)
            ? server.EntityManager.GetComponentData<LocalTransform>(companion).Position
            : float3.zero;
        var chests = CollectNearbyChests(server, center, host, GetHostOpenChestEntity());
        if (chests.Count == 0)
        {
            AIPlayerSpikeMod.Log($"QUICKSTACK-SMART [{agent.Name}]: deposited 0 slots (0 items) into 0 chest(s); no chests within {ChestRadius:F0} tiles.");
            return $"No matching chests within {ChestRadius:F0} tiles.";
        }

        var r = RunForCompanion(server, agent, companion, host, chests);
        AIPlayerSpikeMod.Log($"QUICKSTACK-SMART [{agent.Name}]: deposited {r.SlotsMoved} slots ({r.ItemsMoved} items) into {r.TouchedChests.Count} chest(s); kept {r.KeptProtected} protected/locked slots.");
        if (r.SlotsMoved == 0) return "Nothing stackable matched nearby chests.";
        return $"Stacked {r.SlotsMoved} slot(s) into {r.TouchedChests.Count} chest(s)!";
    }

    internal static string QuickStackAll(World server)
    {
        if (server == null || !server.IsCreated) return "World not ready.";
        Entity host = AIBody.HostEntity(server);
        if (host == Entity.Null || !server.EntityManager.Exists(host)) return "Host not found.";

        float3 center = server.EntityManager.HasComponent<LocalTransform>(host)
            ? server.EntityManager.GetComponentData<LocalTransform>(host).Position
            : float3.zero;
        var chests = CollectNearbyChests(server, center, host, GetHostOpenChestEntity());
        if (chests.Count == 0)
        {
            AIPlayerSpikeMod.Log($"QUICKSTACK-SMART [All]: deposited 0 slots (0 items) into 0 chest(s); no chests within {ChestRadius:F0} tiles.");
            return $"No matching chests within {ChestRadius:F0} tiles.";
        }

        int totalSlots = 0, totalItems = 0, totalKept = 0;
        var touched = new HashSet<Entity>();
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            if (!AIPlayerSpikeMod.IsJoined(ag)) continue;
            Entity comp = AIPlayerSpikeMod.ServerPlayerOf(ag);
            if (comp == Entity.Null || comp == host) continue;
            var r = RunForCompanion(server, ag, comp, host, chests);
            totalSlots += r.SlotsMoved;
            totalItems += r.ItemsMoved;
            totalKept += r.KeptProtected;
            foreach (var c in r.TouchedChests) touched.Add(c);
        }

        AIPlayerSpikeMod.Log($"QUICKSTACK-SMART [All]: deposited {totalSlots} slots ({totalItems} items) into {touched.Count} chest(s); kept {totalKept} protected/locked slots.");
        if (totalSlots == 0) return "Nothing stackable matched nearby chests.";
        AIBanter.NotifyQuickStackDone(AIPlayerSpikeMod.DefaultAgent(), totalSlots);
        return $"Stacked {totalSlots} slot(s) into {touched.Count} chest(s)!";
    }
}
