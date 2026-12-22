// AIMobilityAssist — Cavalry Auto-Mount (saddled cattle squad) & Hookshot Assist (gap/water crossing).
// Workshop-safe 100%: zero System.Reflection, zero Harmony runtime calls, zero Host entity mutations.
// Uses real Core Keeper 1.3.1.3 ECS components: MountCD, EquippedSaddleCD, PlayerState.PlayerStateCD,
// ObjectID.GrapplingHook / StrongGrapplingHook, and CommandInputButtonStateNames.
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

internal static class AIMobilityAssist
{
    private const float MountScanRadius = 6.5f;
    private const float MountInteractDist = 1.75f;
    private const float MountTimeoutSecs = 4.5f;
    private const float MountPressCooldown = 0.45f;
    private const float DismountPressCooldown = 0.40f;
    private const float PostDismountSafeSecs = 0.50f;
    private const float FormationRadius = 2.6f;

    private const float HookMinHostDist = 4.5f;
    private const float HookMaxHostDist = 14.0f;
    private const float HookCooldownSecs = 3.0f;
    private const float HookFireDuration = 0.55f;

    private sealed class State
    {
        // Mount state (65ms press-hold covers a full 20Hz ServerTick)
        public bool SeekingMount;
        public Entity TargetMount;
        public float SeekStartedAt;
        public float NextMountPressAt;
        public float MountPressUntil;
        public float2 MoveGoalDir;
        public float2 AimWorldPoint;
        public bool HasMoveGoal;
        public bool HasAimPoint;
        public bool WasRiding;

        // Dismount & post-dismount safety
        public float DismountPressUntil;
        public float NextDismountPressAt;
        public float BlockAttackUntil;

        // Hookshot state
        public bool HookActive;
        public float HookPressUntil;
        public float HookUntil;
        public float NextHookAllowedAt;
        public float2 HookTargetWorld;
        public float2 HookDir;
    }

    private static readonly Dictionary<string, State> States = new Dictionary<string, State>(4);
    private static readonly Dictionary<string, Entity> ReservedMounts = new Dictionary<string, Entity>(4);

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

    internal static void Reset(AIAgent a)
    {
        if (a == null) return;
        var s = StateOf(a);
        s.SeekingMount = false;
        s.TargetMount = Entity.Null;
        s.MountPressUntil = 0f;
        s.DismountPressUntil = 0f;
        s.HasMoveGoal = false;
        s.HasAimPoint = false;
        s.HookActive = false;
        s.HookPressUntil = 0f;
        s.WasRiding = false;
        ReservedMounts.Remove(a.Id);
    }

    internal static bool IsRidingMount(EntityManager em, Entity player)
    {
        if (player == Entity.Null || !em.Exists(player) || !em.HasComponent<PlayerState.PlayerStateCD>(player))
            return false;
        return em.GetComponentData<PlayerState.PlayerStateCD>(player).HasAnyState(PlayerState.PlayerStateEnum.MountRiding);
    }

    internal static bool IsHookshotItem(ObjectID id)
    {
        return id == ObjectID.GrapplingHook || id == ObjectID.StrongGrapplingHook;
    }

    private static float GetHookMaxRange(ObjectID id)
    {
        return id == ObjectID.StrongGrapplingHook ? 9.0f : 7.0f;
    }

