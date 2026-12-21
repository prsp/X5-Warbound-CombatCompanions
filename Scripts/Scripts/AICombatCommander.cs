// AICombatCommander — standalone local combat companion loop (no external AI Bridge / LLM).
// Keeps active companions in Follow + Combat Assist mode by default so AIBrain + AICombat
// handle following the host, fighting enemies, boss mechanics, dodging, and survival locally.
// Also provides anti-overlap formation spread and gentle short idle wander so companions
// never stack on the same tile while standing near the host.
using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Transforms;

public static class AICombatCommander
{
    public enum CompanionMode
    {
        CombatAssist,   // Default: follow host + engage nearby enemies with full AICombat engine
        Idle            // Manual pause (/ai stop or /ai idle): clear goal, stop auto-assigning Follow
    }

    private sealed class State
    {
        public CompanionMode Mode = CompanionMode.CombatAssist;
        public float NextCheckAt;
        public float NextTeleportAt;
        public bool Announced;
        public bool Escorting;
        public string EscortKind = "";

        // Anti-decay durability lock (never repairs on equip — only prevents durability from dropping)
        public readonly Dictionary<int, (ObjectID id, int variation, int lockedAmount)> LockedDurability
            = new Dictionary<int, (ObjectID, int, int)>();
        // Pending invalidations for async UI swaps: prevents re-locking the old item before the server executes the swap.
        public readonly Dictionary<int, (ObjectID id, int variation, int amount, float expiresAt)> PendingInvalidate
            = new Dictionary<int, (ObjectID, int, int, float)>();
        private readonly List<int> _protectedSlots = new List<int>(20);
        public List<int> ProtectedSlots => _protectedSlots;

        // Idle wander state
        public float NextWanderAt;
        public float WanderUntil;
        public float2 WanderDir;
        public float2 LastWanderPos;
        public float WanderStuckTimer;
        public bool HasHomeAnchor;
        public float2 HomeAnchor;

        // Stance-aware Mining Assist (v1.1) — per companion
        public bool MiningAssist;
        public float NextMineCheckAt;
        public bool MineAssistActive;
        public int2 MineAssistTarget;
        public float2 LastHostPosForMine;
        public float HostMoveSpeedForMine;
        public float LastHostSampleAt;
        public readonly Dictionary<int2, float> FailedMineCooldowns = new Dictionary<int2, float>();
        public readonly Dictionary<int, (ObjectID id, float lastLogAt)> LastRestoreLog = new Dictionary<int, (ObjectID, float)>();

        // Auto-Forage Assist — per companion (default OFF)
        public bool ForageAssist;
        public float NextForageCheckAt;
        public bool ForageAssistActive;
        public Entity ForageTargetEntity;
        public int2 ForageTargetTile;
        public readonly Dictionary<Entity, float> FailedForageCooldowns = new Dictionary<Entity, float>();
    }

    private static readonly Dictionary<string, State> States = new Dictionary<string, State>();

    // Distinct formation offsets around the host (x, z in tiles) for up to 4 companions.
    private static readonly float2[] FormationOffsets =
    {
        new float2(-2.2f, -1.6f), // 0: Tank (top-left)
        new float2( 2.2f, -1.6f), // 1: Fighter (top-right)
        new float2(-2.2f,  1.8f), // 2: Mage (bottom-left)
        new float2( 2.2f,  1.8f), // 3: Ranger (bottom-right)
    };

    // Escort offsets while the host is riding a boat, minecart, vehicle, or mount.
    private static readonly float2[] EscortOffsets =
    {
        new float2(-1.6f, -1.6f), // 0: Tank
        new float2( 1.6f, -1.6f), // 1: Fighter
        new float2(-2.2f,  1.2f), // 2: Mage
        new float2( 2.2f,  1.2f), // 3: Ranger
    };

    private static State StateOf(AIAgent a)
    {
        string key = a != null ? a.Id : "claude";
        if (!States.TryGetValue(key, out var s))
        {
            s = new State();
            States[key] = s;
        }
        return s;
    }

    public static CompanionMode Mode
    {
        get => StateOf(AIAgent.Cur).Mode;
        set
        {
            var s = StateOf(AIAgent.Cur);
            s.Mode = value;
            s.NextCheckAt = 0f;
            s.HasHomeAnchor = false;
            s.WanderUntil = 0f;
        }
    }

    public static string ModeText(AIAgent a = null) => StateOf(a ?? AIAgent.Cur).Mode == CompanionMode.CombatAssist ? "CombatAssist (follow + fight)" : "Idle";

    public static bool IsMiningAssist(AIAgent a = null) => StateOf(a ?? AIAgent.Cur).MiningAssist;
    public static void SetMiningAssist(bool on, AIAgent a = null)
    {
        var ag = a ?? AIAgent.Cur;
        var s = StateOf(ag);
        s.MiningAssist = on;
        s.NextMineCheckAt = 0f;
        if (!on) s.MineAssistActive = false;
        AIPlayerSpikeMod.Log($"COMBAT-COMMANDER: mining assist {(on ? "ON" : "OFF")} for {ag?.Name}");
    }
    public static string MiningAssistText(AIAgent a = null) => IsMiningAssist(a) ? "ON" : "OFF";

    public static bool IsForageAssist(AIAgent a = null) => StateOf(a ?? AIAgent.Cur).ForageAssist;
    public static void SetForageAssist(bool on, AIAgent a = null)
    {
        var ag = a ?? AIAgent.Cur;
        var s = StateOf(ag);
        s.ForageAssist = on;
        s.NextForageCheckAt = 0f;
        if (!on) s.ForageAssistActive = false;
        AIPlayerSpikeMod.Log($"COMBAT-COMMANDER: forage assist {(on ? "ON" : "OFF")} for {ag?.Name}");
    }
    public static string ForageAssistText(AIAgent a = null) => IsForageAssist(a) ? "ON" : "OFF";

    public static void Reset()
    {
        var s = StateOf(AIAgent.Cur);
        s.Mode = CompanionMode.CombatAssist;
        s.NextCheckAt = 0f;
        s.Announced = false;
        s.HasHomeAnchor = false;
        s.WanderUntil = 0f;
        s.NextWanderAt = 0f;
        s.Escorting = false;
        s.EscortKind = "";
        s.MiningAssist = false;
        s.NextMineCheckAt = 0f;
        s.MineAssistActive = false;
        s.ForageAssist = false;
        s.NextForageCheckAt = 0f;
        s.ForageAssistActive = false;
        s.ForageTargetEntity = Entity.Null;
        s.LockedDurability.Clear();
        s.PendingInvalidate.Clear();
        s.FailedMineCooldowns.Clear();
        s.FailedForageCooldowns.Clear();
        s.LastRestoreLog.Clear();
    }

    public static void SetCombatAssist(World server, Entity player)
    {
        var s = StateOf(AIAgent.Cur);
        s.Mode = CompanionMode.CombatAssist;
        s.NextCheckAt = 0f;
        s.HasHomeAnchor = false;
        s.WanderUntil = 0f;
        AIGoals.SetGoal(server, player, GoalKind.Follow, ObjectID.None, "", 0, "commander", "host");
    }

