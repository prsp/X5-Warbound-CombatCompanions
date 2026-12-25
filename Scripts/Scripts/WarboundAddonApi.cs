using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Public, Workshop-safe add-on bridge for external X5 Warbound DLC mods.
/// Zero System.Reflection, zero System.IO, zero internal types in public signatures.
/// Never touches X5MultiPet reserve slots [37..39] (uses AIBody.MainEnd safe bounds).
/// </summary>
public static class WarboundAddonApi
{
    public const int ApiVersion = 2;

    // ---- Lifecycle Events ----
    public static event Action<bool, World> OnHostedFrame;
    public static event Action OnShutdown;

    internal static void RaiseHostedFrame(bool hosted, World server)
    {
        var handler = OnHostedFrame;
        if (handler == null) return;
        try { handler(hosted, server); }
        catch (Exception e) { AIPlayerSpikeMod.LogError("WarboundAddonApi.OnHostedFrame failed", e); }
    }

    internal static void RaiseShutdown()
    {
        var handler = OnShutdown;
        if (handler == null) return;
        try { handler(); }
        catch (Exception e) { AIPlayerSpikeMod.LogError("WarboundAddonApi.OnShutdown failed", e); }
    }

    // ---- Companion Tab Hook ----
    private static Func<string> _tabLabelGetter;
    private static Action<Rect, World, int> _tabDrawer;
    private static Action _tabResetCallback;

    public static bool HasCompanionTab => _tabDrawer != null;

    public static void RegisterCompanionTab(
        Func<string> labelGetter,
        Action<Rect, World, int> drawTab,
        Action onResetSubModes = null)
    {
        _tabLabelGetter = labelGetter;
        _tabDrawer = drawTab;
        _tabResetCallback = onResetSubModes;
    }

    public static void UnregisterCompanionTab()
    {
        _tabLabelGetter = null;
        _tabDrawer = null;
        _tabResetCallback = null;
    }

    internal static string GetCompanionTabLabel()
    {
        if (_tabLabelGetter == null) return "Add-on";
        try
        {
            string s = _tabLabelGetter();
            return string.IsNullOrEmpty(s) ? "Add-on" : s;
        }
        catch { return "Add-on"; }
    }

    internal static void DrawCompanionTab(Rect panel, World server, int agentIndex)
    {
        if (_tabDrawer == null) return;
        try { _tabDrawer(panel, server, ClampAgentIndex(agentIndex)); }
        catch (Exception e) { AIPlayerSpikeMod.LogError("WarboundAddonApi.DrawCompanionTab failed", e); }
    }

    internal static void NotifyResetSubModes()
    {
        if (_tabResetCallback == null) return;
        try { _tabResetCallback(); }
        catch { }
    }

    // ---- Steward Idle Bed Tile Hook (v1.8.0) ----
    private static Func<World, int, int2?> _stewardIdleTileGetter;

    public static void RegisterStewardIdleTileGetter(Func<World, int, int2?> tileGetter) => _stewardIdleTileGetter = tileGetter;

    internal static bool TryGetStewardIdleTile(World server, int agentIndex, out int2 tile)
    {
        tile = default;
        var getter = _stewardIdleTileGetter;
        if (getter == null) return false;
        try
        {
            int2? res = getter(server, ClampAgentIndex(agentIndex));
            if (res.HasValue) { tile = res.Value; return true; }
        }
        catch { }
        return false;
    }

    // ---- Couple Outfit Color Sync Wrapper (v1.8.0) ----
    public static bool TrySyncCompanionOutfitColors(World server, int agentIndex)
    {
        try
        {
            var a = AgentAt(agentIndex);
            return a != null && AIAppearanceHelper.SyncHostOutfitColors(server, a);
        }
        catch { return false; }
    }

    // ---- Bubble Border Color Override ----
    private static Func<int, Color?> _bubbleColorOverride;

    public static void RegisterBubbleColorOverride(Func<int, Color?> colorGetter)
    {
        _bubbleColorOverride = colorGetter;
    }

