// AIAppearanceHelper — Companion DisplayName, PlayerCustomization editor & Global Look Presets.
// Workshop-safe 100%: zero System.Reflection, zero Harmony runtime calls, zero System.IO.
// Persistence via UnityEngine.PlayerPrefs (global per slot ID so names/looks carry across worlds)
// + immediate CharacterData save via AICharacterStore.
using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

internal static class AIAppearanceHelper
{
    private const string NameKeyPrefix = "CombatCompanions_CustomName_";
    private const string LookKeyPrefix = "CombatCompanions_LookPreset_";
    internal const int MaxUtf8Bytes = 27;

    internal enum LookField
    {
        Body = 0,
        Eyes = 1,
        EyeColor = 2,
        Hair = 3,
        HairColor = 4,
        SkinColor = 5,
        Shirt = 6,
        ShirtColor = 7,
        Pants = 8,
        PantsColor = 9,
    }

    internal static string GetDisplayName(AIAgent agent)
    {
        if (agent == null) return "";
        try
        {
            string saved = PlayerPrefs.GetString(NameKeyPrefix + agent.Id, "");
            if (!string.IsNullOrEmpty(saved))
            {
                string trimmed = TrimUtf8Safe(saved.Trim(), MaxUtf8Bytes);
                if (!string.IsNullOrEmpty(trimmed)) return trimmed;
            }
        }
        catch { }
        return agent.Name;
    }

