// AISkillTalentHelper — Real Skill Talent Tree allocation, reset, role-based auto-perk & persistence for AI companions.
//
// Strict guardrails:
//   * Never touches the Host entity, CharacterWindowUI, SkillTalentUI, playerInventoryUI, or X5MultiPet [27, 30).
//   * Exact vanilla rules: 1 point per 5 levels (level / 5), tierIndex * 4 spent points to unlock each tier, max 5 per node.
//   * Reset is FREE (0 coins) on the AI companion only; never deducts coins or touches inventory slots.
//   * Pure ECS (SkillBuffer + SkillTalentConditionsBuffer) + public Manager.mod.SkillTalentsTable + I2 LocalizationManager.
//   * Zero System.Reflection, zero Harmony runtime calls.
using System;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;

internal static class AISkillTalentHelper
{
    public const int SkillCount = (int)SkillID.NUM_SKILLS; // 12
    public const int NodesPerSkill = 8;
    public const int MaxRankPerNode = 5;
    public const int PointsPerTier = 4;
    private const string PerkPrefPrefix = "CombatCompanions_Perks_";

    public static readonly string[] SkillNames =
    {
        "Mining", "Running", "Melee", "Vitality", "Crafting", "Range",
        "Gardening", "Fishing", "Cooking", "Magic", "Summoning", "Explosives"
    };

    // In-memory cache keyed by "<worldId>_<aiName>" -> int[12][8]
    private static readonly Dictionary<string, int[][]> _cache = new Dictionary<string, int[][]>();

    private static string PrefKey(string worldId, string aiName) =>
        PerkPrefPrefix + (string.IsNullOrEmpty(worldId) ? "default" : worldId) + "_" + (string.IsNullOrEmpty(aiName) ? "ai" : aiName);

    private static int[][] NewGrid()
    {
        var g = new int[SkillCount][];
        for (int s = 0; s < SkillCount; s++) g[s] = new int[NodesPerSkill];
        return g;
    }

    private static string SerializeGrid(int[][] grid)
    {
        var parts = new string[SkillCount];
        for (int s = 0; s < SkillCount; s++)
        {
            var row = grid[s];
            parts[s] = string.Join(",", row);
        }
        return string.Join(";", parts);
    }

    private static int[][] DeserializeGrid(string raw)
    {
        var g = NewGrid();
        if (string.IsNullOrEmpty(raw)) return g;
        string[] rows = raw.Split(';');
        for (int s = 0; s < SkillCount && s < rows.Length; s++)
        {
            if (string.IsNullOrEmpty(rows[s])) continue;
            string[] cols = rows[s].Split(',');
            for (int n = 0; n < NodesPerSkill && n < cols.Length; n++)
            {
                if (int.TryParse(cols[n], out int v))
                    g[s][n] = Mathf.Clamp(v, 0, MaxRankPerNode);
            }
        }
        return g;
    }

    private static int[][] GetOrLoadGrid(string worldId, string aiName, CharacterData fallbackCd = null)
    {
        string key = PrefKey(worldId, aiName);
        if (_cache.TryGetValue(key, out var g)) return g;

        bool loadedFromPrefs = false;
        try
        {
            string raw = PlayerPrefs.GetString(key, "");
            if (!string.IsNullOrEmpty(raw))
            {
                g = DeserializeGrid(raw);
                loadedFromPrefs = true;
            }
        }
        catch { }

        if (!loadedFromPrefs)
        {
            g = NewGrid();
            if (fallbackCd != null && fallbackCd.skillTalentTreeDatas != null)
            {
                for (int i = 0; i < fallbackCd.skillTalentTreeDatas.Count; i++)
                {
                    var td = fallbackCd.skillTalentTreeDatas[i];
                    int si = (int)td.skillTreeID;
                    if (si < 0 || si >= SkillCount || td.points == null) continue;
                    for (int n = 0; n < NodesPerSkill && n < td.points.Count; n++)
                        g[si][n] = Mathf.Clamp(td.points[n], 0, MaxRankPerNode);
                }
            }
        }

        _cache[key] = g;
        return g;
    }

    internal static void SaveGrid(string worldId, string aiName, int[][] grid, CharacterData cd = null)
    {
        string key = PrefKey(worldId, aiName);
        _cache[key] = grid;
        try
        {
            PlayerPrefs.SetString(key, SerializeGrid(grid));
            PlayerPrefs.Save();
        }
        catch { }
        if (cd != null) WriteToCharacterData(grid, cd);
    }