    public static void SetIdle()
    {
        var s = StateOf(AIAgent.Cur);
        s.Mode = CompanionMode.Idle;
        s.NextCheckAt = 0f;
        s.HasHomeAnchor = false;
        s.WanderUntil = 0f;
        s.MineAssistActive = false;
        s.ForageAssistActive = false;
        var curIdle = AIBody.PeekCurrent();
        if (curIdle is MineSkill || curIdle is BreakSkill)
        {
            var server = Manager.ecs != null ? Manager.ecs.ServerWorld : null;
            Entity p = AIPlayerSpikeMod.ServerPlayerOf(AIAgent.Cur);
            if (server != null && server.IsCreated && p != Entity.Null)
                AIBody.Stop(server, p, UnityEngine.Time.realtimeSinceStartup, "/ai stop (assist cancelled)", hard: true);
        }
        AIGoals.ClearGoal(new GoalEnd("/ai stop", "cancelled") { By = EndBy.Host });
    }

    public static void Tick(World server, Entity player, float now)
    {
        if (!AIPlanner.BridgeDisabled) return;
        var s = StateOf(AIAgent.Cur);
        if (!s.Announced)
        {
            s.Announced = true;
            AIPlayerSpikeMod.Log($"COMBAT-COMMANDER: standalone no-bridge mode active for {AIAgent.Cur?.Name} ({ModeText()})");
        }
        // Infinite Durability (anti-decay lock) for this AI companion's own server entity only.
        // Never repairs newly-equipped items (prevents free-repair exploit) and never touches the host or X5MultiPet.
        MaintainDurability(server, player, s);
        if (s.Mode != CompanionMode.CombatAssist)
        {
            if (s.Escorting) EndEscort(server, player, now, s);
            return;
        }

        // Approach B: Auto-Escort Follow when the host is riding a Boat, Minecart, Vehicle, or Mount.
        // Keeps companions smoothly positioned around the host without spawning extra vehicle entities
        // (avoids minecart rail collisions, boat sinking, and leaked world entities).
        Entity escortHost = AIBody.HostEntity(server);
        if (escortHost != Entity.Null && escortHost != player)
        {
            var em = server.EntityManager;
            if (IsHostRidingVehicle(em, escortHost, out string rideKind))
            {
                TickEscort(server, player, escortHost, now, s, rideKind);
                return;
            }
            if (s.Escorting)
            {
                EndEscort(server, player, now, s);
            }
        }
        else if (s.Escorting)
        {
            EndEscort(server, player, now, s);
        }

        // Auto-teleport catch-up when companion is too far from the host (> 30 tiles)
        if (now >= s.NextTeleportAt)
        {
            Entity host = AIBody.HostEntity(server);
            if (host != Entity.Null && host != player)
            {
                var em = server.EntityManager;
                if (em.Exists(player) && em.Exists(host) && em.HasComponent<LocalTransform>(player) && em.HasComponent<LocalTransform>(host))
                {
                    float2 mePos = em.GetComponentData<LocalTransform>(player).Position.xz;
                    float2 hostPos = em.GetComponentData<LocalTransform>(host).Position.xz;
                    if (math.distance(mePos, hostPos) > 30f)
                    {
                        if (TeleportToHost(server, player, host, now, "auto-catchup"))
                            s.NextTeleportAt = now + 10f;
                        else
                            s.NextTeleportAt = now + 3f;
                    }
                }
            }
        }

        // Stance-aware Mining Assist (v1.1): yields immediately to CombatAssist and EatSkill.
        if (s.MiningAssist && escortHost != Entity.Null && escortHost != player)
        {
            if (TryTickMiningAssist(server, player, escortHost, now, s))
                return;
        }
        else if (s.MineAssistActive)
        {
            s.MineAssistActive = false;
            if (AIBody.PeekCurrent() is MineSkill)
                AIBody.Stop(server, player, now, "mining assist disabled", hard: true);
        }

        // Auto-Forage Assist: lower priority than Escort, Teleport, Combat, EatSkill, and MiningAssist.
        if (s.ForageAssist && escortHost != Entity.Null && escortHost != player)
        {
            if (TryTickForageAssist(server, player, escortHost, now, s))
                return;
        }
        else if (s.ForageAssistActive)
        {
            s.ForageAssistActive = false;
            if (AIBody.PeekCurrent() is BreakSkill)
                AIBody.Stop(server, player, now, "forage assist disabled", hard: true);
        }

        if (now < s.NextCheckAt) return;
        s.NextCheckAt = now + 1.5f;

        if (!AIBrain.Goal.IsReal)
        {
            AIGoals.SetGoal(server, player, GoalKind.Follow, ObjectID.None, "", 0, "commander", "host");
        }
    }

    public static int RecallAll(World server)
    {
        if (server == null || !server.IsCreated) return 0;
        Entity host = AIBody.HostEntity(server);
        if (host == Entity.Null) return 0;
        float now = UnityEngine.Time.realtimeSinceStartup;
        int recalled = 0;
        foreach (var a in AIAgent.All)
        {
            if (!AIPlayerSpikeMod.IsJoined(a)) continue;
            using (AIAgent.Enter(a))
            {
                Entity p = AIPlayerSpikeMod.ServerPlayerOf(a);
                if (p == Entity.Null) continue;
                var s = StateOf(a);
                if (TeleportToHost(server, p, host, now, "recall"))
                {
                    s.NextTeleportAt = now + 8f;
                    recalled++;
                }
            }
        }
        return recalled;
    }

    private static bool TeleportToHost(World server, Entity player, Entity host, float now, string why)
    {
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.Exists(host) || !em.HasComponent<LocalTransform>(host)) return false;
        if (!em.HasComponent<PlayerState.PlayerStateCD>(player) || !em.HasComponent<PlayerState.TeleportingStateCD>(player)) return false;

        var ps = em.GetComponentData<PlayerState.PlayerStateCD>(player);
        if (ps.HasAnyState(PlayerState.PlayerStateEnum.Teleporting) || ps.IsNextState(PlayerState.PlayerStateEnum.Teleporting)) return false;

        var meAgent = AIAgent.Cur;
        int myIdx = meAgent != null ? meAgent.Index : 0;
        float2 hostPos = em.GetComponentData<LocalTransform>(host).Position.xz;
        int2 hostTile = new int2((int)math.round(hostPos.x), (int)math.round(hostPos.y));
        float2 off = FormationOffsets[myIdx % FormationOffsets.Length];
        int2 aim = hostTile + new int2((int)math.round(off.x), (int)math.round(off.y));

        int2 to = AITestControl.NearestWalkable(server, aim, skipCenter: true, out bool found);
        if (!found)
            to = AITestControl.NearestWalkable(server, hostTile, skipCenter: true, out found);
        if (!found) return false;

        AIBody.Stop(server, player, now, why, hard: true);
        AIBrain.CancelPendingChoices(why);

