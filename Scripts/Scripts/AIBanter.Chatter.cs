// AIBanter.Chatter — X5 AI Chatter: Local Teachable Q&A + European Banter Packs for CombatCompanions.
// Workshop-safe 100%: 0 external API, 0 System.IO, 0 System.Reflection, 0 Harmony runtime calls.
// Persists taught rules via UnityEngine.PlayerPrefs (max 200 rules).
using System;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;

internal static partial class AIBanter
{
    private const string ChatterPrefKey = "CombatCompanions_X5Chatter_v1";
    private const string LegacyChatterPrefKey = "CombatCompanions_SimSimi_v1";
    private const int MaxChatterRules = 200;
    private const float ChatterCooldownSecs = 2.0f;

    [Serializable]
    internal sealed class ChatterRule
    {
        public string scope = "all"; // "all" | "claude" | "gpt" | "gemini" | "grok"
        public string trigger = "";
        public List<string> responses = new List<string>();
    }

    [Serializable]
    internal sealed class ChatterData
    {
        public List<ChatterRule> rules = new List<ChatterRule>();
    }

    private struct QueuedChatterReply
    {
        public bool Active;
        public float FireAt;
        public AIAgent Responder;
        public string Text;
    }

    private static bool _chatterLoaded;
    private static ChatterData _chatterData = new ChatterData();
    private static float _lastChatterReplyAt = -999f;
    private static QueuedChatterReply _pendingChatter;

    private static void EnsureChatterLoaded()
    {
        if (_chatterLoaded) return;
        _chatterLoaded = true;
        try
        {
            string raw = PlayerPrefs.GetString(ChatterPrefKey, "");
            if (string.IsNullOrEmpty(raw))
            {
                string legacy = PlayerPrefs.GetString(LegacyChatterPrefKey, "");
                if (!string.IsNullOrEmpty(legacy)) raw = legacy;
            }
            if (!string.IsNullOrEmpty(raw))
            {
                var parsed = ParseRulesFlexible(raw);
                if (parsed.Count > 0) _chatterData.rules = parsed;
            }
        }
        catch { _chatterData = new ChatterData(); }
    }

    private static void SaveChatterData()
    {
        try
        {
            string serialized = SerializeRulesCompact(_chatterData.rules);
            PlayerPrefs.SetString(ChatterPrefKey, serialized);
            PlayerPrefs.Save();
        }
        catch { }
    }

    // Pure C# serializer (bypasses JsonUtility which fails on nested internal classes in Roslyn ModLoader).
    private static string EscField(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n");
    }

