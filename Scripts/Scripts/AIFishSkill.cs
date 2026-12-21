// AIFishSkill — Stance-Mimicking Fishing ("Fish ON") state machine for one AI companion.
//
// Recon-verified against CoreKeeper_Data/Managed (Core Keeper 1.3.1.3, Pug.Other.dll PlayerState.Fishing / FishingMiniGame,
// FishingRodSlot) — there is NO bobber entity and NO "Interact_Released" bit:
//   * The fishing rod is driven ONLY by SecondInteract (right click). SecondInteract_HeldDown starts the cast (state Fishing,
//     FishingStateCD.castTimer runs, orientation is frozen at that moment); holding charges the cast (distance =
//     lerp(0.7, 3 * rodRange, charge ratio) along the FACING direction); RELEASING after > 0.1 s throws it.
//   * The bobber is FishingStateCD.targetSinkWorldPosition on the player's OWN entity (so ownership is implicit).
//   * A bite = FishingStateCD.fishIsNibbling && fishingLootToSpawn != None (3-4 s window). Hook = ONE short SecondInteract
//     press in that window (FishingRodSlot.PlaceItem -> Fishing.BeginPullUp). Holding on after the pull-up has started
//     (> 20% of pullUpTimer) re-queues a new cast, so the press must be a short pulse.
//   * Legacy mini-game flag = ClientInput.useFishingMiniGame, latched into FishingStateCD.useFishingMiniGame when the cast
//     starts. OFF (default) = pull-up catches instantly. ON = FishingMiniGameStateCD: reel while !fishIsStruggling, let go
//     while fishIsStruggling, the game ends it by miniGameOutcome (FishCaught/FishEscaped/LineSnapped).
//   * The state ends by itself (OnExitFishing) after the pull-up unless the player keeps holding the button; it also ends
//     if the body moves (> 0.1 velocity) or the bobber is > 6 tiles away.
// Nothing here uses reflection or Harmony: only public components of the server world, plus the normal body input.
using System;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

public class FishSkill : AISkill
{
    private enum Phase { Approach, Equip, Cast, WaitBite, HookOrReel, Cooldown }

    private const float ArriveTolerance = 0.35f;
    private const float WaitBiteTimeout = 35f;
    private const float ReelTimeout = 20f;
    private const float HookPulse = 0.12f;      // one short SecondInteract press (never held through the pull-up)

    private readonly int2 _stand;
    private readonly int2 _waterTile;
    private readonly int _rodSlot;
    private readonly AIWalkStep _walk = new AIWalkStep();
    private Phase _phase;
    private float _phaseStart;

    // Cast
    private int _castStep;              // 0 = charging (button held), 1 = released, waiting for the throw to land
    private float _castBegin, _enteredAt = -1f, _castReleasedAt;
    private int _castFails;
    private int _attempt;
    private bool _castStarted;

    // Bite / hook / reel
    private float _waitStart, _hookAt, _pullSeenAt, _hookPhaseStart;
    private int _pulses;
    private bool _pullSeen, _miniSeen;
    private int _timeouts;

    // Cooldown / results
    private float _cdStart, _cdDur;
    private int _cycle, _catches;
    private int _caughtBase = -1;
    private float _lastLogAt = -999f;

    public FishSkill(int2 stand, int2 waterTile, int rodSlot)
    {
        Name = "Fish";
        _stand = stand;
        _waterTile = waterTile;
        _rodSlot = rodSlot;
    }

    internal int2 StandTile => _stand;
    internal int2 WaterTile => _waterTile;
    internal int Catches => _catches;

