// AIBanter — Local Party & Base Steward Roleplay Banter System (4 class personalities,
// anti-spam cooldowns, 4-line repeat guard, proximity-aware 2-line reply queue, 14 languages).
// Workshop-safe 100%: 0 external API, 0 System.Reflection, 0 Harmony runtime calls.
// Uses agent.DisplayName for speaker & {peer} mentions; respects PlayerPrefs persistence.
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

internal static partial class AIBanter
{
    private const string PrefKey = "CombatCompanions_BanterEnabled";
    private const float GlobalCooldownSecs = 15.0f;
    private const float UrgentGlobalCooldownSecs = 6.0f;
    private const int RecentHistorySize = 4;

    internal enum BanterEvent
    {
        SpawnGreet,
        IdleExplore,
        StewardGuard,
        Hungry,
        HungryEmpty,
        CombatEngage,
        CombatSwarm,
        BossEngage,
        BossLowHp,
        NearDeath,
        Revived,
        ActivityMine,
        ActivityFish,
        ActivityForage,
        ActivityQuickStack,
        ActivityMount,
        ActivityHookshot,
        ActivityFarm,
        ActivitySmelt,
        ActivityCook,
        ActivityWood,
    }

    private sealed class AgentState
    {
        public bool Greeted;
        public float JoinTime = -1f;
        public int LastHp = -1;
        public readonly Dictionary<BanterEvent, float> LastEventAt = new Dictionary<BanterEvent, float>();
        public readonly Dictionary<BanterEvent, List<int>> RecentLines = new Dictionary<BanterEvent, List<int>>();
        public readonly HashSet<long> SeenBossEngage = new HashSet<long>();
        public readonly HashSet<long> SeenBossLowHp = new HashSet<long>();
        public float NextScanAt;
        public string ActiveBubbleText;
        public float BubbleExpireAt;
    }

    private struct QueuedReply
    {
        public bool Active;
        public float FireAt;
        public AIAgent Responder;
        public string SpeakerDisplayName;
        public BanterEvent Event;
    }

    private static bool _prefLoaded;
    private static bool _enabled = true;
    private static float _lastAnySpokeAt = -999f;
    private static QueuedReply _pendingReply;
    private static readonly Dictionary<string, AgentState> States = new Dictionary<string, AgentState>(4);

    internal static bool IsEnabled
    {
        get
        {
            if (!_prefLoaded)
            {
                _prefLoaded = true;
                try { _enabled = PlayerPrefs.GetInt(PrefKey, 1) == 1; } catch { _enabled = true; }
            }
            return _enabled;
        }
    }

    internal static void SetEnabled(bool on)
    {
        _prefLoaded = true;
        _enabled = on;
        if (!on) _pendingReply = default;
        try
        {
            PlayerPrefs.SetInt(PrefKey, on ? 1 : 0);
            PlayerPrefs.Save();
        }
        catch { }
    }

    private static AgentState StateOf(AIAgent a)
    {
        string key = a != null ? a.Id : "claude";
        if (!_statesTryGet(key, out var s))
        {
            s = new AgentState();
            States[key] = s;
        }
        return s;
    }

    private static bool _statesTryGet(string key, out AgentState s) => States.TryGetValue(key, out s);

    private static bool UseThaiLines() => AILoc.IsThai;

    internal static void RecordBubble(AIAgent speaker, string text)
    {
        if (speaker == null || string.IsNullOrEmpty(text)) return;
        var s = StateOf(speaker);
        s.ActiveBubbleText = text;
        s.BubbleExpireAt = Time.unscaledTime + 3.8f;
    }

    internal static bool TryGetBubble(AIAgent agent, out string text, out float alpha)
    {
        text = null;
        alpha = 0f;
        if (agent == null || !IsEnabled) return false;
        var s = StateOf(agent);
        if (string.IsNullOrEmpty(s.ActiveBubbleText)) return false;
        float rem = s.BubbleExpireAt - Time.unscaledTime;
        if (rem <= 0f) { s.ActiveBubbleText = null; return false; }
        text = s.ActiveBubbleText;
        alpha = rem < 0.5f ? Mathf.Clamp01(rem / 0.5f) : 1f;
        return true;
    }

    private static long EntityKey(Entity e) => ((long)e.Index << 32) | (uint)e.Version;

    internal static void NotifyQuickStackDone(AIAgent agent, int depositedCount)
    {
        if (!IsEnabled || agent == null || depositedCount <= 0) return;
        TrySpeak(null, agent, BanterEvent.ActivityQuickStack, Time.realtimeSinceStartup, 0.70f, 45f, false, allowReply: true);
    }

    internal static void NotifyRevived(AIAgent agent)
    {
        if (!IsEnabled || agent == null) return;
        TrySpeak(null, agent, BanterEvent.Revived, Time.realtimeSinceStartup, 0.85f, 20f, true, allowReply: true);
    }

    internal static void NotifyMount(AIAgent agent)
    {
        if (!IsEnabled || agent == null) return;
        TrySpeak(null, agent, BanterEvent.ActivityMount, Time.realtimeSinceStartup, 0.50f, 45f, false, allowReply: true);
    }

    internal static void NotifyHookshot(AIAgent agent)
    {
        if (!IsEnabled || agent == null) return;
        TrySpeak(null, agent, BanterEvent.ActivityHookshot, Time.realtimeSinceStartup, 0.55f, 40f, false, allowReply: true);
    }

