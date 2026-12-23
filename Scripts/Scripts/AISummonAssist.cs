// AISummonAssist — Summon Tome Auto-Cast, Round-Trip Bag Swap & Tome-Only Safe Fallback.
//
// Recon-verified against Core Keeper 1.3.1.3 (Pug.Other.dll SummoningWeaponSlot / MinionSummonAndDismissSystem / MinionExtensions):
//   * Summon tomes (TomeOfRange, TomeOfOrbit, TomeOfMelee, TomeOfFire, TomeOfPoison, TomeOfRadiation, TomeOfMining) have
//     ObjectType.SummoningWeapon. AIHandCapabilities.IsWeapon returns true (so AIEquipHelper.MatchesSlot and AISmartQuickStack
//     already accept/protect them automatically).
//   * Summoning uses SecondInteract (windup via SecondInteract_HeldDown -> spawn on release via AIBody.ApplySecondaryRelease).
//   * Active minion count lives on the caster's own MinionOwnerCD.minionCount / MinionCountTrackerCD.count.
//   * Max minions = MinionExtensions.GetMaxMinions(SummarizedConditionEffectsBuffer) (base 1 + IncreasedMaxMinions).
//   * Pure ECS, zero System.Reflection, zero Harmony runtime calls, never touches Host or X5MultiPet [27, 30).
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

internal static class AISummonAssist
{
    private enum Phase { Idle, Casting, Cooldown }

    private sealed class SummonState
    {
        public Phase Phase = Phase.Idle;
        public int ActiveTomeSlot = -1;
        public ObjectID ActiveTomeId = ObjectID.None;
        public int ActiveTomeVar;

        // Round-trip swap tracking (when tome was pulled from bag slot >= 10 into hotbar 0..9)
        public int TempHotSlot = -1;
        public int OrigBagSlot = -1;
        public ObjectID SwappedTomeId = ObjectID.None;
        public int SwappedTomeVar;

        public bool HasOtherWeapon;
        public float PhaseStartAt;
        public float CooldownUntil;
        public float NextIdleScanAt;
        public float LastLogAt = -999f;
        public int StartMinions;
        public int StartMana;
        public int MaxMinionsSnapshot;
        public bool CastReleased;
    }

    private static readonly Dictionary<string, SummonState> States = new Dictionary<string, SummonState>();
    private const float EnemyRange = 12f;
    private const float WindupSec = 0.42f;
    private const float CastTimeoutSec = 0.85f;
    private const float SuccessCooldownSec = 2.5f;
    private const float FailCooldownSec = 8.0f;

    private static SummonState StateOf(AIAgent a)
    {
        string key = a != null ? a.Id : "claude";
        if (!States.TryGetValue(key, out var s))
        {
            s = new SummonState();
            States[key] = s;
        }
        return s;
    }

    internal static void Reset(AIAgent a = null)
    {
        string key = a != null ? a.Id : (AIAgent.Cur != null ? AIAgent.Cur.Id : "claude");
        if (States.TryGetValue(key, out var s))
        {
            s.Phase = Phase.Idle;
            s.TempHotSlot = -1;
            s.OrigBagSlot = -1;
            s.SwappedTomeId = ObjectID.None;
            s.ActiveTomeSlot = -1;
            s.ActiveTomeId = ObjectID.None;
            s.CooldownUntil = 0f;
        s.NextIdleScanAt = 0f;
            s.CastReleased = false;
        }
    }

    internal static bool IsCasting(AIAgent a = null)
    {
        var ag = a ?? AIAgent.Cur;
        if (ag == null) return false;
        return StateOf(ag).Phase == Phase.Casting;
    }

    private static void LogThrottled(SummonState s, string msg, float now)
    {
        if (now - s.LastLogAt < 30f) return;
        s.LastLogAt = now;
        AIPlayerSpikeMod.Log(msg);
    }

    private static int GetActiveMinions(EntityManager em, Entity player)
    {
        if (em.HasComponent<MinionOwnerCD>(player))
            return em.GetComponentData<MinionOwnerCD>(player).minionCount;
        if (em.HasComponent<MinionCountTrackerCD>(player))
            return em.GetComponentData<MinionCountTrackerCD>(player).count;
        return 0;
    }

    private static int GetMaxMinions(EntityManager em, Entity player)
    {
        if (em.HasBuffer<SummarizedConditionEffectsBuffer>(player))
        {
            var eff = em.GetBuffer<SummarizedConditionEffectsBuffer>(player, true);
            return math.max(1, MinionExtensions.GetMaxMinions(eff));
        }
        return 1;
    }