        ps.SetNextState(PlayerState.PlayerStateEnum.Teleporting, true);
        em.SetComponentData(player, ps);
        var ts = em.GetComponentData<PlayerState.TeleportingStateCD>(player);
        ts.targetPosition = new UnityEngine.Vector3(to.x, 0f, to.y);
        em.SetComponentData(player, ts);

        AIPlayerSpikeMod.Log($"COMBAT-COMMANDER: teleport {meAgent?.Name} ({why}) -> ({to.x},{to.y})");
        return true;
    }

    // Locks durability of worn gear and hotbar weapons/tools on this AI companion's server entity
    // at whatever value they had when equipped/first seen (anti-decay only, NO free repair exploit).
    // Only touches the AI entity's ContainedObjectsBuffer — never affects the host or X5MultiPet.
    private static void MaintainDurability(World server, Entity player, State s)
    {
        if (server == null || !server.IsCreated || player == Entity.Null) return;
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasBuffer<ContainedObjectsBuffer>(player)) return;

        var buf = em.GetBuffer<ContainedObjectsBuffer>(player, false);
        int bufLen = buf.Length;
        if (bufLen <= 0) return;

        var slots = s.ProtectedSlots;
        slots.Clear();

        // 1. Hotbar slots (0..9): weapons & tools used during combat/mining
        int hotbarEnd = math.min(10, bufLen);
        for (int i = 0; i < hotbarEnd; i++) slots.Add(i);

        // 2. Active equipment slots (helm, chest, legs, neck, rings, offhand, bag, lantern)
        if (em.HasComponent<EquipmentCD>(player))
        {
            EquipmentCD eq = em.GetComponentData<EquipmentCD>(player);
            if (em.HasBuffer<EquipmentPresetsBuffer>(player) && em.HasComponent<ActiveEquipmentPresetCD>(player))
            {
                var presets = em.GetBuffer<EquipmentPresetsBuffer>(player, true);
                int active = em.GetComponentData<ActiveEquipmentPresetCD>(player).Value;
                if (active >= 0 && active < presets.Length) eq = presets[active].equipment;
            }
            AddSlotUnique(slots, eq.helmSlotIndex, bufLen);
            AddSlotUnique(slots, eq.breastSlotIndex, bufLen);
            AddSlotUnique(slots, eq.pantsSlotIndex, bufLen);
            AddSlotUnique(slots, eq.necklaceSlotIndex, bufLen);
            AddSlotUnique(slots, eq.ring1SlotIndex, bufLen);
            AddSlotUnique(slots, eq.ring2SlotIndex, bufLen);
            AddSlotUnique(slots, eq.offHandIndex, bufLen);
            AddSlotUnique(slots, eq.bagIndex, bufLen);
            AddSlotUnique(slots, eq.lanternIndex, bufLen);
        }

        // Check each protected slot and lock durability at current value (prevent decrease only)
        for (int i = 0; i < slots.Count; i++)
        {
            int slot = slots[i];
            var entry = buf[slot];
            var od = entry.objectData;
            if (od.objectID == ObjectID.None)
            {
                s.LockedDurability.Remove(slot);
                continue;
            }

            var info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
            if (info == null || info.isStackable)
            {
                s.LockedDurability.Remove(slot);
                continue;
            }

            // Skip items that don't actually use durability (initialAmount <= 0)
            if (info.initialAmount <= 0)
            {
                s.LockedDurability.Remove(slot);
                continue;
            }

            // If this slot was recently invalidated by an async UI swap, wait until the slot contents actually
            // change (or timeout) before establishing a new durability floor — prevents locking the old item's value.
            if (s.PendingInvalidate.TryGetValue(slot, out var pend))
            {
                bool unchanged = pend.id == od.objectID && pend.variation == od.variation && pend.amount == od.amount;
                if (unchanged && UnityEngine.Time.realtimeSinceStartup < pend.expiresAt)
                    continue;
                s.PendingInvalidate.Remove(slot);
            }

            if (!s.LockedDurability.TryGetValue(slot, out var prev)
                || prev.id != od.objectID
                || prev.variation != od.variation
                || od.amount > prev.lockedAmount)
            {
                // First time seeing this item, item changed, or player manually repaired/upgraded it:
                // record its CURRENT durability as the floor (never auto-repair!).
                s.LockedDurability[slot] = (od.objectID, od.variation, od.amount);
            }
            else if (od.amount < prev.lockedAmount)
            {
                // Durability decayed while equipped/used by the AI -> restore back to locked value
                int dropped = od.amount;
                od.amount = prev.lockedAmount;
                entry.objectData = od;
                buf[slot] = entry;
                float logNow = UnityEngine.Time.realtimeSinceStartup;
                if (!s.LastRestoreLog.TryGetValue(slot, out var lr) || lr.id != od.objectID || logNow - lr.lastLogAt >= 60f)
                {
                    s.LastRestoreLog[slot] = (od.objectID, logNow);
                    AIPlayerSpikeMod.Log($"DURABILITY-LOCK restore {AIAgent.Cur?.Name} slot={slot} id={od.objectID} {dropped}->{prev.lockedAmount} pending=0");
                }
            }
        }
    }

    // Invalidates the durability lock for a specific slot when an item is swapped/equipped/moved,
    // even if the replacement item shares the same objectID and variation.
    internal static void InvalidateDurabilityLock(Entity companion, int slot)
    {
        if (companion == Entity.Null || slot < 0) return;
        foreach (var a in AIAgent.All)
        {
            if (AIPlayerSpikeMod.ServerPlayerOf(a) == companion)
            {
                RecordInvalidate(StateOf(a), companion, slot);
                return;
            }
        }
        if (AIAgent.Cur != null) RecordInvalidate(StateOf(AIAgent.Cur), companion, slot);
    }

    private static void RecordInvalidate(State s, Entity companion, int slot)
    {
        s.LockedDurability.Remove(slot);
        try
        {
            var server = Manager.ecs != null ? Manager.ecs.ServerWorld : null;
            if (server != null && server.IsCreated)
            {
                var em = server.EntityManager;
                if (em.Exists(companion) && em.HasBuffer<ContainedObjectsBuffer>(companion))
                {
                    var buf = em.GetBuffer<ContainedObjectsBuffer>(companion, true);
                    if (slot < buf.Length)
                    {
                        var od = buf[slot].objectData;
                        s.PendingInvalidate[slot] = (od.objectID, od.variation, od.amount, UnityEngine.Time.realtimeSinceStartup + 2.5f);
                        return;
                    }
                }
            }
        }
        catch { }
        s.PendingInvalidate.Remove(slot);
    }

    private static void AddSlotUnique(List<int> list, int slot, int bufLen)
    {
        if (slot < 0 || slot >= bufLen) return;
        if (!list.Contains(slot)) list.Add(slot);
    }

    private static bool IsHostRidingVehicle(EntityManager em, Entity host, out string kind)
    {
        kind = "";
        if (!em.Exists(host) || !em.HasComponent<PlayerState.PlayerStateCD>(host)) return false;
        var ps = em.GetComponentData<PlayerState.PlayerStateCD>(host);
        if (ps.HasAnyState(PlayerState.PlayerStateEnum.BoatRiding)) { kind = "boat"; return true; }
        if (ps.HasAnyState(PlayerState.PlayerStateEnum.MinecartRiding)) { kind = "minecart"; return true; }
        if (ps.HasAnyState(PlayerState.PlayerStateEnum.VehicleRiding)) { kind = "vehicle"; return true; }
        if (ps.HasAnyState(PlayerState.PlayerStateEnum.MountRiding)) { kind = "mount"; return true; }
        return false;
    }

    private static void TickEscort(World server, Entity player, Entity host, float now, State s, string rideKind)
    {
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.Exists(host) || !em.HasComponent<LocalTransform>(player) || !em.HasComponent<LocalTransform>(host))
            return;

        var meAgent = AIAgent.Cur;
        int myIdx = meAgent != null ? meAgent.Index : 0;

        if (!s.Escorting)
        {
            s.Escorting = true;
            s.EscortKind = rideKind;
            s.WanderUntil = 0f;
            s.MineAssistActive = false;
            AIPlayerSpikeMod.Log($"COMBAT-COMMANDER: escort start {meAgent?.Name} ({rideKind})");
        }

        // Stop any running walk/mine/combat skill before overriding position so physics/skills don't fight escort.
        var curSk = AIBody.PeekCurrent();
        if (curSk != null && curSk.Status == SkillStatus.Running)
            AIBody.Stop(server, player, now, "vehicle escort active", hard: true);

        var hostTr = em.GetComponentData<LocalTransform>(host);
        var myTr = em.GetComponentData<LocalTransform>(player);
        float2 off = EscortOffsets[myIdx % EscortOffsets.Length];
        float3 desiredPos = new float3(hostTr.Position.x + off.x, hostTr.Position.y, hostTr.Position.z + off.y);

        // Keep escorting companions on walkable tiles (avoid floating over pits/water or clipping into walls)
        int2 hostTile = new int2((int)math.round(hostTr.Position.x), (int)math.round(hostTr.Position.z));
        int2 desiredTile = new int2((int)math.round(desiredPos.x), (int)math.round(desiredPos.z));
        float3 targetPos = desiredPos;
        int2 safeTile = AITestControl.NearestWalkable(server, desiredTile, skipCenter: false, out bool found);
        if (!found)
            safeTile = AITestControl.NearestWalkable(server, hostTile, skipCenter: false, out found);
        if (found)
        {
            if (safeTile.x != desiredTile.x || safeTile.y != desiredTile.y)
                targetPos = new float3(safeTile.x, hostTr.Position.y, safeTile.y);
        }
        // In deep water / no walkable tile nearby, keep the offset position (desiredPos) instead of collapsing directly onto the boat.

        float dist = math.distance(myTr.Position.xz, targetPos.xz);
        // Smooth follow near the vehicle; snap immediately if far away (e.g., high-speed minecart/portal)
        if (dist > 8f)
        {
            myTr.Position = targetPos;
        }
        else if (dist > 0.05f)
        {
            float t = math.clamp(UnityEngine.Time.deltaTime * 12f, 0.05f, 1f);
            myTr.Position = math.lerp(myTr.Position, targetPos, t);
        }
        em.SetComponentData(player, myTr);

        if (em.HasComponent<PhysicsVelocity>(player))
        {
            var vel = em.GetComponentData<PhysicsVelocity>(player);
            vel.Linear = float3.zero;
            vel.Angular = float3.zero;
            em.SetComponentData(player, vel);
        }
    }

    private static void EndEscort(World server, Entity player, float now, State s)
    {
        s.Escorting = false;
        string prevKind = s.EscortKind;
        s.EscortKind = "";
        s.HasHomeAnchor = false;
        s.WanderUntil = 0f;
        s.MineAssistActive = false;
        var escSk = AIBody.PeekCurrent();
        if (escSk != null && escSk.Status == SkillStatus.Running)
            AIBody.Stop(server, player, now, "escort ended", hard: true);

        var em = server.EntityManager;
        Entity host = AIBody.HostEntity(server);
        if (host == Entity.Null || !em.Exists(host) || !em.HasComponent<LocalTransform>(host) || !em.Exists(player) || !em.HasComponent<LocalTransform>(player))
            return;

        var meAgent = AIAgent.Cur;
        int myIdx = meAgent != null ? meAgent.Index : 0;
        float3 hostPos = em.GetComponentData<LocalTransform>(host).Position;
        int2 hostTile = new int2((int)math.round(hostPos.x), (int)math.round(hostPos.z));
        float2 off = FormationOffsets[myIdx % FormationOffsets.Length];
        int2 aim = hostTile + new int2((int)math.round(off.x), (int)math.round(off.y));

        int2 to = AITestControl.NearestWalkable(server, aim, skipCenter: true, out bool found);
        if (!found)
            to = AITestControl.NearestWalkable(server, hostTile, skipCenter: true, out found);
        if (found)
        {
            var myTr = em.GetComponentData<LocalTransform>(player);
            myTr.Position = new float3(to.x, hostPos.y, to.y);
            em.SetComponentData(player, myTr);
            if (em.HasComponent<PhysicsVelocity>(player))
            {
                var vel = em.GetComponentData<PhysicsVelocity>(player);
                vel.Linear = float3.zero;
                vel.Angular = float3.zero;
                em.SetComponentData(player, vel);
            }
            AIPlayerSpikeMod.Log($"COMBAT-COMMANDER: escort end {meAgent?.Name} (from {prevKind}) -> landed ({to.x},{to.y})");
        }
    }

    // Gentle anti-overlap separation + formation spread + short idle wander.
    // Only touches ci.movementDirection when the companion is standing still and not attacking/interacting.
    internal static void ApplySpreadAndWander(World server, Entity player, float now, ref ClientInput ci)
    {
        if (server == null || !server.IsCreated || player == Entity.Null) return;
        if (StateOf(AIAgent.Cur).Escorting) return;
        // Do not fight an active MineSkill or Forage BreakSkill with anti-overlap/formation/wander vectors.
        var curSpread = AIBody.PeekCurrent();
        if (curSpread is MineSkill activeMine && activeMine.Status == SkillStatus.Running) return;
        if (StateOf(AIAgent.Cur).ForageAssistActive && curSpread is BreakSkill activeBreak && activeBreak.Status == SkillStatus.Running) return;
        if (math.lengthsq(ci.movementDirection) > 0.01f) return;
        if (ci.IsButtonStateSet(CommandInputButtonStateNames.Interact_HeldDown)
            || ci.IsButtonStateSet(CommandInputButtonStateNames.SecondInteract_HeldDown))
            return;

        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasComponent<LocalTransform>(player)) return;

        var meAgent = AIAgent.Cur;
        int myIdx = meAgent != null ? meAgent.Index : 0;
        var s = StateOf(meAgent);
        float2 me = em.GetComponentData<LocalTransform>(player).Position.xz;

        // 1. Anti-overlap separation from other online AI companions (priority 1)
        float2 sep = float2.zero;
        int nearCount = 0;
        foreach (var other in AIAgent.All)
        {
            if (other == meAgent || !AIPlayerSpikeMod.IsJoined(other)) continue;
            Entity oe = AIPlayerSpikeMod.ServerPlayerOf(other);
            if (oe == Entity.Null || !em.Exists(oe) || !em.HasComponent<LocalTransform>(oe)) continue;
            float2 op = em.GetComponentData<LocalTransform>(oe).Position.xz;
            float2 delta = me - op;
            float dist = math.length(delta);
            if (dist < 1.85f)
            {
                if (dist < 0.05f)
                {
                    // Exact same tile: deterministic radial split by companion index
                    float angle = (myIdx * 1.5707963f) + 0.4f;
                    delta = new float2(math.cos(angle), math.sin(angle));
                    dist = 1f;
                }
                sep += (delta / dist) * (1.85f - dist);
                nearCount++;
            }
        }

        // Also gently avoid standing directly on top of the host
        Entity host = AIBody.HostEntity(server);
        bool hasHost = host != Entity.Null && host != player && em.Exists(host) && em.HasComponent<LocalTransform>(host);
        float2 hostPos = hasHost ? em.GetComponentData<LocalTransform>(host).Position.xz : me;
        if (hasHost)
        {
            float2 dHost = me - hostPos;
            float distHost = math.length(dHost);
            if (distHost < 1.35f)
            {
                if (distHost < 0.05f)
                {
                    float angle = (myIdx * 1.5707963f) + 0.785398f;
                    dHost = new float2(math.cos(angle), math.sin(angle));
                    distHost = 1f;
                }
                sep += (dHost / distHost) * (1.35f - distHost);
                nearCount++;
            }
        }

        if (nearCount > 0 && math.lengthsq(sep) > 0.01f)
        {
            s.WanderUntil = 0f;
            ci.movementDirection = math.normalize(sep) * 0.75f;
            return;
        }

        // 2. Formation spread around the host while in CombatAssist and near the host
        if (s.Mode == CompanionMode.CombatAssist && hasHost)
        {
            float distToHost = math.distance(me, hostPos);
            if (distToHost < 5.5f)
            {
                float2 offset = FormationOffsets[myIdx % FormationOffsets.Length];
                float2 spot = hostPos + offset;
                float2 toSpot = spot - me;
                float spotDist = math.length(toSpot);
                if (spotDist > 1.0f && spotDist < 4.5f)
                {
                    // Avoid fighting a wall if already stuck during formation drift
                    if (s.WanderUntil <= now)
                    {
                        s.WanderUntil = now + 0.35f;
                        s.WanderDir = toSpot / spotDist;
                        s.LastWanderPos = me;
                        s.WanderStuckTimer = 0f;
                    }
                    else
                    {
                        ci.movementDirection = (toSpot / spotDist) * 0.50f;
                        return;
                    }
                }
            }
        }

        // 3. Subtle, calm idle wander so companions hold formation without fidgeting constantly
        if (!s.HasHomeAnchor)
        {
            s.HasHomeAnchor = true;
            s.HomeAnchor = me;
            s.NextWanderAt = now + 8f + myIdx * 2f;
        }
        else if (s.Mode == CompanionMode.CombatAssist && hasHost)
        {
            s.HomeAnchor = hostPos + FormationOffsets[myIdx % FormationOffsets.Length];
        }

        if (now < s.WanderUntil)
        {
            if (math.distance(me, s.LastWanderPos) < 0.02f)
            {
                s.WanderStuckTimer += UnityEngine.Time.deltaTime;
                if (s.WanderStuckTimer > 0.25f)
                {
                    // Hit a wall/obstacle: cancel this drift immediately
                    s.WanderUntil = 0f;
                    s.NextWanderAt = now + 10f + (myIdx * 1.5f);
                    return;
                }
            }
            else
            {
                s.LastWanderPos = me;
                s.WanderStuckTimer = 0f;
            }
            ci.movementDirection = s.WanderDir * 0.32f;
            return;
        }

        if (now >= s.NextWanderAt)
        {
            // Keep next short stroll tight within ~0.9 tiles of the companion's anchor spot
            float2 toAnchor = s.HomeAnchor - me;
            float2 dir;
            if (math.length(toAnchor) > 0.9f)
            {
                dir = math.normalize(toAnchor);
            }
            else
            {
                float seed = (now * 3.17f) + myIdx * 2.39f;
                dir = new float2(math.cos(seed), math.sin(seed));
            }
            s.WanderDir = dir;
            s.LastWanderPos = me;
            s.WanderStuckTimer = 0f;
            float dur = 0.20f + 0.15f * (0.5f + 0.5f * math.sin(now + myIdx * 1.7f));
            s.WanderUntil = now + dur;
            s.NextWanderAt = now + 8f + 8f * (0.5f + 0.5f * math.cos(now * 0.7f + myIdx));
            ci.movementDirection = s.WanderDir * 0.32f;
        }
    }

    // ---- Stance-Aware Mining Assist (v1.1) ----
    // When enabled for a companion:
    //  - Combat priority: pauses immediately if any live enemy is within 10 tiles of the companion or host.
    //  - Host detection: activates when the host is holding a mining tool (MiningPick / Sledge / DrillTool / Shovel).
    //  - Target priority: natural ore/wall directly in front of the host first, then closest natural ore/wall within 7 tiles.
    //  - Strict safe filter: refuses all player base structures via TunnelSkill.IsBaseStructureId and protected edge walls.
    // True while this agent's Mining Assist or Forage Assist owns a live running skill (Follow/Wait should yield).
    internal static bool IsAssistOwningSkill(AIAgent a = null)
    {
        var ag = a ?? AIAgent.Cur;
        if (ag == null) return false;
        var s = StateOf(ag);
        bool ownsMine = s.MiningAssist && s.MineAssistActive;
        bool ownsForage = s.ForageAssist && s.ForageAssistActive;
        if (!ownsMine && !ownsForage) return false;
        using (AIAgent.Enter(ag))
        {
            var cur = AIBody.PeekCurrent();
            if (cur == null || cur.Status != SkillStatus.Running) return false;
            return (ownsMine && cur is MineSkill) || (ownsForage && cur is BreakSkill);
        }
    }

    internal static bool IsMiningAssistOwningSkill(AIAgent a = null) => IsAssistOwningSkill(a);

    // Collects live reserved target & stand tiles from OTHER online companions currently running Mining Assist.
    // Zero ghost reservations: requires IsJoined && MineAssistActive && current skill is a Running MineSkill.
    private static void CollectLiveReservations(AIAgent meAgent, HashSet<int2> reservedTargets, HashSet<int2> reservedStands)
    {
        reservedTargets.Clear();
        reservedStands.Clear();
        foreach (var other in AIAgent.All)
        {
            if (other == meAgent || !AIPlayerSpikeMod.IsJoined(other)) continue;
            var os = StateOf(other);
            if (!os.MineAssistActive) continue;
            using (AIAgent.Enter(other))
            {
                if (AIBody.PeekCurrent() is MineSkill ms && ms.Status == SkillStatus.Running)
                {
                    reservedTargets.Add(ms.TargetTile);
                    reservedStands.Add(ms.StandTile);
                }
            }
        }
    }

    private static bool TryTickMiningAssist(World server, Entity player, Entity host, float now, State s)
    {
        if (server == null || !server.IsCreated || player == Entity.Null || host == Entity.Null) return false;
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.Exists(host) || !em.HasComponent<LocalTransform>(player) || !em.HasComponent<LocalTransform>(host))
            return false;

        var meAgent = AIAgent.Cur;
        int myIdx = meAgent != null ? meAgent.Index : 0;
        float2 mePos = em.GetComponentData<LocalTransform>(player).Position.xz;
        float2 hostPos = em.GetComponentData<LocalTransform>(host).Position.xz;
        float hostDist = math.distance(mePos, hostPos);

        // Track host movement speed so we don't detour to mine while the host is sprinting past walls.
        if (s.LastHostSampleAt > 0f)
        {
            float dt = now - s.LastHostSampleAt;
            if (dt > 0.05f)
            {
                float inst = math.distance(hostPos, s.LastHostPosForMine) / dt;
                s.HostMoveSpeedForMine = math.lerp(s.HostMoveSpeedForMine, inst, 0.45f);
                s.LastHostPosForMine = hostPos;
                s.LastHostSampleAt = now;
            }
        }
        else
        {
            s.LastHostPosForMine = hostPos;
            s.LastHostSampleAt = now;
            s.HostMoveSpeedForMine = 0f;
        }

        // 1. Combat priority: if any live enemy is nearby, immediately cancel Mining Assist and resume CombatAssist.
        if (HasNearbyEnemy(em, player, mePos, hostPos, 10f))
        {
            if (s.MineAssistActive && AIBody.PeekCurrent() is MineSkill)
                AIBody.Stop(server, player, now, "mining assist paused: enemy nearby", hard: true);
            s.MineAssistActive = false;
            return false;
        }

        // 1b. Leash distance: if host moved > 8.5 tiles away, immediately cancel mining so AI catches up.
        if (hostDist > 8.5f)
        {
            if (s.MineAssistActive && AIBody.PeekCurrent() is MineSkill)
                AIBody.Stop(server, player, now, "mining assist paused: host moved away (leash)", hard: true);
            s.MineAssistActive = false;
            return false;
        }

        // Throttle target scanning
        if (now < s.NextMineCheckAt) return s.MineAssistActive;
        s.NextMineCheckAt = now + 0.8f;

        // Best mining power across hotbar AND bag (not just currently held item)
        int plannedDmg = AITunnel.PlannedDamage(server, player, out _, out string dmgNote);
        bool unknownBonus = !string.IsNullOrEmpty(dmgNote) && dmgNote.Contains("보너스 모름");
        var placedWall = AIWayLayer.PlacedWallCloser(server, player);

        // 2. If already mining a valid tile, keep going; if it ended/cleared (AIBody.EndSkill sets Current=null)
        // while the wall is still standing, blacklist that tile for 15s.
        var curSkill = AIBody.PeekCurrent();
        // Let an in-progress Forage BreakSkill finish (~0.8-1.5s) instead of cancelling it with MineSkill.
        if (s.ForageAssistActive && curSkill is BreakSkill && curSkill.Status == SkillStatus.Running)
            return false;
        if (s.MineAssistActive)
        {
            if (curSkill is MineSkill && curSkill.Status == SkillStatus.Running)
                return true;
            if (IsNaturalMineableWall(server, new AITileReader(server), s.MineAssistTarget, placedWall, out _, out _))
                s.FailedMineCooldowns[s.MineAssistTarget] = now + 15f;
            s.MineAssistActive = false;
        }

        // Don't pull AI away to mine behind the host when catching up (> 6 tiles).
        if (hostDist > 6.0f) return false;

        // 2b. AI must carry an unbroken mining tool of its own — NEVER spawn bare-hand MineSkill!
        if (!TunnelSkill.HasAnyMiningTool(server, player))
            return false;

        // Prune expired failed-tile cooldowns
        if (s.FailedMineCooldowns.Count > 0)
        {
            var expired = new List<int2>();
            foreach (var kv in s.FailedMineCooldowns)
                if (now >= kv.Value) expired.Add(kv.Key);
            for (int i = 0; i < expired.Count; i++) s.FailedMineCooldowns.Remove(expired[i]);
        }

        // 3. Smart trigger: host must hold a mining tool AND not be sprinting fast (> 4.2 tiles/s)
        // unless directly facing a mineable wall within 2 tiles.
        if (!IsHoldingMiningTool(em, host))
        {
            s.MineAssistActive = false;
            return false;
        }

        var tr = new AITileReader(server);
        int2 hostTile = new int2((int)math.round(hostPos.x), (int)math.round(hostPos.y));
        bool hostFacingWall = false;
        if (em.HasComponent<LocalTransform>(host))
        {
            float3 fwd0 = math.forward(em.GetComponentData<LocalTransform>(host).Rotation);
            int2 dir0 = new int2((int)math.round(fwd0.x), (int)math.round(fwd0.z));
            if (dir0.x != 0 || dir0.y != 0)
            {
                for (int step = 1; step <= 2; step++)
                {
                    if (IsNaturalMineableWall(server, tr, hostTile + dir0 * step, placedWall, out _, out int fRed)
                        && (plannedDmg > fRed || unknownBonus))
                    { hostFacingWall = true; break; }
                }
            }
        }
        if (s.HostMoveSpeedForMine > 4.2f && !hostFacingWall)
            return false;

        // Live team reservation check (zero ghost locks)
        var reservedTargets = new HashSet<int2>();
        var reservedStands = new HashSet<int2>();
        CollectLiveReservations(meAgent, reservedTargets, reservedStands);

        // 4. Sector-weighted target selection using FormationOffsets so the 4 companions split up naturally
        float2 mySector = FormationOffsets[myIdx % FormationOffsets.Length];
        float2 mySectorDir = math.normalizesafe(mySector, new float2(1f, 0f));

        bool found = false;
        int2 bestTile = hostTile;
        bool bestIsOre = false;
        float bestScore = float.MaxValue;

        const int radius = 7;
        for (int dx = -radius; dx <= radius; dx++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                int d2 = dx * dx + dy * dy;
                if (d2 > radius * radius || d2 == 0) continue;
                int2 p = new int2(hostTile.x + dx, hostTile.y + dy);
                if (s.FailedMineCooldowns.ContainsKey(p)) continue;
                if (reservedTargets.Contains(p)) continue;
                if (!IsNaturalMineableWall(server, tr, p, placedWall, out bool isOre, out int wallRed)) continue;
                if (plannedDmg <= wallRed && !unknownBonus) continue;
                if (!HasUnreservedWalkableStand(tr, p, reservedStands)) continue;

                float2 relFromHost = new float2(dx, dy);
                float distFromMe = math.distance(mePos, new float2(p.x, p.y));
                float align = math.dot(math.normalizesafe(relFromHost, float2.zero), mySectorDir); // -1..+1
                // Prefer: natural ore nodes, closer to this AI, and aligned with this AI's formation sector.
                float score = (isOre ? 0f : 18f) + distFromMe * 1.4f + (1f - align) * 4.5f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestTile = p;
                    bestIsOre = isOre;
                    found = true;
                }
            }
        }

        if (!found)
        {
            s.MineAssistActive = false;
            return false;
        }

        // Only take over if not actively running CombatScriptSkill or EatSkill (never interrupt chewing food!)
        if ((curSkill is CombatScriptSkill || curSkill is EatSkill) && curSkill.Status == SkillStatus.Running)
            return false;

        s.MineAssistActive = true;
        s.MineAssistTarget = bestTile;
        // Enable NoPickupWait so companions chain-mine continuously instead of standing 3s per block.
        AIBody.StartSkill(server, player, new MineSkill(bestTile, bestIsOre) { NoPickupWait = true }, now);
        var started = AIBody.PeekCurrent();
        if (started == null || started.Status == SkillStatus.Failed)
        {
            s.FailedMineCooldowns[bestTile] = now + 15f;
            s.MineAssistActive = false;
            return false;
        }
        return true;
    }

    private static bool HasUnreservedWalkableStand(AITileReader tr, int2 p, HashSet<int2> reservedStands)
    {
        int2[] dirs = { new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1) };
        for (int i = 0; i < dirs.Length; i++)
        {
            int2 adjPos = p + dirs[i];
            if (reservedStands.Contains(adjPos)) continue;
            try
            {
                tr.Read(adjPos, out var adj);
                if (!adj.HasWall && !adj.HasFence && !adj.HasWater && !adj.HasRoot)
                    return true;
            }
            catch { }
        }
        return false;
    }

    private static bool HasNearbyEnemy(EntityManager em, Entity player, float2 mePos, float2 hostPos, float range)
    {
        float r2 = range * range;
        using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<EnemyCD>(), ComponentType.ReadOnly<HealthCD>(), ComponentType.ReadOnly<LocalTransform>()))
        using (var ents = q.ToEntityArray(Unity.Collections.Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                var e = ents[i];
                if (!em.Exists(e) || em.HasComponent<Disabled>(e)) continue;
                if (em.GetComponentData<HealthCD>(e).health <= 0) continue;
                if (!AIEnemyFilter.IsHostileEnemy(em, e, player)) continue;
                float2 p = em.GetComponentData<LocalTransform>(e).Position.xz;
                if (math.distancesq(p, mePos) <= r2 || math.distancesq(p, hostPos) <= r2)
                    return true;
            }
        }
        return false;
    }

    private static bool IsHoldingMiningTool(EntityManager em, Entity entity)
    {
        if (!em.HasComponent<EquippedObjectCD>(entity) || !em.HasBuffer<ContainedObjectsBuffer>(entity)) return false;
        int slot = em.GetComponentData<EquippedObjectCD>(entity).equippedSlotIndex;
        var buf = em.GetBuffer<ContainedObjectsBuffer>(entity, true);
        if (slot < 0 || slot >= buf.Length) return false;
        var od = buf[slot].objectData;
        if (od.objectID == ObjectID.None) return false;
        var info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
        if (info == null) return false;
        var ot = info.objectType;
        return ot == ObjectType.MiningPick || ot == ObjectType.Sledge || ot == ObjectType.DrillTool || ot == ObjectType.Shovel;
    }

    private static bool HasWalkableAdjacentTile(AITileReader tr, int2 p)
    {
        int2[] dirs = { new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1) };
        for (int i = 0; i < dirs.Length; i++)
        {
            try
            {
                tr.Read(p + dirs[i], out var adj);
                if (!adj.HasWall && !adj.HasFence && !adj.HasWater && !adj.HasRoot)
                    return true;
            }
            catch { }
        }
        return false;
    }

    // ---- Auto-Forage Assist (wild ripe plants & ground food ONLY; 4-layer farm/base/rare safety filter) ----
    private static void CollectLiveForageReservations(AIAgent meAgent, HashSet<Entity> reservedEnts, HashSet<int2> reservedTiles)
    {
        reservedEnts.Clear();
        reservedTiles.Clear();
        foreach (var other in AIAgent.All)
        {
            if (other == meAgent || !AIPlayerSpikeMod.IsJoined(other)) continue;
            var os = StateOf(other);
            if (!os.ForageAssistActive) continue;
            using (AIAgent.Enter(other))
            {
                if (AIBody.PeekCurrent() is BreakSkill bs && bs.Status == SkillStatus.Running)
                {
                    reservedEnts.Add(bs.TargetEntity);
                    reservedTiles.Add(os.ForageTargetTile);
                }
            }
        }
    }

    private static bool TryTickForageAssist(World server, Entity player, Entity host, float now, State s)
    {
        if (server == null || !server.IsCreated || player == Entity.Null || host == Entity.Null) return false;
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.Exists(host) || !em.HasComponent<LocalTransform>(player) || !em.HasComponent<LocalTransform>(host))
            return false;

        var meAgent = AIAgent.Cur;
        int myIdx = meAgent != null ? meAgent.Index : 0;
        float2 mePos = em.GetComponentData<LocalTransform>(player).Position.xz;
        float2 hostPos = em.GetComponentData<LocalTransform>(host).Position.xz;
        float hostDist = math.distance(mePos, hostPos);

        // Track host speed (same lightweight estimator as Mining Assist)
        if (s.LastHostSampleAt > 0f)
        {
            float dt = now - s.LastHostSampleAt;
            if (dt > 0.05f)
            {
                float inst = math.distance(hostPos, s.LastHostPosForMine) / dt;
                s.HostMoveSpeedForMine = math.lerp(s.HostMoveSpeedForMine, inst, 0.45f);
                s.LastHostPosForMine = hostPos;
                s.LastHostSampleAt = now;
            }
        }
        else
        {
            s.LastHostPosForMine = hostPos;
            s.LastHostSampleAt = now;
            s.HostMoveSpeedForMine = 0f;
        }

        // Priority 1: Combat — immediately cancel foraging if a live hostile enemy is within 10 tiles.
        if (HasNearbyEnemy(em, player, mePos, hostPos, 10f))
        {
            if (s.ForageAssistActive && AIBody.PeekCurrent() is BreakSkill)
                AIBody.Stop(server, player, now, "forage assist paused: enemy nearby", hard: true);
            s.ForageAssistActive = false;
            return false;
        }

        // Priority 2: Leash distance — cancel foraging if host moved > 8.5 tiles away.
        if (hostDist > 8.5f)
        {
            if (s.ForageAssistActive && AIBody.PeekCurrent() is BreakSkill)
                AIBody.Stop(server, player, now, "forage assist paused: host moved away (leash)", hard: true);
            s.ForageAssistActive = false;
            return false;
        }

        // Never interrupt CombatScriptSkill or EatSkill!
        var curSkill = AIBody.PeekCurrent();
        if ((curSkill is CombatScriptSkill || curSkill is EatSkill) && curSkill.Status == SkillStatus.Running)
            return false;

        // Throttle scanning
        if (now < s.NextForageCheckAt) return s.ForageAssistActive;
        s.NextForageCheckAt = now + 0.9f;

        if (s.ForageAssistActive)
        {
            if (curSkill is BreakSkill && curSkill.Status == SkillStatus.Running)
                return true;
            // AIBody.EndSkill clears Current=null on failure: if the target entity is still alive, blacklist it for 15s.
            if (IsForageEntityAlive(em, s.ForageTargetEntity))
                s.FailedForageCooldowns[s.ForageTargetEntity] = now + 15f;
            s.ForageAssistActive = false;
        }

        // Don't pull AI back when catching up (> 6 tiles) or when host is sprinting past (> 4.5 tiles/s)
        if (hostDist > 6.0f || s.HostMoveSpeedForMine > 4.5f)
            return false;

        // Prune expired failed-entity cooldowns
        if (s.FailedForageCooldowns.Count > 0)
        {
            var expired = new List<Entity>();
            foreach (var kv in s.FailedForageCooldowns)
                if (now >= kv.Value || !em.Exists(kv.Key)) expired.Add(kv.Key);
            for (int i = 0; i < expired.Count; i++) s.FailedForageCooldowns.Remove(expired[i]);
        }

        var reservedEnts = new HashSet<Entity>();
        var reservedTiles = new HashSet<int2>();
        CollectLiveForageReservations(meAgent, reservedEnts, reservedTiles);

        var tr = new AITileReader(server);
        float2 mySectorDir = math.normalizesafe(FormationOffsets[myIdx % FormationOffsets.Length], new float2(1f, 0f));

        Entity bestEnt = Entity.Null;
        int2 bestTile = default;
        float bestScore = float.MaxValue;
        const float scanRange = 7.5f;
        float scanR2 = scanRange * scanRange;

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<ObjectDataCD>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.ReadOnly<HealthCD>(),
            ComponentType.Exclude<PlayerGhost>(),
            ComponentType.Exclude<EnemyCD>(),
            ComponentType.Exclude<PickUpItemCD>(),
            ComponentType.Exclude<TileCD>(),
            ComponentType.Exclude<PlayerGraveCD>(),
            ComponentType.Exclude<CanCraftObjectsBuffer>()))
        using (var ents = q.ToEntityArray(Unity.Collections.Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (!IsForageEntityAlive(em, e)) continue;
                if (reservedEnts.Contains(e) || s.FailedForageCooldowns.ContainsKey(e)) continue;

                float3 pos3 = em.GetComponentData<LocalTransform>(e).Position;
                float2 p = pos3.xz;
                if (math.distancesq(p, hostPos) > scanR2 && math.distancesq(p, mePos) > scanR2) continue;
                if (!AIVision.CanSee(new float3(mePos.x, 0f, mePos.y), p)) continue;

                int2 tile = new int2((int)math.round(p.x), (int)math.round(p.y));
                if (reservedTiles.Contains(tile)) continue;

                var od = em.GetComponentData<ObjectDataCD>(e);
                if (od.objectID == ObjectID.None) continue;

                // Layer 1: Never touch rare / tell-only objects (Giant Mushroom, etc.)
                if (AIRareKinds.TellOnly(od.objectID)) continue;

                // Check ripe edible food source & non-hurting
                var fs = AIFoodSource.Of(server, e, od.objectID);
                if (fs.food == ObjectID.None || (fs.plant && !fs.ripe)) continue;
                if (AICombatArms.Hurts(server, fs.food, 0)) continue;

                // Layer 2: Never touch player-tilled or watered farmland crops
                if (AIFarmPlotBook.FieldCrop(server, e) || AIFarm.IsDug(tr, tile) || AIFarm.IsWatered(tr, tile)) continue;

                // Layer 3: Never touch base areas, farm plot book tiles, or protected walls
                if (AIFarmPlotBook.Has(tile) || AIFarmPlotBook.BaseAt(tile) >= 0 || AIEdge.IsProtectedWall(tile)) continue;

                // Layer 4: Never touch player-placed base structures or crafted prefabs
                if (TunnelSkill.IsBaseStructureId(od.objectID)) continue;
                var info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
                if (info != null && info.objectType == ObjectType.PlaceablePrefab) continue;
                if (AIWallData.TryGet(server, tr.Top(tile).tileset, out _, out _, out ObjectID floorObj)
                    && floorObj != ObjectID.None && TunnelSkill.IsBaseStructureId(floorObj))
                    continue;

                // Bag room check (don't smash food onto the ground when full)
                if (!AIBody.BagHasRoomFor(server, player, fs.food)) continue;

                float distMe = math.distance(mePos, p);
                if (distMe > 7.5f) continue;
                float2 relHost = p - hostPos;
                float align = math.dot(math.normalizesafe(relHost, float2.zero), mySectorDir);
                float score = distMe * 1.3f + (1f - align) * 3.5f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestEnt = e;
                    bestTile = tile;
                }
            }
        }

        if (bestEnt == Entity.Null)
        {
            s.ForageAssistActive = false;
            return false;
        }

        s.ForageAssistActive = true;
        s.ForageTargetEntity = bestEnt;
        s.ForageTargetTile = bestTile;
        AIBody.StartSkill(server, player, new BreakSkill(bestEnt), now);
        var started = AIBody.PeekCurrent();
        if (started == null || started.Status == SkillStatus.Failed)
        {
            s.FailedForageCooldowns[bestEnt] = now + 15f;
            s.ForageAssistActive = false;
            return false;
        }
        return true;
    }

    // Matches BreakSkill.Alive: skips disabled, destroyed-pending-despawn, or dead entities.
    private static bool IsForageEntityAlive(EntityManager em, Entity e)
    {
        if (e == Entity.Null || !em.Exists(e)) return false;
        if (em.HasComponent<Disabled>(e)) return false;
        if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) return false;
        if (em.HasComponent<HealthCD>(e) && em.GetComponentData<HealthCD>(e).health <= 0) return false;
        return true;
    }

    private static bool IsNaturalMineableWall(World server, AITileReader tr, int2 p, Func<int2, ObjectID, bool> placedWall, out bool isOre, out int wallRed)
    {
        isOre = false;
        wallRed = 0;
        try
        {
            if (AIEdge.IsProtectedWall(p)) return false;
            tr.Read(p, out var cl);
            if (!cl.HasWall || cl.HasFence || cl.HasImmune) return false;
            isOre = cl.HasOre;
            // Convert tileset -> ObjectID & damage reduction through AIWallData.TryGet (never cast tileset directly to ObjectID).
            if (AIWallData.TryGet(server, cl.Wall.tileset, out _, out int red, out ObjectID wallObj))
            {
                wallRed = red;
                if (wallObj != ObjectID.None)
                {
                    if (TunnelSkill.IsBaseStructureId(wallObj)) return false;
                    if (placedWall != null && placedWall(p, wallObj)) return false;
                }
            }
            return true;
        }
        catch { return false; }
    }
}
