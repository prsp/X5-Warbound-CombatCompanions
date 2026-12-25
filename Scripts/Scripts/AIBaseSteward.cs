// AIBaseSteward — Autonomous Base Steward Mode (Steps 1, 2 & 3.1: Safe Farm + Auto Smelt + Auto Cook + Ranch/Sweeper + Safe Wood Harvest + Smart Quick Stack).
//
// Strict Workshop-Safe & 60 FPS Guardrails:
//   * 0 System.Reflection, 0 Harmony runtime refs, 0 System.IO (all settings persisted via UnityEngine.PlayerPrefs).
//   * NEVER runs "hoe" mode on AIFarm / FarmSkill — zero chance of digging up floors, rugs, rails, or base decorations.
//     Only tends already-tilled plots (harvest / water / fill / plant) within the configured Base Radius [16 | 24 | 32].
//   * Safe Wood Harvest (Step 3): uses RootSkill ONLY on grown TileType.bigRoot branches; triple-blacklists all planted
//     mother stumps (GrowingCD / PlantCD / *RootSeed* / *WoodSeed*) so mother stumps are NEVER hit or destroyed.
//   * Ranch & Sweeper (Step 3): sweeps loose PickUpItemCD drops (Milk, Wool, Eggs, drill/saw drops) inside Base Radius while
//     staying > 4.8 tiles clear of the Host (anti-theft guard), and tops up existing feed in cattle FeedingTrays.
//   * Connects AICook + CookSkill safely: respects AIPotUse, pairs ingredients via AICook.Predict (better == true),
//     fetches raw ingredients from base chests, collects finished dishes, and deposits surplus cooked meals into kitchen chests.
//   * NEVER touches the Host player's entity/inventory, NEVER touches X5MultiPet reserve slots [27, 30) on non-AI entities,
//     and skips any chest/station currently opened by the Host.
//   * Staggered 1.2s+ scan throttling, zero per-frame EntityQuery allocations, and live multi-steward target reservations.
//   * Yields immediately to AIBrain SelfDefence / CombatScriptSkill / EatSkill if enemies breach the base.
using System;
using System.Collections.Generic;
using Inventory;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Transforms;
using UnityEngine;

internal static class AIBaseSteward
{
    [Flags]
    internal enum ShortageFlags
    {
        None = 0,
        NoWaterCan = 1 << 0,
        NoWaterSource = 1 << 1,
        NoSeeds = 1 << 2,
        NoStorageSpace = 1 << 3
    }

    internal enum StewardTaskKind
    {
        Guarding = 0,
        Returning = 1,
        Fighting = 2,
        Harvesting = 3,
        Watering = 4,
        RefillingCan = 5,
        Planting = 6,
        FetchingItems = 7,
        SmeltTake = 8,
        SmeltPut = 9,
        QuickStacking = 10,
        CookTake = 11,
        CookPut = 12,
        Sweeping = 13,
        FeedingCattle = 14,
        Woodcutting = 15,
        Resting = 16
    }

    private sealed class AgentStewardState
    {
        public float NextScanAt;
        public float NextTeleportAt;
        public float NextAutoStackAt;
        public bool PendingQuickStack;
        public bool PendingCook;
        public float PendingCookUntil;
        public StewardTaskKind Task = StewardTaskKind.Guarding;
        public AISkill ActiveSkillRef;
        public Entity ReservedStation = Entity.Null;
        public readonly HashSet<int2> ReservedTiles = new HashSet<int2>();
        public readonly Dictionary<int2, float> FailedTileCooldowns = new Dictionary<int2, float>();
        public readonly Dictionary<Entity, float> FailedEntityCooldowns = new Dictionary<Entity, float>();
        public ShortageFlags LastShortage = ShortageFlags.None;
        public int LastPlotsCount;
        public int LastStationsCount;
        public int LastPotsCount;
        public int LastChestsCount;
    }

    private static readonly Dictionary<string, AgentStewardState> _states = new Dictionary<string, AgentStewardState>(StringComparer.Ordinal);

    private const string PrefTaskFarm = "CombatCompanions_Steward_TaskFarm";
    private const string PrefTaskSmelt = "CombatCompanions_Steward_TaskSmelt";
    private const string PrefTaskCook = "CombatCompanions_Steward_TaskCook";
    private const string PrefTaskStack = "CombatCompanions_Steward_TaskStack";
    private const string PrefTaskSweep = "CombatCompanions_Steward_TaskSweep";
    private const string PrefTaskWood = "CombatCompanions_Steward_TaskWood";

    private const string PrefCapCook = "CombatCompanions_Steward_CapCook";
    private const string PrefCapPlank = "CombatCompanions_Steward_CapPlank";
    private const string PrefCapWood = "CombatCompanions_Steward_CapWood";
    private const string PrefCapBar = "CombatCompanions_Steward_CapBar";
    private const string PrefCapCrop = "CombatCompanions_Steward_CapCrop";
    private const string PrefResRawFood = "CombatCompanions_Steward_ResRawFood";
    private const string PrefResRawWood = "CombatCompanions_Steward_ResRawWood";

    private static bool _globalTasksLoaded;
    private static bool _farmEnabled = true;
    private static bool _smeltEnabled = true;
    private static bool _cookEnabled = true;
    private static bool _stackEnabled = true;
    private static bool _sweepEnabled = true;
    private static bool _woodEnabled = true;

    private static int _capCook = 60;
    private static int _capPlank = 200;
    private static int _capWood = 500;
    private static int _capBar = 0;
    private static int _capCrop = 0;
    private static int _resRawFood = 10;
    private static int _resRawWood = 30;

    private static float _nextStockRefreshAt;
    private static int2 _stockCachedPin;
    private static int _stockCachedRadius;
    private static int _liveCookedCount;
    private static int _livePlankCount;
    private static int _liveRawWoodCount;
    private static int _liveBarCount;
    private static int _liveCropCount;
    private static readonly Dictionary<ObjectID, int> _chestItemTotals = new Dictionary<ObjectID, int>();

    private static bool _cookCapPaused;
    private static bool _plankCapPaused;
    private static bool _woodCapPaused;
    private static bool _barCapPaused;
    private static bool _cropCapPaused;

    internal static int CapCook { get { EnsureGlobalTasksLoaded(); return _capCook; } }
    internal static int CapPlank { get { EnsureGlobalTasksLoaded(); return _capPlank; } }
    internal static int CapWood { get { EnsureGlobalTasksLoaded(); return _capWood; } }
    internal static int CapBar { get { EnsureGlobalTasksLoaded(); return _capBar; } }
    internal static int CapCrop { get { EnsureGlobalTasksLoaded(); return _capCrop; } }
    internal static int ResRawFood { get { EnsureGlobalTasksLoaded(); return _resRawFood; } }
    internal static int ResRawWood { get { EnsureGlobalTasksLoaded(); return _resRawWood; } }

    internal static int LiveCookedCount => _liveCookedCount;
    internal static int LivePlankCount => _livePlankCount;
    internal static int LiveRawWoodCount => _liveRawWoodCount;
    internal static int LiveWoodCount => _liveRawWoodCount;
    internal static int LiveBarCount => _liveBarCount;
    internal static int LiveCropCount => _liveCropCount;

    internal static bool IsCookCapPaused => _cookCapPaused;
    internal static bool IsPlankCapPaused => _plankCapPaused;
    internal static bool IsWoodCapPaused => _woodCapPaused;
    internal static bool IsBarCapPaused => _barCapPaused;
    internal static bool IsCropCapPaused => _cropCapPaused;

    internal static bool HasAnyCapPaused() =>
        _cookCapPaused || _plankCapPaused || _woodCapPaused || _barCapPaused || _cropCapPaused;

    private static string _cachedWorldKey;
    private static bool _worldPrefsLoaded;
    private static int _baseRadius = 24;
    private static bool _hasCustomPin;
    private static int2 _customPin;

    // Shared base-radius object occupancy cache (knows Sprinklers/Chests/Furnaces/Pots/Torches across all 32 tiles even out of camera view!)
    private static float _nextBaseOccRefreshAt;
    private static int2 _occCachedPin;
    private static int _occCachedRadius;
    private static readonly HashSet<int2> _baseOccupiedTiles = new HashSet<int2>();

    // Cached base overview metrics for UI display (updated by steward scans or 1.8s UI probe when 0 stewards active)
    private static float _nextUiStatsProbeAt;
    private static int _uiPlotsCount;
    private static int _uiStationsCount;
    private static int _uiPotsCount;
    private static int _uiChestsCount;

    private static int _lastStewardScanFrame = -1;
    private static readonly HashSet<int2> _cachedMotherStumpTiles = new HashSet<int2>();
    private static readonly List<int2> _cachedWoodStumpCenters = new List<int2>();
    private static float _nextTopologyRefreshAt;
    private static int2 _topoCachedPin;
    private static int _topoCachedRadius;
    private static readonly List<int2> _cachedBaseDugTiles = new List<int2>();
    private static readonly List<int2> _cachedBaseWaterTiles = new List<int2>();

    // Expanded 4-corner idle offsets so stewards never collide with TheCore collider (-2..2, -2..2) when Base Pin is (0,0).
    private static readonly float2[] BaseStandOffsets =
    {
        new float2(-3.8f, -3.2f),
        new float2( 3.8f, -3.2f),
        new float2(-3.8f,  3.6f),
        new float2( 3.8f,  3.6f),
    };

    private static readonly int2[] CardinalDirs =
    {
        new int2(1, 0),
        new int2(-1, 0),
        new int2(0, 1),
        new int2(0, -1)
    };

    internal static float2 GetStandOffset(int index) =>
        BaseStandOffsets[(index & 0x7fffffff) % BaseStandOffsets.Length];

    private static bool IsCoreFootprint(int2 t) =>
        t.x * t.x + t.y * t.y <= 8;

    private static bool IsCoreOrObjectBlocked(int2 t, HashSet<int2> blocked, BigObjectMemory big) =>
        IsCoreFootprint(t)
        || (blocked != null && blocked.Contains(t))
        || (big != null && big.Has(t.x, t.y));

    private static string LocOr(string key, string thFallback, string enFallback)
    {
        string v = AILoc.T(key);
        if (!string.IsNullOrEmpty(v) && !string.Equals(v, key, StringComparison.Ordinal))
            return v;
        return AILoc.IsThai ? thFallback : enFallback;
    }

    private static HashSet<int2> GetBaseOccupiedTiles(World server, int2 basePin, int baseRadius, float now)
    {
        if (now < _nextBaseOccRefreshAt && math.all(_occCachedPin == basePin) && _occCachedRadius == baseRadius)
            return _baseOccupiedTiles;

        _nextBaseOccRefreshAt = now + 0.9f;
        _occCachedPin = basePin;
        _occCachedRadius = baseRadius;
        _baseOccupiedTiles.Clear();
        _cachedMotherStumpTiles.Clear();
        _cachedWoodStumpCenters.Clear();

        if (server == null || !server.IsCreated) return _baseOccupiedTiles;
        var em = server.EntityManager;
        float2 pinF = (float2)basePin;
        float scanR2 = (baseRadius + 3f) * (baseRadius + 3f);
        float stumpScanR2 = (baseRadius + 4f) * (baseRadius + 4f);

        foreach (var ct in new[] { ComponentType.ReadOnly<GrowingCD>(), ComponentType.ReadOnly<PlantCD>() })
        {
            using (var q = em.CreateEntityQuery(ct, ComponentType.ReadOnly<LocalTransform>(), ComponentType.ReadOnly<ObjectDataCD>(), ComponentType.Exclude<Disabled>()))
            using (var ents = q.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < ents.Length; i++)
                {
                    Entity e = ents[i];
                    if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;
                    float3 p = em.GetComponentData<LocalTransform>(e).Position;
                    if (math.distancesq(p.xz, pinF) > stumpScanR2) continue;
                    int2 tile = AIBody.TileOf(p);
                    _cachedMotherStumpTiles.Add(tile);

                    ObjectID oid = em.GetComponentData<ObjectDataCD>(e).objectID;
                    if (AISmartQuickStack.IsWoodRootSeed(oid) || oid.ToString().IndexOf("Root", StringComparison.OrdinalIgnoreCase) >= 0)
                        _cachedWoodStumpCenters.Add(tile);
                }
            }
        }

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<ObjectDataCD>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<PlayerGhost>(),
            ComponentType.Exclude<EnemyCD>(),
            ComponentType.Exclude<PickUpItemCD>(),
            ComponentType.Exclude<TileCD>(),
            ComponentType.Exclude<CritterCD>(),
            ComponentType.Exclude<PetCD>(),
            ComponentType.Exclude<MinionCD>(),
            ComponentType.Exclude<CattleCD>(),
            ComponentType.Exclude<GrowingCD>(),
            ComponentType.Exclude<PlantCD>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;
                float3 p = em.GetComponentData<LocalTransform>(e).Position;
                float d2 = math.distancesq(p.xz, pinF);
                if (d2 > stumpScanR2) continue;

                var od = em.GetComponentData<ObjectDataCD>(e);
                if (od.objectID == ObjectID.None) continue;

