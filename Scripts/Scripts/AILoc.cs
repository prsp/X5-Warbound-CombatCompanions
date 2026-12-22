// AILoc — Workshop-safe worldwide display localization & multi-script text helpers for X5 Warbound.
//
// Strict guardrails:
//   * Display layer ONLY (AIInfoPanel, AIEquipHelper, AISkillTalentHelper, AISmartQuickStack UI notices).
//   * Never touches internal Korean decision strings (AIKoreanItems, AICombatDecide, AIBrain).
//   * Never touches Host entity, CharacterWindowUI, playerInventoryUI, AIGrave, DURABILITY-LOCK, or X5MultiPet [27, 30).
//   * Pure C# + UnityEngine + I2.Loc: zero System.Reflection, zero Harmony runtime calls.
using System;
using System.Collections.Generic;
using UnityEngine;

internal static class AILoc
{
    public enum LangMode
    {
        Auto = 0,
        English = 1,
        Thai = 2,
        SimpChinese = 3,
        TradChinese = 4,
        Japanese = 5,
        Korean = 6,
        Russian = 7,
        German = 8,
        French = 9,
        Italian = 10,
        PortugueseBr = 11,
        Spanish = 12,
        Polish = 13,
        Ukrainian = 14
    }

    private const int ModeCount = 15;
    private const string PrefLangMode = "CombatCompanions_LangMode";
    private static LangMode _mode = LangMode.Auto;
    private static bool _loaded;
    private static LangMode _lastCacheLang = (LangMode)(-1);
    private static readonly GUIContent _measureContent = new GUIContent();
    private static readonly Dictionary<string, float> _widthCache = new Dictionary<string, float>(StringComparer.Ordinal);

    public static LangMode Mode
    {
        get
        {
            if (!_loaded)
            {
                _loaded = true;
                _mode = (LangMode)Mathf.Clamp(PlayerPrefs.GetInt(PrefLangMode, 0), 0, ModeCount - 1);
            }
            return _mode;
        }
    }

    public static void SetMode(LangMode mode)
    {
        _loaded = true;
        _mode = (LangMode)Mathf.Clamp((int)mode, 0, ModeCount - 1);
        _widthCache.Clear();
        PlayerPrefs.SetInt(PrefLangMode, (int)_mode);
        PlayerPrefs.Save();
    }

    public static LangMode CycleMode()
    {
        int next = ((int)Mode + 1) % ModeCount;
        SetMode((LangMode)next);
        return _mode;
    }

    // Resolves the active display language:
    //   1) Explicit override when Mode != Auto
    //   2) Core Keeper's I2.Loc CurrentLanguageCode / CurrentLanguage
    //   3) Application.systemLanguage fallback
    //   4) English fallback
    public static LangMode ResolveActiveLang()
    {
        if (Mode != LangMode.Auto) return Mode;

        try
        {
            string code = I2.Loc.LocalizationManager.CurrentLanguageCode;
            string lang = I2.Loc.LocalizationManager.CurrentLanguage;
            LangMode detected = MapI2Language(code, lang);
            if (detected != LangMode.Auto) return detected;
        }
        catch { }

        switch (Application.systemLanguage)
        {
            case SystemLanguage.Thai: return LangMode.Thai;
            case SystemLanguage.ChineseSimplified:
            case SystemLanguage.Chinese: return LangMode.SimpChinese;
            case SystemLanguage.ChineseTraditional: return LangMode.TradChinese;
            case SystemLanguage.Japanese: return LangMode.Japanese;
            case SystemLanguage.Korean: return LangMode.Korean;
            case SystemLanguage.Russian: return LangMode.Russian;
            case SystemLanguage.German: return LangMode.German;
            case SystemLanguage.French: return LangMode.French;
            case SystemLanguage.Italian: return LangMode.Italian;
            case SystemLanguage.Portuguese: return LangMode.PortugueseBr;
            case SystemLanguage.Spanish: return LangMode.Spanish;
            case SystemLanguage.Polish: return LangMode.Polish;
            case SystemLanguage.Ukrainian: return LangMode.Ukrainian;
            default: return LangMode.English;
        }
    }