    internal static bool HasCustomName(AIAgent agent)
    {
        if (agent == null) return false;
        try
        {
            string saved = PlayerPrefs.GetString(NameKeyPrefix + agent.Id, "");
            return !string.IsNullOrEmpty(saved) && !string.Equals(saved.Trim(), agent.Name, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    // Trims input so its UTF-8 encoding fits within maxBytes (safe for FixedString32Bytes max 29 bytes).
    // Never cuts inside a UTF-8 multi-byte character, Thai combining sequence, or leaves a trailing Thai leading vowel.
    internal static string TrimUtf8Safe(string input, int maxBytes = MaxUtf8Bytes)
    {
        if (string.IsNullOrEmpty(input) || maxBytes <= 0) return "";
        var sb = new StringBuilder(input.Length);
        int bytes = 0;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '\r' || c == '\n' || c == '\t') continue;
            int charBytes = Encoding.UTF8.GetByteCount(new[] { c });
            if (bytes + charBytes > maxBytes) break;
            sb.Append(c);
            bytes += charBytes;
        }
        // Remove dangling Thai leading vowel (เ แ โ ไ ใ) at the very end
        while (sb.Length > 0 && AILoc.IsThaiLeadingVowel(sb[sb.Length - 1]))
            sb.Remove(sb.Length - 1, 1);
        return sb.ToString();
    }

    internal static bool SetCustomName(World server, AIAgent agent, string rawName)
    {
        if (agent == null) return false;
        string clean = TrimUtf8Safe((rawName ?? "").Trim(), MaxUtf8Bytes);
        if (string.IsNullOrEmpty(clean))
        {
            ResetCustomName(server, agent);
            return false;
        }
        try
        {
            PlayerPrefs.SetString(NameKeyPrefix + agent.Id, clean);
            PlayerPrefs.Save();
        }
        catch { }

        ApplyNameLiveAndSave(server, agent, clean);
        AIPlayerSpikeMod.InvalidateMentionNames();
        return true;
    }

    internal static void ResetCustomName(World server, AIAgent agent)
    {
        if (agent == null) return;
        try
        {
            PlayerPrefs.DeleteKey(NameKeyPrefix + agent.Id);
            PlayerPrefs.Save();
        }
        catch { }

        ApplyNameLiveAndSave(server, agent, agent.Name);
        AIPlayerSpikeMod.InvalidateMentionNames();
    }

    private static void ApplyNameLiveAndSave(World server, AIAgent agent, string dispName)
    {
        string safe = TrimUtf8Safe(dispName, MaxUtf8Bytes);
        if (string.IsNullOrEmpty(safe)) safe = agent.Name;

        string worldId = AIPlayerSpikeMod.WorldId;
        var cd = AICharacterStore.GetOrLoadCharacterData(agent, worldId);
        if (cd != null)
        {
            var cust = cd.CharacterCustomization;
            cust.name = new FixedString32Bytes(safe);
            cust.helm = DataBlockAddress.Empty;
            cust.breastArmor = DataBlockAddress.Empty;
            cust.pantsArmor = DataBlockAddress.Empty;
            AICharacterStore.SaveCustomizationImmediate(agent, worldId, cust);
        }

        if (server != null && server.IsCreated && AIPlayerSpikeMod.IsJoined(agent))
        {
            Entity player = AIPlayerSpikeMod.ServerPlayerOf(agent);
            if (player != Entity.Null)
            {
                var em = server.EntityManager;
                if (em.Exists(player))
                {
                    if (em.HasComponent<PlayerCustomizationCD>(player))
                    {
                        var pc = em.GetComponentData<PlayerCustomizationCD>(player);
                        pc.customization.name = new FixedString32Bytes(safe);
                        pc.customization.helm = default;
                        pc.customization.breastArmor = default;
                        pc.customization.pantsArmor = default;
                        pc.triggerCount++;
                        em.SetComponentData(player, pc);
                    }
                    if (em.HasComponent<PlayerGhost>(player))
                    {
                        var pg = em.GetComponentData<PlayerGhost>(player);
                        pg.onlineName = new FixedString32Bytes(safe);
                        em.SetComponentData(player, pg);
                    }
                }
            }
        }
    }

    // ---- PlayerCustomization table & presets ----

    private static PlayerCustomizationTableDataBlock GetTable()
    {
        if (Manager.saves == null) return null;
        return Manager.saves.playerCustomizationTable.TryGet(out PlayerCustomizationTableDataBlock table) ? table : null;
    }

    private static int IndexOf<T>(DataBlockCollection<T> c, DataBlockAddress a) where T : ScriptableDataBlock
    {
        if (c == null) return 0;
        for (int i = 0; i < c.Count; i++)
        {
            if (c[i] != null && c[i].address == a) return i;
        }
        return 0;
    }

    private static int ModWrap(int value, int count)
    {
        if (count <= 0) return 0;
        int r = value % count;
        return r < 0 ? r + count : r;
    }

    private static Color ReadSwatch(ReplacementColorDataBlock block)
    {
        if (block == null || block.colors == null || block.colors.Count == 0)
            return new Color(0.55f, 0.50f, 0.45f, 1f);
        int mid = Mathf.Clamp(block.colors.Count / 2, 0, block.colors.Count - 1);
        Color c = block.colors[mid];
        if (c.a < 0.2f)
        {
            for (int i = 0; i < block.colors.Count; i++)
            {
                if (block.colors[i].a >= 0.5f) { c = block.colors[i]; break; }
            }
        }
        c.a = 1f;
        return c;
    }

    internal static PlayerCustomization ReadCurrentCustomization(AIAgent agent)
    {
        if (agent == null) return default;
        var cd = AICharacterStore.GetOrLoadCharacterData(agent, AIPlayerSpikeMod.WorldId);
        if (cd != null) return cd.CharacterCustomization;
        var t = GetTable();
        if (t == null) return default;
        using (AIAgent.Enter(agent))
        {
            var host = Manager.saves != null ? Manager.saves.GetCharacterCustomization() : default;
            var fallback = AICharacterStore.ComputeDistinctLook(t, host, new PlayerCustomization(t));
            ApplyPresetIfPresent(agent, t, ref fallback);
            return fallback;
        }
    }

    internal static void GetOptionInfo(LookField field, PlayerCustomization cust, out int curOneBased, out int total, out Color swatchColor)
    {
        curOneBased = 1;
        total = 1;
        swatchColor = Color.clear;
        var t = GetTable();
        if (t == null) return;

        try
        {
            switch (field)
            {
                case LookField.Body:
                {
                    var col = t.bodySkinCollection.Get();
                    total = col != null ? Math.Max(1, col.Count) : 1;
                    curOneBased = IndexOf(col, cust.body) + 1;
                    break;
                }
                case LookField.Eyes:
                {
                    var col = t.eyeSkinCollection.Get();
                    total = col != null ? Math.Max(1, col.Count) : 1;
                    curOneBased = IndexOf(col, cust.eyes) + 1;
                    break;
                }
                case LookField.EyeColor:
                {
                    var col = t.eyeReplacementColors.Get();
                    total = col != null ? Math.Max(1, col.Count) : 1;
                    int idx = IndexOf(col, cust.eyesColor);
                    curOneBased = idx + 1;
                    if (col != null && idx >= 0 && idx < col.Count) swatchColor = ReadSwatch(col[idx]);
                    break;
                }
                case LookField.Hair:
                {
                    var col = t.hairSkinCollection.Get();
                    total = col != null ? Math.Max(1, col.Count) : 1;
                    curOneBased = IndexOf(col, cust.hair) + 1;
                    break;
                }
                case LookField.HairColor:
                {
                    var col = t.hairReplacementColors.Get();
                    total = col != null ? Math.Max(1, col.Count) : 1;
                    int idx = IndexOf(col, cust.hairColor);
                    curOneBased = idx + 1;
                    if (col != null && idx >= 0 && idx < col.Count) swatchColor = ReadSwatch(col[idx]);
                    break;
                }
                case LookField.SkinColor:
                {
                    var col = t.skinReplacementColors.Get();
                    total = col != null ? Math.Max(1, col.Count) : 1;
                    int idx = IndexOf(col, cust.skinColor);
                    curOneBased = idx + 1;
                    if (col != null && idx >= 0 && idx < col.Count) swatchColor = ReadSwatch(col[idx]);
                    break;
                }
                case LookField.Shirt:
                {
                    var col = t.shirtSkinCollection.Get();
                    total = col != null ? Math.Max(1, col.Count) : 1;
                    curOneBased = IndexOf(col, cust.shirtSkin) + 1;
                    break;
                }
                case LookField.ShirtColor:
                {
                    var shirts = t.shirtSkinCollection.Get();
                    if (shirts != null && shirts.Count > 0)
                    {
                        int sIdx = Mathf.Clamp(IndexOf(shirts, cust.shirtSkin), 0, shirts.Count - 1);
                        var sc = shirts[sIdx].replacementColorsCollectionRef.Get();
                        if (sc != null && sc.Count > 0)
                        {
                            total = sc.Count;
                            int idx = IndexOf(sc, cust.shirtColor);
                            curOneBased = idx + 1;
                            swatchColor = ReadSwatch(sc[idx]);
                        }
                    }
                    break;
                }
                case LookField.Pants:
                {
                    var col = t.pantsSkinCollection.Get();
                    total = col != null ? Math.Max(1, col.Count) : 1;
                    curOneBased = IndexOf(col, cust.pantsSkin) + 1;
                    break;
                }
                case LookField.PantsColor:
                {
                    var pants = t.pantsSkinCollection.Get();
                    if (pants != null && pants.Count > 0)
                    {
                        int pIdx = Mathf.Clamp(IndexOf(pants, cust.pantsSkin), 0, pants.Count - 1);
                        var pc = pants[pIdx].replacementColorsCollectionRef.Get();
                        if (pc != null && pc.Count > 0)
                        {
                            total = pc.Count;
                            int idx = IndexOf(pc, cust.pantsColor);
                            curOneBased = idx + 1;
                            swatchColor = ReadSwatch(pc[idx]);
                        }
                    }
                    break;
                }
            }
        }
        catch { }
    }

    internal static void StepOption(World server, AIAgent agent, LookField field, int delta)
    {
        if (agent == null) return;
        var t = GetTable();
        if (t == null) return;
        var cust = ReadCurrentCustomization(agent);

        try
        {
            switch (field)
            {
                case LookField.Body:
                {
                    var col = t.bodySkinCollection.Get();
                    if (col != null && col.Count > 0)
                        cust.body = col[ModWrap(IndexOf(col, cust.body) + delta, col.Count)].address;
                    break;
                }
                case LookField.Eyes:
                {
                    var col = t.eyeSkinCollection.Get();
                    if (col != null && col.Count > 0)
                        cust.eyes = col[ModWrap(IndexOf(col, cust.eyes) + delta, col.Count)].address;
                    break;
                }
                case LookField.EyeColor:
                {
                    var col = t.eyeReplacementColors.Get();
                    if (col != null && col.Count > 0)
                        cust.eyesColor = col[ModWrap(IndexOf(col, cust.eyesColor) + delta, col.Count)].address;
                    break;
                }
                case LookField.Hair:
                {
                    var col = t.hairSkinCollection.Get();
                    if (col != null && col.Count > 0)
                        cust.hair = col[ModWrap(IndexOf(col, cust.hair) + delta, col.Count)].address;
                    break;
                }
                case LookField.HairColor:
                {
                    var col = t.hairReplacementColors.Get();
                    if (col != null && col.Count > 0)
                        cust.hairColor = col[ModWrap(IndexOf(col, cust.hairColor) + delta, col.Count)].address;
                    break;
                }
                case LookField.SkinColor:
                {
                    var col = t.skinReplacementColors.Get();
                    var shades = t.hairShadeReplacementColors.Get();
                    if (col != null && col.Count > 0)
                    {
                        int next = ModWrap(IndexOf(col, cust.skinColor) + delta, col.Count);
                        cust.skinColor = col[next].address;
                        if (shades != null && next < shades.Count)
                            cust.hairShadeColor = shades[next].address;
                    }
                    break;
                }
                case LookField.Shirt:
                {
                    var shirts = t.shirtSkinCollection.Get();
                    if (shirts != null && shirts.Count > 0)
                    {
                        int next = ModWrap(IndexOf(shirts, cust.shirtSkin) + delta, shirts.Count);
                        cust.shirtSkin = shirts[next].address;
                        var sc = shirts[next].replacementColorsCollectionRef.Get();
                        if (sc != null && sc.Count > 0)
                            cust.shirtColor = sc[Mathf.Clamp(IndexOf(sc, cust.shirtColor), 0, sc.Count - 1)].address;
                    }
                    break;
                }
                case LookField.ShirtColor:
                {
                    var shirts = t.shirtSkinCollection.Get();
                    if (shirts != null && shirts.Count > 0)
                    {
                        int sIdx = Mathf.Clamp(IndexOf(shirts, cust.shirtSkin), 0, shirts.Count - 1);
                        var sc = shirts[sIdx].replacementColorsCollectionRef.Get();
                        if (sc != null && sc.Count > 0)
                            cust.shirtColor = sc[ModWrap(IndexOf(sc, cust.shirtColor) + delta, sc.Count)].address;
                    }
                    break;
                }
                case LookField.Pants:
                {
                    var pants = t.pantsSkinCollection.Get();
                    if (pants != null && pants.Count > 0)
                    {
                        int next = ModWrap(IndexOf(pants, cust.pantsSkin) + delta, pants.Count);
                        cust.pantsSkin = pants[next].address;
                        var pc = pants[next].replacementColorsCollectionRef.Get();
                        if (pc != null && pc.Count > 0)
                            cust.pantsColor = pc[Mathf.Clamp(IndexOf(pc, cust.pantsColor), 0, pc.Count - 1)].address;
                    }
                    break;
                }
                case LookField.PantsColor:
                {
                    var pants = t.pantsSkinCollection.Get();
                    if (pants != null && pants.Count > 0)
                    {
                        int pIdx = Mathf.Clamp(IndexOf(pants, cust.pantsSkin), 0, pants.Count - 1);
                        var pc = pants[pIdx].replacementColorsCollectionRef.Get();
                        if (pc != null && pc.Count > 0)
                            cust.pantsColor = pc[ModWrap(IndexOf(pc, cust.pantsColor) + delta, pc.Count)].address;
                    }
                    break;
                }
            }
        }
        catch { }

        ApplyLiveAndSave(server, agent, cust);
    }

    internal static void RandomizeLook(World server, AIAgent agent)
    {
        if (agent == null) return;
        var t = GetTable();
        if (t == null) return;
        var cust = ReadCurrentCustomization(agent);
        try
        {
            var bodies = t.bodySkinCollection.Get();
            var eyes = t.eyeSkinCollection.Get();
            var eyeColors = t.eyeReplacementColors.Get();
            var hairs = t.hairSkinCollection.Get();
            var hairColors = t.hairReplacementColors.Get();
            var skins = t.skinReplacementColors.Get();
            var shades = t.hairShadeReplacementColors.Get();
            var shirts = t.shirtSkinCollection.Get();
            var pants = t.pantsSkinCollection.Get();

            if (bodies != null && bodies.Count > 0) cust.body = bodies[UnityEngine.Random.Range(0, bodies.Count)].address;
            if (eyes != null && eyes.Count > 0) cust.eyes = eyes[UnityEngine.Random.Range(0, eyes.Count)].address;
            if (eyeColors != null && eyeColors.Count > 0) cust.eyesColor = eyeColors[UnityEngine.Random.Range(0, eyeColors.Count)].address;
            if (hairs != null && hairs.Count > 0) cust.hair = hairs[UnityEngine.Random.Range(0, hairs.Count)].address;
            if (hairColors != null && hairColors.Count > 0) cust.hairColor = hairColors[UnityEngine.Random.Range(0, hairColors.Count)].address;
            if (skins != null && skins.Count > 0)
            {
                int s = UnityEngine.Random.Range(0, skins.Count);
                cust.skinColor = skins[s].address;
                if (shades != null && s < shades.Count) cust.hairShadeColor = shades[s].address;
            }
            if (shirts != null && shirts.Count > 0)
            {
                int sh = UnityEngine.Random.Range(0, shirts.Count);
                cust.shirtSkin = shirts[sh].address;
                var sc = shirts[sh].replacementColorsCollectionRef.Get();
                if (sc != null && sc.Count > 0) cust.shirtColor = sc[UnityEngine.Random.Range(0, sc.Count)].address;
            }
            if (pants != null && pants.Count > 0)
            {
                int pa = UnityEngine.Random.Range(0, pants.Count);
                cust.pantsSkin = pants[pa].address;
                var pc = pants[pa].replacementColorsCollectionRef.Get();
                if (pc != null && pc.Count > 0) cust.pantsColor = pc[UnityEngine.Random.Range(0, pc.Count)].address;
            }
        }
        catch { }

        ApplyLiveAndSave(server, agent, cust);
    }

    internal static void CopyHostLook(World server, AIAgent agent)
    {
        if (agent == null || Manager.saves == null) return;
        var cur = ReadCurrentCustomization(agent);
        var host = Manager.saves.GetCharacterCustomization();
        host.name = cur.name;
        host.role = cur.role;
        host.helm = DataBlockAddress.Empty;
        host.breastArmor = DataBlockAddress.Empty;
        host.pantsArmor = DataBlockAddress.Empty;
        ApplyLiveAndSave(server, agent, host);
    }

    internal static void ResetDefaultLook(World server, AIAgent agent)
    {
        if (agent == null) return;
        try
        {
            PlayerPrefs.DeleteKey(LookKeyPrefix + agent.Id);
            PlayerPrefs.Save();
        }
        catch { }

        var t = GetTable();
        if (t == null) return;
        var cur = ReadCurrentCustomization(agent);
        using (AIAgent.Enter(agent))
        {
            var host = Manager.saves != null ? Manager.saves.GetCharacterCustomization() : default;
            var def = AICharacterStore.ComputeDistinctLook(t, host, new PlayerCustomization(t));
            def.role = cur.role;
            def.name = new FixedString32Bytes(TrimUtf8Safe(agent.DisplayName, MaxUtf8Bytes));
            def.helm = DataBlockAddress.Empty;
            def.breastArmor = DataBlockAddress.Empty;
            def.pantsArmor = DataBlockAddress.Empty;
            ApplyLiveAndSave(server, agent, def, savePreset: false);
        }
    }

    internal static void ApplyLiveAndSave(World server, AIAgent agent, PlayerCustomization cust, bool savePreset = true)
    {
        if (agent == null) return;
        string safeName = TrimUtf8Safe(agent.DisplayName, MaxUtf8Bytes);
        cust.name = new FixedString32Bytes(safeName);
        cust.helm = DataBlockAddress.Empty;
        cust.breastArmor = DataBlockAddress.Empty;
        cust.pantsArmor = DataBlockAddress.Empty;

        string worldId = AIPlayerSpikeMod.WorldId;
        AICharacterStore.SaveCustomizationImmediate(agent, worldId, cust);
        if (savePreset) SaveLookPreset(agent, cust);

        if (server != null && server.IsCreated && AIPlayerSpikeMod.IsJoined(agent))
        {
            Entity player = AIPlayerSpikeMod.ServerPlayerOf(agent);
            if (player != Entity.Null)
            {
                var em = server.EntityManager;
                if (em.Exists(player))
                {
                    if (em.HasComponent<PlayerCustomizationCD>(player))
                    {
                        var prevCust = em.GetComponentData<PlayerCustomizationCD>(player);
                        var net = PlayerCustomizationNetcode.ConvertFromAddress(cust);
                        net.helm = default;
                        net.breastArmor = default;
                        net.pantsArmor = default;
                        prevCust.customization = net;
                        prevCust.triggerCount++;
                        em.SetComponentData(player, prevCust);
                    }
                    if (em.HasComponent<PlayerGhost>(player))
                    {
                        var pg = em.GetComponentData<PlayerGhost>(player);
                        pg.onlineName = new FixedString32Bytes(safeName);
                        em.SetComponentData(player, pg);
                    }
                }
            }
        }
        InvalidatePreview(agent);
    }

    private static DataBlockAddress ResolveMatchingPaletteColor(
        DataBlockCollection<ReplacementColorDataBlock> dstCol,
        DataBlockCollection<ReplacementColorDataBlock> srcCol,
        DataBlockAddress hostColorAddr)
    {
        if (dstCol == null || dstCol.Count == 0) return hostColorAddr;
        for (int i = 0; i < dstCol.Count; i++)
        {
            if (dstCol[i] != null && dstCol[i].address == hostColorAddr)
                return hostColorAddr;
        }
        Color target = Color.white;
        bool hasTarget = false;
        if (srcCol != null)
        {
            for (int i = 0; i < srcCol.Count; i++)
            {
                if (srcCol[i] != null && srcCol[i].address == hostColorAddr)
                {
                    target = ReadSwatch(srcCol[i]);
                    hasTarget = true;
                    break;
                }
            }
        }
        if (!hasTarget) return dstCol[0] != null ? dstCol[0].address : hostColorAddr;
        DataBlockAddress best = dstCol[0] != null ? dstCol[0].address : hostColorAddr;
        float bestDistSq = float.MaxValue;
        for (int i = 0; i < dstCol.Count; i++)
        {
            if (dstCol[i] == null) continue;
            Color c = ReadSwatch(dstCol[i]);
            float dr = c.r - target.r, dg = c.g - target.g, db = c.b - target.b;
            float d2 = dr * dr + dg * dg + db * db;
            if (d2 < bestDistSq)
            {
                bestDistSq = d2;
                best = dstCol[i].address;
            }
        }
        return best;
    }

    internal static bool SyncHostOutfitColors(World server, AIAgent agent)
    {
        if (agent == null) return false;
        var t = GetTable();
        if (t == null) return false;
        try
        {
            PlayerCustomization host = (Manager.main != null && Manager.main.player != null)
                ? Manager.main.player.activeCustomization
                : (Manager.saves != null ? Manager.saves.GetCharacterCustomization() : default);
            if (host.shirtSkin == DataBlockAddress.Empty && host.shirtColor == DataBlockAddress.Empty && Manager.saves != null)
                host = Manager.saves.GetCharacterCustomization();

            var cust = ReadCurrentCustomization(agent);
            var shirts = t.shirtSkinCollection.Get();
            if (shirts != null && shirts.Count > 0)
            {
                int compIdx = Mathf.Clamp(IndexOf(shirts, cust.shirtSkin), 0, shirts.Count - 1);
                int hostIdx = Mathf.Clamp(IndexOf(shirts, host.shirtSkin), 0, shirts.Count - 1);
                cust.shirtColor = ResolveMatchingPaletteColor(
                    shirts[compIdx].replacementColorsCollectionRef.Get(),
                    shirts[hostIdx].replacementColorsCollectionRef.Get(),
                    host.shirtColor);
            }
            var pants = t.pantsSkinCollection.Get();
            if (pants != null && pants.Count > 0)
            {
                int compIdx = Mathf.Clamp(IndexOf(pants, cust.pantsSkin), 0, pants.Count - 1);
                int hostIdx = Mathf.Clamp(IndexOf(pants, host.pantsSkin), 0, pants.Count - 1);
                cust.pantsColor = ResolveMatchingPaletteColor(
                    pants[compIdx].replacementColorsCollectionRef.Get(),
                    pants[hostIdx].replacementColorsCollectionRef.Get(),
                    host.pantsColor);
            }
            ApplyLiveAndSave(server, agent, cust, savePreset: true);
            InvalidatePreview(agent);
            return true;
        }
        catch { return false; }
    }

    private static void SaveLookPreset(AIAgent agent, PlayerCustomization cust)
    {
        var t = GetTable();
        if (t == null) return;
        try
        {
            int body = IndexOf(t.bodySkinCollection.Get(), cust.body);
            int eyes = IndexOf(t.eyeSkinCollection.Get(), cust.eyes);
            int eyeCol = IndexOf(t.eyeReplacementColors.Get(), cust.eyesColor);
            int hair = IndexOf(t.hairSkinCollection.Get(), cust.hair);
            int hairCol = IndexOf(t.hairReplacementColors.Get(), cust.hairColor);
            int skinCol = IndexOf(t.skinReplacementColors.Get(), cust.skinColor);
            var shirts = t.shirtSkinCollection.Get();
            int shirt = IndexOf(shirts, cust.shirtSkin);
            int shirtCol = (shirts != null && shirt >= 0 && shirt < shirts.Count)
                ? IndexOf(shirts[shirt].replacementColorsCollectionRef.Get(), cust.shirtColor) : 0;
            var pants = t.pantsSkinCollection.Get();
            int pant = IndexOf(pants, cust.pantsSkin);
            int pantCol = (pants != null && pant >= 0 && pant < pants.Count)
                ? IndexOf(pants[pant].replacementColorsCollectionRef.Get(), cust.pantsColor) : 0;

            string csv = $"{body},{eyes},{eyeCol},{hair},{hairCol},{skinCol},{shirt},{shirtCol},{pant},{pantCol}";
            PlayerPrefs.SetString(LookKeyPrefix + agent.Id, csv);
            PlayerPrefs.Save();
        }
        catch { }
    }

    internal static void ApplyPresetIfPresent(AIAgent agent, PlayerCustomizationTableDataBlock t, ref PlayerCustomization cust)
    {
        if (agent == null || t == null) return;
        try
        {
            string csv = PlayerPrefs.GetString(LookKeyPrefix + agent.Id, "");
            if (string.IsNullOrEmpty(csv)) return;
            string[] parts = csv.Split(',');
            if (parts.Length < 10) return;

            int[] idx = new int[10];
            for (int i = 0; i < 10; i++)
            {
                if (!int.TryParse(parts[i], out idx[i])) return;
            }

            var bodies = t.bodySkinCollection.Get();
            var eyes = t.eyeSkinCollection.Get();
            var eyeColors = t.eyeReplacementColors.Get();
            var hairs = t.hairSkinCollection.Get();
            var hairColors = t.hairReplacementColors.Get();
            var skins = t.skinReplacementColors.Get();
            var shades = t.hairShadeReplacementColors.Get();
            var shirts = t.shirtSkinCollection.Get();
            var pants = t.pantsSkinCollection.Get();

            if (bodies != null && bodies.Count > 0) cust.body = bodies[ModWrap(idx[0], bodies.Count)].address;
            if (eyes != null && eyes.Count > 0) cust.eyes = eyes[ModWrap(idx[1], eyes.Count)].address;
            if (eyeColors != null && eyeColors.Count > 0) cust.eyesColor = eyeColors[ModWrap(idx[2], eyeColors.Count)].address;
            if (hairs != null && hairs.Count > 0) cust.hair = hairs[ModWrap(idx[3], hairs.Count)].address;
            if (hairColors != null && hairColors.Count > 0) cust.hairColor = hairColors[ModWrap(idx[4], hairColors.Count)].address;
            if (skins != null && skins.Count > 0)
            {
                int s = ModWrap(idx[5], skins.Count);
                cust.skinColor = skins[s].address;
                if (shades != null && s < shades.Count) cust.hairShadeColor = shades[s].address;
            }
            if (shirts != null && shirts.Count > 0)
            {
                int sh = ModWrap(idx[6], shirts.Count);
                cust.shirtSkin = shirts[sh].address;
                var sc = shirts[sh].replacementColorsCollectionRef.Get();
                if (sc != null && sc.Count > 0) cust.shirtColor = sc[ModWrap(idx[7], sc.Count)].address;
            }
            if (pants != null && pants.Count > 0)
            {
                int pa = ModWrap(idx[8], pants.Count);
                cust.pantsSkin = pants[pa].address;
                var pc = pants[pa].replacementColorsCollectionRef.Get();
                if (pc != null && pc.Count > 0) cust.pantsColor = pc[ModWrap(idx[9], pc.Count)].address;
            }
        }
        catch { }
    }

    // Authentic Core Keeper CPU sprite compositor (zero Camera.Render, zero World Lit Shader, zero Reflection).
    // Full-bright UI lighting (ignores cave darkness sr.color), tight bounding-box zoom (~3x larger),
    // and 4-direction rotation (_previewDir: 0=Front, 1=Right, 2=Back, 3=Left).
    private const int PreviewTexSize = 64;
    // Fixed viewport window (18x26 centered on x=32, baseline y=14) -> guaranteed crisp 3x (54x78) in 54x82 Equipment box
    private const int PreviewCropX = 23;
    private const int PreviewCropY = 11;
    private const int PreviewCropW = 18;
    private const int PreviewCropH = 26;
    private static readonly Dictionary<string, PlayerController> _pcCache = new Dictionary<string, PlayerController>(4);
    private static readonly Dictionary<string, float> _pcNextScanAt = new Dictionary<string, float>(4);
    private static readonly Dictionary<string, Texture2D> _previewTexCache = new Dictionary<string, Texture2D>(4);
    private static readonly Dictionary<string, int> _previewHashCache = new Dictionary<string, int>(4);
    private static readonly Dictionary<string, bool> _previewValidCache = new Dictionary<string, bool>(4);

    private static Color32[] _canvasPixels;
    private static int _previewDir; // 0 = Front (South), 1 = Right (East), 2 = Back (North), 3 = Left (West)
    private static bool _previewHideArmor;

    internal static int PreviewRotate => _previewDir;
    internal static bool PreviewHideArmor => _previewHideArmor;

    internal static void TogglePreviewRotate()
    {
        _previewDir = (_previewDir + 1) % 4;
        _previewHashCache.Clear();
        _previewValidCache.Clear();
    }

    internal static void ResetPreviewRotation()
    {
        if (_previewDir == 0) return;
        _previewDir = 0;
        _previewHashCache.Clear();
        _previewValidCache.Clear();
    }

    internal static void TogglePreviewHideArmor()
    {
        _previewHideArmor = !_previewHideArmor;
        _previewHashCache.Clear();
    }

    internal static void InvalidatePreview(AIAgent agent = null)
    {
        if (agent == null)
        {
            _previewHashCache.Clear();
            _previewValidCache.Clear();
            return;
        }
        _previewHashCache.Remove(agent.Id);
        _previewValidCache.Remove(agent.Id);
    }

    internal static void Shutdown()
    {
        _pcCache.Clear();
        _pcNextScanAt.Clear();
        _previewHashCache.Clear();
        _previewValidCache.Clear();
        foreach (var kv in _previewTexCache)
        {
            if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
        }
        _previewTexCache.Clear();
        _canvasPixels = null;
    }

    internal static bool TryGetCompanionVisualPos(AIAgent agent, out Vector3 visualPos)
    {
        visualPos = Vector3.zero;
        var pc = FindCompanionPlayerController(agent);
        if (pc == null) return false;
        visualPos = pc.transform.position;
        return true;
    }

    private static PlayerController FindCompanionPlayerController(AIAgent agent)
    {
        if (agent == null || !AIPlayerSpikeMod.IsJoined(agent))
        {
            if (agent != null) _pcCache.Remove(agent.Id);
            return null;
        }

        if (_pcCache.TryGetValue(agent.Id, out PlayerController cached) && cached != null && !cached.isLocal)
            return cached;

        float now = Time.unscaledTime;
        if (_pcNextScanAt.TryGetValue(agent.Id, out float nextAt) && now < nextAt)
            return null;

        _pcNextScanAt[agent.Id] = now + 1.0f;
        _pcCache.Remove(agent.Id);

        string wantDisp = TrimUtf8Safe(agent.DisplayName, MaxUtf8Bytes);
        string wantRaw = agent.Name;
        PlayerController found = null;
        try
        {
            var pcs = UnityEngine.Object.FindObjectsByType<PlayerController>(FindObjectsSortMode.None);
            for (int i = 0; i < pcs.Length; i++)
            {
                var pc = pcs[i];
                if (pc == null || pc.isLocal) continue;
                string pn = pc.playerName;
                string nn = pc.networkName;
                string cn = pc.activeCustomization.name.ToString();
                if (string.Equals(pn, wantDisp, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(nn, wantDisp, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cn, wantDisp, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pn, wantRaw, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cn, wantRaw, StringComparison.OrdinalIgnoreCase))
                {
                    found = pc;
                    break;
                }
            }
        }
        catch { }

        if (found != null) _pcCache[agent.Id] = found;
        return found;
    }

    private static int SpriteId(SpriteSheetSkin skin, bool forceInclude)
    {
        if (skin == null || skin.sr == null || skin.sr.sprite == null) return 0;
        if (!forceInclude && !skin.sr.enabled) return 0;
        return skin.sr.sprite.GetInstanceID();
    }

    private static int ComputePreviewKey(PlayerController pc, PlayerCustomization cust, bool hideArmor)
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + _previewDir;
            h = h * 31 + (hideArmor ? 1 : 0);
            h = h * 31 + cust.body.GetHashCode();
            h = h * 31 + cust.eyes.GetHashCode();
            h = h * 31 + cust.eyesColor.GetHashCode();
            h = h * 31 + cust.hair.GetHashCode();
            h = h * 31 + cust.hairColor.GetHashCode();
            h = h * 31 + cust.hairShadeColor.GetHashCode();
            h = h * 31 + cust.skinColor.GetHashCode();
            h = h * 31 + cust.shirtSkin.GetHashCode();
            h = h * 31 + cust.shirtColor.GetHashCode();
            h = h * 31 + cust.pantsSkin.GetHashCode();
            h = h * 31 + cust.pantsColor.GetHashCode();
            h = h * 31 + SpriteId(pc.bodySkin, true);
            h = h * 31 + SpriteId(pc.eyesSkin, true);
            h = h * 31 + SpriteId(pc.pantsSkin, hideArmor);
            h = h * 31 + SpriteId(pc.shirtSkin, hideArmor);
            h = h * 31 + SpriteId(pc.hairShadeSkin, hideArmor);
            h = h * 31 + SpriteId(pc.hairSkin, hideArmor);
            if (!hideArmor)
            {
                h = h * 31 + SpriteId(pc.pantsArmorSkin, false);
                h = h * 31 + SpriteId(pc.breastArmorSkin, false);
                h = h * 31 + SpriteId(pc.helmSkin, false);
            }
            return h;
        }
    }