    private static bool GetMana(EntityManager em, Entity player, out int mana, out bool unlimited)
    {
        mana = 0; unlimited = false;
        if (!em.HasComponent<ManaCD>(player)) return false;
        var m = em.GetComponentData<ManaCD>(player);
        mana = m.mana;
        unlimited = m.isUnlimited;
        return true;
    }

    private static int EstimateManaCost(World server, Entity player, ObjectDataCD od)
    {
        try
        {
            var em = server.EntityManager;
            using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<PugDatabase.DatabaseBankCD>()))
            {
                if (q.CalculateEntityCount() == 1)
                {
                    var db = q.GetSingleton<PugDatabase.DatabaseBankCD>().databaseBankBlob;
                    Entity prefab = PugDatabase.GetPrimaryPrefabEntity(od.objectID, db, od.variation);
                    if (prefab != Entity.Null && em.HasComponent<ConsumesManaCD>(prefab))
                        return math.max(0, em.GetComponentData<ConsumesManaCD>(prefab).manaCost);
                }
            }
        }
        catch { }
        return 10;
    }

    private static bool IsSummonTome(ObjectDataCD od, out ObjectInfo info)
    {
        info = null;
        if (od.objectID == ObjectID.None) return false;
        info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
        if (info == null) return false;
        return info.objectType == ObjectType.SummoningWeapon;
    }

    private static bool IsEquipmentSlotOf(EntityManager em, Entity player, int slot)
    {
        if (!em.HasComponent<EquipmentCD>(player)) return false;
        EquipmentCD eq = em.GetComponentData<EquipmentCD>(player);
        return slot == eq.helmSlotIndex || slot == eq.breastSlotIndex || slot == eq.pantsSlotIndex || slot == eq.necklaceSlotIndex
            || slot == eq.ring1SlotIndex || slot == eq.ring2SlotIndex || slot == eq.offHandIndex || slot == eq.bagIndex || slot == eq.lanternIndex;
    }

    private static void ScanInventory(World server, Entity player, out int bestTomeSlot, out ObjectDataCD bestTomeOd, out bool hasOtherWeapon)
    {
        bestTomeSlot = -1;
        bestTomeOd = default;
        hasOtherWeapon = false;
        var em = server.EntityManager;
        if (!em.HasBuffer<ContainedObjectsBuffer>(player)) return;
        var buf = em.GetBuffer<ContainedObjectsBuffer>(player, true);
        int end = math.min(AIBody.MainEnd(em, player, buf.Length), buf.Length);
        int bestTier = -1;

        for (int i = 0; i < end; i++)
        {
            var od = buf[i].objectData;
            if (od.objectID == ObjectID.None) continue;
            var info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
            if (info == null) continue;
            if (PlayerController.ItemIsBroken(od)) continue;

            if (info.objectType == ObjectType.SummoningWeapon)
            {
                int tier = (int)od.objectID;
                if (tier > bestTier || (tier == bestTier && i < 10 && bestTomeSlot >= 10))
                {
                    bestTier = tier;
                    bestTomeSlot = i;
                    bestTomeOd = od;
                }
            }
            else
            {
                string t = info.objectType.ToString();
                if (AIHandCapabilities.IsWeapon(t) || AIHandCapabilities.IsMiningTool(t))
                    hasOtherWeapon = true;
            }
        }
    }

    private static int PickTempHotbarSlot(EntityManager em, Entity player, string agentId, DynamicBuffer<ContainedObjectsBuffer> buf)
    {
        int hotEnd = math.min(10, buf.Length);
        // Pass 1: empty unlocked non-equipment hotbar slot.
        for (int i = 0; i < hotEnd; i++)
            if (buf[i].objectData.objectID == ObjectID.None && !IsEquipmentSlotOf(em, player, i) && !AISmartQuickStack.IsSlotLocked(agentId, i))
                return i;

        // Pass 2: from slot 9 down to 0, non-equipment, unlocked, not weapon/mining/rod/healing/food.
        for (int i = hotEnd - 1; i >= 0; i--)
        {
            if (IsEquipmentSlotOf(em, player, i) || AISmartQuickStack.IsSlotLocked(agentId, i)) continue;
            var od = buf[i].objectData;
            var info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
            if (info == null) continue;
            string t = info.objectType.ToString();
            if (AIHandCapabilities.IsWeapon(t) || AIHandCapabilities.IsMiningTool(t) || info.objectType == ObjectType.FishingRod
                || info.objectType == ObjectType.Eatable || info.objectType == ObjectType.Offhand || info.objectType == ObjectType.Lantern)
                continue;
            return i;
        }
        return -1;
    }

    private static void SwapBackIfNeeded(World server, Entity player, SummonState s)
    {
        if (s.TempHotSlot < 0 || s.OrigBagSlot < 10) return;
        var em = server.EntityManager;
        if (em.Exists(player) && em.HasBuffer<ContainedObjectsBuffer>(player))
        {
            var buf = em.GetBuffer<ContainedObjectsBuffer>(player, false);
            if (s.TempHotSlot < buf.Length && s.OrigBagSlot < buf.Length)
            {
                var cur = buf[s.TempHotSlot].objectData;
                if (cur.objectID == s.SwappedTomeId && cur.variation == s.SwappedTomeVar)
                {
                    AIQuickStack.SwapSlots(em, player, buf, s.TempHotSlot, s.OrigBagSlot);
                    AICombatCommander.InvalidateDurabilityLock(player, s.TempHotSlot);
                    AICombatCommander.InvalidateDurabilityLock(player, s.OrigBagSlot);
                }
            }
        }
        s.TempHotSlot = -1;
        s.OrigBagSlot = -1;
        s.SwappedTomeId = ObjectID.None;
    }

    private static bool HasVisibleHostile(EntityManager em, Entity player, float2 mePos, float range)
    {
        float r2 = range * range;
        float3 mePos3 = new float3(mePos.x, 0f, mePos.y);
        using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<EnemyCD>(), ComponentType.ReadOnly<HealthCD>(), ComponentType.ReadOnly<LocalTransform>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (!em.Exists(e) || em.HasComponent<Disabled>(e)) continue;
                if (em.GetComponentData<HealthCD>(e).health <= 0) continue;
                if (!AIEnemyFilter.IsHostileEnemy(em, e, player)) continue;
                float2 p = em.GetComponentData<LocalTransform>(e).Position.xz;
                if (math.distancesq(p, mePos) > r2) continue;
                if (!AIVision.CanSee(mePos3, p)) continue;
                return true;
            }
        }
        return false;
    }

    private static void FinishCast(World server, Entity player, AIAgent agent, SummonState s, float now, bool success)
    {
        var em = server.EntityManager;
        int curMinions = GetActiveMinions(em, player);
        GetMana(em, player, out int curMana, out _);
        if (curMinions > s.StartMinions)
        {
            AIPlayerSpikeMod.Log($"SUMMON-ASSIST {agent?.Name}: summoned {s.ActiveTomeId} ({curMinions}/{s.MaxMinionsSnapshot}) mana={s.StartMana}->{curMana}");
            success = true;
        }
        SwapBackIfNeeded(server, player, s);
        s.Phase = Phase.Cooldown;
        s.CooldownUntil = now + (success ? SuccessCooldownSec : FailCooldownSec);
        s.CastReleased = false;
    }

    // Called from AICombatCommander.Tick() during CombatAssist when NOT escorting.
    internal static void Tick(World server, Entity player, float now)
    {
        var agent = AIAgent.Cur;
        if (agent == null || server == null || !server.IsCreated || player == Entity.Null) return;
        if (player == AIBody.HostEntity(server)) return;

        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasComponent<LocalTransform>(player)) return;
        var s = StateOf(agent);

        // Priority guard: never interrupt EatSkill or critical-HP retreat.
        var curSkill = AIBody.PeekCurrent();
        if (curSkill is EatSkill && curSkill.Status == SkillStatus.Running)
        {
            if (s.Phase == Phase.Casting) FinishCast(server, player, agent, s, now, false);
            return;
        }
        if (em.HasComponent<HealthCD>(player))
        {
            var h = em.GetComponentData<HealthCD>(player);
            if (h.maxHealth > 0 && (float)h.health / h.maxHealth < 0.25f)
            {
                if (s.Phase == Phase.Casting) FinishCast(server, player, agent, s, now, false);
                return;
            }
        }

        if (s.Phase == Phase.Cooldown)
        {
            if (now < s.CooldownUntil) return;
            s.Phase = Phase.Idle;
        }

        if (s.Phase == Phase.Idle)
        {
            if (now < s.NextIdleScanAt) return;
            s.NextIdleScanAt = now + 0.40f + agent.Index * 0.07f;
        }

        // Cheap inventory & minion-cap checks BEFORE running HasVisibleHostile EntityQuery (saves ~240 queries/sec)
        if (s.Phase == Phase.Idle)
        {
            if (GetActiveMinions(em, player) >= GetMaxMinions(em, player)) return;
            ScanInventory(server, player, out int preTomeSlot, out ObjectDataCD preTomeOd, out bool preHasOther);
            s.HasOtherWeapon = preHasOther;
            if (preTomeSlot < 0) return;

            float2 mePosIdle = em.GetComponentData<LocalTransform>(player).Position.xz;
            if (!HasVisibleHostile(em, player, mePosIdle, EnemyRange)) return;

            int tomeSlot = preTomeSlot;
            ObjectDataCD tomeOd = preTomeOd;
            int curMinions = GetActiveMinions(em, player);
            int maxMinions = GetMaxMinions(em, player);
            if (curMinions >= maxMinions) return;

            if (GetMana(em, player, out int mana, out bool unlimited) && !unlimited)
            {
                int estCost = EstimateManaCost(server, player, tomeOd);
                if (mana < estCost)
                {
                    LogThrottled(s, $"SUMMON-ASSIST {agent.Name}: low mana ({mana}/{estCost}) for {tomeOd.objectID}", now);
                    s.Phase = Phase.Cooldown;
                    s.CooldownUntil = now + FailCooldownSec;
                    return;
                }
            }

            int targetHot = tomeSlot;
            if (tomeSlot >= 10)
            {
                var buf = em.GetBuffer<ContainedObjectsBuffer>(player, false);
                int temp = PickTempHotbarSlot(em, player, agent.Id, buf);
                if (temp < 0)
                {
                    LogThrottled(s, $"SUMMON-ASSIST {agent.Name}: no free hotbar slot for {tomeOd.objectID}", now);
                    s.Phase = Phase.Cooldown;
                    s.CooldownUntil = now + FailCooldownSec;
                    return;
                }
                AIQuickStack.SwapSlots(em, player, buf, tomeSlot, temp);
                AICombatCommander.InvalidateDurabilityLock(player, tomeSlot);
                AICombatCommander.InvalidateDurabilityLock(player, temp);
                s.TempHotSlot = temp;
                s.OrigBagSlot = tomeSlot;
                s.SwappedTomeId = tomeOd.objectID;
                s.SwappedTomeVar = tomeOd.variation;
                targetHot = temp;
            }
            s.ActiveTomeSlot = targetHot;
            s.ActiveTomeId = tomeOd.objectID;
            s.ActiveTomeVar = tomeOd.variation;
            s.StartMinions = curMinions;
            s.MaxMinionsSnapshot = maxMinions;
            GetMana(em, player, out s.StartMana, out _);
            s.Phase = Phase.Casting;
            s.PhaseStartAt = now;
            s.CastReleased = false;
            return;
        }

        // Phase.Casting (short ~0.42s window)
        float2 mePos = em.GetComponentData<LocalTransform>(player).Position.xz;
        bool enemyNear = HasVisibleHostile(em, player, mePos, EnemyRange);
        if (!enemyNear)
        {
            // Mid-cast enemy death guard: exit cleanly and restore bag slot immediately.
            FinishCast(server, player, agent, s, now, GetActiveMinions(em, player) > s.StartMinions);
            return;
        }
        int active = GetActiveMinions(em, player);
        int maxM = GetMaxMinions(em, player);
        if (active >= maxM || now - s.PhaseStartAt > CastTimeoutSec)
        {
            FinishCast(server, player, agent, s, now, active >= maxM || active > s.StartMinions);
            return;
        }
    }

    // Called from AICombatCommander.ApplySpreadAndWander right before AIBody.ApplySecondaryRelease.
    internal static void ApplyInput(World server, Entity player, float now, ref ClientInput ci)
    {
        var agent = AIAgent.Cur;
        if (agent == null || server == null || !server.IsCreated || player == Entity.Null) return;
        var s = StateOf(agent);
        if (s.Phase != Phase.Casting || s.ActiveTomeSlot < 0 || s.ActiveTomeSlot > 9) return;

        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasComponent<LocalTransform>(player)) return;
        float2 mePos = em.GetComponentData<LocalTransform>(player).Position.xz;
        float2 dir = math.normalizesafe(ci.aimDirection, new float2(1f, 0f));

        ci.equippedSlotIndex = (byte)s.ActiveTomeSlot;
        ci.wasAiming = true;
        ci.mouseOrJoystickWorldPoint = mePos + dir * 1.2f;

        float elapsed = now - s.PhaseStartAt;
        if (elapsed < WindupSec)
        {
            ci.SetButtonState(CommandInputButtonStateNames.SecondInteract_HeldDown, true);
            if (!s.CastReleased && elapsed < 0.05f)
                ci.SetButtonState(CommandInputButtonStateNames.SecondInteract_Pressed, true);
            ci.SetButtonState(CommandInputButtonStateNames.Interact_HeldDown, false);
        }
        else
        {
            // Release -> AIBody.ApplySecondaryRelease emits SecondInteract_Released to spawn the minion.
            s.CastReleased = true;
            ci.SetButtonState(CommandInputButtonStateNames.SecondInteract_HeldDown, false);
            ci.SetButtonState(CommandInputButtonStateNames.Interact_HeldDown, false);
        }
    }
}