    internal static void WriteToCharacterData(int[][] grid, CharacterData cd)
    {
        if (cd == null || grid == null) return;
        if (cd.skillTalentTreeDatas == null) cd.skillTalentTreeDatas = new List<SkillTalentTreeData>();
        cd.skillTalentTreeDatas.Clear();
        for (int s = 0; s < SkillCount; s++)
        {
            var pts = new List<int>(NodesPerSkill);
            bool any = false;
            for (int n = 0; n < NodesPerSkill; n++)
            {
                int v = Mathf.Clamp(grid[s][n], 0, MaxRankPerNode);
                pts.Add(v);
                if (v > 0) any = true;
            }
            if (any)
                cd.skillTalentTreeDatas.Add(new SkillTalentTreeData { skillTreeID = (SkillID)s, points = pts });
        }
    }

    // ---- ServerWorld sync (SkillTalentConditionsBuffer) ----
    internal static void ApplyToServerEntity(World server, Entity companion, string worldId, string aiName, CharacterData cd)
    {
        if (server == null || !server.IsCreated || companion == Entity.Null) return;
        if (companion == AIBody.HostEntity(server)) return;
        var grid = GetOrLoadGrid(worldId, aiName, cd);
        RebuildServerBuffer(server, companion, grid);
        if (cd != null) WriteToCharacterData(grid, cd);
    }

    internal static void SaveFromServer(string worldId, string aiName, CharacterData cd)
    {
        var grid = GetOrLoadGrid(worldId, aiName, cd);
        SaveGrid(worldId, aiName, grid, cd);
    }

    private static void RebuildServerBuffer(World server, Entity companion, int[][] grid)
    {
        if (server == null || !server.IsCreated || companion == Entity.Null) return;
        var em = server.EntityManager;
        if (!em.Exists(companion) || !em.HasBuffer<SkillTalentConditionsBuffer>(companion)) return;

        var buf = em.GetBuffer<SkillTalentConditionsBuffer>(companion);
        buf.Clear();

        var table = Manager.mod != null ? Manager.mod.SkillTalentsTable : null;
        if (table == null || table.skillTalentTrees == null) return;

        for (int s = 0; s < SkillCount; s++)
        {
            var tree = table.GetSkillTalentTree((SkillID)s);
            if (tree.skillTalents == null) continue;
            for (int n = 0; n < tree.skillTalents.Count && n < NodesPerSkill; n++)
            {
                int pts = grid[s][n];
                if (pts <= 0) continue;
                var info = tree.skillTalents[n];
                if (info.givesCondition == ConditionID.None) continue;
                buf.Add(new SkillTalentConditionsBuffer
                {
                    conditionData = new ConditionData
                    {
                        conditionID = info.givesCondition,
                        value = info.conditionValuePerPoint * pts
                    }
                });
            }
        }
    }

    // ---- Live reads ----
    internal static int GetSkillLevel(World server, Entity companion, SkillID skillId)
    {
        if (server == null || !server.IsCreated || companion == Entity.Null) return 0;
        var em = server.EntityManager;
        if (!em.Exists(companion) || !em.HasBuffer<SkillBuffer>(companion)) return 0;
        var skills = em.GetBuffer<SkillBuffer>(companion, true);
        int idx = (int)skillId;
        if (idx < 0 || idx >= skills.Length) return 0;
        return SkillExtensions.GetLevelFromSkill(skillId, skills[idx].Value);
    }

    internal static int GetTotalEarnedPoints(World server, Entity companion, SkillID skillId) =>
        Math.Max(0, GetSkillLevel(server, companion, skillId) / 5);

    internal static int GetSpentPoints(AIAgent agent, SkillID skillId)
    {
        if (agent == null) return 0;
        var grid = GetOrLoadGrid(AIPlayerSpikeMod.WorldId, agent.Name);
        int si = (int)skillId;
        if (si < 0 || si >= SkillCount) return 0;
        int sum = 0;
        for (int n = 0; n < NodesPerSkill; n++) sum += grid[si][n];
        return sum;
    }

    internal static int GetAvailablePoints(World server, Entity companion, AIAgent agent, SkillID skillId) =>
        Math.Max(0, GetTotalEarnedPoints(server, companion, skillId) - GetSpentPoints(agent, skillId));

    internal static int GetTotalAvailablePoints(World server, Entity companion, AIAgent agent)
    {
        int sum = 0;
        for (int s = 0; s < SkillCount; s++)
            sum += GetAvailablePoints(server, companion, agent, (SkillID)s);
        return sum;
    }