                string idName = od.objectID.ToString();
                if (idName.IndexOf("Seed", StringComparison.OrdinalIgnoreCase) >= 0
                    || idName.IndexOf("Root", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    int2 stTile = AIBody.TileOf(p);
                    _cachedMotherStumpTiles.Add(stTile);
                    _cachedWoodStumpCenters.Add(stTile);
                }

                if (d2 > scanR2) continue;

                ObjectInfo info = PugDatabase.GetObjectInfo(od.objectID, od.variation);
                bool hasSolidCollider = em.HasComponent<PhysicsCollider>(e);
                bool isPlacedPrefab = info != null && info.objectType == ObjectType.PlaceablePrefab;
                if (!isPlacedPrefab && !hasSolidCollider) continue;

                int2 size = info != null ? new int2(math.max(1, info.prefabTileSize.x), math.max(1, info.prefabTileSize.y)) : new int2(1, 1);
                int2 corner = info != null ? new int2(info.prefabCornerOffset.x, info.prefabCornerOffset.y) : int2.zero;
                int2 baseT = AIBody.TileOf(p) + corner;
                if (info != null && info.centerIsAtEntityPosition)
                    baseT = AIBody.TileOf(p) - size / 2;

                for (int x = 0; x < size.x; x++)
                    for (int y = 0; y < size.y; y++)
                        _baseOccupiedTiles.Add(baseT + new int2(x, y));
            }
        }
        return _baseOccupiedTiles;
    }

    private static bool IsExposedFarmPlot(in AITileReader.Cell cell) =>
        cell.HasDug
        && !cell.HasWall
        && !cell.HasFence
        && !cell.HasBridge
        && !cell.HasWater
        && (cell.Top.tileType == PugTilemap.TileType.dugUpGround || cell.Top.tileType == PugTilemap.TileType.wateredGround);

    private static void EnsureBaseTopologyCache(AITileReader tr, int2 basePin, int baseRadius, float now)
    {
        if (now < _nextTopologyRefreshAt && math.all(_topoCachedPin == basePin) && _topoCachedRadius == baseRadius)
            return;

        _nextTopologyRefreshAt = now + 2.5f;
        _topoCachedPin = basePin;
        _topoCachedRadius = baseRadius;
        _cachedBaseDugTiles.Clear();
        _cachedBaseWaterTiles.Clear();

        if (!tr.Ok) return;
        int r2 = baseRadius * baseRadius;
        for (int dx = -baseRadius; dx <= baseRadius; dx++)
        {
            for (int dy = -baseRadius; dy <= baseRadius; dy++)
            {
                if (dx * dx + dy * dy > r2) continue;
                int2 t = new int2(basePin.x + dx, basePin.y + dy);
                tr.Read(t, out var cell);
                if (IsExposedFarmPlot(cell))
                    _cachedBaseDugTiles.Add(t);
                if (AIFarm.IsWater(tr, t))
                    _cachedBaseWaterTiles.Add(t);
            }
        }
    }

    private static bool CollectionContainsTile(IReadOnlyCollection<int2> col, int2 target)
    {
        if (col == null) return false;
        foreach (var item in col)
            if (item.Equals(target)) return true;
        return false;
    }

    private static AgentStewardState StateOf(AIAgent a)
    {
        string key = a != null ? a.Id : "claude";
        if (!_states.TryGetValue(key, out var s))
        {
            s = new AgentStewardState();
            _states[key] = s;
        }
        return s;
    }

    private static void EnsureGlobalTasksLoaded()
    {
        if (_globalTasksLoaded) return;
        _globalTasksLoaded = true;
        try
        {
            _farmEnabled = PlayerPrefs.GetInt(PrefTaskFarm, 1) == 1;
            _smeltEnabled = PlayerPrefs.GetInt(PrefTaskSmelt, 1) == 1;
            _cookEnabled = PlayerPrefs.GetInt(PrefTaskCook, 1) == 1;
            _stackEnabled = PlayerPrefs.GetInt(PrefTaskStack, 1) == 1;
            _sweepEnabled = PlayerPrefs.GetInt(PrefTaskSweep, 1) == 1;
            _woodEnabled = PlayerPrefs.GetInt(PrefTaskWood, 1) == 1;

            _capCook = Mathf.Clamp(PlayerPrefs.GetInt(PrefCapCook, 60), 0, 500);
            _capPlank = Mathf.Clamp(PlayerPrefs.GetInt(PrefCapPlank, 200), 0, 2000);
            _capWood = Mathf.Clamp(PlayerPrefs.GetInt(PrefCapWood, 500), 0, 3000);
            _capBar = Mathf.Clamp(PlayerPrefs.GetInt(PrefCapBar, 0), 0, 2000);
            _capCrop = Mathf.Clamp(PlayerPrefs.GetInt(PrefCapCrop, 0), 0, 2000);
            _resRawFood = Mathf.Clamp(PlayerPrefs.GetInt(PrefResRawFood, 10), 0, 200);
            _resRawWood = Mathf.Clamp(PlayerPrefs.GetInt(PrefResRawWood, 30), 0, 500);
        }
        catch { }
    }

    private static void SaveIntPref(string key, int val)
    {
        try { PlayerPrefs.SetInt(key, val); PlayerPrefs.Save(); } catch { }
    }

    private static bool UpdateCapPause(ref bool paused, int current, int cap)
    {
        if (cap <= 0) { paused = false; return false; }
        if (!paused && current >= cap) paused = true;
        else if (paused && current <= Mathf.FloorToInt(cap * 0.8f)) paused = false;
        return paused;
    }

    private static void SyncPauseOnCapChange(ref bool paused, int current, int newCap)
    {
        if (newCap <= 0 || current < newCap) paused = false;
        else paused = true;
    }

    internal static void SetCapCook(int v) { EnsureGlobalTasksLoaded(); _capCook = Mathf.Clamp(v, 0, 500); SaveIntPref(PrefCapCook, _capCook); SyncPauseOnCapChange(ref _cookCapPaused, _liveCookedCount, _capCook); WakeAllStewards(); }
    internal static void SetCapPlank(int v) { EnsureGlobalTasksLoaded(); _capPlank = Mathf.Clamp(v, 0, 2000); SaveIntPref(PrefCapPlank, _capPlank); SyncPauseOnCapChange(ref _plankCapPaused, _livePlankCount, _capPlank); WakeAllStewards(); }
    internal static void SetCapWood(int v) { EnsureGlobalTasksLoaded(); _capWood = Mathf.Clamp(v, 0, 3000); SaveIntPref(PrefCapWood, _capWood); SyncPauseOnCapChange(ref _woodCapPaused, _liveRawWoodCount, _capWood); WakeAllStewards(); }
    internal static void SetCapBar(int v) { EnsureGlobalTasksLoaded(); _capBar = Mathf.Clamp(v, 0, 2000); SaveIntPref(PrefCapBar, _capBar); SyncPauseOnCapChange(ref _barCapPaused, _liveBarCount, _capBar); WakeAllStewards(); }
    internal static void SetCapCrop(int v) { EnsureGlobalTasksLoaded(); _capCrop = Mathf.Clamp(v, 0, 2000); SaveIntPref(PrefCapCrop, _capCrop); SyncPauseOnCapChange(ref _cropCapPaused, _liveCropCount, _capCrop); WakeAllStewards(); }
    internal static void SetResRawFood(int v) { EnsureGlobalTasksLoaded(); _resRawFood = Mathf.Clamp(v, 0, 200); SaveIntPref(PrefResRawFood, _resRawFood); WakeAllStewards(); }
    internal static void SetResRawWood(int v) { EnsureGlobalTasksLoaded(); _resRawWood = Mathf.Clamp(v, 0, 500); SaveIntPref(PrefResRawWood, _resRawWood); WakeAllStewards(); }

    internal static void ResetStockQuotasToDefault()
    {
        SetCapCook(60);
        SetCapPlank(200);
        SetCapWood(500);
        SetCapBar(0);
        SetCapCrop(0);
        SetResRawFood(10);
        SetResRawWood(30);
    }

    private static bool IsRawWoodId(ObjectID id, string idName) =>
        id == ObjectID.Wood
        || (!string.IsNullOrEmpty(idName)
            && idName.IndexOf("Wood", StringComparison.OrdinalIgnoreCase) >= 0
            && idName.IndexOf("Plank", StringComparison.OrdinalIgnoreCase) < 0
            && idName.IndexOf("Seed", StringComparison.OrdinalIgnoreCase) < 0
            && idName.IndexOf("Root", StringComparison.OrdinalIgnoreCase) < 0
            && idName.IndexOf("Wall", StringComparison.OrdinalIgnoreCase) < 0
            && idName.IndexOf("Floor", StringComparison.OrdinalIgnoreCase) < 0
            && idName.IndexOf("Bridge", StringComparison.OrdinalIgnoreCase) < 0
            && idName.IndexOf("Fence", StringComparison.OrdinalIgnoreCase) < 0
            && idName.IndexOf("Door", StringComparison.OrdinalIgnoreCase) < 0
            && idName.IndexOf("Chest", StringComparison.OrdinalIgnoreCase) < 0
            && idName.IndexOf("Torch", StringComparison.OrdinalIgnoreCase) < 0);

    private static bool IsPlankId(ObjectID id, string idName) =>
        id == ObjectID.Plank
        || (!string.IsNullOrEmpty(idName) && idName.EndsWith("Plank", StringComparison.OrdinalIgnoreCase));

    private static bool IsBarOrGlassId(string idName) =>
        !string.IsNullOrEmpty(idName)
        && (idName.EndsWith("Bar", StringComparison.OrdinalIgnoreCase)
            || string.Equals(idName, "GlassPiece", StringComparison.OrdinalIgnoreCase));

    internal static void RefreshStockSnapshotIfDue(World server)
    {
        EnsureGlobalTasksLoaded();
        if (server == null || !server.IsCreated) return;
        float now = Time.realtimeSinceStartup;
        int2 basePin = GetBasePin(server);
        int baseRadius = GetBaseRadius();
        if (now < _nextStockRefreshAt && math.all(_stockCachedPin == basePin) && _stockCachedRadius == baseRadius)
            return;

        _nextStockRefreshAt = now + 2.0f;
        _stockCachedPin = basePin;
        _stockCachedRadius = baseRadius;
        _chestItemTotals.Clear();
        int cooked = 0, planks = 0, rawWood = 0, bars = 0, crops = 0;

        Entity host = AIBody.HostEntity(server);
        Entity openChest = AISmartQuickStack.GetHostOpenChestEntity();
        var em = server.EntityManager;
        float2 pinF = (float2)basePin;
        float r2 = (baseRadius + 4f) * (baseRadius + 4f);

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<InventoryAutoTransferEnabledCD>(),
            ComponentType.ReadOnly<ContainedObjectsBuffer>(),
            ComponentType.ReadOnly<InventoryBuffer>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<PlayerGhost>(),
            ComponentType.Exclude<PlayerGraveCD>(),
            ComponentType.Exclude<EnemyCD>(),
            ComponentType.Exclude<CanCraftObjectsBuffer>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (e == Entity.Null || e == host || e == openChest) continue;
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;
                if (math.distancesq(em.GetComponentData<LocalTransform>(e).Position.xz, pinF) > r2) continue;

                var inv = em.GetBuffer<InventoryBuffer>(e, true);
                if (inv.Length == 0) continue;
                var buf = em.GetBuffer<ContainedObjectsBuffer>(e, true);
                int start = math.max(0, inv[0].startIndex);
                int end = math.min(start + inv[0].size, buf.Length);
                for (int s = start; s < end; s++)
                {
                    var od = buf[s].objectData;
                    if (od.objectID == ObjectID.None || od.amount <= 0) continue;
                    _chestItemTotals.TryGetValue(od.objectID, out int prev);
                    _chestItemTotals[od.objectID] = prev + od.amount;

                    string idName = od.objectID.ToString();
                    if (idName.StartsWith("Cooked", StringComparison.OrdinalIgnoreCase))
                    {
                        cooked += od.amount;
                    }
                    else if (IsPlankId(od.objectID, idName))
                    {
                        planks += od.amount;
                    }
                    else if (IsRawWoodId(od.objectID, idName))
                    {
                        rawWood += od.amount;
                    }
                    else if (IsBarOrGlassId(idName))
                    {
                        bars += od.amount;
                    }
                    else if (!AIFarm.IsSeed(server, od.objectID) && AICook.IsIngredient(server, od.objectID))
                    {
                        crops += od.amount;
                    }
                }
            }
        }

        _liveCookedCount = cooked;
        _livePlankCount = planks;
        _liveRawWoodCount = rawWood;
        _liveBarCount = bars;
        _liveCropCount = crops;

        UpdateCapPause(ref _cookCapPaused, cooked, _capCook);
        UpdateCapPause(ref _plankCapPaused, planks, _capPlank);
        UpdateCapPause(ref _woodCapPaused, rawWood, _capWood);
        UpdateCapPause(ref _barCapPaused, bars, _capBar);
        UpdateCapPause(ref _cropCapPaused, crops, _capCrop);
    }

    private static string CurrentWorldKey()
    {
        string wid = AIPlayerSpikeMod.WorldIdNow ?? AIPlayerSpikeMod.WorldId;
        return string.IsNullOrEmpty(wid) ? "default" : wid;
    }

    private static void EnsureWorldPrefsLoaded()
    {
        string wk = CurrentWorldKey();
        if (_worldPrefsLoaded && string.Equals(_cachedWorldKey, wk, StringComparison.Ordinal)) return;
        _cachedWorldKey = wk;
        _worldPrefsLoaded = true;
        try
        {
            int r = PlayerPrefs.GetInt("CombatCompanions_BaseRadius_" + wk, 24);
            _baseRadius = r <= 16 ? 16 : (r >= 32 ? 32 : 24);
            _hasCustomPin = PlayerPrefs.GetInt("CombatCompanions_BaseHasPin_" + wk, 0) == 1;
            _customPin = new int2(
                PlayerPrefs.GetInt("CombatCompanions_BasePinX_" + wk, 0),
                PlayerPrefs.GetInt("CombatCompanions_BasePinY_" + wk, 0));
        }
        catch
        {
            _baseRadius = 24;
            _hasCustomPin = false;
            _customPin = int2.zero;
        }
    }

    internal static bool IsStewardSavedForWorld(AIAgent a)
    {
        if (a == null) return false;
        string wk = CurrentWorldKey();
        if (wk == "default") return false;
        try { return PlayerPrefs.GetInt($"CombatCompanions_Steward_{wk}_{a.Id}", 0) == 1; }
        catch { return false; }
    }

    internal static void SaveStewardForWorld(AIAgent a, bool steward)
    {
        if (a == null) return;
        string wk = CurrentWorldKey();
        if (wk == "default") return;
        try
        {
            PlayerPrefs.SetInt($"CombatCompanions_Steward_{wk}_{a.Id}", steward ? 1 : 0);
            PlayerPrefs.Save();
        }
        catch { }
    }

    internal static bool FarmEnabled { get { EnsureGlobalTasksLoaded(); return _farmEnabled; } }
    internal static bool SmeltEnabled { get { EnsureGlobalTasksLoaded(); return _smeltEnabled; } }
    internal static bool CookEnabled { get { EnsureGlobalTasksLoaded(); return _cookEnabled; } }
    internal static bool StackEnabled { get { EnsureGlobalTasksLoaded(); return _stackEnabled; } }
    internal static bool SweepEnabled { get { EnsureGlobalTasksLoaded(); return _sweepEnabled; } }
    internal static bool WoodEnabled { get { EnsureGlobalTasksLoaded(); return _woodEnabled; } }

    internal static void SetFarmEnabled(bool on)
    {
        EnsureGlobalTasksLoaded();
        _farmEnabled = on;
        try { PlayerPrefs.SetInt(PrefTaskFarm, on ? 1 : 0); PlayerPrefs.Save(); } catch { }
        WakeAllStewards();
    }

    internal static void SetSmeltEnabled(bool on)
    {
        EnsureGlobalTasksLoaded();
        _smeltEnabled = on;
        try { PlayerPrefs.SetInt(PrefTaskSmelt, on ? 1 : 0); PlayerPrefs.Save(); } catch { }
        WakeAllStewards();
    }

    internal static void SetCookEnabled(bool on)
    {
        EnsureGlobalTasksLoaded();
        _cookEnabled = on;
        try { PlayerPrefs.SetInt(PrefTaskCook, on ? 1 : 0); PlayerPrefs.Save(); } catch { }
        WakeAllStewards();
    }

    internal static void SetStackEnabled(bool on)
    {
        EnsureGlobalTasksLoaded();
        _stackEnabled = on;
        try { PlayerPrefs.SetInt(PrefTaskStack, on ? 1 : 0); PlayerPrefs.Save(); } catch { }
        WakeAllStewards();
    }

    internal static void SetSweepEnabled(bool on)
    {
        EnsureGlobalTasksLoaded();
        _sweepEnabled = on;
        try { PlayerPrefs.SetInt(PrefTaskSweep, on ? 1 : 0); PlayerPrefs.Save(); } catch { }
        WakeAllStewards();
    }

    internal static void SetWoodEnabled(bool on)
    {
        EnsureGlobalTasksLoaded();
        _woodEnabled = on;
        try { PlayerPrefs.SetInt(PrefTaskWood, on ? 1 : 0); PlayerPrefs.Save(); } catch { }
        WakeAllStewards();
    }

    internal static int GetBaseRadius()
    {
        EnsureWorldPrefsLoaded();
        return _baseRadius;
    }

    internal static void SetBaseRadius(int radius)
    {
        EnsureWorldPrefsLoaded();
        int clamped = radius <= 16 ? 16 : (radius >= 32 ? 32 : 24);
        _baseRadius = clamped;
        string wk = CurrentWorldKey();
        try
        {
            PlayerPrefs.SetInt("CombatCompanions_BaseRadius_" + wk, _baseRadius);
            PlayerPrefs.Save();
        }
        catch { }
        _nextUiStatsProbeAt = 0f;
        _nextBaseOccRefreshAt = 0f;
        _nextTopologyRefreshAt = 0f;
        _nextStockRefreshAt = 0f;
        WakeAllStewards();
        AIPlayerSpikeMod.Log($"BASE-STEWARD: radius set to {_baseRadius} tiles (world={wk})");
    }

    internal static int2 GetBasePin(World server, out bool isCustom)
    {
        EnsureWorldPrefsLoaded();
        if (_hasCustomPin)
        {
            isCustom = true;
            return _customPin;
        }
        isCustom = false;
        try
        {
            var wb = AIBase.WorldBase();
            if (wb.set) return new int2(wb.x, wb.y);
        }
        catch { }
        return int2.zero;
    }

    internal static int2 GetBasePin(World server) => GetBasePin(server, out _);

    internal static void SetBasePin(World server, int x, int y)
    {
        EnsureWorldPrefsLoaded();
        _hasCustomPin = true;
        _customPin = new int2(x, y);
        string wk = CurrentWorldKey();
        try
        {
            PlayerPrefs.SetInt("CombatCompanions_BaseHasPin_" + wk, 1);
            PlayerPrefs.SetInt("CombatCompanions_BasePinX_" + wk, x);
            PlayerPrefs.SetInt("CombatCompanions_BasePinY_" + wk, y);
            PlayerPrefs.Save();
        }
        catch { }

        try
        {
            if (server != null && server.IsCreated)
            {
                for (int i = 0; i < AIAgent.All.Length; i++)
                {
                    var ag = AIAgent.All[i];
                    if (!AIPlayerSpikeMod.IsJoined(ag)) continue;
                    Entity p = AIPlayerSpikeMod.ServerPlayerOf(ag);
                    if (p != Entity.Null)
                    {
                        using (AIAgent.Enter(ag))
                            AIBase.ChangeWorldBase(server, p, AIWorldBaseRules.MoveMain, _customPin, false, float.MaxValue, "BaseSteward pin");
                        break;
                    }
                }
            }
        }
        catch { }

        _nextUiStatsProbeAt = 0f;
        _nextBaseOccRefreshAt = 0f;
        _nextTopologyRefreshAt = 0f;
        _nextStockRefreshAt = 0f;
        ClearAllCooldownsAndWake();
        AIPlayerSpikeMod.Log($"BASE-STEWARD: base pinned at ({x},{y}) (world={wk})");
    }

    internal static void ResetBasePinToCore(World server)
    {
        EnsureWorldPrefsLoaded();
        _hasCustomPin = false;
        _customPin = int2.zero;
        string wk = CurrentWorldKey();
        try
        {
            PlayerPrefs.DeleteKey("CombatCompanions_BaseHasPin_" + wk);
            PlayerPrefs.DeleteKey("CombatCompanions_BasePinX_" + wk);
            PlayerPrefs.DeleteKey("CombatCompanions_BasePinY_" + wk);
            PlayerPrefs.Save();
        }
        catch { }

        try
        {
            if (server != null && server.IsCreated)
            {
                for (int i = 0; i < AIAgent.All.Length; i++)
                {
                    var ag = AIAgent.All[i];
                    if (!AIPlayerSpikeMod.IsJoined(ag)) continue;
                    Entity p = AIPlayerSpikeMod.ServerPlayerOf(ag);
                    if (p != Entity.Null)
                    {
                        using (AIAgent.Enter(ag))
                            AIBase.ChangeWorldBase(server, p, AIWorldBaseRules.MoveMain, int2.zero, true, float.MaxValue, "BaseSteward reset core");
                        break;
                    }
                }
            }
        }
        catch { }

        _nextUiStatsProbeAt = 0f;
        _nextBaseOccRefreshAt = 0f;
        _nextTopologyRefreshAt = 0f;
        _nextStockRefreshAt = 0f;
        ClearAllCooldownsAndWake();
        AIPlayerSpikeMod.Log($"BASE-STEWARD: base pin reset to Core (0,0) (world={wk})");
    }

    private static void WakeAllStewards()
    {
        foreach (var kv in _states)
            kv.Value.NextScanAt = 0f;
    }

    private static void ClearAllCooldownsAndWake()
    {
        foreach (var kv in _states)
        {
            kv.Value.NextScanAt = 0f;
            kv.Value.FailedTileCooldowns.Clear();
            kv.Value.FailedEntityCooldowns.Clear();
        }
    }

    internal static void ResetAgent(AIAgent a)
    {
        var st = StateOf(a);
        st.NextScanAt = 0f;
        st.PendingQuickStack = false;
        st.PendingCook = false;
        st.PendingCookUntil = 0f;
        st.Task = StewardTaskKind.Guarding;
        st.ActiveSkillRef = null;
        st.ReservedStation = Entity.Null;
        st.ReservedTiles.Clear();
        st.LastShortage = ShortageFlags.None;
    }

    internal static void OnEnterSteward(World server, Entity player, AIAgent a, bool teleportIfFar)
    {
        ResetAgent(a);
        if (!teleportIfFar || server == null || !server.IsCreated || player == Entity.Null) return;
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasComponent<LocalTransform>(player)) return;

        int2 pin = GetBasePin(server);
        float dist = math.distance(em.GetComponentData<LocalTransform>(player).Position.xz, (float2)pin);
        if (dist > GetBaseRadius() + 4f)
            TeleportToBasePin(server, player, a, Time.realtimeSinceStartup, "steward-assigned");
    }

    internal static bool IsBusyWithSkill(AIAgent a)
    {
        if (a == null || !AICombatCommander.IsBaseSteward(a)) return false;
        using (AIAgent.Enter(a))
        {
            var cur = AIBody.PeekCurrent();
            return cur != null && cur.Status == SkillStatus.Running;
        }
    }

    internal static int CountActiveStewards()
    {
        int n = 0;
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            if (AICombatCommander.IsBaseSteward(ag) || (!AIPlayerSpikeMod.IsJoined(ag) && AIPlayerSpikeMod.IsActive(ag) && IsStewardSavedForWorld(ag)))
                n++;
        }
        return n;
    }

    internal static ShortageFlags GetCombinedShortages()
    {
        ShortageFlags flags = ShortageFlags.None;
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            if (!AIPlayerSpikeMod.IsJoined(ag) || !AICombatCommander.IsBaseSteward(ag)) continue;
            flags |= StateOf(ag).LastShortage;
        }
        if ((flags & ShortageFlags.NoWaterCan) != 0)
        {
            var server = Manager.ecs != null ? Manager.ecs.ServerWorld : null;
            if (server != null && server.IsCreated)
            {
                for (int i = 0; i < AIAgent.All.Length; i++)
                {
                    var ag = AIAgent.All[i];
                    if (!AIPlayerSpikeMod.IsJoined(ag) || !AICombatCommander.IsBaseSteward(ag)) continue;
                    Entity p = AIPlayerSpikeMod.ServerPlayerOf(ag);
                    if (p != Entity.Null && AIFarm.WaterCan(server, p, out _, out _, out _, out _))
                    {
                        flags &= ~ShortageFlags.NoWaterCan;
                        break;
                    }
                }
            }
        }
        return flags;
    }

    internal static bool HasAnyShortage() => GetCombinedShortages() != ShortageFlags.None;

    internal static string GetCompanionStatusShort(AIAgent a)
    {
        if (a == null) return "";
        if (!AIPlayerSpikeMod.IsActive(a)) return AILoc.T("ui.offline");
        if (!AIPlayerSpikeMod.IsJoined(a)) return AILoc.T("steward.joining");
        if (!AICombatCommander.IsBaseSteward(a))
        {
            bool fighting = AICombatCommander.ModeOf(a) == AICombatCommander.CompanionMode.CombatAssist;
            return fighting ? AILoc.T("steward.in_party") : AILoc.T("ui.mode_idle");
        }
        switch (StateOf(a).Task)
        {
            case StewardTaskKind.Returning: return AILoc.T("steward.task_return");
            case StewardTaskKind.Fighting: return AILoc.T("steward.task_defend");
            case StewardTaskKind.Harvesting: return AILoc.T("steward.task_harvest");
            case StewardTaskKind.Watering: return AILoc.T("steward.task_water");
            case StewardTaskKind.RefillingCan: return AILoc.T("steward.task_fill");
            case StewardTaskKind.Planting: return AILoc.T("steward.task_plant");
            case StewardTaskKind.FetchingItems: return AILoc.T("steward.task_fetch");
            case StewardTaskKind.SmeltTake: return AILoc.T("steward.task_smelt_take");
            case StewardTaskKind.SmeltPut: return AILoc.T("steward.task_smelt_put");
            case StewardTaskKind.QuickStacking: return AILoc.T("steward.task_stack");
            case StewardTaskKind.CookTake: return AILoc.T("steward.task_cook_take");
            case StewardTaskKind.CookPut: return AILoc.T("steward.task_cook_put");
            case StewardTaskKind.Sweeping: return LocOr("steward.task_sweep", "กำลังเก็บของตก", "Sweeping Loot");
            case StewardTaskKind.FeedingCattle: return LocOr("steward.task_ranch", "กำลังดูแลสัตว์", "Feeding Cattle");
            case StewardTaskKind.Woodcutting: return LocOr("steward.task_wood", "กำลังตัดกิ่งไม้", "Cutting Wood");
            case StewardTaskKind.Resting: return LocOr("steward.task_rest", "พักผ่อนในห้องนอน", "Resting in Room");
            default: return AILoc.T("steward.task_guard");
        }
    }

    internal static void GetShortageBanner(World server, out bool hasWarning, out string line1, out string line2)
    {
        ShortageFlags flags = GetCombinedShortages();
        int stewardCount = CountActiveStewards();

        if (flags != ShortageFlags.None)
        {
            hasWarning = true;
            var items = new List<string>(4);
            if ((flags & ShortageFlags.NoWaterCan) != 0) items.Add(AILoc.T("steward.warn_no_can"));
            if ((flags & ShortageFlags.NoWaterSource) != 0) items.Add(AILoc.T("steward.warn_no_water"));
            if ((flags & ShortageFlags.NoSeeds) != 0) items.Add(AILoc.T("steward.warn_no_seeds"));
            if ((flags & ShortageFlags.NoStorageSpace) != 0) items.Add(AILoc.T("steward.warn_no_chest"));
            line1 = "\u26A0 " + string.Join(" · ", items);
            line2 = AILoc.T("steward.warn_hint");
            return;
        }

        hasWarning = false;
        RefreshUiBaseStats(server);
        if (stewardCount == 0)
            line1 = AILoc.T("steward.none_assigned");
        else
            line1 = AILoc.F("steward.ready_fmt", stewardCount, AIAgent.All.Length);
        line2 = AILoc.F("steward.stats_fmt", _uiPlotsCount, _uiStationsCount, _uiPotsCount, _uiChestsCount);
    }

    private static void RefreshUiBaseStats(World server)
    {
        if (server == null || !server.IsCreated) return;
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            if (AIPlayerSpikeMod.IsJoined(ag) && AICombatCommander.IsBaseSteward(ag))
            {
                var st = StateOf(ag);
                if (st.LastPlotsCount > 0 || st.LastStationsCount > 0 || st.LastPotsCount > 0 || st.LastChestsCount > 0)
                {
                    _uiPlotsCount = st.LastPlotsCount;
                    _uiStationsCount = st.LastStationsCount;
                    _uiPotsCount = st.LastPotsCount;
                    _uiChestsCount = st.LastChestsCount;
                    return;
                }
            }
        }
        float now = Time.unscaledTime;
        if (now < _nextUiStatsProbeAt) return;
        _nextUiStatsProbeAt = now + 1.8f;

        try
        {
            int2 pin = GetBasePin(server);
            int rad = GetBaseRadius();
            int r2 = rad * rad;
            var tr = new AITileReader(server);
            int plots = 0;
            if (tr.Ok)
            {
                for (int dx = -rad; dx <= rad; dx++)
                    for (int dy = -rad; dy <= rad; dy++)
                    {
                        if (dx * dx + dy * dy > r2) continue;
                        if (AIFarm.IsDug(tr, new int2(pin.x + dx, pin.y + dy))) plots++;
                    }
            }
            var em = server.EntityManager;
            float2 pinF = (float2)pin;
            float rf2 = rad * rad;
            int stations = 0, pots = 0;
            using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<CraftingCD>(), ComponentType.ReadOnly<LocalTransform>(), ComponentType.Exclude<Disabled>()))
            using (var ents = q.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < ents.Length; i++)
                {
                    Entity e = ents[i];
                    if (em.HasComponent<PlayerGhost>(e)) continue;
                    if (math.distancesq(em.GetComponentData<LocalTransform>(e).Position.xz, pinF) > rf2) continue;
                    var ct = em.GetComponentData<CraftingCD>(e).craftingType;
                    if (ct == CraftingType.ProcessResources) stations++;
                    else if (ct == CraftingType.Cooking) pots++;
                }
            }
            int chests = 0;
            using (var qc = em.CreateEntityQuery(
                ComponentType.ReadOnly<InventoryAutoTransferEnabledCD>(),
                ComponentType.ReadOnly<LocalTransform>(),
                ComponentType.Exclude<PlayerGhost>(),
                ComponentType.Exclude<EnemyCD>(),
                ComponentType.Exclude<CanCraftObjectsBuffer>(),
                ComponentType.Exclude<Disabled>()))
            using (var cents = qc.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < cents.Length; i++)
                    if (math.distancesq(em.GetComponentData<LocalTransform>(cents[i]).Position.xz, pinF) <= rf2) chests++;
            }
            _uiPlotsCount = plots;
            _uiStationsCount = stations;
            _uiPotsCount = pots;
            _uiChestsCount = chests;
        }
        catch { }
    }

    internal static int RecallAllStewardsToBase(World server)
    {
        if (server == null || !server.IsCreated) return 0;
        float now = Time.realtimeSinceStartup;
        int count = 0;
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            if (!AIPlayerSpikeMod.IsJoined(ag) || !AICombatCommander.IsBaseSteward(ag)) continue;
            Entity p = AIPlayerSpikeMod.ServerPlayerOf(ag);
            if (p == Entity.Null) continue;
            using (AIAgent.Enter(ag))
            {
                if (TeleportToBasePin(server, p, ag, now, "steward-recall"))
                    count++;
            }
        }
        return count;
    }

    internal static bool TeleportToBasePin(World server, Entity player, AIAgent agent, float now, string why)
    {
        var em = server.EntityManager;
        if (!em.Exists(player) || !AIPlayerSpikeMod.IsAiPlayer(player)) return false;
        if (!em.HasComponent<PlayerState.PlayerStateCD>(player) || !em.HasComponent<PlayerState.TeleportingStateCD>(player))
            return false;

        var ps = em.GetComponentData<PlayerState.PlayerStateCD>(player);
        if (ps.HasAnyState(PlayerState.PlayerStateEnum.Teleporting) || ps.IsNextState(PlayerState.PlayerStateEnum.Teleporting))
            return false;

        int2 pin = GetBasePin(server);
        int idx = agent != null ? agent.Index : 0;
        float2 off = GetStandOffset(idx);
        int2 aim = pin + new int2((int)math.round(off.x), (int)math.round(off.y));
        if (IsCoreFootprint(aim))
            aim = new int2(off.x >= 0f ? 4 : -4, off.y >= 0f ? 4 : -4);

        int2 to = AITestControl.NearestWalkable(server, aim, skipCenter: false, out bool found);
        if (!found || IsCoreFootprint(to))
            to = AITestControl.NearestWalkable(server, new int2(pin.x + 4, pin.y - 3), skipCenter: false, out found);
        if (!found) return false;

        AIBody.Stop(server, player, now, why, hard: true);
        AIBrain.CancelPendingChoices(why);
        AIMobilityAssist.Reset(agent);

        ps.SetNextState(PlayerState.PlayerStateEnum.Teleporting, true);
        em.SetComponentData(player, ps);
        var ts = em.GetComponentData<PlayerState.TeleportingStateCD>(player);
        ts.targetPosition = new Vector3(to.x, 0f, to.y);
        em.SetComponentData(player, ts);

        var st = StateOf(agent);
        st.NextTeleportAt = now + 8f;
        st.NextScanAt = now + 1.2f;
        AIPlayerSpikeMod.Log($"BASE-STEWARD: teleport {agent?.Name} ({why}) -> base ({to.x},{to.y})");
        return true;
    }

    // ---- Main Steward Loop (called from AICombatCommander.Tick when Mode == BaseSteward) ----
    internal static void Tick(World server, Entity player, float now)
    {
        var agent = AIAgent.Cur;
        if (agent == null || server == null || !server.IsCreated || player == Entity.Null) return;
        Entity host = AIBody.HostEntity(server);
        if (player == host || !AIPlayerSpikeMod.IsAiPlayer(player)) return;

        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasComponent<LocalTransform>(player)) return;

        var st = StateOf(agent);
        var curSkill = AIBody.PeekCurrent();

        // 0. Yield immediately to active Combat / SelfDefence / EatSkill so base intruders are defeated safely.
        if (AIBrain.InCombatNow || AICombatChoices.On
            || (curSkill != null && curSkill.Status == SkillStatus.Running && (curSkill is CombatScriptSkill || curSkill is EatSkill)))
        {
            st.Task = StewardTaskKind.Fighting;
            st.ReservedStation = Entity.Null;
            st.ReservedTiles.Clear();
            return;
        }

        // Clear any leftover external goal (keep GoalKind.None so AIBrain stays in lightweight idle/self-defence).
        if (AIBrain.Goal.IsReal)
            AIGoals.ClearGoal(new GoalEnd("base steward active", "cancelled") { By = EndBy.Host });

        // 1. Keep active Steward skill running without scanning every frame (locks 60 FPS).
        if (curSkill != null && curSkill.Status == SkillStatus.Running && ReferenceEquals(curSkill, st.ActiveSkillRef))
            return;

        // Detect skill completion / failure / partial-failure from previous steward action.
        if (st.ActiveSkillRef != null && !ReferenceEquals(curSkill, st.ActiveSkillRef))
        {
            var ended = st.ActiveSkillRef;
            st.ActiveSkillRef = null;
            if (ended.Status == SkillStatus.Failed)
            {
                foreach (var t in st.ReservedTiles)
                    st.FailedTileCooldowns[t] = now + 30f;
                if (st.ReservedStation != Entity.Null)
                    st.FailedEntityCooldowns[st.ReservedStation] = now + 30f;
            }
            else if (ended is FarmSkill fs && fs.PartlyFailed)
            {
                var counted = fs.CountedTiles;
                foreach (var t in st.ReservedTiles)
                {
                    if (!CollectionContainsTile(counted, t))
                        st.FailedTileCooldowns[t] = now + 180f;
                }
            }
            st.ReservedStation = Entity.Null;
            st.ReservedTiles.Clear();

            // Wake quickly after harvest/smelt-take/cook-take/wood-cut/sweep/chest-arrival or ingredient fetch for cooking!
            if (ended.Status == SkillStatus.Done
                && ((StackEnabled && (st.PendingQuickStack || st.Task == StewardTaskKind.QuickStacking))
                    || (CookEnabled && st.PendingCook)))
            {
                st.NextScanAt = math.min(st.NextScanAt, now + 0.15f);
            }
        }

        if (st.PendingCook && now >= st.PendingCookUntil)
            st.PendingCook = false;

        // Staggered idle throttle + max 1 steward scan per frame -> prevents 39-55ms double-scan hitches.
        if (now < st.NextScanAt) return;
        int curFrame = Time.frameCount;
        if (_lastStewardScanFrame == curFrame) return;
        _lastStewardScanFrame = curFrame;
        st.NextScanAt = now + 1.25f + agent.Index * 0.31f;

        PruneCooldowns(em, st, now);
        RefreshStockSnapshotIfDue(server);

        float3 mePos3 = em.GetComponentData<LocalTransform>(player).Position;
        float2 mePos = mePos3.xz;
        int2 basePin = GetBasePin(server);
        int baseRadius = GetBaseRadius();
        float distToBase = math.distance(mePos, (float2)basePin);

        // 1B. Only yield to UNFENCED base intruders with an open 4-way walkable path (ignores passive/fenced ranch monsters outside walls/fences)
        if (!AIBrain.CombatScriptRecoveryWait
            && TryFindNearestUnfencedBaseIntruder(server, em, player, mePos3, basePin, baseRadius, now, out Entity intr, out float3 intrPos, out float intrDist))
        {
            bool hasWeapon = false;
            try { hasWeapon = AICombatArms.Spare(server, player, -1) || AICombatArms.PickRangedQuiet(server, player, -1) >= 0; } catch { }
            if (hasWeapon)
            {
                st.Task = StewardTaskKind.Fighting;
                if (intrDist > 4.5f && intrDist <= 18f)
                {
                    int2 intrTile = AIBody.TileOf(intrPos);
                    if (TryStartWalkNearTile(server, player, st, mePos3, intrTile, is2x2Station: false, now, StewardTaskKind.Fighting))
                        return;
                }
                return;
            }
        }

        // 2. Return to Base if outside Base Radius (+margin)
        if (distToBase > baseRadius + 4.5f)
        {
            st.Task = StewardTaskKind.Returning;
            if (distToBase > 34f && now >= st.NextTeleportAt)
            {
                if (TeleportToBasePin(server, player, agent, now, "steward-leash"))
                    return;
            }
            float2 off = GetStandOffset(agent.Index);
            int2 aim = basePin + new int2((int)math.round(off.x), (int)math.round(off.y));
            if (TryStartWalkToward(server, player, st, mePos3, aim, now, StewardTaskKind.Returning))
                return;
        }

        // Collect live reservations held by OTHER online Base Stewards
        CollectOtherStewardReservations(agent, out var otherTiles, out var otherStations);

        ShortageFlags shortages = ShortageFlags.None;
        float3 baseCenter3 = new float3(basePin.x, 0f, basePin.y);
        int bagEmpty = AIBody.BagEmptySlots(server, player);

        // If PendingCook is active (just fetched ingredients from chest for a pot), run Cook immediately before Urgent Quick Stack!
        int potsCount = 0;
        if (CookEnabled && st.PendingCook)
        {
            if (TryTickCookSteward(server, agent, player, st, mePos3, basePin, baseRadius, otherStations, now, out potsCount))
            {
                st.LastPotsCount = potsCount;
                return;
            }
            st.PendingCook = false;
        }

        // 3. Urgent Quick Stack (PendingQuickStack, Bag <= 3 empty, OR just walked next to a chest in QuickStacking mode!)
        bool urgentStack = StackEnabled && (st.PendingQuickStack || st.Task == StewardTaskKind.QuickStacking || (bagEmpty >= 0 && bagEmpty <= 3));
        if (urgentStack)
        {
            if (TryRunOrWalkQuickStack(server, agent, player, st, mePos3, baseCenter3, baseRadius, now, ref shortages, bagEmpty))
                return;
            st.PendingQuickStack = false;
        }

        // 4. Farm Steward: Harvest -> Plant / Fetch Seeds -> Water / Fill (STRICTLY NO "hoe" ground digging!)
        int plotsCount = 0;
        if (FarmEnabled)
        {
            if (TryTickFarmSteward(server, agent, player, st, mePos3, basePin, baseRadius, otherTiles, otherStations, now, ref shortages, out plotsCount))
            {
                st.LastShortage = shortages;
                st.LastPlotsCount = plotsCount;
                return;
            }
        }

        // 5. Ranch & Sweeper (Step 3.1): Sweep cattle products & loose drops (> 4.8 tiles from Host) + Top up FeedingTrays
        if (SweepEnabled)
        {
            if (TryTickSweepAndRanchSteward(server, agent, player, st, mePos3, basePin, baseRadius, otherTiles, otherStations, now))
            {
                st.LastShortage = shortages;
                if (plotsCount > 0) st.LastPlotsCount = plotsCount;
                return;
            }
        }

        // 6. Safe Wood Harvest (Step 3.1): Cut ONLY grown bigRoot branches in Base Wood Farms (NEVER hits mother stumps!)
        if (WoodEnabled)
        {
            if (TryTickWoodSteward(server, agent, player, st, mePos3, basePin, baseRadius, otherTiles, now))
            {
                st.LastShortage = shortages;
                if (plotsCount > 0) st.LastPlotsCount = plotsCount;
                return;
            }
        }

        // 7. Smelt Steward: Collect finished outputs -> Refill furnaces/saws / Fetch ore/logs from far base chests
        int stationsCount = 0;
        if (SmeltEnabled)
        {
            if (TryTickSmeltSteward(server, agent, player, st, mePos3, basePin, baseRadius, otherStations, now, out stationsCount))
            {
                st.LastShortage = shortages;
                if (plotsCount > 0) st.LastPlotsCount = plotsCount;
                st.LastStationsCount = stationsCount;
                return;
            }
        }

        // 8. Cook Steward (Step 2): Collect finished dishes -> Cook ingredient pairs / Fetch raw ingredients from base chests
        if (CookEnabled)
        {
            if (TryTickCookSteward(server, agent, player, st, mePos3, basePin, baseRadius, otherStations, now, out potsCount))
            {
                st.LastShortage = shortages;
                if (plotsCount > 0) st.LastPlotsCount = plotsCount;
                if (stationsCount > 0) st.LastStationsCount = stationsCount;
                st.LastPotsCount = potsCount;
                return;
            }
        }

        // 9. Periodic tidy Quick Stack when idle with unprotected items in bag (including surplus cooked dishes > 3!)
        int chestsCount = 0;
        if (StackEnabled && now >= st.NextAutoStackAt)
        {
            st.NextAutoStackAt = now + 8f;
            if (TryRunOrWalkQuickStack(server, agent, player, st, mePos3, baseCenter3, baseRadius, now, ref shortages, bagEmpty, out chestsCount))
            {
                st.LastShortage = shortages;
                st.LastPlotsCount = plotsCount;
                st.LastStationsCount = stationsCount;
                st.LastPotsCount = potsCount;
                st.LastChestsCount = chestsCount;
                return;
            }
        }
        else
        {
            AISmartQuickStack.TryFindMatchingBaseChest(server, agent, player, baseCenter3, baseRadius,
                keepSeedsInBag: FarmEnabled,
                keepCookingIngredients: CookEnabled && st.PendingCook,
                out _, out _, out _, out _, out chestsCount);
        }

        st.LastShortage = shortages;
        st.LastPlotsCount = plotsCount;
        st.LastStationsCount = stationsCount;
        st.LastPotsCount = potsCount;
        st.LastChestsCount = chestsCount;

        // 10. Calmly rest inside assigned bedroom when idle (v1.8.0 hook), else return near Base Pin stand offset (clear of TheCore!)
        if (WarboundAddonApi.TryGetStewardIdleTile(server, agent.Index, out int2 bedTile)
            && math.distance((float2)bedTile, (float2)basePin) <= baseRadius + 3.5f)
        {
            var trRest = new AITileReader(server);
            if (trRest.Ok)
            {
                var baseOccupied = GetBaseOccupiedTiles(server, basePin, baseRadius, now);
                HashSet<int2> blocked = null;
                BigObjectMemory big = null;
                try { blocked = AIObjects.BlockedInView(server, player, out _); } catch { }
                try { big = AIObjects.BigSeen(player); } catch { }
                if (TryPickBedroomStandTile(server, trRest, baseOccupied, blocked, big, otherTiles, st, bedTile, out int2 restTile))
                {
                    if (math.distance(mePos, (float2)restTile) <= 1.85f)
                    {
                        st.Task = StewardTaskKind.Resting;
                        return;
                    }
                    if (TryStartWalkToward(server, player, st, mePos3, restTile, now, StewardTaskKind.Resting))
                        return;
                }
            }
        }

        float2 standHome = (float2)basePin + GetStandOffset(agent.Index);
        if (math.distance(mePos, standHome) > 4.5f)
        {
            int2 homeTile = new int2((int)math.round(standHome.x), (int)math.round(standHome.y));
            if (TryStartWalkToward(server, player, st, mePos3, homeTile, now, StewardTaskKind.Guarding))
                return;
        }
        st.Task = StewardTaskKind.Guarding;
    }

    // Bounded 4-way BFS strictly inside the bedroom (never crosses walls or doors) to pick a walkable stand tile near bedTile.
    private static bool TryPickBedroomStandTile(
        World server,
        AITileReader tr,
        HashSet<int2> baseOccupied,
        HashSet<int2> blocked,
        BigObjectMemory big,
        HashSet<int2> otherTiles,
        AgentStewardState st,
        int2 bedTile,
        out int2 standTile)
    {
        standTile = default;
        var visited = new HashSet<int2>(24);
        var q = new Queue<int2>(24);
        visited.Add(bedTile);
        q.Enqueue(bedTile);
        int2[] dirs = { new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1) };

        while (q.Count > 0 && visited.Count <= 24)
        {
            int2 cur = q.Dequeue();
            if (tr.Walkable(cur)
                && !baseOccupied.Contains(cur)
                && !IsCoreOrObjectBlocked(cur, blocked, big)
                && (otherTiles == null || !otherTiles.Contains(cur))
                && !st.FailedTileCooldowns.ContainsKey(cur))
            {
                standTile = cur;
                return true;
            }
            for (int i = 0; i < dirs.Length; i++)
            {
                if (visited.Count >= 24) break;
                int2 next = cur + dirs[i];
                if (visited.Contains(next)) continue;
                try
                {
                    tr.Read(next, out var cell);
                    if (cell.HasWall) continue;
                    if (AIDoorFacts.FirstAt(server, next).HasValue) continue;
                }
                catch { continue; }
                visited.Add(next);
                q.Enqueue(next);
            }
        }
        return false;
    }

    // ---- Smart Quick Stack Step ----
    private static bool TryRunOrWalkQuickStack(
        World server,
        AIAgent agent,
        Entity player,
        AgentStewardState st,
        float3 mePos3,
        float3 baseCenter3,
        int baseRadius,
        float now,
        ref ShortageFlags shortages,
        int bagEmpty)
    {
        return TryRunOrWalkQuickStack(server, agent, player, st, mePos3, baseCenter3, baseRadius, now, ref shortages, bagEmpty, out _);
    }

    private static bool TryRunOrWalkQuickStack(
        World server,
        AIAgent agent,
        Entity player,
        AgentStewardState st,
        float3 mePos3,
        float3 baseCenter3,
        int baseRadius,
        float now,
        ref ShortageFlags shortages,
        int bagEmpty,
        out int totalChests)
    {
        bool keepSeeds = FarmEnabled;
        bool keepIng = CookEnabled && st.PendingCook;
        bool hasMatch = AISmartQuickStack.TryFindMatchingBaseChest(
            server, agent, player, baseCenter3, baseRadius, keepSeeds, keepIng,
            out Entity bestChest, out int2 chestTile, out float distToChest, out int unprotectedSlots, out totalChests);

        if (unprotectedSlots <= 0)
        {
            st.PendingQuickStack = false;
            return false;
        }

        if (!hasMatch || bestChest == Entity.Null)
        {
            if (bagEmpty >= 0 && bagEmpty <= 2)
                shortages |= ShortageFlags.NoStorageSpace;
            return false;
        }

        if (st.FailedEntityCooldowns.ContainsKey(bestChest))
            return false;

        if (distToChest <= AISmartQuickStack.ChestRadius - 1.2f)
        {
            int moved = AISmartQuickStack.QuickStackSteward(server, agent, keepSeeds, keepIng);
            st.PendingQuickStack = false;
            st.NextAutoStackAt = now + 10f;
            if (moved > 0)
            {
                st.Task = StewardTaskKind.QuickStacking;
                st.NextScanAt = now + 0.6f;
                return true;
            }
            st.FailedEntityCooldowns[bestChest] = now + 45f;
            return false;
        }

        st.ReservedStation = bestChest;
        if (TryStartWalkNearTile(server, player, st, mePos3, chestTile, is2x2Station: false, now, StewardTaskKind.QuickStacking))
            return true;

        st.FailedEntityCooldowns[bestChest] = now + 20f;
        st.ReservedStation = Entity.Null;
        return false;
    }

    // ---- Step 3.1A: Ranch & Ground Drop Sweeper (Milk / Wool / Eggs / Loose Base Drops + FeedingTray Refill) ----
    private static bool TryTickSweepAndRanchSteward(
        World server,
        AIAgent agent,
        Entity player,
        AgentStewardState st,
        float3 mePos3,
        int2 basePin,
        int baseRadius,
        HashSet<int2> otherTiles,
        HashSet<Entity> otherStations,
        float now)
    {
        var em = server.EntityManager;
        float2 pinF = (float2)basePin;
        float2 mePos = mePos3.xz;
        float r2 = baseRadius * baseRadius;

        Entity host = AIBody.HostEntity(server);
        float2 hostPos = (host != Entity.Null && em.Exists(host) && em.HasComponent<LocalTransform>(host))
            ? em.GetComponentData<LocalTransform>(host).Position.xz
            : new float2(99999f, 99999f);
        Entity openEntity = AISmartQuickStack.GetHostOpenChestEntity();

        var tr = new AITileReader(server);
        if (!tr.Ok) return false;
        AITravel.ObserveView(server, player, false);
        var baseOccupied = GetBaseOccupiedTiles(server, basePin, baseRadius, now);
        HashSet<int2> blocked = null;
        BigObjectMemory big = null;
        try { blocked = AIObjects.BlockedInView(server, player, out _); } catch { }
        try { big = AIObjects.BigSeen(player); } catch { }

        // Pass 1: Sweep loose PickUpItemCD drops inside BaseRadius (stays > 4.8 tiles clear of Host!)
        Entity bestDropEnt = Entity.Null;
        int2 bestDropStand = default;
        float bestDropDist = float.MaxValue;

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<PickUpItemCD>(),
            ComponentType.ReadOnly<ContainedObjectsBuffer>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (e == Entity.Null || otherStations.Contains(e) || st.FailedEntityCooldowns.ContainsKey(e)) continue;
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;

                float3 dp = em.GetComponentData<LocalTransform>(e).Position;
                if (math.distancesq(dp.xz, pinF) > r2) continue;

                // Anti-theft guard: never snatch items dropped right around the Host player!
                if (math.distance(dp.xz, hostPos) <= 4.8f) continue;

                var pu = em.GetComponentData<PickUpItemCD>(e);
                if (pu.state == PickUpItemState.HasBeenPickedUp) continue;
                if ((pu.state == PickUpItemState.IsBeingPickedUp || pu.state == PickUpItemState.ForcePickUp)
                    && pu.targetEntity != Entity.Null && pu.targetEntity != player)
                    continue;

                var cBuf = em.GetBuffer<ContainedObjectsBuffer>(e, true);
                if (cBuf.Length == 0 || cBuf[0].objectID == ObjectID.None || cBuf[0].amount <= 0) continue;

                ObjectID itemId = cBuf[0].objectID;
                int itemVar = cBuf[0].variation;
                int roomUnits = RootPull.RoomUnits(server, player, itemId, itemVar);
                if (roomUnits == 0) continue;
                if (roomUnits < 0 && AIBody.BagEmptySlots(server, player) <= 0 && !AIBody.BagHasRoomFor(server, player, itemId))
                    continue;

                int2 dropTile = AIBody.TileOf(dp);
                if (otherTiles.Contains(dropTile) || st.FailedTileCooldowns.ContainsKey(dropTile)) continue;

                // Find a reachable stand tile within auto-pickup magnet radius (<= 1.2f tiles: center first, then 4 cardinal neighbors)
                int2 candStand = default;
                bool foundStand = false;
                if (tr.Walkable(dropTile) && !baseOccupied.Contains(dropTile) && !IsCoreOrObjectBlocked(dropTile, blocked, big)
                    && (AITravel.KnownWalkable(dropTile) || AIVision.CanSee(mePos3, dropTile)))
                {
                    candStand = dropTile;
                    foundStand = true;
                }
                else
                {
                    float bestN = float.MaxValue;
                    for (int d = 0; d < CardinalDirs.Length; d++)
                    {
                        int2 nt = dropTile + CardinalDirs[d];
                        if (!tr.Walkable(nt) || baseOccupied.Contains(nt) || IsCoreOrObjectBlocked(nt, blocked, big)) continue;
                        if (otherTiles.Contains(nt) || st.FailedTileCooldowns.ContainsKey(nt)) continue;
                        if (!AITravel.KnownWalkable(nt) && !AIVision.CanSee(mePos3, nt)) continue;
                        float nd = math.distance(mePos, (float2)nt);
                        if (nd < bestN) { bestN = nd; candStand = nt; foundStand = true; }
                    }
                }
                if (!foundStand) continue;

                float distMe = math.distance(mePos, dp.xz);
                if (distMe < bestDropDist)
                {
                    bestDropDist = distMe;
                    bestDropEnt = e;
                    bestDropStand = candStand;
                }
            }
        }

        if (bestDropEnt != Entity.Null)
        {
            if (math.distance(mePos, (float2)bestDropStand) <= 0.85f)
            {
                // Already standing within pickup magnet range; let PickUpItemSystem pull it in this tick and avoid re-targeting for 8s
                st.FailedEntityCooldowns[bestDropEnt] = now + 8f;
                st.PendingQuickStack = true;
            }
            else
            {
                st.ReservedStation = bestDropEnt;
                var fast = TunnelSkill.FastWalk(bestDropStand, "base sweep");
                var tiles = new List<int2>(1) { bestDropStand };
                if (StartStewardSkill(server, player, st, fast, StewardTaskKind.Sweeping, tiles, bestDropEnt, now))
                {
                    st.PendingQuickStack = true;
                    return true;
                }
                st.FailedEntityCooldowns[bestDropEnt] = now + 20f;
                st.ReservedStation = Entity.Null;
            }
        }

        // Pass 2: Top up Cattle FeedingTrays that already contain a feed sample (1..9 items -> top up to 20)
        using (var qt = em.CreateEntityQuery(
            ComponentType.ReadOnly<ObjectDataCD>(),
            ComponentType.ReadOnly<ContainedObjectsBuffer>(),
            ComponentType.ReadOnly<InventoryBuffer>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<PlayerGhost>(),
            ComponentType.Exclude<EnemyCD>(),
            ComponentType.Exclude<Disabled>()))
        using (var tents = qt.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < tents.Length; i++)
            {
                Entity te = tents[i];
                if (te == Entity.Null || te == host || te == openEntity) continue;
                if (otherStations.Contains(te) || st.FailedEntityCooldowns.ContainsKey(te)) continue;
                if (em.HasComponent<EntityDestroyedCD>(te) && em.IsComponentEnabled<EntityDestroyedCD>(te)) continue;

                ObjectID tid = em.GetComponentData<ObjectDataCD>(te).objectID;
                if (tid == ObjectID.None) continue;
                string tName = tid.ToString();
                if (tName.IndexOf("FeedingTray", StringComparison.OrdinalIgnoreCase) < 0) continue;

                float3 tp = em.GetComponentData<LocalTransform>(te).Position;
                if (math.distancesq(tp.xz, pinF) > r2) continue;

                var invs = em.GetBuffer<InventoryBuffer>(te, true);
                if (invs.Length == 0 || invs[0].cantAddObjectsToInventory) continue;
                int tStart = math.max(0, invs[0].startIndex);
                var tBuf = em.GetBuffer<ContainedObjectsBuffer>(te, true);
                int tEnd = math.min(tStart + invs[0].size, tBuf.Length);
                if (tEnd <= tStart) continue;

                // Only top up trays where the player already placed a preferred feed type (1..9 left)
                ObjectID feedId = ObjectID.None;
                int curFeedAmt = 0;
                int targetTraySlot = tStart;
                for (int s = tStart; s < tEnd; s++)
                {
                    if (tBuf[s].objectID != ObjectID.None && tBuf[s].amount > 0 && tBuf[s].variation == 0)
                    {
                        feedId = tBuf[s].objectID;
                        curFeedAmt += tBuf[s].amount;
                        targetTraySlot = s;
                    }
                }
                if (feedId == ObjectID.None || curFeedAmt >= 10) continue;

                int wantAdd = 20 - curFeedAmt;
                int bagFeedSlot = FindUnlockedBagItemSlot(server, agent, player, feedId);
                int2 trayTile = AIBody.TileOf(tp);

                if (bagFeedSlot >= 0)
                {
                    if (math.distance(mePos, tp.xz) <= 4.2f && AIVision.CanSee(mePos3, trayTile))
                    {
                        var pBuf = em.GetBuffer<ContainedObjectsBuffer>(player, true);
                        int giveAmt = math.min(wantAdd, pBuf[bagFeedSlot].amount);
                        if (giveAmt > 0 && AICraft.QueueInventoryChange(server, player,
                            Create.MoveOrDropAmount(player, bagFeedSlot, te, targetTraySlot, tEnd, giveAmt, mePos3)))
                        {
                            AICombatCommander.InvalidateDurabilityLock(player, bagFeedSlot);
                            AIPlayerSpikeMod.Log($"BASE-STEWARD [{agent.Name}]: topped up FeedingTray ({trayTile.x},{trayTile.y}) with {feedId} x{giveAmt}");
                            st.Task = StewardTaskKind.FeedingCattle;
                            st.NextScanAt = now + 0.8f;
                            return true;
                        }
                        st.FailedEntityCooldowns[te] = now + 45f;
                    }
                    else
                    {
                        st.ReservedStation = te;
                        if (TryStartWalkNearTile(server, player, st, mePos3, trayTile, is2x2Station: false, now, StewardTaskKind.FeedingCattle))
                            return true;
                        st.ReservedStation = Entity.Null;
                    }
                }
                else if (AIBody.BagHasRoomFor(server, player, feedId))
                {
                    int chestAmt = CountItemInChestsWithin(server, new float3(basePin.x, 0f, basePin.y), baseRadius, feedId, host, openEntity, out Entity feedChest, st.FailedEntityCooldowns);
                    if (chestAmt >= 10 && feedChest != Entity.Null)
                    {
                        var fetchSkill = new TakeSkill(feedChest, feedId, math.min(chestAmt, 20));
                        if (StartStewardSkill(server, player, st, fetchSkill, StewardTaskKind.FetchingItems, null, feedChest, now))
                            return true;
                    }
                }
            }
        }

        return false;
    }

    private static int FindUnlockedBagItemSlot(World server, AIAgent agent, Entity player, ObjectID itemId)
    {
        int start = math.max(10, AIInventory.MainStart(server, player));
        int end = AIInventory.MainEnd(server, player);
        for (int s = start; s < end; s++)
        {
            if (AISmartQuickStack.IsSlotLocked(agent.Id, s)) continue;
            if (!AIInventory.Read(server, player, s, out var x)) continue;
            if (x.objectID == itemId && x.variation == 0 && x.amount > 0)
                return s;
        }
        return -1;
    }

    // ---- Step 3.1B: Safe Wood Harvest (Cuts ONLY grown TileType.bigRoot branches; NEVER hits Mother Stumps!) ----
    private static bool TryTickWoodSteward(
        World server,
        AIAgent agent,
        Entity player,
        AgentStewardState st,
        float3 mePos3,
        int2 basePin,
        int baseRadius,
        HashSet<int2> otherTiles,
        float now)
    {
        if (IsWoodCapPaused) return false;
        if (AIFarmRoots.NoHand(server, player) != null) return false;
        if (AIBody.BagEmptySlots(server, player) <= 0 && !AIBody.BagHasRoomFor(server, player, ObjectID.Wood))
            return false;

        var tr = new AITileReader(server);
        if (!tr.Ok) return false;

        var baseOccupied = GetBaseOccupiedTiles(server, basePin, baseRadius, now);
        if (_cachedWoodStumpCenters.Count == 0) return false;

        float2 mePos = mePos3.xz;
        int r2 = baseRadius * baseRadius;

        AITravel.ObserveView(server, player, false);
        HashSet<int2> blocked = null;
        BigObjectMemory big = null;
        try { blocked = AIObjects.BlockedInView(server, player, out _); } catch { }
        try { big = AIObjects.BigSeen(player); } catch { }

        int2 bestRoot = default;
        int2 bestStand = default;
        float bestScore = float.MaxValue;
        bool foundRoot = false;
        var visited = new HashSet<int2>();

        for (int si = 0; si < _cachedWoodStumpCenters.Count; si++)
        {
            int2 center = _cachedWoodStumpCenters[si];
            for (int dx = -8; dx <= 8; dx++)
            {
                for (int dy = -8; dy <= 8; dy++)
                {
                    if (dx * dx + dy * dy > 64) continue;
                    int2 t = new int2(center.x + dx, center.y + dy);
                    int bdx = t.x - basePin.x;
                    int bdy = t.y - basePin.y;
                    if (bdx * bdx + bdy * bdy > r2) continue;
                    if (!visited.Add(t)) continue;

                    // Never touch mother stumps, protected roots, Core footprint, placed objects, or reserved/cooldown tiles!
                    if (_cachedMotherStumpTiles.Contains(t) || IsCoreFootprint(t) || AIEdge.IsProtectedRoot(t)) continue;
                    if (baseOccupied.Contains(t) || otherTiles.Contains(t) || st.FailedTileCooldowns.ContainsKey(t)) continue;

                    tr.Read(t, out var cell);
                    if (!cell.HasRoot || cell.HasWall || cell.HasFence) continue;

                    // Require at least one reachable cardinal stand tile (KnownWalkable or CanSee) so we never target roots behind walls!
                    int2 standForThis = default;
                    float standDist = float.MaxValue;
                    bool hasStand = false;
                    for (int d = 0; d < CardinalDirs.Length; d++)
                    {
                        int2 cand = t + CardinalDirs[d];
                        if (!tr.Walkable(cand) || baseOccupied.Contains(cand) || IsCoreOrObjectBlocked(cand, blocked, big)) continue;
                        if (otherTiles.Contains(cand) || st.FailedTileCooldowns.ContainsKey(cand)) continue;
                        if (!AITravel.KnownWalkable(cand) && !AIVision.CanSee(mePos3, cand)) continue;
                        float cd = math.distance(mePos, (float2)cand);
                        if (cd < standDist)
                        {
                            standDist = cd;
                            standForThis = cand;
                            hasStand = true;
                        }
                    }
                    if (!hasStand) continue;

                    if (standDist < bestScore)
                    {
                        bestScore = standDist;
                        bestRoot = t;
                        bestStand = standForThis;
                        foundRoot = true;
                    }
                }
            }
        }

        if (!foundRoot) return false;

        if (!AIVision.CanSee(mePos3, bestRoot))
        {
            var walkTiles = new List<int2>(2) { bestRoot, bestStand };
            var fast = TunnelSkill.FastWalk(bestStand, "base wood");
            return StartStewardSkill(server, player, st, fast, StewardTaskKind.Woodcutting, walkTiles, Entity.Null, now);
        }

        var rTiles = new List<int2>(1) { bestRoot };
        var rSkill = new RootSkill(bestRoot);
        if (StartStewardSkill(server, player, st, rSkill, StewardTaskKind.Woodcutting, rTiles, Entity.Null, now))
        {
            st.PendingQuickStack = true;
            return true;
        }
        return false;
    }

    // ---- Cook Steward (Step 2: Collect finished dishes + Pair ingredients via AICook.Predict + Fetch from base chests) ----
    private static bool TryTickCookSteward(
        World server,
        AIAgent agent,
        Entity player,
        AgentStewardState st,
        float3 mePos3,
        int2 basePin,
        int baseRadius,
        HashSet<Entity> otherStations,
        float now,
        out int potsInBase)
    {
        potsInBase = 0;
        var em = server.EntityManager;
        float2 pinF = (float2)basePin;
        float2 mePos = mePos3.xz;
        float r2 = baseRadius * baseRadius;
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Entity openEntity = AISmartQuickStack.GetHostOpenChestEntity();
        Entity host = AIBody.HostEntity(server);
        float2 hostPos = (host != Entity.Null && em.Exists(host) && em.HasComponent<LocalTransform>(host))
            ? em.GetComponentData<LocalTransform>(host).Position.xz
            : new float2(99999f, 99999f);

        var pots = new List<(Entity ent, ObjectID id, int2 tile, float distMe, int outIdx, ContainedObjectsBuffer inA, ContainedObjectsBuffer inB, ContainedObjectsBuffer outItem)>();
        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<CraftingCD>(),
            ComponentType.ReadOnly<ObjectDataCD>(),
            ComponentType.ReadOnly<ContainedObjectsBuffer>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (em.HasComponent<PlayerGhost>(e)) continue;
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;
                var cc = em.GetComponentData<CraftingCD>(e);
                if (cc.craftingType != CraftingType.Cooking) continue;

                float3 sp = em.GetComponentData<LocalTransform>(e).Position;
                if (math.distancesq(sp.xz, pinF) > r2) continue;
                potsInBase++;

                if (e == openEntity || otherStations.Contains(e) || st.FailedEntityCooldowns.ContainsKey(e)) continue;
                ObjectID pid = em.GetComponentData<ObjectDataCD>(e).objectID;
                var buf = em.GetBuffer<ContainedObjectsBuffer>(e, true);
                if (pid == ObjectID.None || buf.Length < 2 || cc.outputSlotIndex < 0 || cc.outputSlotIndex >= buf.Length) continue;

                pots.Add((e, pid, AIBody.TileOf(sp), math.distance(mePos, sp.xz), cc.outputSlotIndex, buf[0], buf[1], buf[cc.outputSlotIndex]));
            }
        }

        if (pots.Count == 0) return false;
        pots.Sort((a, b) => a.distMe.CompareTo(b.distMe));

        // Refresh AICook memory for any pots currently visible so IsKnownPot & UseOf stay synchronized
        AICook.Observe(server, player, mePos3, nowUnix);

        // Pass 1: Collect finished cooked dishes (batch threshold >= 3 while actively cooking; immediate when inputs empty!)
        for (int i = 0; i < pots.Count; i++)
        {
            var pInfo = pots[i];
            int outN = pInfo.outItem.objectID == ObjectID.None ? 0 : pInfo.outItem.amount;
            if (outN <= 0) continue;

            int bagRoom = AISmelt.BagRoom(server, player, pInfo.outItem);
            if (bagRoom <= 0) continue;

            bool inputsActive = pInfo.inA.objectID != ObjectID.None && pInfo.inA.amount > 0
                && pInfo.inB.objectID != ObjectID.None && pInfo.inB.amount > 0;
            if (inputsActive)
            {
                var mem = AICook.KnownPotAt(pInfo.tile, pInfo.id);
                if (mem?.rec == null) continue;
                if (pInfo.distMe > 4.5f && outN < 3 && outN < bagRoom) continue;
            }

            if (!AIVision.CanSee(mePos3, pInfo.tile))
            {
                st.ReservedStation = pInfo.ent;
                if (TryStartWalkNearTile(server, player, st, mePos3, pInfo.tile, is2x2Station: true, now, StewardTaskKind.CookTake))
                    return true;
                st.ReservedStation = Entity.Null;
                continue;
            }

            AICook.Observe(server, player, mePos3, nowUnix);
            var pv = AICook.PotsInView(server, player).Find(v => v.entity == pInfo.ent);
            if (pv == null || !AICook.Allows(pv, "take")) continue;

            int takeAmt = math.min(pv.outN, bagRoom);
            if (takeAmt <= 0) continue;

            string potKey = $"pot:{pv.id}@{pv.tile.x},{pv.tile.y}";
            var takeSel = new AICook.Selection
            {
                Pot = pv.entity,
                Mode = "take",
                Where = potKey,
                Tile = pv.tile,
                PotId = pv.id,
                OutputSlot = pv.outIdx,
                Output = pv.outId,
                OutputVariation = pv.outVar,
                Amount = takeAmt,
                FromOther = !AICook.OutputMine(pv),
                InputA = pInfo.inA,
                InputB = pInfo.inB,
                BeforeOutput = pInfo.outItem,
                Key = $"steward:cook:take:{pv.entity.Index}:{pv.entity.Version}:{takeAmt}",
                NormalizedKey = "cook:take:#:#"
            };
            var takeSkill = new CookSkill(takeSel);
            if (StartStewardSkill(server, player, st, takeSkill, StewardTaskKind.CookTake, null, pInfo.ent, now))
            {
                st.PendingQuickStack = true;
                return true;
            }
        }

        // Pass 2: Put / Fill ingredients into usable base pots (or fetch raw ingredients from base chests)
        if (IsCookCapPaused) return false;
        var bagIngs = CollectUnlockedBagIngredients(server, agent, player);

        for (int i = 0; i < pots.Count; i++)
        {
            var pInfo = pots[i];
            int nA = pInfo.inA.objectID == ObjectID.None ? 0 : pInfo.inA.amount;
            int nB = pInfo.inB.objectID == ObjectID.None ? 0 : pInfo.inB.amount;
            int outN = pInfo.outItem.objectID == ObjectID.None ? 0 : pInfo.outItem.amount;
            bool isEmpty = nA == 0 && nB == 0;
            bool isCooking = nA > 0 && nB > 0;
            if (isCooking) continue;

            if (!isEmpty && math.distance(hostPos, (float2)pInfo.tile) <= 2.8f) continue;

            if (isEmpty)
            {
                ObjectID reqDish = outN > 0 ? pInfo.outItem.objectID : ObjectID.None;
                int reqVar = outN > 0 ? pInfo.outItem.variation : 0;
                if (!TryFindBestBagCookPair(server, player, bagIngs, reqDish, reqVar,
                    out int slotA, out var srcA, out int slotB, out var srcB, out var pair, out int maxPairs))
                {
                    continue;
                }

                if (!AIVision.CanSee(mePos3, pInfo.tile))
                {
                    st.ReservedStation = pInfo.ent;
                    if (TryStartWalkNearTile(server, player, st, mePos3, pInfo.tile, is2x2Station: true, now, StewardTaskKind.CookPut))
                        return true;
                    st.ReservedStation = Entity.Null;
                    continue;
                }

                AICook.Observe(server, player, mePos3, nowUnix);
                var pv = AICook.PotsInView(server, player).Find(v => v.entity == pInfo.ent);
                if (pv == null || !pv.Empty || !AICook.Allows(pv, "put")) continue;
                if (pv.outN > 0 && (pv.outId != pair.dish || pv.outVar != pair.variation)) continue;

                int room0 = AISmelt.SlotRoom(server, pv.entity, 0, srcA);
                int room1 = AISmelt.SlotRoom(server, pv.entity, 1, srcB);
                int putAmt = math.min(AICook.MaxPairs, math.min(maxPairs, math.min(math.min(room0, room1), 9999 - pv.outN)));
                if (putAmt <= 0) continue;

                string potKey = $"pot:{pv.id}@{pv.tile.x},{pv.tile.y}";
                var putSel = new AICook.Selection
                {
                    Pot = pv.entity,
                    Mode = "put",
                    Where = potKey,
                    Tile = pv.tile,
                    PotId = pv.id,
                    OutputSlot = pv.outIdx,
                    A = srcA.objectID,
                    VarA = srcA.variation,
                    SlotA = slotA,
                    SourceA = srcA,
                    B = srcB.objectID,
                    VarB = srcB.variation,
                    SlotB = slotB,
                    SourceB = srcB,
                    Output = pair.dish,
                    OutputVariation = pair.variation,
                    Amount = putAmt,
                    InputA = pInfo.inA,
                    InputB = pInfo.inB,
                    BeforeOutput = pInfo.outItem,
                    Key = $"steward:cook:put:{pv.entity.Index}:{pv.entity.Version}:{srcA.objectID}:{srcB.objectID}:{putAmt}",
                    NormalizedKey = $"cook:put:#:#:{srcA.objectID}:{srcB.objectID}"
                };
                var putSkill = new CookSkill(putSel);
                if (StartStewardSkill(server, player, st, putSkill, StewardTaskKind.CookPut, null, pInfo.ent, now))
                {
                    st.PendingCook = false;
                    return true;
                }
            }
            else
            {
                var mem = AICook.KnownPotAt(pInfo.tile, pInfo.id);
                if (mem?.rec == null) continue;

                if (!AIVision.CanSee(mePos3, pInfo.tile))
                {
                    st.ReservedStation = pInfo.ent;
                    if (TryStartWalkNearTile(server, player, st, mePos3, pInfo.tile, is2x2Station: true, now, StewardTaskKind.CookPut))
                        return true;
                    st.ReservedStation = Entity.Null;
                    continue;
                }

                AICook.Observe(server, player, mePos3, nowUnix);
                var pv = AICook.PotsInView(server, player).Find(v => v.entity == pInfo.ent);
                if (pv == null || pv.Empty || pv.Cooking || AICook.UseOf(pv).Kind != PotUseKind.Mine) continue;

                int emptySlot = pv.nA > 0 ? 1 : 0;
                ObjectID existingId = pv.nA > 0 ? pv.inA : pv.inB;
                int existingN = pv.nA > 0 ? pv.nA : pv.nB;

                int partnerBagIdx = -1;
                AICook.Pair fillPair = null;
                for (int bi = 0; bi < bagIngs.Count; bi++)
                {
                    var candIng = bagIngs[bi];
                    var fp = emptySlot == 0 ? AICook.Predict(server, candIng.item.objectID, existingId) : AICook.Predict(server, existingId, candIng.item.objectID);
                    if (fp == null || !fp.better) continue;
                    if (pv.outN > 0 && (pv.outId != fp.dish || pv.outVar != fp.variation)) continue;
                    partnerBagIdx = bi;
                    fillPair = fp;
                    break;
                }

                string potKey = $"pot:{pv.id}@{pv.tile.x},{pv.tile.y}";
                if (partnerBagIdx >= 0 && fillPair != null && AICook.Allows(pv, "fill"))
                {
                    var pSrc = bagIngs[partnerBagIdx];
                    int room = AISmelt.SlotRoom(server, pv.entity, emptySlot, pSrc.item);
                    int fillAmt = math.min(AICook.MaxPairs, math.min(existingN, math.min(pSrc.item.amount, math.min(room, 9999 - pv.outN))));
                    if (fillAmt > 0)
                    {
                        var fillSel = new AICook.Selection
                        {
                            Pot = pv.entity,
                            Mode = "fill",
                            Where = potKey,
                            Tile = pv.tile,
                            PotId = pv.id,
                            OutputSlot = pv.outIdx,
                            TargetSlot = emptySlot,
                            A = pSrc.item.objectID,
                            VarA = pSrc.item.variation,
                            SlotA = pSrc.slot,
                            SourceA = pSrc.item,
                            Output = fillPair.dish,
                            OutputVariation = fillPair.variation,
                            Amount = fillAmt,
                            InputA = pInfo.inA,
                            InputB = pInfo.inB,
                            BeforeOutput = pInfo.outItem,
                            Key = $"steward:cook:fill:{pv.entity.Index}:{emptySlot}:{fillAmt}",
                            NormalizedKey = "cook:fill:#:#"
                        };
                        if (StartStewardSkill(server, player, st, new CookSkill(fillSel), StewardTaskKind.CookPut, null, pInfo.ent, now))
                        {
                            st.PendingCook = false;
                            return true;
                        }
                    }
                }
                else if (AICook.Allows(pv, "clear"))
                {
                    int occSlot = pv.nA > 0 ? 0 : 1;
                    var occBuf = occSlot == 0 ? pInfo.inA : pInfo.inB;
                    int bagRoom = AISmelt.BagRoom(server, player, occBuf);
                    int clrAmt = math.min(occBuf.amount, bagRoom);
                    if (clrAmt > 0)
                    {
                        var clrSel = new AICook.Selection
                        {
                            Pot = pv.entity,
                            Mode = "clear",
                            Where = potKey,
                            Tile = pv.tile,
                            PotId = pv.id,
                            OutputSlot = pv.outIdx,
                            TargetSlot = occSlot,
                            Output = occBuf.objectID,
                            OutputVariation = occBuf.variation,
                            Amount = clrAmt,
                            InputA = pInfo.inA,
                            InputB = pInfo.inB,
                            BeforeOutput = pInfo.outItem,
                            Key = $"steward:cook:clear:{pv.entity.Index}:{occSlot}:{clrAmt}",
                            NormalizedKey = "cook:clear:#:#"
                        };
                        if (StartStewardSkill(server, player, st, new CookSkill(clrSel), StewardTaskKind.CookTake, null, pInfo.ent, now))
                            return true;
                    }
                }
            }
        }

        // Pass 3: If an empty pot is ready in BaseRadius and Steward has bag room, fetch a cookable ingredient pair from Base Chests!
        bool hasEmptyPot = false;
        ObjectID emptyPotReqDish = ObjectID.None;
        int emptyPotReqVar = 0;
        for (int i = 0; i < pots.Count; i++)
        {
            var pInfo = pots[i];
            int nA = pInfo.inA.objectID == ObjectID.None ? 0 : pInfo.inA.amount;
            int nB = pInfo.inB.objectID == ObjectID.None ? 0 : pInfo.inB.amount;
            if (nA == 0 && nB == 0)
            {
                hasEmptyPot = true;
                int outN = pInfo.outItem.objectID == ObjectID.None ? 0 : pInfo.outItem.amount;
                if (outN == 0) { emptyPotReqDish = ObjectID.None; emptyPotReqVar = 0; break; }
                emptyPotReqDish = pInfo.outItem.objectID;
                emptyPotReqVar = pInfo.outItem.variation;
            }
        }

        if (hasEmptyPot && AIBody.BagEmptySlots(server, player) >= 2)
        {
            if (TryFindCookIngredientFetchFromChests(server, player, st, basePin, baseRadius, bagIngs, emptyPotReqDish, emptyPotReqVar,
                host, openEntity, out Entity ingChest, out ObjectID fetchIngId, out int fetchIngAmt))
            {
                var fetchSkill = new TakeSkill(ingChest, fetchIngId, fetchIngAmt);
                if (StartStewardSkill(server, player, st, fetchSkill, StewardTaskKind.FetchingItems, null, ingChest, now))
                {
                    st.PendingCook = true;
                    st.PendingCookUntil = now + 25f;
                    return true;
                }
            }
        }

        return false;
    }

    private static List<(int slot, ContainedObjectsBuffer item)> CollectUnlockedBagIngredients(World server, AIAgent agent, Entity player)
    {
        var list = new List<(int slot, ContainedObjectsBuffer item)>();
        int start = AIInventory.MainStart(server, player);
        int end = AIInventory.MainEnd(server, player);
        for (int s = start; s < end; s++)
        {
            if (AISmartQuickStack.IsSlotLocked(agent.Id, s)) continue;
            if (!AIInventory.Read(server, player, s, out var x) || x.objectID == ObjectID.None || x.amount <= 0) continue;
            if (!AICook.IsIngredient(server, x.objectID)) continue;
            if (_resRawFood > 0 && _chestItemTotals.TryGetValue(x.objectID, out int inChest) && inChest > 0 && inChest < _resRawFood)
                continue;
            list.Add((s, x));
        }
        return list;
    }

    private static bool TryFindBestBagCookPair(
        World server,
        Entity player,
        List<(int slot, ContainedObjectsBuffer item)> ings,
        ObjectID reqDish,
        int reqVar,
        out int bestSlotA,
        out ContainedObjectsBuffer bestSrcA,
        out int bestSlotB,
        out ContainedObjectsBuffer bestSrcB,
        out AICook.Pair bestPair,
        out int bestMaxPairs)
    {
        bestSlotA = -1;
        bestSlotB = -1;
        bestSrcA = default;
        bestSrcB = default;
        bestPair = null;
        bestMaxPairs = 0;

        if (ings == null || ings.Count == 0) return false;
        int bestGain = int.MinValue;
        int bestHunger = int.MinValue;

        for (int i = 0; i < ings.Count; i++)
        {
            var a = ings[i];
            for (int j = i; j < ings.Count; j++)
            {
                var b = ings[j];
                int srcPairs = a.slot == b.slot ? a.item.amount / 2 : math.min(a.item.amount, b.item.amount);
                if (srcPairs <= 0) continue;

                var p = AICook.Predict(server, a.item.objectID, b.item.objectID);
                if (p == null || !p.better) continue;
                if (reqDish != ObjectID.None && (p.dish != reqDish || p.variation != reqVar)) continue;

                int gain = p.cookedHunger - p.rawA - p.rawB;
                if (bestPair == null || gain > bestGain || (gain == bestGain && p.cookedHunger > bestHunger))
                {
                    bestGain = gain;
                    bestHunger = p.cookedHunger;
                    bestPair = p;
                    bestSlotA = a.slot;
                    bestSrcA = a.item;
                    bestSlotB = b.slot;
                    bestSrcB = b.item;
                    bestMaxPairs = srcPairs;
                }
            }
        }
        return bestPair != null && bestMaxPairs > 0;
    }

    private static bool TryFindCookIngredientFetchFromChests(
        World server,
        Entity player,
        AgentStewardState st,
        int2 basePin,
        int baseRadius,
        List<(int slot, ContainedObjectsBuffer item)> bagIngs,
        ObjectID reqDish,
        int reqVar,
        Entity host,
        Entity openChest,
        out Entity fetchChest,
        out ObjectID fetchId,
        out int fetchAmt)
    {
        fetchChest = Entity.Null;
        fetchId = ObjectID.None;
        fetchAmt = 0;

        var bagTotals = new Dictionary<ObjectID, int>();
        for (int i = 0; i < bagIngs.Count; i++)
        {
            var it = bagIngs[i].item;
            if (it.variation != 0) continue;
            bagTotals.TryGetValue(it.objectID, out int cur);
            bagTotals[it.objectID] = cur + it.amount;
        }

        var chestTotals = new Dictionary<ObjectID, (int total, Entity bestChest, int bestAmt)>();
        var em = server.EntityManager;
        float2 pinF = (float2)basePin;
        float r2 = baseRadius * baseRadius;

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<InventoryAutoTransferEnabledCD>(),
            ComponentType.ReadOnly<ContainedObjectsBuffer>(),
            ComponentType.ReadOnly<InventoryBuffer>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<PlayerGhost>(),
            ComponentType.Exclude<EnemyCD>(),
            ComponentType.Exclude<CanCraftObjectsBuffer>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (e == Entity.Null || e == host || e == openChest || st.FailedEntityCooldowns.ContainsKey(e)) continue;
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;
                if (math.distancesq(em.GetComponentData<LocalTransform>(e).Position.xz, pinF) > r2) continue;

                var inv = em.GetBuffer<InventoryBuffer>(e, true);
                if (inv.Length == 0) continue;
                var buf = em.GetBuffer<ContainedObjectsBuffer>(e, true);
                int end = math.min(inv[0].startIndex + inv[0].size, buf.Length);

                var perChest = new Dictionary<ObjectID, int>();
                for (int s = inv[0].startIndex; s < end; s++)
                {
                    ObjectID id = buf[s].objectID;
                    int amt = buf[s].amount;
                    if (id == ObjectID.None || amt <= 0 || buf[s].variation != 0) continue;
                    if (!AICook.IsIngredient(server, id)) continue;
                    perChest.TryGetValue(id, out int cCur);
                    perChest[id] = cCur + amt;
                }
                foreach (var kv in perChest)
                {
                    chestTotals.TryGetValue(kv.Key, out var prev);
                    if (kv.Value > prev.bestAmt)
                        chestTotals[kv.Key] = (prev.total + kv.Value, e, kv.Value);
                    else
                        chestTotals[kv.Key] = (prev.total + kv.Value, prev.bestChest, prev.bestAmt);
                }
            }
        }

        if (_resRawFood > 0 && chestTotals.Count > 0)
        {
            var keys = new List<ObjectID>(chestTotals.Keys);
            for (int ki = 0; ki < keys.Count; ki++)
            {
                var k = keys[ki];
                var v = chestTotals[k];
                int surplus = v.total - _resRawFood;
                if (surplus <= 0) chestTotals.Remove(k);
                else chestTotals[k] = (surplus, v.bestChest, math.min(v.bestAmt, surplus));
            }
        }

        if (chestTotals.Count == 0) return false;

        var allIds = new List<ObjectID>();
        foreach (var k in bagTotals.Keys) if (!allIds.Contains(k)) allIds.Add(k);
        foreach (var k in chestTotals.Keys) if (!allIds.Contains(k)) allIds.Add(k);

        AICook.Pair bestPair = null;
        int bestGain = int.MinValue;
        ObjectID chosenFetchId = ObjectID.None;
        Entity chosenChest = Entity.Null;
        int chosenAmt = 0;

        for (int i = 0; i < allIds.Count; i++)
        {
            ObjectID idA = allIds[i];
            bagTotals.TryGetValue(idA, out int bagA);
            chestTotals.TryGetValue(idA, out var chA);
            int totA = bagA + chA.total;

            for (int j = i; j < allIds.Count; j++)
            {
                ObjectID idB = allIds[j];
                bagTotals.TryGetValue(idB, out int bagB);
                chestTotals.TryGetValue(idB, out var chB);
                int totB = bagB + chB.total;

                int possiblePairs = idA == idB ? totA / 2 : math.min(totA, totB);
                if (possiblePairs <= 0) continue;

                var p = AICook.Predict(server, idA, idB);
                if (p == null || !p.better) continue;
                if (reqDish != ObjectID.None && (p.dish != reqDish || p.variation != reqVar)) continue;

                int gain = p.cookedHunger - p.rawA - p.rawB;
                if (bestPair != null && gain <= bestGain) continue;

                int wantPairs = math.min(AICook.MaxPairs, possiblePairs);
                if (idA == idB)
                {
                    int needTotal = wantPairs * 2;
                    if (bagA < needTotal && chA.bestChest != Entity.Null && AIBody.BagHasRoomFor(server, player, idA))
                    {
                        bestGain = gain;
                        bestPair = p;
                        chosenFetchId = idA;
                        chosenChest = chA.bestChest;
                        chosenAmt = math.min(chA.bestAmt, math.max(2, needTotal - bagA));
                    }
                }
                else
                {
                    if (bagA < wantPairs && chA.bestChest != Entity.Null && AIBody.BagHasRoomFor(server, player, idA))
                    {
                        bestGain = gain;
                        bestPair = p;
                        chosenFetchId = idA;
                        chosenChest = chA.bestChest;
                        chosenAmt = math.min(chA.bestAmt, wantPairs - bagA);
                    }
                    else if (bagB < wantPairs && chB.bestChest != Entity.Null && AIBody.BagHasRoomFor(server, player, idB))
                    {
                        bestGain = gain;
                        bestPair = p;
                        chosenFetchId = idB;
                        chosenChest = chB.bestChest;
                        chosenAmt = math.min(chB.bestAmt, wantPairs - bagB);
                    }
                }
            }
        }

        if (bestPair == null || chosenChest == Entity.Null || chosenFetchId == ObjectID.None || chosenAmt <= 0)
            return false;

        fetchChest = chosenChest;
        fetchId = chosenFetchId;
        fetchAmt = chosenAmt;
        return true;
    }

    private static bool TryHarvestBaseMushrooms(
        World server,
        EntityManager em,
        Entity player,
        AgentStewardState st,
        AITileReader tr,
        float3 mePos3,
        int2 basePin,
        int baseRadius,
        HashSet<int2> otherTiles,
        HashSet<Entity> otherStations,
        float now)
    {
        if (!AIBody.CanHitObject(server, player, out _, out _)) return false;
        if (AIBody.BagEmptySlots(server, player) <= 0 && !AIBody.BagHasRoomFor(server, player, ObjectID.Mushroom))
            return false;

        float2 pinF = (float2)basePin;
        float2 mePos = mePos3.xz;
        int r2 = baseRadius * baseRadius;

        Entity bestEnt = Entity.Null;
        int2 bestTile = default;
        float bestDistSq = float.MaxValue;

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<ObjectDataCD>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.ReadOnly<HealthCD>(),
            ComponentType.Exclude<PlayerGhost>(),
            ComponentType.Exclude<EnemyCD>(),
            ComponentType.Exclude<PickUpItemCD>(),
            ComponentType.Exclude<TileCD>(),
            ComponentType.Exclude<PlayerGraveCD>(),
            ComponentType.Exclude<CanCraftObjectsBuffer>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (otherStations != null && otherStations.Contains(e)) continue;
                if (st.FailedEntityCooldowns.ContainsKey(e)) continue;
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;
                if (em.GetComponentData<HealthCD>(e).health <= 0) continue;

                var od = em.GetComponentData<ObjectDataCD>(e);
                if (od.objectID != ObjectID.Mushroom || AIRareKinds.TellOnly(od.objectID)) continue;

                float3 pos = em.GetComponentData<LocalTransform>(e).Position;
                if (math.distancesq(pos.xz, pinF) > r2) continue;

                int2 tile = AIBody.TileOf(pos);
                if (otherTiles != null && otherTiles.Contains(tile)) continue;
                if (st.FailedTileCooldowns.ContainsKey(tile)) continue;

                tr.Read(tile, out var cell);
                if (cell.HasWall || cell.HasFence || cell.HasWater) continue;

                if (AIEdge.ReachOf(server, player, tile, ObjectID.None).kind != ReachKind.Open) continue;

                float d2 = math.distancesq(pos.xz, mePos);
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestEnt = e;
                    bestTile = tile;
                }
            }
        }

        if (bestEnt == Entity.Null) return false;

        if (!AIVision.CanSee(mePos3, bestTile))
        {
            st.ReservedStation = bestEnt;
            if (TryStartWalkNearTile(server, player, st, mePos3, bestTile, is2x2Station: false, now, StewardTaskKind.Harvesting))
                return true;
            st.ReservedStation = Entity.Null;
            return false;
        }

        var breakSkill = new BreakSkill(bestEnt);
        if (StartStewardSkill(server, player, st, breakSkill, StewardTaskKind.Harvesting, new List<int2>(1) { bestTile }, bestEnt, now))
        {
            st.PendingQuickStack = true;
            return true;
        }
        return false;
    }

    // ---- Farm Steward (Harvest / Water / Fill / Plant — ZERO "hoe" new-plot digging!) ----
    private static bool TryTickFarmSteward(
        World server,
        AIAgent agent,
        Entity player,
        AgentStewardState st,
        float3 mePos3,
        int2 basePin,
        int baseRadius,
        HashSet<int2> otherTiles,
        HashSet<Entity> otherStations,
        float now,
        ref ShortageFlags shortages,
        out int totalPlots)
    {
        totalPlots = 0;
        var tr = new AITileReader(server);
        if (!tr.Ok) return false;

        var em = server.EntityManager;
        float2 pinF = (float2)basePin;
        int r2 = baseRadius * baseRadius;
        float cropScanR2 = (baseRadius + 2f) * (baseRadius + 2f);

        var baseOccupied = GetBaseOccupiedTiles(server, basePin, baseRadius, now);
        HashSet<int2> blocked = null, occupied = null;
        BigObjectMemory big = null;
        try
        {
            blocked = AIObjects.BlockedInView(server, player, out _);
            occupied = AIObjects.OccupiedInView(server, player);
        }
        catch { }
        try { big = AIObjects.BigSeen(player); } catch { }

        var cropsByTile = new Dictionary<int2, AIFarm.Crop>();
        var growingTiles = new HashSet<int2>();
        foreach (var ct in new[] { ComponentType.ReadOnly<GrowingCD>(), ComponentType.ReadOnly<PlantCD>() })
        {
            using (var q = em.CreateEntityQuery(ct, ComponentType.ReadOnly<LocalTransform>(), ComponentType.ReadOnly<ObjectDataCD>(), ComponentType.Exclude<Disabled>()))
            using (var ents = q.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < ents.Length; i++)
                {
                    Entity ce = ents[i];
                    float3 cp = em.GetComponentData<LocalTransform>(ce).Position;
                    if (math.distancesq(cp.xz, pinF) > cropScanR2) continue;
                    if (em.HasComponent<EntityDestroyedCD>(ce) && em.IsComponentEnabled<EntityDestroyedCD>(ce)) continue;
                    if (em.HasComponent<HealthCD>(ce) && em.GetComponentData<HealthCD>(ce).health <= 0) continue;
                    int2 tile = AIBody.TileOf(cp);
                    bool isGrowing = em.HasComponent<GrowingCD>(ce);
                    if (isGrowing)
                    {
                        growingTiles.Add(tile);
                        cropsByTile[tile] = AIFarm.Read(server, ce);
                    }
                    else if (!cropsByTile.ContainsKey(tile))
                    {
                        cropsByTile[tile] = AIFarm.Read(server, ce);
                    }
                }
            }
        }

        var ripeTiles = new List<int2>();
        var dryCropTiles = new List<int2>();
        var emptyPlotTiles = new List<int2>();

        EnsureBaseTopologyCache(tr, basePin, baseRadius, now);
        for (int i = 0; i < _cachedBaseDugTiles.Count; i++)
        {
            int2 t = _cachedBaseDugTiles[i];
            tr.Read(t, out var cell);
            if (!IsExposedFarmPlot(cell)) continue;
            totalPlots++;

            if (otherTiles.Contains(t) || st.FailedTileCooldowns.ContainsKey(t)) continue;

            bool watered = cell.HasWatered;
            if (cropsByTile.TryGetValue(t, out var crop))
            {
                if (crop.ripe)
                {
                    if (AIFarm.FarmFailSeconds("harvest", t) <= 0f)
                        ripeTiles.Add(t);
                }
                else if (!watered && growingTiles.Contains(t))
                {
                    if (AIFarm.FarmFailSeconds("water", t) <= 0f)
                        dryCropTiles.Add(t);
                }
            }
            else if (!cell.HasRoot)
            {
                bool objOnPlot = baseOccupied.Contains(t)
                    || IsCoreOrObjectBlocked(t, blocked, big)
                    || (occupied != null && occupied.Contains(t));
                if (objOnPlot) continue;

                if (AIFarm.FarmFailSeconds("plant", t) <= 0f)
                    emptyPlotTiles.Add(t);
            }
        }

        float2 mePos = mePos3.xz;

        // A. Harvest ripe crops on tilled plots (pause only harvest when Crop cap hit; water/fill/plant continue)
        if (ripeTiles.Count > 0 && !IsCropCapPaused)
        {
            ripeTiles.Sort((a, b) => math.distancesq(mePos, (float2)a).CompareTo(math.distancesq(mePos, (float2)b)));
            int2 firstRipe = ripeTiles[0];
            var firstCrop = cropsByTile[firstRipe];
            bool hasBagRoom = AIBody.BagEmptySlots(server, player) > 0
                || (firstCrop.harvest != ObjectID.None && AIBody.BagHasRoomFor(server, player, firstCrop.harvest));

            if (hasBagRoom)
            {
                if (!AIVision.CanSee(mePos3, firstRipe))
                {
                    if (TryStartWalkNearTile(server, player, st, mePos3, firstRipe, is2x2Station: false, now, StewardTaskKind.Harvesting))
                        return true;
                }
                else
                {
                    ObjectID hoeId = AIFarm.Hoe(server, player);
                    bool useHoe = hoeId != ObjectID.None && !firstCrop.root;
                    var batch = new List<int2>(6);
                    for (int i = 0; i < ripeTiles.Count && batch.Count < 6; i++)
                    {
                        int2 rt = ripeTiles[i];
                        if (!AIVision.CanSee(mePos3, rt)) continue;
                        if (cropsByTile.TryGetValue(rt, out var rc) && rc.root != firstCrop.root && hoeId != ObjectID.None) continue;
                        batch.Add(rt);
                    }
                    if (batch.Count > 0)
                    {
                        AISkill hSkill = null;
                        if (useHoe)
                        {
                            hSkill = new FarmSkill("harvest", batch, ObjectID.None);
                        }
                        else if (AIBody.CanHitObject(server, player, out _, out _))
                        {
                            var sel = new AIFarm.Selection
                            {
                                Mode = "harvest",
                                Attack = true,
                                SourceSlot = -1,
                                Offered = batch.Count,
                                Requested = batch.Count,
                                Key = $"steward:harvest:hit:{batch[0].x},{batch[0].y}"
                            };
                            sel.Tiles.AddRange(batch);
                            for (int i = 0; i < batch.Count; i++)
                            {
                                int2 bt = batch[i];
                                cropsByTile.TryGetValue(bt, out var bc);
                                sel.Before.Add(new AIFarm.TileStamp
                                {
                                    Tile = bt,
                                    Dug = AIFarm.IsDug(tr, bt),
                                    Watered = AIFarm.IsWatered(tr, bt),
                                    HasCrop = bc.e != Entity.Null,
                                    CropEntity = bc.e,
                                    CropId = bc.id,
                                    HarvestId = bc.harvest,
                                    Ripe = bc.ripe
                                });
                            }
                            hSkill = new FarmSkill(sel);
                        }
                        if (hSkill != null && StartStewardSkill(server, player, st, hSkill, StewardTaskKind.Harvesting, batch, Entity.Null, now))
                        {
                            st.PendingQuickStack = true;
                            return true;
                        }
                    }
                }
            }
        }

        // A2. Auto-harvest natural ObjectID.Mushroom inside BaseRadius (gated by !IsCropCapPaused)
        if (!IsCropCapPaused && TryHarvestBaseMushrooms(server, em, player, st, tr, mePos3, basePin, baseRadius, otherTiles, otherStations, now))
            return true;

        // B. Plant seeds on empty tilled plots (or fetch seeds from a base chest)
        if (emptyPlotTiles.Count > 0)
        {
            emptyPlotTiles.Sort((a, b) => math.distancesq(mePos, (float2)a).CompareTo(math.distancesq(mePos, (float2)b)));
            var bagSeeds = AIFarm.SeedsInBag(server, player);
            ObjectID chosenSeed = ObjectID.None;
            int chosenSeedCount = 0;
            List<int2> plantablePlots = null;

            for (int si = 0; si < bagSeeds.Count; si++)
            {
                if (AISmartQuickStack.IsWoodRootSeed(bagSeeds[si].id)) continue;
                var cand = new List<int2>(emptyPlotTiles);
                AIFarmSeedGround.LeaveOut(server, player, bagSeeds[si].id, cand, tr, out _);
                if (cand.Count > 0)
                {
                    chosenSeed = bagSeeds[si].id;
                    chosenSeedCount = bagSeeds[si].count;
                    plantablePlots = cand;
                    break;
                }
            }

            if (chosenSeed != ObjectID.None && plantablePlots != null && plantablePlots.Count > 0)
            {
                int2 firstEmpty = plantablePlots[0];
                if (!AIVision.CanSee(mePos3, firstEmpty))
                {
                    if (TryStartWalkNearTile(server, player, st, mePos3, firstEmpty, is2x2Station: false, now, StewardTaskKind.Planting))
                        return true;
                }
                else
                {
                    var batch = new List<int2>(math.min(6, chosenSeedCount));
                    int cap = math.min(6, chosenSeedCount);
                    for (int i = 0; i < plantablePlots.Count && batch.Count < cap; i++)
                    {
                        int2 pt = plantablePlots[i];
                        if (!AIVision.CanSee(mePos3, pt)) continue;
                        if (baseOccupied.Contains(pt) || (blocked != null && blocked.Contains(pt)) || (occupied != null && occupied.Contains(pt)))
                        {
                            st.FailedTileCooldowns[pt] = now + 300f;
                            continue;
                        }
                        batch.Add(pt);
                    }

                    if (batch.Count > 0)
                    {
                        var pSkill = new FarmSkill("plant", batch, chosenSeed);
                        if (StartStewardSkill(server, player, st, pSkill, StewardTaskKind.Planting, batch, Entity.Null, now))
                            return true;
                    }
                }
            }
            else
            {
                if (TryFindSeedInBaseChests(server, player, st, basePin, baseRadius, emptyPlotTiles, tr, out Entity seedChest, out ObjectID chestSeedId, out int takeSeedAmt))
                {
                    if (AIBody.BagHasRoomFor(server, player, chestSeedId))
                    {
                        var tSkill = new TakeSkill(seedChest, chestSeedId, takeSeedAmt);
                        if (StartStewardSkill(server, player, st, tSkill, StewardTaskKind.FetchingItems, null, seedChest, now))
                            return true;
                    }
                }
                else
                {
                    shortages |= ShortageFlags.NoSeeds;
                }
            }
        }

        // C. Water dry growing crops only (never water bare empty plots or non-growing plants)
        var dryTargets = dryCropTiles;

        if (dryTargets.Count > 0)
        {
            if (!AIFarm.WaterCan(server, player, out ObjectID canId, out int waterAmt, out _, out _))
            {
                shortages |= ShortageFlags.NoWaterCan;
            }
            else if (waterAmt < AIFarm.WaterPerUse)
            {
                if (TryFindFreshWaterTileInBase(server, player, mePos3, tr, basePin, baseRadius, mePos, st, out int2 waterTile))
                {
                    if (!AIVision.CanSee(mePos3, waterTile))
                    {
                        if (TryStartWalkNearTile(server, player, st, mePos3, waterTile, is2x2Station: false, now, StewardTaskKind.RefillingCan))
                            return true;
                    }
                    else
                    {
                        var fillList = new List<int2>(1) { waterTile };
                        var fSkill = new FarmSkill("fill", fillList, canId);
                        if (StartStewardSkill(server, player, st, fSkill, StewardTaskKind.RefillingCan, fillList, Entity.Null, now))
                            return true;
                    }
                }
                else
                {
                    shortages |= ShortageFlags.NoWaterSource;
                }
            }
            else
            {
                dryTargets.Sort((a, b) => math.distancesq(mePos, (float2)a).CompareTo(math.distancesq(mePos, (float2)b)));
                int2 firstDry = dryTargets[0];
                if (!AIVision.CanSee(mePos3, firstDry))
                {
                    if (TryStartWalkNearTile(server, player, st, mePos3, firstDry, is2x2Station: false, now, StewardTaskKind.Watering))
                        return true;
                }
                else
                {
                    int maxUses = math.min(6, waterAmt / AIFarm.WaterPerUse);
                    var batch = new List<int2>(maxUses);
                    for (int i = 0; i < dryTargets.Count && batch.Count < maxUses; i++)
                        if (AIVision.CanSee(mePos3, dryTargets[i]))
                            batch.Add(dryTargets[i]);

                    if (batch.Count > 0)
                    {
                        var wSkill = new FarmSkill("water", batch, canId);
                        if (StartStewardSkill(server, player, st, wSkill, StewardTaskKind.Watering, batch, Entity.Null, now))
                            return true;
                    }
                }
            }
        }

        return false;
    }

    // ---- Smelt Steward (Take finished bars/planks/glass + Put raw ores/logs/sand) ----
    private static bool TryTickSmeltSteward(
        World server,
        AIAgent agent,
        Entity player,
        AgentStewardState st,
        float3 mePos3,
        int2 basePin,
        int baseRadius,
        HashSet<Entity> otherStations,
        float now,
        out int stationsInBase)
    {
        stationsInBase = 0;
        var em = server.EntityManager;
        float2 pinF = (float2)basePin;
        float2 mePos = mePos3.xz;
        float r2 = baseRadius * baseRadius;
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var stations = new List<(Entity ent, ObjectID id, int2 tile, float distMe)>();
        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<CraftingCD>(),
            ComponentType.ReadOnly<ObjectDataCD>(),
            ComponentType.ReadOnly<ContainedObjectsBuffer>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (em.HasComponent<PlayerGhost>(e)) continue;
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;
                if (em.GetComponentData<CraftingCD>(e).craftingType != CraftingType.ProcessResources) continue;

                float3 sp = em.GetComponentData<LocalTransform>(e).Position;
                if (math.distancesq(sp.xz, pinF) > r2) continue;
                stationsInBase++;

                if (otherStations.Contains(e) || st.FailedEntityCooldowns.ContainsKey(e)) continue;
                ObjectID sid = em.GetComponentData<ObjectDataCD>(e).objectID;
                if (sid == ObjectID.None) continue;
                stations.Add((e, sid, AIBody.TileOf(sp), math.distance(mePos, sp.xz)));
            }
        }

        if (stations.Count == 0) return false;
        stations.Sort((a, b) => a.distMe.CompareTo(b.distMe));

        // Pass 1: Collect finished output from stations in baseRadius (with batch threshold >= 5 while actively smelting)
        for (int i = 0; i < stations.Count; i++)
        {
            var sInfo = stations[i];
            var view = AISmelt.ReadView(server, sInfo.ent, sInfo.id, sInfo.tile, nowUnix, out bool readOk);
            if (!readOk || view.OutputN <= 0 || string.IsNullOrEmpty(view.OutputItem)) continue;
            if (!Enum.TryParse(view.OutputItem, out ObjectID outId) || outId == ObjectID.None) continue;

            var unit = new ContainedObjectsBuffer { objectData = new ObjectDataCD { objectID = outId, amount = 1 } };
            int bagRoom = AISmelt.BagRoom(server, player, unit);
            if (bagRoom <= 0) continue;

            var curRecipe = AISmelt.Recipe(server, sInfo.id, outId);
            bool stillProcessing = curRecipe != null
                && view.InputN >= curRecipe.PerOutput
                && view.InputItem == curRecipe.Input
                && AISmeltRules.OutputBlockedWhy(view, curRecipe) == null;
            if (stillProcessing && sInfo.distMe > 4.5f && view.OutputN < 5 && view.OutputN < bagRoom)
                continue;

            if (!AIVision.CanSee(mePos3, sInfo.tile))
            {
                st.ReservedStation = sInfo.ent;
                if (TryStartWalkNearTile(server, player, st, mePos3, sInfo.tile, is2x2Station: true, now, StewardTaskKind.SmeltTake))
                    return true;
                st.ReservedStation = Entity.Null;
                continue;
            }

            int outIdx = em.GetComponentData<CraftingCD>(sInfo.ent).outputSlotIndex;
            var sBuf = em.GetBuffer<ContainedObjectsBuffer>(sInfo.ent, true);
            if (outIdx <= 0 || outIdx >= sBuf.Length) continue;

            int takeAmt = math.min(view.OutputN, bagRoom);
            var takeSel = new AISmelt.Selection
            {
                Station = sInfo.ent,
                Key = view.Key,
                Mode = "take",
                Output = view.OutputItem,
                Slot = outIdx,
                OutputSlot = outIdx,
                Amount = takeAmt,
                Mine = -1,
                GoalRevision = -1,
                BeforeInput = sBuf[0],
                BeforeOutput = sBuf[outIdx]
            };
            var takeSkill = new SmeltSkill(takeSel, $"steward:smelt:take:{sInfo.ent.Index}:{takeAmt}");
            if (StartStewardSkill(server, player, st, takeSkill, StewardTaskKind.SmeltTake, null, sInfo.ent, now))
            {
                st.PendingQuickStack = true;
                return true;
            }
        }

        // Pass 2: Refill raw materials (or fetch raw ore/wood from a base chest > 10 tiles from the furnace/saw)
        Entity openChest = AISmartQuickStack.GetHostOpenChestEntity();
        Entity host = AIBody.HostEntity(server);

        for (int i = 0; i < stations.Count; i++)
        {
            var sInfo = stations[i];
            var view = AISmelt.ReadView(server, sInfo.ent, sInfo.id, sInfo.tile, nowUnix, out bool readOk);
            if (!readOk) continue;

            if (view.InputN >= 40) continue;

            var recipes = AISmelt.StationRecipes(server, sInfo.id);
            if (recipes == null || recipes.Count == 0) continue;

            var inputUse = AISmelt.InputUse(server, sInfo.id, view);

            ObjectID preferredOut = ObjectID.None;
            if (!string.IsNullOrEmpty(view.OutputItem)) Enum.TryParse(view.OutputItem, out preferredOut);

            for (int pass = 0; pass < 2; pass++)
            {
                for (int ri = 0; ri < recipes.Count; ri++)
                {
                    ObjectID outId = recipes[ri];
                    bool isPref = (preferredOut != ObjectID.None && outId == preferredOut)
                        || (inputUse != null && inputUse.Output == outId.ToString());
                    if ((pass == 0) != isPref) continue;

                    var r = AISmelt.Recipe(server, sInfo.id, outId);
                    if (r == null || !Enum.TryParse(r.Input, out ObjectID matId) || matId == ObjectID.None) continue;
                    string stationName = sInfo.id.ToString();
                    bool isSawStation = stationName.IndexOf("Saw", StringComparison.OrdinalIgnoreCase) >= 0 || IsRawWoodId(matId, matId.ToString());
                    if (isSawStation ? IsPlankCapPaused : IsBarCapPaused) continue;
                    if (AISmeltRules.PutBlock(view, r, inputUse) != null) continue;

                    int recipeIdx = FindStationRecipeIndex(em, sInfo.ent, outId);
                    if (recipeIdx < 0) continue;

                    var matUnit = new ContainedObjectsBuffer { objectData = new ObjectDataCD { objectID = matId, amount = 1 } };
                    int inputRoom = AISmelt.SlotRoom(server, sInfo.ent, 0, matUnit);
                    int outRoom = AISmeltRules.OutputRoom(view, r);
                    if (inputRoom < r.PerOutput || outRoom <= 0) continue;

                    int rawWoodReserve = isSawStation ? _resRawWood : 0;
                    int totalMatInBase = 0;
                    if (rawWoodReserve > 0) _chestItemTotals.TryGetValue(matId, out totalMatInBase);
                    int baseSurplus = rawWoodReserve > 0 ? math.max(0, totalMatInBase - rawWoodReserve) : int.MaxValue;

                    int inBag = AISmelt.BagCount(server, player, matId);
                    int near10Chests = CountItemInChestsWithin(server, new float3(sInfo.tile.x, 0f, sInfo.tile.y), AISmeltRules.ChestRange, matId, host, openChest, out _);
                    int usableNear = rawWoodReserve > 0 ? math.min(near10Chests, baseSurplus) : near10Chests;
                    int availDirect = inBag + usableNear;

                    if (availDirect >= r.PerOutput)
                    {
                        if (!AIVision.CanSee(mePos3, sInfo.tile))
                        {
                            st.ReservedStation = sInfo.ent;
                            if (TryStartWalkNearTile(server, player, st, mePos3, sInfo.tile, is2x2Station: true, now, StewardTaskKind.SmeltPut))
                                return true;
                            st.ReservedStation = Entity.Null;
                            continue;
                        }

                        int nResults = AISmeltRules.PutResults(
                            (long)AISmeltRules.PressResultsMax * r.PerOutput,
                            availDirect,
                            inputRoom,
                            outRoom,
                            r.PerOutput);
                        if (nResults <= 0) continue;

                        int outIdx = em.GetComponentData<CraftingCD>(sInfo.ent).outputSlotIndex;
                        var sBuf = em.GetBuffer<ContainedObjectsBuffer>(sInfo.ent, true);
                        var putSel = new AISmelt.Selection
                        {
                            Station = sInfo.ent,
                            Key = view.Key,
                            Mode = "put",
                            Recipe = r,
                            Output = r.Output,
                            RecipeIndex = recipeIdx,
                            Presses = AISmeltRules.Presses(nResults),
                            Amount = nResults * r.PerOutput,
                            OutputSlot = outIdx,
                            GoalRevision = -1,
                            BeforeInput = sBuf[0],
                            BeforeOutput = sBuf[outIdx]
                        };
                        var putSkill = new SmeltSkill(putSel, $"steward:smelt:put:{sInfo.ent.Index}:{recipeIdx}:{nResults}");
                        if (StartStewardSkill(server, player, st, putSkill, StewardTaskKind.SmeltPut, null, sInfo.ent, now))
                            return true;
                    }
                    else
                    {
                        int inBaseChests = CountItemInChestsWithin(server, new float3(basePin.x, 0f, basePin.y), baseRadius, matId, host, openChest, out Entity farChest, st.FailedEntityCooldowns);
                        int usableBase = rawWoodReserve > 0 ? math.max(0, inBaseChests - rawWoodReserve) : inBaseChests;
                        if (usableBase >= r.PerOutput && farChest != Entity.Null && AIBody.BagHasRoomFor(server, player, matId))
                        {
                            int wantFetch = math.min(usableBase, r.PerOutput * 25);
                            var fetchSkill = new TakeSkill(farChest, matId, wantFetch);
                            if (StartStewardSkill(server, player, st, fetchSkill, StewardTaskKind.FetchingItems, null, farChest, now))
                                return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    // ---- Helpers ----
    private static int FindStationRecipeIndex(EntityManager em, Entity station, ObjectID output)
    {
        if (!em.HasBuffer<CanCraftObjectsBuffer>(station)) return -1;
        var b = em.GetBuffer<CanCraftObjectsBuffer>(station, true);
        for (int i = 0; i < b.Length; i++)
            if (b[i].objectID == output) return i;
        return -1;
    }

    private static int CountItemInChestsWithin(
        World server,
        float3 center,
        float radius,
        ObjectID itemId,
        Entity host,
        Entity openChest,
        out Entity richestChest,
        Dictionary<Entity, float> skipCooldowns = null)
    {
        richestChest = Entity.Null;
        int richestAmt = 0;
        int total = 0;
        var em = server.EntityManager;
        float r2 = radius * radius;

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<InventoryAutoTransferEnabledCD>(),
            ComponentType.ReadOnly<ContainedObjectsBuffer>(),
            ComponentType.ReadOnly<InventoryBuffer>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<PlayerGhost>(),
            ComponentType.Exclude<EnemyCD>(),
            ComponentType.Exclude<CanCraftObjectsBuffer>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (e == Entity.Null || e == host || e == openChest) continue;
                if (skipCooldowns != null && skipCooldowns.ContainsKey(e)) continue;
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;

                float3 cp = em.GetComponentData<LocalTransform>(e).Position;
                if (math.distancesq(center.xz, cp.xz) > r2) continue;

                var inv = em.GetBuffer<InventoryBuffer>(e, true);
                if (inv.Length == 0) continue;
                var buf = em.GetBuffer<ContainedObjectsBuffer>(e, true);
                int end = math.min(inv[0].startIndex + inv[0].size, buf.Length);
                int inThis = 0;
                for (int s = inv[0].startIndex; s < end; s++)
                {
                    if (buf[s].objectID == itemId && buf[s].variation == 0)
                        inThis += math.max(0, buf[s].amount);
                }
                if (inThis > 0)
                {
                    total += inThis;
                    if (inThis > richestAmt)
                    {
                        richestAmt = inThis;
                        richestChest = e;
                    }
                }
            }
        }
        return total;
    }

    private static bool TryFindSeedInBaseChests(
        World server,
        Entity player,
        AgentStewardState st,
        int2 basePin,
        int baseRadius,
        List<int2> emptyPlots,
        AITileReader tr,
        out Entity bestChest,
        out ObjectID bestSeedId,
        out int takeAmount)
    {
        bestChest = Entity.Null;
        bestSeedId = ObjectID.None;
        takeAmount = 0;

        var em = server.EntityManager;
        Entity host = AIBody.HostEntity(server);
        Entity openChest = AISmartQuickStack.GetHostOpenChestEntity();
        float2 pinF = (float2)basePin;
        float r2 = baseRadius * baseRadius;
        int bestCount = 0;

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<InventoryAutoTransferEnabledCD>(),
            ComponentType.ReadOnly<ContainedObjectsBuffer>(),
            ComponentType.ReadOnly<InventoryBuffer>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<PlayerGhost>(),
            ComponentType.Exclude<EnemyCD>(),
            ComponentType.Exclude<CanCraftObjectsBuffer>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (e == Entity.Null || e == host || e == openChest || st.FailedEntityCooldowns.ContainsKey(e)) continue;
                if (em.HasComponent<EntityDestroyedCD>(e) && em.IsComponentEnabled<EntityDestroyedCD>(e)) continue;
                if (math.distancesq(em.GetComponentData<LocalTransform>(e).Position.xz, pinF) > r2) continue;

                var inv = em.GetBuffer<InventoryBuffer>(e, true);
                if (inv.Length == 0) continue;
                var buf = em.GetBuffer<ContainedObjectsBuffer>(e, true);
                int end = math.min(inv[0].startIndex + inv[0].size, buf.Length);
                for (int s = inv[0].startIndex; s < end; s++)
                {
                    ObjectID id = buf[s].objectID;
                    int amt = buf[s].amount;
                    if (id == ObjectID.None || amt <= 0 || !AIFarm.IsSeed(server, id) || AISmartQuickStack.IsWoodRootSeed(id)) continue;
                    var testTiles = new List<int2>(emptyPlots);
                    AIFarmSeedGround.LeaveOut(server, player, id, testTiles, tr, out _);
                    if (testTiles.Count == 0) continue;
                    if (amt > bestCount)
                    {
                        bestCount = amt;
                        bestChest = e;
                        bestSeedId = id;
                        takeAmount = math.min(amt, math.max(12, testTiles.Count));
                    }
                }
            }
        }
        return bestChest != Entity.Null && bestSeedId != ObjectID.None;
    }

    private static bool TryFindFreshWaterTileInBase(
        World server,
        Entity player,
        float3 mePos3,
        AITileReader tr,
        int2 basePin,
        int baseRadius,
        float2 mePos,
        AgentStewardState st,
        out int2 bestWater)
    {
        bestWater = default;
        float bestDistSq = float.MaxValue;
        float now = Time.realtimeSinceStartup;
        AITravel.ObserveView(server, player, false);
        var baseOccupied = GetBaseOccupiedTiles(server, basePin, baseRadius, now);
        EnsureBaseTopologyCache(tr, basePin, baseRadius, now);

        for (int i = 0; i < _cachedBaseWaterTiles.Count; i++)
        {
            int2 wt = _cachedBaseWaterTiles[i];
            if (st.FailedTileCooldowns.ContainsKey(wt)) continue;
            if (!AIFarm.IsWater(tr, wt)) continue;
            if (AIFarm.FarmFailSeconds("fill", wt) > 0f) continue;

            bool hasStand = false;
            bool hasKnownReachStand = false;
            for (int sx = -1; sx <= 1 && !hasStand; sx++)
                for (int sy = -1; sy <= 1 && !hasStand; sy++)
                {
                    int2 stCand = wt + new int2(sx, sy);
                    if ((sx != 0 || sy != 0) && !IsCoreFootprint(stCand) && !baseOccupied.Contains(stCand) && tr.Walkable(stCand))
                    {
                        hasStand = true;
                        if (AITravel.KnownWalkable(stCand) || AIVision.CanSee(mePos3, stCand))
                            hasKnownReachStand = true;
                    }
                }
            if (!hasStand) continue;

            float d2 = math.distancesq(mePos, (float2)wt) + (hasKnownReachStand ? 0f : 10000f);
            if (d2 < bestDistSq)
            {
                bestDistSq = d2;
                bestWater = wt;
            }
        }
        return bestDistSq < float.MaxValue;
    }

    private static bool StartStewardSkill(
        World server,
        Entity player,
        AgentStewardState st,
        AISkill skill,
        StewardTaskKind task,
        List<int2> reservedTiles,
        Entity reservedStation,
        float now)
    {
        st.ReservedTiles.Clear();
        if (reservedTiles != null)
            for (int i = 0; i < reservedTiles.Count; i++)
                st.ReservedTiles.Add(reservedTiles[i]);
        st.ReservedStation = reservedStation;

        AIBody.StartSkill(server, player, skill, now);
        var started = AIBody.PeekCurrent();
        if (started == null || !ReferenceEquals(started, skill) || started.Status != SkillStatus.Running)
        {
            if (reservedTiles != null)
                for (int i = 0; i < reservedTiles.Count; i++)
                    st.FailedTileCooldowns[reservedTiles[i]] = now + 20f;
            if (reservedStation != Entity.Null)
                st.FailedEntityCooldowns[reservedStation] = now + 20f;
            st.ReservedTiles.Clear();
            st.ReservedStation = Entity.Null;
            st.ActiveSkillRef = null;
            return false;
        }
        st.ActiveSkillRef = started;
        st.Task = task;
        return true;
    }

    private static bool TryStartWalkNearTile(
        World server,
        Entity player,
        AgentStewardState st,
        float3 mePos3,
        int2 targetTile,
        bool is2x2Station,
        float now,
        StewardTaskKind task)
    {
        AITravel.ObserveView(server, player, true);
        var tr = new AITileReader(server);
        var baseOccupied = GetBaseOccupiedTiles(server, GetBasePin(server), GetBaseRadius(), now);
        HashSet<int2> blocked = null;
        BigObjectMemory big = null;
        try { blocked = AIObjects.BlockedInView(server, player, out _); } catch { }
        try { big = AIObjects.BigSeen(player); } catch { }

        int2 bestStand = default;
        float bestScore = float.MaxValue;
        bool foundStand = false;

        for (int r = 1; r <= 3; r++)
        {
            for (int dx = -r; dx <= r; dx++)
            {
                for (int dy = -r; dy <= r; dy++)
                {
                    if (math.max(math.abs(dx), math.abs(dy)) != r) continue;
                    if (is2x2Station && dx >= -1 && dx <= 1 && dy >= -1 && dy <= 1 && (dx >= 0 && dy >= 0))
                        continue;

                    int2 cand = targetTile + new int2(dx, dy);
                    if (!tr.Walkable(cand)) continue;
                    if (baseOccupied.Contains(cand) || IsCoreOrObjectBlocked(cand, blocked, big)) continue;
                    if (st.FailedTileCooldowns.ContainsKey(cand)) continue;

                    bool known = AITravel.KnownWalkable(cand);
                    float dist = math.distance(mePos3.xz, (float2)cand);
                    float score = dist + r * 1.5f + (known ? 0f : 35f);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestStand = cand;
                        foundStand = true;
                    }
                }
            }
            if (foundStand && bestScore < 35f) break;
        }
        if (!foundStand) return false;
        return TryStartWalkToward(server, player, st, mePos3, bestStand, now, task);
    }

    private static bool TryStartWalkToward(
        World server,
        Entity player,
        AgentStewardState st,
        float3 mePos3,
        int2 goalStand,
        float now,
        StewardTaskKind task)
    {
        AITravel.ObserveView(server, player, true);
        var tr = new AITileReader(server);
        var baseOccupied = GetBaseOccupiedTiles(server, GetBasePin(server), GetBaseRadius(), now);
        HashSet<int2> blocked = null;
        BigObjectMemory big = null;
        try { blocked = AIObjects.BlockedInView(server, player, out _); } catch { }
        try { big = AIObjects.BigSeen(player); } catch { }

        if (!tr.Walkable(goalStand) || baseOccupied.Contains(goalStand) || IsCoreOrObjectBlocked(goalStand, blocked, big) || st.FailedTileCooldowns.ContainsKey(goalStand))
        {
            bool foundAlt = false;
            float bestD2 = float.MaxValue;
            int2 alt = goalStand;
            for (int r = 1; r <= 4 && !foundAlt; r++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    for (int dy = -r; dy <= r; dy++)
                    {
                        int2 cand = goalStand + new int2(dx, dy);
                        if (!tr.Walkable(cand) || baseOccupied.Contains(cand) || IsCoreOrObjectBlocked(cand, blocked, big) || st.FailedTileCooldowns.ContainsKey(cand))
                            continue;
                        float d2 = math.distancesq(mePos3.xz, (float2)cand);
                        if (d2 < bestD2)
                        {
                            bestD2 = d2;
                            alt = cand;
                            foundAlt = true;
                        }
                    }
                }
            }
            if (!foundAlt) return false;
            goalStand = alt;
        }

        int2 aim = goalStand;
        if (!AITravel.KnownWalkable(aim))
        {
            float2 dir = math.normalizesafe((float2)goalStand - mePos3.xz, new float2(1f, 0f));
            float stepDist = math.min(8.0f, math.distance(mePos3.xz, (float2)goalStand));
            int2 mid = new int2((int)math.round(mePos3.x + dir.x * stepDist), (int)math.round(mePos3.z + dir.y * stepDist));
            int2 walkMid = AITestControl.NearestWalkable(server, mid, skipCenter: false, out bool ok);
            if (!ok || IsCoreOrObjectBlocked(walkMid, blocked, big)) return false;
            aim = walkMid;
            if (!AITravel.KnownWalkable(aim) && !AIVision.CanSee(mePos3, aim)) return false;
        }

        if (math.distance(mePos3.xz, (float2)aim) <= 0.85f) return false;

        var fast = TunnelSkill.FastWalk(aim, "base steward");
        var tiles = new List<int2>(1) { aim };
        return StartStewardSkill(server, player, st, fast, task, tiles, st.ReservedStation, now);
    }

    private static void CollectOtherStewardReservations(AIAgent me, out HashSet<int2> tiles, out HashSet<Entity> stations)
    {
        tiles = new HashSet<int2>();
        stations = new HashSet<Entity>();
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var other = AIAgent.All[i];
            if (other == me || !AIPlayerSpikeMod.IsJoined(other) || !AICombatCommander.IsBaseSteward(other)) continue;
            var ost = StateOf(other);
            if (ost.ActiveSkillRef == null || ost.ActiveSkillRef.Status != SkillStatus.Running) continue;
            foreach (var t in ost.ReservedTiles) tiles.Add(t);
            if (ost.ReservedStation != Entity.Null) stations.Add(ost.ReservedStation);
        }
    }

    private static void PruneCooldowns(EntityManager em, AgentStewardState st, float now)
    {
        if (st.FailedTileCooldowns.Count > 0)
        {
            var expT = new List<int2>();
            foreach (var kv in st.FailedTileCooldowns)
                if (now >= kv.Value) expT.Add(kv.Key);
            for (int i = 0; i < expT.Count; i++) st.FailedTileCooldowns.Remove(expT[i]);
        }
        if (st.FailedEntityCooldowns.Count > 0)
        {
            var expE = new List<Entity>();
            foreach (var kv in st.FailedEntityCooldowns)
                if (now >= kv.Value || !em.Exists(kv.Key)) expE.Add(kv.Key);
            for (int i = 0; i < expE.Count; i++) st.FailedEntityCooldowns.Remove(expE[i]);
        }
    }

    internal static bool IsUnfencedBaseIntruder(World server, Entity player, Entity foe, ObjectID id, float3 foePos, out EnemyReach reach)
    {
        reach = default;
        if (!AICombatCommander.IsBaseSteward()) return false;
        if (server == null || !server.IsCreated || player == Entity.Null || foe == Entity.Null) return false;
        var em = server.EntityManager;
        if (!em.Exists(player) || !em.Exists(foe)) return false;
        if (AICombatSense.IsBossEntity(em, foe, id)) return false;
        if (!AIEnemyFilter.IsHostileEnemy(em, foe, player)) return false;

        int2 basePin = GetBasePin(server);
        int baseRadius = GetBaseRadius();
        if (math.distancesq(foePos.xz, (float2)basePin) > baseRadius * baseRadius) return false;

        reach = AIEdge.ReachOf(server, player, AIEdge.EnemyTile(server, foePos), id, foe);
        return reach.kind == ReachKind.Open && reach.walks && reach.known;
    }

    private static bool TryFindNearestUnfencedBaseIntruder(
        World server,
        EntityManager em,
        Entity player,
        float3 mePos3,
        int2 basePin,
        int baseRadius,
        float now,
        out Entity bestFoe,
        out float3 bestPos,
        out float bestDist)
    {
        bestFoe = Entity.Null;
        bestPos = float3.zero;
        bestDist = float.MaxValue;
        float2 pinF = (float2)basePin;
        float r2 = baseRadius * baseRadius;
        float2 mePos = mePos3.xz;

        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<EnemyCD>(),
            ComponentType.ReadOnly<HealthCD>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.ReadOnly<ObjectDataCD>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                if (AIApproachRules.IsStuckPassed(e, now)) continue;
                if (em.GetComponentData<HealthCD>(e).health <= 0) continue;
                float3 pos = em.GetComponentData<LocalTransform>(e).Position;
                if (math.distancesq(pos.xz, pinF) > r2) continue;
                float d = math.distance(pos.xz, mePos);
                if (d > 14f || d >= bestDist) continue;
                var id = em.GetComponentData<ObjectDataCD>(e).objectID;
                if (!IsUnfencedBaseIntruder(server, player, e, id, pos, out _)) continue;
                bestFoe = e;
                bestPos = pos;
                bestDist = d;
            }
        }
        return bestFoe != Entity.Null;
    }

    private static bool HasVisibleHostileNear(EntityManager em, Entity player, float3 mePos3, float range)
    {
        float r2 = range * range;
        float2 mePos = mePos3.xz;
        using (var q = em.CreateEntityQuery(
            ComponentType.ReadOnly<EnemyCD>(),
            ComponentType.ReadOnly<HealthCD>(),
            ComponentType.ReadOnly<LocalTransform>(),
            ComponentType.Exclude<Disabled>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                float2 p = em.GetComponentData<LocalTransform>(e).Position.xz;
                if (math.distancesq(p, mePos) > r2) continue;
                if (em.GetComponentData<HealthCD>(e).health <= 0) continue;
                if (!AIEnemyFilter.IsHostileEnemy(em, e, player)) continue;
                if (!AIVision.CanSee(mePos3, p)) continue;
                return true;
            }
        }
        return false;
    }
}