    // Full-bright directional Idle frame read: prefers the un-packed SpriteSheetSkin.skin sheet
    // so the preview ALWAYS faces the requested previewDir (0=Front, 1=Right, 2=Back, 3=Left)
    // and never copies live world facing, animation frame, or sr.flipX.
    private static Color32[] ReadDirectionalPixels(SpriteSheetSkin skin, int dir, out int w, out int h, out bool autoFlipX, out bool fromSheet)
    {
        w = 0; h = 0; autoFlipX = false; fromSheet = false;
        if (skin == null || skin.sr == null || skin.sr.sprite == null) return null;
        Sprite sprite = skin.sr.sprite;
        Texture2D sheet = skin.skin;
        Texture2D srcTex = null;
        int rx = 0, ry = 0, cellW = 0, cellH = 0;

        // Try reading the idle directional cell from the un-packed SpriteSheetSkin.skin texture first
        if (sheet != null && sheet.width >= 16 && sheet.height >= 48)
        {
            int fw = Mathf.RoundToInt(sprite.rect.width);
            int fh = Mathf.RoundToInt(sprite.rect.height);
            if (fw > 0 && fh > 0 && sheet.width % fw == 0 && sheet.height % fh == 0 && (sheet.height / fh) >= 3)
            {
                cellW = fw;
                cellH = fh;
                fromSheet = true;
            }
            else if (sheet.width % 32 == 0 && sheet.height % 32 == 0 && (sheet.height / 32) >= 3)
            {
                cellW = 32;
                cellH = 32;
                fromSheet = true;
            }
            if (fromSheet)
            {
                srcTex = sheet;
                // Core Keeper sheet idle column 0; rows from top: 0=Front(Down), 1=Side(Right), 2=Back(Up)
                int row = dir == 0 ? 0 : (dir == 2 ? 2 : 1);
                rx = 0;
                ry = Mathf.Clamp(sheet.height - (row + 1) * cellH, 0, sheet.height - cellH);
                autoFlipX = (dir == 3); // Left = mirrored Right side
            }
        }

        // Fallback: read directly from sprite.texture using exact sprite.textureRect (never mix atlas rect with skin)
        if (!fromSheet)
        {
            srcTex = sprite.texture;
            if (srcTex == null) return null;
            Rect r = sprite.textureRect;
            cellW = Mathf.Clamp(Mathf.RoundToInt(r.width), 1, srcTex.width);
            cellH = Mathf.Clamp(Mathf.RoundToInt(r.height), 1, srcTex.height);
            rx = Mathf.Clamp(Mathf.RoundToInt(r.x), 0, srcTex.width - cellW);
            ry = Mathf.Clamp(Mathf.RoundToInt(r.y), 0, srcTex.height - cellH);
            autoFlipX = (dir == 3); // never inherit live world skin.sr.flipX
        }

        w = cellW;
        h = cellH;

        RenderTexture tmpRt = RenderTexture.GetTemporary(srcTex.width, srcTex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        tmpRt.filterMode = FilterMode.Point;
        tmpRt.antiAliasing = 1;
        RenderTexture prev = RenderTexture.active;
        Texture2D scratch = null;
        try
        {
            Graphics.Blit(srcTex, tmpRt);
            RenderTexture.active = tmpRt;
            scratch = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            scratch.ReadPixels(new Rect(rx, srcTex.height - ry - h, w, h), 0, 0);
            scratch.Apply(false, false);
            return scratch.GetPixels32();
        }
        catch
        {
            return null;
        }
        finally
        {
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(tmpRt);
            if (scratch != null) UnityEngine.Object.Destroy(scratch);
        }
    }

    private static Color32 ApplyPalette(Color32 p, List<Color> srcColors, List<Color> dstColors)
    {
        if (p.a < 12 || srcColors == null || dstColors == null) return p;
        int n = Math.Min(srcColors.Count, dstColors.Count);
        for (int i = 0; i < n; i++)
        {
            Color32 s = srcColors[i];
            Color32 sLin = srcColors[i].linear;
            bool matchSrgb = Math.Abs(p.r - s.r) <= 14 && Math.Abs(p.g - s.g) <= 14 && Math.Abs(p.b - s.b) <= 14;
            bool matchLin = Math.Abs(p.r - sLin.r) <= 14 && Math.Abs(p.g - sLin.g) <= 14 && Math.Abs(p.b - sLin.b) <= 14;
            if (matchSrgb || matchLin)
            {
                Color32 d = dstColors[i];
                return new Color32(d.r, d.g, d.b, p.a);
            }
        }
        return p;
    }

    private static bool BlendLayer(SpriteSheetSkin skin, Transform bodyRoot, bool forceInclude, List<Color> srcColors, List<Color> dstColors, int dir, ref int bodySheetBottomOffset, bool isBodyLayer)
    {
        if (skin == null || skin.sr == null || skin.sr.sprite == null) return false;
        if (!forceInclude && !skin.sr.enabled) return false;

        Sprite sprite = skin.sr.sprite;
        Color32[] src = ReadDirectionalPixels(skin, dir, out int sw, out int sh, out bool doFlip, out bool fromSheet);
        if (src == null || sw <= 0 || sh <= 0) return false;

        // Compute true opaque foot pixel bottom of bodySkin row 0 once so fromSheet and atlas layers share the exact foot/head baseline
        if (isBodyLayer && fromSheet && bodySheetBottomOffset < 0)
        {
            int foundY = 0;
            bool anyOpaque = false;
            for (int y = 0; y < sh && !anyOpaque; y++)
            {
                int row = y * sw;
                for (int x = 0; x < sw; x++)
                {
                    if (src[row + x].a >= 16) { foundY = y; anyOpaque = true; break; }
                }
            }
            bodySheetBottomOffset = foundY;
        }

        // Shared baseline (centerX=32, feetY=14) with unscaled local offset so all 4 companions share identical scale
        float ppu = sprite.pixelsPerUnit > 0f ? sprite.pixelsPerUnit : 16f;
        Vector2 localOff = Vector2.zero;
        if (!fromSheet && bodyRoot != null && skin.sr.transform != bodyRoot)
        {
            Vector3 rel = bodyRoot.InverseTransformPoint(skin.sr.transform.position);
            Vector3 ls = bodyRoot.lossyScale;
            float sx = Mathf.Abs(ls.x) > 0.001f ? ls.x : 1f;
            float sy = Mathf.Abs(ls.y) > 0.001f ? ls.y : 1f;
            localOff = new Vector2(rel.x / sx, rel.y / sy);
        }

        int footPad = bodySheetBottomOffset >= 0 ? bodySheetBottomOffset : 0;
        Vector2 pivot = fromSheet
            ? new Vector2(sw * 0.5f, footPad)
            : (sprite.pivot - sprite.textureRectOffset);
        int baseX = doFlip
            ? Mathf.RoundToInt(32f + localOff.x * ppu - (sw - pivot.x))
            : Mathf.RoundToInt(32f + localOff.x * ppu - pivot.x);
        int baseY = Mathf.RoundToInt(14f + localOff.y * ppu - pivot.y);
        bool wroteAny = false;

        for (int y = 0; y < sh; y++)
        {
            int dy = baseY + y;
            if (dy < 0 || dy >= PreviewTexSize) continue;
            for (int x = 0; x < sw; x++)
            {
                int sx = doFlip ? (sw - 1 - x) : x;
                Color32 p = src[y * sw + sx];
                if (p.a < 16) continue;
                // Full-bright UI color: deliberately ignores sr.color (cave darkness)
                if (srcColors != null && dstColors != null)
                    p = ApplyPalette(p, srcColors, dstColors);

                int dx = baseX + x;
                if (dx < 0 || dx >= PreviewTexSize) continue;
                int ci = dy * PreviewTexSize + dx;
                Color32 bg = _canvasPixels[ci];
                float sa = p.a / 255f;
                float ia = 1f - sa;
                _canvasPixels[ci] = new Color32(
                    (byte)Mathf.Clamp(p.r * sa + bg.r * ia, 0f, 255f),
                    (byte)Mathf.Clamp(p.g * sa + bg.g * ia, 0f, 255f),
                    (byte)Mathf.Clamp(p.b * sa + bg.b * ia, 0f, 255f),
                    (byte)Mathf.Clamp((sa + (bg.a / 255f) * ia) * 255f, 0f, 255f));
                wroteAny = true;
            }
        }
        return wroteAny;
    }

    private static List<Color> GetSourceColors(DataBlockRef<SourceColorDataBlock> r)
    {
        if (r == null) return null;
        return r.TryGet(out SourceColorDataBlock b) ? b.colors : null;
    }

    private static List<Color> GetReplacementColors<T>(DataBlockCollection<T> col, DataBlockAddress addr) where T : ScriptableDataBlock
    {
        if (col == null) return null;
        for (int i = 0; i < col.Count; i++)
        {
            if (col[i] != null && col[i].address == addr && col[i] is ReplacementColorDataBlock rc)
                return rc.colors;
        }
        return null;
    }

    private static bool RenderLivePreview(AIAgent agent, bool hideArmor, out Texture2D outTex)
    {
        outTex = null;
        var pc = FindCompanionPlayerController(agent);
        if (pc == null) return false;

        var cust = ReadCurrentCustomization(agent);
        int key = ComputePreviewKey(pc, cust, hideArmor);

        if (_previewTexCache.TryGetValue(agent.Id, out Texture2D cachedTex) && cachedTex != null
            && _previewHashCache.TryGetValue(agent.Id, out int cachedKey) && cachedKey == key)
        {
            if (_previewValidCache.TryGetValue(agent.Id, out bool valid) && valid)
            {
                outTex = cachedTex;
                return true;
            }
            return false;
        }

        if (_canvasPixels == null || _canvasPixels.Length != PreviewTexSize * PreviewTexSize)
            _canvasPixels = new Color32[PreviewTexSize * PreviewTexSize];
        else
            Array.Clear(_canvasPixels, 0, _canvasPixels.Length);

        var t = GetTable();
        List<Color> skinSrc = null, skinDst = null;
        List<Color> hairSrc = null, hairDst = null;
        List<Color> shadeSrc = null, shadeDst = null;
        List<Color> eyeSrc = null, eyeDst = null;
        List<Color> shirtSrc = null, shirtDst = null;
        List<Color> pantsSrc = null, pantsDst = null;

        if (t != null)
        {
            try
            {
                skinSrc = GetSourceColors(t.skinSourceColors);
                skinDst = GetReplacementColors(t.skinReplacementColors.Get(), cust.skinColor);
                hairSrc = GetSourceColors(t.hairSourceColors);
                hairDst = GetReplacementColors(t.hairReplacementColors.Get(), cust.hairColor);
                shadeSrc = GetSourceColors(t.hairShadeSourceColors);
                shadeDst = GetReplacementColors(t.hairShadeReplacementColors.Get(), cust.hairShadeColor);
                eyeSrc = GetSourceColors(t.eyeSourceColors);
                eyeDst = GetReplacementColors(t.eyeReplacementColors.Get(), cust.eyesColor);

                var shirts = t.shirtSkinCollection.Get();
                if (shirts != null && shirts.Count > 0)
                {
                    int si = Mathf.Clamp(IndexOf(shirts, cust.shirtSkin), 0, shirts.Count - 1);
                    shirtSrc = GetSourceColors(shirts[si].sourceColors);
                    shirtDst = GetReplacementColors(shirts[si].replacementColorsCollectionRef.Get(), cust.shirtColor);
                }
                var pants = t.pantsSkinCollection.Get();
                if (pants != null && pants.Count > 0)
                {
                    int pi = Mathf.Clamp(IndexOf(pants, cust.pantsSkin), 0, pants.Count - 1);
                    pantsSrc = GetSourceColors(pants[pi].sourceColors);
                    pantsDst = GetReplacementColors(pants[pi].replacementColorsCollectionRef.Get(), cust.pantsColor);
                }
            }
            catch { }
        }

        int dir = _previewDir;
        Transform bodyRoot = (pc.bodySkin != null && pc.bodySkin.sr != null) ? pc.bodySkin.sr.transform : pc.transform;
        int bodyBottom = -1;
        bool hasVisible = false;
        hasVisible |= BlendLayer(pc.bodySkin, bodyRoot, true, skinSrc, skinDst, dir, ref bodyBottom, true);
        hasVisible |= BlendLayer(pc.eyesSkin, bodyRoot, true, eyeSrc, eyeDst, dir, ref bodyBottom, false);
        hasVisible |= BlendLayer(pc.pantsSkin, bodyRoot, hideArmor, pantsSrc, pantsDst, dir, ref bodyBottom, false);
        hasVisible |= BlendLayer(pc.shirtSkin, bodyRoot, hideArmor, shirtSrc, shirtDst, dir, ref bodyBottom, false);
        hasVisible |= BlendLayer(pc.hairShadeSkin, bodyRoot, hideArmor, shadeSrc, shadeDst, dir, ref bodyBottom, false);
        hasVisible |= BlendLayer(pc.hairSkin, bodyRoot, hideArmor, hairSrc, hairDst, dir, ref bodyBottom, false);
        if (!hideArmor)
        {
            hasVisible |= BlendLayer(pc.pantsArmorSkin, bodyRoot, false, null, null, dir, ref bodyBottom, false);
            hasVisible |= BlendLayer(pc.breastArmorSkin, bodyRoot, false, null, null, dir, ref bodyBottom, false);
            hasVisible |= BlendLayer(pc.helmSkin, bodyRoot, false, null, null, dir, ref bodyBottom, false);
        }

        // SINGLE FIXED viewport sub-rect (28x36) for ALL 4 companions so Tank, Fighter, Mage & Ranger match 1:1 in size
        if (hasVisible)
        {
            var cropped = new Color32[PreviewCropW * PreviewCropH];
            for (int y = 0; y < PreviewCropH; y++)
            {
                int srcRow = (PreviewCropY + y) * PreviewTexSize + PreviewCropX;
                int dstRow = y * PreviewCropW;
                Array.Copy(_canvasPixels, srcRow, cropped, dstRow, PreviewCropW);
            }

            if (cachedTex == null || cachedTex.width != PreviewCropW || cachedTex.height != PreviewCropH)
            {
                if (cachedTex != null) UnityEngine.Object.Destroy(cachedTex);
                cachedTex = new Texture2D(PreviewCropW, PreviewCropH, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "CC_Preview_" + agent.Id
                };
                _previewTexCache[agent.Id] = cachedTex;
            }
            cachedTex.SetPixels32(cropped);
            cachedTex.Apply(false, false);
        }

        _previewHashCache[agent.Id] = key;
        _previewValidCache[agent.Id] = hasVisible;
        if (hasVisible) { outTex = cachedTex; return true; }
        return false;
    }

    // Draws authentic Core Keeper sprite preview when Online (cached Texture2D, 0.00 ms while open).
    // Snaps to exact integer pixel multiples in fullbright sRGB with a subtle shadow beneath the feet.
    internal static void DrawCharacterPreview(Rect rect, AIAgent agent, bool allowHideArmor = false)
    {
        if (agent == null) return;
        bool hideArmor = allowHideArmor && _previewHideArmor;
        Color prevCol = GUI.color;
        if (RenderLivePreview(agent, hideArmor, out Texture2D tex))
        {
            tex.filterMode = FilterMode.Point;
            int maxScaleX = Mathf.FloorToInt(rect.width / Mathf.Max(1, tex.width));
            int maxScaleY = Mathf.FloorToInt(rect.height / Mathf.Max(1, tex.height));
            int scale = Mathf.Max(1, Mathf.Min(maxScaleX, maxScaleY));
            float drawW = tex.width * scale;
            float drawH = tex.height * scale;
            // If texture is slightly larger than rect at scale=1, fit proportionally preserving aspect
            if (drawW > rect.width || drawH > rect.height)
            {
                float f = Mathf.Min(rect.width / tex.width, rect.height / tex.height);
                drawW = Mathf.Round(tex.width * f);
                drawH = Mathf.Round(tex.height * f);
            }
            float drawX = Mathf.Round(rect.x + (rect.width - drawW) * 0.5f);
            float drawY = Mathf.Round(rect.y + (rect.height - drawH) * 0.5f - 1f);

            // Subtle dark oval shadow beneath character's feet
            float shW = Mathf.Round(drawW * 0.62f);
            float shH = Mathf.Max(3f, Mathf.Round(drawH * 0.11f));
            Rect shRect = new Rect(Mathf.Round(drawX + (drawW - shW) * 0.5f), Mathf.Round(drawY + drawH - shH * 0.7f), shW, shH);
            GUI.color = new Color(0.05f, 0.03f, 0.02f, 0.55f);
            GUI.DrawTexture(shRect, Texture2D.whiteTexture);

            // Fullbright unlit sRGB sprite draw (never muddied by ambient cave tint)
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(drawX, drawY, drawW, drawH), tex, ScaleMode.StretchToFill, true);
            GUI.color = prevCol;
            return;
        }
        DrawFallbackPixelPreview(rect, agent);
    }