    internal static int GetPartyAvailablePoints(World server)
    {
        int sum = 0;
        if (server == null || !server.IsCreated) return 0;
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            if (!AIPlayerSpikeMod.IsJoined(ag)) continue;
            Entity comp = AIPlayerSpikeMod.ServerPlayerOf(ag);
            if (comp != Entity.Null) sum += GetTotalAvailablePoints(server, comp, ag);
        }
        return sum;
    }

    internal static int GetNodeRank(AIAgent agent, SkillID skillId, int nodeIndex)
    {
        if (agent == null || nodeIndex < 0 || nodeIndex >= NodesPerSkill) return 0;
        var grid = GetOrLoadGrid(AIPlayerSpikeMod.WorldId, agent.Name);
        int si = (int)skillId;
        return si >= 0 && si < SkillCount ? grid[si][nodeIndex] : 0;
    }

    internal static int TierRequiredPoints(int nodeIndex) => (nodeIndex / 2) * PointsPerTier;

    internal static bool IsNodeUnlocked(AIAgent agent, SkillID skillId, int nodeIndex) =>
        GetSpentPoints(agent, skillId) >= TierRequiredPoints(nodeIndex);

    internal static SkillTalentsTable.SkillTalentInfo GetNodeInfo(SkillID skillId, int nodeIndex, out bool found)
    {
        found = false;
        var table = Manager.mod != null ? Manager.mod.SkillTalentsTable : null;
        if (table == null) return default;
        var tree = table.GetSkillTalentTree(skillId);
        if (tree.skillTalents == null || nodeIndex < 0 || nodeIndex >= tree.skillTalents.Count) return default;
        found = true;
        return tree.skillTalents[nodeIndex];
    }

    internal static string GetNodeEnglishName(SkillTalentsTable.SkillTalentInfo info)
    {
        try
        {
            string tr = I2.Loc.LocalizationManager.GetTranslation("SkillTalents/" + info.name, true, 0, true, false, null, "English", true);
            if (!string.IsNullOrEmpty(tr)) return tr;
        }
        catch { }
        return string.IsNullOrEmpty(info.name) ? "Talent" : info.name;
    }

    internal static string FormatBonus(SkillTalentsTable.SkillTalentInfo info, int rank)
    {
        int val = info.conditionValuePerPoint * Math.Max(1, rank);
        string condName = "";
        try
        {
            condName = I2.Loc.LocalizationManager.GetTranslation("Conditions/" + info.givesCondition, true, 0, true, false, null, "English", true);
        }
        catch { }
        if (string.IsNullOrEmpty(condName)) condName = info.givesCondition.ToString();
        return $"+{val} {condName}";
    }

    // ---- Allocate / Reset ----
    internal static bool TryAllocateNode(World server, Entity companion, AIAgent agent, SkillID skillId, int nodeIndex, out string msg)
    {
        msg = "";
        if (server == null || !server.IsCreated || companion == Entity.Null || agent == null) { msg = "Companion not online."; return false; }
        if (companion == AIBody.HostEntity(server)) { msg = "Refused: host entity."; return false; }
        int si = (int)skillId;
        if (si < 0 || si >= SkillCount || nodeIndex < 0 || nodeIndex >= NodesPerSkill) { msg = "Invalid node."; return false; }

        var grid = GetOrLoadGrid(AIPlayerSpikeMod.WorldId, agent.Name);
        int avail = GetAvailablePoints(server, companion, agent, skillId);
        if (avail <= 0) { msg = "No points available."; return false; }
        if (grid[si][nodeIndex] >= MaxRankPerNode) { msg = "Node already maxed."; return false; }
        int req = TierRequiredPoints(nodeIndex);
        int spent = GetSpentPoints(agent, skillId);
        if (spent < req) { msg = $"Requires {req} pts in {SkillNames[si]} ({spent}/{req})."; return false; }

        grid[si][nodeIndex]++;
        RebuildServerBuffer(server, companion, grid);
        SaveGrid(AIPlayerSpikeMod.WorldId, agent.Name, grid, AICharacterStore.CurrentData);

        var info = GetNodeInfo(skillId, nodeIndex, out bool ok);
        string nName = ok ? GetNodeEnglishName(info) : $"Node {nodeIndex + 1}";
        msg = $"{agent.Name}: {nName} -> {grid[si][nodeIndex]}/{MaxRankPerNode}";
        AIPlayerSpikeMod.Log($"PERK [{agent.Name}]: {SkillNames[si]} node {nodeIndex} ({nName}) -> {grid[si][nodeIndex]}/{MaxRankPerNode}");
        return true;
    }

    internal static bool TryResetSkill(World server, Entity companion, AIAgent agent, SkillID skillId, out string msg)
    {
        msg = "";
        if (server == null || !server.IsCreated || companion == Entity.Null || agent == null) { msg = "Companion not online."; return false; }
        if (companion == AIBody.HostEntity(server)) { msg = "Refused: host entity."; return false; }
        int si = (int)skillId;
        if (si < 0 || si >= SkillCount) { msg = "Invalid skill."; return false; }

        var grid = GetOrLoadGrid(AIPlayerSpikeMod.WorldId, agent.Name);
        int refunded = 0;
        for (int n = 0; n < NodesPerSkill; n++) { refunded += grid[si][n]; grid[si][n] = 0; }
        RebuildServerBuffer(server, companion, grid);
        SaveGrid(AIPlayerSpikeMod.WorldId, agent.Name, grid, AICharacterStore.CurrentData);

        msg = refunded > 0 ? $"{agent.Name}: Reset {SkillNames[si]} ({refunded} pt refunded, free)" : $"{SkillNames[si]} already 0 pts.";
        AIPlayerSpikeMod.Log($"PERK [{agent.Name}]: reset {SkillNames[si]} refunded={refunded}");
        return refunded > 0;
    }

    internal static bool TryResetAllSkills(World server, Entity companion, AIAgent agent, out string msg)
    {
        msg = "";
        if (server == null || !server.IsCreated || companion == Entity.Null || agent == null) { msg = "Companion not online."; return false; }
        if (companion == AIBody.HostEntity(server)) { msg = "Refused: host entity."; return false; }

        var grid = GetOrLoadGrid(AIPlayerSpikeMod.WorldId, agent.Name);
        int refunded = 0;
        for (int s = 0; s < SkillCount; s++)
            for (int n = 0; n < NodesPerSkill; n++) { refunded += grid[s][n]; grid[s][n] = 0; }
        RebuildServerBuffer(server, companion, grid);
        SaveGrid(AIPlayerSpikeMod.WorldId, agent.Name, grid, AICharacterStore.CurrentData);

        msg = refunded > 0 ? $"{agent.Name}: Reset ALL skills ({refunded} pt refunded, free)" : $"{agent.Name}: no perks to reset.";
        AIPlayerSpikeMod.Log($"PERK [{agent.Name}]: reset ALL refunded={refunded}");
        return refunded > 0;
    }

    // ---- Role-based Auto-Perk ----
    // Scores each node using the companion's role (claude=Tank, gpt=Fighter, gemini=Mage, grok=Ranger).
    private static int NodeRolePriority(string agentId, SkillID skillId, ConditionID cond)
    {
        string c = cond.ToString();
        bool isHp = c.IndexOf("Health", StringComparison.OrdinalIgnoreCase) >= 0 || c.IndexOf("Vitality", StringComparison.OrdinalIgnoreCase) >= 0;
        bool isArmor = c.IndexOf("Armor", StringComparison.OrdinalIgnoreCase) >= 0 || c.IndexOf("Dodge", StringComparison.OrdinalIgnoreCase) >= 0
            || c.IndexOf("ReducedDamage", StringComparison.OrdinalIgnoreCase) >= 0 || c.IndexOf("Block", StringComparison.OrdinalIgnoreCase) >= 0;
        bool isMelee = c.IndexOf("Melee", StringComparison.OrdinalIgnoreCase) >= 0;
        bool isRange = c.IndexOf("Range", StringComparison.OrdinalIgnoreCase) >= 0;
        bool isMagic = c.IndexOf("Magic", StringComparison.OrdinalIgnoreCase) >= 0 || c.IndexOf("Mana", StringComparison.OrdinalIgnoreCase) >= 0;
        bool isMaxMinion = cond == ConditionID.IncreasedMaxMinions;
        bool isMinion = c.IndexOf("Minion", StringComparison.OrdinalIgnoreCase) >= 0 || c.IndexOf("Summon", StringComparison.OrdinalIgnoreCase) >= 0;
        bool isCrit = c.IndexOf("Crit", StringComparison.OrdinalIgnoreCase) >= 0;
        bool isSpeed = c.IndexOf("Speed", StringComparison.OrdinalIgnoreCase) >= 0 || c.IndexOf("AttackSpeed", StringComparison.OrdinalIgnoreCase) >= 0;
        bool isMineFish = c.IndexOf("Mining", StringComparison.OrdinalIgnoreCase) >= 0 || c.IndexOf("Fish", StringComparison.OrdinalIgnoreCase) >= 0;

        if (skillId == SkillID.Summoning)
            return (isMaxMinion ? 200 : 0) + (isMinion && isSpeed ? 140 : 0) + (isMinion && isCrit ? 120 : 0) + (isMinion ? 100 : 0) + (isMagic ? 60 : 0);

        string role = (agentId ?? "").ToLowerInvariant();
        if (role == "claude") // Tank
            return (isArmor ? 100 : 0) + (isHp ? 90 : 0) + (isMelee ? 60 : 0) + (isSpeed ? 40 : 0) + (isMineFish ? 30 : 0);
        if (role == "gpt") // Fighter
            return (isMelee ? 100 : 0) + (isCrit ? 80 : 0) + (isSpeed ? 70 : 0) + (isHp ? 60 : 0) + (isArmor ? 40 : 0) + (isMineFish ? 25 : 0);
        if (role == "gemini") // Mage
            return (isMagic ? 100 : 0) + (isMaxMinion ? 95 : 0) + (isMinion ? 80 : 0) + (isCrit ? 75 : 0) + (isSpeed ? 70 : 0) + (isHp ? 55 : 0) + (isArmor ? 35 : 0);
        // grok / Ranger
        return (isRange ? 100 : 0) + (isCrit ? 85 : 0) + (isSpeed ? 75 : 0) + (isHp ? 50 : 0) + (isArmor ? 30 : 0);
    }

    internal static int AutoAllocateForAgent(World server, Entity companion, AIAgent agent, out int spentOut)
    {
        spentOut = 0;
        if (server == null || !server.IsCreated || companion == Entity.Null || agent == null) return 0;
        if (companion == AIBody.HostEntity(server)) return 0;

        var grid = GetOrLoadGrid(AIPlayerSpikeMod.WorldId, agent.Name);
        int totalSpentNow = 0;

        for (int s = 0; s < SkillCount; s++)
        {
            SkillID sid = (SkillID)s;
            int earned = GetTotalEarnedPoints(server, companion, sid);
            int curSpent = 0;
            for (int n = 0; n < NodesPerSkill; n++) curSpent += grid[s][n];
            int avail = earned - curSpent;
            if (avail <= 0) continue;

            while (avail > 0)
            {
                int bestNode = -1;
                int bestScore = int.MinValue;
                for (int n = 0; n < NodesPerSkill; n++)
                {
                    if (grid[s][n] >= MaxRankPerNode) continue;
                    if (curSpent < TierRequiredPoints(n)) continue;
                    var info = GetNodeInfo(sid, n, out bool ok);
                    int score = ok ? NodeRolePriority(agent.Id, sid, info.givesCondition) : 0;
                    // Small tie-breaker toward lower tiers first to keep progress steady
                    score -= (n / 2);
                    if (score > bestScore) { bestScore = score; bestNode = n; }
                }
                if (bestNode < 0) break;
                grid[s][bestNode]++;
                curSpent++;
                avail--;
                totalSpentNow++;
            }
        }

        if (totalSpentNow > 0)
        {
            RebuildServerBuffer(server, companion, grid);
            SaveGrid(AIPlayerSpikeMod.WorldId, agent.Name, grid, AICharacterStore.CurrentData);
            AIPlayerSpikeMod.Log($"PERK [{agent.Name}]: auto-allocated {totalSpentNow} pt(s)");
        }
        spentOut = totalSpentNow;
        return totalSpentNow;
    }

    internal static string AutoAllocateParty(World server, out int totalSpent)
    {
        totalSpent = 0;
        if (server == null || !server.IsCreated) return "World not ready.";
        int comps = 0;
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            if (!AIPlayerSpikeMod.IsJoined(ag)) continue;
            Entity comp = AIPlayerSpikeMod.ServerPlayerOf(ag);
            if (comp == Entity.Null) continue;
            int n = AutoAllocateForAgent(server, comp, ag, out _);
            if (n > 0) { totalSpent += n; comps++; }
        }
        if (totalSpent == 0) return "No unspent perk points.";
        return $"Auto-perked {totalSpent} pt(s) across {comps} companion(s)!";
    }
}
