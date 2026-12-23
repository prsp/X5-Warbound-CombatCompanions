// AISmartQuickStack — One-way, filtered Quick Stack from AI companion backpacks (slot >= 10) into nearby matching chests.
//
// Strict guardrails:
//   * Never touches the Host's inventory entity, never touches X5MultiPet reserve slots [27, 30) on non-AI entities.
//   * One-way deposit only (AI backpack -> Chest). Skips any chest the host currently has open.
//   * 8-layer keep filter (Manual Slot Lock, weapons/tools, gear/unstackable, potions/heals, cooked food,
//     emergency food fallback (at least 1 stack kept if no cooked food), torches/light sources, ammo/explosives).
//   * Base Steward Chef & Homestead mode: keeps a personal reserve of 3 cooked meals (if none on hotbar), deposits surplus
//     cooked dishes into matching or general kitchen chests, holds crop seeds for tilled plots (while depositing surplus
//     wood-root seeds from woodcutting), and holds raw cooking ingredients when PendingCook is active.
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
    private const int StewardPersonalCookedReserve = 3;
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
        public float3 Pos;
        public float Dist;
        public int Start;
        public int End;
        public SimSlot[] Slots;
        public bool HasCookedFood;

        public bool HasEmptySlot()
        {
            for (int i = 0; i < Slots.Length; i++)
                if (Slots[i].Id == ObjectID.None) return true;
            return false;
        }

        public bool ContainsKey(ObjectID id, int variation)
        {
            for (int i = 0; i < Slots.Length; i++)
                if (Slots[i].Id == id && Slots[i].Variation == variation) return true;
            return false;
        }

        public bool HasRoomFor(ObjectID id, int variation)
        {
            if (!ContainsKey(id, variation)) return false;
            for (int i = 0; i < Slots.Length; i++)
            {
                var cs = Slots[i];
                if (cs.Id == id && cs.Variation == variation && cs.Amount < cs.MaxStack) return true;
                if (cs.Id == ObjectID.None) return true;
            }
            return false;
        }
    }

    internal static Entity GetHostOpenChestEntity()
    {
        try
        {
            if (Manager.main != null && Manager.main.player != null && Manager.main.player.activeInventoryHandler != null)
                return Manager.main.player.activeInventoryHandler.inventoryEntity;
        }
        catch { }
        return Entity.Null;
    }

    private static List<SimChest> CollectNearbyChests(World server, float3 center, float radius, Entity host, Entity openChest)
    {
        var list = new List<SimChest>();
        var em = server.EntityManager;
        float r2 = radius * radius;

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
                    Pos = pos,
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
                        if (info != null && IsCookedFoodItem(server, od, od.objectID.ToString(), info.objectType)) sim.HasCookedFood = true;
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

    // Tree/wood root seeds (RootSeed, CoralWoodSeed, GleamWoodSeed) are NOT planted on vegetable plots by Steward Farm;
    // allow depositing surplus wood-root seeds into matching base chests after Safe Wood Harvest.
    internal static bool IsWoodRootSeed(ObjectID id)
    {
        if (id == ObjectID.None) return false;
        string s = id.ToString();
        return ContainsAnyIgnoreCase(s, "RootSeed", "WoodSeed");
    }

    private static bool IsCropSeedToKeep(World server, ObjectID id) =>
        AIFarm.IsSeed(server, id) && !IsWoodRootSeed(id);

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

    private static bool IsCookedFoodItem(World server, ObjectDataCD od, string idName, ObjectType ot) =>
        AICook.IsCookedFood(server, od.objectID, od.variation)
        || (ot == ObjectType.Eatable && (idName.StartsWith("Cooked", StringComparison.OrdinalIgnoreCase)
            || ContainsAnyIgnoreCase(idName, "Dish", "Soup", "Stew", "Pudding", "Smoothie", "Roast", "Cheese", "Wrap", "Salad", "Cake", "Pie", "Bento", "Bread", "Sushi")));

    private static bool IsProtectedItem(
        World server,
        string memberId,
        int slot,
        ObjectDataCD od,
        HashSet<(ObjectID, int)> healingSet,
        int emergencyFoodSlot,
        bool allowSurplusCookedDeposit,
        out bool isCookedMeal,
        out ObjectInfo info)
    {
        isCookedMeal = false;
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

        // Layer 5: Cooked food (100% protected for adventure party; Steward Chef keeps personal reserve and deposits surplus!)
        if (IsCookedFoodItem(server, od, idName, info.objectType))
        {
            isCookedMeal = true;
            if (!allowSurplusCookedDeposit)
                return true;
        }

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

    private static void ScanFoodState(
        World server,
        DynamicBuffer<ContainedObjectsBuffer> buf,
        int mainEnd,
        out int emergencyFoodSlot,
        out bool hasHotbarCooked,
        out int personalBagCookedSlot)
    {
        bool hasAnyCooked = false;
        hasHotbarCooked = false;
        personalBagCookedSlot = -1;
        int bestBagCookedAmt = -1;
        emergencyFoodSlot = -1;
        int emergencyFoodAmount = -1;

        for (int s = 0; s < mainEnd; s++)
        {
            var od = buf[s].objectData;
            if (od.objectID == ObjectID.None || od.amount <= 0) continue;
            var info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
            if (info == null || info.objectType != ObjectType.Eatable) continue;

            if (IsCookedFoodItem(server, od, od.objectID.ToString(), info.objectType))
            {
                hasAnyCooked = true;
                if (s < 10)
                    hasHotbarCooked = true;
                else if (od.amount > bestBagCookedAmt)
                {
                    bestBagCookedAmt = od.amount;
                    personalBagCookedSlot = s;
                }
                continue;
            }

            if (!AICombatArms.Hurts(server, od.objectID, od.variation) && od.amount > emergencyFoodAmount)
            {
                emergencyFoodAmount = od.amount;
                emergencyFoodSlot = s;
            }
        }
        if (hasAnyCooked) emergencyFoodSlot = -1;
    }

    // Read-only probe for Base Steward Mode: checks if the steward carries unprotected items to deposit
    // and finds the closest matching chest inside baseRadius.
    internal static bool TryFindMatchingBaseChest(
        World server,
        AIAgent agent,
        Entity companion,
        float3 baseCenter,
        float baseRadius,
        bool keepSeedsInBag,
        bool keepCookingIngredients,
        out Entity bestChestEntity,
        out int2 bestChestTile,
        out float distFromCompanion,
        out int unprotectedSlots,
        out int totalBaseChests)
    {
        bestChestEntity = Entity.Null;
        bestChestTile = default;
        distFromCompanion = float.MaxValue;
        unprotectedSlots = 0;
        totalBaseChests = 0;

        if (server == null || !server.IsCreated || agent == null || companion == Entity.Null) return false;
        Entity host = AIBody.HostEntity(server);
        if (companion == host || !AIPlayerSpikeMod.IsAiPlayer(companion)) return false;

        var em = server.EntityManager;
        if (!em.Exists(companion) || !em.HasBuffer<ContainedObjectsBuffer>(companion) || !em.HasComponent<LocalTransform>(companion))
            return false;

        var chests = CollectNearbyChests(server, baseCenter, baseRadius, host, GetHostOpenChestEntity());
        totalBaseChests = chests.Count;

        var buf = em.GetBuffer<ContainedObjectsBuffer>(companion, true);
        int mainEnd = math.min(AIBody.MainEnd(em, companion, buf.Length), buf.Length);
        if (mainEnd <= 10) return false;

        var healingSet = new HashSet<(ObjectID, int)>();
        try
        {
            foreach (var h in AIItems.HealingInInventory(server, companion))
                healingSet.Add((h.id, h.variation));
        }
        catch { }

        ScanFoodState(server, buf, mainEnd, out int emergencyFoodSlot, out bool hasHotbarCooked, out int personalBagCookedSlot);
        float2 mePos = em.GetComponentData<LocalTransform>(companion).Position.xz;

        for (int slot = 10; slot < mainEnd; slot++)
        {
            var od = buf[slot].objectData;
            if (od.objectID == ObjectID.None || od.amount <= 0) continue;
            if (IsProtectedItem(server, agent.Id, slot, od, healingSet, emergencyFoodSlot, allowSurplusCookedDeposit: true, out bool isCookedMeal, out _))
                continue;
            if (keepSeedsInBag && IsCropSeedToKeep(server, od.objectID)) continue;
            if (keepCookingIngredients && AICook.IsIngredient(server, od.objectID)) continue;

            int depositAmt = od.amount;
            if (isCookedMeal && !hasHotbarCooked && slot == personalBagCookedSlot)
            {
                depositAmt = od.amount - StewardPersonalCookedReserve;
                if (depositAmt <= 0) continue;
            }

            unprotectedSlots++;
            bool exactFound = false;
            for (int ci = 0; ci < chests.Count; ci++)
            {
                var c = chests[ci];
                if (!c.HasRoomFor(od.objectID, od.variation)) continue;
                float d = math.distance(mePos, c.Pos.xz);
                if (d < distFromCompanion)
                {
                    distFromCompanion = d;
                    bestChestEntity = c.Entity;
                    bestChestTile = AIBody.TileOf(c.Pos);
                    exactFound = true;
                }
            }
            if (!exactFound && isCookedMeal)
            {
                for (int ci = 0; ci < chests.Count; ci++)
                {
                    var c = chests[ci];
                    if (!(c.HasCookedFood && c.HasEmptySlot())) continue;
                    float d = math.distance(mePos, c.Pos.xz);
                    if (d < distFromCompanion)
                    {
                        distFromCompanion = d;
                        bestChestEntity = c.Entity;
                        bestChestTile = AIBody.TileOf(c.Pos);
                    }
                }
            }
        }
        return bestChestEntity != Entity.Null;
    }

    private struct DepositResult
    {
        public int SlotsMoved;
        public int ItemsMoved;
        public int KeptProtected;
        public HashSet<Entity> TouchedChests;
    }

    private static DepositResult RunForCompanion(
        World server,
        AIAgent agent,
        Entity companion,
        Entity host,
        List<SimChest> chests,
        bool keepSeeds = false,
        bool stewardMode = false,
        bool keepCookingIngredients = false)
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

        ScanFoodState(server, buf, mainEnd, out int emergencyFoodSlot, out bool hasHotbarCooked, out int personalBagCookedSlot);

        float3 pos = em.HasComponent<LocalTransform>(companion) ? em.GetComponentData<LocalTransform>(companion).Position : float3.zero;
        bool isHostEntity = companion == host;

        for (int slot = 10; slot < mainEnd; slot++)
        {
            // Hard guard for [27, 30) reserve on any non-AI entity (host safety belt).
            if (isHostEntity && slot >= HostSafeReserveStart && slot < HostSafeReserveEnd) continue;

            var od = buf[slot].objectData;
            if (od.objectID == ObjectID.None || od.amount <= 0) continue;

            if (IsProtectedItem(server, agent.Id, slot, od, healingSet, emergencyFoodSlot, allowSurplusCookedDeposit: stewardMode, out bool isCookedMeal, out _)
                || (keepSeeds && IsCropSeedToKeep(server, od.objectID))
                || (keepCookingIngredients && AICook.IsIngredient(server, od.objectID)))
            {
                res.KeptProtected++;
                continue;
            }

            int remaining = od.amount;
            if (stewardMode && isCookedMeal && !hasHotbarCooked && slot == personalBagCookedSlot)
            {
                remaining = od.amount - StewardPersonalCookedReserve;
                if (remaining <= 0)
                {
                    res.KeptProtected++;
                    continue;
                }
            }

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

            // Kitchen Chest fallback: deposit newly cooked recipes into any base chest that already holds cooked food!
            if (stewardMode && isCookedMeal && remaining > 0)
            {
                for (int ci = 0; ci < chests.Count && remaining > 0; ci++)
                {
                    var chest = chests[ci];
                    if (!chest.HasCookedFood || chest.ContainsKey(od.objectID, od.variation)) continue;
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

    internal static int QuickStackSteward(World server, AIAgent agent, bool keepSeedsInBag, bool keepCookingIngredients)
    {
        if (server == null || !server.IsCreated || agent == null) return 0;
        Entity host = AIBody.HostEntity(server);
        Entity companion = AIPlayerSpikeMod.ServerPlayerOf(agent);
        if (companion == Entity.Null || companion == host || !server.EntityManager.Exists(companion)) return 0;

        float3 center = server.EntityManager.HasComponent<LocalTransform>(companion)
            ? server.EntityManager.GetComponentData<LocalTransform>(companion).Position
            : float3.zero;
        var chests = CollectNearbyChests(server, center, ChestRadius, host, GetHostOpenChestEntity());
        if (chests.Count == 0) return 0;

        var r = RunForCompanion(server, agent, companion, host, chests, keepSeedsInBag, stewardMode: true, keepCookingIngredients: keepCookingIngredients);
        if (r.SlotsMoved > 0)
        {
            AIPlayerSpikeMod.Log($"QUICKSTACK-STEWARD [{agent.Name}]: deposited {r.SlotsMoved} slots ({r.ItemsMoved} items) into {r.TouchedChests.Count} chest(s).");
            AIBanter.NotifyQuickStackDone(agent, r.SlotsMoved);
        }
        return r.SlotsMoved;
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
        var chests = CollectNearbyChests(server, center, ChestRadius, host, GetHostOpenChestEntity());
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
        var chests = CollectNearbyChests(server, center, ChestRadius, host, GetHostOpenChestEntity());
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