    internal static Color? GetBubbleColorOverride(int agentIndex)
    {
        if (_bubbleColorOverride == null) return null;
        try { return _bubbleColorOverride(ClampAgentIndex(agentIndex)); }
        catch { return null; }
    }

    // ---- Chat Subcommand Hook ----
    private static readonly Dictionary<string, Func<World, int, string[], bool>> _chatCommands =
        new Dictionary<string, Func<World, int, string[], bool>>(StringComparer.OrdinalIgnoreCase);

    public static void RegisterChatCommand(string cmd, Func<World, int, string[], bool> handler)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return;
        string key = cmd.Trim().ToLowerInvariant();
        if (handler == null) _chatCommands.Remove(key);
        else _chatCommands[key] = handler;
    }

    internal static bool HasChatCommand(string cmd) =>
        !string.IsNullOrEmpty(cmd) && _chatCommands.ContainsKey(cmd);

    internal static bool TryHandleChatCommand(string cmd, World server, int agentIndex, string[] parts)
    {
        if (string.IsNullOrEmpty(cmd)) return false;
        if (!_chatCommands.TryGetValue(cmd, out var handler) || handler == null) return false;
        try { return handler(server, ClampAgentIndex(agentIndex), parts); }
        catch (Exception e)
        {
            AIPlayerSpikeMod.LogError($"WarboundAddonApi chat command '{cmd}' failed", e);
            return true;
        }
    }

    // ---- Host Chat Interceptor ----
    private static Func<World, string, string, bool> _hostChatInterceptor;

    public static void RegisterHostChatInterceptor(Func<World, string, string, bool> handler)
    {
        _hostChatInterceptor = handler;
    }

    internal static bool TryInterceptHostChat(World server, string text, string speaker)
    {
        var h = _hostChatInterceptor;
        if (h == null) return false;
        try { return h(server, text, speaker); }
        catch (Exception e)
        {
            AIPlayerSpikeMod.LogError("WarboundAddonApi.TryInterceptHostChat failed", e);
            return false;
        }
    }

    // ---- World & Agent Getters ----
    private static int ClampAgentIndex(int agentIndex)
    {
        int n = AIAgent.All.Length;
        if (n <= 0) return 0;
        if (agentIndex < 0) return 0;
        if (agentIndex >= n) return n - 1;
        return agentIndex;
    }

    private static AIAgent AgentAt(int agentIndex)
    {
        var all = AIAgent.All;
        if (all == null || all.Length == 0) return null;
        return all[ClampAgentIndex(agentIndex)];
    }

    public static int CompanionCount => AIAgent.All != null ? AIAgent.All.Length : 0;
    public static string GetWorldId() => AIPlayerSpikeMod.WorldIdNow ?? AIPlayerSpikeMod.WorldId ?? "";
    public static string GetCompanionId(int agentIndex) => AgentAt(agentIndex)?.Id ?? "";
    public static string GetCompanionRoleName(int agentIndex) => AgentAt(agentIndex)?.Name ?? "";
    public static string GetCompanionDisplayName(int agentIndex) => AgentAt(agentIndex)?.DisplayName ?? "";
    public static bool IsCompanionActive(int agentIndex) { var a = AgentAt(agentIndex); return a != null && AIPlayerSpikeMod.IsActive(a); }
    public static bool IsCompanionJoined(int agentIndex) { var a = AgentAt(agentIndex); return a != null && AIPlayerSpikeMod.IsJoined(a); }
    public static bool IsBaseSteward(int agentIndex) { var a = AgentAt(agentIndex); return a != null && AICombatCommander.IsBaseSteward(a); }
    public static Entity GetCompanionEntity(int agentIndex) { var a = AgentAt(agentIndex); return a != null ? AIPlayerSpikeMod.ServerPlayerOf(a) : Entity.Null; }
    public static Entity GetHostEntity(World server) => server != null && server.IsCreated ? AIBody.HostEntity(server) : Entity.Null;

    public static string GetHostName()
    {
        try
        {
            string n = AIBody.HostName();
            if (!string.IsNullOrEmpty(n)) return n;
        }
        catch { }
        return AIBanter.HostFallback(AILoc.ResolveActiveLang());
    }

    public static int2 GetBasePin(World server, out bool isCustom) => AIBaseSteward.GetBasePin(server, out isCustom);
    public static int GetBaseRadius() => AIBaseSteward.GetBaseRadius();

    public static string GetActivityKind(int agentIndex)
    {
        var a = AgentAt(agentIndex);
        if (a == null || !AIPlayerSpikeMod.IsJoined(a)) return "Idle";
        using (AIAgent.Enter(a))
        {
            var cur = AIBody.PeekCurrent();
            bool steward = AICombatCommander.IsBaseSteward(a);
            if (AIBrain.InCombatNow || AICombatChoices.On || (cur != null && cur.Status == SkillStatus.Running && cur is CombatScriptSkill))
                return steward ? "StewardDefend" : "Combat";
            if (cur != null && cur.Status == SkillStatus.Running)
            {
                if (cur is CookSkill) return "Cook";
                if (cur is FarmSkill) return "Farm";
                if (cur is SmeltSkill) return "Smelt";
                if (cur is FishSkill) return "Fish";
                if (cur is MineSkill) return "Mine";
                if (cur is BreakSkill) return steward ? "Wood" : "Forage";
                if (cur is PickupSkill) return "Forage";
            }
            if (steward) return "StewardGuard";
            return "Idle";
        }
    }

    // ---- Tile & Item Helpers ----
    public static bool InspectTile(World server, int2 tile, out bool hasWall, out bool hasDoor, out bool walkable, out int groundTileset)
    {
        hasWall = false;
        hasDoor = false;
        walkable = false;
        groundTileset = 0;
        if (server == null || !server.IsCreated) return false;
        try
        {
            var tr = new AITileReader(server);
            if (!tr.Ok) return false;
            tr.Read(tile, out var cell);
            hasWall = cell.HasWall;
            walkable = cell.Walkable;
            groundTileset = cell.Top.tileset;
            var door = AIDoorFacts.FirstAt(server, tile);
            hasDoor = door.HasValue;
            return true;
        }
        catch { return false; }
    }

    public static bool TryPeekHostCursorItem(World server, out ObjectID id, out int variation, out int amount, out Sprite icon, out string name)
    {
        id = ObjectID.None;
        variation = 0;
        amount = 0;
        icon = null;
        name = "";
        if (server == null || !server.IsCreated) return false;
        try
        {
            var drag = AIEquipHelper.GetHostDragState(server);
            if (!drag.IsHolding || drag.ItemId == ObjectID.None || drag.Amount <= 0) return false;
            id = drag.ItemId;
            variation = drag.Variation;
            amount = drag.Amount;
            icon = drag.Icon;
            name = drag.Name ?? "";
            return true;
        }
        catch { return false; }
    }

    public static bool TryConsumeHostCursorOne(World server, out ObjectID id, out int variation)
    {
        id = ObjectID.None;
        variation = 0;
        if (server == null || !server.IsCreated) return false;
        try
        {
            var drag = AIEquipHelper.GetHostDragState(server);
            if (!drag.IsHolding || drag.ItemId == ObjectID.None || drag.Amount <= 0) return false;
            if (drag.SourceEntity == Entity.Null || drag.SourceSlot < 0) return false;
            var em = server.EntityManager;
            if (!em.Exists(drag.SourceEntity) || !em.HasBuffer<ContainedObjectsBuffer>(drag.SourceEntity)) return false;
            var buf = em.GetBuffer<ContainedObjectsBuffer>(drag.SourceEntity);
            if (drag.SourceSlot >= buf.Length) return false;
            var cur = buf[drag.SourceSlot];
            if (cur.objectID != drag.ItemId || cur.amount <= 0) return false;

            id = cur.objectID;
            variation = cur.variation;
            if (cur.amount <= 1)
                buf[drag.SourceSlot] = default;
            else
            {
                var od = cur.objectData;
                od.amount -= 1;
                cur.objectData = od;
                buf[drag.SourceSlot] = cur;
            }
            return true;
        }
        catch { return false; }
    }

    public static bool TryPeekHostHeldItem(World server, out ObjectID id, out int variation, out int amount, out Sprite icon, out string name)
    {
        id = ObjectID.None;
        variation = 0;
        amount = 0;
        icon = null;
        name = "";
        if (server == null || !server.IsCreated) return false;
        try
        {
            Entity host = AIBody.HostEntity(server);
            var em = server.EntityManager;
            if (host == Entity.Null || !em.Exists(host) || !em.HasComponent<EquippedObjectCD>(host) || !em.HasBuffer<ContainedObjectsBuffer>(host))
                return false;
            int slot = em.GetComponentData<EquippedObjectCD>(host).equippedSlotIndex;
            if (slot < 0 || slot > 9) return false;
            var buf = em.GetBuffer<ContainedObjectsBuffer>(host, true);
            if (slot >= buf.Length) return false;
            var cur = buf[slot];
            if (cur.objectID == ObjectID.None || cur.amount <= 0) return false;

            id = cur.objectID;
            variation = cur.variation;
            amount = cur.amount;
            var info = PugDatabase.GetObjectInfo(id, variation);
            icon = AIEquipHelper.GetItemIcon(id, variation) ?? (info != null ? info.smallIcon : null);
            name = LocalizeItemName(id, id.ToString());
            return true;
        }
        catch { return false; }
    }

    public static bool TryConsumeHostHeldOne(World server, out ObjectID id, out int variation)
    {
        id = ObjectID.None;
        variation = 0;
        if (server == null || !server.IsCreated) return false;
        try
        {
            Entity host = AIBody.HostEntity(server);
            var em = server.EntityManager;
            if (host == Entity.Null || !em.Exists(host) || !em.HasComponent<EquippedObjectCD>(host) || !em.HasBuffer<ContainedObjectsBuffer>(host))
                return false;
            int slot = em.GetComponentData<EquippedObjectCD>(host).equippedSlotIndex;
            if (slot < 0 || slot > 9) return false;
            var buf = em.GetBuffer<ContainedObjectsBuffer>(host);
            if (slot >= buf.Length) return false;
            var cur = buf[slot];
            if (cur.objectID == ObjectID.None || cur.amount <= 0) return false;

            id = cur.objectID;
            variation = cur.variation;
            if (cur.amount <= 1)
                buf[slot] = default;
            else
            {
                var od = cur.objectData;
                od.amount -= 1;
                cur.objectData = od;
                buf[slot] = cur;
            }
            return true;
        }
        catch { return false; }
    }

    public static bool TryGiveItemToPlayer(World server, Entity targetPlayer, ObjectID id, int variation, int amount)
    {
        if (server == null || !server.IsCreated || targetPlayer == Entity.Null || id == ObjectID.None || amount <= 0)
            return false;
        try
        {
            var em = server.EntityManager;
            if (!em.Exists(targetPlayer) || !em.HasBuffer<ContainedObjectsBuffer>(targetPlayer)) return false;
            var buf = em.GetBuffer<ContainedObjectsBuffer>(targetPlayer);
            int safeEnd = math.min(AIBody.MainEnd(em, targetPlayer, buf.Length), buf.Length);
            // Extra belt: always protect X5MultiPet's last 3 slots [mainEnd-3 .. mainEnd) on any bag size
            if (targetPlayer == AIBody.HostEntity(server) && safeEnd > 13)
                safeEnd -= 3;

            var info = PugDatabase.GetObjectInfo(id, variation);
            bool stackable = info == null || info.isStackable;
            int maxStack = stackable ? 9999 : 1;
            int remaining = amount;

            if (stackable)
            {
                for (int s = 0; s < safeEnd && remaining > 0; s++)
                {
                    var cur = buf[s];
                    if (cur.objectID != id || cur.variation != variation || cur.amount >= maxStack) continue;
                    int add = math.min(remaining, maxStack - cur.amount);
                    var od = cur.objectData;
                    od.amount += add;
                    cur.objectData = od;
                    buf[s] = cur;
                    remaining -= add;
                }
            }
            for (int s = 0; s < safeEnd && remaining > 0; s++)
            {
                if (buf[s].objectID != ObjectID.None) continue;
                int put = math.min(remaining, maxStack);
                int itemAmt = (!stackable && info != null && info.initialAmount > 1 && put == 1) ? info.initialAmount : put;
                buf[s] = new ContainedObjectsBuffer
                {
                    objectData = new ObjectDataCD { objectID = id, variation = variation, amount = itemAmt }
                };
                remaining -= put;
            }
            return remaining < amount;
        }
        catch { return false; }
    }

    // ---- UI & Localization Wrappers ----
    public static string GetActiveLanguageCode()
    {
        switch (AILoc.ResolveActiveLang())
        {
            case AILoc.LangMode.Thai: return "th";
            case AILoc.LangMode.SimpChinese: return "zh-CN";
            case AILoc.LangMode.TradChinese: return "zh-TW";
            case AILoc.LangMode.Japanese: return "ja";
            case AILoc.LangMode.Korean: return "ko";
            case AILoc.LangMode.Russian: return "ru";
            case AILoc.LangMode.German: return "de";
            case AILoc.LangMode.French: return "fr";
            case AILoc.LangMode.Italian: return "it";
            case AILoc.LangMode.PortugueseBr: return "pt-BR";
            case AILoc.LangMode.Spanish: return "es";
            case AILoc.LangMode.Polish: return "pl";
            case AILoc.LangMode.Ukrainian: return "uk";
            default: return "en";
        }
    }

    public static string LocalizeItemName(ObjectID id, string fallback = "") =>
        id == ObjectID.None ? (fallback ?? "") : AILoc.GameTerm("Items/" + id, string.IsNullOrEmpty(fallback) ? id.ToString() : fallback);
    public static string TruncateSafe(string text, int maxBaseChars) => AILoc.TruncateSafe(text, maxBaseChars);
    public static float TextWidth(string text) => AICompactFont.TextWidth(text);

    public static void DrawLabel(Rect rect, string text, Color color) => AICompactFont.Draw(rect, text, 1, color);
    public static void DrawFitted(Rect rect, string text, Color color, TextAnchor align = TextAnchor.MiddleLeft, int minSize = 9) =>
        AICompactFont.DrawFitted(rect, text, color, align, minSize);
    public static void DrawWrapped(Rect rect, string text, Color color) => AICompactFont.DrawWrapped(rect, text, color);
    public static string DrawTextField(Rect rect, string text, string controlName) => AICompactFont.DrawTextField(rect, text, controlName);

    public static void FillRect(Rect rect, Color color) => AIInfoPanel.AddonFillRect(rect, color);
    public static void DrawBorder(Rect rect, Color color, float thickness = 1f) => AIInfoPanel.AddonDrawBorder(rect, color, thickness);
    public static void DrawSprite(Rect rect, Sprite sprite, Color tint) => AIInfoPanel.AddonDrawSprite(rect, sprite, tint);
    public static bool DrawButton(Rect rect, string text, bool selected = false) => AIInfoPanel.AddonDrawButton(rect, text, selected);
    public static bool DrawButtonColored(Rect rect, string text, Color textColor) => AIInfoPanel.AddonDrawButtonColored(rect, text, textColor);
    public static void ShowNotice(string text) => AIInfoPanel.AddonShowNotice(text);

    public static void SpeakBubble(int agentIndex, string text, bool sendToChat = true)
    {
        var a = AgentAt(agentIndex);
        if (a == null || string.IsNullOrEmpty(text)) return;
        if (sendToChat)
            AIPlayerSpikeMod.SendBanterLine(a, text);
        else
            AIBanter.RecordBubble(a, ChatPolicy.FontSafe(text));
    }
}