    private static string UnescField(string s)
    {
        if (string.IsNullOrEmpty(s) || s.IndexOf('\\') < 0) return s ?? "";
        var sb = new System.Text.StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                char n = s[i + 1];
                if (n == 'n') { sb.Append('\n'); i++; continue; }
                if (n == 't') { sb.Append('\t'); i++; continue; }
                if (n == '\\') { sb.Append('\\'); i++; continue; }
                if (n == '"') { sb.Append('"'); i++; continue; }
                if (n == 'r') { i++; continue; }
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string NormalizeScope(string s)
    {
        if (string.IsNullOrEmpty(s)) return "all";
        string t = s.Trim().ToLowerInvariant();
        if (t == "all" || t == "ทุกคน") return "all";
        if (t == "claude" || t == "tank") return "claude";
        if (t == "gpt" || t == "fighter") return "gpt";
        if (t == "gemini" || t == "mage") return "gemini";
        if (t == "grok" || t == "ranger") return "grok";
        var ag = AIAgent.Find(t);
        return ag != null ? ag.Id : "all";
    }

    private static string SerializeRulesCompact(List<ChatterRule> rules)
    {
        var sb = new System.Text.StringBuilder(256);
        sb.Append("X5CHAT2");
        if (rules == null) return sb.ToString();
        for (int i = 0; i < rules.Count; i++)
        {
            var r = rules[i];
            if (r == null || string.IsNullOrEmpty(r.trigger) || r.responses == null || r.responses.Count == 0) continue;
            sb.Append('\n');
            sb.Append(NormalizeScope(r.scope)).Append('\t');
            sb.Append(EscField(r.trigger)).Append('\t');
            for (int j = 0; j < r.responses.Count; j++)
            {
                if (j > 0) sb.Append("|||");
                sb.Append(EscField(r.responses[j]));
            }
        }
        return sb.ToString();
    }

    // Parses 3 formats automatically:
    // (a) Human-readable lines:  all :: Q1 | Q2 = A1 | A2  (or  Q = A)
    // (b) Legacy JSON:           X5CHAT1:{"rules":[{"scope":"...","trigger":"...","responses":["..."]}]}
    // (c) Compact PlayerPrefs:   X5CHAT2\n<scope>\t<trigger>\t<reply1>|||<reply2>
    private static List<ChatterRule> ParseRulesFlexible(string raw)
    {
        var results = new List<ChatterRule>();
        if (string.IsNullOrEmpty(raw)) return results;
        string trimmed = raw.Trim();

        // Format (c): X5CHAT2
        if (trimmed.StartsWith("X5CHAT2", StringComparison.Ordinal))
        {
            string[] lines = trimmed.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < lines.Length; i++)
            {
                string[] cols = lines[i].Split('\t');
                if (cols.Length < 3) continue;
                string sc = NormalizeScope(cols[0]);
                string trig = UnescField(cols[1]).Trim();
                string[] resps = cols[2].Split(new[] { "|||" }, StringSplitOptions.RemoveEmptyEntries);
                var list = new List<string>(resps.Length);
                for (int j = 0; j < resps.Length; j++)
                {
                    string v = UnescField(resps[j]).Trim();
                    if (!string.IsNullOrEmpty(v)) list.Add(v);
                }
                if (!string.IsNullOrEmpty(trig) && list.Count > 0)
                    results.Add(new ChatterRule { scope = sc, trigger = trig, responses = list });
            }
            return results;
        }

        // Format (b): Legacy JSON (X5CHAT1:{...} or raw {...})
        if (trimmed.StartsWith("X5CHAT1:", StringComparison.Ordinal)) trimmed = trimmed.Substring(8).Trim();
        if (trimmed.StartsWith("{"))
        {
            string flat = trimmed.Replace("\r", "").Replace("\n", "");
            int pos = 0;
            while (pos < flat.Length)
            {
                int objStart = flat.IndexOf("{\"scope\"", pos, StringComparison.Ordinal);
                if (objStart < 0) objStart = flat.IndexOf("\"trigger\"", pos, StringComparison.Ordinal);
                if (objStart < 0) break;
                int objEnd = flat.IndexOf('}', objStart);
                if (objEnd < 0) break;
                string chunk = flat.Substring(objStart, objEnd - objStart + 1);
                pos = objEnd + 1;

                string sc = NormalizeScope(ExtractJsonString(chunk, "scope"));
                string trig = ExtractJsonString(chunk, "trigger");
                var resps = ExtractJsonStringArray(chunk, "responses");
                if (!string.IsNullOrEmpty(trig) && resps.Count > 0)
                    results.Add(new ChatterRule { scope = sc, trigger = trig, responses = resps });
            }
            return results;
        }

        // Format (a): Human-readable lines
        string[] textLines = trimmed.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < textLines.Length; i++)
        {
            string line = textLines[i].Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0 || eq >= line.Length - 1) continue;
            string left = line.Substring(0, eq).Trim();
            string right = line.Substring(eq + 1).Trim();
            string sc = "all";
            int sep = left.IndexOf("::", StringComparison.Ordinal);
            if (sep > 0)
            {
                sc = NormalizeScope(left.Substring(0, sep));
                left = left.Substring(sep + 2).Trim();
            }
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) continue;
            string[] parts = right.Split('|');
            var resps = new List<string>(parts.Length);
            for (int j = 0; j < parts.Length; j++)
            {
                string v = parts[j].Trim();
                if (!string.IsNullOrEmpty(v)) resps.Add(v);
            }
            if (resps.Count > 0)
                results.Add(new ChatterRule { scope = sc, trigger = left, responses = resps });
        }
        return results;
    }

    private static string ExtractJsonString(string obj, string key)
    {
        int k = obj.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
        if (k < 0) return "";
        int colon = obj.IndexOf(':', k + key.Length + 2);
        if (colon < 0) return "";
        int q1 = obj.IndexOf('"', colon + 1);
        if (q1 < 0) return "";
        var sb = new System.Text.StringBuilder();
        for (int i = q1 + 1; i < obj.Length; i++)
        {
            char c = obj[i];
            if (c == '\\' && i + 1 < obj.Length) { sb.Append(c).Append(obj[i + 1]); i++; continue; }
            if (c == '"') break;
            sb.Append(c);
        }
        return UnescField(sb.ToString());
    }

    private static List<string> ExtractJsonStringArray(string obj, string key)
    {
        var list = new List<string>();
        int k = obj.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
        if (k < 0) return list;
        int br1 = obj.IndexOf('[', k);
        if (br1 < 0) return list;
        int br2 = obj.IndexOf(']', br1 + 1);
        if (br2 < 0) return list;
        int i = br1 + 1;
        while (i < br2)
        {
            int q1 = obj.IndexOf('"', i);
            if (q1 < 0 || q1 >= br2) break;
            var sb = new System.Text.StringBuilder();
            int j = q1 + 1;
            for (; j < br2; j++)
            {
                char c = obj[j];
                if (c == '\\' && j + 1 < br2) { sb.Append(c).Append(obj[j + 1]); j++; continue; }
                if (c == '"') break;
                sb.Append(c);
            }
            string v = UnescField(sb.ToString()).Trim();
            if (!string.IsNullOrEmpty(v)) list.Add(v);
            i = j + 1;
        }
        return list;
    }

    internal static int GetRuleCount()
    {
        EnsureChatterLoaded();
        return _chatterData.rules.Count;
    }

    internal static List<ChatterRule> GetRules(string scopeFilter = null)
    {
        EnsureChatterLoaded();
        if (string.IsNullOrEmpty(scopeFilter) || scopeFilter == "all")
            return new List<ChatterRule>(_chatterData.rules);
        var list = new List<ChatterRule>();
        for (int i = 0; i < _chatterData.rules.Count; i++)
        {
            var r = _chatterData.rules[i];
            if (r.scope == scopeFilter || r.scope == "all") list.Add(r);
        }
        return list;
    }

    internal static bool AddTeachRule(string scope, string trigger, string rawReplies, out string notice)
    {
        EnsureChatterLoaded();
        string sc = string.IsNullOrEmpty(scope) ? "all" : scope;
        string trig = (trigger ?? "").Trim();
        string right = (rawReplies ?? "").Trim();
        if (string.IsNullOrEmpty(trig) || string.IsNullOrEmpty(right))
        {
            notice = "Enter both trigger & reply.";
            return false;
        }

        string[] rawArr = right.Split('|');
        var added = new List<string>();
        for (int i = 0; i < rawArr.Length; i++)
        {
            string r = rawArr[i].Trim();
            if (!string.IsNullOrEmpty(r)) added.Add(r);
        }
        if (added.Count == 0)
        {
            notice = "No valid reply text.";
            return false;
        }

        ChatterRule existing = null;
        for (int i = 0; i < _chatterData.rules.Count; i++)
        {
            var rule = _chatterData.rules[i];
            if (rule.scope == sc && string.Equals(rule.trigger, trig, StringComparison.OrdinalIgnoreCase))
            {
                existing = rule;
                break;
            }
        }

        if (existing != null)
        {
            for (int i = 0; i < added.Count; i++)
                if (!existing.responses.Contains(added[i])) existing.responses.Add(added[i]);
            SaveChatterData();
            notice = $"Updated [{sc}] '{trig}' ({existing.responses.Count})";
            return true;
        }

        if (_chatterData.rules.Count >= MaxChatterRules)
        {
            notice = $"X5 AI Chatter limit ({MaxChatterRules}) reached.";
            return false;
        }

        _chatterData.rules.Add(new ChatterRule { scope = sc, trigger = trig, responses = added });
        SaveChatterData();
        notice = $"Saved [{sc}] '{trig}' ({added.Count})!";
        return true;
    }

    internal static bool UpdateTeachRule(ChatterRule target, string newScope, string newTrigger, string rawReplies, out string notice)
    {
        EnsureChatterLoaded();
        if (target == null) return AddTeachRule(newScope, newTrigger, rawReplies, out notice);
        string sc = string.IsNullOrEmpty(newScope) ? "all" : newScope;
        string trig = (newTrigger ?? "").Trim();
        string right = (rawReplies ?? "").Trim();
        if (string.IsNullOrEmpty(trig) || string.IsNullOrEmpty(right))
        {
            notice = "Enter both trigger & reply.";
            return false;
        }
        string[] rawArr = right.Split('|');
        var list = new List<string>();
        for (int i = 0; i < rawArr.Length; i++)
        {
            string r = rawArr[i].Trim();
            if (!string.IsNullOrEmpty(r)) list.Add(r);
        }
        if (list.Count == 0) { notice = "No valid reply text."; return false; }

        target.scope = sc;
        target.trigger = trig;
        target.responses = list;
        SaveChatterData();
        notice = $"Updated [{sc}] '{trig}' ({list.Count})!";
        return true;
    }

    internal static bool PreviewSpeak(World server, string scope, string rawReplies, out string notice)
    {
        EnsureChatterLoaded();
        AIAgent speaker = null;
        if (!string.IsNullOrEmpty(scope) && scope != "all")
        {
            var ag = AIAgent.ById(scope);
            if (ag != null && AIPlayerSpikeMod.IsJoined(ag)) speaker = ag;
        }
        if (speaker == null)
        {
            for (int i = 0; i < AIAgent.All.Length; i++)
                if (AIPlayerSpikeMod.IsJoined(AIAgent.All[i])) { speaker = AIAgent.All[i]; break; }
        }
        if (speaker == null)
        {
            notice = "Spawn a companion first to test.";
            return false;
        }

        string sample = null;
        if (!string.IsNullOrEmpty(rawReplies))
        {
            string[] parts = rawReplies.Split('|');
            var valid = new List<string>();
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (!string.IsNullOrEmpty(p)) valid.Add(p);
            }
            if (valid.Count > 0) sample = valid[UnityEngine.Random.Range(0, valid.Count)];
        }
        if (string.IsNullOrEmpty(sample))
        {
            var rules = GetRules(scope);
            if (rules.Count > 0 && rules[rules.Count - 1].responses.Count > 0)
            {
                var rr = rules[rules.Count - 1].responses;
                sample = rr[UnityEngine.Random.Range(0, rr.Count)];
            }
        }
        if (string.IsNullOrEmpty(sample))
        {
            notice = "Enter a reply to test.";
            return false;
        }

        string text = FormatChatterVars(server, speaker, sample, AIBody.HostName());
        AIPlayerSpikeMod.SendBanterLine(speaker, text);
        notice = $"Previewed as {speaker.DisplayName}!";
        return true;
    }

    internal static bool ExportToClipboard(out string msg)
    {
        EnsureChatterLoaded();
        try
        {
            var sb = new System.Text.StringBuilder(256);
            sb.AppendLine("# X5 AI Chatter Pack");
            for (int i = 0; i < _chatterData.rules.Count; i++)
            {
                var r = _chatterData.rules[i];
                if (r == null || string.IsNullOrEmpty(r.trigger) || r.responses == null || r.responses.Count == 0) continue;
                sb.Append(NormalizeScope(r.scope)).Append(" :: ").Append(r.trigger).Append(" = ").AppendLine(string.Join(" | ", r.responses));
            }
            GUIUtility.systemCopyBuffer = sb.ToString();
            msg = $"Copied {_chatterData.rules.Count} rule(s) to clipboard!";
            return true;
        }
        catch { msg = "Clipboard copy failed."; return false; }
    }

    internal static bool ImportFromClipboard(out string msg)
    {
        EnsureChatterLoaded();
        try
        {
            string raw = GUIUtility.systemCopyBuffer ?? "";
            var parsed = ParseRulesFlexible(raw);
            if (parsed.Count == 0)
            {
                msg = "No valid rules found in clipboard.";
                return false;
            }

            int added = 0;
            for (int i = 0; i < parsed.Count && _chatterData.rules.Count < MaxChatterRules; i++)
            {
                var nr = parsed[i];
                if (nr == null || string.IsNullOrEmpty(nr.trigger) || nr.responses == null || nr.responses.Count == 0) continue;
                bool exists = false;
                for (int j = 0; j < _chatterData.rules.Count; j++)
                {
                    var er = _chatterData.rules[j];
                    if (er.scope == nr.scope && string.Equals(er.trigger, nr.trigger, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists) { _chatterData.rules.Add(nr); added++; }
            }
            SaveChatterData();
            msg = added > 0 ? $"Imported {added} new rule(s)!" : "All clipboard rules already exist.";
            return added > 0;
        }
        catch { msg = "Clipboard import failed."; return false; }
    }

    private static string FormatChatterVars(World server, AIAgent responder, string replyText, string hostSpeaker)
    {
        string hostName = !string.IsNullOrEmpty(hostSpeaker) ? hostSpeaker : AIBody.HostName();
        if (string.IsNullOrEmpty(hostName)) hostName = HostFallback(AILoc.ResolveActiveLang());
        string hpStr = "?", hungerStr = "?";
        if (server != null && server.IsCreated && responder != null)
        {
            Entity pe = AIPlayerSpikeMod.ServerPlayerOf(responder);
            var em = server.EntityManager;
            if (pe != Entity.Null && em.Exists(pe))
            {
                if (em.HasComponent<HealthCD>(pe))
                {
                    var h = em.GetComponentData<HealthCD>(pe);
                    int effMax = em.HasBuffer<SummarizedConditionEffectsBuffer>(pe)
                        ? h.GetMaxHealthWithConditions(em.GetBuffer<SummarizedConditionEffectsBuffer>(pe))
                        : h.maxHealth;
                    hpStr = $"{h.health}/{Math.Max(h.maxHealth, effMax)}";
                }
                if (em.HasComponent<HungerCD>(pe))
                    hungerStr = em.GetComponentData<HungerCD>(pe).hunger.ToString();
            }
        }
        return replyText
            .Replace("{host}", hostName)
            .Replace("{me}", responder != null ? responder.DisplayName : "")
            .Replace("{hp}", hpStr)
            .Replace("{hunger}", hungerStr);
    }

    internal static bool RemoveRule(ChatterRule rule)
    {
        EnsureChatterLoaded();
        if (rule == null) return false;
        bool ok = _chatterData.rules.Remove(rule);
        if (ok) SaveChatterData();
        return ok;
    }

    private static void TickSimSimi(float now)
    {
        if (!_pendingChatter.Active || now < _pendingChatter.FireAt) return;
        var qr = _pendingChatter;
        _pendingChatter = default;
        if (qr.Responder != null && !string.IsNullOrEmpty(qr.Text) && AIPlayerSpikeMod.IsJoined(qr.Responder))
        {
            AIPlayerSpikeMod.SendBanterLine(qr.Responder, qr.Text);
        }
    }

    private static bool TryParseScopeToken(string token, out string scope)
    {
        scope = "all";
        if (string.IsNullOrEmpty(token)) return false;
        string t = token.Trim().ToLowerInvariant();
        if (t == "all" || t == "ทุกคน") { scope = "all"; return true; }
        var ag = AIAgent.Find(token);
        if (ag != null) { scope = ag.Id; return true; }
        return false;
    }

    // Intercepts /ai teach | unteach | teachlist | teachclear on the RAW text before whitespace Split.
    internal static bool TryHandleTeachCommand(string rawText)
    {
        if (string.IsNullOrEmpty(rawText)) return false;
        string t = rawText.Trim();
        if (!t.StartsWith("/ai ", StringComparison.OrdinalIgnoreCase)) return false;
        string body = t.Substring(4).Trim();

        if (body.Equals("teachclear", StringComparison.OrdinalIgnoreCase))
        {
            EnsureChatterLoaded();
            int n = _chatterData.rules.Count;
            _chatterData.rules.Clear();
            SaveChatterData();
            AIPlayerSpikeMod.Reply($"X5 AI Chatter: cleared {n} rule(s).");
            return true;
        }

        if (body.StartsWith("teachlist", StringComparison.OrdinalIgnoreCase))
        {
            EnsureChatterLoaded();
            string arg = body.Length > 9 ? body.Substring(9).Trim() : "";
            string filter = "";
            if (!string.IsNullOrEmpty(arg) && TryParseScopeToken(arg, out string sc)) filter = sc;
            var lines = new List<string>();
            for (int i = 0; i < _chatterData.rules.Count; i++)
            {
                var r = _chatterData.rules[i];
                if (!string.IsNullOrEmpty(filter) && r.scope != filter) continue;
                lines.Add($"[{r.scope}] {r.trigger} ({r.responses.Count})");
            }
            if (lines.Count == 0) AIPlayerSpikeMod.Reply("X5 AI Chatter: no taught rules yet.");
            else AIPlayerSpikeMod.Reply($"X5 AI Chatter ({lines.Count}): " + string.Join(" · ", lines.GetRange(0, Math.Min(lines.Count, 8))));
            return true;
        }

        if (body.StartsWith("unteach ", StringComparison.OrdinalIgnoreCase))
        {
            EnsureChatterLoaded();
            string rest = body.Substring(8).Trim();
            string scope = null;
            int sp = rest.IndexOf(' ');
            if (sp > 0 && TryParseScopeToken(rest.Substring(0, sp), out string parsedScope))
            {
                scope = parsedScope;
                rest = rest.Substring(sp + 1).Trim();
            }
            string trig = rest.ToLowerInvariant();
            int removed = _chatterData.rules.RemoveAll(r =>
                (scope == null || r.scope == scope) && string.Equals(r.trigger, trig, StringComparison.OrdinalIgnoreCase));
            SaveChatterData();
            AIPlayerSpikeMod.Reply(removed > 0 ? $"X5 AI Chatter: removed {removed} rule(s) for '{rest}'." : $"No rule found for '{rest}'.");
            return true;
        }

        if (body.StartsWith("teach ", StringComparison.OrdinalIgnoreCase))
        {
            string rest = body.Substring(6).Trim();
            int eq = rest.IndexOf('=');
            if (eq <= 0 || eq >= rest.Length - 1)
            {
                AIPlayerSpikeMod.Reply("Usage: /ai teach [tank|fighter|mage|ranger|all] <question> = <reply1> | <reply2>");
                return true;
            }
            string left = rest.Substring(0, eq).Trim();
            string right = rest.Substring(eq + 1).Trim();

            string scope = "all";
            int sp = left.IndexOf(' ');
            if (sp > 0 && TryParseScopeToken(left.Substring(0, sp), out string parsedScope))
            {
                scope = parsedScope;
                left = left.Substring(sp + 1).Trim();
            }

            AddTeachRule(scope, left, right, out string notice);
            AIPlayerSpikeMod.Reply("X5 AI Chatter: " + notice);
            return true;
        }

        return false;
    }

    // Responds naturally to normal host chat lines (independent 2.0s cooldown + 0.65-1.15s typing delay).
    internal static void OnHostChat(World server, string rawChat, string hostSpeaker)
    {
        if (!IsEnabled || string.IsNullOrEmpty(rawChat)) return;
        float now = Time.realtimeSinceStartup;
        if (now - _lastChatterReplyAt < ChatterCooldownSecs) return;
        if (_pendingChatter.Active) return;

        string msg = rawChat.Trim();
        string msgLow = msg.ToLowerInvariant();

        var online = new List<AIAgent>(4);
        for (int i = 0; i < AIAgent.All.Length; i++)
            if (AIPlayerSpikeMod.IsJoined(AIAgent.All[i])) online.Add(AIAgent.All[i]);
        if (online.Count == 0) return;

        AIAgent addressed = null;
        for (int i = 0; i < online.Count; i++)
        {
            var a = online[i];
            if (msgLow.Contains(a.DisplayName.ToLowerInvariant())
                || msgLow.Contains(a.Name.ToLowerInvariant())
                || msgLow.Contains("@" + a.Id))
            {
                addressed = a;
                break;
            }
        }

        EnsureChatterLoaded();

        ChatterRule bestRule = null;
        AIAgent bestResponder = null;
        bool bestExact = false;
        int bestLen = -1;
        bool bestSpecific = false;

        for (int i = 0; i < _chatterData.rules.Count; i++)
        {
            var rule = _chatterData.rules[i];
            if (rule == null || string.IsNullOrEmpty(rule.trigger) || rule.responses == null || rule.responses.Count == 0) continue;

            // Multi-trigger synonyms separated by '|' (Exact match wins over longest Contains match)
            string[] subTrigs = rule.trigger.Split('|');
            bool matchedAny = false;
            bool exact = false;
            int bestSubLen = -1;
            for (int ti = 0; ti < subTrigs.Length; ti++)
            {
                string st = subTrigs[ti].Trim().ToLowerInvariant();
                if (string.IsNullOrEmpty(st)) continue;
                bool isExact = msgLow == st;
                if (isExact || msgLow.Contains(st))
                {
                    matchedAny = true;
                    if (isExact && !exact) { exact = true; bestSubLen = st.Length; }
                    else if (isExact == exact && st.Length > bestSubLen) bestSubLen = st.Length;
                }
            }
            if (!matchedAny) continue;

            bool specific = rule.scope != "all";
            AIAgent candidate = null;
            if (addressed != null)
            {
                if (rule.scope == "all" || rule.scope == addressed.Id) candidate = addressed;
            }
            else if (specific)
            {
                var ag = AIAgent.ById(rule.scope);
                if (ag != null && online.Contains(ag)) candidate = ag;
            }
            else
            {
                candidate = online[UnityEngine.Random.Range(0, online.Count)];
            }
            if (candidate == null) continue;

            bool better = (exact && !bestExact)
                || (exact == bestExact && bestSubLen > bestLen)
                || (exact == bestExact && bestSubLen == bestLen && specific && !bestSpecific);
            if (better)
            {
                bestRule = rule;
                bestResponder = candidate;
                bestExact = exact;
                bestLen = bestSubLen;
                bestSpecific = specific;
            }
        }

        string replyText = null;
        AIAgent responder = bestResponder;
        if (bestRule != null)
        {
            replyText = bestRule.responses[UnityEngine.Random.Range(0, bestRule.responses.Count)];
        }
        else
        {
            responder = addressed ?? online[UnityEngine.Random.Range(0, online.Count)];
            replyText = MatchBuiltInQa(msgLow, responder, AILoc.ResolveActiveLang());
        }

        if (string.IsNullOrEmpty(replyText) || responder == null) return;

        replyText = FormatChatterVars(server, responder, replyText, hostSpeaker);

        _lastChatterReplyAt = now;
        _pendingChatter = new QueuedChatterReply
        {
            Active = true,
            FireAt = now + UnityEngine.Random.Range(0.65f, 1.15f),
            Responder = responder,
            Text = replyText
        };
    }


    private static string MatchBuiltInQa(string m, AIAgent responder, AILoc.LangMode lang)
    {
        int r = Mathf.Clamp(responder != null ? responder.Index : 0, 0, 3);
        bool th = lang == AILoc.LangMode.Thai;
        bool isSteward = responder != null && AICombatCommander.IsBaseSteward(responder);

        if (HasAny(m, "สวัสดี", "หวัดดี", "ดีครับ", "ดีจ้า", "ดีคับ", "ว่าไง", "ทักทาย", "ฮัลโหล", "hello", "hi ", "hey", "yo",
            "こんにちは", "おはよう", "こんばんは", "안녕", "你好", "嗨",
            "привет", "привіт", "hallo", "bonjour", "salut", "ciao", "olá", "ola", "hola", "cześć", "czesc"))
        {
            var p = GetPack(lang);
            if (p != null)
            {
                var arr = isSteward ? (p.StewardGuard ?? PackEn.StewardGuard)[r] : p.Greet[r];
                if (arr != null && arr.Length > 0)
                    return arr[UnityEngine.Random.Range(0, arr.Length)];
            }
        }
        if (HasAny(m, "ทำอาหาร", "ทำกับข้าว", "มีไรกิน", "มีอะไรกิน", "ต้มซุป", "หิวจัง", "ขอข้าวกิน", "ทำไรกิน", "กับข้าว", "cook", "kitchen", "meal",
            "料理", "요리", "做饭", "烹饪", "烹飪", "готов", "kochen", "cuisin", "cucin", "cozinha", "cocina", "gotow"))
            return th ? new[] { "กำลังเฝ้าหม้อต้มให้ครับ {host}! เดี๋ยวเก็บลงหีบไว้รอ", "เมนูบัฟจัดเต็มเพื่อ {host} กำลังเดือดปุดๆ เลย!", "ข้าคัดวัตถุดิบตามสูตรเวทโภชนาการ ลงหม้อต้มเรียบร้อย", "เชฟสโลว์ไลฟ์พร้อมเสิร์ฟ! แวะหยิบจากหีบเสบียงนะ {host}" }[r]
                      : new[] { "Watching the cooking pot for you, {host}! Extras go straight into the food chest!", "Simmering a power-buff feast for {host}!", "Optimal ingredient pairs are cooking right now.", "Slow-life chef on duty! Fresh buff dishes will be waiting in your chest, {host}!" }[r];
        if (HasAny(m, "เฝ้าบ้าน", "เฝ้าฐาน", "ดูแลฐาน", "ปลูกผัก", "รดน้ำ", "ดูฐาน", "ทำฟาร์ม", "ตัดไม้", "ฐานเป็นไง", "steward", "farm", "garden", "畑", "농사", "种地", "種地"))
            return th ? new[] { "ฐานปลอดภัย 100% ครับ {host}! แปลงผัก เตาหลอม ดูแลครบ", "วางใจเลย {host}! รดน้ำ หลอมแร่ ผมจัดการให้เกลี้ยง!", "ระบบจัดการฐานสมดุล 100% ข้าไม่ขุดพื้นบ้านแน่นอน", "ดูแลสวนกับคลังให้ชิลล์ๆ เลย {host} ลุยให้สนุกนะ!" }[r]
                      : new[] { "Guild base is 100% secure, {host}! Crops, kilns, pots, and chests are all tended!", "Leave the homestead to me, {host}—farming and smelting at full speed!", "Base logistics running smoothly with zero floor damage.", "Tending the garden and kitchen happily—enjoy your dungeon run, {host}!" }[r];
        if (HasAny(m, "ไปไหนดี", "ลุยไหนดี", "ไปไหนต่อ", "เอาไงต่อ", "where", "どこ", "어디", "去哪", "куда", "wohin", "où", "dove", "onde", "dónde", "gdzie", "куди"))
            return th ? new[] { "ไปลุยดันเจี้ยนแรงก์ S กันไหมครับ {host}?", "ไปล่าบอสจอมมารกันเลยดีกว่า เลือดร้อนแล้ว!", "ไปสำรวจโบราณสถานต่างโลกกันไหม ข้าอยากวิจัย", "ไปหาบ่อตกปลาชิลล์ๆ แบบสโลว์ไลฟ์กันเถอะ!" }[r]
                      : new[] { "How about an S-Rank dungeon run, {host}?", "Let's go hunt a Demon-Lord-class boss!", "Uncharted ancient ruins sound promising.", "Maybe somewhere with rare SSR fishing!" }[r];
        if (HasAny(m, "ตกปลา", "ไปตกปลา", "หาปลา", "fish", "釣り", "낚시", "钓鱼", "釣魚", "рыбал", "рибал", "angeln", "pêche", "pesca", "ryby"))
            return th ? new[] { "เอาเลยครับ {host}! เดี๋ยวผมตั้งโล่คุ้มกันริมน้ำให้", "ตกปลาก็ดีนะ พักรบเติมพลังไว้ลุยต่อ!", "เดี๋ยวข้าใช้เนตรเวท ส่องหาจุดปลาชุมให้เอง", "เย้! ตกปลาสโลว์ไลฟ์คือของโปรดผมเลยครับ!" }[r]
                      : new[] { "Sure thing, {host}! I'll guard the shore with my shield!", "Fishing break sounds fun!", "Ready to scan the waters!", "Slow-life fishing is my favorite pastime!" }[r];
        if (HasAny(m, "ทำอะไรอยู่", "what are you doing", "ทำไรอยู่", "ทำไรกัน", "อยู่ไหน", "ยุ่งไหม"))
        {
            if (isSteward)
            {
                string taskNow = AIBaseSteward.GetCompanionStatusShort(responder);
                return th ? $"ประจำการเฝ้าฐาน ({taskNow}) รอท่าน {{host}} อยู่ครับ!"
                          : $"On Base Steward duty ({taskNow}) for Hero {{host}}!";
            }
            return th ? new[] { "คอยตั้งโล่ศักดิ์สิทธิ์คุ้มกัน {host} อยู่ครับ!", "วอร์มแขนรอมอนมาให้ฟาร์ม EXP อยู่เลย!", "ข้ากำลังตรวจหลอดมานา กับคัมภีร์เวทอยู่", "เปิดสกิลประเมินสอดแนมรอบๆ ให้ {host} อยู่ครับ!" }[r]
                      : new[] { "Guarding Hero {host} with my shield!", "Warming up my blade for the next EXP fight!", "Checking my mana reserves and grimoire.", "Scouting the shadows with Appraisal for {host}!" }[r];
        }
        if (HasAny(m, "หิวไหม", "หิวยัง", "อิ่มไหม", "กินไรยัง", "hungry", "กินข้าว", "お腹", "배고", "饿", "голод", "hunger", "faim", "fame", "fome", "hambre", "głod"))
            return th ? "เกจความหิวตอนนี้ {hunger} ครับ {host}!" : "Hunger gauge is at {hunger}, {host}!";
        if (HasAny(m, "เลือด", "hp", "เจ็บไหม", "เหนื่อยไหม", "ไหวไหม", "โอเคไหม", "체력", "血量"))
            return th ? "พลังชีวิต {hp} ครับ {host} ยังลุยได้อีกยาว!" : "HP is {hp}, {host}! Still going strong!";
        if (HasAny(m, "พร้อมไหม", "พร้อมยัง", "ลุยได้ยัง", "พร้อมป่ะ", "ready", "準備", "준비", "准备", "готов", "bereit", "prêt", "pronto", "listo", "gotow"))
            return th ? new[] { "สกิลยั่วยุพร้อมชนเต็มร้อยครับ {host}!", "พร้อมปล่อยท่าไม้ตายนานแล้ว ลุยเลย!", "วงเวทและมานาของข้า พร้อมเสมอ!", "สกิลประเมินพร้อม ธนูพร้อมแล้วครับ!" }[r]
                      : new[] { "Shield and Taunt ready, {host}!", "Born ready! Ultimate skill charged!", "Spell circles prepared!", "Appraisal and arrows ready!" }[r];
        if (HasAny(m, "เก่งมาก", "สุดยอด", "ขอบคุณ", "ขอบใจ", "เยี่ยมมาก", "เจ๋งมาก", "เก่งจัง", "gg", "nice", "good job", "thanks", "thank you",
            "ありがとう", "고마워", "감사", "谢谢", "謝謝", "спасибо", "дякую", "danke", "merci", "grazie", "obrigado", "gracias", "dzięki"))
            return th ? new[] { "ขอบคุณครับ {host}! ยินดีปกป้องเสมอ!", "ฮ่าๆ เรื่องจิ๊บๆ ของสายโชเน็นน่า!", "หึหึ ผลลัพธ์เป็นไปตามสมการของข้าอยู่แล้ว", "ลุยต่างโลกกับปาร์ตี้นี้สนุกสุดๆ เลยครับ!" }[r]
                      : new[] { "Thanks, {host}! Always honored to protect you!", "Haha, piece of cake!", "Glad to assist, {host}!", "Best isekai party ever!" }[r];
        if (HasAny(m, "555", "ฮ่าๆ", "ขำ", "ตลก", "ก๊าก", "lol", "haha", "lmao", "www", "ㅋㅋ", "哈哈"))
            return th ? new[] { "ฮ่าๆ ปาร์ตี้เรามีความสุขกันใหญ่เลยนะครับ!", "555 คึกคักสมเป็นแก๊งต่างโลก!", "อารมณ์ดีแบบนี้ก็ดีแล้ว ข้าอนุญาตให้ขำได้", "ขำตามเลยครับ {host} ฮ่าๆ!" }[r]
                      : new[] { "Haha, good times!", "Glad you're having fun, {host}!", "Party morale is maxed today!", "Hehe, classic!" }[r];
        if (HasAny(m, "สู้ๆ", "ลุยเลย", "ไปกันเถอะ", "ลุยกัน", "จัดไป", "เปิดเลย", "let's go", "fighting", "いくぞ", "가자", "冲", "вперед", "los geht", "allons", "andiamo", "bora", "vamos"))
            return th ? new[] { "สู้เต็มที่ครับ {host}! โล่พร้อมแล้ว!", "ลุยเลย ไม่มีถอยเพื่อ EXP ของพวกเรา!", "วงเวทพร้อมปลดปล่อย เต็มกำลังแล้ว!", "จัดเต็มไปล่าของแรร์ SSR กันเลยครับ!" }[r]
                      : new[] { "Right with you, {host}! Shield up!", "Charge! No holding back!", "Full mana power ready!", "Let's crush this quest!" }[r];
        if (HasAny(m, "กลับบ้าน", "กลับฐาน", "กลับกัน", "วาร์ปกลับ", "พักฐาน", "go home", "base"))
            return th ? new[] { "กลับฐานกิลด์ ไปเก็บของพักเหนื่อยกันครับ!", "กลับไปเติมเสบียง แล้วค่อยลงดันต่อ!", "ดีเลย ข้าจะได้จัดระเบียบคัมภีร์เวทด้วย", "แวะฐานแป๊บเดียว แล้วออกล่าต่อนะครับ!" }[r]
                      : new[] { "Heading back to Guild base sounds great!", "Good idea—time to restock rations!", "Let's sort our loot at base.", "Back home for a quick campfire breather!" }[r];
        if (HasAny(m, "รวยไหม", "ได้แร่ไหม", "ขุดแร่", "หลอมแร่", "ได้ไรบ้าง", "ได้ของดีไหม", "เกลือไหม", "ore", "smelt", "loot", "ssr"))
            return th ? new[] { "แร่แน่นคลัง พร้อมตีเกราะศักดิ์สิทธิ์แล้วครับ!", "ของดรอปเรต SSR เพียบเลยรอบนี้ สะใจ!", "ข้าวิเคราะห์แล้ว ผลตอบแทนรอบนี้คุ้มค่านัก", "ฟาร์มชิลล์ๆ ไปเรื่อย เดี๋ยวก็รวยทั้งกิลด์!" }[r]
                      : new[] { "Pockets and furnaces are packed with shiny ore!", "Tons of SSR-grade loot today!", "A very profitable expedition!", "Loot for days!" }[r];
        if (HasAny(m, "เท่ไหม", "สวยไหม", "หล่อไหม", "น่ารักไหม", "ชุดสวย", "ดูดีไหม", "cool", "nice outfit"))
            return th ? new[] { "ชุดนี้ทรงพลังสมเป็นท่านผู้กล้า {host} ครับ!", "เท่สุดในต่างโลกแล้วครับ ไม่มีใครสู้ได้!", "รสนิยมยอดเยี่ยม คู่ควรแก่สายตาปราชญ์นัก", "หล่อเท่ระดับตัวเอกอนิเมะเลยครับ {host}!" }[r]
                      : new[] { "Looking heroic, {host}!", "Coolest isekai squad underground!", "Impeccable sage-approved style!", "10/10 protagonist fashion!" }[r];
        if (HasAny(m, "ตีบอสไหม", "กลัวบอสไหม", "ล่าบอส", "เจอบอส", "บอสโหดไหม", "boss", "ボス", "보스", "босс", "бос", "jefe", "chefe"))
            return th ? new[] { "ไม่กลัวครับ โล่ผมจะยืนรับหน้าให้ {host} เอง!", "พร้อมบวกบอสจอมมารทุกตัวเลย จัดมา!", "ข้าเตรียมสมการเวท หลบท่าบอสไว้หมดแล้ว", "ตัวใหญ่แค่ไหนเดี๋ยวผมช่วยสอยล่าของ SSR!" }[r]
                      : new[] { "Bring it on—my Holy Shield is ready!", "Let's take down a raid boss!", "Arcane strategy prepared!", "Always down for an SSR boss hunt!" }[r];
        if (HasAny(m, "ง่วง", "พักก่อน", "ฝันดี", "ไปนอน", "นอนก่อน", "บาย", "sleepy", "good night", "おやすみ", "잘 자", "晚安"))
            return th ? new[] { "พักผ่อนให้เต็มที่นะครับ {host} เดี๋ยวผมเฝ้ายามให้!", "ฝันดีครับ พรุ่งนี้ค่อยมาฟาร์ม EXP ต่อ!", "ไปพักฟื้นมานาให้เต็มที่เถอะ ข้าจะเฝ้าคัมภีร์ให้", "พักสายตาสักหน่อยนะครับ {host} ฝันดี!" }[r]
                      : new[] { "Rest well, {host}! I'll stand watch!", "Good night! See you next expedition!", "Recover your mana and rest up!", "Sweet dreams, {host}!" }[r];
        if (HasAny(m, "ช่วยด้วย", "คุ้มกันหน่อย", "ช่วยที", "จะตายแล้ว", "ดึงมอนที", "แทงค์ที", "help", "protect me", "助けて", "도와", "救命", "помоги", "hilfe", "aide", "aiuto", "ajuda", "ayuda", "pomocy", "допомож"))
            return th ? new[] { "มาแล้วครับ! เปิดยั่วยุ หลบหลังโล่ผมเลย!", "กำลังพุ่งชาร์จไปช่วยแล้วครับ {host}!", "ข้ากางวงเวทป้องกันให้ทันที ถอยมา!", "ยิงธนูคุ้มกันให้แล้ว วิ่งเลยครับ {host}!" }[r]
                      : new[] { "On my way! Taunt ready—get behind my shield!", "Charging in to help right now!", "Covering you with arcane fire, {host}!", "Arrows covering you—run!" }[r];
        if (HasAny(m, "ชื่ออะไร", "ใครเก่งสุด", "นายคือใคร", "แนะนำตัว", "ชื่อไร", "who are you"))
            return th ? new[] { "ผม {me} อัศวินโล่คู่ใจท่าน {host} ครับ!", "ผม {me} นักดาบโชเน็นประจำปาร์ตี้!", "ข้าคือ {me} ปราชญ์ผู้ถือครองเนตรเวท", "ผม {me} นักธนูสโลว์ไลฟ์ประจำทีมครับ!" }[r]
                      : new[] { "I'm {me}, your trusty Shield Knight!", "I'm {me}, shonen front-line striker!", "I'm {me}, party archmage!", "I'm {me}, slow-life scout and angler!" }[r];
        if (HasAny(m, "มืดจัง", "หนาวไหม", "มองไม่เห็น", "ปักไฟ", "คบเพลิง", "dark"))
            return th ? new[] { "ปักคบเพลิงเพิ่มหน่อย จะปลอดภัยขึ้นครับ", "มืดแค่ไหน ไฟโชเน็นผมก็สว่างพอ!", "คบเพลิงคือเวทแสง ที่ประหยัดมานาที่สุดแล้ว", "สายตาสกิลประเมินผมยังมองชัดอยู่ครับ {host}!" }[r]
                      : new[] { "A few torches will keep ambushes away.", "Darkness can't dim my fighting spirit!", "Torches save mana and reveal traps.", "My Appraisal eyes see fine in the dark!" }[r];
        if (HasAny(m, "ขี่สัตว์", "ขี่ม้า", "ขี่เป็ด", "สัตว์ขี่", "mount"))
            return th ? new[] { "กองอัศวินสัตว์ขี่ พร้อมเคลื่อนพลแล้วครับ!", "ขี่สัตว์พุ่งลุย มันส์กว่าเดินเยอะ!", "ประหยัดแรงเดิน และมานาไปได้มากโขเลย", "ไวกว่าเดินตั้งเยอะ สโลว์ไลฟ์สุดๆ ครับ!" }[r]
                      : new[] { "Isekai cavalry ready to ride!", "Riding is way more fun!", "Saves a lot of stamina!", "Zooming across the caverns!" }[r];
        if (HasAny(m, "คิดถึง", "รักนะ", "ดีใจที่มีพวกนาย", "รักพวกนาย", "น่ารัก", "love you guys"))
            return th ? new[] { "พวกเราก็ดีใจที่ได้ลุยกับท่าน {host} ครับ!", "ปาร์ตี้ต่างโลกนี้ อบอุ่นที่สุดเลย!", "ข้าจะอยู่เคียงข้างท่าน {host} เสมอ อย่าลืมล่ะ", "ผจญภัยไปด้วยกันนานๆ เลยนะครับ {host}!" }[r]
                      : new[] { "Best isekai party ever, {host}!", "Always proud to fight beside you!", "Honored to journey with you, {host}!", "Right back at you, {host}!" }[r];
        return null;
    }

    private static bool HasAny(string text, params string[] keys)
    {
        for (int i = 0; i < keys.Length; i++)
            if (text.Contains(keys[i])) return true;
        return false;
    }

    // ---- European Isekai Banter Packs (8 Languages: RU, DE, FR, IT, PT-BR, ES, PL, UK) ----
    private static BanterPack GetEuroPack(AILoc.LangMode lang)
    {
        switch (lang)
        {
            case AILoc.LangMode.Russian: return PackRu;
            case AILoc.LangMode.German: return PackDe;
            case AILoc.LangMode.French: return PackFr;
            case AILoc.LangMode.Italian: return PackIt;
            case AILoc.LangMode.PortugueseBr: return PackPtBr;
            case AILoc.LangMode.Spanish: return PackEs;
            case AILoc.LangMode.Polish: return PackPl;
            case AILoc.LangMode.Ukrainian: return PackUk;
            default: return null;
        }
    }

    // ---- Russian (Русский) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackRu = new BanterPack
    {
        Greet = new[] {
            new[] {
                "Призыв завершён! Святой щит готов защищать Героя {host}!", "Рыцарь щита на посту! Какие сегодня задания ранга S в Гильдии, {host}?",
                "Защитные баффы на максимуме! Держитесь за моим щитом, отряд!"
            },
            new[] {
                "Боевой дух пылает! Пошли фармить опыт и бить армию Владыки Демонов, {host}!", "Пора испытать мою новую ульту! Укажи цель, {host}!",
                "Сегодня точно апнем уровень! Вперёд в подземелье ранга S!"
            },
            new[] {
                "Мистическое Око открыто... древние потоки маны здесь весьма интригуют, {host}.", "Магические круги выверены. Я готов изучать этот лабиринт вместе с {host}.",
                "Шкала маны полна! Надеюсь, моя мантия мудреца сегодня не испачкается..."
            },
            new[] {
                "Привет, {host}! Пора насладиться исекай-чиллом и найти сундук SSR!", "Навык Оценки активен! Чую рядом редкий лут ранга SSR, {host}!",
                "Лук натянут, удочка наготове! Зачистим пещеру и пожарим рыбу у костра!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "Периметр базы чист! Исследуй подземелья спокойно, Герой {host}!",
                "Грядки, печи и сундуки под защитой моего Святого Щита!"
            },
            new[] {
                "База под моим присмотром! Наплавлю гору слитков к твоему возвращению, {host}!",
                "Любой слайм, сунувшийся в наш огород, получит с одного удара!"
            },
            new[] {
                "Учёт сундуков и контроль котлов на базе... безупречная магическая логистика.",
                "Крепкий тыл — основа каждого похода ранга S. Положись на меня, {host}."
            },
            new[] {
                "Уход за садом и готовка на базе — идеальная тихая жизнь в ином мире!",
                "Грядки политы, суп кипит! Возвращайся к горячему ужину, {host}!"
            }
        },
        Idle = new[] {
            new[] {
                "Навык Провокации перезаряжен — приму любой удар вместо {host}!", "Этот иной мир полон опасностей, так что держитесь за моим щитом.",
                "Проверьте пайки, команда! На пустой желудок Владыку Демонов не одолеть.", "Отполировал Святой Щит до блеска — даже удар дракона выдержит!",
                "Если впереди древняя ловушка, дай мне пройти первым, {host}.", "Рядом с Героем {host} будто висит вечный бафф боевого духа!",
                "Гильдия предупреждала о засадах на глубине — смотрим по углам.", "Долг старшего танка — вернуть весь отряд в Гильдию живым и целым!"
            },
            new[] {
                "Слишком тихо! Неужели все монстры разбежались от моей ауры?!", "Придумал название ульты: «Рассечение Багровой Бездны»! Круто, {host}?!",
                "Шкала опыта прямо просит драки! Спускаемся глубже!", "Разминка мечом: раз, два — Вакуумный Удар!",
                "Ещё один бой — и новый уровень! Где вы, монстры?!", "Сила дружбы ярче всего сияет в разгаре битвы с боссом!",
                "Если зачищу следующую комнату в соло, с тебя ужин в таверне Гильдии, {host}!", "Мой клинок вибрирует... впереди точно сильный противник!"
            },
            new[] {
                "Хм... моё Мистическое Око улавливает тонкий разлом лей-линии.", "Уравнение заклинания решено — шанс выживания вырос на 42,7%.",
                "Эх... пещерная пыль снова осела на моей любимой мантии мудреца.", "Прошу не трогать светящиеся кристаллы, пока я не оценю поток маны.",
                "Плотность бездны здесь поразительна — идеально для магических опытов.", "Мана сегодня восстанавливается удивительно быстро. Резонанс руин?",
                "Факелы — самое экономное заклинание света без траты маны.", "Надо сварить запас эликсиров — остаться без маны в бою просто позор."
            },
            new[] {
                "Спокойная жизнь в ином мире — кайф: никуда не спешим, собираем лут!", "Навык Оценки пищит... здесь точно спрятан сундук SSR!",
                "Интересно, есть ли рядом подземное озеро с редкой рыбой на ужин?", "Пересчитал стрелы — хватит ещё на три подземелья!",
                "Под землёй нет ветра, целиться из лука — одно удовольствие!", "Присматриваю за тенями для Героя {host}, засада не пройдёт!",
                "Если в следующем сундуке выпадет хлам, виню гача-удачу {host}, ха-ха!", "Собираем дикие ягоды по пути — отличные бафф-блюда для костра!"
            }
        },
        Hungry = new[] {
            "Шкала голода мигает! Пора подкрепиться походным бафф-блюдом!", "Живот урчит громче слайма — перекушу на ходу!",
            "Герои иного мира тоже должны есть! Пополняю выносливость!"
        },
        HungryEmpty = new[] {
            "В сумке ни крошки еды, {host}! Поделишься пайком?", "Голод в красной зоне, а еды ноль! Есть у кого хлеб Гильдии?",
            "Скоро получу дебафф голода, {host}... пора наловить рыбы!"
        },
        Combat = new[] {
            new[] {
                "Провокация активна! Все монстры — на мой щит!", "Святой Щит поднят! Атакуй, Герой {host}!",
                "Враги впереди! Прячьтесь за моей бронёй!"
            },
            new[] {
                "Ходячий опыт на горизонте! Получай мой коронный удар!", "Моё время сиять! В атаку на полной скорости!",
                "Сила дружбы — сметём их всех!"
            },
            new[] {
                "Мистическое Око захватило цель! Испытай мою формулу разрушения!", "Магический круг готов! Освободите зону взрыва!",
                "Высвобождаю ману бездны — прикрываю вас!"
            },
            new[] {
                "Оценка нашла слабое место! Открываю огонь!", "Цель в радиусе — стрелы пошли!",
                "Чистая линия огня! Прямо в яблочко!"
            }
        },
        Swarm = new[] {
            "Дом монстров! Нас окружают — сомкнуть строй!", "Огромная волна врагов! Не разделяемся, держимся вместе!",
            "Сколько же опыта! Бейте по площади и не дайте себя зажать!"
        },
        Boss = new[] {
            new[] {
                "Босс уровня Владыки Демонов! Все за мой Святой Щит!", "Мощная аура! Держу его агро Провокацией, {host}!",
                "Настоящий бой ранга S! Готовьтесь к удару!"
            },
            new[] {
                "Наконец-то достойный босс! Дух сёнэна пылает — в атаку!", "Битва с боссом! Включаем эпичную тему и валим его!",
                "Пора доказать силу нашего отряда! Лови ульту, босс!"
            },
            new[] {
                "Чудовищный всплеск маны! Мистическое Око предупреждает об AoE — уклоняйтесь!", "Древняя угроза ранга S! Следите за телеграфами атак!",
                "Цель обнаружена! Вложу всю ману в этот бой!"
            },
            new[] {
                "Ого, какой гигант! Оценка гарантирует дроп SSR!", "Время босса! Я прикрою стрелами издалека — все поели бафф-еду?",
                "По такой туше невозможно промахнуться! Фармим редкий лут, {host}!"
            }
        },
        BossLow = new[] {
            "Босс в финальной фазе! Вливаем все ультимейты!", "Он шатается! Ещё чуть-чуть — и квест ранга S закрыт!",
            "Не дайте ему отхилиться! Забираем наш SSR-лут!"
        },
        LowHp = new[] {
            "ХП в красной зоне! Отступаю выпить зелье — прикройте!", "Ай, жёсткий крит! Чуть не улетел к кристаллу возрождения!",
            "Мало здоровья! Перегруппируемся, пока строй не рухнул!"
        },
        Revived = new[] {
            "Воскрешение прошло успешно! Вся экипировка на месте, фух!", "Это была просто драматичная первая фаза! Второй раунд за нами!",
            "Снова в строю! Сюжетная броня попаданца не подвела!"
        },
        Mine = new[] {
            "Нашёл сияющую жилу! Добудем руду на легендарную броню!", "Навык добычи в деле — чистейшая руда ранга S!",
            "Тук-тук! Ещё больше минералов в хранилище Гильдии!"
        },
        Fish = new[] {
            "Тсс... режим чилла в ином мире. Жду клёв рыбы SSR!", "Рыбалка в подземелье — лучший отдых для авантюриста.",
            "Поплавок дёрнулся! Хоть бы попалась легендарная золотая рыба!"
        },
        Forage = new[] {
            "Свежие ингредиенты иного мира! Прямо в походный котёл!", "Дикие травы и ягоды — идеально для бафф-блюд перед боссом!",
            "Бесплатный сбор! Моя Оценка ставит 10 из 10!"
        },
        Stack = new[] {
            "Лут разложен по сундукам! Сумки снова лёгкие как пёрышко!", "Всё аккуратно отсортировано в складе Гильдии!",
            "Инвентарь чист — полно места под новый SSR-дроп!"
        },
        Mount = new[] {
            "Призыв скакуна! Исекай-кавалерия готова к маршу!", "Верхом в разы быстрее, чем пешком!",
            "В седле и готов к рывку, {host}! Веди вперёд!"
        },
        Hook = new[] {
            "Перелетаю пропасть на крюке — зацените эпичный выход!", "Вжух! Крюк-кошка пошла, встречаемся на той стороне!",
            "Пересёк обрыв без единой царапины — проще простого!"
        },
        Farm = new[] {
            "Ухаживаю за огородом Гильдии! Свежий урожай для {host} на подходе!",
            "Собрал спелые плоды и засеял грядки заново — красота!",
            "Все грядки политы! Наши запасы на базе не иссякнут!"
        },
        Smelt = new[] {
            "Загрузил руду в плавильню! Скоро будут свежие слитки!",
            "Печи гудят на полную — забираю готовые слитки ранга S!"
        },
        Cook = new[] {
            "Из котла так вкусно пахнет! Варю фирменное бафф-блюдо для {host}!",
            "Горячие блюда готовы! Лишние порции сложу в продуктовый сундук!"
        },
        ReplyBoss = new[] {
            "Принял, {peer}! Щит поднят — победим вместе!", "Я прямо за тобой, {peer}! Комбо-ульта готова!",
            "Понял, {peer}! Ловим тайминг и добиваем!"
        },
        ReplyCasual = new[] {
            new[] {
                "Положись на мой щит, {peer}!", "Отличная мысль, {peer}!",
                "Я всегда прикрою твою спину, {peer}!", "Рад, что ты в нашем отряде, {peer}!"
            },
            new[] {
                "Вот это наш разговор, {peer}!", "Догоняй, кто первый до опыта, {peer}!",
                "Ха-ха, в твоём стиле, {peer}!", "Оставь и мне пару монстров, {peer}!"
            },
            new[] {
                "Принято, {peer}. Расчёты сходятся.", "Тонкое наблюдение, {peer}.",
                "Логично, {peer}. Продолжаем путь.", "Записал в гримуар, {peer}."
            },
            new[] {
                "Ха-ха, классика, {peer}!", "Оставь мне один SSR-дроп, {peer}!",
                "Читаешь мои мысли, {peer}!", "Звучит чиллово, {peer}, я в деле!"
            }
        }
    };

    // ---- German (Deutsch) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackDe = new BanterPack
    {
        Greet = new[] {
            new[] {
                "Beschwörung abgeschlossen! Mein Heiliger Schild schützt dich, Held {host}!", "Schildritter meldet sich! Gibt es heute S-Rang-Gildenquests, {host}?",
                "Verteidigungs-Buffs auf Maximum! Bleibt hinter meinem Schild, Leute!"
            },
            new[] {
                "Mein Kampfgeist brennt! Ab zum EXP-Farmen gegen den Dämonenkönig, {host}!", "Zeit für meinen neuen Spezialangriff! Zeig mir den Dungeon, {host}!",
                "Heute gibt es ein Level-Up! Auf in den S-Rang-Dungeon!"
            },
            new[] {
                "Mystisches Auge aktiv... die uralten Manaströme hier sind faszinierend, {host}.", "Magiekreise kalibriert. Bereit, dieses Gewölbe mit {host} zu analysieren.",
                "Manaleiste voll! Hoffentlich bleibt meine Weisenrobe heute sauber..."
            },
            new[] {
                "Hey {host}! Lust auf Isekai-Slow-Life und ein paar SSR-Truhen?", "Schätzungs-Skill aktiv! Ich rieche SSR-Beute ganz in der Nähe, {host}!",
                "Bogen gespannt, Angel eingepackt! Danach gibt es Lagerfeuer-Fisch!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "Gildenbasis gesichert! Erkunde den Dungeon ganz in Ruhe, Held {host}!",
                "Beete, Schmelzöfen und Truhen stehen sicher unter meinem Schildschutz!"
            },
            new[] {
                "Ich halte die Stellung in der Basis und schmelze Barren für unser nächstes Upgrade!",
                "Kein Schleim wagt sich in unseren Garten, solange ich Wache halte!"
            },
            new[] {
                "Truhenlogistik und Kochtöpfe optimal abgestimmt... wahre arkane Effizienz.",
                "Eine geordnete Basis ist das Fundament jeder S-Rang-Expedition, {host}."
            },
            new[] {
                "Gartenarbeit und Kochen in der Basis — genau mein Isekai-Slow-Life!",
                "Beete gegossen, Eintopf köchelt! Komm hungrig nach Hause, {host}!"
            }
        },
        Idle = new[] {
            new[] {
                "Spott-Skill ist wieder bereit — ich fange jeden Treffer für {host} ab!", "Diese andere Welt steckt voller Fallen, bleibt dicht hinter meinem Schild.",
                "Proviant-Check, Gruppe! Mit leerem Magen besiegt man keinen Dämonenkönig.", "Habe meinen Heiligen Schild poliert — selbst ein Drache kratzt ihn nicht an!",
                "Siehst du eine alte Falle? Lass mich zuerst vorgehen, {host}.", "An der Seite von Held {host} fühlt man sich wie mit permanentem Moral-Buff!",
                "Die Abenteurergilde warnte vor Hinterhalten — haltet die Ecken im Blick.", "Pflicht eines Schildritters: Alle heil zurück zur Gilde bringen!"
            },
            new[] {
                "Viel zu ruhig! Sind alle Monster vor meiner Kampfaura geflohen?!", "Neuer Finisher-Name: ‚Purpur-Leerenbrecher‘! Klingt episch, oder {host}?!",
                "Meine EXP-Leiste schreit nach Action! Tauchen wir tiefer ab!", "Schwert-Warm-up: Eins, zwei — Schall-Sichelhieb!",
                "Noch ein harter Kampf bis zum Level-Up! Her mit den Monstern!", "Die Kraft der Freundschaft glänzt mitten im Bosskampf am hellsten!",
                "Wenn ich den nächsten Raum solo cleare, geht das Gildenmahl auf dich, {host}!", "Meine Klinge summt... da vorne wartet bestimmt ein starker Gegner!"
            },
            new[] {
                "Heh... mein Mystisches Auge erkennt einen feinen Leylinien-Riss.", "Zaubergleichung gelöst — unsere Überlebenschance stieg um 42,7 %.",
                "Seufz... wieder Höhlenstaub auf meinem Lieblings-Weisenumhang.", "Bitte keine leuchtenden Kristalle anfassen, bevor ich das Mana prüfe.",
                "Die Dichte des Abgrund-Manas hier ist perfekt für arkane Forschung.", "Meine Manaregeneration läuft heute erstaunlich flüssig. Antike Resonanz?",
                "Fackeln sind der sparsamste Lichtzauber ganz ohne Manakosten.", "Ich sollte mehr Manaelixiere brauen — ohne Mana dazustehen wäre peinlich."
            },
            new[] {
                "Isekai-Slow-Life ist einfach das Beste — kein Stress, nur Loot und gute Laune!", "Schätzungs-Skill schlägt an... hier liegt garantiert eine SSR-Truhe!",
                "Ob es hier einen versteckten Höhlensee mit seltenen Fischen fürs Abendessen gibt?", "Pfeile zweimal gezählt — reicht locker für drei weitere Dungeons!",
                "Kein Wind unter der Erde, da sitzt jeder Bogenschuss perfekt!", "Ich behalte die Schatten für Held {host} im Auge — kein Hinterhalt!",
                "Wenn die nächste Truhe nur Schrott hat, gebe ich {host}s Gacha-Glück die Schuld!", "Sammelt alle Beeren unterwegs ein — super für Buff-Gerichte am Lagerfeuer!"
            }
        },
        Hungry = new[] {
            "Hungeranzeige blinkt! Zeit für ein schnelles Lagerfeuer-Buff-Mahl!", "Mein Magen knurrt lauter als ein Schleim — ich esse schnell was!",
            "Eine Isekai-Gruppe marschiert auf dem Magen! Energie wird aufgeladen!"
        },
        HungryEmpty = new[] {
            "Mein Proviantbeutel ist völlig leer, {host}! Hast du noch einen Bissen?", "Hunger im roten Bereich und null Essen — hat jemand Gildenbrot?",
            "Sonst bekomme ich gleich den Hunger-Debuff, {host}... lass uns angeln!"
        },
        Combat = new[] {
            new[] {
                "Spott aktiviert! Alle Augen auf meinen Schild, Monster!", "Heiliger Schild oben! Schlag zu, Held {host}!",
                "Feinde voraus! Bleibt hinter meiner Rüstung!"
            },
            new[] {
                "Laufende EXP gesichtet! Koste meinen Spezialhieb!", "Jetzt bin ich dran! Voller Angriff!",
                "Kraft der Freundschaft — fegen wir sie weg!"
            },
            new[] {
                "Mystisches Auge hat das Ziel erfasst! Spüre meine Zauberformel!", "Magiekreis vollendet! Raus aus dem Explosionsradius!",
                "Kanalisiere Abgrund-Mana — Feuerschutz kommt!"
            },
            new[] {
                "Schätzung zeigt die Schwachstelle! Eröffnungsschuss!", "Ziel in Reichweite — Pfeile fliegen!",
                "Freies Schussfeld! Volltreffer voraus!"
            }
        },
        Swarm = new[] {
            "Ein Monsterhaus! Umzingelt — Formation schließen!", "Riesige Gegnerwelle! Zusammenbleiben und Flanken sichern!",
            "So viele EXP! Zündet eure Flächenskills und brecht durch!"
        },
        Boss = new[] {
            new[] {
                "Boss auf Dämonenkönig-Niveau! Alle hinter meinen Heiligen Schild!", "Gewaltige Boss-Aura! Ich halte die Aggro mit Spott, {host}!",
                "Ein echter S-Rang-Kampf! Macht euch bereit!"
            },
            new[] {
                "Endlich ein würdiger Boss! Mein Shonen-Geist glüht — Angriff!", "Bosskampf! Epische Musik an und plattmachen!",
                "Zeit, unsere Bindung zu zeigen! Friss meinen Finisher, Boss!"
            },
            new[] {
                "Katastrophaler Mana-Ausbruch! Mystisches Auge warnt vor AoE — ausweichen!", "Uralte S-Rang-Bedrohung erkannt! Achtet auf die Angriffsmuster!",
                "Ziel bestätigt! Ich setze meine gesamte Manareserve ein!"
            },
            new[] {
                "Whoa, was für ein Riese! Schätzung garantiert SSR-Drops!", "Bosszeit! Ich schieße aus sicherer Distanz — alle Buff-Essen gegessen?",
                "So ein riesiges Ziel kann man kaum verfehlen! Auf zum seltenen Loot, {host}!"
            }
        },
        BossLow = new[] {
            "Boss in der letzten Phase! Haut alle Ultimates raus!", "Er wankt! Noch ein Stoß und die S-Rang-Quest ist geschafft!",
            "Lasst ihn nicht heilen! Holen wir uns den SSR-Loot!"
        },
        LowHp = new[] {
            "HP im roten Bereich! Ich ziehe mich für einen Trank zurück — Deckung!", "Autsch, harter Krit! Fast zurück zum Respawn-Kristall geschickt!",
            "Kritische HP! Kurz sammeln, bevor die Formation bricht!"
        },
        Revived = new[] {
            "Wiederbelebung geglückt! Alle Ausrüstung noch da — was für ein Glück!", "Das war nur meine dramatische erste Phase! Runde zwei gehört uns!",
            "Zurück auf den Beinen! Die Isekai-Plot-Armor hat gehalten!"
        },
        Mine = new[] {
            "Glänzende Erzader entdeckt! Material für legendäre Ausrüstung!", "Bergbau-Skill aktiv — dieses Anderswelt-Erz ist pure S-Rang-Qualität!",
            "Kling, klang! Noch mehr Schätze für das Gildenlager!"
        },
        Fish = new[] {
            "Pst... Slow-Life-Modus aktiv. Warte auf einen SSR-Fisch!", "Angeln im Dungeon ist die reinste Abenteurer-Entspannung.",
            "Die Schnur zuckt! Bitte lass es ein legendärer Goldfisch sein!"
        },
        Forage = new[] {
            "Frische Isekai-Zutaten! Direkt ab in den Kochtopf!", "Wilde Kräuter und Beeren — perfekt für Boss-Buff-Gerichte!",
            "Gratis-Beute bekommt 10 von 10 von meinem Schätzungs-Skill!"
        },
        Stack = new[] {
            "Beute blitzschnell verstaut! Taschen sind wieder federleicht!", "Alles ordentlich in den Gildentruhen sortiert!",
            "Sauberes Inventar — reichlich Platz für mehr SSR-Drops!"
        },
        Mount = new[] {
            "Reittier beschworen! Die Isekai-Kavallerie rückt aus!", "Aufgesattelt — viel schneller als zu Fuß!",
            "Im Sattel und startklar, {host}! Reit voran!"
        },
        Hook = new[] {
            "Mit dem Greifhaken über den Abgrund — was für ein Anime-Auftritt!", "Zisch! Greifhaken raus, wir sehen uns drüben!",
            "Ohne einen Kratzer rübergeschwungen — kinderleicht!"
        },
        Farm = new[] {
            "Pflege den Gildengarten! Frische Ernte für {host} ist schon unterwegs!",
            "Reife Pflanzen geerntet und direkt neu ausgesät — läuft wie am Schnürchen!"
        },
        Smelt = new[] {
            "Erz in den Schmelzofen gelegt! Frische S-Rang-Barren sind bald fertig!",
            "Fertige Metallbarren aus dem Ofen geholt — die Schmiede brummt!"
        },
        Cook = new[] {
            "Das duftet herrlich aus dem Kochtopf! Frisches Buff-Gericht für {host} köchelt!",
            "Heiße Mahlzeiten fertig gekocht! Den Überschuss lege ich in die Vorratstruhe!"
        },
        ReplyBoss = new[] {
            "Verstanden, {peer}! Schild hoch — gewinnen wir diesen Raid!", "Direkt hinter dir, {peer}! Kombo-Finisher ist bereit!",
            "Alles klar, {peer}! Muster beachten und erledigen!"
        },
        ReplyCasual = new[] {
            new[] {
                "Verlass dich auf meinen Schild, {peer}!", "Gute Ansage, {peer}!",
                "Ich halte dir immer den Rücken frei, {peer}!", "Froh, dich im Team zu haben, {peer}!"
            },
            new[] {
                "Genau meine Sprache, {peer}!", "Wettrennen zum nächsten EXP-Mob, {peer}!",
                "Haha, typisch {peer}!", "Lass mir noch ein Monster übrig, {peer}!"
            },
            new[] {
                "Notiert, {peer}. Berechnungen stimmen.", "Scharfe Beobachtung, {peer}.",
                "Logisch fundiert, {peer}. Weiter geht's.", "Im Grimoire vermerkt, {peer}."
            },
            new[] {
                "Haha, bleib genau so, {peer}!", "Heb mir einen SSR-Drop auf, {peer}!",
                "Du liest meine Gedanken, {peer}!", "Klingt super entspannt, {peer}, bin dabei!"
            }
        }
    };

    // ---- French (Français) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackFr = new BanterPack
    {
        Greet = new[] {
            new[] {
                "Invocation terminée ! Mon Bouclier Sacré vous protège, Héros {host} !", "Chevalier au bouclier au rapport ! Des quêtes de rang S à la Guilde, {host} ?",
                "Buffs défensifs au max ! Restez derrière mon égide, tout le monde !"
            },
            new[] {
                "Mon esprit combatif s'enflamme ! En route pour farmer l'EXP, {host} !", "L'heure de tester ma nouvelle technique ultime ! Où est le Roi Démon, {host} ?",
                "Cap sur le level-up ! On va conquérir un donjon de rang S !"
            },
            new[] {
                "Œil Mystique activé... les flux de mana anciens ici sont fascinants, {host}.", "Cercles magiques alignés. Prêt à analyser ce donjon aux côtés de {host}.",
                "Barre de mana pleine ! Pourvu que ma robe de sage reste propre..."
            },
            new[] {
                "Salut {host} ! Prêt pour une slow-life isekai et des coffres SSR ?", "Compétence Évaluation active ! Je sens du butin SSR tout près, {host} !",
                "Arc bandé, canne à pêche prête ! Après la grotte, poisson au feu de camp !"
            }
        },
        StewardGuard = new[] {
            new[] {
                "Base de la Guilde sécurisée ! Explorez sereinement, Héros {host} !",
                "Champs, fours et coffres sont sous la garde de mon Bouclier Sacré !"
            },
            new[] {
                "Je garde le fort ! Je prépare plein de lingots avant votre retour, {host} !",
                "Pas un slime ne touchera à notre potager sous ma garde !"
            },
            new[] {
                "Gestion des coffres et marmites optimisée... une logistique arcanique parfaite.",
                "Un sanctuaire bien tenu est la clé de toute expédition de rang S, {host}."
            },
            new[] {
                "Jardinage et cuisine à la base — la vraie slow-life d'isekai !",
                "Potager arrosé, ragoût sur le feu ! Revenez vite manger chaud, {host} !"
            }
        },
        Idle = new[] {
            new[] {
                "Provocation prête — j'encaisserai chaque coup à la place de {host} !", "Cet autre monde regorge de pièges, restez bien derrière mon bouclier.",
                "Vérifiez vos rations ! On n'affronte pas un Roi Démon le ventre vide.", "J'ai poli mon Bouclier Sacré ce matin — même un dragon ne le rayerait pas !",
                "Un piège ancien devant ? Laissez-moi passer en premier, {host}.", "Marcher près du Héros {host} donne un buff de moral permanent !",
                "La Guilde nous a prévenus des embuscades — surveillez les recoins.", "Devoir d'un tank vétéran : ramener toute l'équipe entière à la Guilde !"
            },
            new[] {
                "Trop calme ! Les monstres ont tous fui devant mon aura de combat ?!", "Nouveau nom d'attaque ultime : « Brise-Vide Écarlate » ! Classe, non {host} ?!",
                "Ma barre d'EXP réclame de l'action ! Descendons plus profond !", "Échauffement à l'épée : un, deux — Entaille Sonique !",
                "Encore un gros combat et je passe un niveau ! Ramenez les monstres !", "Le pouvoir de l'amitié brille toujours plus fort en plein raid de boss !",
                "Si je vide la salle suivante en solo, tu paies la taverne de la Guilde, {host} !", "Ma lame vibre... un adversaire redoutable nous attend droit devant !"
            },
            new[] {
                "Heh... mon Œil Mystique décèle une fissure tellurique dans cette salle.", "Équation arcanique résolue : notre taux de survie grimpe de 42,7 %.",
                "Soupir... la poussière de grotte colle encore à ma robe de sage préférée.", "Évitez de toucher les cristaux lumineux avant que j'évalue leur mana.",
                "La densité de mana abyssal ici est idéale pour mes recherches.", "Ma régénération de mana est étrangement fluide aujourd'hui. Résonance antique ?",
                "Les torches restent le sort de lumière le plus économe en mana.", "Je devrais brasser plus d'élixirs — tomber à court de mana serait humiliant."
            },
            new[] {
                "L'exploration slow-life en isekai, c'est le rêve : zéro stress, plein de butin !", "Mon Évaluation bipe... il y a sûrement un coffre SSR dans le coin !",
                "J'espère trouver un lac souterrain plein de poissons rares pour ce soir !", "Flèches recomptées deux fois — de quoi nettoyer trois donjons de plus !",
                "Zéro vent sous terre, viser à l'arc devient un vrai jeu d'enfant !", "Je garde un œil sur les ombres pour le Héros {host} — aucune embuscade !",
                "Si le prochain coffre donne un nul, je blâme la chance gacha de {host}, haha !", "Ramassons les baies sauvages — parfaites pour nos plats buff au feu de camp !"
            }
        },
        Hungry = new[] {
            "Jauge de faim qui clignote ! Pause repas buff au feu de camp !", "Mon estomac gronde plus fort qu'un slime — je grignote un morceau !",
            "Une équipe d'isekai marche au ventre plein ! Recharge d'énergie !"
        },
        HungryEmpty = new[] {
            "Ma sacoche à rations est complètement vide, {host} ! Tu partages ?", "Faim dans le rouge et zéro nourriture — quelqu'un a du pain de la Guilde ?",
            "Je vais prendre un débuff de famine, {host}... allons pêcher !"
        },
        Combat = new[] {
            new[] {
                "Provocation lancée ! Tous les regards sur mon bouclier, monstres !", "Bouclier Sacré levé ! Frappez-les, Héros {host} !",
                "Ennemis devant ! Restez derrière mon armure !"
            },
            new[] {
                "De l'EXP sur pattes ! Goûtez à ma lame ultime !", "À mon tour de briller ! Charge à pleine vitesse !",
                "Pouvoir de l'amitié — on les balaie tous !"
            },
            new[] {
                "Cible verrouillée par l'Œil Mystique ! Subissez mon équation arcanique !", "Cercle magique achevé ! Dégagez la zone d'explosion !",
                "Canalisation du mana abyssal — tir de soutien en approche !"
            },
            new[] {
                "Évaluation a trouvé un point faible ! Tir d'ouverture !", "Cible à portée — pluie de flèches !",
                "Ligne de tir dégagée ! En plein dans le mille !"
            }
        },
        Swarm = new[] {
            "Une salle à monstres ! Encerclés — resserrez la formation !", "Grosse vague d'ennemis ! Restez groupés et surveillez vos flancs !",
            "Jackpot d'EXP ! Lancez vos sorts de zone pour ouvrir une brèche !"
        },
        Boss = new[] {
            new[] {
                "Boss de rang Roi Démon devant ! Tous derrière mon Bouclier Sacré !", "Aura colossale ! Je fixe son aggro avec Provocation, {host} !",
                "Un vrai combat de rang S ! Préparez-vous à l'impact !"
            },
            new[] {
                "Enfin un rival digne d'un boss ! Mon âme shonen s'enflamme — charge !", "Combat de boss ! Lancez le thème épique et on l'écrase !",
                "Montrons la force de nos liens ! Prends mon attaque ultime, boss !"
            },
            new[] {
                "Pic de mana catastrophique ! L'Œil Mystique annonce une zone — esquivez !", "Entité ancienne de rang S détectée ! Guettez ses signaux !",
                "Cible confirmée ! Je libère toute ma réserve de mana !"
            },
            new[] {
                "Ouah, quel géant ! L'Évaluation garantit du butin SSR !", "Heure du boss ! Je tire à distance — tout le monde a ses buffs cuisine ?",
                "Impossible de rater une cible pareille ! À nous le loot rare, {host} !"
            }
        },
        BossLow = new[] {
            "Le boss est en phase finale ! Balancez toutes les ultimes !", "Il chancelle ! Dernier effort pour boucler cette quête rang S !",
            "Ne le laissez pas se soigner ! Finissons-le pour le butin SSR !"
        },
        LowHp = new[] {
            "PV dans le rouge ! Je recule boire une potion — couvrez-moi !", "Aïe, quel critique ! J'ai failli retourner au cristal de résurrection !",
            "PV critiques ! On se regroupe avant que la ligne ne cède !"
        },
        Revived = new[] {
            "Résurrection réussie ! Tout mon équipement est intact — quel soulagement !", "Ce n'était que ma phase dramatique ! Le deuxième round commence !",
            "De retour sur pied ! L'armure scénaristique d'isekai a tenu bon !"
        },
        Mine = new[] {
            "Filon étincelant repéré ! De quoi forger un équipement légendaire !", "Compétence minage active — ce minerai d'autre monde est de qualité S !",
            "Ting, tang ! Encore des richesses pour le coffre de la Guilde !"
        },
        Fish = new[] {
            "Chut... mode slow-life activé. J'attends un poisson SSR !", "La pêche en donjon, c'est le sommet de la détente d'aventurier.",
            "Ça mordille ! Allez, un poisson doré légendaire !"
        },
        Forage = new[] {
            "Ingrédients frais d'autre monde ! Direct dans la marmite !", "Herbes et baies sauvages — parfait pour nos plats buff avant un boss !",
            "Cueillette gratuite : 10/10 selon ma compétence Évaluation !"
        },
        Stack = new[] {
            "Butin rangé dans les coffres ! Sacs légers comme une plume !", "Tout est trié au cordeau dans le stockage de la Guilde !",
            "Inventaire propre — plein de place pour les prochains drops SSR !"
        },
        Mount = new[] {
            "Monture invoquée ! La cavalerie isekai passe à l'action !", "En selle — bien plus rapide que d'avancer à pied !",
            "Monté et prêt, {host} ! Ouvre la marche !"
        },
        Hook = new[] {
            "Grappin par-dessus le gouffre — admirez cette entrée d'anime !", "Vlan ! Grappin lancé, rendez-vous de l'autre côté !",
            "Franchi sans une égratignure — trop facile !"
        },
        Farm = new[] {
            "Je m'occupe du potager de la Guilde — récolte fraîche pour {host} !",
            "Récolte et replantation terminées, nos cultures poussent à merveille !"
        },
        Smelt = new[] {
            "Minerai chargé dans le fourneau ! Les lingots de rang S arrivent !",
            "Lingots tout chauds récupérés — la forge de la base tourne à plein régime !"
        },
        Cook = new[] {
            "Quel parfum délicieux ! Un plat buff mijote dans la marmite pour {host} !",
            "Plats chauds tout juste prêts ! Le surplus file dans le coffre à provisions !"
        },
        ReplyBoss = new[] {
            "Bien reçu, {peer} ! Bouclier levé — on remporte ce raid !", "Juste derrière toi, {peer} ! Finisher combiné prêt !",
            "Compris, {peer} ! On esquive et on l'achève !"
        },
        ReplyCasual = new[] {
            new[] {
                "Compte sur mon bouclier, {peer} !", "Bien vu, {peer} !",
                "Je couvre toujours tes arrières, {peer} !", "Ravi de t'avoir dans le groupe, {peer} !"
            },
            new[] {
                "Là tu parles mon langage, {peer} !", "Course jusqu'au prochain mob d'EXP, {peer} !",
                "Haha, du grand {peer} !", "Garde-moi un monstre, {peer} !"
            },
            new[] {
                "Bien noté, {peer}. Mes calculs confirment.", "Observation pertinente, {peer}.",
                "Logique implacable, {peer}. Avançons.", "Consigné dans mon grimoire, {peer}."
            },
            new[] {
                "Haha, ne change jamais, {peer} !", "Garde-moi un drop SSR, {peer} !",
                "Tu lis dans mes pensées, {peer} !", "Carrément chill, {peer}, j'en suis !"
            }
        }
    };

    // ---- Italian (Italiano) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackIt = new BanterPack
    {
        Greet = new[] {
            new[] {
                "Evocazione completata! Il mio Scudo Sacro ti protegge, Eroe {host}!", "Cavaliere dello Scudo pronto! Ci sono missioni di rango S alla Gilda, {host}?",
                "Buff difensivi al massimo! State dietro il mio scudo, ragazzi!"
            },
            new[] {
                "Il mio spirito combattivo brucia! Andiamo a farmare EXP, {host}!", "Ora di provare la mia nuova mossa finale! Dov'è il Re Demone, {host}?",
                "Si sale di livello! Conquistiamo un dungeon di rango S oggi!"
            },
            new[] {
                "Occhio Mistico attivo... le correnti di mana antiche qui sono affascinanti, {host}.", "Cerchi magici allineati. Pronto ad analizzare questo dungeon con {host}.",
                "Barra del mana piena! Speriamo che la mia veste da saggio resti pulita..."
            },
            new[] {
                "Ciao {host}! Pronto per una slow-life isekai a caccia di forzieri SSR?", "Abilità Valutazione attiva! Sento odore di bottino SSR qui vicino, {host}!",
                "Arco teso e canna da pesca pronta! Dopo la grotta, pesce sul falò!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "Base della Gilda al sicuro! Esplora pure senza pensieri, Eroe {host}!",
                "Orto, forni e forzieri sono protetti dal mio Scudo Sacro!"
            },
            new[] {
                "Presidio la base! Fonderò un sacco di lingotti prima del tuo ritorno, {host}!",
                "Nessuno slime oserà toccare il nostro orto finché ci sono io!"
            },
            new[] {
                "Casse ordinate e pentoloni attivi... logistica arcana impeccabile.",
                "Una base ben gestita è il segreto di ogni spedizione rango S, {host}."
            },
            new[] {
                "Curare l'orto e cucinare alla base — vera slow-life da isekai!",
                "Campi annaffiati e zuppa sul fuoco! Torna presto a mangiare caldo, {host}!"
            }
        },
        Idle = new[] {
            new[] {
                "Provocazione pronta — incasserò ogni colpo al posto di {host}!", "Questo altro mondo è pieno di insidie, restate dietro il mio scudo.",
                "Controllo razioni, gruppo! A stomaco vuoto non si batte il Re Demone.", "Ho lucidato lo Scudo Sacro stamattina — nemmeno un drago lo graffia!",
                "Sospetti una trappola antica? Faccio strada io per primo, {host}.", "Marciare accanto all'Eroe {host} dà un buff morale permanente!",
                "La Gilda ha avvertito di imboscate nei piani profondi — occhio agli angoli.", "Dovere di un tank veterano: riportare tutti sani e salvi alla Gilda!"
            },
            new[] {
                "Troppo silenzio! I mostri sono scappati dalla mia aura combattiva?!", "Nuovo nome per la mossa finale: 'Fendente del Vuoto Cremisi'! Figo, {host}?!",
                "La mia barra EXP implora uno scontro! Scendiamo più in profondità!", "Riscaldamento con la spada: uno, due — Taglio Sonico!",
                "Un altro combattimento e salgo di livello! Fatevi sotto, mostri!", "Il potere dell'amicizia brilla al massimo nel bel mezzo di un raid!",
                "Se ripulisco la prossima stanza da solo, offri tu alla taverna della Gilda, {host}!", "La lama vibra... davanti a noi c'è sicuramente un nemico fortissimo!"
            },
            new[] {
                "Heh... il mio Occhio Mistico rileva una sottile frattura di mana.", "Equazione magica completata: la nostra sopravvivenza sale del 42,7%.",
                "Sigh... la polvere della grotta si attacca di nuovo alla mia veste preferita.", "Vi prego, non toccate i cristalli luminosi prima che analizzi il mana.",
                "La densità di mana abissale qui è perfetta per i miei esperimenti arcani.", "Oggi il mana si rigenera in modo insolitamente rapido. Risonanza antica?",
                "Le torce sono l'incantesimo di luce più economico: zero consumo di mana.", "Dovrei preparare altri elisir — restare senza mana in lotta è umiliante."
            },
            new[] {
                "Esplorare in stile slow-life isekai è il top: zero fretta e tanto bottino!", "La Valutazione segnala qualcosa... qui c'è di sicuro un forziere SSR!",
                "Chissà se c'è un laghetto sotterraneo con pesci rari per la cena sul falò?", "Frecce ricontate due volte — bastano per altri tre dungeon!",
                "Sottoterra non c'è vento, mirare con l'arco è una passeggiata!", "Tengo d'occhio le ombre per l'Eroe {host} — nessuna imboscata!",
                "Se il prossimo forziere dà scarti, do la colpa alla fortuna gacha di {host}, haha!", "Raccogliamo le bacche selvatiche — ottime per i piatti buff sul falò!"
            }
        },
        Hungry = new[] {
            "Indicatore di fame lampeggiante! Pausa per un piatto buff al falò!", "Lo stomaco brontola più forte di uno slime — faccio uno spuntino!",
            "Un party isekai marcia a pancia piena! Ricarico le energie!"
        },
        HungryEmpty = new[] {
            "La mia sacca del cibo è completamente vuota, {host}! Hai qualcosa?", "Fame in rosso e zero viveri — qualcuno ha del pane della Gilda?",
            "Sto per beccarmi il debuff fame, {host}... andiamo a pescare!"
        },
        Combat = new[] {
            new[] {
                "Provocazione attiva! Tutti gli occhi sul mio scudo, mostri!", "Scudo Sacro alzato! Colpisci ora, Eroe {host}!",
                "Nemici avanti! State dietro la mia armatura!"
            },
            new[] {
                "EXP che cammina! Assaggia il mio fendente finale!", "Tocca a me brillare! Carica a tutta velocità!",
                "Potere dell'amicizia — spazziamoli via!"
            },
            new[] {
                "Bersaglio agganciato dall'Occhio Mistico! Subisci la mia equazione arcana!", "Cerchio magico completo! Via dal raggio dell'esplosione!",
                "Incanalo mana abissale — fuoco di supporto in arrivo!"
            },
            new[] {
                "Valutazione ha trovato un punto debole! Tiro d'apertura!", "Bersaglio a tiro — pioggia di frecce!",
                "Visuale libera! Centro perfetto!"
            }
        },
        Swarm = new[] {
            "Una stanza piena di mostri! Accerchiati — stringete la formazione!", "Ondata enorme! Restate uniti e coprite i fianchi!",
            "Miniera d'EXP! Usate le abilità ad area per aprirvi un varco!"
        },
        Boss = new[] {
            new[] {
                "Boss di livello Re Demone davanti! Tutti dietro il mio Scudo Sacro!", "Aura immensa! Blocco il suo aggro con Provocazione, {host}!",
                "Vera battaglia di rango S! Preparatevi all'impatto!"
            },
            new[] {
                "Finalmente un rivale degno di un boss! Spirito shonen acceso — carica!", "Scontro col boss! Parte la musica épica, buttiamolo giù!",
                "Dimostriamo il legame del nostro party! Prendi la mia mossa finale, boss!"
            },
            new[] {
                "Picco di mana catastrofico! L'Occhio Mistico avvisa di un AoE — schivate!", "Entità antica di rango S rilevata! Attenti ai segnali d'attacco!",
                "Bersaglio confermato! Scarico tutta la mia riserva di mana!"
            },
            new[] {
                "Whoa, che gigante! La Valutazione garantisce drop SSR!", "Ora del boss! Copro dalla distanza — avete mangiato i piatti buff?",
                "Un bersaglio così enorme è impossibile da mancare! A caccia di loot raro, {host}!"
            }
        },
        BossLow = new[] {
            "Il boss è nella fase finale! Scatenate tutte le mosse finali!", "Barcolla! Ultimo sforzo per chiudere questa missione rango S!",
            "Non fatelo curare! Finiamolo e prendiamo il bottino SSR!"
        },
        LowHp = new[] {
            "HP in rosso! Indietreggio per una pozione — copritemi!", "Ahi, che critico brutale! Quasi spedito al cristallo di rinascita!",
            "Salute critica! Raggruppiamoci prima che salti la formazione!"
        },
        Revived = new[] {
            "Rinascita riuscita! Tutto l'equipaggiamento è salvo, che sollievo!", "Era solo la mia fase drammatica! Ora inizia il secondo round!",
            "Di nuovo in piedi! La trama da protagonista isekai ha retto!"
        },
        Mine = new[] {
            "Vena lucente trovata! Materiali per armature leggendarie!", "Abilità mineraria attiva — questo minerale è pura qualità rango S!",
            "Tin, tan! Altri tesori per il magazzino della Gilda!"
        },
        Fish = new[] {
            "Shh... modalità slow-life attiva. Aspetto un pesce SSR!", "Pescare nei dungeon è il massimo relax per un avventuriero.",
            "L'acqua si increspa! Dai che esce il pesce dorato leggendario!"
        },
        Forage = new[] {
            "Ingredienti freschi di un altro mondo! Dritti nel pentolone!", "Erbe e bacche selvatiche — perfette per i piatti buff pre-boss!",
            "Raccolta gratis: 10/10 dalla mia abilità Valutazione!"
        },
        Stack = new[] {
            "Bottino sistemato nei forzieri! Borse leggere come una piuma!", "Tutto ordinato nei bauli della Gilda!",
            "Inventario pulito — tanto spazio per i prossimi drop SSR!"
        },
        Mount = new[] {
            "Cavalcatura evocata! La cavalleria isekai parte all'avventura!", "In sella — molto più veloce che andare a piedi!",
            "Pronto al galoppo, {host}! Guida la carica!"
        },
        Hook = new[] {
            "Rampino sul burrone — guarda che entrata da anime!", "Zac! Rampino lanciato, ci vediamo dall'altra parte!",
            "Attraversato senza un graffio — facilissimo!"
        },
        Farm = new[] {
            "Curo l'orto della Gilda — raccolto fresco in arrivo per {host}!",
            "Raccolto completato e semi ripiantati, la fattoria prospera!"
        },
        Smelt = new[] {
            "Minerale caricato nella fornace! Lingotti di rango S in arrivo!",
            "Lingotti appena fusi raccolti — la fucina della base lavora a pieno ritmo!"
        },
        Cook = new[] {
            "Che profumino dal pentolone! Sto cucinando un piatto buff speciale per {host}!",
            "Piatti caldi pronti! Metto le porzioni extra nella cassa delle provviste!"
        },
        ReplyBoss = new[] {
            "Ricevuto, {peer}! Scudo alzato — vinciamo questo raid!", "Subito dietro di te, {peer}! Combo finale pronta!",
            "Capito, {peer}! Occhio alle schivate e chiudiamola!"
        },
        ReplyCasual = new[] {
            new[] {
                "Conta sul mio scudo, {peer}!", "Ottima scelta, {peer}!",
                "Ti copro sempre le spalle, {peer}!", "Felice di averti nel gruppo, {peer}!"
            },
            new[] {
                "Così si parla, {peer}!", "Gara fino al prossimo mob d'EXP, {peer}!",
                "Haha, classico {peer}!", "Lasciami un mostro, {peer}!"
            },
            new[] {
                "Ricevuto, {peer}. I calcoli tornano.", "Osservazione acuta, {peer}.",
                "Logica impeccabile, {peer}. Proseguiamo.", "Annotato nel grimorio, {peer}."
            },
            new[] {
                "Haha, non cambiare mai, {peer}!", "Tienimi un drop SSR, {peer}!",
                "Mi hai letto nel pensiero, {peer}!", "Super rilassante, {peer}, ci sto!"
            }
        }
    };

    // ---- Portuguese (Brazil) (Português BR) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackPtBr = new BanterPack
    {
        Greet = new[] {
            new[] {
                "Invocação concluída! Meu Escudo Sagrado protege você, Herói {host}!", "Cavaleiro do Escudo na área! Alguma missão Rank S na Guilda hoje, {host}?",
                "Buffs de defesa no máximo! Fiquem atrás da minha égide, pessoal!"
            },
            new[] {
                "Meu espírito de luta tá pegando fogo! Bora farmar EXP, {host}!", "Hora de testar meu novo golpe supremo! Cadê o Rei Demônio, {host}?",
                "Hoje tem level up! Vamos zerar uma masmorra Rank S!"
            },
            new[] {
                "Olho Místico ativado... as correntes de mana antigas aqui intrigam, {host}.", "Círculos mágicos alinhados. Pronto para analisar esta masmorra com {host}.",
                "Barra de mana cheia! Tomara que meu manto de sábio não suje hoje..."
            },
            new[] {
                "E aí {host}! Bora curtir uma vida tranquila de isekai e achar baús SSR?", "Habilidade Avaliação ligada! Tô sentindo cheiro de loot SSR perto, {host}!",
                "Arco pronto e vara de pesca na mochila! Depois da caverna, peixe na fogueira!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "Base da Guilda protegida! Pode explorar tranquilo, Herói {host}!",
                "Horta, fornalhas e baús estão seguros sob meu Escudo Sagrado!"
            },
            new[] {
                "Cuidando do forte! Vou fundir várias barras até você voltar, {host}!",
                "Nenhum slime atrevido chega perto da nossa plantação!"
            },
            new[] {
                "Baús organizados e panelas fervendo... logística arcana impecável.",
                "Uma base bem cuidada é o alicerce de toda missão Rank S, {host}."
            },
            new[] {
                "Cuidar da horta e cozinhar na base é a melhor vida slow-life de isekai!",
                "Plantas regadas e sopa no fogo! Volte com fome, {host}!"
            }
        },
        Idle = new[] {
            new[] {
                "Provocar sem recarga — eu seguro cada golpe no lugar de {host}!", "Esse outro mundo é cheio de surpresas, fiquem atrás do meu escudo.",
                "Conferindo as rações, grupo! Ninguém vence um Rei Demônio de barriga vazia.", "Poli meu Escudo Sagrado hoje cedo — nem dragão arranha isso aqui!",
                "Desconfia de armadilha antiga? Deixa que eu piso na frente, {host}.", "Andar ao lado do Herói {host} dá um buff eterno de moral!",
                "A Guilda dos Aventureiros avisou sobre emboscadas — olho nos cantos.", "Dever de tanque veterano: trazer o grupo inteiro de volta para a Guilda!"
            },
            new[] {
                "Quieto demais! Os monstros fugiram da minha aura de batalha?!", "Criei o nome da minha ultimate: 'Corte do Vazio Carmesim'! Irado, {host}?!",
                "Minha barra de EXP tá implorando por briga! Bora descer mais fundo!", "Aquecendo a espada: um, dois — Corte Sônico Crescente!",
                "Mais uma luta boa e eu subo de nível! Podem vir, monstros!", "O poder da amizade brilha mais forte no meio de uma raid de chefe!",
                "Se eu limpar a próxima sala sozinho, o banquete na Guilda é por sua conta, {host}!", "Minha lâmina tá vibrando... tem um inimigo forte logo à frente!"
            },
            new[] {
                "Heh... meu Olho Místico detectou uma fenda sutil de mana nesta câmara.", "Equação mágica concluída: nossa chance de sobrevivência subiu 42,7%.",
                "Suspiro... a poeira da caverna grudou no meu manto favorito de novo.", "Por favor, não toquem nos cristais brilhantes antes de eu avaliar o mana.",
                "A densidade de mana abissal aqui é perfeita para pesquisa arcana.", "Minha regeneração de mana tá rápida hoje. Ressonância das ruínas antigas?",
                "Tochas são o feitiço de luz mais econômico: zero custo de mana.", "Preciso fazer mais elixires — ficar sem mana no meio da luta dá vergonha."
            },
            new[] {
                "Exploração slow-life de isekai é vida — sem pressa, só loot e paz!", "Avaliação apitando... com certeza tem um baú SSR por aqui!",
                "Será que tem um lago subterrâneo com peixe raro pro jantar na fogueira?", "Contei as flechas duas vezes — sobra pra limpar mais três masmorras!",
                "Sem vento no subterrâneo, acertar de arco fica moleza!", "Tô de olho nas sombras pro Herói {host} — sem emboscada no meu turno!",
                "Se o próximo baú vier lixo, vou culpar a sorte no gacha de {host}, haha!", "Peguem as frutinhas pelo caminho — rendem pratos de buff incríveis!"
            }
        },
        Hungry = new[] {
            "Medidor de fome piscando! Hora de um rango de buff na fogueira!", "Minha barriga roncou mais alto que um slime — vou comer algo!",
            "Grupo de isekai também precisa comer! Recarregando a energia!"
        },
        HungryEmpty = new[] {
            "Minha bolsa de comida zerou, {host}! Tem um lanche sobrando?", "Fome no vermelho e nada de comida — alguém tem pão da Guilda?",
            "Vou pegar debuff de fome assim, {host}... bora pescar algo!"
        },
        Combat = new[] {
            new[] {
                "Provocar ativado! Todos os olhos no meu escudo, monstros!", "Escudo Sagrado erguido! Manda ver, Herói {host}!",
                "Inimigos à frente! Fiquem atrás da minha armadura!"
            },
            new[] {
                "EXP ambulante à vista! Provem meu golpe supremo!", "Minha vez de brilhar! Avanço total!",
                "Poder da amizade — vamos varrer todos eles!"
            },
            new[] {
                "Alvo travado pelo Olho Místico! Sintam minha equação arcana!", "Círculo mágico pronto! Saiam da área da explosão!",
                "Canalizando mana abissal — fogo de apoio chegando!"
            },
            new[] {
                "Avaliação achou ponto fraco! Disparo de abertura!", "Alvo no alcance — chuva de flechas!",
                "Linha de tiro limpa! Bem no alvo!"
            }
        },
        Swarm = new[] {
            "É uma sala cheia de monstros! Cercados — fechem a formação!", "Onda gigante vindo! Fiquem juntos e protejam os flancos!",
            "Chuva de EXP! Soltem as habilidades em área pra abrir caminho!"
        },
        Boss = new[] {
            new[] {
                "Chefe nível Rei Demônio à frente! Todos atrás do meu Escudo Sagrado!", "Aura absurda! Eu travo o aggro dele no Provocar, {host}!",
                "Batalha Rank S de verdade! Preparem-se para o impacto!"
            },
            new[] {
                "Finalmente um chefe à altura! Meu espírito shonen acendeu — atacar!", "Luta de chefe! Solta a música épica e bora derrubar!",
                "Hora de provar o laço do nosso grupo! Toma minha ultimate, chefe!"
            },
            new[] {
                "Pico catastrófico de mana! Olho Místico avisa de golpe em área — desviem!", "Entidade antiga Rank S detectada! Olho nos sinais de ataque!",
                "Alvo confirmado! Vou descarregar toda a minha reserva de mana!"
            },
            new[] {
                "Uau, que gigante! Avaliação garante drop SSR desse aí!", "Hora do chefe! Eu cubro de longe — todo mundo comeu prato de buff?",
                "Um alvo gigante desses não dá pra errar! Bora farmar loot raro, {host}!"
            }
        },
        BossLow = new[] {
            "Chefe na fase final! Soltem todas as ultimates agora!", "Ele tá cambaleando! Último empurrão pra fechar a missão Rank S!",
            "Não deixem ele curar! Finalizem e peguem nosso loot SSR!"
        },
        LowHp = new[] {
            "Vida no vermelho! Recuando pra tomar poção — me cubram!", "Ai, crítico pesado! Quase voltei pro cristal de renascimento!",
            "HP crítico! Reagrupando antes que a formação quebre!"
        },
        Revived = new[] {
            "Ressurreição completa! Todo meu equipamento intacto — que alívio!", "Aquilo foi só minha fase dramática! O segundo round começou!",
            "De pé de novo! A armadura de protagonista isekai segurou!"
        },
        Mine = new[] {
            "Veio brilhante achado! Material pra forjar equipamento lendário!", "Mineração ativa — esse minério de outro mundo é pura qualidade Rank S!",
            "Tlim, tlom! Mais riquezas pro cofre da Guilda!"
        },
        Fish = new[] {
            "Shh... modo slow-life ativado. Esperando um peixe SSR morder!", "Pescar na masmorra é o auge da paz de aventureiro.",
            "A água mexeu! Tomara que venha um peixe dourado lendário!"
        },
        Forage = new[] {
            "Ingredientes frescos de outro mundo! Direto pro caldeirão!", "Ervas e frutinhas silvestres — ótimas pros pratos de buff pré-chefe!",
            "Coleta grátis ganha 10/10 na minha habilidade Avaliação!"
        },
        Stack = new[] {
            "Loot guardado nos baús! Mochila leve igual pena!", "Tudo organizado direitinho no estoque da Guilda!",
            "Inventário limpo — espaço de sobra pros próximos drops SSR!"
        },
        Mount = new[] {
            "Montaria invocada! Cavalaria isekai pronta pra avançar!", "Na sela — muito mais rápido do que ir a pé!",
            "Montado e pronto, {host}! Lidera a carga!"
        },
        Hook = new[] {
            "Gancho por cima do abismo — olha essa entrada de anime!", "Vupt! Gancho lançado, encontro vocês do outro lado!",
            "Atravessei sem um arranhão — fácil demais!"
        },
        Farm = new[] {
            "Cuidando da horta da Guilda — colheita fresquinha vindo aí para {host}!",
            "Colheita feita e sementes replantadas! Nossa fazenda tá bombando!"
        },
        Smelt = new[] {
            "Minério colocado na fornalha! Barras Rank S saindo logo mais!",
            "Barras prontas recolhidas da fornalha — a forja da base não para!"
        },
        Cook = new[] {
            "Cheirinho bom saindo da panela! Preparando prato de buff caprichado para {host}!",
            "Pratos quentinhos prontos! O excedente já vai direto pro baú de comida!"
        },
        ReplyBoss = new[] {
            "Entendido, {peer}! Escudo erguido — vamos vencer essa raid!", "Logo atrás de você, {peer}! Combo supremo pronto!",
            "Beleza, {peer}! Olho nas esquivas e vamos derrubar!"
        },
        ReplyCasual = new[] {
            new[] {
                "Conte com meu escudo, {peer}!", "Boa chamada, {peer}!",
                "Eu sempre cubro suas costas, {peer}!", "Feliz de ter você no grupo, {peer}!"
            },
            new[] {
                "Agora sim você falou minha língua, {peer}!", "Corrida até o próximo mob de EXP, {peer}!",
                "Haha, clássico {peer}!", "Deixa um monstro pra mim, {peer}!"
            },
            new[] {
                "Anotado, {peer}. Os cálculos batem.", "Observação afiada, {peer}.",
                "Lógica sólida, {peer}. Sigamos.", "Registrado no grimório, {peer}."
            },
            new[] {
                "Haha, nunca mude, {peer}!", "Guarda um drop SSR pra mim, {peer}!",
                "Leu minha mente, {peer}!", "Bem de boa, {peer}, tô dentro!"
            }
        }
    };

    // ---- Spanish (Español) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackEs = new BanterPack
    {
        Greet = new[] {
            new[] {
                "¡Invocación completa! ¡Mi Escudo Sagrado te protege, Héroe {host}!", "¡Caballero del Escudo listo! ¿Hay misiones rango S en el Gremio hoy, {host}?",
                "¡Buffs defensivos al máximo! ¡Quedaos detrás de mi escudo, equipo!"
            },
            new[] {
                "¡Mi espíritu de lucha arde! ¡Vamos a farmear EXP, {host}!", "¡Hora de probar mi nueva técnica definitiva! ¿Dónde está el Rey Demonio, {host}?",
                "¡A subir de nivel! ¡Conquistemos una mazmorra rango S!"
            },
            new[] {
                "Ojo Místico activado... las corrientes antiguas de maná aquí intrigan, {host}.", "Círculos mágicos alineados. Listo para analizar esta mazmorra con {host}.",
                "¡Barra de maná llena! Ojalá mi túnica de sabio no se manche hoy..."
            },
            new[] {
                "¡Hola {host}! ¿Listo para una slow-life isekai y buscar cofres SSR?", "¡Habilidad Evaluación activa! ¡Huelo botín SSR muy cerca, {host}!",
                "¡Arco listo y caña empacada! ¡Luego asamos pescado en la fogata!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "¡Base del Gremio asegurada! ¡Explora con tranquilidad, Héroe {host}!",
                "¡Cultivos, hornos y cofres están a salvo tras mi Escudo Sagrado!"
            },
            new[] {
                "¡Cuidando el fuerte! ¡Fundiré montones de lingotes para cuando vuelvas, {host}!",
                "¡Ningún slime osará pisar nuestro huerto en mi guardia!"
            },
            new[] {
                "Cofres ordenados y ollas activas... logística arcana impecable.",
                "Una base sólida es el pilar de toda expedición de rango S, {host}."
            },
            new[] {
                "¡Cuidar el huerto y cocinar en casa es la mejor slow-life isekai!",
                "¡Huerta regada y guiso al fuego! ¡Vuelve con hambre, {host}!"
            }
        },
        Idle = new[] {
            new[] {
                "Provocación lista — ¡recibiré cada golpe en lugar de {host}!", "Este otro mundo es traicionero, manteneos detrás de mi escudo.",
                "¡Revisión de raciones, equipo! Nadie vence al Rey Demonio con hambre.", "Pulí mi Escudo Sagrado esta mañana — ¡ni un dragón lo rayaría!",
                "¿Ves una trampa antigua? Déjame pasar primero para tanquearla, {host}.", "¡Marchar junto al Héroe {host} da un buff de moral permanente!",
                "El Gremio advirtió de emboscadas en el fondo — vigilad las esquinas.", "Deber de tanque veterano: ¡traer a todo el grupo entero al Gremio!"
            },
            new[] {
                "¡Demasiado silencio! ¿Huyeron todos los monstruos de mi aura?!", "Nuevo nombre de ataque final: 'Corte del Vacío Carmesí'. ¿Mola, {host}?!",
                "¡Mi barra de EXP pide pelea! ¡Bajemos más profundo!", "Calentando la espada: uno, dos — ¡Tajo Sónico!",
                "¡Un combate más y subo de nivel! ¡Que vengan los monstruos!", "¡El poder de la amistad brilla más fuerte en plena batalla contra un jefe!",
                "Si limpio la siguiente sala solo, invitas tú en la taberna del Gremio, {host}!", "Mi espada vibra... ¡seguro que hay un rival fuerte adelante!"
            },
            new[] {
                "Je... mi Ojo Místico detecta una grieta sutil de maná en esta cámara.", "Ecuación mágica resuelta: nuestra probabilidad de sobrevivir subió un 42,7 %.",
                "Ay... el polvo de la cueva volvió a pegarse a mi túnica favorita.", "Por favor, no toquéis cristales brillantes antes de que revise el maná.",
                "La densidad de maná abisal aquí es ideal para investigación arcana.", "Mi regeneración de maná fluye genial hoy. ¿Resonancia de ruinas antiguas?",
                "Las antorchas son el hechizo de luz más barato: cero gasto de maná.", "Debería preparar más elixires — quedarse sin maná en combate es vergonzoso."
            },
            new[] {
                "Explorar en modo slow-life isekai es lo mejor: ¡sin prisas y con botín!", "Evaluación pitando... ¡aquí hay un cofre SSR seguro!",
                "¿Habrá un lago subterráneo con peces raros para la cena en la fogata?", "Conté las flechas dos veces — ¡sobran para tres mazmorras más!",
                "Sin viento bajo tierra, ¡apuntar con el arco es pan comido!", "Vigilo las sombras por el Héroe {host} — ¡ninguna emboscada pasará!",
                "Si el próximo cofre trae basura, culpo a la suerte gacha de {host}, ¡jaja!", "Recoged las bayas del camino — ¡hacen platos de buff increíbles!"
            }
        },
        Hungry = new[] {
            "¡Barra de hambre parpadeando! ¡Hora de un plato de buff en la fogata!", "Mi estómago ruge más que un slime — ¡voy a comer algo!",
            "¡Un grupo isekai marcha con el estómago lleno! ¡Recargando energía!"
        },
        HungryEmpty = new[] {
            "¡Mi bolsa de comida está vacía, {host}! ¿Tienes algo de sobra?", "Hambre en rojo y cero víveres — ¿alguien trae pan del Gremio?",
            "Me va a caer debuff de hambre, {host}... ¡vamos a pescar algo!"
        },
        Combat = new[] {
            new[] {
                "¡Provocación activada! ¡Todos los ojos en mi escudo, monstruos!", "¡Escudo Sagrado en alto! ¡Ataca, Héroe {host}!",
                "¡Enemigos al frente! ¡Quedaos detrás de mi armadura!"
            },
            new[] {
                "¡EXP con patas! ¡Probad mi corte definitivo!", "¡Mi turno de brillar! ¡Carga a toda velocidad!",
                "¡Poder de la amistad — arrasemos con ellos!"
            },
            new[] {
                "¡Objetivo fijado por el Ojo Místico! ¡Probad mi ecuación arcana!", "¡Círculo mágico listo! ¡Salid del radio de explosión!",
                "¡Canalizando maná abisal — fuego de apoyo en camino!"
            },
            new[] {
                "¡Evaluación encontró el punto débil! ¡Disparo inicial!", "¡Objetivo a tiro — lluvia de flechas!",
                "¡Línea de tiro limpia! ¡Directo al blanco!"
            }
        },
        Swarm = new[] {
            "¡Es una sala de monstruos! ¡Rodeados — cerrad la formación!", "¡Oleada enorme! ¡Manteneos juntos y cubrid los flancos!",
            "¡Lluvia de EXP! ¡Usad habilidades de área para abrir paso!"
        },
        Boss = new[] {
            new[] {
                "¡Jefe nivel Rey Demonio adelante! ¡Todos tras mi Escudo Sagrado!", "¡Aura brutal! ¡Fijo su aggro con Provocación, {host}!",
                "¡Auténtica batalla rango S! ¡Preparaos para el impacto!"
            },
            new[] {
                "¡Por fin un jefe a la altura! ¡Mi espíritu shonen arde — a la carga!", "¡Batalla de jefe! ¡Pon la música épica y tumbémoslo!",
                "¡Hora de probar nuestro vínculo! ¡Toma mi ataque definitivo, jefe!"
            },
            new[] {
                "¡Pico catastrófico de maná! ¡El Ojo Místico avisa de golpe en área — esquivad!", "¡Entidad antigua rango S detectada! ¡Ojo a sus señales!",
                "¡Objetivo confirmado! ¡Descargaré toda mi reserva de maná!"
            },
            new[] {
                "¡Guau, qué gigante! ¡Evaluación garantiza botín SSR!", "¡Hora del jefe! Cubro desde lejos — ¿todos comieron plato de buff?",
                "¡Imposible fallar un blanco tan grande! ¡A por el loot raro, {host}!"
            }
        },
        BossLow = new[] {
            "¡El jefe está en su fase final! ¡Soltad todas las definitivas!", "¡Se tambalea! ¡Un último empujón para cerrar la misión rango S!",
            "¡No lo dejéis curarse! ¡Acabemos con él por ese botín SSR!"
        },
        LowHp = new[] {
            "¡Vida en rojo! ¡Retrocedo a beber una poción — cubridme!", "¡Ay, qué crítico! ¡Casi me mandan al cristal de resurrección!",
            "¡HP crítico! ¡Reagrupémonos antes de que se rompa la línea!"
        },
        Revived = new[] {
            "¡Resurrección lista! ¡Todo mi equipo intacto, qué alivio!", "¡Eso solo fue mi fase dramática! ¡Empieza el segundo asalto!",
            "¡De nuevo en pie! ¡La armadura de protagonista isekai aguantó!"
        },
        Mine = new[] {
            "¡Veta brillante encontrada! ¡Material para equipo legendario!", "¡Minería activa — este mineral de otro mundo es pura calidad rango S!",
            "¡Clinc, clanc! ¡Más tesoros para la bóveda del Gremio!"
        },
        Fish = new[] {
            "Shh... modo slow-life activado. ¡Esperando a que pique un pez SSR!", "Pescar en mazmorras es el máximo relax de un aventurero.",
            "¡El agua se mueve! ¡Que sea un pez dorado legendario!"
        },
        Forage = new[] {
            "¡Ingredientes frescos de otro mundo! ¡Directos a la olla!", "Hierbas y bayas silvestres — ¡perfectas para platos de buff pre-jefe!",
            "¡Recolección gratis saca un 10/10 en mi habilidad Evaluación!"
        },
        Stack = new[] {
            "¡Botín guardado en los cofres! ¡Mochilas ligeras como una pluma!", "¡Todo ordenado en el almacén del Gremio!",
            "¡Inventario limpio — espacio de sobra para más drops SSR!"
        },
        Mount = new[] {
            "¡Montura invocada! ¡La caballería isekai sale a cabalgar!", "¡A caballo es muchísimo más rápido que a pie!",
            "¡Montado y listo, {host}! ¡Guía la carga!"
        },
        Hook = new[] {
            "¡Gancho sobre el abismo — mira esta entrada de anime!", "¡Zas! ¡Gancho lanzado, nos vemos al otro lado!",
            "¡Crucé sin un rasguño — pan comido!"
        },
        Farm = new[] {
            "¡Cuidando el huerto del Gremio — cosecha fresca en camino para {host}!",
            "¡Cultivos cosechados y semillas replantadas al instante!"
        },
        Smelt = new[] {
            "¡Mineral cargado en el horno! ¡Pronto saldrán lingotes de rango S!",
            "¡Lingotes recién fundidos recogidos — la forja de la base no descansa!"
        },
        Cook = new[] {
            "¡Qué rico huele la olla! ¡Preparando un plato de buff especial para {host}!",
            "¡Platos calientes listos! ¡Las raciones extra van directo al cofre de comida!"
        },
        ReplyBoss = new[] {
            "¡Recibido, {peer}! ¡Escudo arriba — ganemos esta raid!", "¡Justo detrás de ti, {peer}! ¡Combo definitivo listo!",
            "¡Entendido, {peer}! ¡Esquivemos bien y rematemos!"
        },
        ReplyCasual = new[] {
            new[] {
                "¡Cuenta con mi escudo, {peer}!", "¡Buena idea, {peer}!",
                "¡Siempre te cubro las espaldas, {peer}!", "¡Feliz de tenerte en el grupo, {peer}!"
            },
            new[] {
                "¡Así se habla, {peer}!", "¡Carrera al próximo mob de EXP, {peer}!",
                "¡Jaja, clásico {peer}!", "¡Déjame algún monstruo, {peer}!"
            },
            new[] {
                "Anotado, {peer}. Los cálculos cuadran.", "Aguda observación, {peer}.",
                "Lógica sólida, {peer}. Sigamos.", "Apuntado en mi grimorio, {peer}."
            },
            new[] {
                "¡Jaja, nunca cambies, {peer}!", "¡Guárdame un drop SSR, {peer}!",
                "¡Me leíste la mente, {peer}!", "¡Suena súper chill, {peer}, me apunto!"
            }
        }
    };

    // ---- Polish (Polski) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackPl = new BanterPack
    {
        Greet = new[] {
            new[] {
                "Przyzwanie zakończone! Moja Święta Tarcza chroni cię, Bohaterze {host}!", "Rycerz Tarczy melduje się! Jakie dziś zlecenia rangi S w Gildii, {host}?",
                "Buffy obronne na maksa! Trzymajcie się za moją tarczą, drużyno!"
            },
            new[] {
                "Mój duch walki płonie! Ruszajmy farmić EXP, {host}!", "Czas przetestować mój nowy atak ostateczny! Gdzie ten Władca Demonów, {host}?",
                "Dziś wbijamy poziom! Podbijmy loch rangi S!"
            },
            new[] {
                "Mistyczne Oko otwarte... starożytne prądy many są tu fascynujące, {host}.", "Kręgi magiczne zestrojone. Gotów badać ten loch u boku {host}.",
                "Pasek many pełny! Oby moja szata mędrca dziś się nie pobrudziła..."
            },
            new[] {
                "Hej {host}! Pora na isekaiowy chill i polowanie na skrzynie SSR!", "Umiejętność Wyceny aktywna! Czuję łup SSR tuż obok, {host}!",
                "Łuk napięty, wędka spakowana! Po jaskini pieczemy ryby przy ognisku!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "Baza Gildii bezpieczna! Zwiedzaj lochy spokojnie, Bohaterze {host}!",
                "Uprawy, piece i skrzynie są pod ochroną mojej Świętej Tarczy!"
            },
            new[] {
                "Pilnuję bazy! Wytopię górę sztabek przed twoim powrotem, {host}!",
                "Żaden slime nie tknie naszego ogrodu na mojej warcie!"
            },
            new[] {
                "Porządek w skrzyniach i garnkach... wzorowa magiczna logistyka.",
                "Zadbana baza to fundament każdej wyprawy rangi S, {host}."
            },
            new[] {
                "Ogród i gotowanie w bazie — prawdziwy chill w innym świecie!",
                "Grządki podlane, zupa bulgocze! Wracaj na ciepły posiłek, {host}!"
            }
        },
        Idle = new[] {
            new[] {
                "Prowokacja gotowa — przyjmę każdy cios za {host}!", "Ten inny świat pełen jest pułapek, trzymajcie się za moją tarczą.",
                "Sprawdźcie racje żywnościowe! Na głodno Władcy Demonów nie pokonamy.", "Wypolerowałem Świętą Tarczę — nawet smok jej nie zarysuje!",
                "Podejrzewasz starożytną pułapkę? Pozwól, że wejdę pierwszy, {host}.", "Marsz obok Bohatera {host} daje stały buff do morale!",
                "Gildia ostrzegała przed zasadzkami na głębinach — pilnujcie kątów.", "Obowiązek starszego tanka: sprowadzić całą drużynę cało do Gildii!"
            },
            new[] {
                "Za cicho! Czyżby potwory uciekły przed moją aurą bojową?!", "Nowa nazwa finishera: „Szkarłatne Cięcie Pustki”! Kozackie, co {host}?!",
                "Mój pasek EXP błaga o walkę! Schodzimy głębiej!", "Rozgrzewka mieczem: raz, dwa — Dźwiękowe Cięcie!",
                "Jeszcze jedna dobra walka i awans! Chodźcie tu, potwory!", "Siła przyjaźni świeci najjaśniej w samym środku walki z bossem!",
                "Jak sam wyczyszczę następny pokój, stawiasz kolację w Gildii, {host}!", "Ostrze drży... przed nami na pewno czai się potężny wróg!"
            },
            new[] {
                "Heh... moje Mistyczne Oko wykrywa subtelne pęknięcie linii mocy.", "Równanie zaklęcia gotowe — nasza szansa przetrwania wzrosła o 42,7%.",
                "Ech... pył jaskiniowy znów osiadł na mojej ulubionej szacie mędrca.", "Nie dotykajcie świecących kryształów, zanim nie zbadam przepływu many.",
                "Gęstość otchłannej many tutaj jest idealna do badań arkany.", "Mana regeneruje się dziś niezwykle sprawnie. Rezonans dawnych ruin?",
                "Pochodnie to najoszczędniejsze zaklęcie światła — zero zużycia many.", "Powinienem uwarzyć więcej eliksirów — brak many w walce to wstyd."
            },
            new[] {
                "Spokojna eksploracja isekai jest najlepsza — bez pośpiechu, sam łup!", "Wycena piszczy... gdzieś tu na pewno kryje się skrzynia SSR!",
                "Ciekawe, czy znajdziemy podziemne jeziorko z rzadkimi rybami na kolację?", "Policzyłem strzały dwa razy — wystarczy na trzy kolejne lochy!",
                "Pod ziemią nie ma wiatru, więc celowanie z łuku to czysta przyjemność!", "Pilnuję cieni dla Bohatera {host} — żadna zasadzka nie przejdzie!",
                "Jak z kolejnej skrzyni wyleci złom, winię szczęście gacha {host}, haha!", "Zbierajmy dzikie jagody po drodze — świetne do dań z buffami!"
            }
        },
        Hungry = new[] {
            "Pasek głodu miga! Czas na szybki posiłek z buffem!", "Burczy mi w brzuchu głośniej niż slime — szybka przekąska!",
            "Drużyna z innego świata też musi jeść! Ładuję energię!"
        },
        HungryEmpty = new[] {
            "Sakwa z prowiantem całkiem pusta, {host}! Masz coś na ząb?", "Głód na czerwono i zero jedzenia — ma ktoś chleb z Gildii?",
            "Zaraz dostanę debuff głodu, {host}... chodźmy na ryby!"
        },
        Combat = new[] {
            new[] {
                "Prowokacja odpalona! Wszystkie oczy na moją tarczę, potwory!", "Święta Tarcza w górze! Atakuj, Bohaterze {host}!",
                "Wrogowie przed nami! Kryjcie się za moją zbroją!"
            },
            new[] {
                "Chodzący EXP na horyzoncie! Posmakuj mojego cięcia ostatecznego!", "Moja kolej błyszczeć! Szarża na pełnej!",
                "Siła przyjaźni — zmiatamy ich!"
            },
            new[] {
                "Cel namierzony Mistycznym Okiem! Poznaj moje równanie arkany!", "Krąg magiczny gotowy! Zejdźcie ze strefy wybuchu!",
                "Uwalniam otchłanną manę — ogień wsparcia leci!"
            },
            new[] {
                "Wycena znalazła słaby punkt! Strzał otwierający!", "Cel w zasięgu — deszcz strzał!",
                "Czysta linia strzału! Prosto w dziesiątkę!"
            }
        },
        Swarm = new[] {
            "Pokój pełen potworów! Otaczają nas — zacieśnić szyk!", "Wielka fala wrogów! Trzymajmy się razem i pilnujmy flanek!",
            "Kopalnia EXP! Odpalajcie skille obszarowe i przebijamy się!"
        },
        Boss = new[] {
            new[] {
                "Boss klasy Władcy Demonów! Wszyscy za moją Świętą Tarczę!", "Potężna aura! Zatrzymam jego aggro Prowokacją, {host}!",
                "Prawdziwa walka rangi S! Gotujcie się na uderzenie!"
            },
            new[] {
                "Wreszcie godny rywal! Duch shonena płonie — szarża!", "Walka z bossem! Epicka muzyka w głowie i kładziemy go!",
                "Pokażmy naszą więź! Łap mój atak ostateczny, bossie!"
            },
            new[] {
                "Katastrofalny skok many! Mistyczne Oko ostrzega przed AoE — unikać!", "Starożytne zagrożenie rangi S! Patrzcie na zapowiedzi ciosów!",
                "Cel potwierdzony! Wypuszczę całą rezerwę many!"
            },
            new[] {
                "Whoa, ale kolos! Wycena gwarantuje drop SSR!", "Czas na bossa! Osłaniam z dystansu — wszyscy zjedli buffy?",
                "W taki cel nie da się nie trafić! Po rzadki łup, {host}!"
            }
        },
        BossLow = new[] {
            "Boss w ostatniej fazie! Wrzucajcie wszystkie ultimaty!", "Chwieje się! Ostatni zryw i zlecenie rangi S zaliczone!",
            "Nie dajcie mu się uleczyć! Dobijmy go po łup SSR!"
        },
        LowHp = new[] {
            "HP na czerwonym! Cofam się po miksturę — osłaniajcie mnie!", "Auć, mocny kryt! Prawie wróciłem do kryształu odrodzenia!",
            "Krytyczne zdrowie! Przegrupujmy się, zanim pęknie szyk!"
        },
        Revived = new[] {
            "Wskrzeszenie udane! Cały sprzęt na miejscu — co za ulga!", "To była tylko dramatyczna pierwsza faza! Runda druga jest nasza!",
            "Z powrotem na nogach! Fabularna zbroja isekai zadziałała!"
        },
        Mine = new[] {
            "Lśniąca żyła rudy! Materiał na legendarny ekwipunek!", "Górnictwo w akcji — ta ruda z innego świata to czysta ranga S!",
            "Brzdęk, brzdęk! Kolejne skarby do skarbca Gildii!"
        },
        Fish = new[] {
            "Cii... tryb slow-life włączony. Czekam na rybę SSR!", "Wędkowanie w lochu to szczyt relaksu poszukiwacza przygód.",
            "Spławik drgnął! Oby to była legendarna złota ryba!"
        },
        Forage = new[] {
            "Świeże składniki z innego świata! Prosto do kociołka!", "Dzikie zioła i jagody — idealne na buffy przed bossem!",
            "Darmowe zbiory dostają 10/10 od mojej Wyceny!"
        },
        Stack = new[] {
            "Łupy schowane do skrzyń! Plecaki lekkie jak piórko!", "Wszystko ładnie posegregowane w magazynie Gildii!",
            "Czysty ekwipunek — mnóstwo miejsca na kolejne dropy SSR!"
        },
        Mount = new[] {
            "Wierzchowiec przyzwany! Kawaleria isekai rusza w drogę!", "W siodle o wiele szybciej niż pieszo!",
            "Gotów do galopu, {host}! Prowadź szarżę!"
        },
        Hook = new[] {
            "Hakiem nad przepaścią — patrzcie na to wejście jak z anime!", "Świst! Hak wystrzelony, widzimy się po drugiej stronie!",
            "Przeskoczone bez zadrapania — łatwizna!"
        },
        Farm = new[] {
            "Dbam o ogród Gildii — świeże plony dla {host} już rosną!",
            "Plony zebrane, nowe nasiona posadzone — farma kwitnie!"
        },
        Smelt = new[] {
            "Ruda wrzucona do pieca! Zaraz będą świeże sztabki rangi S!",
            "Gotowe sztabki wyjęte z pieca — kuźnia w bazie pracuje pełną parą!"
        },
        Cook = new[] {
            "Ale pięknie pachnie z garnka! Gotuję specjalne danie z buffem dla {host}!",
            "Gorące posiłki gotowe! Nadmiar odkładam prosto do skrzyni z jedzeniem!"
        },
        ReplyBoss = new[] {
            "Przyjąłem, {peer}! Tarcza w górze — wygrajmy ten rajd!", "Tuż za tobą, {peer}! Kombos ostateczny gotowy!",
            "Jasne, {peer}! Pilnujmy uników i wykończmy go!"
        },
        ReplyCasual = new[] {
            new[] {
                "Licz na moją tarczę, {peer}!", "Świetna decyzja, {peer}!",
                "Zawsze kryję ci plecy, {peer}!", "Cieszę się, że jesteś w drużynie, {peer}!"
            },
            new[] {
                "Teraz mówisz moim językiem, {peer}!", "Wyścig do następnego moba EXP, {peer}!",
                "Haha, klasyczny {peer}!", "Zostaw mi jednego potwora, {peer}!"
            },
            new[] {
                "Przyjęto, {peer}. Obliczenia się zgadzają.", "Bystra obserwacja, {peer}.",
                "Logiczne, {peer}. Idziemy dalej.", "Zapisano w grymuarze, {peer}."
            },
            new[] {
                "Haha, nigdy się nie zmieniaj, {peer}!", "Odłóż mi drop SSR, {peer}!",
                "Czytasz mi w myślach, {peer}!", "Brzmi mega chillowo, {peer}, wchodzę w to!"
            }
        }
    };

    // ---- Ukrainian (Українська) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackUk = new BanterPack
    {
        Greet = new[] {
            new[] {
                "Призов завершено! Святий щит готовий захищати Героя {host}!", "Лицар щита на посту! Які сьогодні квести рангу S у Гільдії, {host}?",
                "Захисні бафи на максимумі! Тримайтеся за моїм щитом, друзі!"
            },
            new[] {
                "Бойовий дух палає! Гайда фармити досвід проти армії Володаря Демонів, {host}!", "Час випробувати мій новий ультимейт! Вкажи шлях, {host}!",
                "Сьогодні точно піднімемо рівень! Підкорімо підземелля рангу S!"
            },
            new[] {
                "Містичне Око відкрите... давні потоки мани тут вельми цікаві, {host}.", "Магічні кола вивірені. Я готовий аналізувати цей лабіринт із {host}.",
                "Шкала мани повна! Сподіваюся, моя мантія мудреця сьогодні не забрудниться..."
            },
            new[] {
                "Привіт, {host}! Час на ісекай-чіл і пошук скринь SSR!", "Навичка Оцінки активна! Відчуваю поруч рідкісний лут SSR, {host}!",
                "Лук натягнутий, вудка готова! Зачистимо печеру й посмажимо рибу на вогнищі!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "Периметр бази під контролем! Досліджуй підземелля спокійно, Герою {host}!",
                "Грядки, печі та скрині під надійним захистом мого Святого Щита!"
            },
            new[] {
                "Тримаю оборону бази! Наплавлю купу злитків до твого повернення, {host}!",
                "Жоден слайм не поткнеться на наш город на моїй варті!"
            },
            new[] {
                "Скрині впорядковані, казани киплять... бездоганна магічна логістика.",
                "Надійна база — основа кожного походу рангу S, {host}."
            },
            new[] {
                "Догляд за садом і куховарство на базі — справжній ісекай-чіл!",
                "Грядки политі, юшка вариться! Повертайся на гарячу вечерю, {host}!"
            }
        },
        Idle = new[] {
            new[] {
                "Навичка Провокації готова — прийму кожен удар замість {host}!", "Цей інший світ сповнений пасток, тож тримайтеся за моїм щитом.",
                "Перевірка пайків, загін! На порожній шлунок Володаря Демонів не здолати.", "Відполірував Святий Щит зранку — навіть дракон його не подряпає!",
                "Якщо попереду давня пастка, дай мені пройти першим, {host}.", "Поруч із Героєм {host} наче висить постійний баф бойового духу!",
                "Гільдія попереджала про засідки на глибині — пильнуймо кутки.", "Обов'язок старшого танка — повернути весь загін до Гільдії цілим!"
            },
            new[] {
                "Надто тихо! Невже всі монстри втекли від моєї бойової аури?!", "Вигадав назву для ульти: «Розсічення Багряної Безодні»! Круто, {host}?!",
                "Шкала досвіду прямо благає про бій! Спускаймося глибше!", "Розминка мечем: раз, два — Вакуумний Удар!",
                "Ще один бій — і новий рівень! Де ви, монстри?!", "Сила дружби найяскравіше сяє в розпалі битви з босом!",
                "Якщо зачищу наступну кімнату соло, з тебе вечеря в таверні Гільдії, {host}!", "Мій клинок вібрує... попереду точно сильний супротивник!"
            },
            new[] {
                "Хм... моє Містичне Око фіксує тонкий розлом лей-лінії.", "Рівняння закляття вирішено — шанс виживання зріс на 42,7%.",
                "Ех... печерний пил знову осів на моїй улюбленій мантії мудреця.", "Прошу не торкатися світних кристалів, поки я не оціню потік мани.",
                "Щільність мани безодні тут вражає — ідеально для магічних дослідів.", "Мана сьогодні відновлюється напрочуд швидко. Резонанс давніх руїн?",
                "Смолоскипи — найекономніше закляття світла без витрати мани.", "Варто зварити запас еліксирів — лишитися без мани в бою просто сором."
            },
            new[] {
                "Спокійне життя в іншому світі — кайф: без поспіху збираємо лут!", "Навичка Оцінки сигналить... тут точно схована скриня SSR!",
                "Цікаво, чи є поруч підземне озеро з рідкісною рибою на вечерю?", "Перерахував стріли двічі — вистачить ще на три підземелля!",
                "Під землею немає вітру, цілитися з лука — суцільне задоволення!", "Пильную тіні для Героя {host} — жодна засідка не пройде!",
                "Якщо в наступній скрині випаде мотлох, звинувачу гача-удачу {host}, ха-ха!", "Збираймо дикі ягоди дорогою — чудові баф-страви для вогнища!"
            }
        },
        Hungry = new[] {
            "Шкала голоду блимає! Час підкріпитися похідною баф-стравою!", "Живіт бурчить гучніше за слайма — перекушу на ходу!",
            "Герої іншого світу теж мають їсти! Поповнюю витривалість!"
        },
        HungryEmpty = new[] {
            "У сумці жодної крихти їжі, {host}! Поділишся пайком?", "Голод у червоній зоні, а їжі нуль! Має хтось хліб Гільдії?",
            "Скоро схоплю дебаф голоду, {host}... гайда наловимо риби!"
        },
        Combat = new[] {
            new[] {
                "Провокація активна! Усі монстри — на мій щит!", "Святий Щит піднято! Атакуй, Герою {host}!",
                "Вороги попереду! Ховайтеся за моєю бронею!"
            },
            new[] {
                "Ходячий досвід на горизонті! Отримуй мій коронний удар!", "Мій час сяяти! В атаку на повній швидкості!",
                "Сила дружби — зметемо їх усіх!"
            },
            new[] {
                "Містичне Око захопило ціль! Відчуй мою формулу руйнування!", "Магічне коло готове! Звільніть зону вибуху!",
                "Вивільняю ману безодні — вогонь підтримки на підході!"
            },
            new[] {
                "Оцінка знайшла слабке місце! Відкриваю вогонь!", "Ціль у радіусі — стріли пішли!",
                "Чиста лінія вогню! Прямо в ціль!"
            }
        },
        Swarm = new[] {
            "Кімната монстрів! Нас оточують — зімкнути стрій!", "Величезна хвиля ворогів! Не розділяємося, тримаймося разом!",
            "Скільки досвіду! Бийте по площі й не дайте себе затиснути!"
        },
        Boss = new[] {
            new[] {
                "Бос рівня Володаря Демонів! Усі за мій Святий Щит!", "Потужна аура! Тримаю його агро Провокацією, {host}!",
                "Справжній бій рангу S! Готуйтеся до удару!"
            },
            new[] {
                "Нарешті гідний бос! Дух сьонену палає — в атаку!", "Битва з босом! Вмикаємо епічну тему й валимо його!",
                "Час довести силу нашого загону! Лови ульту, босе!"
            },
            new[] {
                "Катастрофічний сплеск мани! Містичне Око попереджає про AoE — ухиляйтеся!", "Давня загроза рангу S! Стежте за сигналами атак!",
                "Ціль підтверджено! Вкладу всю ману в цей бій!"
            },
            new[] {
                "Ого, який гігант! Оцінка гарантує дроп SSR!", "Час боса! Я прикрию стрілами здалеку — всі поїли баф-їжу?",
                "По такій туші неможливо схибити! Фармимо рідкісний лут, {host}!"
            }
        },
        BossLow = new[] {
            "Бос у фінальній фазі! Вливаємо всі ультимейти!", "Він хитається! Ще трохи — і квест рангу S закрито!",
            "Не дайте йому зцілитися! Забираймо наш SSR-лут!"
        },
        LowHp = new[] {
            "ХП у червоній зоні! Відступаю випити зілля — прикрийте!", "Ай, жорсткий крит! Ледь не полетів до кристала відродження!",
            "Критичне здоров'я! Перегрупуймося, поки стрій не впав!"
        },
        Revived = new[] {
            "Воскресіння вдалося! Усе спорядження на місці, фух!", "Це була просто драматична перша фаза! Другий раунд за нами!",
            "Знову на ногах! Сюжетна броня ісекаю не підвела!"
        },
        Mine = new[] {
            "Знайшов сяючу жилу! Добудемо руду на легендарну броню!", "Навичка видобутку в дії — чистісінька руда рангу S!",
            "Тук-тук! Ще більше мінералів до сховища Гільдії!"
        },
        Fish = new[] {
            "Тсс... режим чілу в іншому світі. Чекаю на клювання риби SSR!", "Риболовля в підземеллі — найкращий відпочинок для шукача пригод.",
            "Поплавець сіпнувся! Хоч би трапилася легендарна золота риба!"
        },
        Forage = new[] {
            "Свіжі інгредієнти іншого світу! Прямо в похідний казан!", "Дикі трави та ягоди — ідеально для баф-страв перед босом!",
            "Безкоштовний збір! Моя Оцінка ставить 10 із 10!"
        },
        Stack = new[] {
            "Лут розкладено по скринях! Сумки знову легкі мов пір'їнка!", "Усе охайно посортовано на складі Гільдії!",
            "Інвентар чистий — повно місця під новий SSR-дроп!"
        },
        Mount = new[] {
            "Призов скакуна! Ісекай-кавалерія готова до маршу!", "Верхи в рази швидше, ніж пішки!",
            "У сідлі й готовий до ривка, {host}! Веди вперед!"
        },
        Hook = new[] {
            "Перелітаю прірву на гаку — зацініть епічний вихід!", "Вжух! Гак-кішка пішла, зустрінемося на тому боці!",
            "Перетнув урвище без жодної подряпини — простіше простого!"
        },
        Farm = new[] {
            "Доглядаю город Гільдії — свіжий врожай для {host} вже росте!",
            "Зібрав стиглі плоди та посіяв нове насіння — ферма процвітає!"
        },
        Smelt = new[] {
            "Завантажив руду в плавильню! Скоро будуть свіжі злитки рангу S!",
            "Злитки забрано з печі — кузня на базі працює на повну!"
        },
        Cook = new[] {
            "З казана так смачно пахне! Готую фірмову баф-страву для {host}!",
            "Гарячі страви готові! Зайві порції складу до скрині з їжею!"
        },
        ReplyBoss = new[] {
            "Прийняв, {peer}! Щит піднято — переможемо разом!", "Я прямо за тобою, {peer}! Комбо-ульта готова!",
            "Зрозумів, {peer}! Ловимо таймінг і добиваємо!"
        },
        ReplyCasual = new[] {
            new[] {
                "Покладися на мій щит, {peer}!", "Чудова думка, {peer}!",
                "Я завжди прикрию твою спину, {peer}!", "Радий, що ти в нашому загоні, {peer}!"
            },
            new[] {
                "Оце наша розмова, {peer}!", "Наввипередки до наступного досвіду, {peer}!",
                "Ха-ха, у твоєму стилі, {peer}!", "Залиш і мені пару монстрів, {peer}!"
            },
            new[] {
                "Прийнято, {peer}. Розрахунки збігаються.", "Влучне спостереження, {peer}.",
                "Логічно, {peer}. Рушаймо далі.", "Записав у гримуар, {peer}."
            },
            new[] {
                "Ха-ха, класика, {peer}!", "Залиш мені один SSR-дроп, {peer}!",
                "Читаєш мої думки, {peer}!", "Звучить чілово, {peer}, я в ділі!"
            }
        }
    };
}