    internal static void Tick(World server, Entity player, float now)
    {
        if (!IsEnabled) return;

        // 0. Fire queued X5 AI Chatter reply if due
        TickSimSimi(now);

        // 1. Fire queued 2-line party banter reply if due
        if (_pendingReply.Active && now >= _pendingReply.FireAt)
        {
            var qr = _pendingReply;
            _pendingReply = default;
            if (qr.Responder != null && AIPlayerSpikeMod.IsJoined(qr.Responder))
            {
                string line = PickReplyLine(qr.Responder.Index, qr.Event, StateOf(qr.Responder));
                if (!string.IsNullOrEmpty(line))
                {
                    string host = AIBody.HostName();
                    if (string.IsNullOrEmpty(host)) host = HostFallback(AILoc.ResolveActiveLang());
                    line = line.Replace("{peer}", qr.SpeakerDisplayName).Replace("{host}", host);
                    AIPlayerSpikeMod.SendBanterLine(qr.Responder, line);
                    _lastAnySpokeAt = now;
                }
            }
        }

        var me = AIAgent.Cur;
        if (me == null || server == null || !server.IsCreated || player == Entity.Null) return;
        var s = StateOf(me);
        if (s.JoinTime < 0f) s.JoinTime = now;

        // Spawn greeting ~4s after joining
        if (!s.Greeted && now - s.JoinTime >= 4.0f + me.Index * 0.6f)
        {
            s.Greeted = true;
            bool stewardGreet = AICombatCommander.IsBaseSteward(me);
            TrySpeak(server, me, stewardGreet ? BanterEvent.StewardGuard : BanterEvent.SpawnGreet, now, 0.90f, 90f, false, allowReply: true);
            return;
        }

        // Throttle world scans to 1 Hz per agent (0 GC/FPS impact)
        if (now < s.NextScanAt) return;
        s.NextScanAt = now + 1.0f;

        var em = server.EntityManager;
        if (!em.Exists(player) || !em.HasComponent<LocalTransform>(player)) return;
        float2 myPos = em.GetComponentData<LocalTransform>(player).Position.xz;

        // Near death check (< 28% HP or heavy burst > 22%)
        if (em.HasComponent<HealthCD>(player))
        {
            var h = em.GetComponentData<HealthCD>(player);
            int effMax = em.HasBuffer<SummarizedConditionEffectsBuffer>(player)
                ? h.GetMaxHealthWithConditions(em.GetBuffer<SummarizedConditionEffectsBuffer>(player))
                : h.maxHealth;
            if (effMax <= 0) effMax = Math.Max(100, h.maxHealth);
            if (h.health > 0)
            {
                bool low = h.health <= effMax * 0.28f;
                bool burst = s.LastHp > 0 && (s.LastHp - h.health) >= effMax * 0.22f;
                if (low || burst)
                    TrySpeak(server, me, BanterEvent.NearDeath, now, 0.65f, 35f, urgent: true, allowReply: false);
            }
            s.LastHp = h.health;
        }

        // Hunger check (<= 25)
        if (em.HasComponent<HungerCD>(player))
        {
            int hunger = em.GetComponentData<HungerCD>(player).hunger;
            if (hunger <= 25)
            {
                bool hasFood = HasFoodInBag(em, player);
                TrySpeak(server, me, hasFood ? BanterEvent.Hungry : BanterEvent.HungryEmpty, now, 0.45f, 75f, false, allowReply: false);
            }
        }

        // Nearby enemies & bosses
        int nearEnemies = 0;
        Entity bossEnt = Entity.Null;
        float bossHpRatio = 1f;
        using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<EnemyCD>(), ComponentType.ReadOnly<LocalTransform>(), ComponentType.ReadOnly<HealthCD>()))
        using (var ents = q.ToEntityArray(Allocator.Temp))
        {
            for (int i = 0; i < ents.Length; i++)
            {
                Entity e = ents[i];
                var h = em.GetComponentData<HealthCD>(e);
                if (h.health <= 0) continue;
                float2 ePos = em.GetComponentData<LocalTransform>(e).Position.xz;
                float d = math.distance(myPos, ePos);
                if (d <= 11.0f) nearEnemies++;
                if (d <= 18.0f && h.maxHealth >= 1800)
                {
                    bossEnt = e;
                    bossHpRatio = h.health / (float)h.maxHealth;
                }
            }
        }

        if (bossEnt != Entity.Null)
        {
            long bk = EntityKey(bossEnt);
            if (!s.SeenBossEngage.Contains(bk))
            {
                s.SeenBossEngage.Add(bk);
                TrySpeak(server, me, BanterEvent.BossEngage, now, 0.95f, 30f, urgent: true, allowReply: true);
                return;
            }
            if (bossHpRatio < 0.25f && !s.SeenBossLowHp.Contains(bk))
            {
                s.SeenBossLowHp.Add(bk);
                TrySpeak(server, me, BanterEvent.BossLowHp, now, 0.85f, 25f, urgent: true, allowReply: true);
                return;
            }
        }
        else if (nearEnemies >= 3)
        {
            TrySpeak(server, me, BanterEvent.CombatSwarm, now, 0.45f, 50f, false, allowReply: false);
            return;
        }
        else if (nearEnemies >= 1)
        {
            TrySpeak(server, me, BanterEvent.CombatEngage, now, 0.35f, 60f, false, allowReply: false);
            return;
        }

        // Base Steward & Chill activities / idle explore
        var cur = AIBody.PeekCurrent();
        bool isSteward = AICombatCommander.IsBaseSteward(me);
        if (cur is CookSkill cks && cks.Status == SkillStatus.Running)
        {
            TrySpeak(server, me, BanterEvent.ActivityCook, now, 0.55f, 65f, false, allowReply: true);
        }
        else if (cur is FarmSkill fms && fms.Status == SkillStatus.Running)
        {
            TrySpeak(server, me, BanterEvent.ActivityFarm, now, 0.45f, 70f, false, allowReply: true);
        }
        else if (cur is RootSkill rsk && rsk.Status == SkillStatus.Running)
        {
            TrySpeak(server, me, BanterEvent.ActivityWood, now, 0.45f, 70f, false, allowReply: true);
        }
        else if (cur is SmeltSkill sms && sms.Status == SkillStatus.Running)
        {
            TrySpeak(server, me, BanterEvent.ActivitySmelt, now, 0.45f, 70f, false, allowReply: true);
        }
        else if (cur is FishSkill fs && fs.Status == SkillStatus.Running)
        {
            TrySpeak(server, me, BanterEvent.ActivityFish, now, 0.35f, 75f, false, allowReply: true);
        }
        else if (cur is MineSkill ms && ms.Status == SkillStatus.Running)
        {
            TrySpeak(server, me, BanterEvent.ActivityMine, now, 0.35f, 75f, false, allowReply: true);
        }
        else if (AICombatCommander.IsForageAssist(me) && cur is BreakSkill bs && bs.Status == SkillStatus.Running)
        {
            TrySpeak(server, me, BanterEvent.ActivityForage, now, 0.35f, 75f, false, allowReply: true);
        }
        else if (now - s.JoinTime > 20f)
        {
            TrySpeak(server, me, isSteward ? BanterEvent.StewardGuard : BanterEvent.IdleExplore, now, 0.35f, 110f, false, allowReply: true);
        }
    }

    private static bool HasFoodInBag(EntityManager em, Entity player)
    {
        if (!em.HasBuffer<ContainedObjectsBuffer>(player)) return false;
        var buf = em.GetBuffer<ContainedObjectsBuffer>(player, true);
        int end = AIBody.MainEnd(em, player, buf.Length);
        for (int i = 0; i < end; i++)
        {
            var id = buf[i].objectID;
            if (id == ObjectID.None) continue;
            var info = PugDatabase.GetObjectInfo(id, buf[i].objectData.variation);
            if (info != null && info.objectType == ObjectType.Eatable) return true;
        }
        return false;
    }

    private static bool AreCompanionsNearby(World server, AIAgent a, AIAgent b, float maxDist)
    {
        if (a == null || b == null) return false;
        if (server == null || !server.IsCreated)
            return AICombatCommander.IsBaseSteward(a) == AICombatCommander.IsBaseSteward(b);
        var em = server.EntityManager;
        Entity ea = AIPlayerSpikeMod.ServerPlayerOf(a);
        Entity eb = AIPlayerSpikeMod.ServerPlayerOf(b);
        if (ea == Entity.Null || eb == Entity.Null || !em.Exists(ea) || !em.Exists(eb))
            return false;
        if (!em.HasComponent<LocalTransform>(ea) || !em.HasComponent<LocalTransform>(eb))
            return false;
        float2 pa = em.GetComponentData<LocalTransform>(ea).Position.xz;
        float2 pb = em.GetComponentData<LocalTransform>(eb).Position.xz;
        return math.distance(pa, pb) <= maxDist;
    }

    private static void TrySpeak(World server, AIAgent speaker, BanterEvent ev, float now, float chance, float eventCd, bool urgent, bool allowReply)
    {
        if (speaker == null || !IsEnabled) return;
        float globalCd = urgent ? UrgentGlobalCooldownSecs : GlobalCooldownSecs;
        if (now - _lastAnySpokeAt < globalCd) return;

        var s = StateOf(speaker);
        if (s.LastEventAt.TryGetValue(ev, out float lastAt) && now - lastAt < eventCd) return;

        if (UnityEngine.Random.value > chance)
        {
            s.LastEventAt[ev] = now - eventCd * 0.5f;
            return;
        }

        string line = PickLine(speaker.Index, ev, s);
        if (string.IsNullOrEmpty(line)) return;

        string host = AIBody.HostName();
        if (string.IsNullOrEmpty(host)) host = HostFallback(AILoc.ResolveActiveLang());
        line = line.Replace("{host}", host);

        s.LastEventAt[ev] = now;
        _lastAnySpokeAt = now;
        AIPlayerSpikeMod.SendBanterLine(speaker, line);

        // 45% chance to queue a 2-line banter reply from another nearby online companion (<= 28 tiles) after 2.3-3.2s
        if (allowReply && !_pendingReply.Active && UnityEngine.Random.value < 0.45f)
        {
            var others = new List<AIAgent>(3);
            for (int i = 0; i < AIAgent.All.Length; i++)
            {
                var o = AIAgent.All[i];
                if (o != speaker && AIPlayerSpikeMod.IsJoined(o) && AreCompanionsNearby(server, speaker, o, 28f))
                    others.Add(o);
            }
            if (others.Count > 0)
            {
                _pendingReply = new QueuedReply
                {
                    Active = true,
                    FireAt = now + UnityEngine.Random.Range(2.3f, 3.2f),
                    Responder = others[UnityEngine.Random.Range(0, others.Count)],
                    SpeakerDisplayName = speaker.DisplayName,
                    Event = ev
                };
            }
        }
    }

    private static string PickNoRepeat(string[] pool, Dictionary<BanterEvent, List<int>> mem, BanterEvent ev)
    {
        if (pool == null || pool.Length == 0) return "";
        if (pool.Length == 1) return pool[0];
        if (!mem.TryGetValue(ev, out var hist))
        {
            hist = new List<int>(RecentHistorySize + 1);
            mem[ev] = hist;
        }
        int idx = 0;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            idx = UnityEngine.Random.Range(0, pool.Length);
            if (!hist.Contains(idx)) break;
        }
        hist.Add(idx);
        while (hist.Count > Math.Min(RecentHistorySize, pool.Length - 1)) hist.RemoveAt(0);
        return pool[idx];
    }

    private sealed class BanterPack
    {
        public string[][] Greet;
        public string[][] Idle;
        public string[][] StewardGuard;
        public string[] Hungry;
        public string[] HungryEmpty;
        public string[][] Combat;
        public string[] Swarm;
        public string[][] Boss;
        public string[] BossLow;
        public string[] LowHp;
        public string[] Revived;
        public string[] Mine;
        public string[] Fish;
        public string[] Forage;
        public string[] Stack;
        public string[] Mount;
        public string[] Hook;
        public string[] Farm;
        public string[] Smelt;
        public string[] Cook;
        public string[] Wood;
        public string[] ReplyBoss;
        public string[][] ReplyCasual;
    }

    internal static string HostFallback(AILoc.LangMode lang)
    {
        switch (lang)
        {
            case AILoc.LangMode.Thai: return "ท่านผู้กล้า";
            case AILoc.LangMode.Japanese: return "勇者様";
            case AILoc.LangMode.Korean: return "용사님";
            case AILoc.LangMode.SimpChinese: return "勇者大人";
            case AILoc.LangMode.TradChinese: return "勇者大人";
            case AILoc.LangMode.Russian: return "Герой";
            case AILoc.LangMode.German: return "Held";
            case AILoc.LangMode.French: return "Héros";
            case AILoc.LangMode.Italian: return "Eroe";
            case AILoc.LangMode.PortugueseBr: return "Herói";
            case AILoc.LangMode.Spanish: return "Héroe";
            case AILoc.LangMode.Polish: return "Bohater";
            case AILoc.LangMode.Ukrainian: return "Герой";
            default: return "Hero";
        }
    }

    private static BanterPack GetPack(AILoc.LangMode lang)
    {
        switch (lang)
        {
            case AILoc.LangMode.Thai: return PackTh;
            case AILoc.LangMode.English: return PackEn;
            case AILoc.LangMode.Japanese: return PackJa;
            case AILoc.LangMode.Korean: return PackKo;
            case AILoc.LangMode.SimpChinese: return PackZhCn;
            case AILoc.LangMode.TradChinese: return PackZhTw;
            case AILoc.LangMode.Russian:
            case AILoc.LangMode.German:
            case AILoc.LangMode.French:
            case AILoc.LangMode.Italian:
            case AILoc.LangMode.PortugueseBr:
            case AILoc.LangMode.Spanish:
            case AILoc.LangMode.Polish:
            case AILoc.LangMode.Ukrainian:
                return GetEuroPack(lang) ?? PackEn;
            default:
                return PackEn;
        }
    }

    private static string PickLine(int roleIdx, BanterEvent ev, AgentState s)
    {
        int r = Mathf.Clamp(roleIdx, 0, 3);
        var p = GetPack(AILoc.ResolveActiveLang());
        switch (ev)
        {
            case BanterEvent.SpawnGreet: return PickNoRepeat(p.Greet[r], s.RecentLines, ev);
            case BanterEvent.IdleExplore: return PickNoRepeat(p.Idle[r], s.RecentLines, ev);
            case BanterEvent.StewardGuard: return PickNoRepeat((p.StewardGuard ?? PackEn.StewardGuard)[r], s.RecentLines, ev);
            case BanterEvent.Hungry: return PickNoRepeat(p.Hungry, s.RecentLines, ev);
            case BanterEvent.HungryEmpty: return PickNoRepeat(p.HungryEmpty, s.RecentLines, ev);
            case BanterEvent.CombatEngage: return PickNoRepeat(p.Combat[r], s.RecentLines, ev);
            case BanterEvent.CombatSwarm: return PickNoRepeat(p.Swarm, s.RecentLines, ev);
            case BanterEvent.BossEngage: return PickNoRepeat(p.Boss[r], s.RecentLines, ev);
            case BanterEvent.BossLowHp: return PickNoRepeat(p.BossLow, s.RecentLines, ev);
            case BanterEvent.NearDeath: return PickNoRepeat(p.LowHp, s.RecentLines, ev);
            case BanterEvent.Revived: return PickNoRepeat(p.Revived, s.RecentLines, ev);
            case BanterEvent.ActivityMine: return PickNoRepeat(p.Mine, s.RecentLines, ev);
            case BanterEvent.ActivityFish: return PickNoRepeat(p.Fish, s.RecentLines, ev);
            case BanterEvent.ActivityForage: return PickNoRepeat(p.Forage, s.RecentLines, ev);
            case BanterEvent.ActivityQuickStack: return PickNoRepeat(p.Stack, s.RecentLines, ev);
            case BanterEvent.ActivityMount: return PickNoRepeat(p.Mount, s.RecentLines, ev);
            case BanterEvent.ActivityHookshot: return PickNoRepeat(p.Hook, s.RecentLines, ev);
            case BanterEvent.ActivityFarm: return PickNoRepeat(p.Farm ?? PackEn.Farm, s.RecentLines, ev);
            case BanterEvent.ActivitySmelt: return PickNoRepeat(p.Smelt ?? PackEn.Smelt, s.RecentLines, ev);
            case BanterEvent.ActivityCook: return PickNoRepeat(p.Cook ?? PackEn.Cook, s.RecentLines, ev);
            case BanterEvent.ActivityWood: return PickNoRepeat(p.Wood ?? PackEn.Wood, s.RecentLines, ev);
            default: return "";
        }
    }

    private static string PickReplyLine(int roleIdx, BanterEvent ev, AgentState s)
    {
        int r = Mathf.Clamp(roleIdx, 0, 3);
        var p = GetPack(AILoc.ResolveActiveLang());
        if (ev == BanterEvent.BossEngage || ev == BanterEvent.BossLowHp)
            return PickNoRepeat(p.ReplyBoss, s.RecentLines, ev);
        return PickNoRepeat(p.ReplyCasual[r], s.RecentLines, ev);
    }

    // ---- Thai (ไทย) — Isekai Anime Adventure & Cozy Base Steward Theme ----
    private static readonly BanterPack PackTh = new BanterPack
    {
        Greet = new[] {
            new[] {
                "อัญเชิญสำเร็จ! โล่ผมพร้อมปกป้อง {host} แล้วครับ!", "อัศวินโล่รายงานตัวครับ {host} วันนี้ลุยเควสต์ไหนดี?",
                "บัฟเกราะครบ 100%! แนวหน้าฝากผมได้เลยครับ {host}", "ปาร์ตี้ครบทีมแล้ว! เดินตามหลังโล่ผมมาเลยครับ"
            },
            new[] {
                "ไฟลุกแล้ว! พาผมไปฟาร์ม EXP ล่าบอสกันเลย {host}!", "ดาบพร้อมปล่อยท่าไม้ตายแล้ว! ชี้เป้ามาเลย {host}!",
                "วันนี้ต้องเลเวลอัป! ลุยเควสต์แรงก์ S กันเถอะ!", "พลังมิตรภาพเต็มหลอด! เจอมอนเมื่อไหร่ผมขอเปิดก่อน!"
            },
            new[] {
                "เนตรเวทเปิดทำงาน... มานาในถ้ำนี้ช่างน่าพิศวงนัก", "วงเวทจารึกพร้อมแล้ว ข้าจะวิเคราะห์ดันเจี้ยนให้ {host}",
                "มานาเต็ม 100% หวังว่าผ้าคลุมข้าจะไม่เปื้อนโคลนนะ...", "จงฟังเสียงแห่งปราชญ์! ไปไขความลับต่างโลกกันเถอะ"
            },
            new[] {
                "หวัดดีครับ {host}! วันนี้ลุยสโลว์ไลฟ์หาหีบ SSR กัน!", "สกิลประเมินพร้อม! วันนี้กลิ่นของแรร์ SSR แรงมาก {host}",
                "ธนูพร้อม เบ็ดพร้อม! ลุยเสร็จค่อยตั้งแคมป์ปิ้งปลากัน", "ฮ้าว~ ถ้ำนี้เย็นสบายจัง พร้อมสอดแนมให้ {host} แล้ว!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "ฐานสงบดีครับ! ท่าน {host} ออกลุยได้เลย",
                "ตรวจรอบฐานแล้ว คอกสัตว์ แปลงผัก หีบ ปลอดภัย 100%!",
                "แปลงผัก เตาหลอม คลังเสบียง อยู่ในสายตาตลอดครับ!",
                "กลับจากศึกเมื่อไหร่ มีกับข้าวร้อนๆ รอ {host} ครับ!"
            },
            new[] {
                "เฝ้าฐานก็เพลินดี ตัดซุงหลอมแร่รอ {host} ลุย!",
                "ใครกล้าพังสวนผักกิลด์ เดี๋ยวฟันปลิวดาบเดียว!",
                "ซ้อมดาบหน้าเตาหลอมไปพลางๆ ไฟแรงสะใจชะมัด!",
                "ดูแลฐานเสร็จแล้ว พร้อมลุยทุกเมื่อถ้า {host} เรียก!"
            },
            new[] {
                "คลังวัตถุดิบ คอกสัตว์ หม้อต้ม... สมมาตรยิ่งนัก",
                "เฝ้าฐานเงียบๆ อ่านคัมภีร์คุมเตาหลอมสบายดีแท้",
                "ไฟเตาหลอมกับความชื้นแปลงสมุนไพร สมดุล 100% แล้ว",
                "ฐานมั่นคงคือรากฐานพิชิตดันเจี้ยน วางใจได้ {host}"
            },
            new[] {
                "ดูแลสวน เก็บนมไข่ทำกับข้าว สวรรค์ชัดๆ เลย!",
                "รดน้ำผักเสร็จก็ดูหม้อซุป รีบกลับมานะ {host}!",
                "เรียงของลงหีบไว้กริ๊บเลย สกิลประเมินการันตี!",
                "เฝ้าบ้านชิลล์มาก ฝากของแรร์ SSR กลับมาด้วยนะ {host}!"
            }
        },
        Idle = new[] {
            new[] {
                "สกิลยั่วยุพร้อมแล้ว รับดาเมจแทน {host} ได้ทุกเมื่อ!", "ต่างโลกอันตรายกว่าที่คิด เดินหลังโล่ผมไว้นะครับ",
                "เสบียงในเป้ยังครบไหมครับ? อย่าปล่อยให้ท้องว่างนะ", "โล่ศักดิ์สิทธิ์ขัดเงาอย่างดี บอสตบมาก็ไม่สะเทือน!",
                "ถ้าเจอกับดักโบราณ ให้ผมเดินเปิดทางก่อนนะครับ {host}", "อยู่ใกล้ท่าน {host} แล้วเหมือนได้บัฟกำลังใจเลยครับ",
                "กิลด์เตือนว่าชั้นลึกมอนดุ ระวังมุมมืดกันด้วยนะครับ", "เดินจังหวะมั่นคงแบบนี้แหละครับ ปาร์ตี้ถึงไม่แตก",
                "เกราะหนักหน่อยแต่คุ้มครับ ตราบใดที่ทุกคนปลอดภัย", "เช็กหลังขบวนให้แล้ว ไม่มีมอนลอบกัดแน่นอนครับ",
                "ได้ยินเสียงสะท้อนไหมครับ? เตรียมตั้งโล่รับแรงกระแทก!", "เหนื่อยเมื่อไหร่บอกผมนะ เดี๋ยวเฝ้ายามให้พักเติมพลัง",
                "หน้าที่พี่ใหญ่สายแทงค์ คือพาทุกคนกลับฐานครบ 32!", "พื้นถ้ำลื่นนิดหน่อย ระวังก้าวพลาดกันด้วยนะครับ",
                "บัฟป้องกันยังเหลือเฟือ ลุยต่อยาวๆ เลยครับ {host}", "ดีใจจริงๆ ที่ได้มาร่วมปาร์ตี้กับท่าน {host} ครับ!"
            },
            new[] {
                "เงียบเกินไปแล้ว! มอนแถวนี้หนีไปซ่อนหมดแล้วเหรอ?!", "คิดชื่อท่าใหม่ได้แล้ว... 'ผ่ามิติอัสนีทมิฬ' เท่ไหม?!",
                "หลอด EXP มันเรียกร้องหาการต่อสู้! ลุยชั้นลึกกันเถอะ!", "ซ้อมเหวี่ยงดาบรอแล้วนะ หนึ่ง สอง—คลื่นดาบสุญญากาศ!",
                "อีกนิดเดียวจะเลเวลอัปแล้ว ขอตัวเก่งๆ สักฝูงทีเถอะ!", "พลังมิตรภาพต้องพิสูจน์กลางสนามรบสิ ถึงจะสมโชเน็น!",
                "เมื่อไหร่จะเจอขุนพลจอมมารนะ เลือดในกายเดือดไปหมดแล้ว!", "ถ้าผมโซโล่ห้องหน้าได้ เลี้ยงข้าวด้วยนะ {host}!",
                "รองเท้าคู่นี้ เกิดมาเพื่อพุ่งชาร์จทะลวงแนวหน้า!", "ใครเห็นหีบแรงก์ S ก่อน ได้สิทธิ์ตั้งชื่อทีมนะ!",
                "กินข้าวหลังฟาร์มมอนเสร็จ มันอร่อยขึ้นตั้งสิบเท่า!", "ดาบในมือสั่นไม่หยุดเลย แถวนี้ต้องมีมินิบอสแน่ๆ!",
                "อย่าเพิ่งหมดไฟนะพวกเรา ตำนานบทใหม่กำลังจะเริ่มแล้ว!", "สักวันผมจะฟันบอสขาดครึ่งในดาบเดียว คอยดูสิ!",
                "วอร์มอัพเสร็จแล้ว! เจอศัตรูเมื่อไหร่บอกเลย {host}!", "เควสต์แรงก์ S เหรอ? ของกล้วยๆ สำหรับปาร์ตี้เรา!"
            },
            new[] {
                "หึหึ... เนตรเวทสัมผัสได้ถึงรอยแยกมานาในโถงนี้", "สมการวงเวทคำนวณเสร็จ... โอกาสรอดเพิ่มขึ้น 42.7%",
                "เฮ้อ ฝุ่นดันเจี้ยนเกาะชายผ้าคลุมปราชญ์อีกแล้ว...", "อย่าเพิ่งแตะคริสตัลเรืองแสง ก่อนข้าประเมินวงเวทนะ",
                "กระแสมานาแถวนี้ปั่นป่วนดีจริง เหมาะทดลองคาถาใหม่นัก", "มานาฟื้นไวผิดปกติ หรือนี่คือพลังของโบราณสถาน?",
                "อารยธรรมที่สร้างทางเดินนี้ คงเชี่ยวชาญเวทแปรธาตุมาก", "กลับฐานเมื่อไหร่ ข้าต้องจดบันทึกสำรวจลงคัมภีร์หน่อย",
                "คบเพลิงคือเวทแสงที่ประหยัดมานาที่สุด ปักกันด้วยล่ะ", "เสียงก้องคล้ายบทอัญเชิญ... แค่ลมผ่านสินะ เกือบร่ายเกราะ",
                "ตามหลักตรรกะ การเดินเกาะกลุ่มลดโอกาสตายได้มากที่สุด", "ควรปรุงโพชั่นมานาเพิ่มไหมนะ? มานาหมดมันน่าอายเกินไป",
                "ปัญญาและคัมภีร์เวท ย่อมเหนือกว่ากำลังดุ่ยๆ เสมอ", "อณูธาตุเข้มข้นมาก... แถวนี้อาจมีวัตถุต้องคำสาปก็ได้",
                "อย่าเพิ่งจิ้มเห็ดเรืองแสง เดี๋ยวโดนสปอร์ดูดมานานะ!", "การเดินทางกับ {host} เป็นข้อมูลวิจัยที่ล้ำค่ามาก"
            },
            new[] {
                "ลงดันแบบสโลว์ไลฟ์นี่แหละดีสุด เดินชิลล์เก็บของไปเรื่อย", "สกิลประเมินสแกนแล้ว... กลิ่นหีบเรต SSR โชยมาเลย!",
                "แถวนี้มีบ่อลับให้ตกปลาหายาก ไว้ย่างกินตอนแคมป์ไหมนะ?", "นับลูกธนูแล้ว เหลือเฟือพอถล่มได้อีกสามดันเจี้ยนเลย!",
                "เสียงน้ำหยดในถ้ำนี่ ฟังเพลินอย่างกับ BGM ต่างโลกเลย", "ในถ้ำไม่มีลมต้าน ยิงธนูแม่นขึ้นเยอะ สบายมือสุดๆ!",
                "เห็นแร่วิบวับตรงนั้นไหม? สกิลประเมินว่าขายได้ราคาดีแน่", "เจอทะเลสาบสวยๆ เมื่อไหร่ ผมงัดเบ็ดตกปลาทันทีนะ {host}!",
                "คอยดูเงามืดระวังกับดักให้ {host} อยู่นะ ไม่ต้องห่วง!", "แวะจุดแคมป์ไฟย่างเนื้อไหม? ชีวิตต่างโลกต้องมีของอร่อย!",
                "รอยเท้ามอนบนพื้นดินอ่อนๆ แบบนี้ แกะรอยง่ายนิดเดียว", "พนันด้วยขนมปังกิลด์เลย ผมเห็นศัตรูก่อนสายดาบแน่!",
                "เดินทางกับแก๊งต่างโลกสายฮาแบบนี้ ไม่มีเบื่อเลยจริงๆ!", "ถ้าเปิดกล่องแล้วเกลืออีก ผมโทษดวงกาชา {host} นะ ฮ่าๆ!",
                "อากาศเย็นกำลังดี มีเปลญวนผูกตรงนี้คงหลับสบายน่าดู", "เจอเบอร์รีหรือสมุนไพรอย่าลืมเก็บนะ เอาไว้ปรุงบัฟอาหาร!"
            }
        },
        Hungry = new[] {
            "เกจความหิวเตือนแล้ว! ขอเติมบัฟอาหารก่อนลุยต่อนะ!", "ท้องร้องดังกว่ามอนอีก ขอแวะกินเสบียงเติมพลังแป๊บ!",
            "กองทัพต่างโลกเดินด้วยท้อง! ขอเคี้ยวเมนูเด็ดแป๊บนะ", "เติมแคลอรีหน่อย เดี๋ยวไม่มีแรงปล่อยท่าไม้ตาย!"
        },
        HungryEmpty = new[] {
            "เสบียงในเป้เกลี้ยงเลย {host}! พอมีอาหารแบ่งไหม?", "เกจหิวแดงแล้วแต่ของกินหมด! ใครก็ได้โยนขนมปังมาที!",
            "กระเป๋าเสบียงว่างเปล่าเลย {host} แวะตกปลาย่างกินเถอะ...", "ขืนหิวกว่านี้ติดดีบัฟหมดแรงแน่ มีอะไรให้กินไหม?"
        },
        Combat = new[] {
            new[] {
                "เปิดสกิลยั่วยุ! ศัตรูทั้งหมดหันมาทางโล่ผมนี่!", "โล่ศักดิ์สิทธิ์ตั้งรับแล้ว! ท่าน {host} โจมตีได้เลย!",
                "มอนสเตอร์บุก! หลบหลังเกราะผมไว้ ผมรับดาเมจให้เอง!", "แนวหน้าไม่ถอยแม้แต่ก้าวเดียว! เข้ามาเลยครับ!"
            },
            new[] {
                "EXP เดินได้โผล่มาแล้ว! รับท่าไม้ตายผมไปซะ!", "ถึงเวลาโชว์เทพแล้ว! พุ่งชาร์จเต็มกำลังเลย!",
                "เข้ามาเลยเจ้าพวกมอน! ดาบนี้จะฟันให้เรียบ!", "พลังมิตรภาพจงสถิต! ลุยแหลกเลยพรรคพวก!"
            },
            new[] {
                "ตรวจพบเป้าหมาย! จงลิ้มรสสมการเวททำลายล้างของข้า!", "ร่ายวงเวทเสร็จสมบูรณ์! ถอยออกจากระยะระเบิดด้วยล่ะ",
                "เนตรเวทล็อกเป้าแล้ว... รับลูกไฟขุมนรกไปซะ!", "มานาพร้อมปลดปล่อย! ข้าจะยิงเวทสนับสนุนให้เอง"
            },
            new[] {
                "สกิลประเมินล็อกจุดอ่อนแล้ว! ยิงเปิดให้ก่อนนะ!", "เป้าหมายอยู่ในระยะยิง! ลูกธนูพุ่งออกไปแล้ว!",
                "มอนมาแล้ว! เดี๋ยวผมสอยจากแนวหลังให้แบบชิลล์ๆ!", "ระยะยิงโล่งสวย! ขอปักธนูเข้ากลางหน้าผากหน่อยนะ!"
            }
        },
        Swarm = new[] {
            "มอนมาเป็นกองทัพเลย! มอนสเตอร์เฮาส์ชัดๆ เกาะกลุ่มไว้!", "โดนรุมล้อมแล้ว! ระวังหลุดตำแหน่ง ตั้งขบวนด่วน!",
            "ฝูงใหญ่เกินไปแล้ว! ใช้สกิลหมู่เคลียร์ทางกันเร็ว!", "เยอะขนาดนี้ฟาร์ม EXP เพลินแน่ แต่อย่าโดนต้อนจนมุมนะ!"
        },
        Boss = new[] {
            new[] {
                "บอสระดับจอมมารโผล่แล้ว! หลบหลังโล่ศักดิ์สิทธิ์ผมไว้!", "ออร่าบอสแรงมาก! เดี๋ยวผมยั่วยุตรึงมันไว้ให้ครับ {host}",
                "เควสต์แรงก์ S ของจริงมาแล้ว! เตรียมรับแรงปะทะ!"
            },
            new[] {
                "ในที่สุดก็เจอบอสสักที! เลือดโชเน็นเดือดแล้ว ลุยเลย!", "บอสโผล่แล้ว! เปิดเพลงประจำตัวแล้วรุมถล่มมันเลย!",
                "ด่านพิสูจน์พลังมิตรภาพ! รับท่าไม้ตายผมไปซะเจ้าบอส!"
            },
            new[] {
                "มานาระดับภัยพิบัติ! เนตรเวทเตือนว่ามีท่าวงกว้าง ระวัง!", "พลังโบราณมหาศาล... ศึกบอสเริ่มแล้ว หลบวงเวทให้ดี!",
                "เป้าหมายแรงก์ S ปรากฏตัว! ข้าจะทุ่มมานาปิดฉากมันเอง"
            },
            new[] {
                "โอ้โห ตัวเบ้อเริ่ม! สกิลประเมินว่าดรอปของ SSR แน่นอน!", "ศึกบอสแล้ว! ผมยิงจากแนวหลังให้นะ บัฟอาหารครบยัง?",
                "ตัวใหญ่ขนาดนี้หลับตายังโดน! ล่าของแรร์กันเถอะ {host}!"
            }
        },
        BossLow = new[] {
            "บอสเข้าเฟสสุดท้ายแล้ว! ทุ่มท่าไม้ตายปิดฉากเลยทุกคน!", "มันโซเซแล้ว! อีกนิดเดียวก็เคลียร์เควสต์แรงก์ S แล้ว!",
            "อย่าให้มันฮีลได้! ปิดเกมสวยๆ รับของดรอป SSR กัน!", "เฮือกสุดท้ายแล้วพวกเรา! ชัยชนะเป็นของเราแน่นอน!"
        },
        LowHp = new[] {
            "หลอดเลือดแดงเถือกแล้ว! ขอถอยซดโพชั่นแป๊บ คุ้มกันที!", "โอ๊ย คริติคอลแรงมาก! เกือบโดนส่งกลับจุดเซฟแล้ว!",
            "HP ใกล้หมดหลอด! ถอยตั้งหลักก่อน เดี๋ยวเสียขบวน!", "เจ็บหนักเลย! ขอบัฟฮีลหรือเวลาพันแผลสักครู่นะ!"
        },
        Revived = new[] {
            "ฟื้นคืนชีพสำเร็จ! ของในเป้อยู่ครบ โล่งอกไปที!", "เมื่อกี้แค่เฟสแรกของพระเอกน่า ยกสองเอาจริงแล้ว!",
            "รอดตายหวุดหวิด! สงสัยแต้มบุญต่างโลกยังเหลือเยอะ!", "ลุกขึ้นมาแล้ว! ขอบคุณที่ไม่ทิ้งกันไว้กลางดันนะ!"
        },
        Mine = new[] {
            "เจอสายแร่ประกายทอง! ขุดตุนไว้ตีอาวุธระดับตำนานกัน!", "สกิลขุดแร่ทำงาน! แร่ตรงนี้คุณภาพระดับ S เลยนะ!",
            "ปัง! ปัง! เก็บแร่เข้าคลังกิลด์ได้อีกเพียบเลย!", "ขุดเพลินเลยแฮะ แบบนี้ได้อัปเกรดเกราะกันทั้งทีมแน่!"
        },
        Fish = new[] {
            "ชู่ว... โหมดสโลว์ไลฟ์ทำงาน รอปลาระดับ SSR กินเบ็ดแป๊บ!", "ตกปลาในดันเจี้ยนนี่แหละ ความสุขที่แท้จริงของนักผจญภัย!",
            "ผิวน้ำกระเพื่อมแล้ว! ขอให้ดึงขึ้นมาเป็นปลาทองหายากที!", "พักรบมานั่งหย่อนเบ็ดฟังเสียงน้ำ ชิลล์จนลืมจอมมารเลย!"
        },
        Forage = new[] {
            "เจอวัตถุดิบต่างโลกสดๆ แล้ว! เก็บลงเป้ด่วนเลย!", "สมุนไพรกับเบอร์รีเพียบ เอาไว้ปรุงบัฟก่อนลงบอสกัน!",
            "เก็บของป่าฟรีๆ แบบนี้ สกิลประเมินให้เต็มสิบเลย!", "ได้เสบียงเพิ่มแล้ว เย็นนี้แคมป์ไฟเมนูเด็ดแน่นอน!"
        },
        Stack = new[] {
            "โยนของเข้าหีบเรียบร้อย! เป้เบาหวิวพร้อมฟาร์มต่อ!", "จัดเรียงไอเทมเข้าคลังกิลด์หมดแล้ว เป็นระเบียบสุดๆ!",
            "กระเป๋าโล่งแล้ว! เหลือที่ไว้ใส่ของดรอป SSR อีกเพียบ!", "เคลียร์ช่องเก็บของเสร็จสิ้น มืออาชีพต้องแบบนี้!"
        },
        Mount = new[] {
            "อัญเชิญสัตว์ขี่คู่ใจ! กองอัศวินต่างโลกพร้อมควบแล้ว!", "ขึ้นหลังสัตว์ขี่ไวขึ้นเยอะ ลุยข้ามไบโอมกันเลย!",
            "ออกเดินทางด้วยความเร็วแสง! สบายเท้ากว่าเดินเองเยอะ!", "สัตว์ขี่พร้อมแล้ว {host}! นำขบวนไปได้เลย!"
        },
        Hook = new[] {
            "ยิงตะขอเกี่ยวพุ่งข้ามเหว! ท่าเปิดตัวสุดเท่มาแล้ว!", "ฟิ้ว! โหนตะขอข้ามไปก่อนนะ ตามมาเร็วทุกคน!",
            "สกิลเคลื่อนที่สามมิติ ตะขอเกี่ยวทำงาน!", "ข้ามหลุมได้แบบไม่เปื้อนฝุ่น สบายมาก!"
        },
        Farm = new[] {
            "ดูแลแปลงผักกิลด์แล้ว! โตไวๆ จะได้ทำมื้อเด็ดให้ {host}!",
            "เก็บเกี่ยวผลผลิตสดๆ พร้อมปลูกเมล็ดชุดใหม่ต่อทันที!",
            "รดน้ำชุ่มฉ่ำทุกแปลงแล้ว พืชผลรอบนี้งามระดับ SSR แน่!",
            "ทำฟาร์มสโลว์ไลฟ์เพลินจริง เสบียงกิลด์ไม่มีวันขาด!"
        },
        Smelt = new[] {
            "เติมแร่เข้าเตาหลอมแล้ว! หลอมเสร็จเดี๋ยวเก็บเข้าหีบให้!",
            "ไฟเตาหลอมลุกโชนมาก! แท่งโลหะชุดนี้ตีเกราะแรงก์ S ได้เลย",
            "เก็บแท่งแร่ร้อนๆ ออกจากเตาแล้ว คลังกิลด์มั่งคั่งสุดๆ!",
            "งานคุมเตาหลอมในฐาน ปล่อยเป็นหน้าที่พ่อบ้านกิลด์ได้เลย!"
        },
        Cook = new[] {
            "กลิ่นหอมโชยแล้ว! เมนูบัฟให้ {host} กำลังเดือดปุดๆ!",
            "จับคู่วัตถุดิบชั้นเลิศลงหม้อแล้ว รอชิมฝีมือเชฟได้เลย!",
            "ตักอาหารร้อนๆ แล้ว! เก็บลงหีบเสบียงไว้ให้พร้อมลุย",
            "กับข้าวประจำฐานเสร็จใหม่ๆ หอมกรุ่น บัฟแน่นเต็มจาน!"
        },
        Wood = new[] {
            "ตัดกิ่งไม้ในฟาร์มอย่างระวัง เว้นตอแม่พันธุ์ไว้ 100%!",
            "ฉับ! ฉับ! ได้ซุงสดๆ ไปป้อนโต๊ะเลื่อยให้ {host} เพียบ!",
            "แต่งกิ่งฟาร์มไม้เรียบร้อย! คลังไม้ฐานเรามีใช้ไม่จำกัด!"
        },
        ReplyBoss = new[] {
            "รับทราบ {peer}! แนวรบพร้อม ลุยศึกใหญ่ไปด้วยกัน!", "จัดไป {peer}! ถึงเวลาปล่อยท่าไม้ตายประสานแล้ว!",
            "เข้าใจแล้ว {peer}! ระวังจังหวะหลบแล้วปิดฉากมันเลย!"
        },
        ReplyCasual = new[] {
            new[] {
                "ไว้ใจโล่ผมได้เลยครับ {peer}!", "เห็นด้วยเลยครับ {peer} ระวังตัวกันด้วยนะ",
                "ผมคอยคุ้มกันแนวหน้าให้ {peer} เสมอครับ!", "มี {peer} อยู่ในปาร์ตี้แล้วอุ่นใจขึ้นเยอะเลย",
                "ยอดเยี่ยมมากครับ {peer}!", "เดินตามจังหวะนี้ไปเลยครับ {peer}!"
            },
            new[] {
                "พูดได้โดนใจมาก {peer}!", "ลุยตามไปติดๆ เลย {peer}!",
                "แข่งกันฟาร์ม EXP ไหมล่ะ {peer}!", "ฮ่าๆ แบบนี้สิถึงจะสมเป็น {peer}!",
                "แบ่งมอนสเตอร์ให้ผมฟันด้วยนะ {peer}!", "ไฟลุกขึ้นมาเลย {peer}!"
            },
            new[] {
                "รับทราบ {peer} สมการเวทยืนยันแล้ว", "เป็นข้อสังเกตที่เฉียบคมมาก {peer}",
                "หึหึ เข้าท่าดีนี่ {peer}", "ข้าเห็นพ้องด้วย {peer} เดินหน้าต่อกันเถอะ",
                "น่าสนใจมาก {peer} ขอข้าจดลงคัมภีร์ไว้ก่อน", "ระวังมานาด้วยล่ะ {peer}"
            },
            new[] {
                "ฮ่าๆ สมเป็น {peer} จริงๆ!", "เผื่อของดรอป SSR ให้ผมด้วยนะ {peer}!",
                "ใจตรงกันเป๊ะเลย {peer}!", "ฟังดูชิลล์ดีนะ {peer} เอาด้วยคน!",
                "สกิลประเมินผมเห็นด้วยกับ {peer} เต็มร้อย!", "ลุยกับ {peer} นี่สนุกทุกทีเลย!"
            }
        }
    };

    // ---- English — Isekai Anime Adventure & Cozy Base Steward Theme ----
    private static readonly BanterPack PackEn = new BanterPack
    {
        Greet = new[] {
            new[] {
                "Summoning complete! My Holy Shield is yours to command, Hero {host}!", "Shield Knight reporting in! Any S-Rank Guild quests today, {host}?",
                "Defensive buffs maxed out! Stay behind my aegis, everyone!", "Glad our isekai party is all together—let's protect the front line!"
            },
            new[] {
                "My fighting spirit is blazing! Lead us to the EXP farm, {host}!", "Time to unleash my new ultimate technique! Where's the Demon Lord, {host}?",
                "Level-up time! Let's crush an S-Rank dungeon today!", "Power of friendship at 100%! Point me at the toughest monster, {host}!"
            },
            new[] {
                "Mystic Eye activated... the ancient mana currents here are intriguing, {host}.", "Magic circles aligned. I am ready to analyze this dungeon alongside {host}.",
                "Mana bar full! Let's hope my sage robe stays clean this expedition...", "Heed the wisdom of the arcane! May our isekai journey uncover lost relics."
            },
            new[] {
                "Hey {host}! Ready for a slow-life isekai adventure and some SSR loot?", "Appraisal skill online! I smell an SSR treasure chest nearby, {host}!",
                "Bow strung, fishing rod packed! Let's clear the cave and cook by the campfire!", "Nice underground breeze today! Ready to scout ahead for Hero {host}!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "Guild base perimeter secure! Explore out there with peace of mind, Hero {host}!",
                "Patrolled the ranch, crops, and chests—no stray slime is getting past my shield!",
                "Furnaces humming, crops watered, chests tidy! Home base is in top shape!",
                "Whenever you return from the dungeon, hot buff meals will be waiting, {host}!"
            },
            new[] {
                "Holding down the Guild fort! Chopping timber and smelting bars for our next upgrade!",
                "Any monster dumb enough to raid our garden gets sliced in one swing!",
                "Practicing sword forms by the furnaces—nothing beats this cozy heat!",
                "Base chores handled! Just give the word if you need me back on the front line, {host}!"
            },
            new[] {
                "Organizing chests, ranch supplies, and alchemy crops... a triumph of arcane logistics.",
                "Base steward duty leaves pleasant quiet time to refine my grimoire notes.",
                "Kiln temperatures and crop hydration levels are operating at 100% efficiency.",
                "A well-run sanctuary is the true cornerstone of every S-Rank expedition, {host}."
            },
            new[] {
                "Slow-life homestead duty—tending crops, ranching, and simmering stew—is pure bliss!",
                "Watered the garden and checked the cooking pot! Come home hungry, {host}!",
                "Swept up loose drops and sorted every chest—my Appraisal rates this base 10/10!",
                "Cozy vibes at home base! Bring back some rare SSR ingredients next trip, {host}!"
            }
        },
        Idle = new[] {
            new[] {
                "Taunt skill off cooldown—I'll take every hit for {host}!", "This other world is full of surprises, so stay close behind my shield.",
                "Quick ration check, party! Nobody fights a Demon Lord on an empty stomach.", "Polished my Holy Aegis this morning—even a dragon couldn't scratch it!",
                "Spot any ancient traps? Let me step in front and tank it first, {host}.", "Marching beside Hero {host} feels like a permanent morale buff!",
                "The Adventurers' Guild warned about deep-floor ambushes—watch the corners.", "Steady formation keeps our whole isekai squad alive.",
                "Heavy plate armor is worth every ounce as long as you guys are safe.", "Rear flank looks clear—no sneaky mobs getting past my watch.",
                "Hear that distant rumble? Raising my shield guard just in case.", "Need a breather? Say the word and I'll stand watch while you rest.",
                "A senior tank's sworn duty is bringing every party member back to the Guild!", "Careful on these mossy tiles—good footing saves lives.",
                "Holy Barrier buff still holding strong—we can push deeper, {host}!", "Never regretted getting summoned to this world with a crew like ours."
            },
            new[] {
                "Too quiet! Did all the monsters run away from my battle aura?!", "Workshopped a new finisher name: 'Crimson Void Breaker'! Cool, right {host}?!",
                "My EXP bar is practically begging for a brawl! Let's dive deeper!", "Practicing my sword combo—one, two, Sonic Crescent Slash!",
                "One more big fight and I'll level up! Bring on the mobs!", "The power of friendship shines brightest in the middle of a boss raid!",
                "When do we fight a Demon General? My blade is itching for a real duel!", "If I solo the next room, dinner at the Guild tavern is on you, {host}!",
                "These boots were forged for charging straight into danger!", "First one to spot an S-Rank chest gets naming rights for our next combo!",
                "Guild stew always tastes ten times better after an epic EXP grind!", "My sword is humming... there's gotta be a strong foe ahead!",
                "Keep the hype alive, squad! Our anime opening theme is playing in my head!", "Someday I'm gonna one-shot a raid boss—just watch me!",
                "All warmed up! Give the signal whenever you spot trouble, {host}!", "S-Rank quest? Piece of cake for a legendary party like ours!"
            },
            new[] {
                "Heh... my Mystic Eye detects a subtle ley-line fracture in this chamber.", "Spell equation finalized—our survival probability just rose by 42.7%.",
                "Sigh... cavern dust is clinging to my favorite sage cloak again.", "Kindly refrain from poking glowing crystals before I inspect the mana flow.",
                "The abyssal mana density here is remarkable—ideal for arcane research.", "My mana regen feels unusually crisp today. Must be these ancient ruins.",
                "Whatever lost civilization built these halls mastered high-tier alchemy.", "Remind me to transcribe our dungeon findings into my grimoire back at base.",
                "Torches are the most mana-efficient light spell ever invented—place plenty.", "That echo sounded like a summoning chant... oh, just cavern wind. Ahem.",
                "Statistically, maintaining tight party formation prevents 80% of wipes.", "Should I brew extra mana elixirs? Running out of mana mid-cast is mortifying.",
                "Arcane preparation always triumphs over reckless brute force.", "I sense condensed elemental particles nearby—perhaps a cursed relic?",
                "Please do not touch luminous mushrooms unannounced; they might drain mana.", "Journeying with Hero {host} provides truly priceless magical field data."
            },
            new[] {
                "Slow-life isekai exploring is the best—no rush, just vibes and loot!", "Appraisal skill pinging... yep, there's definitely SSR treasure around here!",
                "Wonder if there's a hidden cavern pond with rare fish for tonight's stew?", "Counted my arrows twice—plenty left to clear three more dungeons!",
                "Those dripping water sounds feel like a cozy anime campfire BGM.", "Zero wind underground makes sniping an absolute breeze!",
                "See those gleaming ore veins? Appraisal says they'll fetch top gold at the Guild!", "Spot a pretty underground lake and I'm casting my line immediately, {host}!",
                "Keeping an eye on the shadows for Hero {host}—no ambush on my watch!", "How about a quick campfire cookout soon? Can't skip gourmet isekai meals!",
                "Monster tracks are super easy to read on this soft cavern soil.", "Bet a loaf of Guild bread I spot the next mob before our swordsman does!",
                "Traveling with this chaotic isekai crew never gets dull!", "If the next chest rolls junk loot, I'm blaming {host}'s gacha luck, haha!",
                "Cool cave air like this makes me want to string up a hammock.", "Grab any wild berries we pass—they make awesome stat-buff dishes!"
            }
        },
        Hungry = new[] {
            "Hunger gauge flashing! Time for a quick campfire buff meal!", "My stomach's growling louder than a slime—grabbing a bite!",
            "An isekai party marches on its stomach! Refueling now!", "Quick snack break so I've got stamina for my ultimate skill!"
        },
        HungryEmpty = new[] {
            "My ration pouch is completely empty, {host}! Got a spare meal?", "Hunger gauge in the red and zero food left—anyone got Guild bread?",
            "Running on fumes here, {host}! Let's catch some fish and cook soon...", "If I don't eat soon I'll get a starvation debuff—spare a bite?"
        },
        Combat = new[] {
            new[] {
                "Taunt activated! All eyes on my shield, monsters!", "Holy Aegis up! Strike them down, Hero {host}!",
                "Hostiles ahead! Stay behind my armor—I'll tank it!", "Front line holds! Nobody gets past my guard!"
            },
            new[] {
                "Walking EXP spotted! Taste my ultimate slash!", "My turn to shine! Full-speed charge!",
                "Come at me, monsters! My blade won't miss!", "Power of friendship—let's wipe them out!"
            },
            new[] {
                "Hostile locked by Mystic Eye! Witness my arcane equation!", "Spell circle complete! Clear the blast radius!",
                "Channeling abyssal mana—fire at will!", "Arcane barrage incoming! Leave the support fire to me!"
            },
            new[] {
                "Appraisal spotted a weak point! Taking the opening shot!", "Target in range—arrows flying!",
                "Mobs incoming! I'll pick them off from the back line!", "Clean line of sight! Bullseye incoming!"
            }
        },
        Swarm = new[] {
            "It's a monster house! Surrounded—tighten party formation!", "Huge mob wave incoming! Watch your flanks and stick together!",
            "So many hostiles! Pop your AoE skills and clear a path!", "Jackpot of EXP, just don't let them corner us!"
        },
        Boss = new[] {
            new[] {
                "Demon-Lord-class boss ahead! Everyone behind my Holy Shield!", "Massive boss aura! I'll lock its aggro with Taunt, {host}!",
                "True S-Rank battle incoming! Brace for impact!"
            },
            new[] {
                "Finally, a boss-tier rival! My shonen spirit is on fire—charge!", "Boss fight! Cue the epic battle theme and let's crush it!",
                "Time to prove our party's bond! Taste my ultimate finisher, boss!"
            },
            new[] {
                "Catastrophic mana spike! Mystic Eye warns of wide AoE attacks—dodge carefully!", "Ancient high-threat entity detected! Watch the spell telegraphs!",
                "S-Rank boss sighted! Unloading my entire mana reserve!"
            },
            new[] {
                "Whoa, what a giant! Appraisal guarantees SSR drops from this one!", "Boss time! I'll rain arrows from a safe distance—hope everyone ate buff food!",
                "A target that huge is impossible to miss! Let's farm that rare loot, {host}!"
            }
        },
        BossLow = new[] {
            "Boss is in its final phase! Unleash every ultimate skill now!", "It's staggering! One last push to clear this S-Rank quest!",
            "Don't let it recover—finish it and claim our SSR loot!", "Victory is right in our grasp, party! Give it everything!"
        },
        LowHp = new[] {
            "HP bar in the red! Falling back to chug a potion—cover me!", "Whoa, brutal crit! Almost got sent back to the respawn crystal!",
            "Critical HP! Regrouping before our formation breaks!", "Taking heavy damage—need a quick heal or breather!"
        },
        Revived = new[] {
            "Revival complete! All my gear is intact—what a relief!", "That was just my dramatic phase one! Round two starts now!",
            "Back on my feet! Guess our isekai protagonist plot armor held!", "Phew, I'm back! Thanks for not leaving me behind in the dungeon!"
        },
        Mine = new[] {
            "Gleaming ore vein spotted! Mining materials for legendary gear!", "Mining skill active—this otherworld ore is pure S-Rank quality!",
            "Clink, clank! More shiny minerals for the Guild vault!", "Great haul here! We'll be upgrading our armor in no time!"
        },
        Fish = new[] {
            "Shh... slow-life mode engaged. Waiting for an SSR fish bite!", "Dungeon fishing is peak adventurer relaxation.",
            "Ripples on the water—please be a legendary golden catch!", "Taking a break from Demon Lords to cast a peaceful line!"
        },
        Forage = new[] {
            "Fresh isekai ingredients right here! Straight into the cookpot!", "Wild herbs and berries—perfect for pre-boss buff dishes!",
            "Free dungeon foraging gets a 10/10 from my Appraisal skill!", "Stocking up the pantry! Tonight's campfire feast is gonna rock!"
        },
        Stack = new[] {
            "Loot quick-stacked into chests! Bags feel feather-light!", "Everything sorted neatly in the Guild storage!",
            "Clean inventory, plenty of room for more SSR drops!", "Bags cleared—true pro adventurer organization!"
        },
        Mount = new[] {
            "Mount summoned! Isekai cavalry ready to ride!", "Saddled up—way faster than trekking on foot!",
            "Full gallop across the caverns! Let's roll!", "Mounted and ready, {host}! Lead the charge!"
        },
        Hook = new[] {
            "Grappling across the chasm—watch this anime entrance!", "Whoosh! Hookshot away—see you on the other side!",
            "3D maneuver gear... er, hookshot engaged!", "Cleared the gap without a scratch—too easy!"
        },
        Farm = new[] {
            "Tending the Guild garden—fresh crops coming right up for {host}!",
            "Harvested the ripe plots and replanted fresh seeds right on schedule!",
            "Every plot watered and thriving! Slow-life farming at its finest!",
            "Bumper crop incoming—our base pantry will never run dry!"
        },
        Smelt = new[] {
            "Loaded raw ore into the furnace! Fresh ingots coming up soon!",
            "Kilns are blazing hot—S-Rank metal bars on the way!",
            "Collected finished ingots from the smelter and keeping the forge rolling!",
            "Base smithy running smoothly! Plenty of bars for our next gear upgrade!"
        },
        Cook = new[] {
            "Something smells amazing! Simmering a gourmet buff dish for {host}!",
            "Paired the freshest base ingredients into the cooking pot—chef mode ON!",
            "Plated hot meals straight from the pot! Saving extras in the food chest!",
            "Guild kitchen specialty coming right up—packed with top-tier stat buffs!"
        },
        Wood = new[] {
            "Pruning grown timber branches carefully—every mother stump stays 100% safe!",
            "Chop, chop! Fresh logs heading straight to the Table Saw and base chests!",
            "Base wood farm trimmed neatly! Unlimited planks for {host}'s next build!"
        },
        ReplyBoss = new[] {
            "Copy that, {peer}! Shield raised—let's win this raid!", "Right behind you, {peer}! Combo finisher ready!",
            "Got it, {peer}! Watch the telegraphs and take it down!"
        },
        ReplyCasual = new[] {
            new[] {
                "Count on my shield, {peer}!", "Solid call, {peer}—stay sharp!",
                "I've always got your back, {peer}!", "Glad you're in our party, {peer}!",
                "Well said, {peer}!", "Leading the way with you, {peer}!"
            },
            new[] {
                "Now you're speaking my language, {peer}!", "Right behind you, {peer}!",
                "Race you to the next EXP mob, {peer}!", "Haha, classic {peer}!",
                "Save a monster for me, {peer}!", "You've got me fired up, {peer}!"
            },
            new[] {
                "Acknowledged, {peer}. Calculations align.", "A sharp observation, {peer}.",
                "Heh, intriguing thought, {peer}.", "Logically sound, {peer}. Let us proceed.",
                "Noted in my grimoire, {peer}.", "Mind your mana reserves, {peer}."
            },
            new[] {
                "Haha, never change, {peer}!", "Save an SSR drop for me, {peer}!",
                "You read my mind, {peer}!", "Sounds super chill, {peer}—I'm in!",
                "My Appraisal agrees 100%, {peer}!", "Always a blast adventuring with you, {peer}!"
            }
        }
    };

    // ---- Japanese (日本語) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackJa = new BanterPack
    {
        Greet = new[] {
            new[] {
                "召喚完了！聖なる盾は勇者様 {host} のためにあります！", "盾騎士、参上です！{host}、今日のギルドのSランククエストは何ですか？",
                "防御バフは万全！前衛は私に任せて後ろに下がってください！", "異世界パーティー全員集合ですね！今日も無事で帰りましょう！"
            },
            new[] {
                "闘志が燃えてきたぜ！{host}、経験値稼ぎに突っ込もう！", "新必殺技を試す時が来た！魔王軍でも何でも来いよ、{host}！",
                "今日こそレベルアップだ！Sランクダンジョンを攻略するぞ！", "友情パワー全開！最初の魔物は俺に斬らせてくれよ、{host}！"
            },
            new[] {
                "魔眼、開眼……この洞窟の古代マナ反応、実に興味深いな、{host}。", "魔方陣の演算完了。{host} と共に未知の迷宮を解析しよう。",
                "MP満タンだ。今日はお気に入りのローブが汚れないことを祈るよ……", "古の叡智よ、我らに導きを。さあ、異世界の真理を探求しよう。"
            },
            new[] {
                "やあ {host}！今日も異世界スローライフでSSR宝箱を探そうよ！", "鑑定スキル発動！近くにSSRドロップの気配がするよ、{host}！",
                "弓も釣り竿も準備OK！探索のあとは焚き火で魚を焼こうぜ！", "地下の空気って涼しくていいね！勇者様 {host} の偵察は任せて！"
            }
        },
        StewardGuard = new[] {
            new[] {
                "拠点の警備は異常なし！勇者様 {host}、安心して遠征してきてください！",
                "牧場も畑もチェストも私の聖盾でお守りします。スライム一匹通しませんよ！",
                "炉の火加減も食料庫もバッチリです。いつでも温かい料理でお迎えしますね！"
            },
            new[] {
                "留守番も任せとけ！木材を切ってインゴットも山ほど精錬しとくぜ！",
                "拠点の畑を荒らす魔物が来たら、俺が一刀両断にしてやるよ！",
                "いつでも出撃OKだ！人手が欲しくなったらすぐ呼んでくれよな、{host}！"
            },
            new[] {
                "拠点の在庫管理と調理鍋の最適化……実に理にかなった魔道運営だな。",
                "静かな拠点で魔導書を読みつつ、炉と畑を見守るのも悪くない。",
                "完璧な兵站こそSランク攻略の礎だ。留守は任せておけ、{host}。"
            },
            new[] {
                "拠点で畑仕事や牧場のお世話とお料理！これぞ理想の異世界スローライフだね！",
                "水やりも鍋の煮込みも順調だよ！{host}、お腹を空かせて帰ってきてね！",
                "落ちていた素材も回収して整理完了！SSR食材のお土産待ってるよ！"
            }
        },
        Idle = new[] {
            new[] {
                "挑発スキルのクールタイム完了。いつでも {host} の盾になりますよ。", "異世界は何が潜んでいるか分かりません。私の盾の後ろを歩いてください。",
                "皆さん、非常食は足りていますか？空腹では戦えませんからね。", "聖盾を磨いておきました。ドラゴンの一撃でも受け止めてみせます！",
                "古代の罠がありそうですね……私が先に踏み抜いて確認しましょう、{host}。", "勇者様 {host} と歩いていると、士気バフがかかった気分になります。",
                "冒険者ギルドの警告通り、深層は危険です。死角に気をつけましょう。", "焦らず堅実な陣形を保つことこそ、全滅を防ぐ秘訣です。",
                "重い鎧ですが、仲間を守れるならこれほど誇らしい装備はありません。", "後方の警戒は済んでいます。奇襲は絶対に許しませんよ。",
                "遠くから地響きが聞こえませんか？念のため盾を構えておきます。", "疲れたら遠慮なく言ってください。私が寝ずの番を引き受けますよ。",
                "全員を五体満足でギルドへ連れ帰るのが、先輩タンクの使命です！", "足元が滑りやすいですね。転ばないよう気をつけて進みましょう。",
                "聖なる加護のバフはまだ十分残っています。先へ進みましょう、{host}！", "この世界に召喚されて、{host} のパーティーに入れて本当によかったです。"
            },
            new[] {
                "静かすぎるぞ！俺の闘気にビビって魔物が逃げたのか！？", "新しい必殺技の名前を考えたんだ……『蒼穹裂破斬』！どうだ {host}！？",
                "経験値バーが戦いを求めてうずいてるぜ！もっと奥へ行こう！", "素振りでウォーミングアップだ！いち、にっ——真空波動斬！",
                "あと少しでレベルアップなんだ！手強い魔物の群れよ来い！", "仲間の絆は修羅場でこそ輝くもんだろ！燃えてきたぜ！",
                "魔王軍の四天王とか出てこないかな？剣がうずいて仕方ない！", "次の部屋を俺一人で片付けたら、ギルド酒場で飯をおごってくれよ {host}！",
                "このブーツは前へ突っ込むためだけに作られてるんだ！", "Sランクの宝箱を最初に見つけた奴が今日のMVPだぞ！",
                "激戦のあとに食べるギルド飯は、普通の十倍はうまいよな！", "剣が共鳴してる……近くに中ボス級の強敵がいるに違いない！",
                "テンション上げていこうぜ！俺たちの冒険譚はここからが本番だ！", "いつかレイドボスを一撃でぶった斬ってやる、見てろよ！",
                "準備運動はバッチリだ！敵を見たら合図してくれよな、{host}！", "Sランククエスト？俺たち伝説のパーティーにかかれば楽勝さ！"
            },
            new[] {
                "フッ……我が魔眼が、この空間に微かな魔脈の歪みを捉えたぞ。", "術式の方程式は解けた。我々の生還率は42.7%上昇した計算だ。",
                "はあ……またお気に入りの賢者ローブに洞窟の埃がついてしまった。", "私が魔力構造を解析する前に、光る結晶を無闇に触らないでくれ。",
                "この深淵のマナ密度は異常だな……新魔法の実験にはうってつけだ。", "今日はMPの自然回復が妙に速い。古代遺跡の共鳴効果だろうか。",
                "この回廊を築いた古代文明は、高度な錬金術を有していたに違いない。", "拠点に戻ったら、今日の調査記録を魔導書に書き留めておかなければ。",
                "松明はMP消費ゼロで使える最優秀の光魔法だ。惜しまず設置しよう。", "今の反響音、召喚詠唱のように聞こえたが……ただの風か。コホン。",
                "統計的に見ても、密集陣形を維持すれば全滅リスクは激減する。", "マナポーションをもう少し調合しておくべきか……MP枯渇は恥だからな。",
                "無謀な突撃よりも、知識と準備が常に勝利をもたらすのだ。", "濃密な属性粒子を感知した。近くに呪われた遺物があるやもしれん。",
                "光るキノコを予告なく突くなよ？マナ吸収胞子を撒かれたら厄介だ。", "勇者様 {host} との旅は、魔道研究において計り知れない価値がある。"
            },
            new[] {
                "異世界スローライフ探索が一番だね！急がずのんびりお宝探ししよう。", "鑑定スキルが反応してる……この先にSSR級の宝箱がある予感！",
                "近くにレア魚が釣れる地底湖とかないかな？今夜のキャンプ飯にしたいな！", "矢の本数チェック完了！あとダンジョン三つ分は余裕で撃てるよ！",
                "洞窟の水滴の音って、なんだか癒やされるBGMみたいで好きだなあ。", "地下は無風だから弓の照準がブレなくて最高に撃ちやすいよ！",
                "あの鉱脈キラキラしてるね！鑑定によるとギルドで高値がつくやつだ！", "綺麗な池を見つけたら、真っ先に釣り糸を垂らしていいかな {host}？",
                "勇者様 {host} の周囲はしっかり見張ってるよ、奇襲はお断りだもんね！", "そろそろ焚き火で異世界グルメでも作らない？お腹も心も満たそうよ！",
                "柔らかい土の上なら魔物の足跡もくっきり見えるから追跡が楽ちんだね。", "次の敵を剣士より先に見つけたら、ギルドのパン賭けようぜ！",
                "この賑やかな異世界パーティーと旅してると、毎日が退屈しないよ！", "次の宝箱がハズレだったら、{host} のガチャ運のせいにするからね、あはは！",
                "涼しくて気持ちいいなあ。ここにハンモック吊るして昼寝したいよ。", "道端のベリーや薬草も拾っておこう！バフ料理の材料になるからね！"
            }
        },
        Hungry = new[] {
            "空腹ゲージが点滅中！キャンプ飯でバフを補充しよう！", "魔物の鳴き声よりお腹の音が大きいや……ちょっと食べてくる！",
            "異世界の冒険も腹が減っては戦えない！エネルギー補給だ！", "必殺技のスタミナ確保！サクッと栄養補給しますね！"
        },
        HungryEmpty = new[] {
            "携帯食料が空っぽです {host}！何かお裾分けしてもらえますか？", "空腹ゲージが真っ赤なのに食料ゼロ！誰かギルドパン持ってない？",
            "おやつ袋が空っぽだよ {host}……そろそろ魚でも釣って焼こうよ！", "このままじゃ飢餓デバフがついちゃう！一口だけでも恵んでくれー！"
        },
        Combat = new[] {
            new[] {
                "挑発スキル発動！魔物ども、俺の盾を見ろ！", "聖盾展開！勇者様 {host}、今が攻め時です！",
                "敵接近！私の後ろに下がってください、引き受けます！", "前線は死守する！一歩たりとも通さないぞ！"
            },
            new[] {
                "動く経験値を発見！俺の必殺剣を食らえ！", "俺の出番だな！全力で突撃するぜ！",
                "かかってこい魔物ども！一刀両断にしてやる！", "友情パワー炸裂！一気に蹴散らすぞ！"
            },
            new[] {
                "魔眼で敵を捕捉！我が破壊術式の餌食となれ！", "魔方陣展開完了！爆風の範囲から離れるのだ！",
                "深淵の魔力を解放する——くらえ！", "援護魔法を撃つぞ！前衛は任せた！"
            },
            new[] {
                "鑑定で弱点発見！先制の一矢を放つよ！", "射程内だ！矢の雨をお見舞いするぜ！",
                "敵が来たね！後方から華麗に狙撃してあげるよ！", "射線クリア！ど真ん中を射抜いてやる！"
            }
        },
        Swarm = new[] {
            "モンスターハウスだ！包囲される前に陣形を固めろ！", "大群が押し寄せてくる！孤立しないよう固まって戦おう！",
            "数が多すぎる！範囲スキルで一気に突破口を開くぞ！", "経験値の山だけど油断禁物だ！背中を預け合って耐えろ！"
        },
        Boss = new[] {
            new[] {
                "魔王級のボス出現！全員、私の聖なる盾の後ろへ！", "凄まじい威圧感だ！挑発でヘイトを固定します、{host}！",
                "これぞSランクの決戦！衝撃に備えてください！"
            },
            new[] {
                "ついに強敵のお出ましだ！少年魂が燃え上がるぜ、突撃！", "ボス戦だ！熱いBGMを鳴らしてぶっ倒してやろうぜ！",
                "俺たちの絆を見せる時だ！必殺技をぶち込んでやる！"
            },
            new[] {
                "規格外の魔力反応！魔眼が広範囲攻撃を予知している、回避に専念しろ！", "古代の災厄級エンティティを確認！予兆を見逃すな！",
                "Sランクの標的だ！全MPを注ぎ込んで決着をつける！"
            },
            new[] {
                "うわっ、デカい！鑑定スキルいわくSSRドロップ確定だよこれ！", "ボス戦開始！私は安全圏から狙撃するね、料理バフは食べた？",
                "あんな巨体なら外しようがないね！レア素材を狩りに行こう、{host}！"
            }
        },
        BossLow = new[] {
            "ボスは最終フェーズだ！全員、奥義で畳みかけろ！", "体勢が崩れたぞ！Sランククエスト達成まであと一押しだ！",
            "回復させるな！このままSSRドロップを勝ち取るぞ！", "勝利は目の前だ！パーティー全員の総力で行こう！"
        },
        LowHp = new[] {
            "HPゲージが真っ赤だ！ポーション飲むから少し援護してくれ！", "ぐっ、痛いクリティカル！危うく拠点送りにされるところだった！",
            "瀕死状態だ！一度下がって態勢を立て直そう！", "大ダメージを受けた！少しだけ回復の時間をくれ！"
        },
        Revived = new[] {
            "蘇生完了！装備も全部無事だ、ほっとしたよ！", "今のは主人公のピンチ演出さ！第二ラウンドは本気で行くぜ！",
            "九死に一生を得たな！異世界の加護はまだ尽きていないようだ！", "復活したぞ！ダンジョンに置き去りにしないでくれてありがとう！"
        },
        Mine = new[] {
            "黄金に輝く鉱脈を発見！伝説装備の素材を掘り出すぞ！", "採掘スキル発動！この異世界鉱石、Sランクの純度だ！",
            "カン、カン！ギルド倉庫がまた潤うね！", "ザクザク掘れるぞ！これで全員の装備を強化できそうだ！"
        },
        Fish = new[] {
            "しーっ……スローライフモード発動中。SSRの魚よ食いつけ！", "ダンジョンでの釣りこそ、冒険者最高の癒やしだね。",
            "水面が揺れた！伝説の黄金魚が来ますように！", "魔王討伐の合間に糸を垂らすのも乙なもんだね！"
        },
        Forage = new[] {
            "新鮮な異世界食材をゲット！今夜の鍋に入れよう！", "薬草とベリーがたっぷり！ボス戦前のバフ料理に最高だね！",
            "タダで採れる食材は鑑定スキルも満点評価だよ！", "食料ストック増加！今夜のキャンプ飯は豪華になりそうだ！"
        },
        Stack = new[] {
            "宝箱に一括収納完了！バッグが羽みたいに軽いよ！", "ギルドの保管箱へ綺麗に整理整頓しました！",
            "インベントリすっきり！SSRドロップが入る空きもバッチリ！", "荷物整理完了！一流の冒険者はバッグ管理も完璧なのさ！"
        },
        Mount = new[] {
            "騎獣召喚！異世界騎兵隊、出撃します！", "騎乗すると移動が段違いに速いな！一気に駆け抜けよう！",
            "颯爽と洞窟を疾走！歩くよりずっと楽ちんだね！", "騎乗準備完了です、{host}！先導をお願いします！"
        },
        Hook = new[] {
            "フックショットで谷を越えるぜ！華麗な登場を見てくれ！", "シュッ！先に向こう岸へ渡るよ、みんなも続いて！",
            "立体機動……じゃなかった、フックショット発射！", "塵ひとつ付けずに飛び越えたぞ、余裕だね！"
        },
        Farm = new[] {
            "拠点の畑をお手入れ中！新鮮な作物を {host} のために育てるよ！",
            "収穫してすぐ種まき完了！スローライフ農園は順調そのものだね！",
            "水やりバッチリ！今年もSSR級の豊作間違いなし！"
        },
        Smelt = new[] {
            "溶鉱炉に鉱石を投入完了！インゴットが焼き上がるのが楽しみだ！",
            "炉の火力よし！Sランク装備用の金属インゴットを回収したぞ！",
            "精錬作業はお任せあれ！拠点の鍛冶場がフル稼働中だ！"
        },
        Cook = new[] {
            "鍋からいい香り！{host} のための特製バフ料理を煮込んでるよ！",
            "厳選した食材を鍋に投入！異世界シェフの腕の見せ所だね！",
            "ほかほかの料理が完成！余った分は食料チェストにしまっておくね！"
        },
        Wood = new[] {
            "拠点の木材農園をお手入れ中！親株は残して伸びた枝だけ伐採するよ！",
            "新鮮な丸太を回収完了！製材機とチェストに運んでおくね、{host}！"
        },
        ReplyBoss = new[] {
            "了解 {peer}！盾を構えて共闘するぞ！", "任せて {peer}！連携奥義を決めようぜ！",
            "分かった {peer}！攻撃を見極めて一気に叩こう！"
        },
        ReplyCasual = new[] {
            new[] {
                "私の盾に任せてください、{peer}！", "良い判断です、{peer}。",
                "いつでも背中を守りますよ、{peer}！", "{peer} が仲間で心強いです！",
                "さすがですね、{peer}！", "その調子で行きましょう、{peer}！"
            },
            new[] {
                "いいこと言うな、{peer}！", "すぐ後ろから追いかけるぜ、{peer}！",
                "次の経験値まで競争だ、{peer}！", "ハハッ、{peer} らしいな！",
                "俺の分の魔物も残しておけよ、{peer}！", "燃えてきたぜ、{peer}！"
            },
            new[] {
                "了解した、{peer}。計算通りだ。", "鋭い洞察だな、{peer}。",
                "フッ、面白い視点だぞ、{peer}。", "論理的に正しいな、{peer}。進もう。",
                "魔導書に記しておこう、{peer}。", "MP残量には気をつけろよ、{peer}。"
            },
            new[] {
                "あはは、さすが {peer} だね！", "SSRが出たら分けてよね、{peer}！",
                "気が合うなあ、{peer}！", "それ最高にチルだね、{peer}！",
                "俺の鑑定でも100点満点だよ、{peer}！", "{peer} と一緒だと毎回楽しいよ！"
            }
        }
    };

    // ---- Korean (한국어) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackKo = new BanterPack
    {
        Greet = new[] {
            new[] {
                "소환 완료! 성스러운 방패로 용사님 {host}을(를) 지켜드리겠습니다!", "방패 기사 합류했습니다! {host}, 오늘 길드 S랭크 퀘스트는 뭔가요?",
                "방어 버프 100% 완료! 전열은 저에게 맡기고 뒤로 서세요!", "이세계 파티 전원 집결이네요! 오늘도 무사히 귀환합시다!"
            },
            new[] {
                "투지가 불타오른다! {host}, 경험치 파밍하러 돌격하자!", "새 필살기 쓸 시간이야! 마왕군이든 뭐든 덤비라 그래, {host}!",
                "오늘 무조건 레벨업한다! S랭크 던전 깨부수러 가자!", "우정의 힘 풀충전! 첫 번째 몬스터는 내 차지야, {host}!"
            },
            new[] {
                "마안 개방... 이 동굴의 고대 마나 파동, 아주 흥미롭군 {host}.", "마법진 연산 완료. {host}와(과) 함께 이 미궁을 분석하지.",
                "마나 풀충전! 부디 오늘만큼은 내 현자 로브에 진흙이 안 묻기를...", "고대의 지혜여, 우리를 인도하라. 이세계의 비밀을 파헤쳐 보자고."
            },
            new[] {
                "안녕 {host}! 오늘도 이세계 슬로우 라이프로 SSR 상자 찾아볼까?", "감정 스킬 발동! 근처에서 SSR 드롭 기운이 느껴져요, {host}!",
                "활도 낚싯대도 준비 끝! 던전 돌고 모닥불에 생선 구워 먹자!", "동굴 바람 시원하네! 용사님 {host}의 정찰은 저한테 맡기세요!"
            }
        },
        StewardGuard = new[] {
            new[] {
                "거점 경비 이상 무! 용사님 {host}, 안심하고 던전 다녀오세요!",
                "목장과 밭, 보관함 모두 제 성스러운 방패가 완벽히 지키고 있습니다!",
                "용광로도 요리 솥도 순조롭습니다. 따뜻한 요리를 준비해 둘게요!"
            },
            new[] {
                "거점 수비도 내게 맡겨! 목재도 베고 주괴도 잔뜩 뽑아둘게, {host}!",
                "우리 텃밭 건드리는 몬스터가 오면 단칼에 날려버리겠어!",
                "언제든 출격 준비 완료야! 필요하면 바로 파티로 불러줘, {host}!"
            },
            new[] {
                "거점 물자 정리와 요리 솥 가동... 실로 효율적인 마도 병참이로군.",
                "조용한 거점에서 마도서를 읽으며 화로와 농장을 돌보는 것도 나쁘지 않군.",
                "완벽한 보급 기지야말로 S랭크 원정의 핵심이지. 맡겨두게, {host}."
            },
            new[] {
                "거점에서 텃밭과 목장 가꾸고 요리하기! 진정한 이세계 슬로우 라이프네!",
                "물 주기도 전골 끓이기도 완벽해! {host}, 배고플 때 언제든 돌아와!",
                "바닥에 떨어진 전리품까지 상자에 깔끔하게 정리 끝!"
            }
        },
        Idle = new[] {
            new[] {
                "도발 스킬 쿨타임 완료! 언제든 {host} 대신 맞아드릴 준비 됐습니다.", "이세계는 늘 위험이 도사리고 있으니 제 방패 뒤를 지켜주세요.",
                "파티원 여러분, 비상식량은 충분한가요? 배고프면 싸우질 못합니다.", "성스러운 방패를 반짝이게 닦아뒀습니다. 드래곤 일격도 끄떡없어요!",
                "고대 함정이 의심되면 제가 먼저 밟고 지나가겠습니다, {host}.", "용사님 {host} 곁을 걷고 있으면 사기 버프를 받는 기분이에요!",
                "모험가 길드 경고대로 심층은 위험합니다. 어두운 구석을 경계하세요.", "침착한 진형 유지야말로 파티 전멸을 막는 비결입니다.",
                "무거운 갑옷이지만 동료들을 지킬 수 있다면 기꺼이 짊어지겠습니다.", "후방 경계 이상 무! 기습은 절대 허락하지 않겠습니다.",
                "저 멀리 울리는 소리 들리시나요? 혹시 모르니 방패를 들어두죠.", "피곤하면 언제든 말씀하세요. 제가 불침번을 서 드리겠습니다.",
                "전원을 무사히 길드로 데려가는 게 선배 탱커의 사명입니다!", "바닥이 좀 미끄럽네요. 발 헛디디지 않게 조심하세요.",
                "성스러운 보호막 버프가 넉넉히 남았습니다. 계속 전진하죠, {host}!", "이세계에 소환되어 {host} 파티와 함께 모험하게 되어 정말 영광입니다."
            },
            new[] {
                "너무 조용한데?! 내 투기에 쫄아서 몬스터들이 다 도망간 건가?!", "새 필살기 이름 지었어... '창공열파참'! 멋지지 않아, {host}?!",
                "경험치 바가 전투를 원하고 있어! 더 깊은 던전으로 들어가자!", "검술 워밍업 중! 하나, 둘—진공파동참!",
                "조금만 더 잡으면 레벨업이야! 센 놈들 좀 몰려와라!", "우정의 힘은 치열한 전장 한복판에서 증명되는 법이지!",
                "마왕군 사천왕 같은 놈 안 나오나? 검이 근질거려 죽겠네!", "다음 방을 내가 혼자 쓸어버리면 길드 주점에서 한턱 쏴, {host}!",
                "이 부츠는 오직 정면 돌파를 위해 태어난 녀석이라고!", "S랭크 보물상자 먼저 찾는 사람이 오늘의 MVP다!",
                "격전 뒤에 먹는 길드 스튜는 평소보다 열 배는 맛있지!", "검이 떨리고 있어... 분명 근처에 중간 보스급 강적이 있다!",
                "텐션 끌어올려, 파티원들! 우리 전설은 이제 시작이야!", "언젠가 레이드 보스를 일격에 베어버리고 말겠어, 두고 봐!",
                "몸 풀기 끝! 적 발견하면 바로 신호 줘, {host}!", "S랭크 퀘스트? 우리 전설의 파티에겐 식은 죽 먹기지!"
            },
            new[] {
                "훗... 나의 마안이 이 공간의 미세한 마맥 균열을 포착했다.", "술식 방정식 계산 끝. 우리 파티의 생존 확률이 42.7% 상승했군.",
                "하아... 아끼는 현자 로브에 또 동굴 먼지가 내려앉았어.", "내가 마력 구조를 분석하기 전에 빛나는 수정을 함부로 만지지 마라.",
                "이 심연의 마나 농도는 실로 경이롭군... 신마법 실험에 제격이야.", "오늘따라 마나 회복 속도가 유독 빠르군. 고대 유적의 공명 현상인가?",
                "이 회랑을 건설한 고대 문명은 필시 고위 연금술에 통달했을 거다.", "거점으로 돌아가면 오늘의 탐사 기록을 마도서에 정리해 둬야겠어.",
                "횃불은 마나 소모 0으로 쓰는 최고의 빛 마법이지. 넉넉히 꽂아두자고.", "방금 메아리, 소환 주문처럼 들렸는데... 그냥 동굴 바람이었군. 흠흠.",
                "통계적으로 밀집 진형을 유지하면 전멸 위험이 크게 줄어든다.", "마나 포션을 좀 더 제조해 둬야 하나... 전투 중 마나 고갈은 수치니까.",
                "무모한 돌진보다 지식과 철저한 준비가 언제나 승리하는 법이다.", "짙은 속성 입자가 감지된다. 근처에 저주받은 유물이 있을지도 몰라.",
                "빛나는 버섯을 예고 없이 찌르지 마라! 마나 흡수 포자가 퍼지면 곤란해.", "용사님 {host}와의 여정은 마도 연구에 있어 값진 데이터입니다."
            },
            new[] {
                "이세계 슬로우 라이프 탐험이 최고지! 급할 거 없이 여유롭게 파밍하자고.", "감정 스킬이 반응하고 있어... 분명 근처에 SSR 보물상자가 있다!",
                "근처에 희귀 물고기 잡히는 지하 연못 없나? 오늘 밤 캠프 요리로 딱인데!", "화살 개수 두 번 확인 완료! 던전 세 개는 더 털고도 남겠어!",
                "동굴 물방울 떨어지는 소리, 왠지 힐링되는 이세계 BGM 같아서 좋아.", "지하는 바람이 안 불어서 활 조준이 칼같이 들어가네, 완전 편해!",
                "저 반짝이는 광맥 보여? 감정해 보니 길드에서 비싸게 쳐줄 물건이야!", "예쁜 지하 호수 보이면 바로 낚싯대 던져도 되지, {host}?",
                "용사님 {host} 주변 그림자는 제가 잘 감시하고 있어요, 걱정 마세요!", "슬슬 모닥불 피우고 이세계 미식 타임 어때? 맛있는 건 못 참지!",
                "부드러운 흙바닥이라 몬스터 발자국이 선명하네, 추적하기 딱 좋아.", "다음 몬스터를 검사보다 내가 먼저 찾으면 길드 빵 내기할래?",
                "이 유쾌한 이세계 파티랑 여행하면 지루할 틈이 없어!", "다음 상자에서 꽝 나오면 {host} 가챠 운 탓으로 돌릴 거야, 하하!",
                "공기 시원해서 좋네. 여기 해먹 매달고 낮잠 자면 꿀맛이겠다.", "지나가다 보이는 베리랑 약초도 챙기자! 버프 요리 재료로 최고거든!"
            }
        },
        Hungry = new[] {
            "허기 게이지 깜빡인다! 모닥불 버프 음식 좀 먹고 가자!", "몬스터 울음소리보다 내 꼬르륵 소리가 더 크네... 간식 타임!",
            "이세계 모험도 금강산도 식후경! 에너지 충전 좀 할게요!", "필살기 쓸 스태미나 채워야지! 얼른 한 입 먹고 출발하자!"
        },
        HungryEmpty = new[] {
            "식량 주머니가 텅 비었어요, {host}! 혹시 남는 음식 있나요?", "허기 게이지가 빨간불인데 음식이 0개야! 길드 빵 남는 분?",
            "간식 주머니가 바싹 말랐어요, {host}... 생선이라도 낚아 구워 먹자!", "이러다 굶주림 디버프 걸리겠어! 한 입만 나눠줄 사람?"
        },
        Combat = new[] {
            new[] {
                "도발 스킬 발동! 몬스터 놈들, 내 방패를 봐라!", "성스러운 방패 전개! 용사님 {host}, 지금 공격하세요!",
                "적 출현! 제 등 뒤로 숨으세요, 제가 버텨내겠습니다!", "전열 사수! 단 한 놈도 지나가지 못한다!"
            },
            new[] {
                "걸어 다니는 경험치 발견! 내 필살검을 받아라!", "내 차례다! 전속력으로 돌격!",
                "덤벼라 몬스터들! 단칼에 베어주마!", "우정의 힘 폭발! 싹 다 쓸어버리자!"
            },
            new[] {
                "마안으로 적 포착! 파괴 술식의 맛을 보아라!", "마법진 전개 완료! 폭발 반경에서 물러나라!",
                "심연의 마력을 해방한다—받아라!", "지원 마법 발사! 전열은 맡겨두지!"
            },
            new[] {
                "감정으로 약점 포착! 선제 사격 들어갑니다!", "사거리 진입! 화살 세례 나간다!",
                "적 발견! 후방에서 깔끔하게 저격해 줄게!", "사선 확보! 정중앙에 꽂아주마!"
            }
        },
        Swarm = new[] {
            "몬스터 하우스다! 포위되기 전에 파티 진형 좁혀!", "떼거리로 몰려온다! 흩어지지 말고 뭉쳐서 싸우자!",
            "수가 너무 많아! 광역 스킬로 돌파구부터 뚫어!", "경험치 노다지긴 한데 구석에 몰리면 끝장이야, 정신 바짝 차려!"
        },
        Boss = new[] {
            new[] {
                "마왕급 보스 출현! 전원 제 성스러운 방패 뒤로 집결!", "엄청난 보스 오라야! 도발로 어그로를 고정하겠습니다, {host}!",
                "진짜 S랭크 결전이다! 충격에 대비하세요!"
            },
            new[] {
                "드디어 제대로 된 보스 강적 등장! 소년 혼이 불타오른다, 돌격!", "보스전이다! BGM 틀고 화끈하게 쓰러뜨리자고!",
                "우리 파티의 유대를 보여줄 때다! 필살기를 받아라, 보스!"
            },
            new[] {
                "규격 외의 마나 파동! 마안이 광역기를 경고한다, 회피에 집중해!", "고대 재앙급 개체 감지! 공격 전조를 놓치지 마라!",
                "S랭크 표적이다! 남은 마나를 전부 쏟아부어 끝장내지!"
            },
            new[] {
                "우와, 엄청 크네! 감정 스킬 피셜 SSR 드롭 확정 보스야!", "보스전 개시! 난 안전거리에서 지원 사격할게, 버프 요리는 다 먹었지?",
                "저렇게 크면 눈 감고 쏴도 맞겠다! 레어 전리품 챙기러 가자, {host}!"
            }
        },
        BossLow = new[] {
            "보스 마지막 페이즈다! 전원 궁극기로 마무리하자!", "비틀거리고 있어! S랭크 퀘스트 클리어까지 한 걸음 남았다!",
            "회복할 틈 주지 마! 끝장내고 SSR 전리품 챙기자!", "승리가 코앞이야! 파티 전원 총공격!"
        },
        LowHp = new[] {
            "HP 바가 빨간불이야! 포션 마실 동안 잠깐만 엄호해 줘!", "으악, 치명타 제대로 맞았네! 하마터면 거점 사출될 뻔!",
            "체력 위급! 진형 무너지기 전에 잠깐 뒤로 빠질게!", "큰 피해 입었어! 잠깐 숨 돌릴 시간만 줘!"
        },
        Revived = new[] {
            "부활 완료! 장비도 하나도 안 잃어버렸어, 다행이다!", "방금 건 주인공 위기 연출이었어! 2라운드는 진짜 실력 보여준다!",
            "구사일생! 이세계 보정이 아직 살아있나 보네!", "다시 일어섰다! 던전에 버리고 가지 않아 줘서 고마워!"
        },
        Mine = new[] {
            "황금빛 광맥 발견! 전설 장비 재료 캐가자!", "채광 스킬 가동! 이 이세계 광석, 순도가 S랭크급인데!",
            "탕, 탕! 길드 창고가 또 두둑해지겠어!", "시원하게 캐지네! 이 정도면 전원 갑옷 업그레이드 각이다!"
        },
        Fish = new[] {
            "쉿... 슬로우 라이프 모드 가동 중. SSR 물고기야 물어라!", "던전 낚시야말로 모험가 최고의 힐링이지.",
            "수면이 흔들렸어! 전설의 황금 물고기 나오게 해주세요!", "마왕 토벌 잠시 잊고 낚싯대 드리우니 세상 평화롭네!"
        },
        Forage = new[] {
            "신선한 이세계 식재료 확보! 오늘 밤 전골에 넣자!", "약초랑 베리가 잔뜩이네! 보스전 버프 요리 재료로 딱이야!",
            "공짜 던전 채집은 내 감정 스킬도 10점 만점이지!", "식량 창고 채워진다! 오늘 캠프 만찬 기대해도 좋아!"
        },
        Stack = new[] {
            "상자에 일괄 정리 완료! 가방이 깃털처럼 가벼워!", "길드 보관함에 깔끔하게 분류해 뒀습니다!",
            "인벤토리 쾌적! SSR 전리품 담을 공간 넉넉해!", "가방 정리 끝! 프로 모험가는 인벤 관리부터 다르지!"
        },
        Mount = new[] {
            "탈것 소환! 이세계 기마대 출격합니다!", "올라타니까 이동 속도가 차원이 다르네! 달려보자!",
            "동굴을 질주하는 기분 최고야! 걷는 것보다 백 배 편해!", "기승 완료했습니다, {host}! 앞장서 주세요!"
        },
        Hook = new[] {
            "갈고리로 절벽 돌파! 화려한 등장을 보라고!", "휙! 먼저 건너갈게, 다들 얼른 따라와!",
            "입체기동... 아니, 갈고리 샷 발사!", "먼지 하나 안 묻히고 건넜지, 너무 쉽네!"
        },
        Farm = new[] {
            "거점 텃밭 관리 중! {host}을(를) 위해 싱싱한 작물을 키우고 있어요!",
            "수확하고 새 씨앗 파종까지 완료! 농장이 아주 풍년이네!",
            "물 주기 완료! 이번 수확물도 SSR급 품질 보장이야!"
        },
        Smelt = new[] {
            "용광로에 광석 투입 완료! 곧 따끈따끈한 주괴가 나올 거야!",
            "화로 화력 최고! S랭크 장비용 금속 주괴 회수 완료!",
            "제련 작업은 맡겨만 줘! 거점 대장간 풀가동 중!"
        },
        Cook = new[] {
            "요리 솥에서 맛있는 냄새가 솔솔! {host}을(를) 위한 특제 버프 요리 중!",
            "엄선한 식재료를 솥에 쏙! 이세계 셰프의 솜씨를 기대하라고!",
            "갓 만든 따끈한 요리 완성! 여분은 식량 상자에 넣어둘게!"
        },
        Wood = new[] {
            "거점 나무 농장 손질 중! 어미 그루터기는 안전하게 두고 자란 가지만 벨게요!",
            "통나무 수확 완료! 제재소랑 보관함으로 바로 옮겨둘게, {host}!"
        },
        ReplyBoss = new[] {
            "알겠어 {peer}! 방패 들고 함께 싸우자!", "맡겨둬 {peer}! 연계 필살기로 끝장내자고!",
            "확인 {peer}! 패턴 피하면서 화력 집중하자!"
        },
        ReplyCasual = new[] {
            new[] {
                "제 방패를 믿으세요, {peer}!", "좋은 판단입니다, {peer}.",
                "언제든 등 뒤를 지켜드릴게요, {peer}!", "{peer}가 함께라 든든합니다!",
                "역시 멋지네요, {peer}!", "이 페이스 그대로 갑시다, {peer}!"
            },
            new[] {
                "아주 마음에 드는 말이야, {peer}!", "바로 뒤따라갈게, {peer}!",
                "다음 경험치까지 경주할래, {peer}?", "하하, 역시 {peer}답네!",
                "내 몫 몬스터도 남겨놔, {peer}!", "완전 불타오르는데, {peer}!"
            },
            new[] {
                "확인했다, {peer}. 계산과 일치해.", "예리한 통찰이군, {peer}.",
                "훗, 흥미로운 발상이야, {peer}.", "논리적으로 타당해, {peer}. 전진하지.",
                "마도서에 기록해 두겠어, {peer}.", "마나 잔량 관리 잊지 마, {peer}."
            },
            new[] {
                "하하, 역시 {peer}야!", "SSR 나오면 내 것도 챙겨줘, {peer}!",
                "마음이 딱 통했네, {peer}!", "완전 여유롭고 좋은데, {peer}!",
                "내 감정 스킬도 100점 줬어, {peer}!", "{peer}랑 다니면 매번 재밌어!"
            }
        }
    };

    // ---- Simplified Chinese (简体中文) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackZhCn = new BanterPack
    {
        Greet = new[] {
            new[] {
                "异世界召唤完成！圣盾随时准备守护勇者大人 {host}！", "盾骑士报到！{host}，今天冒险者公会有什么S级委托？",
                "防御增益已拉满！前排交给我，大家安心躲在我身后吧！", "异世界小队全员集结！今天也要平安满载而归！"
            },
            new[] {
                "斗志熊熊燃烧起来了！{host}，带我们去刷经验值吧！", "终于能测试我的新必杀技了！魔王军尽管放马过来，{host}！",
                "今天一定要疯狂升级！S级地下城我们来征服了！", "羁绊之力满格！第一只魔物让我来开刃吧，{host}！"
            },
            new[] {
                "魔眼已开启……这座洞窟的古代魔力脉动真是耐人寻味，{host}。", "魔法阵演算完毕，我已准备好与 {host} 一同解析这座迷宫。",
                "魔力槽已满！只希望今天我的贤者长袍别沾上泥巴……", "聆听古贤者的低语吧，让我们去揭开异世界的奥秘。"
            },
            new[] {
                "嗨 {host}！今天也来享受异世界慢生活，顺便找找SSR宝箱吧！", "鉴定技能启动！我闻到了附近SSR稀有掉落的味道，{host}！",
                "长弓和钓竿都备好了！刷完洞窟就生起篝火烤鱼吧！", "地下空气真凉爽！勇者大人 {host} 的侦察任务交给我啦！"
            }
        },
        StewardGuard = new[] {
            new[] {
                "基地防线一切正常！勇者大人 {host} 尽管放心去探索地下城吧！",
                "牧场、菜地和储物箱都在圣盾守护之下，连只史莱姆都别想溜进来！",
                "熔炉和炖锅都在顺利运转，回来就有热腾腾的增益料理吃哦！"
            },
            new[] {
                "看家护院也包在我身上！砍好木材再炼一大堆锭块等 {host} 回来！",
                "哪个魔物敢来踩咱们的菜地，看我一刀把它劈飞！",
                "基地杂活全搞定了！随时听候 {host} 召唤出征！"
            },
            new[] {
                "统筹基地仓储、牧场与烹饪锅炉……真是赏心悦目的魔导后勤学。",
                "在安静的基地里边翻阅魔导书边照看炉火，倒也十分惬意。",
                "稳固的后方基地才是攻略S级迷宫的基石，放心交给我吧，{host}。"
            },
            new[] {
                "在基地种菜、照顾牧场、炖汤的异世界慢生活，简直太幸福啦！",
                "浇完水又看好了汤锅！{host} 刷完怪记得早点回来开饭哦！",
                "掉落物也全都捡回箱子分类好啦！下次带点SSR食材回来加餐吧！"
            }
        },
        Idle = new[] {
            new[] {
                "嘲讽技能冷却完毕，随时替 {host} 扛下所有伤害！", "异世界危机四伏，请务必紧跟在我的圣盾后方。",
                "大家检查一下口粮够不够？饿着肚子可打不赢魔王哦。", "圣盾刚擦得锃亮，哪怕巨龙拍过来也纹丝不动！",
                "前面看着像有古代陷阱，让我走最前面替 {host} 探路吧。", "跟在勇者大人 {host} 身边，感觉自带士气光环呢！",
                "冒险者公会提醒过深层容易遭伏击，留意暗处角落。", "稳扎稳打的阵型才是小队零阵亡的秘诀。",
                "重甲虽然沉，但只要能护住队友就值回每一分重量。", "后方警戒无异常，绝不让任何魔物偷袭得手。",
                "听到远处的低鸣了吗？我先举起盾牌以防万一。", "累了随时说一声，我来守夜让大家安心恢复体力。",
                "把全员完好无损带回公会，就是盾职前辈的铁则！", "地面有点滑，大家注意脚下别踩空了。",
                "神圣护盾增益还很充足，可以继续深入探索，{host}！", "能被召唤到这个世界和 {host} 组队冒险，真是太好了。"
            },
            new[] {
                "太安静了！难道魔物都被我的斗气吓跑了吗？！", "刚给新必杀技起了个名字——『苍穹裂空斩』！帅不帅 {host}？！",
                "我的经验条已经按捺不住了！快去更深层大干一场吧！", "热身挥剑中！一、二——真空波动斩！",
                "再打一场就能升级了！来一群强敌让我过过瘾吧！", "友情与羁绊就是要到激战正酣时才能闪耀光芒啊！",
                "什么时候能撞见魔王军四天王？我的剑都快按不住了！", "要是下个房间我单刷通关，回公会酒馆你请客哦 {host}！",
                "这双战靴生来就是为了直线冲锋陷阵的！", "谁先发现S级宝箱，谁就是今天的最佳主角！",
                "激战之后在公会吃炖肉，味道绝对翻十倍！", "剑身在微微共鸣……前面肯定藏着精英怪或小Boss！",
                "保持高昂斗志，伙伴们！我们的热血主题曲已经响起来了！", "总有一天我要一刀秒杀团队Boss，等着瞧吧！",
                "热身完毕！看到敌人随时发信号，{host}！", "S级委托？对我们这支传说级小队来说小菜一碟！"
            },
            new[] {
                "哼……我的魔眼察觉到了此地微妙的魔脉裂隙。", "术式方程已解算完毕，小队生还率提升了42.7%。",
                "唉……洞窟灰尘又落在我最爱的贤者长袍上了。", "在我解析魔力回路之前，请不要随意触碰发光水晶。",
                "这里的深渊魔力浓度相当罕见，极适合测试新法术。", "今天的魔力自然回复格外流畅，莫非是古代遗迹的共鸣？",
                "建造这条走廊的失落文明，必然精通高阶炼金术。", "回基地后记得提醒我把今天的探索数据录入魔导书。",
                "火把是零耗蓝的最强光系魔法，大家多插几根吧。", "刚才那声回响听着像召唤咏唱……哦，原来是风声。咳咳。",
                "从统计学角度看，保持紧密阵型能大幅降低团灭概率。", "要不要再炼制几瓶回蓝药水？打到一半没蓝可太丢人了。",
                "知识与周密准备永远胜过盲目蛮干。", "感知到浓郁的元素微粒，附近或许藏有被诅咒的遗物。",
                "别毫无预警去戳发光蘑菇，当心喷出吸蓝孢子！", "与勇者大人 {host} 同行，为我的魔导研究提供了无价素材。"
            },
            new[] {
                "异世界慢生活探索最舒服了，不赶时间，边逛边捡宝！", "鉴定技能有反应了……这附近绝对藏着SSR级宝箱！",
                "附近有没有藏着稀有鱼的地下湖？今晚篝火正好加菜！", "箭矢数了两遍，够再刷三个地下城还有余！",
                "听着洞窟里的水滴声，像极了治愈系异世界BGM呢。", "地下没有乱风，拉弓瞄准稳得不行，太省心啦！",
                "瞧那闪闪发亮的矿脉！鉴定显示拿回公会能卖个大价钱！", "要是撞见漂亮的地下湖，我可要立刻甩竿钓鱼啦 {host}！",
                "正帮勇者大人 {host} 盯着暗影角落呢，偷袭休想得逞！", "要不要找个空地生篝火做顿异世界美食？干饭最重要嘛！",
                "松软泥地上的魔物脚印一目了然，追踪轻松得很。", "赌一块公会面包，我绝对能比剑士先发现下一只怪！",
                "和这群欢乐的异世界队友一起冒险，永远不会无聊！", "要是下个箱子开出保底垃圾，我就怪 {host} 的抽卡手气，哈哈！",
                "洞里凉风习习，真想在这儿拴张吊床睡个午觉。", "路过浆果和草药别忘了顺手摘，做增益料理超好用！"
            }
        },
        Hungry = new[] {
            "饥饿值在闪红了！先吃口篝火增益料理补充体力！", "肚子叫得比史莱姆还响，赶紧垫垫肚子！",
            "异世界冒险也要先填饱肚子！补充能量中！", "吃点干粮回回体力，不然等会儿放不出必杀技啦！"
        },
        HungryEmpty = new[] {
            "背包里一点食物都没了，{host}！能分我一口吗？", "饥饿值见底但口粮归零！谁身上还有公会面包？",
            "零食袋彻底空了，{host}……咱们赶紧去钓鱼烤着吃吧！", "再不吃东西就要挂饥饿减益啦，求投喂一口！"
        },
        Combat = new[] {
            new[] {
                "嘲讽技能发动！魔物们都冲我的盾牌来！", "圣盾已架好！勇者大人 {host}，请放心输出！",
                "前方遇敌！躲我身后，伤害全由我扛！", "防线绝不后退半步！尽管攻过来吧！"
            },
            new[] {
                "行走的经验值送上门了！吃我必杀一斩！", "轮到我登场了！全速冲锋！",
                "放马过来吧魔物们！一刀清场！", "羁绊之力爆发！一口气解决它们！"
            },
            new[] {
                "魔眼已锁定敌方！见识我的毁灭术式吧！", "魔法阵构筑完毕！请避开爆炸范围！",
                "释放深渊魔力——接招吧！", "奥术火力支援来了！前排交给你们！"
            },
            new[] {
                "鉴定出弱点了！先手一箭招呼过去！", "进入射程！箭雨齐发！",
                "有怪靠近！后排精准狙击交给我！", "射界清晰！正中靶心！"
            }
        },
        Swarm = new[] {
            "糟了，是怪物房！被包围前快收紧小队阵型！", "一大波魔物涌过来了！千万别落单，背靠背迎战！",
            "数量太多了！快放范围技能清出一条生路！", "虽然经验值爆棚，但别被逼进死角啊大家！"
        },
        Boss = new[] {
            new[] {
                "魔王级Boss现身！全员退到我的圣盾后面！", "压迫感好强！我用嘲讽拉稳仇恨，{host} 趁机进攻！",
                "真正的S级决战来了！做好抗冲击准备！"
            },
            new[] {
                "终于等到Boss级强敌了！热血沸腾起来了，冲啊！", "Boss战开启！放起热血BGM干翻它吧！",
                "展现我们小队羁绊的时刻到了！吃我终极奥义吧Boss！"
            },
            new[] {
                "规格外的魔力波动！魔眼预警有大范围攻击，注意走位！", "侦测到古代灾厄级存在！紧盯它的攻击前摇！",
                "S级目标确认！我将倾尽全部魔力终结它！"
            },
            new[] {
                "哇，好大一只！鉴定技能保证这家伙必掉SSR好货！", "Boss时间到！我在安全距离远程输出，大家料理增益都吃了吧？",
                "这么大的靶子闭着眼都能射中！刷稀有掉落去咯，{host}！"
            }
        },
        BossLow = new[] {
            "Boss进最终阶段了！全员交大招一波带走！", "它踉跄了！离完成S级委托只差最后临门一脚！",
            "别给它喘息机会！终结它拿下SSR战利品！", "胜利就在眼前，小队全员全力输出！"
        },
        LowHp = new[] {
            "血条见红了！先退后喝瓶药水，掩护我一下！", "哎哟，这暴击太痛了！差点被送回复活点！",
            "残血警报！先撤一步重整阵型！", "受伤不轻！给我几秒钟回口血！"
        },
        Revived = new[] {
            "复活成功！身上装备一件没掉，吓死我了！", "刚才只是主角吃瘪桥段！第二回合动真格的了！",
            "大难不死！看来咱们的异世界主角光环还在！", "我又站起来了！谢啦，没把我丢在地下城里！"
        },
        Mine = new[] {
            "发现闪亮矿脉！挖回去打造传说级装备！", "采矿技能运转中！这异世界矿石纯度绝对S级！",
            "叮当叮当！公会仓库又要装满好矿啦！", "手感真好！挖完这波全队都能升级防具了！"
        },
        Fish = new[] {
            "嘘……异世界慢生活模式开启，坐等SSR大鱼上钩！", "在地下城里钓鱼才是冒险者最惬意的时光。",
            "水面起波纹了！保佑钓上来一条传说黄金鱼！", "暂时忘掉魔王，安静甩竿钓鱼真舒服啊！"
        },
        Forage = new[] {
            "采到新鲜异世界食材啦！今晚炖锅安排上！", "好多草药和浆果，做打Boss前的增益料理正好！",
            "白捡的野生食材，我的鉴定技能直接打满分！", "口粮储备喜加一，今晚篝火晚宴肯定香喷喷！"
        },
        Stack = new[] {
            "战利品一键入箱完成！背包瞬间轻飘飘！", "全部物资已整齐归类进公会储物箱！",
            "背包清清爽爽，留足空位装更多SSR掉落！", "整理完毕！专业冒险者的背包就该这么利落！"
        },
        Mount = new[] {
            "坐骑召唤！异世界骑兵小队出发！", "骑上坐骑赶路快多了，爽！",
            "疾驰穿越洞窟，比两条腿跑省力太多啦！", "坐骑已就绪，{host}，请带队冲锋！"
        },
        Hook = new[] {
            "抓钩飞跃深渊！看我帅气登场！", "嗖——我先钩过去啦，大家快跟上！",
            "立体机动……咳，抓钩发射！", "一尘不染轻松跨过沟壑，小意思！"
        },
        Farm = new[] {
            "正在打理基地菜园！为 {host} 种出最新鲜的食材！",
            "收获成熟作物并补种完毕！慢生活农场大丰收！",
            "浇水完成！这批异世界作物绝对是SSR品质！"
        },
        Smelt = new[] {
            "矿石已添入熔炉！等炼好锭块就收进仓库！",
            "炉火正旺！S级纯度的金属锭出炉啦！",
            "基地冶炼工作井井有条，打造装备的材料管够！"
        },
        Cook = new[] {
            "炖锅飘出香味啦！正在为 {host} 烹制特制增益料理！",
            "精选食材下锅！尝尝异世界大厨的手艺吧！",
            "热腾腾的料理出锅咯！多余的已经替大家存进食物箱啦！"
        },
        Wood = new[] {
            "正在修剪基地林场！母株树桩完好无损，只砍长出来的木枝！",
            "原木采伐完毕！马上送去台锯加工成木板存好，{host}！"
        },
        ReplyBoss = new[] {
            "收到 {peer}！举盾并肩作战到底！", "没问题 {peer}！合体必杀技准备就绪！",
            "明白 {peer}！盯紧走位一口气拿下它！"
        },
        ReplyCasual = new[] {
            new[] {
                "放心交给我这面盾吧，{peer}！", "说得在理，{peer}。",
                "我永远替你守住后背，{peer}！", "有 {peer} 在队里安心多了！",
                "干得漂亮，{peer}！", "保持这个节奏前进吧，{peer}！"
            },
            new[] {
                "这话太对胃口了，{peer}！", "我紧跟在你后面，{peer}！",
                "比比谁先抢到下只怪的经验，{peer}！", "哈哈，不愧是 {peer}！",
                "给我留一只魔物砍啊，{peer}！", "听得我都燃起来了，{peer}！"
            },
            new[] {
                "收到，{peer}，演算结果一致。", "很敏锐的观察，{peer}。",
                "哼，颇有意思的想法，{peer}。", "合乎逻辑，{peer}，继续前进吧。",
                "我记进魔导书里了，{peer}。", "留意自身魔力余量，{peer}。"
            },
            new[] {
                "哈哈，还是熟悉的 {peer}！", "出SSR记得分我一份哦，{peer}！",
                "跟我想到一块去了，{peer}！", "听起来超惬意，{peer}，算我一个！",
                "我的鉴定技能也给 {peer} 打满分！", "跟 {peer} 一起冒险每次都超好玩！"
            }
        }
    };

    // ---- Traditional Chinese (繁體中文) — Isekai Anime Adventure & Base Steward Theme ----
    private static readonly BanterPack PackZhTw = new BanterPack
    {
        Greet = new[] {
            new[] {
                "異世界召喚完成！聖盾隨時準備守護勇者大人 {host}！", "盾騎士報到！{host}，今天冒險者公會有什麼S級委託？",
                "防禦增益已拉滿！前排交給我，大家安心躲在我身後吧！", "異世界小隊全員集結！今天也要平安滿載而歸！"
            },
            new[] {
                "鬥志熊熊燃燒起來了！{host}，帶我們去刷經驗值吧！", "終於能測試我的新必殺技了！魔王軍儘管放馬過來，{host}！",
                "今天一定要瘋狂升級！S級地下城我們來征服了！", "羈絆之力滿格！第一隻魔物讓我來開刃吧，{host}！"
            },
            new[] {
                "魔眼已開啟……這座洞窟的古代魔力脈動真是耐人尋味，{host}。", "魔法陣演算完畢，我已準備好與 {host} 一同解析這座迷宮。",
                "魔力條已滿！只希望今天我的賢者長袍別沾上泥巴……", "聆聽古賢者的低語吧，讓我們去揭開異世界的奧秘。"
            },
            new[] {
                "嗨 {host}！今天也來享受異世界慢生活，順便找找SSR寶箱吧！", "鑑定技能啟動！我聞到了附近SSR稀有掉落的味道，{host}！",
                "長弓和釣竿都備好了！刷完洞窟就生起營火烤魚吧！", "地下空氣真涼爽！勇者大人 {host} 的偵察任務交給我啦！"
            }
        },
        StewardGuard = new[] {
            new[] {
                "基地防線一切正常！勇者大人 {host} 儘管放心去探索地下城吧！",
                "牧場、菜地和儲物箱都在聖盾守護之下，連隻史萊姆都別想溜進來！",
                "熔爐和燉鍋都在順利運轉，回來就有熱騰騰的增益料理吃喔！"
            },
            new[] {
                "看家護院也包在我身上！砍好木材再煉一大堆錠塊等 {host} 回來！",
                "哪個魔物敢來踩咱們的菜地，看我一刀把它劈飛！",
                "基地雜活全搞定了！隨時聽候 {host} 召喚出征！"
            },
            new[] {
                "統籌基地倉儲、牧場與烹飪鍋爐……真是賞心悅目的魔導後勤學。",
                "在安靜的基地裡邊翻閱魔導書邊照看爐火，倒也十分愜意。",
                "穩固的後方基地才是攻略S級迷宮的基石，放心交給我吧，{host}。"
            },
            new[] {
                "在基地種菜、照顧牧場、燉湯的異世界慢生活，簡直太幸福啦！",
                "澆完水又看好了湯鍋！{host} 刷完怪記得早點回來開飯喔！",
                "掉落物也全都撿回箱子分類好啦！下次帶點SSR食材回來加餐吧！"
            }
        },
        Idle = new[] {
            new[] {
                "嘲諷技能冷卻完畢，隨時替 {host} 扛下所有傷害！", "異世界危機四伏，請務必緊跟在我的聖盾後方。",
                "大家檢查一下口糧夠不夠？餓著肚子可打不贏魔王喔。", "聖盾剛擦得鋥亮，哪怕巨龍拍過來也紋絲不動！",
                "前面看著像有古代陷阱，讓我走最前面替 {host} 探路吧。", "跟在勇者大人 {host} 身邊，感覺自帶士氣光環呢！",
                "冒險者公會提醒過深層容易遭伏擊，留意暗處角落。", "穩紮穩打的陣型才是小隊零陣亡的秘訣。",
                "重甲雖然沉，但只要能護住隊友就值回每一分重量。", "後方警戒無異常，絕不讓任何魔物偷襲得手。",
                "聽到遠處的低鳴了嗎？我先舉起盾牌以防萬一。", "累了隨時說一聲，我來守夜讓大家安心恢復體力。",
                "把全員完好無損帶回公會，就是盾職前輩的鐵則！", "地面有點滑，大家注意腳下別踩空了。",
                "神聖護盾增益還很充足，可以繼續深入探索，{host}！", "能被召喚到這個世界和 {host} 組隊冒險，真是太好了。"
            },
            new[] {
                "太安靜了！難道魔物都被我的鬥氣嚇跑了嗎？！", "剛給新必殺技起了個名字——『蒼穹裂空斬』！帥不帥 {host}？！",
                "我的經驗條已經按捺不住了！快去更深層大幹一場吧！", "熱身揮劍中！一、二——真空波動斬！",
                "再打一場就能升級了！來一群強敵讓我過過癮吧！", "友情與羈絆就是要到激戰正酣時才能閃耀光芒啊！",
                "什麼時候能撞見魔王軍四天王？我的劍都快按不住了！", "要是下個房間我單刷通關，回公會酒館你請客喔 {host}！",
                "這雙戰靴生來就是為了直線衝鋒陷陣的！", "誰先發現S級寶箱，誰就是今天的最佳主角！",
                "激戰之後在公會吃燉肉，味道絕對翻十倍！", "劍身在微微共鳴……前面肯定藏著菁英怪或小Boss！",
                "保持高昂鬥志，夥伴們！我們的熱血主題曲已經響起來了！", "總有一天我要一刀秒殺團隊Boss，等著瞧吧！",
                "熱身完畢！看到敵人隨時發信號，{host}！", "S級委託？對我們這支傳說級小隊來說小菜一碟！"
            },
            new[] {
                "哼……我的魔眼察覺到了此地微妙的魔脈裂隙。", "術式方程已解算完畢，小隊生還率提升了42.7%。",
                "唉……洞窟灰塵又落在我最愛的賢者長袍上了。", "在我解析魔力迴路之前，請不要隨意觸碰發光水晶。",
                "這裡的深淵魔力濃度相當罕見，極適合測試新法術。", "今天的魔力自然回復格外流暢，莫非是古代遺跡的共鳴？",
                "建造這條走廊的失落文明，必然精通高階鍊金術。", "回基地後記得提醒我把今天的探索數據錄入魔導書。",
                "火把是零耗魔的最強光系魔法，大家多插幾根吧。", "剛才那聲迴響聽著像召喚詠唱……喔，原來是風聲。咳咳。",
                "從統計學角度看，保持緊密陣型能大幅降低團滅機率。", "要不要再鍊製幾瓶回魔藥水？打到一半沒魔可太丟人了。",
                "知識與周密準備永遠勝過盲目蠻幹。", "感知到濃郁的元素微粒，附近或許藏有被詛咒的遺物。",
                "別毫無預警去戳發光蘑菇，當心噴出吸魔孢子！", "與勇者大人 {host} 同行，為我的魔導研究提供了無價素材。"
            },
            new[] {
                "異世界慢生活探索最舒服了，不趕時間，邊逛邊撿寶！", "鑑定技能有反應了……這附近絕對藏著SSR級寶箱！",
                "附近有沒有藏著稀有魚的地下湖？今晚營火正好加菜！", "箭矢數了兩遍，夠再刷三個地下城還有餘！",
                "聽著洞窟裡的水滴聲，像極了治癒系異世界BGM呢。", "地下沒有亂風，拉弓瞄準穩得不行，太省心啦！",
                "瞧那閃閃發亮的礦脈！鑑定顯示拿回公會能賣個大價錢！", "要是撞見漂亮的地下湖，我可要立刻甩竿釣魚啦 {host}！",
                "正幫勇者大人 {host} 盯著暗影角落呢，偷襲休想得逞！", "要不要找個空地生營火做頓異世界美食？吃飯皇帝大嘛！",
                "鬆軟泥地上的魔物腳印一目了然，追蹤輕鬆得很。", "賭一塊公會麵包，我絕對能比劍士先發現下一隻怪！",
                "和這群歡樂的異世界隊友一起冒險，永遠不會無聊！", "要是下個箱子開出保底垃圾，我就怪 {host} 的抽卡手氣，哈哈！",
                "洞裡涼風習習，真想在這兒拴張吊床睡個午覺。", "路過漿果和草藥別忘了順手摘，做增益料理超好用！"
            }
        },
        Hungry = new[] {
            "飢餓值在閃紅了！先吃口營火增益料理補充體力！", "肚子叫得比史萊姆還響，趕緊墊墊肚子！",
            "異世界冒險也要先填飽肚子！補充能量中！", "吃點乾糧回回體力，不然等會兒放不出必殺技啦！"
        },
        HungryEmpty = new[] {
            "背包裡一點食物都沒了，{host}！能分我一口嗎？", "飢餓值見底但口糧歸零！誰身上還有公會麵包？",
            "零食袋徹底空了，{host}……咱們趕緊去釣魚烤著吃吧！", "再不吃東西就要掛飢餓減益啦，求投餵一口！"
        },
        Combat = new[] {
            new[] {
                "嘲諷技能發動！魔物們都衝我的盾牌來！", "聖盾已架好！勇者大人 {host}，請放心輸出！",
                "前方遇敵！躲我身後，傷害全由我扛！", "防線絕不後退半步！儘管攻過來吧！"
            },
            new[] {
                "行走的經驗值送上門了！吃我必殺一斬！", "輪到我登場了！全速衝鋒！",
                "放馬過來吧魔物們！一刀清場！", "羈絆之力爆發！一口氣解決它們！"
            },
            new[] {
                "魔眼已鎖定敵方！見識我的毀滅術式吧！", "魔法陣構築完畢！請避開爆炸範圍！",
                "釋放深淵魔力——接招吧！", "奧術火力支援來了！前排交給你們！"
            },
            new[] {
                "鑑定出弱點了！先手一箭招呼過去！", "進入射程！箭雨齊發！",
                "有怪靠近！後排精準狙擊交給我！", "射界清晰！正中靶心！"
            }
        },
        Swarm = new[] {
            "糟了，是怪物房！被包圍前快收緊小隊陣型！", "一大波魔物湧過來了！千萬別落單，背靠背迎戰！",
            "數量太多了！快放範圍技能清出一條生路！", "雖然經驗值爆棚，但別被逼進死角啊大家！"
        },
        Boss = new[] {
            new[] {
                "魔王級Boss現身！全員退到我的聖盾後面！", "壓迫感好強！我用嘲諷拉穩仇恨，{host} 趁機進攻！",
                "真正的S級決戰來了！做好抗衝擊準備！"
            },
            new[] {
                "終於等到Boss級強敵了！熱血沸騰起來了，衝啊！", "Boss戰開啟！放起熱血BGM幹翻它吧！",
                "展現我們小隊羈絆的時刻到了！吃我終極奧義吧Boss！"
            },
            new[] {
                "規格外的魔力波動！魔眼預警有大範圍攻擊，注意走位！", "偵測到古代災厄級存在！緊盯它的攻擊前搖！",
                "S級目標確認！我將傾盡全部魔力終結它！"
            },
            new[] {
                "哇，好大一隻！鑑定技能保證這傢伙必掉SSR好貨！", "Boss時間到！我在安全距離遠程輸出，大家料理增益都吃了吧？",
                "這麼大的靶子閉著眼都能射中！刷稀有掉落去囉，{host}！"
            }
        },
        BossLow = new[] {
            "Boss進最終階段了！全員交大招一波帶走！", "它踉蹌了！離完成S級委託只差最後臨門一腳！",
            "別給它喘息機會！終結它拿下SSR戰利品！", "勝利就在眼前，小隊全員全力輸出！"
        },
        LowHp = new[] {
            "血條見紅了！先退後喝瓶藥水，掩護我一下！", "哎喲，這暴擊太痛了！差點被送回復活點！",
            "殘血警報！先撤一步重整陣型！", "受傷不輕！給我幾秒鐘回口血！"
        },
        Revived = new[] {
            "復活成功！身上裝備一件沒掉，嚇死我了！", "剛才只是主角吃癟橋段！第二回合動真格的了！",
            "大難不死！看來咱們的異世界主角光環還在！", "我又站起來了！謝啦，沒把我丟在地下城裡！"
        },
        Mine = new[] {
            "發現閃亮礦脈！挖回去打造傳說級裝備！", "採礦技能運轉中！這異世界礦石純度絕對S級！",
            "叮噹叮噹！公會倉庫又要裝滿好礦啦！", "手感真好！挖完這波全隊都能升級防具了！"
        },
        Fish = new[] {
            "噓……異世界慢生活模式開啟，坐等SSR大魚上鉤！", "在地下城裡釣魚才是冒險者最愜意的時光。",
            "水面起波紋了！保佑釣上來一條傳說黃金魚！", "暫時忘掉魔王，安靜甩竿釣魚真舒服啊！"
        },
        Forage = new[] {
            "採到新鮮異世界食材啦！今晚燉鍋安排上！", "好多草藥和漿果，做打Boss前的增益料理正好！",
            "白撿的野生食材，我的鑑定技能直接打滿分！", "口糧儲備喜加一，今晚營火晚宴肯定香噴噴！"
        },
        Stack = new[] {
            "戰利品一鍵入箱完成！背包瞬間輕飄飄！", "全部物資已整齊歸類進公會儲物箱！",
            "背包清清爽爽，留足空位裝更多SSR掉落！", "整理完畢！專業冒險者的背包就該這麼俐落！"
        },
        Mount = new[] {
            "坐騎召喚！異世界騎兵小隊出發！", "騎上坐騎趕路快多了，爽！",
            "疾馳穿越洞窟，比兩條腿跑省力太多啦！", "坐騎已就緒，{host}，請帶隊衝鋒！"
        },
        Hook = new[] {
            "抓鉤飛躍深淵！看我帥氣登場！", "嗖——我先鉤過去啦，大家快跟上！",
            "立體機動……咳，抓鉤發射！", "一塵不染輕鬆跨過溝壑，小意思！"
        },
        Farm = new[] {
            "正在打理基地菜園！為 {host} 種出最新鮮的食材！",
            "收穫成熟作物並補種完畢！慢生活農場大豐收！",
            "澆水完成！這批異世界作物絕對是SSR品質！"
        },
        Smelt = new[] {
            "礦石已添入熔爐！等煉好錠塊就收進倉庫！",
            "爐火正旺！S級純度的金屬錠出爐啦！",
            "基地冶煉工作井井有條，打造裝備的材料管夠！"
        },
        Cook = new[] {
            "燉鍋飄出香味啦！正在為 {host} 烹製特製增益料理！",
            "精選食材下鍋！嚐嚐異世界大廚的手藝吧！",
            "熱騰騰的料理出鍋囉！多餘的已經替大家存進食物箱啦！"
        },
        Wood = new[] {
            "正在修剪基地林場！母株樹樁完好無損，只砍長出來的木枝！",
            "原木採伐完畢！馬上送去台鋸加工成木板存好，{host}！"
        },
        ReplyBoss = new[] {
            "收到 {peer}！舉盾並肩作戰到底！", "沒問題 {peer}！合體必殺技準備就緒！",
            "明白 {peer}！盯緊走位一口氣拿下它！"
        },
        ReplyCasual = new[] {
            new[] {
                "放心交給我這面盾吧，{peer}！", "說得在理，{peer}。",
                "我永遠替你守住後背，{peer}！", "有 {peer} 在隊裡安心多了！",
                "幹得漂亮，{peer}！", "保持這個節奏前進吧，{peer}！"
            },
            new[] {
                "這話太對胃口了，{peer}！", "我緊跟在你後面，{peer}！",
                "比比誰先搶到下隻怪的經驗，{peer}！", "哈哈，不愧是 {peer}！",
                "給我留一隻魔物砍啊，{peer}！", "聽得我都燃起來了，{peer}！"
            },
            new[] {
                "收到，{peer}，演算結果一致。", "很敏銳的觀察，{peer}。",
                "哼，頗有意思的想法，{peer}。", "合乎邏輯，{peer}，繼續前進吧。",
                "我記進魔導書裡了，{peer}。", "留意自身魔力餘量，{peer}。"
            },
            new[] {
                "哈哈，還是熟悉的 {peer}！", "出SSR記得分我一份喔，{peer}！",
                "跟我想到一塊去了，{peer}！", "聽起來超愜意，{peer}，算我一個！",
                "我的鑑定技能也給 {peer} 打滿分！", "跟 {peer} 一起冒險每次都超好玩！"
            }
        }
    };
}