    private static bool IsMountOccupiedByAnyPlayer(EntityManager em, Entity mount, float3 mountPos, Entity ignorePlayer)
    {
        using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<PlayerGhost>(), ComponentType.ReadOnly<LocalTransform>(), ComponentType.ReadOnly<PlayerState.PlayerStateCD>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity p = ents[i];
                if (p == ignorePlayer) continue;
                var ps = em.GetComponentData<PlayerState.PlayerStateCD>(p);
                if (!ps.HasAnyState(PlayerState.PlayerStateEnum.MountRiding)) continue;
                float3 pPos = em.GetComponentData<LocalTransform>(p).Position;
                if (math.distance(pPos.xz, mountPos.xz) <= 1.25f)
                    return true;
            }
        }
        return false;
    }

    private static bool IsReservedByOtherAi(string myId, Entity mount)
    {
        foreach (var kv in ReservedMounts)
        {
            if (kv.Key != myId && kv.Value == mount)
                return true;
        }
        return false;
    }

    private static Entity FindNearestAvailableMount(EntityManager em, AIAgent me, Entity player, float2 myPos, float2 hostPos)
    {
        Entity best = Entity.Null;
        float bestDist = MountScanRadius;

        using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<MountCD>(), ComponentType.ReadOnly<EquippedSaddleCD>(), ComponentType.ReadOnly<LocalTransform>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity m = ents[i];
                if (!em.Exists(m)) continue;
                var saddle = em.GetComponentData<EquippedSaddleCD>(m);
                if (saddle.objectID == ObjectID.None) continue;
                if (IsReservedByOtherAi(me.Id, m)) continue;

                float3 mPos = em.GetComponentData<LocalTransform>(m).Position;
                if (IsMountOccupiedByAnyPlayer(em, m, mPos, player)) continue;

                float dAi = math.distance(myPos, mPos.xz);
                float dHost = math.distance(hostPos, mPos.xz);
                if (dAi > MountScanRadius && dHost > MountScanRadius) continue;

                if (dAi < bestDist)
                {
                    bestDist = dAi;
                    best = m;
                }
            }
        }
        return best;
    }

    // Returns true when this companion is either already riding a mount OR actively running to mount an available one.
    // Returns false when no free saddled mount is nearby (or timeout expired) so AICombatCommander falls back to TickEscort.
    internal static bool TryHandleMountSquad(World server, Entity player, Entity host, float now)
    {
        var me = AIAgent.Cur;
        if (me == null || server == null || !server.IsCreated || player == Entity.Null || host == Entity.Null)
            return false;
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.Exists(host) || !em.HasComponent<LocalTransform>(player) || !em.HasComponent<LocalTransform>(host))
            return false;

        var s = StateOf(me);
        s.HasMoveGoal = false;
        s.HasAimPoint = false;

        float2 myPos = em.GetComponentData<LocalTransform>(player).Position.xz;
        float2 hostPos = em.GetComponentData<LocalTransform>(host).Position.xz;

        // 1. Already riding a mount -> ride in wide cavalry formation behind host!
        if (IsRidingMount(em, player))
        {
            if (!s.WasRiding)
            {
                s.WasRiding = true;
                AIBanter.NotifyMount(me);
            }
            s.SeekingMount = false;
            s.TargetMount = Entity.Null;
            s.MountPressUntil = 0f;
            ReservedMounts.Remove(me.Id);

            // Wide formation slot around host so large Orex mounts never collide/stack
            float angle = math.radians(135f + me.Index * 55f);
            float2 target = hostPos + new float2(math.cos(angle), math.sin(angle)) * FormationRadius;
            float2 delta = target - myPos;
            float dist = math.length(delta);
            if (dist > 0.85f)
            {
                s.MoveGoalDir = delta / dist;
                s.HasMoveGoal = true;
            }
            return true;
        }

        // 2. Not riding yet: try to find or continue approaching an unoccupied saddled mount
        if (s.SeekingMount && now - s.SeekStartedAt > MountTimeoutSecs)
        {
            s.SeekingMount = false;
            s.TargetMount = Entity.Null;
            ReservedMounts.Remove(me.Id);
            return false; // Fallback to TickEscort
        }

        if (s.TargetMount == Entity.Null || !em.Exists(s.TargetMount) || !em.HasComponent<EquippedSaddleCD>(s.TargetMount))
        {
            s.TargetMount = FindNearestAvailableMount(em, me, player, myPos, hostPos);
            if (s.TargetMount == Entity.Null)
            {
                s.SeekingMount = false;
                ReservedMounts.Remove(me.Id);
                return false; // No free mount nearby -> fallback to TickEscort
            }
            s.SeekingMount = true;
            s.SeekStartedAt = now;
            ReservedMounts[me.Id] = s.TargetMount;
        }
        else
        {
            float3 mCheckPos = em.GetComponentData<LocalTransform>(s.TargetMount).Position;
            if (IsMountOccupiedByAnyPlayer(em, s.TargetMount, mCheckPos, player))
            {
                s.TargetMount = Entity.Null;
                ReservedMounts.Remove(me.Id);
                s.SeekingMount = false;
                return false;
            }
        }

        float2 mPos = em.GetComponentData<LocalTransform>(s.TargetMount).Position.xz;
        float2 toMount = mPos - myPos;
        float d = math.length(toMount);

        if (d > MountInteractDist)
        {
            s.MoveGoalDir = toMount / math.max(d, 0.001f);
            s.HasMoveGoal = true;
        }
        else
        {
            s.AimWorldPoint = mPos;
            s.HasAimPoint = true;
            if (now >= s.NextMountPressAt)
            {
                s.MountPressUntil = now + 0.065f;
                s.NextMountPressAt = now + MountPressCooldown;
            }
        }
        return true;
    }

    // Automatically dismounts when host is no longer riding, or on Idle/Recall.
    // Returns true while actively dismounting.
    internal static bool TryHandleAutoDismount(World server, Entity player, float now)
    {
        var me = AIAgent.Cur;
        if (me == null || server == null || !server.IsCreated || player == Entity.Null)
            return false;
        var em = server.EntityManager;
        if (!em.Exists(player)) return false;

        var s = StateOf(me);
        s.SeekingMount = false;
        s.TargetMount = Entity.Null;
        s.MountPressUntil = 0f;
        ReservedMounts.Remove(me.Id);

        if (!IsRidingMount(em, player))
        {
            s.WasRiding = false;
            if (s.DismountPressUntil > 0f)
            {
                s.DismountPressUntil = 0f;
                s.BlockAttackUntil = now + PostDismountSafeSecs;
            }
            return false;
        }

        s.HasMoveGoal = false;
        s.HasAimPoint = false;
        if (now >= s.NextDismountPressAt)
        {
            s.DismountPressUntil = now + 0.065f;
            s.NextDismountPressAt = now + DismountPressCooldown;
            s.BlockAttackUntil = now + PostDismountSafeSecs;
        }
        return true;
    }

    // Auto Hookshot Assist: fires offhand GrapplingHook / StrongGrapplingHook across gaps or water toward host.
    // 4-layer safety: clear trajectory, walkable landing tile adjacent to target wall, closer to host, per-agent cooldown.
    internal static void TickHookshot(World server, Entity player, float now)
    {
        var me = AIAgent.Cur;
        if (me == null || server == null || !server.IsCreated || player == Entity.Null)
            return;
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasComponent<LocalTransform>(player)) return;

        var s = StateOf(me);
        if (s.HookActive)
        {
            if (now >= s.HookUntil) { s.HookActive = false; s.HookPressUntil = 0f; }
            return;
        }
        if (now < s.NextHookAllowedAt) return;
        if (IsRidingMount(em, player)) return;

        // Read offHandIndex from the active equipment preset (matches MaintainDurability)
        if (!em.HasComponent<EquipmentCD>(player) || !em.HasBuffer<ContainedObjectsBuffer>(player)) return;
        EquipmentCD eq = em.GetComponentData<EquipmentCD>(player);
        if (em.HasBuffer<EquipmentPresetsBuffer>(player) && em.HasComponent<ActiveEquipmentPresetCD>(player))
        {
            var presets = em.GetBuffer<EquipmentPresetsBuffer>(player, true);
            int active = em.GetComponentData<ActiveEquipmentPresetCD>(player).Value;
            if (active >= 0 && active < presets.Length) eq = presets[active].equipment;
        }
        int offIdx = eq.offHandIndex;
        var buf = em.GetBuffer<ContainedObjectsBuffer>(player, true);
        if (offIdx < 0 || offIdx >= buf.Length) return;
        ObjectID offId = buf[offIdx].objectID;
        if (!IsHookshotItem(offId)) return;

        Entity host = AIBody.HostEntity(server);
        if (host == Entity.Null || host == player || !em.Exists(host) || !em.HasComponent<LocalTransform>(host)) return;

        float2 aiPos = em.GetComponentData<LocalTransform>(player).Position.xz;
        float2 hostPos = em.GetComponentData<LocalTransform>(host).Position.xz;
        float hostDist = math.distance(aiPos, hostPos);
        if (hostDist < HookMinHostDist || hostDist > HookMaxHostDist) return;

        var tr = new AITileReader(em);
        if (!tr.Ok) return;

        // Require at least 2 unwalkable non-wall gap/water tiles between AI and Host
        int gapCount = 0;
        int steps = Mathf.Clamp(Mathf.CeilToInt(hostDist), 2, 16);
        for (int i = 1; i < steps; i++)
        {
            float2 sample = math.lerp(aiPos, hostPos, i / (float)steps);
            tr.Read(new int2(Mathf.FloorToInt(sample.x), Mathf.FloorToInt(sample.y)), out var gc);
            if (!gc.Walkable && !gc.HasWall) gapCount++;
        }
        if (gapCount < 2) return;

        // Search solid wall tiles within hookshot range that have a safe walkable landing tile closer to Host
        float maxRange = GetHookMaxRange(offId);
        int rangeInt = Mathf.CeilToInt(maxRange);
        int cx = Mathf.FloorToInt(aiPos.x);
        int cz = Mathf.FloorToInt(aiPos.y);

        bool found = false;
        float bestScore = float.MaxValue;
        float2 bestWall = default;

        for (int dz = -rangeInt; dz <= rangeInt; dz++)
        {
            for (int dx = -rangeInt; dx <= rangeInt; dx++)
            {
                int wx = cx + dx;
                int wz = cz + dz;
                float2 wCenter = new float2(wx + 0.5f, wz + 0.5f);
                float dWall = math.distance(aiPos, wCenter);
                if (dWall < 3.0f || dWall > maxRange) continue;
                tr.Read(new int2(wx, wz), out var wc);
                if (!wc.HasWall) continue;

                // Landing tile = step back 1 tile toward AI from wall center
                float2 dirToWall = (wCenter - aiPos) / dWall;
                int lx = Mathf.FloorToInt(wCenter.x - dirToWall.x * 1.0f);
                int lz = Mathf.FloorToInt(wCenter.y - dirToWall.y * 1.0f);
                if (!tr.Walkable(new int2(lx, lz))) continue;

                float landingDistToHost = math.distance(new float2(lx + 0.5f, lz + 0.5f), hostPos);
                if (landingDistToHost >= hostDist - 2.0f) continue;

                // Verify clear trajectory (no blocking walls between AI and target wall)
                bool blocked = false;
                int raySteps = Mathf.CeilToInt(dWall * 2f);
                for (int r = 1; r < raySteps - 1; r++)
                {
                    float2 rp = math.lerp(aiPos, wCenter, r / (float)raySteps);
                    int rx = Mathf.FloorToInt(rp.x);
                    int rz = Mathf.FloorToInt(rp.y);
                    if (rx == wx && rz == wz) break;
                    tr.Read(new int2(rx, rz), out var rc);
                    if (rc.HasWall) { blocked = true; break; }
                }
                if (blocked) continue;

                if (landingDistToHost < bestScore)
                {
                    bestScore = landingDistToHost;
                    bestWall = wCenter;
                    found = true;
                }
            }
        }

        if (!found) return;

        s.HookActive = true;
        s.HookPressUntil = now + 0.065f;
        s.HookTargetWorld = bestWall;
        float2 hd = bestWall - aiPos;
        s.HookDir = math.lengthsq(hd) > 0.0001f ? math.normalize(hd) : new float2(0f, -1f);
        s.HookUntil = now + HookFireDuration + me.Index * 0.12f;
        s.NextHookAllowedAt = now + HookCooldownSecs + me.Index * 0.12f;
        AIBanter.NotifyHookshot(me);
        AIPlayerSpikeMod.Log($"HOOKSHOT: '{me.DisplayName}' firing {offId} toward ({bestWall.x:F1}, {bestWall.y:F1}) across {gapCount} gap tiles.");
    }

    // Applies Mount/Dismount movement & button presses and Hookshot offhand trigger into ClientInput.
    // Returns true if this helper owns the frame's input (suppresses wander/spread).
    internal static bool ApplyInput(World server, Entity player, float now, ref ClientInput ci)
    {
        var me = AIAgent.Cur;
        if (me == null) return false;
        var s = StateOf(me);

        // Post-dismount guard: prevent accidentally hitting the mount immediately after getting off
        if (now < s.BlockAttackUntil)
        {
            ci.SetButtonState(CommandInputButtonStateNames.Interact_HeldDown, false);
        }

        if (now < s.DismountPressUntil)
        {
            ci.movementDirection = float2.zero;
            ci.SetButtonState(CommandInputButtonStateNames.InteractWithObject_Pressed, true);
            ci.SetButtonState(CommandInputButtonStateNames.Interact_HeldDown, false);
            return true;
        }

        if (s.HookActive)
        {
            ci.movementDirection = float2.zero;
            ci.mouseOrJoystickWorldPoint = s.HookTargetWorld;
            ci.aimDirection = s.HookDir;
            ci.targetingDirection = s.HookDir;
            ci.wasAiming = true;
            if (now < s.HookPressUntil)
            {
                ci.SetButtonState(CommandInputButtonStateNames.UseOffHand_Pressed, true);
            }
            return true;
        }

        bool used = false;
        if (s.HasMoveGoal)
        {
            ci.movementDirection = s.MoveGoalDir;
            s.HasMoveGoal = false;
            used = true;
        }
        if (s.HasAimPoint)
        {
            ci.mouseOrJoystickWorldPoint = s.AimWorldPoint;
            s.HasAimPoint = false;
            used = true;
        }
        if (now < s.MountPressUntil)
        {
            ci.SetButtonState(CommandInputButtonStateNames.InteractWithObject_Pressed, true);
            ci.SetButtonState(CommandInputButtonStateNames.Interact_HeldDown, false);
            used = true;
        }
        return used;
    }
}