    private static LangMode MapI2Language(string code, string lang)
    {
        if (!string.IsNullOrEmpty(code))
        {
            string c = code.Trim().ToLowerInvariant();
            if (c.StartsWith("th")) return LangMode.Thai;
            if (c.StartsWith("zh-tw") || c.StartsWith("zh-hk") || c.StartsWith("zh-mo") || c.StartsWith("zh-hant")) return LangMode.TradChinese;
            if (c.StartsWith("zh")) return LangMode.SimpChinese;
            if (c.StartsWith("ja")) return LangMode.Japanese;
            if (c.StartsWith("ko")) return LangMode.Korean;
            if (c.StartsWith("ru")) return LangMode.Russian;
            if (c.StartsWith("de")) return LangMode.German;
            if (c.StartsWith("fr")) return LangMode.French;
            if (c.StartsWith("it")) return LangMode.Italian;
            if (c.StartsWith("pt")) return LangMode.PortugueseBr;
            if (c.StartsWith("es")) return LangMode.Spanish;
            if (c.StartsWith("pl")) return LangMode.Polish;
            if (c.StartsWith("uk")) return LangMode.Ukrainian;
            if (c.StartsWith("en")) return LangMode.English;
        }
        if (!string.IsNullOrEmpty(lang))
        {
            if (lang.IndexOf("Thai", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.Thai;
            if (lang.IndexOf("Traditional", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.TradChinese;
            if (lang.IndexOf("Simplified", StringComparison.OrdinalIgnoreCase) >= 0 || lang.IndexOf("Chinese", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.SimpChinese;
            if (lang.IndexOf("Japanese", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.Japanese;
            if (lang.IndexOf("Korean", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.Korean;
            if (lang.IndexOf("Russian", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.Russian;
            if (lang.IndexOf("German", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.German;
            if (lang.IndexOf("French", StringComparison.OrdinalIgnoreCase) >= 0 || lang.IndexOf("Français", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.French;
            if (lang.IndexOf("Italian", StringComparison.OrdinalIgnoreCase) >= 0 || lang.IndexOf("Italiano", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.Italian;
            if (lang.IndexOf("Portuguese", StringComparison.OrdinalIgnoreCase) >= 0 || lang.IndexOf("Português", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.PortugueseBr;
            if (lang.IndexOf("Spanish", StringComparison.OrdinalIgnoreCase) >= 0 || lang.IndexOf("Español", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.Spanish;
            if (lang.IndexOf("Polish", StringComparison.OrdinalIgnoreCase) >= 0 || lang.IndexOf("Polski", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.Polish;
            if (lang.IndexOf("Ukrainian", StringComparison.OrdinalIgnoreCase) >= 0 || lang.IndexOf("Українська", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.Ukrainian;
            if (lang.IndexOf("English", StringComparison.OrdinalIgnoreCase) >= 0) return LangMode.English;
        }
        return LangMode.Auto;
    }

    public static bool IsThai => ResolveActiveLang() == LangMode.Thai;

    public static bool IsCjkOrThai
    {
        get
        {
            var lang = ResolveActiveLang();
            return lang == LangMode.Thai || lang == LangMode.SimpChinese || lang == LangMode.TradChinese
                || lang == LangMode.Japanese || lang == LangMode.Korean;
        }
    }

    private static string I2OverrideName(LangMode m)
    {
        switch (m)
        {
            case LangMode.English: return "English";
            case LangMode.Thai: return "Thai";
            case LangMode.SimpChinese: return "Chinese (Simplified)";
            case LangMode.TradChinese: return "Chinese (Traditional)";
            case LangMode.Japanese: return "Japanese";
            case LangMode.Korean: return "Korean";
            case LangMode.Russian: return "Russian";
            case LangMode.German: return "German";
            case LangMode.French: return "French";
            case LangMode.Italian: return "Italian";
            case LangMode.PortugueseBr: return "Portuguese (Brazil)";
            case LangMode.Spanish: return "Spanish";
            case LangMode.Polish: return "Polish";
            case LangMode.Ukrainian: return "Ukrainian";
            default: return null;
        }
    }

    // Resolves a vanilla Core Keeper I2 term (Items/*, SkillTalents/*, Conditions/*, Skills/*):
    //   - Auto: passes overrideLanguage = null so ALL game languages work worldwide (FR/ES/PT/etc. too)
    //   - Explicit mode: passes that language name if I2 has it, else safe fallback to null / English.
    public static string GameTerm(string i2Key, string fallback)
    {
        if (string.IsNullOrEmpty(i2Key)) return fallback ?? "";
        try
        {
            string overrideLang = Mode == LangMode.Auto ? null : I2OverrideName(Mode);
            if (!string.IsNullOrEmpty(overrideLang))
            {
                bool has = false;
                try { has = I2.Loc.LocalizationManager.HasLanguage(overrideLang, true, false, false); } catch { has = false; }
                if (!has) overrideLang = "English";
            }
            string tr = I2.Loc.LocalizationManager.GetTranslation(i2Key, true, 0, true, false, null, overrideLang, true);
            if (!string.IsNullOrEmpty(tr)) return tr;
            if (overrideLang != null)
            {
                tr = I2.Loc.LocalizationManager.GetTranslation(i2Key, true, 0, true, false, null, null, true);
                if (!string.IsNullOrEmpty(tr)) return tr;
            }
        }
        catch { }
        return fallback ?? "";
    }

    private static Dictionary<string, string> DictFor(LangMode lang)
    {
        switch (lang)
        {
            case LangMode.Thai: return Th;
            case LangMode.SimpChinese: return ZhCn;
            case LangMode.TradChinese: return ZhTw;
            case LangMode.Japanese: return Ja;
            case LangMode.Korean: return Ko;
            case LangMode.Russian: return Ru;
            case LangMode.German: return De;
            case LangMode.French: return Fr;
            case LangMode.Italian: return It;
            case LangMode.PortugueseBr: return PtBr;
            case LangMode.Spanish: return Es;
            case LangMode.Polish: return Pl;
            case LangMode.Ukrainian: return Uk;
            default: return En;
        }
    }

    public static string T(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        var d = DictFor(ResolveActiveLang());
        if (d.TryGetValue(key, out string val)) return val;
        if (En.TryGetValue(key, out string enVal)) return enVal;
        return key;
    }

    public static string F(string key, params object[] args)
    {
        string fmt = T(key);
        if (args == null || args.Length == 0) return fmt;
        try { return string.Format(fmt, args); }
        catch { return fmt; }
    }

    public static string SlotLabel(string rawLabel)
    {
        if (string.IsNullOrEmpty(rawLabel)) return "";
        string key = "slot." + rawLabel;
        var d = DictFor(ResolveActiveLang());
        if (d.TryGetValue(key, out string val)) return val;
        if (En.TryGetValue(key, out string enVal)) return enVal;
        return rawLabel;
    }

    public static string SkillName(SkillID skillId, string fallbackEnglish)
    {
        string i2 = GameTerm("Skills/" + skillId, "");
        if (!string.IsNullOrEmpty(i2)) return i2;
        string key = "skill." + skillId;
        var d = DictFor(ResolveActiveLang());
        if (d.TryGetValue(key, out string val)) return val;
        return fallbackEnglish ?? skillId.ToString();
    }

    public static string LangSwitchLabel()
    {
        switch (Mode)
        {
            case LangMode.English: return "Lang: EN";
            case LangMode.Thai: return "ภาษา: ไทย";
            case LangMode.SimpChinese: return "语言: 简中";
            case LangMode.TradChinese: return "語言: 繁中";
            case LangMode.Japanese: return "言語: 日本語";
            case LangMode.Korean: return "언어: 한국어";
            case LangMode.Russian: return "Язык: RU";
            case LangMode.German: return "Spr.: DE";
            case LangMode.French: return "Lang.: FR";
            case LangMode.Italian: return "Ling.: IT";
            case LangMode.PortugueseBr: return "Idiom.: PT";
            case LangMode.Spanish: return "Idiom.: ES";
            case LangMode.Polish: return "Jęz.: PL";
            case LangMode.Ukrainian: return "Мова: UK";
            default:
                switch (ResolveActiveLang())
                {
                    case LangMode.Thai: return "ภาษา: Auto";
                    case LangMode.SimpChinese: return "语言: Auto";
                    case LangMode.TradChinese: return "語言: Auto";
                    case LangMode.Japanese: return "言語: Auto";
                    case LangMode.Korean: return "언어: Auto";
                    case LangMode.Russian: return "Язык: Auto";
                    case LangMode.German: return "Spr.: Auto";
                    case LangMode.French: return "Lang.: Auto";
                    case LangMode.Italian: return "Ling.: Auto";
                    case LangMode.PortugueseBr: return "Idiom.: Auto";
                    case LangMode.Spanish: return "Idiom.: Auto";
                    case LangMode.Polish: return "Jęz.: Auto";
                    case LangMode.Ukrainian: return "Мова: Auto";
                    default: return "Lang: Auto";
                }
        }
    }

    // ---- Combining-mark, leading-vowel & CJK punctuation helpers ----
    public static bool IsThaiCombining(char c) =>
        c == '\u0E31' || (c >= '\u0E34' && c <= '\u0E3A') || (c >= '\u0E47' && c <= '\u0E4E');

    public static bool IsThaiLeadingVowel(char c) =>
        c >= '\u0E40' && c <= '\u0E44';

    public static bool IsNoBreakBeforePunct(char c) =>
        c == '。' || c == '、' || c == '，' || c == '．' || c == '！' || c == '？'
        || c == '：' || c == '；' || c == '）' || c == '】' || c == '」' || c == '』'
        || c == '》' || c == '〉' || c == '”' || c == '’' || c == '.' || c == ',' || c == ')' || c == ']' || c == '!' || c == '?';

    // ---- Accurate IMGUI width measurement ----
    // Strictly checks Event.current != null && (Layout || Repaint) before calling GUIStyle.CalcSize.
    // Automatically flushes _widthCache when the active language changes (including live in-game switch).
    public static float MeasureWidth(GUIStyle style, string text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;

        var active = ResolveActiveLang();
        if (active != _lastCacheLang)
        {
            _lastCacheLang = active;
            _widthCache.Clear();
        }

        if (style != null && Event.current != null
            && (Event.current.type == EventType.Layout || Event.current.type == EventType.Repaint))
        {
            _measureContent.text = text;
            float measured = style.CalcSize(_measureContent).x;
            if (_widthCache.Count > 512) _widthCache.Clear();
            _widthCache[text] = measured;
            return measured;
        }

        if (_widthCache.TryGetValue(text, out float cached))
            return cached;

        int baseCount = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (!IsThaiCombining(text[i])) baseCount++;
        }
        return baseCount * 5.8f;
    }

    // ---- Multi-script safe grapheme truncation ----
    public static string TruncateSafe(string text, int maxBaseChars)
    {
        if (string.IsNullOrEmpty(text) || maxBaseChars <= 0) return "";

        int baseSeen = 0;
        int cutIndex = text.Length;

        for (int i = 0; i < text.Length; i++)
        {
            if (!IsThaiCombining(text[i]))
            {
                baseSeen++;
                if (baseSeen > maxBaseChars)
                {
                    cutIndex = i;
                    break;
                }
            }
        }

        if (cutIndex >= text.Length) return text;

        while (cutIndex < text.Length && IsThaiCombining(text[cutIndex]))
            cutIndex++;

        while (cutIndex > 1 && IsThaiLeadingVowel(text[cutIndex - 1]))
            cutIndex--;

        return text.Substring(0, cutIndex) + ".";
    }

    // ---- Display Dictionaries (EN / TH / ZH-CN / ZH-TW / JA / KO / RU / DE) ----
    private static readonly Dictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "Cfg",
        ["ui.info_fmt"] = ":: {0} · Info",
        ["ui.party_settings"] = ":: Party · Settings",
        ["ui.online_fmt"] = "Online: {0}/{1}",
        ["ui.saved_auto"] = "Saved automatically · Tab always shows bar",
        ["ui.loading_info"] = "Loading info...",
        ["ui.no_info"] = "No info to display",
        ["ui.tab_skills"] = "Skills",
        ["ui.tab_equip"] = "Equipment",
        ["ui.tab_bag"] = "Bag",
        ["ui.state_on"] = "ON",
        ["ui.state_off"] = "OFF",
        ["ui.state_mix"] = "MIX",
        ["ui.mode_fight"] = "FIGHT",
        ["ui.mode_idle"] = "IDLE",
        ["ui.mine_fmt"] = "Mine: {0}",
        ["ui.food_fmt"] = "Food: {0}",
        ["ui.fish_fmt"] = "Fish: {0}",
        ["ui.spawn"] = "Spawn",
        ["ui.dismiss"] = "Dismiss",
        ["ui.fight"] = "Fight",
        ["ui.stop"] = "Stop",
        ["ui.offline"] = "Offline",
        ["ui.recall"] = "Recall",
        ["ui.master_header"] = "Master Assist Toggles",
        ["ui.all_mine_fmt"] = "All Mine: {0}",
        ["ui.all_food_fmt"] = "All Food: {0}",
        ["ui.all_fish_fmt"] = "All Fish: {0}",
        ["ui.matrix_header"] = "Per-Companion Matrix",
        ["ui.join_short"] = "Join",
        ["ui.off_short"] = "Off",
        ["ui.mine_short"] = "Mine",
        ["ui.food_short"] = "Food",
        ["ui.fish_short"] = "Fish",
        ["ui.quick_stack"] = "Quick Stack",
        ["ui.quick_stack_all"] = "Quick Stack All",
        ["ui.auto_perk"] = "Auto-Perk",
        ["ui.auto_perk_all_fmt"] = "Auto-Perk All (+{0})",
        ["ui.auto_perk_all_zero"] = "Auto-Perk All (0)",
        ["ui.batch_header"] = "Party Batch Actions",
        ["ui.spawn_all"] = "Spawn All",
        ["ui.dismiss_all"] = "Dismiss All",
        ["ui.fight_all"] = "Fight All",
        ["ui.stop_all"] = "Stop All",
        ["ui.recall_all"] = "Recall All",
        ["ui.reset_hud"] = "Reset HUD",
        ["ui.total_pts_fmt"] = "Total Pts: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · Pts: {2}",
        ["ui.reset"] = "Reset",
        ["ui.reset_all"] = "Reset All",
        ["ui.back"] = "< Back",
        ["ui.unequip"] = "Unequip",
        ["ui.prev"] = "Prev",
        ["ui.next"] = "Next",
        ["ui.equip_unavail"] = "Equipment unavailable",
        ["ui.bag_unavail"] = "Bag unavailable",
        ["ui.no_matching_items"] = "No matching items in AI or your bag",
        ["ui.you_tag"] = "You",
        ["ui.node_fmt"] = "Node {0}",
        ["status.combat_assist"] = "CombatAssist (follow + fight)",
        ["status.idle"] = "Idle (follow paused)",
        ["status.offline"] = "Offline (click Spawn to join)",
        ["perk.rank1_pfx"] = "Rank 1: ",
        ["perk.maxed_pfx"] = "Maxed: ",
        ["perk.now_next_fmt"] = "Now {0} · Next: ",
        ["slot.Hand"] = "Hand",
        ["slot.Helm"] = "Helm",
        ["slot.Chest"] = "Chest",
        ["slot.Legs"] = "Legs",
        ["slot.Neck"] = "Neck",
        ["slot.Ring 1"] = "Ring 1",
        ["slot.Ring 2"] = "Ring 2",
        ["slot.Offhand"] = "Offhand",
        ["slot.Bag"] = "Bag",
        ["slot.Lantern"] = "Lantern",
        ["hint.equip_footer"] = "Drag item · L-Click pick · R-Click unequip",
        ["hint.bag_footer"] = "M/Shift+Click lock · R-Click take",
        ["hint.locked_slot"] = "[Locked] · M-Click / Shift+Click unlock",
        ["hint.drop_slot_fmt"] = "Drop {0} -> {1}",
        ["hint.drop_bag_fmt"] = "Drop {0} -> Bag #{1}",
        ["hint.rclick_unequip"] = "R-Click unequip",
        ["hint.lclick_pick"] = "{0} · L-Click pick or drop item",
        ["hint.lock_short"] = "M/Shift+Click lock",
        ["hint.hotbar_lock_fmt"] = "Hotbar #{0} · M/Shift+Click lock",
        ["hint.bag_lock_fmt"] = "Bag #{0} · M/Shift+Click lock",
        ["hint.perk_click"] = "Click a node to spend +1 pt (free reset)",
        ["hint.perk_tier_fmt"] = "Tree spent: {0} pt(s) · 4 pts unlock next tier",
        ["hint.perk_locked_fmt"] = "Locked: requires {0} pts in tree ({1}/{0})",
        ["notice.hud_reset"] = "HUD position reset",
        ["notice.recalling_fmt"] = "Recalling {0} companion(s)...",
        ["notice.no_online_recall"] = "No online companions to recall",
        ["notice.spawning_all"] = "Spawning all companions...",
        ["notice.dismissing_all"] = "Dismissing all companions...",
        ["notice.all_fight"] = "All companions -> Fight",
        ["notice.all_stop"] = "All companions -> Stop",
        ["notice.no_unspent_perks"] = "No unspent perk points.",
        ["notice.auto_perked_one_fmt"] = "{0}: auto-perked {1} pt(s)!",
        ["notice.auto_perked_party_fmt"] = "Auto-perked {0} pt(s) across {1} companion(s)!",
        ["notice.bag_locked_fmt"] = "Bag #{0} locked (kept on Quick Stack)",
        ["notice.bag_unlocked_fmt"] = "Bag #{0} unlocked",
    };

    private static readonly Dictionary<string, string> Th = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "ตั้งค่า",
        ["ui.info_fmt"] = ":: {0} · ข้อมูล",
        ["ui.party_settings"] = ":: ตั้งค่าปาร์ตี้",
        ["ui.online_fmt"] = "ออนไลน์: {0}/{1}",
        ["ui.saved_auto"] = "บันทึกอัตโนมัติ · คลิกขวาปุ่มภาษา=Auto",
        ["ui.loading_info"] = "กำลังโหลดข้อมูล...",
        ["ui.no_info"] = "ไม่มีข้อมูลแสดงผล",
        ["ui.tab_skills"] = "ทักษะ",
        ["ui.tab_equip"] = "อุปกรณ์",
        ["ui.tab_bag"] = "กระเป๋า",
        ["ui.state_on"] = "เปิด",
        ["ui.state_off"] = "ปิด",
        ["ui.state_mix"] = "ผสม",
        ["ui.mode_fight"] = "ต่อสู้",
        ["ui.mode_idle"] = "พัก",
        ["ui.mine_fmt"] = "ขุด: {0}",
        ["ui.food_fmt"] = "เก็บพืช: {0}",
        ["ui.fish_fmt"] = "ตกปลา: {0}",
        ["ui.spawn"] = "เรียก",
        ["ui.dismiss"] = "เก็บตัว",
        ["ui.fight"] = "สู้",
        ["ui.stop"] = "หยุดตี",
        ["ui.offline"] = "ออฟไลน์",
        ["ui.recall"] = "รวมพล",
        ["ui.master_header"] = "สวิตช์สั่งงานรวมทั้งทีม",
        ["ui.all_mine_fmt"] = "ขุดรวม: {0}",
        ["ui.all_food_fmt"] = "เก็บพืชรวม: {0}",
        ["ui.all_fish_fmt"] = "ตกปลารวม: {0}",
        ["ui.matrix_header"] = "ตั้งค่าด่วนรายตัว",
        ["ui.join_short"] = "เรียก",
        ["ui.off_short"] = "พัก",
        ["ui.mine_short"] = "ขุด",
        ["ui.food_short"] = "พืช",
        ["ui.fish_short"] = "ปลา",
        ["ui.quick_stack"] = "ฝากของ",
        ["ui.quick_stack_all"] = "ฝากของเข้ากล่องรวม",
        ["ui.auto_perk"] = "อัปออโต้",
        ["ui.auto_perk_all_fmt"] = "อัปเพิร์กรวม (+{0})",
        ["ui.auto_perk_all_zero"] = "อัปเพิร์กรวม (0)",
        ["ui.batch_header"] = "คำสั่งด่วนทั้งปาร์ตี้",
        ["ui.spawn_all"] = "เรียกทั้งหมด",
        ["ui.dismiss_all"] = "เก็บทั้งหมด",
        ["ui.fight_all"] = "สู้ทั้งหมด",
        ["ui.stop_all"] = "หยุดทั้งหมด",
        ["ui.recall_all"] = "รวมพลทั้งหมด",
        ["ui.reset_hud"] = "รีเซ็ตมุมจอ",
        ["ui.total_pts_fmt"] = "แต้มว่างรวม: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · แต้ม: {2}",
        ["ui.reset"] = "รีเซ็ต",
        ["ui.reset_all"] = "รีเซ็ตหมด",
        ["ui.back"] = "< กลับ",
        ["ui.unequip"] = "ถอดออก",
        ["ui.prev"] = "ก่อน",
        ["ui.next"] = "ถัดไป",
        ["ui.equip_unavail"] = "ยังไม่สามารถดูอุปกรณ์ได้",
        ["ui.bag_unavail"] = "ยังไม่สามารถดูกระเป๋าได้",
        ["ui.no_matching_items"] = "ไม่มีไอเทมที่ใส่ช่องนี้ได้ในกระเป๋า",
        ["ui.you_tag"] = "ของคุณ",
        ["ui.node_fmt"] = "โหนด {0}",
        ["status.combat_assist"] = "โหมดช่วยรบ (เดินตาม + ต่อสู้)",
        ["status.idle"] = "โหมดพักรบ (หยุดเดินตาม)",
        ["status.offline"] = "ออฟไลน์ (กดเรียกเพื่อเข้าร่วม)",
        ["perk.rank1_pfx"] = "ขั้นที่ 1: ",
        ["perk.maxed_pfx"] = "ขั้นสูงสุด: ",
        ["perk.now_next_fmt"] = "ปัจจุบัน {0} · ขั้นถัดไป: ",
        ["slot.Hand"] = "มือหลัก",
        ["slot.Helm"] = "หมวก",
        ["slot.Chest"] = "เสื้อเกราะ",
        ["slot.Legs"] = "กางเกง",
        ["slot.Neck"] = "สร้อยคอ",
        ["slot.Ring 1"] = "แหวน 1",
        ["slot.Ring 2"] = "แหวน 2",
        ["slot.Offhand"] = "มือรอง",
        ["slot.Bag"] = "กระเป๋า",
        ["slot.Lantern"] = "ตะเกียง",
        ["skill.Mining"] = "การขุด",
        ["skill.Running"] = "การวิ่ง",
        ["skill.Melee"] = "การต่อสู้ระยะประชิด",
        ["skill.Vitality"] = "พลังชีวิต",
        ["skill.Crafting"] = "การประดิษฐ์",
        ["skill.Range"] = "การต่อสู้ระยะไกล",
        ["skill.Gardening"] = "การทำสวน",
        ["skill.Fishing"] = "การตกปลา",
        ["skill.Cooking"] = "การทำอาหาร",
        ["skill.Magic"] = "เวทมนตร์",
        ["skill.Summoning"] = "การอัญเชิญ",
        ["skill.Explosives"] = "วัตถุระเบิด",
        ["hint.equip_footer"] = "ลากของใส่ · คลิกซ้ายเลือก · คลิกขวาถอด",
        ["hint.bag_footer"] = "คลิกกลาง/Shift ล็อก · คลิกขวาดึงกลับ",
        ["hint.locked_slot"] = "[ล็อกช่อง] · คลิกกลาง/Shift+คลิก เพื่อปลด",
        ["hint.drop_slot_fmt"] = "วาง {0} -> {1}",
        ["hint.drop_bag_fmt"] = "วาง {0} -> ช่อง #{1}",
        ["hint.rclick_unequip"] = "คลิกขวาถอด",
        ["hint.lclick_pick"] = "{0} · คลิกซ้ายเลือกหรือวางของ",
        ["hint.lock_short"] = "Shift+คลิก ล็อก",
        ["hint.hotbar_lock_fmt"] = "ช่องลัด #{0} · คลิกกลาง/Shift ล็อก",
        ["hint.bag_lock_fmt"] = "กระเป๋า #{0} · คลิกกลาง/Shift ล็อก",
        ["hint.perk_click"] = "คลิกโหนดเพื่ออัป +1 แต้ม (รีเซ็ตฟรี)",
        ["hint.perk_tier_fmt"] = "ใช้แล้ว: {0} แต้ม · ครบ 4 แต้มปลดขั้นถัดไป",
        ["hint.perk_locked_fmt"] = "ล็อกอยู่: ต้องใช้ {0} แต้มในสายนี้ ({1}/{0})",
        ["notice.hud_reset"] = "รีเซ็ตตำแหน่งแถบมุมจอแล้ว",
        ["notice.recalling_fmt"] = "กำลังเรียกรวมพล {0} คน...",
        ["notice.no_online_recall"] = "ไม่มีเพื่อนร่วมทีมที่ออนไลน์อยู่",
        ["notice.spawning_all"] = "กำลังเรียกเพื่อนร่วมทีมทั้งหมด...",
        ["notice.dismissing_all"] = "กำลังเก็บเพื่อนร่วมทีมทั้งหมด...",
        ["notice.all_fight"] = "สั่งทั้งปาร์ตี้ -> สู้",
        ["notice.all_stop"] = "สั่งทั้งปาร์ตี้ -> หยุดตี",
        ["notice.no_unspent_perks"] = "ไม่มีแต้มสกิลคงเหลือ",
        ["notice.auto_perked_one_fmt"] = "{0}: อัปเพิร์กให้อัตโนมัติ {1} แต้ม!",
        ["notice.auto_perked_party_fmt"] = "อัปเพิร์กให้ทั้งทีมรวม {0} แต้ม ({1} คน)!",
        ["notice.bag_locked_fmt"] = "ล็อกกระเป๋าช่อง #{0} แล้ว (ไม่ถูกฝากเข้ากล่อง)",
        ["notice.bag_unlocked_fmt"] = "ปลดล็อกกระเป๋าช่อง #{0} แล้ว",
    };

    private static readonly Dictionary<string, string> ZhCn = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "设置",
        ["ui.info_fmt"] = ":: {0} · 信息",
        ["ui.party_settings"] = ":: 队伍设置",
        ["ui.online_fmt"] = "在线: {0}/{1}",
        ["ui.saved_auto"] = "自动保存 · 右键语言键重置Auto",
        ["ui.loading_info"] = "加载中...",
        ["ui.no_info"] = "暂无信息",
        ["ui.tab_skills"] = "技能",
        ["ui.tab_equip"] = "装备",
        ["ui.tab_bag"] = "背包",
        ["ui.state_on"] = "开",
        ["ui.state_off"] = "关",
        ["ui.state_mix"] = "混",
        ["ui.mode_fight"] = "战斗",
        ["ui.mode_idle"] = "待机",
        ["ui.mine_fmt"] = "挖矿: {0}",
        ["ui.food_fmt"] = "采集: {0}",
        ["ui.fish_fmt"] = "钓鱼: {0}",
        ["ui.spawn"] = "召唤",
        ["ui.dismiss"] = "收回",
        ["ui.fight"] = "战",
        ["ui.stop"] = "停",
        ["ui.offline"] = "离线",
        ["ui.recall"] = "召回",
        ["ui.master_header"] = "全队辅助开关",
        ["ui.all_mine_fmt"] = "全挖: {0}",
        ["ui.all_food_fmt"] = "全采: {0}",
        ["ui.all_fish_fmt"] = "全钓: {0}",
        ["ui.matrix_header"] = "队员快捷设置",
        ["ui.join_short"] = "召唤",
        ["ui.off_short"] = "休",
        ["ui.mine_short"] = "挖",
        ["ui.food_short"] = "采",
        ["ui.fish_short"] = "钓",
        ["ui.quick_stack"] = "存箱",
        ["ui.quick_stack_all"] = "一键存箱",
        ["ui.auto_perk"] = "自动加点",
        ["ui.auto_perk_all_fmt"] = "自动加点 (+{0})",
        ["ui.auto_perk_all_zero"] = "自动加点 (0)",
        ["ui.batch_header"] = "全队快捷操作",
        ["ui.spawn_all"] = "全部召唤",
        ["ui.dismiss_all"] = "全部收回",
        ["ui.fight_all"] = "全部战斗",
        ["ui.stop_all"] = "全部停止",
        ["ui.recall_all"] = "全部召回",
        ["ui.reset_hud"] = "重置界面",
        ["ui.total_pts_fmt"] = "可用点数: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · 点:{2}",
        ["ui.reset"] = "重置",
        ["ui.reset_all"] = "全部重置",
        ["ui.back"] = "< 返回",
        ["ui.unequip"] = "卸下",
        ["ui.prev"] = "上页",
        ["ui.next"] = "下页",
        ["ui.equip_unavail"] = "装备暂不可用",
        ["ui.bag_unavail"] = "背包暂不可用",
        ["ui.no_matching_items"] = "背包中没有可用物品",
        ["ui.you_tag"] = "你",
        ["ui.node_fmt"] = "节点 {0}",
        ["status.combat_assist"] = "战斗辅助 (跟随 + 作战)",
        ["status.idle"] = "待机 (暂停跟随)",
        ["status.offline"] = "离线 (点击召唤加入)",
        ["perk.rank1_pfx"] = "1级: ",
        ["perk.maxed_pfx"] = "已满: ",
        ["perk.now_next_fmt"] = "当前 {0} · 下级: ",
        ["slot.Hand"] = "主手",
        ["slot.Helm"] = "头盔",
        ["slot.Chest"] = "胸甲",
        ["slot.Legs"] = "护腿",
        ["slot.Neck"] = "项链",
        ["slot.Ring 1"] = "戒指1",
        ["slot.Ring 2"] = "戒指2",
        ["slot.Offhand"] = "副手",
        ["slot.Bag"] = "背包",
        ["slot.Lantern"] = "提灯",
        ["hint.equip_footer"] = "拖拽放入 · 左键选择 · 右键卸下",
        ["hint.bag_footer"] = "中键/Shift锁定 · 右键取回",
        ["hint.locked_slot"] = "[已锁定] · 中键/Shift解锁",
        ["hint.drop_slot_fmt"] = "放入 {0} -> {1}",
        ["hint.drop_bag_fmt"] = "放入 {0} -> 格#{1}",
        ["hint.rclick_unequip"] = "右键卸下",
        ["hint.lclick_pick"] = "{0} · 左键选择或放入",
        ["hint.lock_short"] = "Shift+点击锁定",
        ["hint.hotbar_lock_fmt"] = "快捷栏#{0} · 中键/Shift锁定",
        ["hint.bag_lock_fmt"] = "背包#{0} · 中键/Shift锁定",
        ["hint.perk_click"] = "点击节点加1点 (免费重置)",
        ["hint.perk_tier_fmt"] = "已投 {0} 点 · 每4点解锁下层",
        ["hint.perk_locked_fmt"] = "未解锁: 需在此系投入{0}点 ({1}/{0})",
        ["notice.hud_reset"] = "界面位置已重置",
        ["notice.recalling_fmt"] = "正在召回 {0} 名队友...",
        ["notice.no_online_recall"] = "没有在线队友",
        ["notice.spawning_all"] = "正在召唤全部队友...",
        ["notice.dismissing_all"] = "正在收回全部队友...",
        ["notice.all_fight"] = "全队 -> 战斗",
        ["notice.all_stop"] = "全队 -> 停止",
        ["notice.no_unspent_perks"] = "没有可用天赋点",
        ["notice.auto_perked_one_fmt"] = "{0}: 已自动加点 {1} 点!",
        ["notice.auto_perked_party_fmt"] = "全队自动加点 {0} 点 ({1} 人)!",
        ["notice.bag_locked_fmt"] = "已锁定格#{0} (存箱保留)",
        ["notice.bag_unlocked_fmt"] = "已解锁格#{0}",
    };

    private static readonly Dictionary<string, string> ZhTw = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "設定",
        ["ui.info_fmt"] = ":: {0} · 資訊",
        ["ui.party_settings"] = ":: 隊伍設定",
        ["ui.online_fmt"] = "線上: {0}/{1}",
        ["ui.saved_auto"] = "自動儲存 · 右鍵語言鍵重置Auto",
        ["ui.loading_info"] = "載入中...",
        ["ui.no_info"] = "暫無資訊",
        ["ui.tab_skills"] = "技能",
        ["ui.tab_equip"] = "裝備",
        ["ui.tab_bag"] = "背包",
        ["ui.state_on"] = "開",
        ["ui.state_off"] = "關",
        ["ui.state_mix"] = "混",
        ["ui.mode_fight"] = "戰鬥",
        ["ui.mode_idle"] = "待機",
        ["ui.mine_fmt"] = "挖礦: {0}",
        ["ui.food_fmt"] = "採集: {0}",
        ["ui.fish_fmt"] = "釣魚: {0}",
        ["ui.spawn"] = "召喚",
        ["ui.dismiss"] = "收回",
        ["ui.fight"] = "戰",
        ["ui.stop"] = "停",
        ["ui.offline"] = "離線",
        ["ui.recall"] = "召回",
        ["ui.master_header"] = "全隊輔助開關",
        ["ui.all_mine_fmt"] = "全挖: {0}",
        ["ui.all_food_fmt"] = "全採: {0}",
        ["ui.all_fish_fmt"] = "全釣: {0}",
        ["ui.matrix_header"] = "隊員快捷設定",
        ["ui.join_short"] = "召喚",
        ["ui.off_short"] = "休",
        ["ui.mine_short"] = "挖",
        ["ui.food_short"] = "採",
        ["ui.fish_short"] = "釣",
        ["ui.quick_stack"] = "存箱",
        ["ui.quick_stack_all"] = "一鍵存箱",
        ["ui.auto_perk"] = "自動配點",
        ["ui.auto_perk_all_fmt"] = "自動配點 (+{0})",
        ["ui.auto_perk_all_zero"] = "自動配點 (0)",
        ["ui.batch_header"] = "全隊快捷操作",
        ["ui.spawn_all"] = "全部召喚",
        ["ui.dismiss_all"] = "全部收回",
        ["ui.fight_all"] = "全部戰鬥",
        ["ui.stop_all"] = "全部停止",
        ["ui.recall_all"] = "全部召回",
        ["ui.reset_hud"] = "重置介面",
        ["ui.total_pts_fmt"] = "可用點數: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · 點:{2}",
        ["ui.reset"] = "重置",
        ["ui.reset_all"] = "全部重置",
        ["ui.back"] = "< 返回",
        ["ui.unequip"] = "卸下",
        ["ui.prev"] = "上頁",
        ["ui.next"] = "下頁",
        ["ui.equip_unavail"] = "裝備暫不可用",
        ["ui.bag_unavail"] = "背包暫不可用",
        ["ui.no_matching_items"] = "背包中沒有可用物品",
        ["ui.you_tag"] = "你",
        ["ui.node_fmt"] = "節點 {0}",
        ["status.combat_assist"] = "戰鬥輔助 (跟隨 + 作戰)",
        ["status.idle"] = "待機 (暫停跟隨)",
        ["status.offline"] = "離線 (點擊召喚加入)",
        ["perk.rank1_pfx"] = "1級: ",
        ["perk.maxed_pfx"] = "已滿: ",
        ["perk.now_next_fmt"] = "目前 {0} · 下級: ",
        ["slot.Hand"] = "主手",
        ["slot.Helm"] = "頭盔",
        ["slot.Chest"] = "胸甲",
        ["slot.Legs"] = "護腿",
        ["slot.Neck"] = "項鍊",
        ["slot.Ring 1"] = "戒指1",
        ["slot.Ring 2"] = "戒指2",
        ["slot.Offhand"] = "副手",
        ["slot.Bag"] = "背包",
        ["slot.Lantern"] = "提燈",
        ["hint.equip_footer"] = "拖曳放入 · 左鍵選擇 · 右鍵卸下",
        ["hint.bag_footer"] = "中鍵/Shift鎖定 · 右鍵取回",
        ["hint.locked_slot"] = "[已鎖定] · 中鍵/Shift解鎖",
        ["hint.drop_slot_fmt"] = "放入 {0} -> {1}",
        ["hint.drop_bag_fmt"] = "放入 {0} -> 格#{1}",
        ["hint.rclick_unequip"] = "右鍵卸下",
        ["hint.lclick_pick"] = "{0} · 左鍵選擇或放入",
        ["hint.lock_short"] = "Shift+點擊鎖定",
        ["hint.hotbar_lock_fmt"] = "快捷欄#{0} · 中鍵/Shift鎖定",
        ["hint.bag_lock_fmt"] = "背包#{0} · 中鍵/Shift鎖定",
        ["hint.perk_click"] = "點擊節點加1點 (免費重置)",
        ["hint.perk_tier_fmt"] = "已投 {0} 點 · 每4點解鎖下層",
        ["hint.perk_locked_fmt"] = "未解鎖: 需在此系投入{0}點 ({1}/{0})",
        ["notice.hud_reset"] = "介面位置已重置",
        ["notice.recalling_fmt"] = "正在召回 {0} 名隊友...",
        ["notice.no_online_recall"] = "沒有線上隊友",
        ["notice.spawning_all"] = "正在召喚全部隊友...",
        ["notice.dismissing_all"] = "正在收回全部隊友...",
        ["notice.all_fight"] = "全隊 -> 戰鬥",
        ["notice.all_stop"] = "全隊 -> 停止",
        ["notice.no_unspent_perks"] = "沒有可用天賦點",
        ["notice.auto_perked_one_fmt"] = "{0}: 已自動配點 {1} 點!",
        ["notice.auto_perked_party_fmt"] = "全隊自動配點 {0} 點 ({1} 人)!",
        ["notice.bag_locked_fmt"] = "已鎖定格#{0} (存箱保留)",
        ["notice.bag_unlocked_fmt"] = "已解鎖格#{0}",
    };

    private static readonly Dictionary<string, string> Ja = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "設定",
        ["ui.info_fmt"] = ":: {0} · 情報",
        ["ui.party_settings"] = ":: PT設定",
        ["ui.online_fmt"] = "参加: {0}/{1}",
        ["ui.saved_auto"] = "自動保存 · 右クリックでAuto",
        ["ui.loading_info"] = "読込中...",
        ["ui.no_info"] = "表示情報なし",
        ["ui.tab_skills"] = "スキル",
        ["ui.tab_equip"] = "装備",
        ["ui.tab_bag"] = "鞄",
        ["ui.state_on"] = "ON",
        ["ui.state_off"] = "OFF",
        ["ui.state_mix"] = "混",
        ["ui.mode_fight"] = "戦闘",
        ["ui.mode_idle"] = "待機",
        ["ui.mine_fmt"] = "採掘: {0}",
        ["ui.food_fmt"] = "採取: {0}",
        ["ui.fish_fmt"] = "釣り: {0}",
        ["ui.spawn"] = "召喚",
        ["ui.dismiss"] = "解除",
        ["ui.fight"] = "戦",
        ["ui.stop"] = "止",
        ["ui.offline"] = "休",
        ["ui.recall"] = "集合",
        ["ui.master_header"] = "PT一括アシスト",
        ["ui.all_mine_fmt"] = "全掘: {0}",
        ["ui.all_food_fmt"] = "全採: {0}",
        ["ui.all_fish_fmt"] = "全釣: {0}",
        ["ui.matrix_header"] = "個別設定",
        ["ui.join_short"] = "召喚",
        ["ui.off_short"] = "休",
        ["ui.mine_short"] = "掘",
        ["ui.food_short"] = "採",
        ["ui.fish_short"] = "釣",
        ["ui.quick_stack"] = "収納",
        ["ui.quick_stack_all"] = "一括収納",
        ["ui.auto_perk"] = "自動振分",
        ["ui.auto_perk_all_fmt"] = "自動振分 (+{0})",
        ["ui.auto_perk_all_zero"] = "自動振分 (0)",
        ["ui.batch_header"] = "一括コマンド",
        ["ui.spawn_all"] = "全員召喚",
        ["ui.dismiss_all"] = "全員解除",
        ["ui.fight_all"] = "全員戦闘",
        ["ui.stop_all"] = "全員停止",
        ["ui.recall_all"] = "全員集合",
        ["ui.reset_hud"] = "位置初期化",
        ["ui.total_pts_fmt"] = "残りP: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · P:{2}",
        ["ui.reset"] = "初期化",
        ["ui.reset_all"] = "全初期化",
        ["ui.back"] = "< 戻る",
        ["ui.unequip"] = "外す",
        ["ui.prev"] = "前",
        ["ui.next"] = "次",
        ["ui.equip_unavail"] = "装備を取得できません",
        ["ui.bag_unavail"] = "鞄を取得できません",
        ["ui.no_matching_items"] = "装備可能なアイテムなし",
        ["ui.you_tag"] = "自分",
        ["ui.node_fmt"] = "項目 {0}",
        ["status.combat_assist"] = "戦闘支援 (追従 + 攻撃)",
        ["status.idle"] = "待機中 (追従停止)",
        ["status.offline"] = "オフライン (召喚で参加)",
        ["perk.rank1_pfx"] = "Lv1: ",
        ["perk.maxed_pfx"] = "最大: ",
        ["perk.now_next_fmt"] = "現在 {0} · 次: ",
        ["slot.Hand"] = "手",
        ["slot.Helm"] = "頭",
        ["slot.Chest"] = "胴",
        ["slot.Legs"] = "脚",
        ["slot.Neck"] = "首",
        ["slot.Ring 1"] = "指1",
        ["slot.Ring 2"] = "指2",
        ["slot.Offhand"] = "左手",
        ["slot.Bag"] = "鞄",
        ["slot.Lantern"] = "灯",
        ["hint.equip_footer"] = "D&D装備 · 左選択 · 右外す",
        ["hint.bag_footer"] = "中/Shift固定 · 右回収",
        ["hint.locked_slot"] = "[固定中] · 中/Shiftで解除",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "右で外す",
        ["hint.lclick_pick"] = "{0} · 左選択/配置",
        ["hint.lock_short"] = "Shift+左固定",
        ["hint.hotbar_lock_fmt"] = "欄#{0} · 中/Shift固定",
        ["hint.bag_lock_fmt"] = "鞄#{0} · 中/Shift固定",
        ["hint.perk_click"] = "クリックで+1P (無料リセット)",
        ["hint.perk_tier_fmt"] = "使用済 {0}P · 4P毎に次段解放",
        ["hint.perk_locked_fmt"] = "未解放: {0}P必要 ({1}/{0})",
        ["notice.hud_reset"] = "HUD位置を初期化しました",
        ["notice.recalling_fmt"] = "{0}人を集合させています...",
        ["notice.no_online_recall"] = "参加中の仲間がいません",
        ["notice.spawning_all"] = "全員を召喚中...",
        ["notice.dismissing_all"] = "全員を解除中...",
        ["notice.all_fight"] = "全員 -> 戦闘",
        ["notice.all_stop"] = "全員 -> 停止",
        ["notice.no_unspent_perks"] = "未使用のPがありません",
        ["notice.auto_perked_one_fmt"] = "{0}: {1}P自動振分!",
        ["notice.auto_perked_party_fmt"] = "PT合計 {0}P振分 ({1}人)!",
        ["notice.bag_locked_fmt"] = "枠#{0}を固定しました",
        ["notice.bag_unlocked_fmt"] = "枠#{0}を解除しました",
    };

    private static readonly Dictionary<string, string> Ko = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "설정",
        ["ui.info_fmt"] = ":: {0} · 정보",
        ["ui.party_settings"] = ":: 파티 설정",
        ["ui.online_fmt"] = "접속: {0}/{1}",
        ["ui.saved_auto"] = "자동 저장 · 우클릭으로 Auto",
        ["ui.loading_info"] = "불러오는 중...",
        ["ui.no_info"] = "표시할 정보 없음",
        ["ui.tab_skills"] = "스킬",
        ["ui.tab_equip"] = "장비",
        ["ui.tab_bag"] = "가방",
        ["ui.state_on"] = "켜짐",
        ["ui.state_off"] = "꺼짐",
        ["ui.state_mix"] = "혼합",
        ["ui.mode_fight"] = "전투",
        ["ui.mode_idle"] = "대기",
        ["ui.mine_fmt"] = "채광: {0}",
        ["ui.food_fmt"] = "채집: {0}",
        ["ui.fish_fmt"] = "낚시: {0}",
        ["ui.spawn"] = "소환",
        ["ui.dismiss"] = "해제",
        ["ui.fight"] = "전투",
        ["ui.stop"] = "정지",
        ["ui.offline"] = "오프라인",
        ["ui.recall"] = "집합",
        ["ui.master_header"] = "파티 일괄 토글",
        ["ui.all_mine_fmt"] = "전체채광: {0}",
        ["ui.all_food_fmt"] = "전체채집: {0}",
        ["ui.all_fish_fmt"] = "전체낚시: {0}",
        ["ui.matrix_header"] = "개별 빠른 설정",
        ["ui.join_short"] = "소환",
        ["ui.off_short"] = "쉼",
        ["ui.mine_short"] = "채광",
        ["ui.food_short"] = "채집",
        ["ui.fish_short"] = "낚시",
        ["ui.quick_stack"] = "보관",
        ["ui.quick_stack_all"] = "일괄보관",
        ["ui.auto_perk"] = "자동특성",
        ["ui.auto_perk_all_fmt"] = "자동특성 (+{0})",
        ["ui.auto_perk_all_zero"] = "자동특성 (0)",
        ["ui.batch_header"] = "파티 일괄 명령",
        ["ui.spawn_all"] = "전체 소환",
        ["ui.dismiss_all"] = "전체 해제",
        ["ui.fight_all"] = "전체 전투",
        ["ui.stop_all"] = "전체 정지",
        ["ui.recall_all"] = "전체 집합",
        ["ui.reset_hud"] = "HUD 초기화",
        ["ui.total_pts_fmt"] = "남은 P: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · P:{2}",
        ["ui.reset"] = "초기화",
        ["ui.reset_all"] = "전체초기화",
        ["ui.back"] = "< 뒤로",
        ["ui.unequip"] = "해제",
        ["ui.prev"] = "이전",
        ["ui.next"] = "다음",
        ["ui.equip_unavail"] = "장비를 볼 수 없음",
        ["ui.bag_unavail"] = "가방을 볼 수 없음",
        ["ui.no_matching_items"] = "장착 가능한 아이템 없음",
        ["ui.you_tag"] = "나",
        ["ui.node_fmt"] = "특성 {0}",
        ["status.combat_assist"] = "전투 지원 (따라가기 + 전투)",
        ["status.idle"] = "대기 중 (따라가기 정지)",
        ["status.offline"] = "오프라인 (소환으로 참여)",
        ["perk.rank1_pfx"] = "1단계: ",
        ["perk.maxed_pfx"] = "최대: ",
        ["perk.now_next_fmt"] = "현재 {0} · 다음: ",
        ["slot.Hand"] = "손",
        ["slot.Helm"] = "투구",
        ["slot.Chest"] = "갑옷",
        ["slot.Legs"] = "바지",
        ["slot.Neck"] = "목걸이",
        ["slot.Ring 1"] = "반지1",
        ["slot.Ring 2"] = "반지2",
        ["slot.Offhand"] = "보조",
        ["slot.Bag"] = "가방",
        ["slot.Lantern"] = "등불",
        ["hint.equip_footer"] = "드래그 · 좌클릭 선택 · 우클릭 해제",
        ["hint.bag_footer"] = "휠/Shift 잠금 · 우클릭 회수",
        ["hint.locked_slot"] = "[잠김] · 휠/Shift로 해제",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "우클릭 해제",
        ["hint.lclick_pick"] = "{0} · 좌클릭 선택/배치",
        ["hint.lock_short"] = "Shift+클릭 잠금",
        ["hint.hotbar_lock_fmt"] = "슬롯#{0} · 휠/Shift 잠금",
        ["hint.bag_lock_fmt"] = "가방#{0} · 휠/Shift 잠금",
        ["hint.perk_click"] = "클릭으로 +1P (무료 초기화)",
        ["hint.perk_tier_fmt"] = "사용됨 {0}P · 4P마다 다음 단계",
        ["hint.perk_locked_fmt"] = "잠김: {0}P 필요 ({1}/{0})",
        ["notice.hud_reset"] = "HUD 위치 초기화됨",
        ["notice.recalling_fmt"] = "{0}명 집합 중...",
        ["notice.no_online_recall"] = "접속 중인 동료 없음",
        ["notice.spawning_all"] = "전체 소환 중...",
        ["notice.dismissing_all"] = "전체 해제 중...",
        ["notice.all_fight"] = "전체 -> 전투",
        ["notice.all_stop"] = "전체 -> 정지",
        ["notice.no_unspent_perks"] = "남은 특성 포인트 없음",
        ["notice.auto_perked_one_fmt"] = "{0}: {1}P 자동 배분!",
        ["notice.auto_perked_party_fmt"] = "파티 {0}P 배분 ({1}명)!",
        ["notice.bag_locked_fmt"] = "가방 #{0} 잠김",
        ["notice.bag_unlocked_fmt"] = "가방 #{0} 해제됨",
    };

    private static readonly Dictionary<string, string> Ru = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "Настр",
        ["ui.info_fmt"] = ":: {0} · Инфо",
        ["ui.party_settings"] = ":: Отряд · Настр",
        ["ui.online_fmt"] = "В сети: {0}/{1}",
        ["ui.saved_auto"] = "Автосохр. · ПКМ по языку = Auto",
        ["ui.loading_info"] = "Загрузка...",
        ["ui.no_info"] = "Нет данных",
        ["ui.tab_skills"] = "Навыки",
        ["ui.tab_equip"] = "Снаряж.",
        ["ui.tab_bag"] = "Сумка",
        ["ui.state_on"] = "ВКЛ",
        ["ui.state_off"] = "ВЫК",
        ["ui.state_mix"] = "СМЕШ",
        ["ui.mode_fight"] = "БОЙ",
        ["ui.mode_idle"] = "ЖДАТЬ",
        ["ui.mine_fmt"] = "Руда: {0}",
        ["ui.food_fmt"] = "Еда: {0}",
        ["ui.fish_fmt"] = "Рыба: {0}",
        ["ui.spawn"] = "Зов",
        ["ui.dismiss"] = "Откл",
        ["ui.fight"] = "Бой",
        ["ui.stop"] = "Стоп",
        ["ui.offline"] = "Офлайн",
        ["ui.recall"] = "Сбор",
        ["ui.master_header"] = "Общие переключатели",
        ["ui.all_mine_fmt"] = "Руда: {0}",
        ["ui.all_food_fmt"] = "Еда: {0}",
        ["ui.all_fish_fmt"] = "Рыба: {0}",
        ["ui.matrix_header"] = "Настройка по героям",
        ["ui.join_short"] = "Зов",
        ["ui.off_short"] = "Откл",
        ["ui.mine_short"] = "Руда",
        ["ui.food_short"] = "Еда",
        ["ui.fish_short"] = "Рыба",
        ["ui.quick_stack"] = "Сложить",
        ["ui.quick_stack_all"] = "Сложить всё",
        ["ui.auto_perk"] = "Авто-перк",
        ["ui.auto_perk_all_fmt"] = "Авто-перки (+{0})",
        ["ui.auto_perk_all_zero"] = "Авто-перки (0)",
        ["ui.batch_header"] = "Действия отряда",
        ["ui.spawn_all"] = "Зов всех",
        ["ui.dismiss_all"] = "Откл всех",
        ["ui.fight_all"] = "Все в бой",
        ["ui.stop_all"] = "Стоп все",
        ["ui.recall_all"] = "Сбор всех",
        ["ui.reset_hud"] = "Сброс HUD",
        ["ui.total_pts_fmt"] = "Очки: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · Оч:{2}",
        ["ui.reset"] = "Сброс",
        ["ui.reset_all"] = "Сброс всё",
        ["ui.back"] = "< Назад",
        ["ui.unequip"] = "Снять",
        ["ui.prev"] = "Пред",
        ["ui.next"] = "След",
        ["ui.equip_unavail"] = "Снаряжение недоступно",
        ["ui.bag_unavail"] = "Сумка недоступна",
        ["ui.no_matching_items"] = "Нет подходящих предметов",
        ["ui.you_tag"] = "Вы",
        ["ui.node_fmt"] = "Узел {0}",
        ["status.combat_assist"] = "Боевая помощь (след. + бой)",
        ["status.idle"] = "Ожидание (пауза)",
        ["status.offline"] = "Офлайн (нажмите Зов)",
        ["perk.rank1_pfx"] = "Ранг 1: ",
        ["perk.maxed_pfx"] = "Макс: ",
        ["perk.now_next_fmt"] = "Сейчас {0} · След: ",
        ["slot.Hand"] = "Рука",
        ["slot.Helm"] = "Шлем",
        ["slot.Chest"] = "Броня",
        ["slot.Legs"] = "Штаны",
        ["slot.Neck"] = "Шея",
        ["slot.Ring 1"] = "Кольц1",
        ["slot.Ring 2"] = "Кольц2",
        ["slot.Offhand"] = "Втор.",
        ["slot.Bag"] = "Сумка",
        ["slot.Lantern"] = "Фонарь",
        ["hint.equip_footer"] = "Перетащи · ЛКМ выбор · ПКМ снять",
        ["hint.bag_footer"] = "СКМ/Shift блок · ПКМ забрать",
        ["hint.locked_slot"] = "[Блок] · СКМ/Shift снять",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "ПКМ снять",
        ["hint.lclick_pick"] = "{0} · ЛКМ выбрать/положить",
        ["hint.lock_short"] = "Shift+ЛКМ блок",
        ["hint.hotbar_lock_fmt"] = "Слот#{0} · СКМ/Shift блок",
        ["hint.bag_lock_fmt"] = "Сумка#{0} · СКМ/Shift блок",
        ["hint.perk_click"] = "Клик +1 очко (беспл. сброс)",
        ["hint.perk_tier_fmt"] = "Вложено: {0} · 4 очка открыв. ряд",
        ["hint.perk_locked_fmt"] = "Закрыто: нужно {0} ({1}/{0})",
        ["notice.hud_reset"] = "Позиция HUD сброшена",
        ["notice.recalling_fmt"] = "Сбор {0} спутн...",
        ["notice.no_online_recall"] = "Нет спутников в сети",
        ["notice.spawning_all"] = "Призыв всех...",
        ["notice.dismissing_all"] = "Отзыв всех...",
        ["notice.all_fight"] = "Все -> Бой",
        ["notice.all_stop"] = "Все -> Стоп",
        ["notice.no_unspent_perks"] = "Нет свободных очков",
        ["notice.auto_perked_one_fmt"] = "{0}: +{1} оч. авто!",
        ["notice.auto_perked_party_fmt"] = "Отряд: +{0} оч. ({1} герое(в))!",
        ["notice.bag_locked_fmt"] = "Слот #{0} заблокирован",
        ["notice.bag_unlocked_fmt"] = "Слот #{0} разблокирован",
    };

    private static readonly Dictionary<string, string> De = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "Cfg",
        ["ui.info_fmt"] = ":: {0} · Info",
        ["ui.party_settings"] = ":: Team · Cfg",
        ["ui.online_fmt"] = "Aktiv: {0}/{1}",
        ["ui.saved_auto"] = "Auto-Save · R-Klick Sprache=Auto",
        ["ui.loading_info"] = "Lade...",
        ["ui.no_info"] = "Keine Daten",
        ["ui.tab_skills"] = "Skills",
        ["ui.tab_equip"] = "Ausrüst.",
        ["ui.tab_bag"] = "Tasche",
        ["ui.state_on"] = "AN",
        ["ui.state_off"] = "AUS",
        ["ui.state_mix"] = "MIX",
        ["ui.mode_fight"] = "KAMPF",
        ["ui.mode_idle"] = "RUHE",
        ["ui.mine_fmt"] = "Erz: {0}",
        ["ui.food_fmt"] = "Kost: {0}",
        ["ui.fish_fmt"] = "Fisch: {0}",
        ["ui.spawn"] = "Ruf",
        ["ui.dismiss"] = "Aus",
        ["ui.fight"] = "Kampf",
        ["ui.stop"] = "Stop",
        ["ui.offline"] = "Off",
        ["ui.recall"] = "Sammeln",
        ["ui.master_header"] = "Team-Schalter",
        ["ui.all_mine_fmt"] = "Erz: {0}",
        ["ui.all_food_fmt"] = "Kost: {0}",
        ["ui.all_fish_fmt"] = "Fisch: {0}",
        ["ui.matrix_header"] = "Einzel-Steuerung",
        ["ui.join_short"] = "Ruf",
        ["ui.off_short"] = "Aus",
        ["ui.mine_short"] = "Erz",
        ["ui.food_short"] = "Kost",
        ["ui.fish_short"] = "Fisch",
        ["ui.quick_stack"] = "Lagern",
        ["ui.quick_stack_all"] = "Alles lagern",
        ["ui.auto_perk"] = "Auto-Perk",
        ["ui.auto_perk_all_fmt"] = "Auto-Perks (+{0})",
        ["ui.auto_perk_all_zero"] = "Auto-Perks (0)",
        ["ui.batch_header"] = "Team-Aktionen",
        ["ui.spawn_all"] = "Alle rufen",
        ["ui.dismiss_all"] = "Alle aus",
        ["ui.fight_all"] = "Alle Kampf",
        ["ui.stop_all"] = "Alle Stop",
        ["ui.recall_all"] = "Alle her",
        ["ui.reset_hud"] = "HUD Reset",
        ["ui.total_pts_fmt"] = "Punkte: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · P:{2}",
        ["ui.reset"] = "Reset",
        ["ui.reset_all"] = "Reset all",
        ["ui.back"] = "< Zurück",
        ["ui.unequip"] = "Abl.",
        ["ui.prev"] = "Zur.",
        ["ui.next"] = "Vor",
        ["ui.equip_unavail"] = "Ausrüstung nicht verfügbar",
        ["ui.bag_unavail"] = "Tasche nicht verfügbar",
        ["ui.no_matching_items"] = "Keine passenden Items",
        ["ui.you_tag"] = "Du",
        ["ui.node_fmt"] = "Knoten {0}",
        ["status.combat_assist"] = "Kampfhilfe (folgen + kämpfen)",
        ["status.idle"] = "Ruhe (Folgen pausiert)",
        ["status.offline"] = "Offline (Ruf zum Beitreten)",
        ["perk.rank1_pfx"] = "Rang 1: ",
        ["perk.maxed_pfx"] = "Max: ",
        ["perk.now_next_fmt"] = "Jetzt {0} · Näch.: ",
        ["slot.Hand"] = "Hand",
        ["slot.Helm"] = "Helm",
        ["slot.Chest"] = "Brust",
        ["slot.Legs"] = "Beine",
        ["slot.Neck"] = "Hals",
        ["slot.Ring 1"] = "Ring 1",
        ["slot.Ring 2"] = "Ring 2",
        ["slot.Offhand"] = "Neben",
        ["slot.Bag"] = "Tasche",
        ["slot.Lantern"] = "Lampe",
        ["hint.equip_footer"] = "Ziehen · L-Klick · R-Klick ableg.",
        ["hint.bag_footer"] = "M/Shift sperren · R-Klick zurück",
        ["hint.locked_slot"] = "[Gesperrt] · M/Shift entsperren",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "R-Klick ablegen",
        ["hint.lclick_pick"] = "{0} · L-Klick wählen/ablegen",
        ["hint.lock_short"] = "Shift+Klick sperr.",
        ["hint.hotbar_lock_fmt"] = "Leiste#{0} · M/Shift sperren",
        ["hint.bag_lock_fmt"] = "Tasche#{0} · M/Shift sperren",
        ["hint.perk_click"] = "Klick +1P (Gratis-Reset)",
        ["hint.perk_tier_fmt"] = "Ausgeg.: {0}P · 4P je Reihe",
        ["hint.perk_locked_fmt"] = "Gesperrt: {0}P nötig ({1}/{0})",
        ["notice.hud_reset"] = "HUD-Position zurückgesetzt",
        ["notice.recalling_fmt"] = "Rufe {0} Begleiter...",
        ["notice.no_online_recall"] = "Keine aktiven Begleiter",
        ["notice.spawning_all"] = "Rufe alle Begleiter...",
        ["notice.dismissing_all"] = "Entlasse alle Begleiter...",
        ["notice.all_fight"] = "Alle -> Kampf",
        ["notice.all_stop"] = "Alle -> Stop",
        ["notice.no_unspent_perks"] = "Keine freien Perkpunkte",
        ["notice.auto_perked_one_fmt"] = "{0}: {1}P auto-verteilt!",
        ["notice.auto_perked_party_fmt"] = "Team: {0}P verteilt ({1})!",
        ["notice.bag_locked_fmt"] = "Slot #{0} gesperrt",
        ["notice.bag_unlocked_fmt"] = "Slot #{0} entsperrt",
    };

    private static readonly Dictionary<string, string> Fr = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "Cfg",
        ["ui.info_fmt"] = ":: {0} · Info",
        ["ui.party_settings"] = ":: Équipe · Cfg",
        ["ui.online_fmt"] = "En ligne: {0}/{1}",
        ["ui.saved_auto"] = "Auto-sauv. · Clic D langue=Auto",
        ["ui.loading_info"] = "Chargement...",
        ["ui.no_info"] = "Aucune info",
        ["ui.tab_skills"] = "Compét.",
        ["ui.tab_equip"] = "Équip.",
        ["ui.tab_bag"] = "Sac",
        ["ui.state_on"] = "ON",
        ["ui.state_off"] = "OFF",
        ["ui.state_mix"] = "MIX",
        ["ui.mode_fight"] = "COMBAT",
        ["ui.mode_idle"] = "REPOS",
        ["ui.mine_fmt"] = "Mine: {0}",
        ["ui.food_fmt"] = "Récolte: {0}",
        ["ui.fish_fmt"] = "Pêche: {0}",
        ["ui.spawn"] = "Appel",
        ["ui.dismiss"] = "Repos",
        ["ui.fight"] = "Combat",
        ["ui.stop"] = "Stop",
        ["ui.offline"] = "Off",
        ["ui.recall"] = "Rappel",
        ["ui.master_header"] = "Interrupteurs d'équipe",
        ["ui.all_mine_fmt"] = "Mine: {0}",
        ["ui.all_food_fmt"] = "Récolte: {0}",
        ["ui.all_fish_fmt"] = "Pêche: {0}",
        ["ui.matrix_header"] = "Réglages par membre",
        ["ui.join_short"] = "Appel",
        ["ui.off_short"] = "Repos",
        ["ui.mine_short"] = "Mine",
        ["ui.food_short"] = "Réc.",
        ["ui.fish_short"] = "Pêche",
        ["ui.quick_stack"] = "Ranger",
        ["ui.quick_stack_all"] = "Tout ranger",
        ["ui.auto_perk"] = "Auto-Tal.",
        ["ui.auto_perk_all_fmt"] = "Auto-Talents (+{0})",
        ["ui.auto_perk_all_zero"] = "Auto-Talents (0)",
        ["ui.batch_header"] = "Actions d'équipe",
        ["ui.spawn_all"] = "Tout appeler",
        ["ui.dismiss_all"] = "Tout ranger",
        ["ui.fight_all"] = "Tous combat",
        ["ui.stop_all"] = "Tous stop",
        ["ui.recall_all"] = "Tout rappel",
        ["ui.reset_hud"] = "Reset HUD",
        ["ui.total_pts_fmt"] = "Points: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · P:{2}",
        ["ui.reset"] = "Reset",
        ["ui.reset_all"] = "Reset tout",
        ["ui.back"] = "< Retour",
        ["ui.unequip"] = "Retirer",
        ["ui.prev"] = "Préc.",
        ["ui.next"] = "Suiv.",
        ["ui.equip_unavail"] = "Équipement indisponible",
        ["ui.bag_unavail"] = "Sac indisponible",
        ["ui.no_matching_items"] = "Aucun objet compatible",
        ["ui.you_tag"] = "Vous",
        ["ui.node_fmt"] = "Nœud {0}",
        ["status.combat_assist"] = "Combat (suivre + attaquer)",
        ["status.idle"] = "Repos (suivi en pause)",
        ["status.offline"] = "Hors ligne (Appel pour joindre)",
        ["perk.rank1_pfx"] = "Rang 1: ",
        ["perk.maxed_pfx"] = "Max: ",
        ["perk.now_next_fmt"] = "Actuel {0} · Suiv.: ",
        ["slot.Hand"] = "Main",
        ["slot.Helm"] = "Casque",
        ["slot.Chest"] = "Plastron",
        ["slot.Legs"] = "Jamb.",
        ["slot.Neck"] = "Cou",
        ["slot.Ring 1"] = "Ann. 1",
        ["slot.Ring 2"] = "Ann. 2",
        ["slot.Offhand"] = "Sec.",
        ["slot.Bag"] = "Sac",
        ["slot.Lantern"] = "Lant.",
        ["hint.equip_footer"] = "Glisser · Clic G choix · Clic D ret.",
        ["hint.bag_footer"] = "M/Shift verr. · Clic D repr.",
        ["hint.locked_slot"] = "[Verrou] · M/Shift déverr.",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "Clic D retirer",
        ["hint.lclick_pick"] = "{0} · Clic G choisir/poser",
        ["hint.lock_short"] = "Shift+Clic verr.",
        ["hint.hotbar_lock_fmt"] = "Barre#{0} · M/Shift verr.",
        ["hint.bag_lock_fmt"] = "Sac#{0} · M/Shift verr.",
        ["hint.perk_click"] = "Clic +1P (reset gratuit)",
        ["hint.perk_tier_fmt"] = "Dépensé: {0}P · 4P par palier",
        ["hint.perk_locked_fmt"] = "Verrou: {0}P requis ({1}/{0})",
        ["notice.hud_reset"] = "Position HUD réinitialisée",
        ["notice.recalling_fmt"] = "Rappel de {0} allié(s)...",
        ["notice.no_online_recall"] = "Aucun allié en ligne",
        ["notice.spawning_all"] = "Appel de toute l'équipe...",
        ["notice.dismissing_all"] = "Renvoi de toute l'équipe...",
        ["notice.all_fight"] = "Tous -> Combat",
        ["notice.all_stop"] = "Tous -> Stop",
        ["notice.no_unspent_perks"] = "Aucun point libre",
        ["notice.auto_perked_one_fmt"] = "{0}: {1}P auto-attribué(s)!",
        ["notice.auto_perked_party_fmt"] = "Équipe: {0}P attribués ({1})!",
        ["notice.bag_locked_fmt"] = "Case #{0} verrouillée",
        ["notice.bag_unlocked_fmt"] = "Case #{0} déverrouillée",
    };

    private static readonly Dictionary<string, string> It = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "Cfg",
        ["ui.info_fmt"] = ":: {0} · Info",
        ["ui.party_settings"] = ":: Team · Cfg",
        ["ui.online_fmt"] = "Online: {0}/{1}",
        ["ui.saved_auto"] = "Auto-salva · Clic D lingua=Auto",
        ["ui.loading_info"] = "Caricamento...",
        ["ui.no_info"] = "Nessuna info",
        ["ui.tab_skills"] = "Abilità",
        ["ui.tab_equip"] = "Equip.",
        ["ui.tab_bag"] = "Zaino",
        ["ui.state_on"] = "ON",
        ["ui.state_off"] = "OFF",
        ["ui.state_mix"] = "MIX",
        ["ui.mode_fight"] = "LOTTA",
        ["ui.mode_idle"] = "PAUSA",
        ["ui.mine_fmt"] = "Scava: {0}",
        ["ui.food_fmt"] = "Cibo: {0}",
        ["ui.fish_fmt"] = "Pesca: {0}",
        ["ui.spawn"] = "Chiama",
        ["ui.dismiss"] = "Off",
        ["ui.fight"] = "Lotta",
        ["ui.stop"] = "Stop",
        ["ui.offline"] = "Off",
        ["ui.recall"] = "Richiama",
        ["ui.master_header"] = "Interruttori team",
        ["ui.all_mine_fmt"] = "Scava: {0}",
        ["ui.all_food_fmt"] = "Cibo: {0}",
        ["ui.all_fish_fmt"] = "Pesca: {0}",
        ["ui.matrix_header"] = "Controllo rapido",
        ["ui.join_short"] = "Chiama",
        ["ui.off_short"] = "Off",
        ["ui.mine_short"] = "Scava",
        ["ui.food_short"] = "Cibo",
        ["ui.fish_short"] = "Pesca",
        ["ui.quick_stack"] = "Deposita",
        ["ui.quick_stack_all"] = "Deposita tutto",
        ["ui.auto_perk"] = "Auto-Tal.",
        ["ui.auto_perk_all_fmt"] = "Auto-Talenti (+{0})",
        ["ui.auto_perk_all_zero"] = "Auto-Talenti (0)",
        ["ui.batch_header"] = "Azioni di gruppo",
        ["ui.spawn_all"] = "Chiama tutti",
        ["ui.dismiss_all"] = "Rimuovi tutti",
        ["ui.fight_all"] = "Tutti lotta",
        ["ui.stop_all"] = "Tutti stop",
        ["ui.recall_all"] = "Richiama tutti",
        ["ui.reset_hud"] = "Reset HUD",
        ["ui.total_pts_fmt"] = "Punti: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · P:{2}",
        ["ui.reset"] = "Reset",
        ["ui.reset_all"] = "Reset tutto",
        ["ui.back"] = "< Indietro",
        ["ui.unequip"] = "Togli",
        ["ui.prev"] = "Prec.",
        ["ui.next"] = "Succ.",
        ["ui.equip_unavail"] = "Equip. non disponibile",
        ["ui.bag_unavail"] = "Zaino non disponibile",
        ["ui.no_matching_items"] = "Nessun oggetto adatto",
        ["ui.you_tag"] = "Tu",
        ["ui.node_fmt"] = "Nodo {0}",
        ["status.combat_assist"] = "Assist. combattimento (segui + lotta)",
        ["status.idle"] = "Pausa (seguito fermo)",
        ["status.offline"] = "Offline (premi Chiama)",
        ["perk.rank1_pfx"] = "Grado 1: ",
        ["perk.maxed_pfx"] = "Max: ",
        ["perk.now_next_fmt"] = "Ora {0} · Succ.: ",
        ["slot.Hand"] = "Mano",
        ["slot.Helm"] = "Elmo",
        ["slot.Chest"] = "Petto",
        ["slot.Legs"] = "Gambe",
        ["slot.Neck"] = "Collo",
        ["slot.Ring 1"] = "Anel.1",
        ["slot.Ring 2"] = "Anel.2",
        ["slot.Offhand"] = "Sec.",
        ["slot.Bag"] = "Zaino",
        ["slot.Lantern"] = "Lant.",
        ["hint.equip_footer"] = "Trascina · Clic S scegli · Clic D togli",
        ["hint.bag_footer"] = "M/Shift blocca · Clic D prendi",
        ["hint.locked_slot"] = "[Bloccato] · M/Shift sblocca",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "Clic D togli",
        ["hint.lclick_pick"] = "{0} · Clic S scegli/metti",
        ["hint.lock_short"] = "Shift+Clic bl.",
        ["hint.hotbar_lock_fmt"] = "Barra#{0} · M/Shift blocca",
        ["hint.bag_lock_fmt"] = "Zaino#{0} · M/Shift blocca",
        ["hint.perk_click"] = "Clic +1P (reset gratis)",
        ["hint.perk_tier_fmt"] = "Spesi: {0}P · 4P per riga",
        ["hint.perk_locked_fmt"] = "Bloccato: servono {0}P ({1}/{0})",
        ["notice.hud_reset"] = "Posizione HUD reimpostata",
        ["notice.recalling_fmt"] = "Richiamo {0} alleati...",
        ["notice.no_online_recall"] = "Nessun alleato online",
        ["notice.spawning_all"] = "Chiamata di tutti...",
        ["notice.dismissing_all"] = "Rimozione di tutti...",
        ["notice.all_fight"] = "Tutti -> Lotta",
        ["notice.all_stop"] = "Tutti -> Stop",
        ["notice.no_unspent_perks"] = "Nessun punto libero",
        ["notice.auto_perked_one_fmt"] = "{0}: {1}P auto-assegnati!",
        ["notice.auto_perked_party_fmt"] = "Team: {0}P assegnati ({1})!",
        ["notice.bag_locked_fmt"] = "Slot #{0} bloccato",
        ["notice.bag_unlocked_fmt"] = "Slot #{0} sbloccato",
    };

    private static readonly Dictionary<string, string> PtBr = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "Cfg",
        ["ui.info_fmt"] = ":: {0} · Info",
        ["ui.party_settings"] = ":: Grupo · Cfg",
        ["ui.online_fmt"] = "Online: {0}/{1}",
        ["ui.saved_auto"] = "Auto-salvo · Botão D idioma=Auto",
        ["ui.loading_info"] = "Carregando...",
        ["ui.no_info"] = "Sem dados",
        ["ui.tab_skills"] = "Habil.",
        ["ui.tab_equip"] = "Equip.",
        ["ui.tab_bag"] = "Bolsa",
        ["ui.state_on"] = "ON",
        ["ui.state_off"] = "OFF",
        ["ui.state_mix"] = "MIX",
        ["ui.mode_fight"] = "LUTA",
        ["ui.mode_idle"] = "PAUSA",
        ["ui.mine_fmt"] = "Minerar: {0}",
        ["ui.food_fmt"] = "Colher: {0}",
        ["ui.fish_fmt"] = "Pescar: {0}",
        ["ui.spawn"] = "Chamar",
        ["ui.dismiss"] = "Off",
        ["ui.fight"] = "Lutar",
        ["ui.stop"] = "Parar",
        ["ui.offline"] = "Off",
        ["ui.recall"] = "Reunir",
        ["ui.master_header"] = "Controles do grupo",
        ["ui.all_mine_fmt"] = "Minerar: {0}",
        ["ui.all_food_fmt"] = "Colher: {0}",
        ["ui.all_fish_fmt"] = "Pescar: {0}",
        ["ui.matrix_header"] = "Ajuste por membro",
        ["ui.join_short"] = "Chamar",
        ["ui.off_short"] = "Off",
        ["ui.mine_short"] = "Miner",
        ["ui.food_short"] = "Colh.",
        ["ui.fish_short"] = "Pesca",
        ["ui.quick_stack"] = "Guardar",
        ["ui.quick_stack_all"] = "Guardar tudo",
        ["ui.auto_perk"] = "Auto-Tal.",
        ["ui.auto_perk_all_fmt"] = "Auto-Talentos (+{0})",
        ["ui.auto_perk_all_zero"] = "Auto-Talentos (0)",
        ["ui.batch_header"] = "Ações do grupo",
        ["ui.spawn_all"] = "Chamar todos",
        ["ui.dismiss_all"] = "Tirar todos",
        ["ui.fight_all"] = "Todos lutar",
        ["ui.stop_all"] = "Todos parar",
        ["ui.recall_all"] = "Reunir todos",
        ["ui.reset_hud"] = "Reset HUD",
        ["ui.total_pts_fmt"] = "Pontos: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · P:{2}",
        ["ui.reset"] = "Reset",
        ["ui.reset_all"] = "Reset tudo",
        ["ui.back"] = "< Voltar",
        ["ui.unequip"] = "Tirar",
        ["ui.prev"] = "Ant.",
        ["ui.next"] = "Próx.",
        ["ui.equip_unavail"] = "Equip. indisponível",
        ["ui.bag_unavail"] = "Bolsa indisponível",
        ["ui.no_matching_items"] = "Nenhum item compatível",
        ["ui.you_tag"] = "Você",
        ["ui.node_fmt"] = "Nó {0}",
        ["status.combat_assist"] = "Combate (seguir + lutar)",
        ["status.idle"] = "Pausa (seguimento parado)",
        ["status.offline"] = "Offline (clique Chamar)",
        ["perk.rank1_pfx"] = "Nível 1: ",
        ["perk.maxed_pfx"] = "Máx: ",
        ["perk.now_next_fmt"] = "Atual {0} · Próx.: ",
        ["slot.Hand"] = "Mão",
        ["slot.Helm"] = "Elmo",
        ["slot.Chest"] = "Peito",
        ["slot.Legs"] = "Pernas",
        ["slot.Neck"] = "Colar",
        ["slot.Ring 1"] = "Anel 1",
        ["slot.Ring 2"] = "Anel 2",
        ["slot.Offhand"] = "Sec.",
        ["slot.Bag"] = "Bolsa",
        ["slot.Lantern"] = "Lant.",
        ["hint.equip_footer"] = "Arrastar · Clic E escolhe · Clic D tira",
        ["hint.bag_footer"] = "M/Shift travar · Clic D pegar",
        ["hint.locked_slot"] = "[Travado] · M/Shift destravar",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "Clic D tirar",
        ["hint.lclick_pick"] = "{0} · Clic E escolhe/põe",
        ["hint.lock_short"] = "Shift+Clic trava",
        ["hint.hotbar_lock_fmt"] = "Barra#{0} · M/Shift trava",
        ["hint.bag_lock_fmt"] = "Bolsa#{0} · M/Shift trava",
        ["hint.perk_click"] = "Clique +1P (reset grátis)",
        ["hint.perk_tier_fmt"] = "Gasto: {0}P · 4P por linha",
        ["hint.perk_locked_fmt"] = "Travado: requer {0}P ({1}/{0})",
        ["notice.hud_reset"] = "Posição do HUD resetada",
        ["notice.recalling_fmt"] = "Reunindo {0} aliado(s)...",
        ["notice.no_online_recall"] = "Nenhum aliado online",
        ["notice.spawning_all"] = "Chamando todos...",
        ["notice.dismissing_all"] = "Removendo todos...",
        ["notice.all_fight"] = "Todos -> Lutar",
        ["notice.all_stop"] = "Todos -> Parar",
        ["notice.no_unspent_perks"] = "Sem pontos livres",
        ["notice.auto_perked_one_fmt"] = "{0}: {1}P auto-aplicados!",
        ["notice.auto_perked_party_fmt"] = "Grupo: {0}P aplicados ({1})!",
        ["notice.bag_locked_fmt"] = "Slot #{0} travado",
        ["notice.bag_unlocked_fmt"] = "Slot #{0} destravado",
    };

    private static readonly Dictionary<string, string> Es = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "Cfg",
        ["ui.info_fmt"] = ":: {0} · Info",
        ["ui.party_settings"] = ":: Grupo · Cfg",
        ["ui.online_fmt"] = "Online: {0}/{1}",
        ["ui.saved_auto"] = "Auto-guardado · Clic D idioma=Auto",
        ["ui.loading_info"] = "Cargando...",
        ["ui.no_info"] = "Sin datos",
        ["ui.tab_skills"] = "Habil.",
        ["ui.tab_equip"] = "Equipo",
        ["ui.tab_bag"] = "Bolsa",
        ["ui.state_on"] = "ON",
        ["ui.state_off"] = "OFF",
        ["ui.state_mix"] = "MIX",
        ["ui.mode_fight"] = "LUCHA",
        ["ui.mode_idle"] = "PAUSA",
        ["ui.mine_fmt"] = "Minar: {0}",
        ["ui.food_fmt"] = "Forraje: {0}",
        ["ui.fish_fmt"] = "Pescar: {0}",
        ["ui.spawn"] = "Llamar",
        ["ui.dismiss"] = "Off",
        ["ui.fight"] = "Luchar",
        ["ui.stop"] = "Parar",
        ["ui.offline"] = "Off",
        ["ui.recall"] = "Reunir",
        ["ui.master_header"] = "Controles del grupo",
        ["ui.all_mine_fmt"] = "Minar: {0}",
        ["ui.all_food_fmt"] = "Forraje: {0}",
        ["ui.all_fish_fmt"] = "Pescar: {0}",
        ["ui.matrix_header"] = "Ajuste por miembro",
        ["ui.join_short"] = "Llamar",
        ["ui.off_short"] = "Off",
        ["ui.mine_short"] = "Minar",
        ["ui.food_short"] = "Com.",
        ["ui.fish_short"] = "Pesca",
        ["ui.quick_stack"] = "Guardar",
        ["ui.quick_stack_all"] = "Guardar todo",
        ["ui.auto_perk"] = "Auto-Tal.",
        ["ui.auto_perk_all_fmt"] = "Auto-Talentos (+{0})",
        ["ui.auto_perk_all_zero"] = "Auto-Talentos (0)",
        ["ui.batch_header"] = "Acciones del grupo",
        ["ui.spawn_all"] = "Llamar todos",
        ["ui.dismiss_all"] = "Quitar todos",
        ["ui.fight_all"] = "Todos lucha",
        ["ui.stop_all"] = "Todos parar",
        ["ui.recall_all"] = "Reunir todos",
        ["ui.reset_hud"] = "Reset HUD",
        ["ui.total_pts_fmt"] = "Puntos: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · P:{2}",
        ["ui.reset"] = "Reset",
        ["ui.reset_all"] = "Reset todo",
        ["ui.back"] = "< Atrás",
        ["ui.unequip"] = "Quitar",
        ["ui.prev"] = "Ant.",
        ["ui.next"] = "Sig.",
        ["ui.equip_unavail"] = "Equipo no disponible",
        ["ui.bag_unavail"] = "Bolsa no disponible",
        ["ui.no_matching_items"] = "Sin objetos compatibles",
        ["ui.you_tag"] = "Tú",
        ["ui.node_fmt"] = "Nodo {0}",
        ["status.combat_assist"] = "Combate (seguir + luchar)",
        ["status.idle"] = "Pausa (seguimiento detenido)",
        ["status.offline"] = "Offline (pulsa Llamar)",
        ["perk.rank1_pfx"] = "Rango 1: ",
        ["perk.maxed_pfx"] = "Máx: ",
        ["perk.now_next_fmt"] = "Ahora {0} · Sig.: ",
        ["slot.Hand"] = "Mano",
        ["slot.Helm"] = "Yelmo",
        ["slot.Chest"] = "Pecho",
        ["slot.Legs"] = "Piern.",
        ["slot.Neck"] = "Cuello",
        ["slot.Ring 1"] = "Anil.1",
        ["slot.Ring 2"] = "Anil.2",
        ["slot.Offhand"] = "Sec.",
        ["slot.Bag"] = "Bolsa",
        ["slot.Lantern"] = "Lint.",
        ["hint.equip_footer"] = "Arrastrar · Clic I elige · Clic D quita",
        ["hint.bag_footer"] = "M/Shift bloq. · Clic D tomar",
        ["hint.locked_slot"] = "[Bloq.] · M/Shift desbloq.",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "Clic D quitar",
        ["hint.lclick_pick"] = "{0} · Clic I elegir/poner",
        ["hint.lock_short"] = "Shift+Clic bloq.",
        ["hint.hotbar_lock_fmt"] = "Barra#{0} · M/Shift bloq.",
        ["hint.bag_lock_fmt"] = "Bolsa#{0} · M/Shift bloq.",
        ["hint.perk_click"] = "Clic +1P (reset gratis)",
        ["hint.perk_tier_fmt"] = "Gastado: {0}P · 4P por fila",
        ["hint.perk_locked_fmt"] = "Bloq.: requiere {0}P ({1}/{0})",
        ["notice.hud_reset"] = "Posición del HUD reiniciada",
        ["notice.recalling_fmt"] = "Reuniendo {0} aliado(s)...",
        ["notice.no_online_recall"] = "No hay aliados en línea",
        ["notice.spawning_all"] = "Llamando a todos...",
        ["notice.dismissing_all"] = "Quitando a todos...",
        ["notice.all_fight"] = "Todos -> Luchar",
        ["notice.all_stop"] = "Todos -> Parar",
        ["notice.no_unspent_perks"] = "Sin puntos libres",
        ["notice.auto_perked_one_fmt"] = "{0}: {1}P auto-asignados!",
        ["notice.auto_perked_party_fmt"] = "Grupo: {0}P asignados ({1})!",
        ["notice.bag_locked_fmt"] = "Casilla #{0} bloqueada",
        ["notice.bag_unlocked_fmt"] = "Casilla #{0} desbloqueada",
    };

    private static readonly Dictionary<string, string> Pl = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "Cfg",
        ["ui.info_fmt"] = ":: {0} · Info",
        ["ui.party_settings"] = ":: Team · Cfg",
        ["ui.online_fmt"] = "Online: {0}/{1}",
        ["ui.saved_auto"] = "Auto-zapis · PPM język=Auto",
        ["ui.loading_info"] = "Ładowanie...",
        ["ui.no_info"] = "Brak danych",
        ["ui.tab_skills"] = "Umiej.",
        ["ui.tab_equip"] = "Ekwip.",
        ["ui.tab_bag"] = "Torba",
        ["ui.state_on"] = "WŁ",
        ["ui.state_off"] = "WYŁ",
        ["ui.state_mix"] = "MIX",
        ["ui.mode_fight"] = "WALKA",
        ["ui.mode_idle"] = "STÓJ",
        ["ui.mine_fmt"] = "Kop: {0}",
        ["ui.food_fmt"] = "Zbier.: {0}",
        ["ui.fish_fmt"] = "Ryby: {0}",
        ["ui.spawn"] = "Przyzw.",
        ["ui.dismiss"] = "Odwoł.",
        ["ui.fight"] = "Walka",
        ["ui.stop"] = "Stop",
        ["ui.offline"] = "Off",
        ["ui.recall"] = "Zbiórka",
        ["ui.master_header"] = "Przełączniki drużyny",
        ["ui.all_mine_fmt"] = "Kop: {0}",
        ["ui.all_food_fmt"] = "Zbier.: {0}",
        ["ui.all_fish_fmt"] = "Ryby: {0}",
        ["ui.matrix_header"] = "Ustawienia członków",
        ["ui.join_short"] = "Przyzw.",
        ["ui.off_short"] = "Off",
        ["ui.mine_short"] = "Kop",
        ["ui.food_short"] = "Zbiór",
        ["ui.fish_short"] = "Ryby",
        ["ui.quick_stack"] = "Odłóż",
        ["ui.quick_stack_all"] = "Odłóż wszystko",
        ["ui.auto_perk"] = "Auto-Tal.",
        ["ui.auto_perk_all_fmt"] = "Auto-Talenty (+{0})",
        ["ui.auto_perk_all_zero"] = "Auto-Talenty (0)",
        ["ui.batch_header"] = "Akcje drużyny",
        ["ui.spawn_all"] = "Przyzw. wsz.",
        ["ui.dismiss_all"] = "Odwoł. wsz.",
        ["ui.fight_all"] = "Wszyscy wal.",
        ["ui.stop_all"] = "Wszyscy stop",
        ["ui.recall_all"] = "Zbiórka wsz.",
        ["ui.reset_hud"] = "Reset HUD",
        ["ui.total_pts_fmt"] = "Punkty: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · P:{2}",
        ["ui.reset"] = "Reset",
        ["ui.reset_all"] = "Reset wsz.",
        ["ui.back"] = "< Wróć",
        ["ui.unequip"] = "Zdejm.",
        ["ui.prev"] = "Poprz.",
        ["ui.next"] = "Nast.",
        ["ui.equip_unavail"] = "Ekwipunek niedostępny",
        ["ui.bag_unavail"] = "Torba niedostępna",
        ["ui.no_matching_items"] = "Brak pasujących przedmiotów",
        ["ui.you_tag"] = "Ty",
        ["ui.node_fmt"] = "Węzeł {0}",
        ["status.combat_assist"] = "Wsparcie (podążaj + walka)",
        ["status.idle"] = "Postój (pauza)",
        ["status.offline"] = "Offline (kliknij Przyzw.)",
        ["perk.rank1_pfx"] = "Ranga 1: ",
        ["perk.maxed_pfx"] = "Maks: ",
        ["perk.now_next_fmt"] = "Teraz {0} · Nast.: ",
        ["slot.Hand"] = "Ręka",
        ["slot.Helm"] = "Hełm",
        ["slot.Chest"] = "Zbroja",
        ["slot.Legs"] = "Nogi",
        ["slot.Neck"] = "Szyja",
        ["slot.Ring 1"] = "Pierś.1",
        ["slot.Ring 2"] = "Pierś.2",
        ["slot.Offhand"] = "Druga",
        ["slot.Bag"] = "Torba",
        ["slot.Lantern"] = "Lat.",
        ["hint.equip_footer"] = "Przeciągnij · LPM wyb. · PPM zd.",
        ["hint.bag_footer"] = "M/Shift blok. · PPM zabierz",
        ["hint.locked_slot"] = "[Zablok.] · M/Shift odblok.",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "PPM zdejmij",
        ["hint.lclick_pick"] = "{0} · LPM wybierz/włóż",
        ["hint.lock_short"] = "Shift+LPM blok.",
        ["hint.hotbar_lock_fmt"] = "Pasek#{0} · M/Shift blok.",
        ["hint.bag_lock_fmt"] = "Torba#{0} · M/Shift blok.",
        ["hint.perk_click"] = "Klik +1P (darmowy reset)",
        ["hint.perk_tier_fmt"] = "Wydano: {0}P · 4P na rząd",
        ["hint.perk_locked_fmt"] = "Zablok.: wymaga {0}P ({1}/{0})",
        ["notice.hud_reset"] = "Pozycja HUD zresetowana",
        ["notice.recalling_fmt"] = "Zbiórka {0} tow...",
        ["notice.no_online_recall"] = "Brak towarzyszy online",
        ["notice.spawning_all"] = "Przyzywanie wszystkich...",
        ["notice.dismissing_all"] = "Odwoływanie wszystkich...",
        ["notice.all_fight"] = "Wszyscy -> Walka",
        ["notice.all_stop"] = "Wszyscy -> Stop",
        ["notice.no_unspent_perks"] = "Brak wolnych punktów",
        ["notice.auto_perked_one_fmt"] = "{0}: +{1}P auto!",
        ["notice.auto_perked_party_fmt"] = "Team: +{0}P ({1})!",
        ["notice.bag_locked_fmt"] = "Slot #{0} zablokowany",
        ["notice.bag_unlocked_fmt"] = "Slot #{0} odblokowany",
    };

    private static readonly Dictionary<string, string> Uk = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ui.cfg"] = "Нал",
        ["ui.info_fmt"] = ":: {0} · Інфо",
        ["ui.party_settings"] = ":: Загін · Нал",
        ["ui.online_fmt"] = "Онлайн: {0}/{1}",
        ["ui.saved_auto"] = "Автозб. · ПКМ мова = Auto",
        ["ui.loading_info"] = "Завантаж...",
        ["ui.no_info"] = "Немає даних",
        ["ui.tab_skills"] = "Навички",
        ["ui.tab_equip"] = "Споряд.",
        ["ui.tab_bag"] = "Сумка",
        ["ui.state_on"] = "УВІ",
        ["ui.state_off"] = "ВИМ",
        ["ui.state_mix"] = "ЗМІШ",
        ["ui.mode_fight"] = "БІЙ",
        ["ui.mode_idle"] = "ПАУЗА",
        ["ui.mine_fmt"] = "Руда: {0}",
        ["ui.food_fmt"] = "Їжа: {0}",
        ["ui.fish_fmt"] = "Риба: {0}",
        ["ui.spawn"] = "Покл",
        ["ui.dismiss"] = "Вимк",
        ["ui.fight"] = "Бій",
        ["ui.stop"] = "Стоп",
        ["ui.offline"] = "Офлайн",
        ["ui.recall"] = "Збір",
        ["ui.master_header"] = "Спільні перемикачі",
        ["ui.all_mine_fmt"] = "Руда: {0}",
        ["ui.all_food_fmt"] = "Їжа: {0}",
        ["ui.all_fish_fmt"] = "Риба: {0}",
        ["ui.matrix_header"] = "Налаштування героїв",
        ["ui.join_short"] = "Покл",
        ["ui.off_short"] = "Вимк",
        ["ui.mine_short"] = "Руда",
        ["ui.food_short"] = "Їжа",
        ["ui.fish_short"] = "Риба",
        ["ui.quick_stack"] = "Скласти",
        ["ui.quick_stack_all"] = "Скласти все",
        ["ui.auto_perk"] = "Авто-перк",
        ["ui.auto_perk_all_fmt"] = "Авто-перки (+{0})",
        ["ui.auto_perk_all_zero"] = "Авто-перки (0)",
        ["ui.batch_header"] = "Дії загону",
        ["ui.spawn_all"] = "Покл усіх",
        ["ui.dismiss_all"] = "Вимк усіх",
        ["ui.fight_all"] = "Усі в бій",
        ["ui.stop_all"] = "Усі стоп",
        ["ui.recall_all"] = "Збір усіх",
        ["ui.reset_hud"] = "Скид HUD",
        ["ui.total_pts_fmt"] = "Очки: {0}",
        ["ui.skill_head_fmt"] = "{0} Lv.{1} · Оч:{2}",
        ["ui.reset"] = "Скид",
        ["ui.reset_all"] = "Скид все",
        ["ui.back"] = "< Назад",
        ["ui.unequip"] = "Зняти",
        ["ui.prev"] = "Поп.",
        ["ui.next"] = "Далі",
        ["ui.equip_unavail"] = "Спорядження недоступне",
        ["ui.bag_unavail"] = "Сумка недоступна",
        ["ui.no_matching_items"] = "Немає підходящих речей",
        ["ui.you_tag"] = "Ви",
        ["ui.node_fmt"] = "Вузол {0}",
        ["status.combat_assist"] = "Бойова допомога (слід. + бій)",
        ["status.idle"] = "Очікування (пауза)",
        ["status.offline"] = "Офлайн (натисніть Покл)",
        ["perk.rank1_pfx"] = "Ранг 1: ",
        ["perk.maxed_pfx"] = "Макс: ",
        ["perk.now_next_fmt"] = "Зараз {0} · Далі: ",
        ["slot.Hand"] = "Рука",
        ["slot.Helm"] = "Шолом",
        ["slot.Chest"] = "Броня",
        ["slot.Legs"] = "Штани",
        ["slot.Neck"] = "Шия",
        ["slot.Ring 1"] = "Кільц1",
        ["slot.Ring 2"] = "Кільц2",
        ["slot.Offhand"] = "Друг.",
        ["slot.Bag"] = "Сумка",
        ["slot.Lantern"] = "Ліхт.",
        ["hint.equip_footer"] = "Перетягни · ЛКМ виб. · ПКМ зняти",
        ["hint.bag_footer"] = "СКМ/Shift блок · ПКМ забрати",
        ["hint.locked_slot"] = "[Блок] · СКМ/Shift зняти",
        ["hint.drop_slot_fmt"] = "{0} -> {1}",
        ["hint.drop_bag_fmt"] = "{0} -> #{1}",
        ["hint.rclick_unequip"] = "ПКМ зняти",
        ["hint.lclick_pick"] = "{0} · ЛКМ вибрати/покласти",
        ["hint.lock_short"] = "Shift+ЛКМ блок",
        ["hint.hotbar_lock_fmt"] = "Слот#{0} · СКМ/Shift блок",
        ["hint.bag_lock_fmt"] = "Сумка#{0} · СКМ/Shift блок",
        ["hint.perk_click"] = "Клік +1 очко (безк. скид)",
        ["hint.perk_tier_fmt"] = "Вкладено: {0} · 4 очка ряд",
        ["hint.perk_locked_fmt"] = "Закрито: треба {0} ({1}/{0})",
        ["notice.hud_reset"] = "Позицію HUD скинуто",
        ["notice.recalling_fmt"] = "Збір {0} супутн...",
        ["notice.no_online_recall"] = "Немає супутників онлайн",
        ["notice.spawning_all"] = "Призив усіх...",
        ["notice.dismissing_all"] = "Відзив усіх...",
        ["notice.all_fight"] = "Усі -> Бій",
        ["notice.all_stop"] = "Усі -> Стоп",
        ["notice.no_unspent_perks"] = "Немає вільних очок",
        ["notice.auto_perked_one_fmt"] = "{0}: +{1} оч. авто!",
        ["notice.auto_perked_party_fmt"] = "Загін: +{0} оч. ({1})!",
        ["notice.bag_locked_fmt"] = "Слот #{0} заблоковано",
        ["notice.bag_unlocked_fmt"] = "Слот #{0} розблоковано",
    };
}