    private static void DrawFallbackPixelPreview(Rect rect, AIAgent agent)
    {
        if (agent == null) return;
        var cust = ReadCurrentCustomization(agent);
        GetOptionInfo(LookField.SkinColor, cust, out _, out _, out Color skin);
        GetOptionInfo(LookField.HairColor, cust, out _, out _, out Color hair);
        GetOptionInfo(LookField.EyeColor, cust, out _, out _, out Color eye);
        GetOptionInfo(LookField.ShirtColor, cust, out _, out _, out Color shirt);
        GetOptionInfo(LookField.PantsColor, cust, out _, out _, out Color pants);
        GetOptionInfo(LookField.Hair, cust, out int hairIdx, out _, out _);

        if (skin.a < 0.1f) skin = new Color(0.92f, 0.76f, 0.62f, 1f);
        if (hair.a < 0.1f) hair = new Color(0.32f, 0.22f, 0.15f, 1f);
        if (eye.a < 0.1f) eye = new Color(0.18f, 0.24f, 0.36f, 1f);
        if (shirt.a < 0.1f) shirt = new Color(0.38f, 0.50f, 0.64f, 1f);
        if (pants.a < 0.1f) pants = new Color(0.28f, 0.25f, 0.22f, 1f);

        Texture2D white = Texture2D.whiteTexture;
        Color old = GUI.color;

        float px = Mathf.Floor(Mathf.Min(rect.width / 12f, rect.height / 14f));
        if (px < 1f) px = 1f;
        float ox = rect.x + (rect.width - 12f * px) * 0.5f;
        float oy = rect.y + (rect.height - 14f * px) * 0.5f;

        void Px(float x, float y, float w, float h, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(new Rect(ox + x * px, oy + y * px, w * px, h * px), white);
        }

        Px(2, 13, 8, 1, new Color(0f, 0f, 0f, 0.35f));
        int hVar = (hairIdx - 1) % 3;
        if (hVar >= 1) Px(2, 2, 8, 5, hair * 0.85f);
        Px(3, 2, 6, 5, skin);
        Px(3, 1, 6, 2, hair);
        Px(2, 2, 1, 3, hair);
        Px(9, 2, 1, 3, hair);
        if (hVar == 2) Px(3, 3, 2, 1, hair);
        Px(4, 4, 1, 1, eye);
        Px(7, 4, 1, 1, eye);
        Px(5, 7, 2, 1, skin * 0.88f);
        Px(2, 8, 1, 2, shirt * 0.90f);
        Px(9, 8, 1, 2, shirt * 0.90f);
        Px(2, 10, 1, 1, skin);
        Px(9, 10, 1, 1, skin);
        Px(3, 7, 6, 4, shirt);
        Px(3, 10, 6, 1, shirt * 0.80f);
        Px(3, 11, 6, 2, pants);
        Px(5.5f, 12, 1, 1, new Color(0.14f, 0.10f, 0.06f, 0.9f));
        Px(3, 13, 2, 1, new Color(0.24f, 0.16f, 0.10f, 1f));
        Px(7, 13, 2, 1, new Color(0.24f, 0.16f, 0.10f, 1f));

        GUI.color = old;
    }
}