    public override bool Start(World server, Entity player, float now)
    {
        Key = $"fish:{_stand.x},{_stand.y}";
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasComponent<PlayerState.FishingStateCD>(player) || !em.HasComponent<PlayerState.PlayerStateCD>(player))
        {
            Status = SkillStatus.Failed; Reason = "no fishing state on this body"; return false;
        }
        if (_rodSlot < 0 || _rodSlot > 9) { Status = SkillStatus.Failed; Reason = "rod is not on the hotbar"; return false; }
        _walk.Start(server, player, _stand, ArriveTolerance, now);
        _phase = Phase.Approach;
        _phaseStart = now;
        Facts.Add($"fish stand=({_stand.x},{_stand.y}) water=({_waterTile.x},{_waterTile.y}) rodSlot={_rodSlot}");
        return true;
    }

    private float2 FaceDir => math.normalizesafe((float2)(_waterTile - _stand), new float2(0f, 1f));

    private bool HoldsRod(EntityManager em, Entity player)
    {
        if (!em.HasComponent<EquippedObjectCD>(player)) return false;
        var eq = em.GetComponentData<EquippedObjectCD>(player);
        if (eq.isBroken || eq.equippedSlotIndex != _rodSlot) return false;
        var od = eq.containedObject.objectData;
        if (od.objectID == ObjectID.None) return false;
        var info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
        return info != null && info.objectType == ObjectType.FishingRod;
    }

    private void LogThrottled(float now, string msg)
    {
        if (now - _lastLogAt < 30f) return;
        _lastLogAt = now;
        AIPlayerSpikeMod.Log("FISH: " + msg);
    }

    private BodyInput Hold(float2 face, bool secondary)
    {
        // Stand still, face the water, aim at the water tile, keep the rod slot; secondary = right click.
        return new BodyInput { move = float2.zero, face = face, slot = _rodSlot, aim = true, hasPoint = true, point = (float2)_waterTile, secondary = secondary };
    }

    public override BodyInput Tick(World server, Entity player, float now)
    {
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasComponent<PlayerState.FishingStateCD>(player) || !em.HasComponent<PlayerState.PlayerStateCD>(player))
            return Finish(SkillStatus.Failed, "fishing state lost");
        var fs = em.GetComponentData<PlayerState.FishingStateCD>(player);
        var ps = em.GetComponentData<PlayerState.PlayerStateCD>(player);
        PlayerState.FishingMiniGameStateCD fm = em.HasComponent<PlayerState.FishingMiniGameStateCD>(player)
            ? em.GetComponentData<PlayerState.FishingMiniGameStateCD>(player) : default;
        bool inFishing = ps.HasAnyState(PlayerState.PlayerStateEnum.Fishing);
        float2 face = FaceDir;
        float3 pos = AIBody.Pos(server, player);

        // A real catch is the server's own counter going up (CreateFishingLoot) — logged once per fish.
        if (_caughtBase >= 0 && fs.caughtFishCounter > _caughtBase)
        {
            _catches += fs.caughtFishCounter - _caughtBase;
            _caughtBase = fs.caughtFishCounter;
            AIPlayerSpikeMod.Log($"FISH: caught {fs.displayFishingLootToSpawn} (total {_catches}) at stand=({_stand.x},{_stand.y})");
        }

        switch (_phase)
        {
            case Phase.Approach:
            {
                if (now - _phaseStart > 25f) return Finish(SkillStatus.Failed, "approach timeout");
                var st = _walk.Step(server, player, now, out var walkIn, holdSlot: _rodSlot);
                if (st == WalkStatus.Failed) return Finish(SkillStatus.Failed, "approach failed: " + _walk.FailReason);
                if (st == WalkStatus.Arrived)
                {
                    _walk.Stop();
                    _phase = Phase.Equip;
                    _phaseStart = now;
                    return Hold(face, false);
                }
                return walkIn;
            }
            case Phase.Equip:
            {
                // Standing still, turned to the water, rod in hand (the cast freezes the orientation when it begins).
                if (now - _phaseStart > 4f) return Finish(SkillStatus.Failed, "rod could not be held");
                if (now - _phaseStart < 0.35f || !HoldsRod(em, player)) return Hold(face, false);
                _phase = Phase.Cast;
                _phaseStart = now;
                _castStep = 0; _castStarted = false; _enteredAt = -1f; _attempt = 0;
                return Hold(face, false);
            }
            case Phase.Cast:
                return TickCast(em, player, fs, inFishing, face, now);
            case Phase.WaitBite:
            {
                if (!inFishing)
                {
                    // the line was cut (moved, bait changed, ...): treat as the end of this round
                    return EnterCooldown(now, face);
                }
                if (fs.fishIsNibbling && fs.fishingLootToSpawn != ObjectID.None)
                {
                    _phase = Phase.HookOrReel;
                    _hookPhaseStart = now; _hookAt = now; _pulses = 1;
                    _pullSeen = false; _miniSeen = false;
                    return Hold(face, true);
                }
                if (now - _waitStart > WaitBiteTimeout)
                {
                    _timeouts++;
                    LogThrottled(now, $"no bite in {WaitBiteTimeout:F0}s at ({_stand.x},{_stand.y})");
                    if (_timeouts >= 3) return Finish(SkillStatus.Failed, "no bite 3 times");
                    // reel the empty line in with one short press, then recast
                    _phase = Phase.HookOrReel;
                    _hookPhaseStart = now; _hookAt = now; _pulses = 1;
                    _pullSeen = false; _miniSeen = false;
                    return Hold(face, true);
                }
                return Hold(face, false);   // never hold: a held button after the pull-up would cast again
            }
            case Phase.HookOrReel:
                return TickHookOrReel(fs, fm, inFishing, face, now);
            default:
            {
                if (inFishing && now - _cdStart < 5f) return Hold(face, false);
                if (now - _cdStart < _cdDur) return Hold(face, false);
                if (!AICombatCommander.FishCanRepeat(server, player, now, _rodSlot, out string why))
                    return Finish(SkillStatus.Done, why + $" (caught {_catches})");
                if (math.distance(pos.xz, (float2)_stand) > 0.55f)
                {
                    _walk.Start(server, player, _stand, ArriveTolerance, now);
                    _phase = Phase.Approach; _phaseStart = now;
                    return Hold(face, false);
                }
                _phase = HoldsRod(em, player) ? Phase.Cast : Phase.Equip;
                _phaseStart = now;
                _castStep = 0; _castStarted = false; _enteredAt = -1f; _attempt = 0;
                return Hold(face, false);
            }
        }
    }

    private BodyInput TickCast(EntityManager em, Entity player, PlayerState.FishingStateCD fs, bool inFishing, float2 face, float now)
    {
        if (!HoldsRod(em, player)) { _phase = Phase.Equip; _phaseStart = now; return Hold(face, false); }
        if (_castStep == 0)
        {
            if (!_castStarted)
            {
                if (inFishing) return Hold(face, false);          // the previous round is still ending: wait for it
                _castStarted = true; _castBegin = now; _enteredAt = -1f;
                _caughtBase = fs.caughtFishCounter;
            }
            if (inFishing && _enteredAt < 0f) _enteredAt = now;
            float waterDist = math.distance((float2)_stand, (float2)_waterTile);
            float holdSec = math.clamp((waterDist - 1.2f) * 0.18f + 0.15f + (_attempt > 0 ? 0.08f : 0f), 0.15f, 0.55f);
            if (_enteredAt > 0f && now - _enteredAt >= holdSec)
            {
                _castStep = 1; _castReleasedAt = now;               // release -> the game throws on the next ticks
                return Hold(face, false);
            }
            if (now - _castBegin > 2.5f) return CastFailed(now, face, "cast never started (rod blocked/on cooldown)");
            return Hold(face, true);
        }
        // released: wait for the bobber to land on water (isSuccessfullyFishing is set when the throw timer elapses over water)
        if (fs.isSuccessfullyFishing)
        {
            _phase = Phase.WaitBite; _waitStart = now; _phaseStart = now;
            return Hold(face, false);
        }
        if (fs.pullUpTimer.isRunning && !fs.isSuccessfullyFishing)
            return CastFailed(now, face, "bobber did not land on open water");
        if (!inFishing && now - _castReleasedAt > 0.8f)
            return CastFailed(now, face, "fishing state ended before the throw landed");
        if (now - _castReleasedAt > 6f)
            return CastFailed(now, face, "throw never landed");
        return Hold(face, false);
    }

    private BodyInput CastFailed(float now, float2 face, string why)
    {
        _castFails++;
        _attempt++;
        LogThrottled(now, $"cast failed ({why}) at stand=({_stand.x},{_stand.y}) fails={_castFails}");
        if (_castFails >= 2) return Finish(SkillStatus.Failed, "cast failed twice: " + why);
        _castStep = 0; _castStarted = false; _enteredAt = -1f;
        return Hold(face, false);
    }

    private BodyInput TickHookOrReel(PlayerState.FishingStateCD fs, PlayerState.FishingMiniGameStateCD fm, bool inFishing, float2 face, float now)
    {
        float t = now - _hookPhaseStart;
        if (fs.pullUpTimer.isRunning && !_pullSeen) { _pullSeen = true; _pullSeenAt = now; }
        if (fm.isInFishingMiniGame) _miniSeen = true;

        // Cycle finished: the server pulled the line up and the state ended (Instant Catch / AutoReel / reel finished).
        if (!inFishing)
            return EnterCooldown(now, face);
        if (_pullSeen)
        {
            // pulled up: let go of everything (a held button here would queue a new cast); wait for the state to end
            if (now - _pullSeenAt > 4f) return EnterCooldown(now, face);
            return Hold(face, false);
        }
        if (_miniSeen && fm.isInFishingMiniGame)
        {
            // Legacy mini-game ON: reel while the fish is calm, let go the moment it struggles (red) until it is caught.
            if (t > ReelTimeout) { LogThrottled(now, "reel timeout"); return EnterCooldown(now, face); }
            bool over = fm.miniGameOutcome != PlayerState.MiniGameOutcome.Undefined;
            return Hold(face, !over && !fm.fishIsStruggling);
        }
        if (_miniSeen)
        {
            // mini-game flag dropped (escaped/snapped) without a pull-up yet
            return Hold(face, false);
        }
        // Not (yet) pulling and no mini-game: only the single short hook pulse.
        if (now - _hookAt < HookPulse) return Hold(face, true);
        if (now - _hookAt > 0.8f)
        {
            if (_pulses < 2 && fs.fishIsNibbling && fs.fishingLootToSpawn != ObjectID.None)
            {
                _pulses++; _hookAt = now;                    // the first press was missed: one more short press
                return Hold(face, true);
            }
            if (now - _hookAt > 1.6f)
            {
                // the bite window passed: go back to waiting (the line is still in the water)
                _phase = Phase.WaitBite; _waitStart = now;
                return Hold(face, false);
            }
        }
        return Hold(face, false);
    }

    private BodyInput EnterCooldown(float now, float2 face)
    {
        _cycle++;
        _timeouts = _pullSeen ? 0 : _timeouts;
        _phase = Phase.Cooldown;
        _cdStart = now;
        _cdDur = 0.9f + 0.4f * (((_cycle * 0.6180339f) + (now * 0.37f)) % 1f);   // 0.9 - 1.3 s
        _castFails = 0;
        return Hold(face, false);
    }

    public override void Cleanup(World server) { _walk.Stop(); }

    public override string Progress(World server, Entity player) =>
        $"fishing at ({_stand.x},{_stand.y}) -> water ({_waterTile.x},{_waterTile.y}), phase {_phase}, caught {_catches}";
}
