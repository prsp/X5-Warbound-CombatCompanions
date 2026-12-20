// AIWorldSettings — Workshop-safe per-world AI participation settings stored in PlayerPrefs.
// Replaces System.IO settings.json so no forbidden file APIs are needed.
using System.Collections.Generic;
using UnityEngine;

public static class AIWorldSettings
{
    private static string KeyFor(string worldId) => "CombatCompanions_Members_" + (worldId ?? "");

    public static List<string> Members(string worldId)
    {
        var l = new List<string>();
        if (string.IsNullOrEmpty(worldId)) return l;
        string raw = PlayerPrefs.GetString(KeyFor(worldId), "");
        if (string.IsNullOrEmpty(raw)) return l;
        foreach (var part in raw.Split(','))
        {
            string m = part.Trim();
            if (!string.IsNullOrEmpty(m) && AIAgent.ById(m) != null && !l.Contains(m))
                l.Add(m);
        }
        return l;
    }

    public static void SetMember(string worldId, string id, bool on)
    {
        if (string.IsNullOrEmpty(worldId) || string.IsNullOrEmpty(id)) return;
        var l = Members(worldId);
        if (on && !l.Contains(id)) l.Add(id);
        if (!on) l.Remove(id);
        var ordered = new List<string>();
        foreach (var a in AIAgent.All) if (l.Contains(a.Id)) ordered.Add(a.Id);
        Write(worldId, ordered);
    }

    private static void Write(string worldId, List<string> members)
    {
        PlayerPrefs.SetString(KeyFor(worldId), string.Join(",", members));
        PlayerPrefs.Save();
        AIPlayerSpikeMod.Log($"AI setting: world {worldId} members [{string.Join(",", members)}] saved to PlayerPrefs");
    }

    public static bool Exists(string worldId) => !string.IsNullOrEmpty(worldId) && PlayerPrefs.HasKey(KeyFor(worldId));
    public static string PathFor(string worldId) => "PlayerPrefs://" + KeyFor(worldId);
}
