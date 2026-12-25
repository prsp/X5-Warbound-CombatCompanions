using System;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

// Compact IMGUI companion panel with a Core Keeper-style 3-column Equipment Grid.
// Reads live ECS data from the server world; swaps go through UIActionBuffer (Inventory.Create.Swap).
// Display layer localized via AILoc (Auto game language / EN / TH + 12 more languages) without touching internal AI logic.
// Never modifies CharacterWindowUI, playerInventoryUI, or X5MultiPet.
internal sealed class AIInfoPanel : MonoBehaviour
{
    private static AIInfoPanel _instance;
    private static bool _inputPatched;
    private readonly AIUiPointerCapture _capture = new AIUiPointerCapture();
    private World _server;
    private bool _hosted;
    private const int SettingsIndex = 4;
    private int _selected = -1; // 0..3 = Tank..Ranger, 4 = Party Settings (Cfg)
    private int _cfgSubTab; // 0 = Party [⚔], 1 = Base Steward [⌂]
    private bool _editingStockQuota;
    private float _pinConfirmUntil;
    private float _coreResetConfirmUntil;
    private int _tab; // 0 = Skills, 1 = Equipment, 2 = Bag
    private int _equipSlotIndex = -1;
    private int _selectedSkillId = -1; // -1 = 12-skill overview, 0..11 = interactive 8-node talent tree
    private int _equipPage;
    private int _bagPage;
    private bool _renaming;
    private bool _focusRenameNext;
    private string _renameBuffer = "";
    private bool _customizingLook;
    private int _vanitySlotIndex = -1;
    private bool _teachingChatter;
    private bool _focusTeachReplyNext;
    private string _teachTriggerBuf = "";
    private string _teachReplyBuf = "";
    private int _teachScopeIdx; // 0 = all, 1..4 = Tank..Ranger
    private int _teachListPage;
    private int _lastTeachField = 1; // 0 = CC_TeachQ, 1 = CC_TeachA
    private bool _focusTeachTriggerNext;
    private AIBanter.ChatterRule _editingRule;
    private Rect _editBtnRect;
    private Rect _langBtnRect;
    private Rect _teachBackRect;
    private Rect _teachChatRect;
    private string _equipNotice = "";

    private void ResetSubModes()
    {
        AIAppearanceHelper.ResetPreviewRotation();
        _equipSlotIndex = -1;
        _selectedSkillId = -1;
        _renaming = false;
        _focusRenameNext = false;
        _customizingLook = false;
        _vanitySlotIndex = -1;
        _teachingChatter = false;
        _focusTeachReplyNext = false;
        _focusTeachTriggerNext = false;
        _editingRule = null;
        _editingStockQuota = false;
        _pinConfirmUntil = 0f;
        _coreResetConfirmUntil = 0f;
        WarboundAddonApi.NotifyResetSubModes();
    }
    private float _equipNoticeUntil;
    private float _refreshAt;
    private AIInfoSnapshot _snapshot = new AIInfoSnapshot();
    private string _lastDiagnostics;
    private float _nextDiagnosticAt;
    private GUIStyle _button;
    private const float Width = AIUiLayout.Width, BarHeight = AIUiLayout.BarHeight, PanelHeight = AIUiLayout.PanelHeight;
    private const string PrefHasPos = "CombatCompanions_HasPos";
    private const string PrefBarX = "CombatCompanions_BarX";
    private const string PrefBarY = "CombatCompanions_BarY";
    private const string PrefHudEnabled = "CombatCompanions_HudEnabled";
    private static bool _hudEnabled = true;
    private static bool _hudPrefLoaded;
    private bool _hasCustomPos;
    private Vector2 _customBarPos;
    private bool _isDragging;
    private Vector2 _dragOffset;
    private bool _posLoaded;

    private static void EnsureHudPrefLoaded()
    {
        if (_hudPrefLoaded) return;
        _hudPrefLoaded = true;
        _hudEnabled = PlayerPrefs.GetInt(PrefHudEnabled, 1) == 1;
    }
    internal static bool HudEnabled { get { EnsureHudPrefLoaded(); return _hudEnabled; } }
    internal static void SetHudEnabled(bool on)
    {
        _hudPrefLoaded = true;
        _hudEnabled = on;
        if (!on && _instance != null && !_instance.IsInventoryOpen)
            _instance._selected = -1;
        PlayerPrefs.SetInt(PrefHudEnabled, on ? 1 : 0);
        PlayerPrefs.Save();
        AIPlayerSpikeMod.Log($"AI-UI: HUD bar {(on ? "ON" : "OFF")}");
    }

    private AIUiLayout Layout => new AIUiLayout(Screen.width, Screen.height);
    private void EnsurePosLoaded()
    {
        if (_posLoaded) return;
        _posLoaded = true;
        if (PlayerPrefs.GetInt(PrefHasPos, 0) == 1)
        {
            _hasCustomPos = true;
            _customBarPos = new Vector2(PlayerPrefs.GetFloat(PrefBarX, 0f), PlayerPrefs.GetFloat(PrefBarY, 0f));
        }
    }
    private Rect Bar
    {
        get
        {
            EnsurePosLoaded();
            var layout = Layout;
            float x = _hasCustomPos ? _customBarPos.x : layout.BarX;
            float y = _hasCustomPos ? _customBarPos.y : layout.BarY;
            float maxX = Mathf.Max(0f, Screen.width / (float)layout.Scale - Width);
            float maxY = Mathf.Max(0f, Screen.height / (float)layout.Scale - BarHeight);
            x = Mathf.Clamp(x, 0f, maxX);
            y = Mathf.Clamp(y, 0f, maxY);
            return new Rect(x, y, Width, BarHeight);
        }
    }
    private Rect Panel
    {
        get
        {
            Rect b = Bar;
            float py = b.y - PanelHeight - AIUiLayout.Gap;
            if (py < 0f) py = b.yMax + AIUiLayout.Gap;
            float maxY = Mathf.Max(0f, Screen.height / (float)Layout.Scale - PanelHeight);
            py = Mathf.Clamp(py, 0f, maxY);
            return new Rect(b.x, py, Width, PanelHeight);
        }
    }

    internal static void Patched(bool success) { _inputPatched = success; }

    internal static void Frame(bool hosted, World server)
    {
        if (!hosted)
        {
            if (_instance != null) { _instance._hosted = false; _instance._capture.Reset(); Destroy(_instance.gameObject); _instance = null; }
            if (AICompactFont.Ready) AICompactFont.Shutdown();
            return;
        }
        if (hosted)
        {
            AICompactFont.Ensure();
            if (_instance == null && _inputPatched && AICompactFont.Ready)
            {
                var go = new GameObject("AI member information");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<AIInfoPanel>();
            }
        }
        if (_instance == null) return;
        _instance._hosted = hosted;
        _instance._server = server;
        _instance.SampleCapture();
        if (_instance.Visible && _instance._selected >= 0 && _instance._selected < AIAgent.All.Length && Time.unscaledTime >= _instance._refreshAt)
        {
            bool first = _instance._refreshAt == 0;
            _instance._refreshAt = Time.unscaledTime + 0.5f;
            try
            {
                _instance._snapshot = AIInfoSnapshot.Read(server, AIAgent.All[_instance._selected]);
                if (first) AIPlayerSpikeMod.Log("AI-UI selected " + AIAgent.All[_instance._selected].Name + ": " + _instance._snapshot.Status + "; skills=" + _instance._snapshot.Skills.Length + "; equipment=" + _instance._snapshot.Equipment.Length);
                if ((first || Time.unscaledTime >= _instance._nextDiagnosticAt) && _instance._lastDiagnostics != _instance._snapshot.Diagnostics)
                {
                    _instance._lastDiagnostics = _instance._snapshot.Diagnostics;
                    _instance._nextDiagnosticAt = Time.unscaledTime + 2f;
                    AIPlayerSpikeMod.Log("AI-UI equipment source: " + _instance._lastDiagnostics);
                }
            }
            catch (Exception e) { _instance._snapshot = new AIInfoSnapshot { Status = AILoc.T("ui.loading_info") }; AIPlayerSpikeMod.LogError("AI-UI snapshot failed", e); }
        }
    }

    // Always hides when Map or Pause Menu is active.
    // Top bar shows when hudEnabled OR inventory (TAB) is open (TAB overrides hudEnabled=false).
    private bool IsMapOrMenuOpen => Manager.ui == null || Manager.ui.isShowingMap || (Manager.menu != null && Manager.menu.IsAnyMenuActive());
    private bool IsInventoryOpen => Manager.ui != null && (Manager.ui.isAnyInventoryShowing || Manager.ui.isPlayerEquipmentShowing || Manager.ui.isVanitySlotsShowing);
    private bool CanDrawBase => _hosted && _inputPatched && AICompactFont.Ready && Layout.Fits && Manager.main != null && Manager.main.player != null && !IsMapOrMenuOpen;
    private bool ShowTopBar => CanDrawBase && (HudEnabled || IsInventoryOpen);
    private bool ShowPanel => ShowTopBar && _selected >= 0;
    private bool Visible => ShowPanel;

    private bool SampleCapture()
    {
        if (ShowPanel && (_renaming || (_selected == SettingsIndex && _teachingChatter))) return true;
        var mouse = Input.mousePosition;
        int scale = Layout.Scale;
        var point = new Vector2(mouse.x / scale, (Screen.height - mouse.y) / scale);
        bool showBar = ShowTopBar;
        bool showPan = ShowPanel;
        bool inside = (showBar && Bar.Contains(point)) || (showPan && Panel.Contains(point));
        int buttons = (Input.GetMouseButton(0) ? 1 : 0) | (Input.GetMouseButton(1) ? 2 : 0) | (Input.GetMouseButton(2) ? 4 : 0);
        int pressed = (Input.GetMouseButtonDown(0) ? 1 : 0) | (Input.GetMouseButtonDown(1) ? 2 : 0) | (Input.GetMouseButtonDown(2) ? 4 : 0);
        return _capture.Evaluate(showBar || showPan, inside, buttons, Time.frameCount, pressed);
    }

    private static bool Block(PlayerInput input) => _instance != null && Manager.main != null && Manager.main.player != null
        && ReferenceEquals(input, Manager.main.player.inputModule) && _instance.SampleCapture();
    internal static bool ButtonPrefix(PlayerInput __instance, ref bool __result) { if (!Block(__instance)) return true; __result = false; return false; }
    internal static bool VectorPrefix(PlayerInput __instance, ref Vector2 __result) { if (!Block(__instance)) return true; __result = Vector2.zero; return false; }
    internal static bool AxisPrefix(PlayerInput __instance, ref float __result) { if (!Block(__instance)) return true; __result = 0; return false; }

    private void OnGUI()
    {
        if (CanDrawBase && AIBanter.IsEnabled && _server != null && _server.IsCreated)
        {
            Matrix4x4 bm = GUI.matrix;
            int bd = GUI.depth;
            int bScale = Layout.Scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(bScale, bScale, 1f));
            GUI.depth = -15;
            DrawSpeechBubbles(bScale);
            GUI.depth = bd;
            GUI.matrix = bm;
        }
        if (!ShowTopBar) { _isDragging = false; return; }
        Matrix4x4 oldMatrix = GUI.matrix;
        int oldDepth = GUI.depth;
        try
        {
            int scale = Layout.Scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            GUI.depth = -50;
            DrawPanel();
        }
        finally { GUI.matrix = oldMatrix; GUI.depth = oldDepth; }
    }

    private static string LocalItemName(ObjectID id, string fallback) =>
        id == ObjectID.None ? (fallback ?? "") : AILoc.GameTerm("Items/" + id, fallback);

    private static string LocalNodeName(SkillTalentsTable.SkillTalentInfo info) =>
        AILoc.GameTerm("SkillTalents/" + info.name, AISkillTalentHelper.GetNodeEnglishName(info));

    private static string LocalNodeBonus(SkillTalentsTable.SkillTalentInfo info, int rank)
    {
        int val = info.conditionValuePerPoint * Math.Max(1, rank);
        string valSign = val >= 0 ? "+" + val : val.ToString();
        string cond = AILoc.GameTerm("Conditions/" + info.givesCondition, "");
        if (string.IsNullOrEmpty(cond)) return AISkillTalentHelper.FormatBonus(info, rank);

        if (cond.IndexOf("{0}", StringComparison.Ordinal) >= 0)
        {
            bool hasExplicitSign = cond.IndexOf("+{0}", StringComparison.Ordinal) >= 0
                || cond.IndexOf("-{0}", StringComparison.Ordinal) >= 0;
            string rep = hasExplicitSign ? Math.Abs(val).ToString() : valSign;
            string formatted = cond.Replace("{0}", rep);
            if (formatted.IndexOf("{1}", StringComparison.Ordinal) >= 0)
                formatted = formatted.Replace("{1}", val.ToString());
            return formatted;
        }
        return $"{valSign} {cond}";
    }

    private static string LocalStatus(string raw, AIAgent agent)
    {
        if (agent != null && AICombatCommander.IsBaseSteward(agent))
            return AILoc.F("status.base_steward_fmt", AIBaseSteward.GetCompanionStatusShort(agent));
        if (string.IsNullOrEmpty(raw)) return "";
        if (raw == "Loading info...") return AILoc.T("ui.loading_info");
        if (raw.IndexOf("CombatAssist", StringComparison.Ordinal) >= 0) return AILoc.T("status.combat_assist");
        if (raw.IndexOf("Idle", StringComparison.Ordinal) >= 0) return AILoc.T("status.idle");
        if (raw.IndexOf("Offline", StringComparison.OrdinalIgnoreCase) >= 0) return AILoc.T("status.offline");
        return raw;
    }

    private bool DrawHudMemberButton(Rect rect, AIAgent ag, bool selected, bool isSteward)
    {
        string disp = AILoc.TruncateSafe(ag.DisplayName, 12);
        if (!isSteward)
            return Button(rect, disp, selected);

        bool clicked = GUI.Button(rect, GUIContent.none, _button);
        Rect inner = new Rect(rect.x + 2f, rect.y, Mathf.Max(4f, rect.width - 4f), rect.height);
        AICompactFont.DrawFittedStewardLabel(inner, "\u2302", AmberColor, disp, selected ? MintColor : Color.white, TextAnchor.MiddleCenter, 9);
        return clicked;
    }

    private void DrawPanel()
    {
        if (_button == null)
        {
            _button = new GUIStyle(GUI.skin.button)
            {
                padding = new RectOffset(2, 2, 0, 0),
                wordWrap = false,
                clipping = TextClipping.Clip
            };
        }
        Rect bar = Bar;
        HandleDrag(bar, ShowPanel ? Panel : Rect.zero);
        bar = Bar;
        FillRect(bar, new Color(.08f, .06f, .04f, .94f));
        DrawBorder(bar, new Color(.48f, .35f, .20f, .9f), 1f);
        Rect grip = new Rect(bar.x + 2, bar.y + 3, 18, 22);
        FillRect(grip, new Color(.22f, .16f, .09f, .95f));
        Label(new Rect(grip.x + 3, grip.y + 3, 14, 16), "::", new Color(.78f, .64f, .44f));
        Rect hideBtn = new Rect(bar.x + 22, bar.y + 3, 16, 22);
        if (Button(hideBtn, HudEnabled ? "-" : "+", !HudEnabled))
        {
            SetHudEnabled(!HudEnabled);
        }
        float tabsX = bar.x + 40f;
        float tabsW = Width - 44f;
        const float cfgW = 38f;
        float memberW = tabsW - cfgW - 2f;
        float bw = (memberW - (AIAgent.All.Length - 1) * 2f) / AIAgent.All.Length;
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            Rect r = new Rect(tabsX + i * (bw + 2f), bar.y + 3, bw, 22);
            bool isSteward = AICombatCommander.IsBaseSteward(ag);
            if (DrawHudMemberButton(r, ag, _selected == i, isSteward))
            {
                _selected = _selected == i ? -1 : i;
                ResetSubModes();
                _equipPage = 0;
                _equipNotice = "";
                _snapshot = new AIInfoSnapshot { Status = AILoc.T("ui.loading_info") };
                _refreshAt = 0;
            }
            Entity ce = AIPlayerSpikeMod.ServerPlayerOf(ag);
            if (AIPlayerSpikeMod.IsJoined(ag) && ReadCompanionHpValues(ce, out int chp, out int cmax) && cmax > 0)
            {
                float ratio = Mathf.Clamp01((float)Mathf.Clamp(chp, 0, cmax) / cmax);
                Rect barBg = new Rect(r.x + 2f, r.yMax - 4f, r.width - 4f, 3f);
                FillRect(barBg, new Color(.1f, .05f, .05f, .85f));
                Color hpCol = ratio > 0.5f ? new Color(.30f, .88f, .40f, 1f) : ratio > 0.25f ? new Color(.95f, .78f, .25f, 1f) : new Color(.95f, .28f, .25f, 1f);
                FillRect(new Rect(barBg.x, barBg.y, barBg.width * ratio, barBg.height), hpCol);
            }
        }
        Rect cfgBtn = new Rect(tabsX + memberW + 2f, bar.y + 3, cfgW, 22);
        bool cfgAlert = AIBaseSteward.HasAnyShortage();
        bool cfgClicked = cfgAlert && _selected != SettingsIndex
            ? ButtonColored(cfgBtn, AILoc.T("ui.cfg") + "!", AmberColor)
            : Button(cfgBtn, AILoc.T("ui.cfg"), _selected == SettingsIndex);
        if (cfgClicked)
        {
            _selected = _selected == SettingsIndex ? -1 : SettingsIndex;
            ResetSubModes();
            _equipPage = 0;
            _refreshAt = 0;
        }
        if (!ShowPanel) { DrawCursorOverlay(bar, Rect.zero); return; }

        Rect panel = Panel;
        FillRect(panel, new Color(.14f, .10f, .06f, .96f));
        DrawBorder(panel, new Color(.56f, .40f, .22f, 1f), 2f);

        if (_selected == SettingsIndex)
        {
            DrawSettingsPanel(panel);
            DrawCursorOverlay(bar, panel);
            return;
        }

        var agent = AIAgent.All[_selected];
        bool agentSteward = AICombatCommander.IsBaseSteward(agent);
        string titlePrefix = agentSteward ? "\u2302 " : "";
        string headerTitle = AIAppearanceHelper.HasCustomName(agent)
            ? $"{titlePrefix}{agent.DisplayName} ({agent.Name})"
            : (agentSteward ? $"\u2302 {agent.DisplayName}" : AILoc.F("ui.info_fmt", agent.DisplayName));
        float titleW = Mathf.Min(Width - 172f, Mathf.Max(40f, AICompactFont.TextWidth(headerTitle) + 4f));
        Label(new Rect(panel.x + 10, panel.y + 6, titleW, 20), headerTitle, agentSteward ? AmberColor : Color.white);
        _editBtnRect = new Rect(panel.x + 12 + titleW, panel.y + 5, 24, 20);
        if (Button(_editBtnRect, "\u270E", _renaming))
        {
            _renaming = !_renaming;
            if (_renaming) { _renameBuffer = agent.DisplayName; _focusRenameNext = true; }
        }
        Entity selEnt = AIPlayerSpikeMod.ServerPlayerOf(agent);
        if (ReadCompanionHpValues(selEnt, out int shp, out int smax) && smax > 0)
        {
            float sratio = Mathf.Clamp01((float)shp / smax);
            Rect hBar = new Rect(panel.xMax - 134, panel.y + 10, 98, 12);
            FillRect(hBar, new Color(.10f, .05f, .05f, .90f));
            Color hCol = sratio > 0.5f ? new Color(.30f, .88f, .40f, 1f) : sratio > 0.25f ? new Color(.95f, .78f, .25f, 1f) : new Color(.95f, .28f, .25f, 1f);
            FillRect(new Rect(hBar.x + 1, hBar.y + 1, (hBar.width - 2) * sratio, hBar.height - 2), hCol);
            DrawBorder(hBar, new Color(.48f, .35f, .20f, .9f), 1f);
            Label(new Rect(hBar.x + 6, hBar.y - 2, hBar.width - 10, 16), $"{shp}/{smax}", Color.white);
        }
        if (Button(new Rect(panel.xMax - 28, panel.y + 5, 22, 20), "X")) { _selected = -1; ResetSubModes(); return; }
        if (WarboundAddonApi.HasCompanionTab)
        {
            if (Button(new Rect(panel.x + 8, panel.y + 29, 72, 22), AILoc.T("ui.tab_skills"), _tab == 0 && !_customizingLook)) { _tab = 0; ResetSubModes(); }
            if (Button(new Rect(panel.x + 82, panel.y + 29, 72, 22), AILoc.T("ui.tab_equip"), _tab == 1 && !_customizingLook)) { _tab = 1; ResetSubModes(); _equipPage = 0; }
            if (Button(new Rect(panel.x + 156, panel.y + 29, 72, 22), AILoc.T("ui.tab_bag"), _tab == 2 && !_customizingLook)) { _tab = 2; ResetSubModes(); _bagPage = 0; }
            if (Button(new Rect(panel.x + 230, panel.y + 29, 72, 22), WarboundAddonApi.GetCompanionTabLabel(), _tab == 3 && !_customizingLook)) { _tab = 3; ResetSubModes(); }
        }
        else
        {
            if (_tab == 3) _tab = 0;
            if (Button(new Rect(panel.x + 8, panel.y + 29, 96, 22), AILoc.T("ui.tab_skills"), _tab == 0 && !_customizingLook)) { _tab = 0; ResetSubModes(); }
            if (Button(new Rect(panel.x + 107, panel.y + 29, 96, 22), AILoc.T("ui.tab_equip"), _tab == 1 && !_customizingLook)) { _tab = 1; ResetSubModes(); _equipPage = 0; }
            if (Button(new Rect(panel.x + 206, panel.y + 29, 96, 22), AILoc.T("ui.tab_bag"), _tab == 2 && !_customizingLook)) { _tab = 2; ResetSubModes(); _bagPage = 0; }
        }

        if (_renaming)
        {
            Event ev = Event.current;
            if (ev != null && ev.type == EventType.KeyDown)
            {
                if (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter)
                {
                    AIAppearanceHelper.SetCustomName(_server, agent, _renameBuffer);
                    ShowNotice(AILoc.F("notice.renamed_fmt", agent.DisplayName));
                    _renaming = false;
                    ev.Use();
                }
                else if (ev.keyCode == KeyCode.Escape)
                {
                    _renaming = false;
                    ev.Use();
                }
            }
            string nextName = AICompactFont.DrawTextField(new Rect(panel.x + 8, panel.y + 53, 182, 19), _renameBuffer, "CC_RenameField");
            _renameBuffer = AIAppearanceHelper.TrimUtf8Safe(nextName, AIAppearanceHelper.MaxUtf8Bytes);
            if (_focusRenameNext)
            {
                _focusRenameNext = false;
                GUI.FocusControl("CC_RenameField");
            }
            if (Button(new Rect(panel.x + 194, panel.y + 53, 52, 19), AILoc.T("ui.save")))
            {
                AIAppearanceHelper.SetCustomName(_server, agent, _renameBuffer);
                ShowNotice(AILoc.F("notice.renamed_fmt", agent.DisplayName));
                _renaming = false;
            }
            if (Button(new Rect(panel.x + 249, panel.y + 53, 53, 19), AILoc.T("ui.reset")))
            {
                AIAppearanceHelper.ResetCustomName(_server, agent);
                ShowNotice(AILoc.F("notice.name_reset_fmt", agent.Name));
                _renaming = false;
            }
        }
        else
        {
            bool showNotice = !string.IsNullOrEmpty(_equipNotice) && Time.unscaledTime < _equipNoticeUntil;
            Color statusCol = showNotice ? MintColor : (agentSteward ? AmberColor : new Color(.78f, .74f, .64f));
            Label(new Rect(panel.x + 10, panel.y + 54, Width - 20, 16), showNotice ? _equipNotice : LocalStatus(_snapshot.Status, agent), statusCol);
        }

        bool active = AIPlayerSpikeMod.IsActive(agent);
        bool joined = AIPlayerSpikeMod.IsJoined(agent);

        if (_customizingLook)
        {
            DrawAppearanceUI(panel, agent);
        }
        else if (_tab == 0 && joined)
        {
            DrawSkillsUI(panel, agent);
        }
        else if (_tab == 1 && joined)
        {
            DrawEquipmentUI(panel, agent);
        }
        else if (_tab == 2 && joined)
        {
            DrawBagUI(panel, agent);
        }
        else if (_tab == 3 && WarboundAddonApi.HasCompanionTab)
        {
            WarboundAddonApi.DrawCompanionTab(panel, _server, _selected);
        }
        else
        {
            bool showEquip = _tab == 1;
            var rows = showEquip ? _snapshot.Equipment : _snapshot.Skills;
            if (rows.Length == 0) Label(new Rect(panel.x + 10, panel.y + 84, Width - 20, 20), AILoc.T("ui.no_info"), Color.white);
            if (Button(new Rect(panel.x + 10, panel.y + 112, 92, 22), AILoc.T("ui.style")))
            {
                _customizingLook = true;
                _vanitySlotIndex = -1;
            }
            for (int i = 0; i < rows.Length; i++)
            {
                int column = showEquip ? 0 : i / 6, row = showEquip ? i : i % 6;
                Label(new Rect(panel.x + 10 + column * 148, panel.y + 82 + row * (showEquip ? 22 : 34), showEquip ? Width - 20 : 140, showEquip ? 20 : 30), rows[i], Color.white);
            }
        }

        bool combatOn = AICombatCommander.ModeOf(agent) == AICombatCommander.CompanionMode.CombatAssist;
        bool mineOn = AICombatCommander.IsMiningAssist(agent);
        bool forageOn = AICombatCommander.IsForageAssist(agent);
        bool fishOn = AICombatCommander.IsFishingAssist(agent);
        float ay = panel.yMax - 28;
        float ay1 = ay - 26;
        string onWord = AILoc.T("ui.state_on");
        string offWord = AILoc.T("ui.state_off");
        if (Button(new Rect(panel.x + 8, ay1, 96, 22), AILoc.F("ui.mine_fmt", mineOn ? onWord : offWord), mineOn))
        {
            AICombatCommander.SetMiningAssist(!mineOn, agent);
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 107, ay1, 96, 22), AILoc.F("ui.food_fmt", forageOn ? onWord : offWord), forageOn))
        {
            AICombatCommander.SetForageAssist(!forageOn, agent);
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 206, ay1, 96, 22), AILoc.F("ui.fish_fmt", fishOn ? onWord : offWord), fishOn))
        {
            AICombatCommander.SetFishingAssist(!fishOn, agent);
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 8, ay, 96, 22), active ? AILoc.T("ui.dismiss") : AILoc.T("ui.spawn"), active))
        {
            if (active) AIPlayerSpikeMod.DismissFromUi(_server, agent);
            else AIPlayerSpikeMod.SpawnFromUi(agent);
            _equipSlotIndex = -1;
            _refreshAt = 0;
        }
        Rect midBtn = new Rect(panel.x + 107, ay, 96, 22);
        if (agentSteward)
        {
            DrawBorder(midBtn, AmberColor, 1.4f);
            if (ButtonColored(midBtn, AILoc.T("ui.pull_to_party"), AmberColor))
            {
                AIPlayerSpikeMod.SetStewardFromUi(_server, agent, false);
                ShowNotice(AILoc.F("notice.steward_off_fmt", agent.DisplayName));
                _refreshAt = 0;
            }
        }
        else
        {
            if (Button(midBtn, joined ? (combatOn ? AILoc.T("ui.stop") : AILoc.T("ui.fight")) : AILoc.T("ui.offline"), joined && combatOn))
            {
                if (joined)
                {
                    AIPlayerSpikeMod.SetCombatFromUi(_server, agent, !combatOn);
                    _refreshAt = 0;
                }
            }
        }
        if (Button(new Rect(panel.x + 206, ay, 96, 22), AILoc.T("ui.recall")))
        {
            int n = AICombatCommander.RecallAll(_server);
            ShowNotice(n > 0 ? AILoc.F("notice.recalling_fmt", n) : AILoc.T("notice.no_online_recall"));
        }

        DrawCursorOverlay(bar, panel);
    }

    private static readonly Color MintColor = new Color(.4f, 1f, .75f);
    private static readonly Color AmberColor = new Color(1f, .82f, .25f);

    private bool ButtonColored(Rect rect, string text, Color textColor)
    {
        bool clicked = GUI.Button(rect, GUIContent.none, _button);
        Rect inner = new Rect(rect.x + 2f, rect.y, Mathf.Max(4f, rect.width - 4f), rect.height);
        AICompactFont.DrawFitted(inner, text, textColor, TextAnchor.MiddleCenter, 9);
        return clicked;
    }

    private void ResetHudPosition()
    {
        _hasCustomPos = false;
        PlayerPrefs.DeleteKey(PrefHasPos);
        PlayerPrefs.DeleteKey(PrefBarX);
        PlayerPrefs.DeleteKey(PrefBarY);
        PlayerPrefs.Save();
        ShowNotice(AILoc.T("notice.hud_reset"));
    }

    private static string MasterToggleState(Func<AIAgent, bool> getter, out bool allOn, out Color color)
    {
        int on = 0, total = AIAgent.All.Length;
        for (int i = 0; i < total; i++) if (getter(AIAgent.All[i])) on++;
        allOn = on == total && total > 0;
        if (allOn) { color = MintColor; return AILoc.T("ui.state_on"); }
        if (on == 0) { color = Color.white; return AILoc.T("ui.state_off"); }
        color = AmberColor; return AILoc.T("ui.state_mix");
    }

    private void DrawSettingsPanel(Rect panel)
    {
        if (_teachingChatter)
        {
            DrawTeachChatterPanel(panel);
            return;
        }
        int online = 0;
        for (int i = 0; i < AIAgent.All.Length; i++) if (AIPlayerSpikeMod.IsJoined(AIAgent.All[i])) online++;

        Label(new Rect(panel.x + 8, panel.y + 6, 104, 20), AILoc.T("ui.party_settings"), Color.white);
        Rect langRect = new Rect(panel.x + 114, panel.y + 5, 84, 20);
        _langBtnRect = langRect;
        var lev = Event.current;
        if (lev != null && lev.type == EventType.MouseDown && lev.button == 1 && langRect.Contains(lev.mousePosition))
        {
            AILoc.SetMode(AILoc.LangMode.Auto);
            _refreshAt = 0;
            lev.Use();
        }
        else if (Button(langRect, AILoc.LangSwitchLabel(), AILoc.Mode != AILoc.LangMode.Auto))
        {
            AILoc.CycleMode();
            _refreshAt = 0;
        }
        Label(new Rect(panel.x + 201, panel.y + 6, 79, 20), AILoc.F("ui.online_fmt", online, AIAgent.All.Length), online > 0 ? MintColor : new Color(.78f, .74f, .64f));
        if (Button(new Rect(panel.xMax - 28, panel.y + 5, 22, 20), "X")) { _selected = -1; ResetSubModes(); return; }

        Rect partyTabRect = new Rect(panel.x + 8, panel.y + 29, 145, 22);
        Rect baseTabRect = new Rect(panel.x + 157, panel.y + 29, 145, 22);
        bool baseShortage = AIBaseSteward.HasAnyShortage();
        string baseTabText = AILoc.T("ui.cfg_tab_base") + (baseShortage ? " \u26A0" : "");

        if (Button(partyTabRect, AILoc.T("ui.cfg_tab_party"), _cfgSubTab == 0))
        {
            _cfgSubTab = 0;
            _editingStockQuota = false;
            _pinConfirmUntil = 0f;
            _coreResetConfirmUntil = 0f;
        }
        if (_cfgSubTab != 1 && baseShortage)
        {
            DrawBorder(baseTabRect, AmberColor, 1.3f);
            if (ButtonColored(baseTabRect, baseTabText, AmberColor))
            {
                _cfgSubTab = 1;
                _editingStockQuota = false;
                _pinConfirmUntil = 0f;
                _coreResetConfirmUntil = 0f;
            }
        }
        else if (Button(baseTabRect, baseTabText, _cfgSubTab == 1))
        {
            _cfgSubTab = 1;
            _editingStockQuota = false;
            _pinConfirmUntil = 0f;
            _coreResetConfirmUntil = 0f;
        }

        if (_cfgSubTab == 1)
            DrawBaseStewardSubTab(panel);
        else
            DrawPartySettingsSubTab(panel);
    }

    private void DrawPartySettingsSubTab(Rect panel)
    {
        bool showNotice = !string.IsNullOrEmpty(_equipNotice) && Time.unscaledTime < _equipNoticeUntil;
        Label(new Rect(panel.x + 10, panel.y + 54, Width - 20, 15), showNotice ? _equipNotice : AILoc.T("ui.saved_auto"), showNotice ? MintColor : new Color(.78f, .74f, .64f));

        Label(new Rect(panel.x + 10, panel.y + 73, 112, 16), AILoc.T("ui.master_header"), new Color(.90f, .80f, .60f));
        if (Button(new Rect(panel.x + 124, panel.y + 70, 80, 20), AILoc.F("ui.teach_btn", AIBanter.GetRuleCount())))
        {
            _teachingChatter = true;
            _teachListPage = 0;
            return;
        }
        bool chatOn = AIBanter.IsEnabled;
        if (Button(new Rect(panel.x + 206, panel.y + 70, 96, 20), AILoc.F("ui.chat_fmt", AILoc.T(chatOn ? "ui.state_on" : "ui.state_off")), chatOn))
        {
            AIBanter.SetEnabled(!chatOn);
            ShowNotice(AIBanter.IsEnabled ? AILoc.T("notice.chat_on") : AILoc.T("notice.chat_off"));
        }
        string mState = MasterToggleState(AIAgent_Mine, out bool mAllOn, out Color mCol);
        string fState = MasterToggleState(AIAgent_Food, out bool fAllOn, out Color fCol);
        string fiState = MasterToggleState(AIAgent_Fish, out bool fiAllOn, out Color fiCol);
        if (ButtonColored(new Rect(panel.x + 8, panel.y + 93, 96, 22), AILoc.F("ui.all_mine_fmt", mState), mCol))
        {
            bool next = !mAllOn;
            for (int i = 0; i < AIAgent.All.Length; i++) AICombatCommander.SetMiningAssist(next, AIAgent.All[i]);
            ShowNotice(AILoc.F("ui.all_mine_fmt", next ? AILoc.T("ui.state_on") : AILoc.T("ui.state_off")));
        }
        if (ButtonColored(new Rect(panel.x + 107, panel.y + 93, 96, 22), AILoc.F("ui.all_food_fmt", fState), fCol))
        {
            bool next = !fAllOn;
            for (int i = 0; i < AIAgent.All.Length; i++) AICombatCommander.SetForageAssist(next, AIAgent.All[i]);
            ShowNotice(AILoc.F("ui.all_food_fmt", next ? AILoc.T("ui.state_on") : AILoc.T("ui.state_off")));
        }
        if (ButtonColored(new Rect(panel.x + 206, panel.y + 93, 96, 22), AILoc.F("ui.all_fish_fmt", fiState), fiCol))
        {
            bool next = !fiAllOn;
            for (int i = 0; i < AIAgent.All.Length; i++) AICombatCommander.SetFishingAssist(next, AIAgent.All[i]);
            ShowNotice(AILoc.F("ui.all_fish_fmt", next ? AILoc.T("ui.state_on") : AILoc.T("ui.state_off")));
        }

        FillRect(new Rect(panel.x + 8, panel.y + 120, Width - 16, 1), new Color(.48f, .35f, .20f, .6f));

        Label(new Rect(panel.x + 10, panel.y + 125, Width - 20, 15), AILoc.T("ui.matrix_header"), new Color(.90f, .80f, .60f));
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            float ry = panel.y + 143 + i * 34;
            bool active = AIPlayerSpikeMod.IsActive(ag);
            bool joined = AIPlayerSpikeMod.IsJoined(ag);
            bool stewardOn = AICombatCommander.IsBaseSteward(ag);
            bool combatOn = AICombatCommander.ModeOf(ag) == AICombatCommander.CompanionMode.CombatAssist;
            bool mineOn = AICombatCommander.IsMiningAssist(ag);
            bool foodOn = AICombatCommander.IsForageAssist(ag);
            bool fishOn = AICombatCommander.IsFishingAssist(ag);

            string rowName = stewardOn ? ("\u2302" + AILoc.TruncateSafe(ag.DisplayName, 12)) : AILoc.TruncateSafe(ag.DisplayName, 12);
            Color rowCol = stewardOn ? AmberColor : (joined ? MintColor : new Color(.78f, .74f, .64f));
            AICompactFont.DrawFitted(new Rect(panel.x + 8, ry + 4, 58, 18), rowName, rowCol, TextAnchor.MiddleLeft, 9);

            if (Button(new Rect(panel.x + 66, ry, 44, 25), active ? AILoc.T("ui.off_short") : AILoc.T("ui.join_short"), active))
            {
                if (active) AIPlayerSpikeMod.DismissFromUi(_server, ag);
                else AIPlayerSpikeMod.SpawnFromUi(ag);
                _refreshAt = 0;
            }
            Rect modeRect = new Rect(panel.x + 113, ry, 48, 25);
            if (stewardOn)
            {
                if (ButtonColored(modeRect, AILoc.T("ui.pull_short"), AmberColor))
                {
                    AIPlayerSpikeMod.SetStewardFromUi(_server, ag, false);
                    ShowNotice(AILoc.F("notice.steward_off_fmt", ag.DisplayName));
                    _refreshAt = 0;
                }
            }
            else if (Button(modeRect, combatOn ? AILoc.T("ui.stop") : AILoc.T("ui.fight"), joined && combatOn))
            {
                if (joined) { AIPlayerSpikeMod.SetCombatFromUi(_server, ag, !combatOn); _refreshAt = 0; }
            }
            if (Button(new Rect(panel.x + 164, ry, 44, 25), AILoc.T("ui.mine_short"), mineOn))
                AICombatCommander.SetMiningAssist(!mineOn, ag);
            if (Button(new Rect(panel.x + 211, ry, 44, 25), AILoc.T("ui.food_short"), foodOn))
                AICombatCommander.SetForageAssist(!foodOn, ag);
            if (Button(new Rect(panel.x + 258, ry, 44, 25), AILoc.T("ui.fish_short"), fishOn))
                AICombatCommander.SetFishingAssist(!fishOn, ag);
        }

        FillRect(new Rect(panel.x + 8, panel.y + 281, Width - 16, 1), new Color(.48f, .35f, .20f, .6f));

        if (ButtonColored(new Rect(panel.x + 8, panel.y + 287, 96, 23), AILoc.T("ui.quick_stack_all"), MintColor))
        {
            ShowNotice(AISmartQuickStack.QuickStackAll(_server));
            _refreshAt = 0;
        }
        bool rOn = AISmartQuickStack.AutoRationEnabled;
        if (Button(new Rect(panel.x + 107, panel.y + 287, 96, 23), AILoc.F("ui.ration_fmt", AILoc.T(rOn ? "ui.state_on" : "ui.state_off")), rOn))
        {
            AISmartQuickStack.SetAutoRationEnabled(!rOn);
            ShowNotice(AILoc.T(!rOn ? "notice.ration_on" : "notice.ration_off"));
            _refreshAt = 0;
        }
        int partyPts = AISkillTalentHelper.GetPartyAvailablePoints(_server);
        string perkBtnLabel = partyPts > 0 ? AILoc.F("ui.auto_perk_all_fmt", partyPts) : AILoc.T("ui.auto_perk_all_zero");
        if (ButtonColored(new Rect(panel.x + 206, panel.y + 287, 96, 23), perkBtnLabel, partyPts > 0 ? MintColor : Color.white))
        {
            string res = AISkillTalentHelper.AutoAllocateParty(_server, out int totalSpent);
            ShowNotice(totalSpent > 0 ? res : AILoc.T("notice.no_unspent_perks"));
            _refreshAt = 0;
        }

        FillRect(new Rect(panel.x + 8, panel.y + 315, Width - 16, 1), new Color(.48f, .35f, .20f, .6f));

        Label(new Rect(panel.x + 10, panel.y + 320, Width - 20, 15), AILoc.T("ui.batch_header"), new Color(.90f, .80f, .60f));
        float row1Y = panel.yMax - 54;
        float row2Y = panel.yMax - 27;
        if (Button(new Rect(panel.x + 8, row1Y, 96, 23), AILoc.T("ui.spawn_all")))
        {
            for (int i = 0; i < AIAgent.All.Length; i++)
                if (!AIPlayerSpikeMod.IsActive(AIAgent.All[i])) AIPlayerSpikeMod.SpawnFromUi(AIAgent.All[i]);
            ShowNotice(AILoc.T("notice.spawning_all"));
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 107, row1Y, 96, 23), AILoc.T("ui.fight_all")))
        {
            for (int i = 0; i < AIAgent.All.Length; i++)
            {
                var ag = AIAgent.All[i];
                if (AIPlayerSpikeMod.IsJoined(ag) && !AICombatCommander.IsBaseSteward(ag))
                    AIPlayerSpikeMod.SetCombatFromUi(_server, ag, true);
            }
            ShowNotice(AILoc.T("notice.all_fight"));
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 206, row1Y, 96, 23), AILoc.T("ui.stop_all")))
        {
            for (int i = 0; i < AIAgent.All.Length; i++)
            {
                var ag = AIAgent.All[i];
                if (AIPlayerSpikeMod.IsJoined(ag) && !AICombatCommander.IsBaseSteward(ag))
                    AIPlayerSpikeMod.SetCombatFromUi(_server, ag, false);
            }
            ShowNotice(AILoc.T("notice.all_stop"));
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 8, row2Y, 96, 23), AILoc.T("ui.dismiss_all")))
        {
            for (int i = 0; i < AIAgent.All.Length; i++)
                if (AIPlayerSpikeMod.IsActive(AIAgent.All[i])) AIPlayerSpikeMod.DismissFromUi(_server, AIAgent.All[i]);
            ShowNotice(AILoc.T("notice.dismissing_all"));
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 107, row2Y, 96, 23), AILoc.T("ui.recall_all")))
        {
            int n = AICombatCommander.RecallAll(_server);
            ShowNotice(n > 0 ? AILoc.F("notice.recalling_fmt", n) : AILoc.T("notice.no_online_recall"));
        }
        if (Button(new Rect(panel.x + 206, row2Y, 96, 23), AILoc.T("ui.reset_hud")))
        {
            ResetHudPosition();
        }
    }

    // Base Steward Management Sub-Tab inside Cfg (310 x 418) — Steps 1, 2 & 3 (Farm | Smelt | Cook + Sweep | Wood | Stack)
    private void DrawBaseStewardSubTab(Rect panel)
    {
        if (_editingStockQuota)
        {
            DrawStockQuotaSubPage(panel);
            return;
        }

        bool showNotice = !string.IsNullOrEmpty(_equipNotice) && Time.unscaledTime < _equipNoticeUntil;
        Label(new Rect(panel.x + 10, panel.y + 54, Width - 20, 15),
            showNotice ? _equipNotice : AILoc.T("ui.steward_sub"),
            showNotice ? MintColor : new Color(.78f, .74f, .64f));

        // 1. Base Pin Coordinates + 2-Step Confirm [Pin Base Here] + [Core] Reset
        int2 pin = AIBaseSteward.GetBasePin(_server, out bool isCustomPin);
        int distTiles = 0;
        int2 hostTile = int2.zero;
        bool hasHostPos = false;
        if (_server != null && _server.IsCreated && AIBody.TryHostPosition(_server, out float3 hPos))
        {
            hasHostPos = true;
            hostTile = AIBody.TileOf(hPos);
            distTiles = Mathf.RoundToInt(math.distance(hPos.xz, (float2)pin));
        }

        Label(new Rect(panel.x + 10, panel.y + 72, 226, 17), AILoc.F("ui.base_pin_fmt", pin.x, pin.y, distTiles), AmberColor);
        if (isCustomPin)
        {
            bool coreArmed = Time.unscaledTime < _coreResetConfirmUntil;
            Rect coreBtn = new Rect(panel.x + 240, panel.y + 71, 62, 19);
            if (coreArmed) DrawBorder(coreBtn, AmberColor, 1.3f);
            if (ButtonColored(coreBtn, AILoc.T(coreArmed ? "ui.base_core_confirm" : "ui.base_core_btn"), coreArmed ? AmberColor : Color.white))
            {
                if (coreArmed)
                {
                    _coreResetConfirmUntil = 0f;
                    AIBaseSteward.ResetBasePinToCore(_server);
                    ShowNotice(AILoc.T("notice.base_reset_core"));
                }
                else
                {
                    _coreResetConfirmUntil = Time.unscaledTime + 4f;
                    _pinConfirmUntil = 0f;
                }
            }
        }

        bool pinArmed = Time.unscaledTime < _pinConfirmUntil;
        Rect pinBtn = new Rect(panel.x + 8, panel.y + 93, Width - 16, 22);
        if (pinArmed)
        {
            int secsLeft = Mathf.Max(1, Mathf.CeilToInt(_pinConfirmUntil - Time.unscaledTime));
            DrawBorder(pinBtn, AmberColor, 1.8f);
            if (ButtonColored(pinBtn, AILoc.F("ui.pin_base_confirm_fmt", secsLeft), AmberColor))
            {
                _pinConfirmUntil = 0f;
                if (hasHostPos)
                {
                    AIBaseSteward.SetBasePin(_server, hostTile.x, hostTile.y);
                    ShowNotice(AILoc.F("notice.base_pinned_fmt", hostTile.x, hostTile.y));
                }
            }
        }
        else
        {
            if (Button(pinBtn, AILoc.T("ui.pin_base_here")))
            {
                _pinConfirmUntil = Time.unscaledTime + 4.0f;
                _coreResetConfirmUntil = 0f;
            }
        }

        // Base Radius Selector: [16 | 24 | 32 tiles]
        int curRad = AIBaseSteward.GetBaseRadius();
        Label(new Rect(panel.x + 10, panel.y + 121, 98, 18), AILoc.T("ui.base_radius"), new Color(.90f, .80f, .60f));
        int[] radOptions = { 16, 24, 32 };
        for (int ri = 0; ri < 3; ri++)
        {
            int radVal = radOptions[ri];
            Rect rr = new Rect(panel.x + 110 + ri * 65, panel.y + 119, 62, 21);
            if (Button(rr, AILoc.F("ui.radius_tiles_fmt", radVal), curRad == radVal))
            {
                AIBaseSteward.SetBaseRadius(radVal);
                ShowNotice(AILoc.F("notice.base_radius_fmt", radVal));
            }
        }

        // Automatic Shortage Warning / Base Facility Overview Banner
        AIBaseSteward.GetShortageBanner(_server, out bool hasWarn, out string warnLine1, out string warnLine2);
        Rect banner = new Rect(panel.x + 8, panel.y + 144, Width - 16, 38);
        FillRect(banner, hasWarn ? new Color(.25f, .14f, .05f, .96f) : new Color(.10f, .16f, .12f, .94f));
        DrawBorder(banner, hasWarn ? AmberColor : new Color(.35f, .62f, .46f, .85f), hasWarn ? 1.6f : 1f);
        Label(new Rect(banner.x + 6, banner.y + 3, banner.width - 12, 16), AILoc.TruncateSafe(warnLine1, 40), hasWarn ? AmberColor : MintColor);
        Label(new Rect(banner.x + 6, banner.y + 20, banner.width - 12, 16), AILoc.TruncateSafe(warnLine2, 46), hasWarn ? new Color(1f, .93f, .80f) : new Color(.82f, .78f, .68f));

        // 6 Steward Job Switches in 2 tidy 3-column rows (96 + 3 + 96 + 3 + 96 = 294px):
        // Row 1: Farm | Smelt | Cook
        // Row 2: Sweep (Ranch & Drops) | Wood (Safe Wood Harvest) | Stack (Quick Stack)
        string onW = AILoc.T("ui.state_on");
        string offW = AILoc.T("ui.state_off");
        bool farmOn = AIBaseSteward.FarmEnabled;
        bool smeltOn = AIBaseSteward.SmeltEnabled;
        bool cookOn = AIBaseSteward.CookEnabled;
        bool sweepOn = AIBaseSteward.SweepEnabled;
        bool woodOn = AIBaseSteward.WoodEnabled;
        bool stackOn = AIBaseSteward.StackEnabled;

        if (Button(new Rect(panel.x + 8, panel.y + 186, 96, 20), AILoc.F("ui.task_farm_fmt", farmOn ? onW : offW), farmOn))
            AIBaseSteward.SetFarmEnabled(!farmOn);
        if (Button(new Rect(panel.x + 107, panel.y + 186, 96, 20), AILoc.F("ui.task_smelt_fmt", smeltOn ? onW : offW), smeltOn))
            AIBaseSteward.SetSmeltEnabled(!smeltOn);
        if (Button(new Rect(panel.x + 206, panel.y + 186, 96, 20), AILoc.F("ui.task_cook_fmt", cookOn ? onW : offW), cookOn))
            AIBaseSteward.SetCookEnabled(!cookOn);

        if (Button(new Rect(panel.x + 8, panel.y + 208, 96, 20), AILoc.F("ui.task_sweep_fmt", sweepOn ? onW : offW), sweepOn))
            AIBaseSteward.SetSweepEnabled(!sweepOn);
        if (Button(new Rect(panel.x + 107, panel.y + 208, 96, 20), AILoc.F("ui.task_wood_fmt", woodOn ? onW : offW), woodOn))
            AIBaseSteward.SetWoodEnabled(!woodOn);
        if (Button(new Rect(panel.x + 206, panel.y + 208, 96, 20), AILoc.F("ui.task_stack_fmt", stackOn ? onW : offW), stackOn))
            AIBaseSteward.SetStackEnabled(!stackOn);

        FillRect(new Rect(panel.x + 8, panel.y + 232, Width - 16, 1), new Color(.48f, .35f, .20f, .6f));

        // Per-Companion Steward Roster (4 rows)
        Label(new Rect(panel.x + 10, panel.y + 236, 204, 15), AILoc.T("ui.steward_roster_hdr"), new Color(.90f, .80f, .60f));
        Rect quotaBtnRect = new Rect(panel.xMax - 92, panel.y + 234, 84, 18);
        bool anyCapPaused = AIBaseSteward.HasAnyCapPaused();
        bool quotaClicked = anyCapPaused
            ? ButtonColored(quotaBtnRect, AILoc.T("ui.quota_btn"), AmberColor)
            : Button(quotaBtnRect, AILoc.T("ui.quota_btn"));
        if (quotaClicked)
        {
            _editingStockQuota = true;
            _pinConfirmUntil = 0f;
            _coreResetConfirmUntil = 0f;
        }
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            Rect row = new Rect(panel.x + 8, panel.y + 253 + i * 31, Width - 16, 27);
            bool isSteward = AICombatCommander.IsBaseSteward(ag);
            bool isJoined = AIPlayerSpikeMod.IsJoined(ag);

            FillRect(row, isSteward ? new Color(.24f, .18f, .08f, .94f) : new Color(.18f, .13f, .07f, .90f));
            DrawBorder(row, isSteward ? AmberColor : new Color(.44f, .32f, .19f, .75f), isSteward ? 1.4f : 1f);

            string nameText = (isSteward ? "\u2302" : "") + AILoc.TruncateSafe(ag.DisplayName, 12);
            Color nameCol = isSteward ? AmberColor : (isJoined ? MintColor : new Color(.75f, .70f, .60f));
            AICompactFont.DrawFitted(new Rect(row.x + 6, row.y + 4, 82, 18), nameText, nameCol, TextAnchor.MiddleLeft, 9);

            string taskStatus = AILoc.TruncateSafe(AIBaseSteward.GetCompanionStatusShort(ag), 16);
            Label(new Rect(row.x + 90, row.y + 4, 114, 18), taskStatus, isSteward ? Color.white : new Color(.80f, .75f, .65f));

            Rect actBtn = new Rect(row.xMax - 86, row.y + 3, 82, 21);
            if (isSteward)
            {
                if (ButtonColored(actBtn, AILoc.T("ui.pull_to_party"), AmberColor))
                {
                    AIPlayerSpikeMod.SetStewardFromUi(_server, ag, false);
                    ShowNotice(AILoc.F("notice.steward_off_fmt", ag.DisplayName));
                    _refreshAt = 0;
                }
            }
            else
            {
                if (Button(actBtn, AILoc.T("ui.assign_steward")))
                {
                    AIPlayerSpikeMod.SetStewardFromUi(_server, ag, true);
                    ShowNotice(AILoc.F("notice.steward_on_fmt", ag.DisplayName));
                    _refreshAt = 0;
                }
            }
        }

        // Bottom Steward Batch Row: [Warp Stewards to Base] | [All Join Party]
        float botY = panel.yMax - 28;
        if (Button(new Rect(panel.x + 8, botY, 144, 23), AILoc.T("ui.recall_stewards")))
        {
            int n = AIBaseSteward.RecallAllStewardsToBase(_server);
            ShowNotice(n > 0 ? AILoc.F("notice.stewards_recalled_fmt", n) : AILoc.T("notice.no_stewards"));
        }
        if (ButtonColored(new Rect(panel.x + 158, botY, 144, 23), AILoc.T("ui.return_all_party"), AmberColor))
        {
            int n = AICombatCommander.ReturnAllStewardsToParty(_server);
            ShowNotice(n > 0 ? AILoc.F("notice.all_returned_party_fmt", n) : AILoc.T("notice.no_stewards"));
            _refreshAt = 0;
        }
    }

    private void DrawStockQuotaRow(Rect panel, float y, string labelKey, int liveCount, int capVal, bool isPaused, int step, int shiftStep, int maxVal, Action<int> setter)
    {
        Rect row = new Rect(panel.x + 8, y, 294, 24);
        FillRect(row, new Color(.18f, .13f, .07f, .90f));
        DrawBorder(row, isPaused ? AmberColor : new Color(.44f, .32f, .19f, .70f), isPaused ? 1.2f : 1f);

        string leftText = $"{AILoc.T(labelKey)} ({liveCount})";
        Color leftCol = isPaused ? AmberColor : (capVal > 0 ? MintColor : new Color(.92f, .88f, .78f));
        AICompactFont.DrawFitted(new Rect(row.x + 6, row.y + 2, 174, 20), leftText, leftCol, TextAnchor.MiddleLeft, 9);

        bool shift = Event.current != null && Event.current.shift;
        int delta = shift ? shiftStep : step;

        if (Button(new Rect(row.xMax - 110, row.y + 2, 22, 20), "<"))
            setter(Mathf.Clamp(capVal - delta, 0, maxVal));

        string valText = capVal <= 0 ? AILoc.T("ui.quota_inf") : capVal.ToString();
        AICompactFont.DrawFitted(new Rect(row.xMax - 86, row.y + 2, 62, 20), valText, isPaused ? AmberColor : Color.white, TextAnchor.MiddleCenter, 9);

        if (Button(new Rect(row.xMax - 22, row.y + 2, 22, 20), ">"))
            setter(Mathf.Clamp(capVal + delta, 0, maxVal));
    }

    private void DrawStockReserveRow(Rect panel, float y, string labelKey, int val, int step, int shiftStep, int maxVal, Action<int> setter)
    {
        Rect row = new Rect(panel.x + 8, y, 294, 24);
        FillRect(row, new Color(.18f, .13f, .07f, .90f));
        DrawBorder(row, new Color(.44f, .32f, .19f, .70f), 1f);

        AICompactFont.DrawFitted(new Rect(row.x + 6, row.y + 2, 174, 20), AILoc.T(labelKey), new Color(.92f, .88f, .78f), TextAnchor.MiddleLeft, 9);

        bool shift = Event.current != null && Event.current.shift;
        int delta = shift ? shiftStep : step;

        if (Button(new Rect(row.xMax - 110, row.y + 2, 22, 20), "<"))
            setter(Mathf.Clamp(val - delta, 0, maxVal));

        AICompactFont.DrawFitted(new Rect(row.xMax - 86, row.y + 2, 62, 20), val.ToString(), Color.white, TextAnchor.MiddleCenter, 9);

        if (Button(new Rect(row.xMax - 22, row.y + 2, 22, 20), ">"))
            setter(Mathf.Clamp(val + delta, 0, maxVal));
    }

    private void DrawStockQuotaSubPage(Rect panel)
    {
        AIBaseSteward.RefreshStockSnapshotIfDue(_server);

        if (Button(new Rect(panel.x + 8, panel.y + 54, 56, 20), "< " + AILoc.T("ui.back")))
        {
            _editingStockQuota = false;
            return;
        }
        AICompactFont.DrawFitted(new Rect(panel.x + 66, panel.y + 54, 174, 20), AILoc.T("ui.quota_title"), AmberColor, TextAnchor.MiddleCenter, 9);
        if (Button(new Rect(panel.xMax - 68, panel.y + 54, 60, 20), AILoc.T("ui.reset")))
        {
            AIBaseSteward.ResetStockQuotasToDefault();
            ShowNotice(AILoc.T("notice.quota_reset"));
        }

        Label(new Rect(panel.x + 10, panel.y + 79, Width - 20, 15), AILoc.T("ui.quota_caps_hdr"), new Color(.90f, .80f, .60f));
        DrawStockQuotaRow(panel, panel.y + 98, "ui.quota_cook", AIBaseSteward.LiveCookedCount, AIBaseSteward.CapCook, AIBaseSteward.IsCookCapPaused, 10, 50, 500, AIBaseSteward.SetCapCook);
        DrawStockQuotaRow(panel, panel.y + 124, "ui.quota_plank", AIBaseSteward.LivePlankCount, AIBaseSteward.CapPlank, AIBaseSteward.IsPlankCapPaused, 25, 100, 2000, AIBaseSteward.SetCapPlank);
        DrawStockQuotaRow(panel, panel.y + 150, "ui.quota_wood", AIBaseSteward.LiveWoodCount, AIBaseSteward.CapWood, AIBaseSteward.IsWoodCapPaused, 50, 200, 3000, AIBaseSteward.SetCapWood);
        DrawStockQuotaRow(panel, panel.y + 176, "ui.quota_bar", AIBaseSteward.LiveBarCount, AIBaseSteward.CapBar, AIBaseSteward.IsBarCapPaused, 25, 100, 2000, AIBaseSteward.SetCapBar);
        DrawStockQuotaRow(panel, panel.y + 202, "ui.quota_crop", AIBaseSteward.LiveCropCount, AIBaseSteward.CapCrop, AIBaseSteward.IsCropCapPaused, 25, 100, 2000, AIBaseSteward.SetCapCrop);

        FillRect(new Rect(panel.x + 8, panel.y + 231, Width - 16, 1), new Color(.48f, .35f, .20f, .6f));

        Label(new Rect(panel.x + 10, panel.y + 236, Width - 20, 15), AILoc.T("ui.quota_res_hdr"), new Color(.90f, .80f, .60f));
        DrawStockReserveRow(panel, panel.y + 255, "ui.quota_res_food", AIBaseSteward.ResRawFood, 5, 25, 200, AIBaseSteward.SetResRawFood);
        DrawStockReserveRow(panel, panel.y + 281, "ui.quota_res_wood", AIBaseSteward.ResRawWood, 10, 50, 500, AIBaseSteward.SetResRawWood);

        bool showNotice = !string.IsNullOrEmpty(_equipNotice) && Time.unscaledTime < _equipNoticeUntil;
        Rect infoBox = new Rect(panel.x + 8, panel.y + 312, 294, 64);
        bool anyPaused = AIBaseSteward.HasAnyCapPaused();
        FillRect(infoBox, anyPaused ? new Color(.26f, .18f, .06f, .92f) : new Color(.14f, .11f, .06f, .92f));
        DrawBorder(infoBox, anyPaused ? AmberColor : new Color(.44f, .32f, .19f, .75f), 1f);

        string statusLine;
        if (showNotice)
        {
            statusLine = _equipNotice;
        }
        else if (anyPaused)
        {
            var pausedNames = new System.Collections.Generic.List<string>(5);
            if (AIBaseSteward.IsCookCapPaused) pausedNames.Add(AILoc.T("ui.quota_cook"));
            if (AIBaseSteward.IsPlankCapPaused) pausedNames.Add(AILoc.T("ui.quota_plank"));
            if (AIBaseSteward.IsWoodCapPaused) pausedNames.Add(AILoc.T("ui.quota_wood"));
            if (AIBaseSteward.IsBarCapPaused) pausedNames.Add(AILoc.T("ui.quota_bar"));
            if (AIBaseSteward.IsCropCapPaused) pausedNames.Add(AILoc.T("ui.quota_crop"));
            statusLine = AILoc.T("ui.quota_paused") + ": " + string.Join(", ", pausedNames.ToArray());
        }
        else
        {
            statusLine = AILoc.T("ui.quota_caps_hdr");
        }
        AICompactFont.DrawFitted(new Rect(infoBox.x + 6, infoBox.y + 6, infoBox.width - 12, 22), statusLine, anyPaused ? AmberColor : MintColor, TextAnchor.MiddleLeft, 9);
        AICompactFont.DrawFitted(new Rect(infoBox.x + 6, infoBox.y + 34, infoBox.width - 12, 22), AILoc.T("ui.quota_tip"), new Color(.84f, .79f, .68f), TextAnchor.MiddleLeft, 9);

        if (Button(new Rect(panel.x + 8, panel.yMax - 28, 294, 23), AILoc.T("ui.quota_back_base")))
            _editingStockQuota = false;
    }

    private static bool AIAgent_Mine(AIAgent a) => AICombatCommander.IsMiningAssist(a);
    private static bool AIAgent_Food(AIAgent a) => AICombatCommander.IsForageAssist(a);
    private static bool AIAgent_Fish(AIAgent a) => AICombatCommander.IsFishingAssist(a);

    private void DrawSkillsUI(Rect panel, AIAgent agent)
    {
        Entity companion = AIPlayerSpikeMod.ServerPlayerOf(agent);
        if (_selectedSkillId >= 0 && _selectedSkillId < AISkillTalentHelper.SkillCount)
        {
            DrawSkillTreeDetail(panel, agent, companion, (SkillID)_selectedSkillId);
            return;
        }

        for (int s = 0; s < AISkillTalentHelper.SkillCount; s++)
        {
            SkillID sid = (SkillID)s;
            int col = s / 6;
            int row = s % 6;
            Rect r = new Rect(panel.x + 8 + col * 150, panel.y + 76 + row * 36, 144, 32);
            int lv = AISkillTalentHelper.GetSkillLevel(_server, companion, sid);
            int avail = AISkillTalentHelper.GetAvailablePoints(_server, companion, agent, sid);
            int spent = AISkillTalentHelper.GetSpentPoints(agent, sid);
            bool hov = r.Contains(Event.current != null ? Event.current.mousePosition : Vector2.zero);

            FillRect(r, hov ? new Color(.36f, .26f, .14f, 1f) : new Color(.24f, .17f, .10f, 1f));
            DrawBorder(r, avail > 0 ? MintColor : (spent > 0 ? new Color(.85f, .70f, .26f, .9f) : new Color(.48f, .35f, .20f, .9f)), hov || avail > 0 ? 1.5f : 1f);

            string sName = AILoc.TruncateSafe(AILoc.SkillName(sid, AISkillTalentHelper.SkillNames[s]), 12);
            string title = sName + " Lv." + lv;
            Label(new Rect(r.x + 6, r.y + 8, r.width - 36, 16), title, Color.white);
            if (avail > 0)
            {
                string badge = $"+{avail}";
                float bw = AICompactFont.TextWidth(badge);
                Label(new Rect(r.xMax - bw - 6, r.y + 8, bw + 2, 16), badge, MintColor);
            }
            else if (spent > 0)
            {
                string badge = $"[{spent}]";
                float bw = AICompactFont.TextWidth(badge);
                Label(new Rect(r.xMax - bw - 6, r.y + 8, bw + 2, 16), badge, AmberColor);
            }

            if (GUI.Button(r, GUIContent.none, GUIStyle.none))
            {
                _selectedSkillId = s;
                return;
            }
        }

        int totalAvail = AISkillTalentHelper.GetTotalAvailablePoints(_server, companion, agent);
        Label(new Rect(panel.x + 8, panel.y + 309, 126, 16), AILoc.F("ui.total_pts_fmt", totalAvail), totalAvail > 0 ? MintColor : new Color(.84f, .78f, .64f));
        if (ButtonColored(new Rect(panel.x + 138, panel.y + 306, 82, 22), AILoc.T("ui.auto_perk"), totalAvail > 0 ? MintColor : Color.white))
        {
            int n = AISkillTalentHelper.AutoAllocateForAgent(_server, companion, agent, out _);
            ShowNotice(n > 0 ? AILoc.F("notice.auto_perked_one_fmt", agent.Name, n) : AILoc.T("notice.no_unspent_perks"));
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 224, panel.y + 306, 78, 22), AILoc.T("ui.reset_all")))
        {
            AISkillTalentHelper.TryResetAllSkills(_server, companion, agent, out string msg);
            ShowNotice(msg);
            _refreshAt = 0;
        }
    }

    private void DrawSkillTreeDetail(Rect panel, AIAgent agent, Entity companion, SkillID sid)
    {
        int si = (int)sid;
        int lv = AISkillTalentHelper.GetSkillLevel(_server, companion, sid);
        int avail = AISkillTalentHelper.GetAvailablePoints(_server, companion, agent, sid);
        int spent = AISkillTalentHelper.GetSpentPoints(agent, sid);

        if (Button(new Rect(panel.x + 8, panel.y + 74, 56, 22), AILoc.T("ui.back"))) { _selectedSkillId = -1; return; }
        string sTitle = AILoc.TruncateSafe(AILoc.SkillName(sid, AISkillTalentHelper.SkillNames[si]), 14);
        string head = AILoc.F("ui.skill_head_fmt", sTitle, lv, avail);
        float hw = AICompactFont.TextWidth(head);
        Label(new Rect(panel.x + 68 + Mathf.Max(0, (174 - hw) / 2), panel.y + 77, 174, 16), head, avail > 0 ? MintColor : Color.white);
        if (Button(new Rect(panel.x + 246, panel.y + 74, 56, 22), AILoc.T("ui.reset")))
        {
            AISkillTalentHelper.TryResetSkill(_server, companion, agent, sid, out string rMsg);
            ShowNotice(rMsg);
            _refreshAt = 0;
        }

        Vector2 mp = Event.current != null ? Event.current.mousePosition : Vector2.zero;
        string descLine1 = AILoc.T("hint.perk_click");
        string descLine2 = AILoc.F("hint.perk_tier_fmt", spent);
        Color descCol = new Color(.84f, .78f, .64f);

        for (int n = 0; n < AISkillTalentHelper.NodesPerSkill; n++)
        {
            int col = n % 2;
            int row = n / 2;
            Rect r = new Rect(panel.x + 8 + col * 150, panel.y + 100 + row * 43, 144, 40);
            var info = AISkillTalentHelper.GetNodeInfo(sid, n, out bool found);
            int rank = AISkillTalentHelper.GetNodeRank(agent, sid, n);
            int req = AISkillTalentHelper.TierRequiredPoints(n);
            bool unlocked = spent >= req;
            bool canAlloc = unlocked && avail > 0 && rank < AISkillTalentHelper.MaxRankPerNode;
            bool hov = r.Contains(mp);

            Color bg = !unlocked ? new Color(.14f, .10f, .07f, 1f) : (hov ? new Color(.36f, .26f, .14f, 1f) : new Color(.25f, .18f, .11f, 1f));
            Color border = (hov && canAlloc) ? MintColor : (rank > 0 ? new Color(1f, .84f, .20f, 1f) : (!unlocked ? new Color(.32f, .24f, .16f, .9f) : new Color(.56f, .40f, .22f, .9f)));

            FillRect(r, bg);
            DrawBorder(r, border, (rank > 0 || (hov && canAlloc)) ? 2f : 1f);

            if (found && info.icon != null)
                DrawSprite(new Rect(r.x + 5, r.y + 8, 24, 24), info.icon);

            string fullName = found ? LocalNodeName(info) : AILoc.F("ui.node_fmt", n + 1);
            string shortName = AILoc.TruncateSafe(fullName, 14);
            Label(new Rect(r.x + 33, r.y + 4, r.width - 37, 16), shortName, unlocked ? Color.white : new Color(.58f, .52f, .44f));

            string rk = $"{rank}/{AISkillTalentHelper.MaxRankPerNode}";
            float rkw = AICompactFont.TextWidth(rk);
            Label(new Rect(r.xMax - rkw - 6, r.yMax - 17, rkw + 2, 14), rk, rank > 0 ? AmberColor : (unlocked ? new Color(.78f, .74f, .64f) : new Color(.48f, .42f, .36f)));
            Label(new Rect(r.x + 33, r.yMax - 17, 40, 14), $"T{row + 1}", new Color(.65f, .56f, .42f));

            if (hov)
            {
                descLine1 = $"{AILoc.TruncateSafe(fullName, 38)} ({rank}/{AISkillTalentHelper.MaxRankPerNode})";
                if (!unlocked)
                {
                    descLine2 = AILoc.F("hint.perk_locked_fmt", req, spent);
                    descCol = new Color(1f, .60f, .45f);
                }
                else if (found)
                {
                    if (rank <= 0)
                    {
                        string pfx = AILoc.T("perk.rank1_pfx");
                        descLine2 = pfx + LocalNodeBonus(info, 1);
                    }
                    else if (rank >= AISkillTalentHelper.MaxRankPerNode)
                    {
                        string pfx = AILoc.T("perk.maxed_pfx");
                        descLine2 = pfx + LocalNodeBonus(info, AISkillTalentHelper.MaxRankPerNode);
                    }
                    else
                    {
                        int curVal = info.conditionValuePerPoint * rank;
                        string curSign = curVal >= 0 ? "+" + curVal : curVal.ToString();
                        string pfx = AILoc.F("perk.now_next_fmt", curSign);
                        descLine2 = pfx + LocalNodeBonus(info, rank + 1);
                    }
                    descCol = canAlloc ? MintColor : AmberColor;
                }
            }

            if (GUI.Button(r, GUIContent.none, GUIStyle.none))
            {
                AISkillTalentHelper.TryAllocateNode(_server, companion, agent, sid, n, out string aMsg);
                ShowNotice(aMsg);
                _refreshAt = 0;
            }
        }

        Rect dBox = new Rect(panel.x + 8, panel.y + 275, Width - 16, 82);
        FillRect(dBox, new Color(.10f, .07f, .04f, .94f));
        DrawBorder(dBox, new Color(.48f, .35f, .20f, .85f), 1f);
        Label(new Rect(dBox.x + 6, dBox.y + 4, dBox.width - 12, 16), descLine1, Color.white);
        FillRect(new Rect(dBox.x + 6, dBox.y + 22, dBox.width - 12, 1), new Color(.48f, .35f, .20f, .38f));
        LabelWrapped(new Rect(dBox.x + 6, dBox.y + 25, dBox.width - 12, 54), descLine2, descCol);
    }

    private void DrawCursorOverlay(Rect bar, Rect panel)
    {
        var ev = Event.current;
        if (ev == null) return;
        Vector2 mp = ev.mousePosition;
        bool inside = bar.Contains(mp) || (_selected >= 0 && panel.Contains(mp));
        if (!inside) return;

        var drag = AIEquipHelper.GetHostDragState(_server);
        if (drag.IsHolding)
        {
            Rect iconRect = new Rect(mp.x + 10f, mp.y + 8f, 26f, 26f);
            if (drag.Icon != null)
            {
                DrawSprite(iconRect, drag.Icon);
            }
            else
            {
                FillRect(iconRect, new Color(.25f, .18f, .10f, .92f));
                DrawBorder(iconRect, new Color(.4f, 1f, .75f, 1f), 1f);
            }
            if (drag.Amount > 1)
            {
                string amt = drag.Amount.ToString();
                float aw = AICompactFont.TextWidth(amt);
                Label(new Rect(iconRect.xMax - aw + 2f, iconRect.yMax - 12f, aw + 4f, 14f), amt, Color.white);
            }
        }

        Color outline = new Color(.05f, .08f, .14f, 1f);
        Color fill = new Color(.28f, .78f, 1f, 1f);
        FillRect(new Rect(mp.x, mp.y, 2f, 12f), outline);
        FillRect(new Rect(mp.x, mp.y, 10f, 2f), outline);
        FillRect(new Rect(mp.x + 1f, mp.y + 1f, 2f, 9f), fill);
        FillRect(new Rect(mp.x + 1f, mp.y + 1f, 7f, 2f), fill);
        FillRect(new Rect(mp.x + 2f, mp.y + 2f, 3f, 3f), fill);
        FillRect(new Rect(mp.x + 4f, mp.y + 4f, 3f, 3f), fill);
        FillRect(new Rect(mp.x + 6f, mp.y + 6f, 3f, 3f), fill);
    }

    private void DrawAppearanceUI(Rect panel, AIAgent agent)
    {
        bool joined = AIPlayerSpikeMod.IsJoined(agent);
        Entity companion = joined ? AIPlayerSpikeMod.ServerPlayerOf(agent) : Entity.Null;
        var vanitySlots = joined ? AIEquipHelper.GetVanitySlots(_server, companion) : null;

        if (_vanitySlotIndex >= 0 && vanitySlots != null && _vanitySlotIndex < vanitySlots.Count)
        {
            DrawSlotPicker(panel, companion, vanitySlots[_vanitySlotIndex]);
            return;
        }

        float bx = panel.x + 8f;
        float by = panel.y + 74f;
        if (Button(new Rect(bx, by, 58f, 20f), AILoc.T("ui.back")))
        {
            _customizingLook = false;
            _vanitySlotIndex = -1;
            return;
        }
        if (Button(new Rect(bx + 62f, by, 72f, 20f), AILoc.T("ui.random")))
        {
            AIAppearanceHelper.RandomizeLook(_server, agent);
            ShowNotice(AILoc.T("notice.look_random"));
        }
        if (Button(new Rect(bx + 138f, by, 80f, 20f), AILoc.T("ui.copy_host")))
        {
            AIAppearanceHelper.CopyHostLook(_server, agent);
            ShowNotice(AILoc.T("notice.look_copied"));
        }
        if (Button(new Rect(bx + 222f, by, 72f, 20f), AILoc.T("ui.reset")))
        {
            AIAppearanceHelper.ResetDefaultLook(_server, agent);
            ShowNotice(AILoc.T("notice.look_reset"));
        }

        var cust = AIAppearanceHelper.ReadCurrentCustomization(agent);
        int step = (Event.current != null && (Event.current.shift)) ? 5 : 1;
        float ry = panel.y + 98f;
        const float rh = 24f;

        DrawLookHalfRow(panel.x + 8f, ry, 144f, AILoc.T("look.body"), AIAppearanceHelper.LookField.Body, cust, agent, step, false);
        DrawLookHalfRow(panel.x + 158f, ry, 144f, AILoc.T("look.eyes"), AIAppearanceHelper.LookField.Eyes, cust, agent, step, false);
        ry += rh;

        DrawLookFullRow(panel.x + 8f, ry, 294f, AILoc.T("look.eye_col"), AIAppearanceHelper.LookField.EyeColor, cust, agent, step, true);
        ry += rh;

        DrawLookFullRow(panel.x + 8f, ry, 294f, AILoc.T("look.hair"), AIAppearanceHelper.LookField.Hair, cust, agent, step, false);
        ry += rh;

        DrawLookFullRow(panel.x + 8f, ry, 294f, AILoc.T("look.hair_col"), AIAppearanceHelper.LookField.HairColor, cust, agent, step, true);
        ry += rh;

        DrawLookFullRow(panel.x + 8f, ry, 294f, AILoc.T("look.skin"), AIAppearanceHelper.LookField.SkinColor, cust, agent, step, true);
        ry += rh;

        DrawLookHalfRow(panel.x + 8f, ry, 166f, AILoc.T("look.shirt"), AIAppearanceHelper.LookField.Shirt, cust, agent, step, false);
        DrawLookHalfRow(panel.x + 178f, ry, 124f, "", AIAppearanceHelper.LookField.ShirtColor, cust, agent, step, true);
        ry += rh;

        DrawLookHalfRow(panel.x + 8f, ry, 166f, AILoc.T("look.pants"), AIAppearanceHelper.LookField.Pants, cust, agent, step, false);
        DrawLookHalfRow(panel.x + 178f, ry, 124f, "", AIAppearanceHelper.LookField.PantsColor, cust, agent, step, true);

        float vy = panel.y + 272f;
        FillRect(new Rect(panel.x + 8f, vy - 2f, 294f, 60f), new Color(.19f, .13f, .07f, .92f));
        DrawBorder(new Rect(panel.x + 8f, vy - 2f, 294f, 60f), new Color(.48f, .35f, .20f, .85f), 1f);
        Rect prevBox = new Rect(panel.x + 10f, vy - 1f, 58f, 58f);
        FillRect(prevBox, new Color(0.17f, 0.11f, 0.06f, 1f));
        DrawInsetBevel(prevBox, 1.5f);
        AIAppearanceHelper.DrawCharacterPreview(new Rect(prevBox.x + 2f, prevBox.y + 2f, prevBox.width - 4f, prevBox.height - 4f), agent, allowHideArmor: true);
        if (Button(new Rect(prevBox.xMax - 15f, prevBox.y + 1f, 14f, 14f), "\u21BB")) AIAppearanceHelper.TogglePreviewRotate();
        if (Button(new Rect(prevBox.x + 1f, prevBox.y + 1f, 14f, 14f), AIAppearanceHelper.PreviewHideArmor ? "H" : "A", AIAppearanceHelper.PreviewHideArmor)) AIAppearanceHelper.TogglePreviewHideArmor();
        Label(new Rect(panel.x + 74f, vy + 18f, 60f, 18f), AILoc.T("ui.vanity"), new Color(1f, .92f, .72f));

        string hoveredTip = null;
        if (vanitySlots != null && vanitySlots.Count >= 3)
        {
            var drag = AIEquipHelper.GetHostDragState(_server);
            for (int i = 0; i < 3; i++)
            {
                Rect sr = new Rect(panel.x + 136f + i * 54f, vy + 2f, 44f, 44f);
                var def = vanitySlots[i];
                var vis = AIEquipHelper.ReadSlotVisual(_server, companion, def.TargetSlot);
                bool hover = sr.Contains(Event.current.mousePosition);
                DrawInsetSlot(sr, hover, vis.ItemId != ObjectID.None, vis.ItemId != ObjectID.None ? vis.RarityColor : Color.clear, hover && drag.IsHolding);
                string slotLabel = AILoc.SlotLabel(def.Label);
                if (vis.Icon != null) DrawSprite(new Rect(sr.x + 5f, sr.y + 5f, sr.width - 10f, sr.height - 10f), vis.Icon);
                else DrawEmptySlotSilhouette(new Rect(sr.x + 6f, sr.y + 6f, sr.width - 12f, sr.height - 12f), def.Label);
                if (hover) hoveredTip = vis.ItemId != ObjectID.None ? $"{slotLabel}: {LocalItemName(vis.ItemId, vis.Name)}" : slotLabel;

                Event ev = Event.current;
                if (ev.type == EventType.MouseUp && hover && ev.button == 0 && drag.IsHolding)
                {
                    ev.Use();
                }
                else if (ev.type == EventType.MouseDown && hover)
                {
                    if (ev.button == 1)
                    {
                        if (vis.ItemId != ObjectID.None)
                        {
                            AIEquipHelper.UnequipSlot(_server, companion, def, out string msg);
                            ShowNotice(msg);
                            _refreshAt = 0;
                        }
                    }
                    else if (drag.IsHolding)
                    {
                        AIEquipHelper.TryDropHostItem(_server, companion, drag, def, out string msg);
                        ShowNotice(msg);
                        _refreshAt = 0;
                    }
                    else
                    {
                        _vanitySlotIndex = i;
                        _equipPage = 0;
                    }
                    ev.Use();
                }
            }
        }
        else
        {
            Label(new Rect(panel.x + 116f, vy + 14f, 180f, 18f), AILoc.T("ui.vanity_offline"), new Color(.78f, .70f, .58f));
        }

        Label(new Rect(panel.x + 10f, panel.y + 332f, Width - 20f, 16f),
            !string.IsNullOrEmpty(hoveredTip) ? hoveredTip : AILoc.T("hint.style_footer"),
            new Color(.76f, .70f, .56f));
    }

    private void DrawLookFullRow(float x, float y, float w, string label, AIAppearanceHelper.LookField field, PlayerCustomization cust, AIAgent agent, int step, bool showSwatch)
    {
        AIAppearanceHelper.GetOptionInfo(field, cust, out int cur, out int total, out Color swatch);
        Label(new Rect(x + 2f, y + 2f, 118f, 18f), label, new Color(.94f, .88f, .74f));
        float cx = x + 124f;
        if (showSwatch)
        {
            FillRect(new Rect(cx, y + 5f, 14f, 12f), swatch);
            DrawBorder(new Rect(cx, y + 5f, 14f, 12f), new Color(.85f, .78f, .60f, .9f), 1f);
        }
        float bx = x + w - 118f;
        if (Button(new Rect(bx, y + 1f, 24f, 20f), "<")) AIAppearanceHelper.StepOption(_server, agent, field, -step);
        Label(new Rect(bx + 26f, y + 2f, 64f, 18f), $"{cur}/{total}", Color.white);
        if (Button(new Rect(bx + 92f, y + 1f, 24f, 20f), ">")) AIAppearanceHelper.StepOption(_server, agent, field, step);
    }

    private void DrawLookHalfRow(float x, float y, float w, string label, AIAppearanceHelper.LookField field, PlayerCustomization cust, AIAgent agent, int step, bool showSwatch)
    {
        AIAppearanceHelper.GetOptionInfo(field, cust, out int cur, out int total, out Color swatch);
        float ctrlW = showSwatch ? 104f : 86f;
        float bx = x + w - ctrlW;
        if (!string.IsNullOrEmpty(label))
            Label(new Rect(x + 2f, y + 2f, Mathf.Max(20f, bx - x - 4f), 18f), label, new Color(.94f, .88f, .74f));
        if (showSwatch)
        {
            FillRect(new Rect(bx, y + 5f, 12f, 12f), swatch);
            DrawBorder(new Rect(bx, y + 5f, 12f, 12f), new Color(.85f, .78f, .60f, .9f), 1f);
            bx += 16f;
        }
        if (Button(new Rect(bx, y + 1f, 22f, 20f), "<")) AIAppearanceHelper.StepOption(_server, agent, field, -step);
        Label(new Rect(bx + 24f, y + 2f, 40f, 18f), $"{cur}/{total}", Color.white);
        if (Button(new Rect(bx + 64f, y + 1f, 22f, 20f), ">")) AIAppearanceHelper.StepOption(_server, agent, field, step);
    }

    private void DrawEquipmentUI(Rect panel, AIAgent agent)
    {
        Entity companion = AIPlayerSpikeMod.ServerPlayerOf(agent);
        var slots = AIEquipHelper.GetSlots(_server, companion);
        if (slots.Count < 10)
        {
            Label(new Rect(panel.x + 10, panel.y + 88, Width - 20, 20), AILoc.T("ui.equip_unavail"), Color.white);
            return;
        }

        if (_equipSlotIndex >= 0 && _equipSlotIndex < slots.Count)
        {
            DrawSlotPicker(panel, companion, slots[_equipSlotIndex]);
            return;
        }

        var drag = AIEquipHelper.GetHostDragState(_server);
        const float slotSize = 56f, rowStep = 62f;
        float col0 = panel.x + 28f;
        float col1 = panel.x + 127f;
        float col2 = panel.x + 226f;
        float baseY = panel.y + 74f;

        Rect portrait = new Rect(col1 - 4f, baseY + rowStep, slotSize + 8f, slotSize * 2f + 6f);
        FillRect(portrait, new Color(.22f, .15f, .08f, .96f));
        DrawBorder(portrait, new Color(.48f, .35f, .20f, 1f), 1.5f);
        Rect previewRect = new Rect(portrait.x + 4f, portrait.y + 4f, portrait.width - 8f, portrait.height - 32f);
        FillRect(previewRect, new Color(0.17f, 0.11f, 0.06f, 1f));
        DrawInsetBevel(previewRect, 2f);
        AIAppearanceHelper.DrawCharacterPreview(new Rect(previewRect.x + 1f, previewRect.y + 2f, previewRect.width - 2f, previewRect.height - 4f), agent);
        if (Button(new Rect(previewRect.xMax - 15f, previewRect.y + 2f, 14f, 14f), "\u21BB")) AIAppearanceHelper.TogglePreviewRotate();
        if (Button(new Rect(portrait.x + 4f, portrait.yMax - 23f, portrait.width - 8f, 19f), AILoc.T("ui.style")))
        {
            _customizingLook = true;
            _vanitySlotIndex = -1;
        }

        int[] indices = { 1, 2, 3, 9, 4, 0, 5, 6, 7, 8 };
        Rect[] rects =
        {
            new Rect(col0, baseY + 0 * rowStep, slotSize, slotSize),
            new Rect(col0, baseY + 1 * rowStep, slotSize, slotSize),
            new Rect(col0, baseY + 2 * rowStep, slotSize, slotSize),
            new Rect(col0, baseY + 3 * rowStep, slotSize, slotSize),
            new Rect(col1, baseY + 0 * rowStep, slotSize, slotSize),
            new Rect(col1, baseY + 3 * rowStep, slotSize, slotSize),
            new Rect(col2, baseY + 0 * rowStep, slotSize, slotSize),
            new Rect(col2, baseY + 1 * rowStep, slotSize, slotSize),
            new Rect(col2, baseY + 2 * rowStep, slotSize, slotSize),
            new Rect(col2, baseY + 3 * rowStep, slotSize, slotSize),
        };

        string hoveredHint = "";
        Vector2 mp = Event.current != null ? Event.current.mousePosition : Vector2.zero;
        string dragName = drag.IsHolding ? LocalItemName(drag.ItemId, drag.Name) : "";

        for (int i = 0; i < indices.Length; i++)
        {
            int slotIdx = indices[i];
            var def = slots[slotIdx];
            var rect = rects[i];
            var vis = AIEquipHelper.ReadSlotVisual(_server, companion, def.TargetSlot);
            bool hovered = rect.Contains(mp);
            string slotLabel = AILoc.SlotLabel(def.Label);
            string itemName = vis.ItemId != ObjectID.None ? LocalItemName(vis.ItemId, vis.Name) : "";

            Color border = vis.ItemId != ObjectID.None ? vis.RarityColor : Color.clear;
            bool dragHighlight = hovered && drag.IsHolding;
            if (dragHighlight)
            {
                bool fits = AIEquipHelper.MatchesSlot(def, drag.ItemId, drag.Variation);
                border = fits ? new Color(.35f, 1f, .70f, 1f) : new Color(1f, .32f, .32f, 1f);
            }

            DrawInsetSlot(rect, hovered, vis.ItemId != ObjectID.None, border, dragHighlight);

            if (vis.Icon != null)
            {
                DrawSprite(new Rect(rect.x + 6f, rect.y + 5f, rect.width - 12f, rect.height - 14f), vis.Icon);
            }
            else if (vis.ItemId != ObjectID.None)
            {
                string shortName = AILoc.TruncateSafe(itemName, 6);
                float sw = AICompactFont.TextWidth(shortName);
                Label(new Rect(rect.x + Mathf.Max(2, (rect.width - sw) / 2), rect.y + 18, rect.width - 4, 16), shortName, Color.white);
            }
            else
            {
                DrawEmptySlotSilhouette(new Rect(rect.x + 10f, rect.y + 9f, rect.width - 20f, rect.height - 20f), def.Label);
            }

            if (vis.HasDurability)
            {
                Rect barBg = new Rect(rect.x + 6, rect.yMax - 8, rect.width - 12, 4);
                FillRect(barBg, new Color(.08f, .06f, .04f, .95f));
                Color dCol = vis.DurabilityRatio > 0.5f ? new Color(.45f, .92f, .35f) : (vis.DurabilityRatio > 0.25f ? new Color(1f, .80f, .25f) : new Color(1f, .30f, .25f));
                FillRect(new Rect(barBg.x, barBg.y, barBg.width * vis.DurabilityRatio, barBg.height), dCol);
            }

            if (hovered)
            {
                if (drag.IsHolding)
                    hoveredHint = AILoc.F("hint.drop_slot_fmt", dragName, slotLabel);
                else if (vis.ItemId != ObjectID.None)
                {
                    string rClickTxt = AILoc.T("hint.rclick_unequip");
                    hoveredHint = vis.HasDurability ? $"{itemName} ({vis.Amount}/{vis.MaxDurability}) · {rClickTxt}" : $"{itemName} · {rClickTxt}";
                }
                else
                    hoveredHint = AILoc.F("hint.lclick_pick", slotLabel);
            }

            var ev = Event.current;
            if (hovered && ev != null)
            {
                if (ev.type == EventType.MouseDown && ev.button == 0 && drag.IsHolding)
                {
                    AIEquipHelper.TryDropHostItem(_server, companion, drag, def, out string msg);
                    ShowNotice(msg);
                    _refreshAt = 0;
                    ev.Use();
                }
                else if (ev.type == EventType.MouseUp && ev.button == 0 && drag.IsHolding)
                {
                    ev.Use();
                }
                else if (ev.type == EventType.MouseDown && ev.button == 0 && !drag.IsHolding)
                {
                    _equipSlotIndex = slotIdx;
                    _equipPage = 0;
                    ev.Use();
                }
                else if (ev.type == EventType.MouseDown && ev.button == 1 && vis.ItemId != ObjectID.None)
                {
                    AIEquipHelper.UnequipSlot(_server, companion, def, out string msg);
                    ShowNotice(msg);
                    _refreshAt = 0;
                    ev.Use();
                }
            }
        }

        string footer = !string.IsNullOrEmpty(hoveredHint) ? AILoc.TruncateSafe(hoveredHint, 42) : AILoc.T("hint.equip_footer");
        Label(new Rect(panel.x + 10, panel.y + 322, Width - 20, 14), footer, new Color(.84f, .78f, .64f));
    }

    private void DrawBagUI(Rect panel, AIAgent agent)
    {
        Entity companion = AIPlayerSpikeMod.ServerPlayerOf(agent);
        int totalSlots = AIEquipHelper.GetBagEnd(_server, companion);
        if (totalSlots <= 0)
        {
            Label(new Rect(panel.x + 10, panel.y + 88, Width - 20, 20), AILoc.T("ui.bag_unavail"), Color.white);
            return;
        }

        const int cols = 6, rows = 5;
        const int perPage = cols * rows;
        const float slotSize = 44f, gap = 4f;
        int totalPages = Math.Max(1, (totalSlots + perPage - 1) / perPage);
        if (_bagPage >= totalPages) _bagPage = totalPages - 1;
        if (_bagPage < 0) _bagPage = 0;

        var drag = AIEquipHelper.GetHostDragState(_server);
        float startX = panel.x + 13f;
        float startY = panel.y + 76f;
        int first = _bagPage * perPage;
        int last = Math.Min(totalSlots, first + perPage);
        string hoveredHint = "";
        Vector2 mp = Event.current != null ? Event.current.mousePosition : Vector2.zero;
        string dragName = drag.IsHolding ? LocalItemName(drag.ItemId, drag.Name) : "";

        for (int s = first; s < last; s++)
        {
            int idx = s - first;
            int col = idx % cols;
            int row = idx / cols;
            Rect rect = new Rect(startX + col * (slotSize + gap), startY + row * (slotSize + gap), slotSize, slotSize);
            var vis = AIEquipHelper.ReadSlotVisual(_server, companion, s);
            bool hovered = rect.Contains(mp);
            bool isHotbar = s < 10;
            bool isLocked = AISmartQuickStack.IsSlotLocked(agent.Id, s);
            string itemName = vis.ItemId != ObjectID.None ? LocalItemName(vis.ItemId, vis.Name) : "";

            Color bg = hovered
                ? new Color(.48f, .34f, .19f, 1f)
                : (isHotbar ? new Color(.38f, .28f, .15f, 1f) : new Color(.30f, .21f, .12f, 1f));
            Color border = isLocked
                ? new Color(1f, .84f, .20f, 1f)
                : (vis.ItemId != ObjectID.None
                    ? vis.RarityColor
                    : (isHotbar ? new Color(.70f, .54f, .26f, .9f) : new Color(.50f, .36f, .20f, .85f)));
            if (hovered && drag.IsHolding) border = new Color(.35f, 1f, .70f, 1f);

            FillRect(rect, bg);
            DrawBorder(rect, border, isLocked || hovered || vis.ItemId != ObjectID.None ? 2f : 1f);

            if (vis.Icon != null)
            {
                DrawSprite(new Rect(rect.x + 5, rect.y + 4, rect.width - 10, rect.height - 12), vis.Icon);
            }
            else if (vis.ItemId != ObjectID.None)
            {
                string shortName = AILoc.TruncateSafe(itemName, 4);
                float sw = AICompactFont.TextWidth(shortName);
                Label(new Rect(rect.x + Mathf.Max(2, (rect.width - sw) / 2), rect.y + 14, rect.width - 4, 14), shortName, Color.white);
            }

            if (vis.HasDurability)
            {
                Rect barBg = new Rect(rect.x + 5, rect.yMax - 7, rect.width - 10, 4);
                FillRect(barBg, new Color(.08f, .06f, .04f, .95f));
                Color dCol = vis.DurabilityRatio > 0.5f ? new Color(.45f, .92f, .35f) : (vis.DurabilityRatio > 0.25f ? new Color(1f, .80f, .25f) : new Color(1f, .30f, .25f));
                FillRect(new Rect(barBg.x, barBg.y, barBg.width * vis.DurabilityRatio, barBg.height), dCol);
            }
            else if (vis.ItemId != ObjectID.None && vis.Amount > 1)
            {
                string amt = vis.Amount.ToString();
                float aw = AICompactFont.TextWidth(amt);
                Label(new Rect(rect.xMax - aw - 3, rect.yMax - 15, aw + 2, 14), amt, Color.white);
            }

            if (isLocked)
            {
                FillRect(new Rect(rect.xMax - 12, rect.y + 2, 10, 11), new Color(.12f, .09f, .04f, .90f));
                Label(new Rect(rect.xMax - 10, rect.y + 1, 9, 12), "L", new Color(1f, .84f, .20f, 1f));
            }

            if (hovered)
            {
                if (drag.IsHolding)
                    hoveredHint = AILoc.F("hint.drop_bag_fmt", dragName, s);
                else if (isLocked)
                    hoveredHint = AILoc.T("hint.locked_slot");
                else if (vis.ItemId != ObjectID.None)
                {
                    string lockHint = AILoc.T("hint.lock_short");
                    hoveredHint = vis.HasDurability ? $"{itemName} ({vis.Amount}/{vis.MaxDurability}) · {lockHint}" : $"{itemName} x{vis.Amount} · {lockHint}";
                }
                else
                {
                    hoveredHint = isHotbar ? AILoc.F("hint.hotbar_lock_fmt", s) : AILoc.F("hint.bag_lock_fmt", s);
                }
            }

            var ev = Event.current;
            if (hovered && ev != null)
            {
                if (ev.type == EventType.MouseDown && (ev.button == 2 || (ev.button == 0 && ev.shift)))
                {
                    bool nowLocked = AISmartQuickStack.ToggleSlotLock(agent.Id, s);
                    ShowNotice(nowLocked ? AILoc.F("notice.bag_locked_fmt", s) : AILoc.F("notice.bag_unlocked_fmt", s));
                    ev.Use();
                }
                else if (ev.type == EventType.MouseDown && ev.button == 0)
                {
                    if (AIEquipHelper.TrySwapBagSlotWithHostCursor(_server, agent, companion, s, out string msg) && !string.IsNullOrEmpty(msg))
                    {
                        ShowNotice(msg);
                        _refreshAt = 0;
                    }
                    ev.Use();
                }
                else if (ev.type == EventType.MouseUp && ev.button == 0 && drag.IsHolding)
                {
                    ev.Use();
                }
                else if (ev.type == EventType.MouseDown && ev.button == 1 && vis.ItemId != ObjectID.None)
                {
                    AIEquipHelper.ReturnBagSlotToHost(_server, companion, s, out string msg);
                    ShowNotice(msg);
                    _refreshAt = 0;
                    ev.Use();
                }
            }
        }

        if (totalPages > 1)
        {
            if (Button(new Rect(panel.x + 8, panel.y + 314, 50, 20), AILoc.T("ui.prev"))) _bagPage = Math.Max(0, _bagPage - 1);
            string pg = $"{_bagPage + 1}/{totalPages}";
            float pw = AICompactFont.TextWidth(pg);
            Label(new Rect(panel.x + 62 + Mathf.Max(0, (40 - pw) / 2), panel.y + 315, pw + 4, 16), pg, Color.white);
            if (Button(new Rect(panel.x + 106, panel.y + 314, 50, 20), AILoc.T("ui.next"))) _bagPage = Math.Min(totalPages - 1, _bagPage + 1);
        }
        else
        {
            string footer = !string.IsNullOrEmpty(hoveredHint) ? AILoc.TruncateSafe(hoveredHint, 22) : AILoc.T("hint.bag_footer");
            Label(new Rect(panel.x + 8, panel.y + 317, 152, 14), footer, new Color(.84f, .78f, .64f));
        }
        if (Button(new Rect(panel.xMax - 142, panel.y + 314, 52, 20), AILoc.T("ui.sort")))
        {
            ShowNotice(AISmartQuickStack.SortCompanionBag(_server, agent, companion));
            _refreshAt = 0;
        }
        if (ButtonColored(new Rect(panel.xMax - 86, panel.y + 314, 78, 20), AILoc.T("ui.quick_stack"), MintColor))
        {
            ShowNotice(AISmartQuickStack.QuickStackOne(_server, agent));
            _refreshAt = 0;
        }
    }

    private void DrawSlotPicker(Rect panel, Entity companion, AIEquipHelper.SlotDef sel)
    {
        var worn = AIEquipHelper.ReadSlotVisual(_server, companion, sel.TargetSlot);
        if (Button(new Rect(panel.x + 8, panel.y + 74, 68, 22), AILoc.T("ui.back"))) { _equipSlotIndex = -1; _vanitySlotIndex = -1; _equipPage = 0; return; }
        if (worn.ItemId != ObjectID.None && Button(new Rect(panel.x + 80, panel.y + 74, 74, 22), AILoc.T("ui.unequip")))
        {
            AIEquipHelper.UnequipSlot(_server, companion, sel, out string msg);
            ShowNotice(msg);
            _refreshAt = 0;
        }
        Label(new Rect(panel.x + 162, panel.y + 76, 138, 18), AILoc.SlotLabel(sel.Label), new Color(.4f, 1f, .75f));

        var items = AIEquipHelper.ListCandidates(_server, companion, sel);
        const int perPage = 7;
        int totalPages = Math.Max(1, (items.Count + perPage - 1) / perPage);
        if (_equipPage >= totalPages) _equipPage = totalPages - 1;
        if (_equipPage < 0) _equipPage = 0;

        if (items.Count == 0)
        {
            Label(new Rect(panel.x + 10, panel.y + 114, Width - 20, 20), AILoc.T("ui.no_matching_items"), new Color(.85f, .75f, .5f));
        }
        else
        {
            int start = _equipPage * perPage;
            int end = Math.Min(items.Count, start + perPage);
            for (int idx = start; idx < end; idx++)
            {
                var c = items[idx];
                int row = idx - start;
                Rect r = new Rect(panel.x + 8, panel.y + 102 + row * 30, Width - 16, 26);
                bool hov = r.Contains(Event.current.mousePosition);
                FillRect(r, hov ? new Color(.44f, .31f, .17f, 1f) : new Color(.28f, .20f, .11f, 1f));
                DrawBorder(r, c.RarityColor, 1f);
                if (c.Icon != null) DrawSprite(new Rect(r.x + 3, r.y + 2, 22, 22), c.Icon);
                string tagText = c.SourceTag == "You" ? AILoc.T("ui.you_tag") : c.SourceTag;
                string itemDisp = LocalItemName(c.ItemId, c.DisplayName);
                string label = AILoc.TruncateSafe("[" + tagText + "] " + itemDisp, 28);
                Label(new Rect(r.x + 28, r.y + 5, r.width - 32, 16), label, c.SourceTag == "You" ? new Color(.4f, 1f, .75f) : Color.white);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    AIEquipHelper.EquipItem(_server, companion, c, sel, out string msg);
                    ShowNotice(msg);
                    _equipSlotIndex = -1;
                    _vanitySlotIndex = -1;
                    _refreshAt = 0;
                    return;
                }
            }
        }
        if (totalPages > 1)
        {
            if (Button(new Rect(panel.x + 8, panel.y + 314, 60, 20), AILoc.T("ui.prev"))) _equipPage = Math.Max(0, _equipPage - 1);
            Label(new Rect(panel.x + 124, panel.y + 315, 62, 18), $"{_equipPage + 1}/{totalPages}", Color.white);
            if (Button(new Rect(panel.xMax - 68, panel.y + 314, 60, 20), AILoc.T("ui.next"))) _equipPage = Math.Min(totalPages - 1, _equipPage + 1);
        }
    }

    private bool ReadCompanionHpValues(Entity companion, out int hp, out int maxHp)
    {
        hp = 0; maxHp = 0;
        try
        {
            if (_server != null && _server.IsCreated && companion != Entity.Null
                && _server.EntityManager.Exists(companion)
                && !_server.EntityManager.HasComponent<Disabled>(companion)
                && _server.EntityManager.HasComponent<HealthCD>(companion))
            {
                var em = _server.EntityManager;
                var h = em.GetComponentData<HealthCD>(companion);
                maxHp = em.HasBuffer<SummarizedConditionEffectsBuffer>(companion)
                    ? h.GetMaxHealthWithConditions(em.GetBuffer<SummarizedConditionEffectsBuffer>(companion))
                    : h.maxHealth;
                if (maxHp <= 0) maxHp = h.maxHealth;
                hp = Mathf.Clamp(h.health, 0, maxHp > 0 ? maxHp : Math.Max(0, h.health));
                return maxHp > 0;
            }
        }
        catch { }
        return false;
    }

    private string ReadCompanionHp(Entity companion)
    {
        if (ReadCompanionHpValues(companion, out int hp, out int maxHp))
            return $"HP {hp}/{maxHp}";
        return "HP --";
    }

    private void HandleDrag(Rect bar, Rect panel)
    {
        var ev = Event.current;
        if (ev == null) return;
        Vector2 mp = ev.mousePosition;
        Rect barGrip = new Rect(bar.x, bar.y, 22f, bar.height);
        Rect panelHandle = panel.width > 0f ? new Rect(panel.x, panel.y, panel.width - 32f, 26f) : Rect.zero;
        bool onEditBtn = _selected >= 0 && _selected < SettingsIndex && _editBtnRect.width > 0f && _editBtnRect.Contains(mp);
        bool onLangBtn = _selected == SettingsIndex && !_teachingChatter && _langBtnRect.width > 0f && _langBtnRect.Contains(mp);
        bool onTeachHeaderBtn = _selected == SettingsIndex && _teachingChatter
            && ((_teachBackRect.width > 0f && _teachBackRect.Contains(mp)) || (_teachChatRect.width > 0f && _teachChatRect.Contains(mp)));
        bool onHandle = barGrip.Contains(mp) || (panelHandle.width > 0f && panelHandle.Contains(mp) && !onEditBtn && !onLangBtn && !onTeachHeaderBtn);

        if (!_isDragging)
        {
            if (onHandle && ev.type == EventType.MouseDown && ev.button == 1)
            {
                _hasCustomPos = false;
                PlayerPrefs.DeleteKey(PrefHasPos);
                PlayerPrefs.DeleteKey(PrefBarX);
                PlayerPrefs.DeleteKey(PrefBarY);
                PlayerPrefs.Save();
                ev.Use();
                return;
            }
            if (onHandle && ev.type == EventType.MouseDown && ev.button == 0)
            {
                _isDragging = true;
                _dragOffset = new Vector2(bar.x, bar.y) - mp;
                ev.Use();
            }
        }
        else
        {
            if (ev.type == EventType.MouseDrag || ev.type == EventType.MouseMove)
            {
                _hasCustomPos = true;
                _customBarPos = mp + _dragOffset;
                ev.Use();
            }
            else if (ev.type == EventType.MouseUp && ev.button == 0)
            {
                _isDragging = false;
                _hasCustomPos = true;
                Rect clamped = Bar;
                _customBarPos = new Vector2(clamped.x, clamped.y);
                PlayerPrefs.SetInt(PrefHasPos, 1);
                PlayerPrefs.SetFloat(PrefBarX, _customBarPos.x);
                PlayerPrefs.SetFloat(PrefBarY, _customBarPos.y);
                PlayerPrefs.Save();
                ev.Use();
            }
        }
    }

    private void ShowNotice(string msg)
    {
        _equipNotice = msg;
        _equipNoticeUntil = Time.unscaledTime + 3f;
    }

    // Core Keeper-style inset bevel slot (#6E4B2C fill, dark inner top/left #4A301C, warm highlight bottom/right #8B623F).
    private static void DrawInsetBevel(Rect rect, float t)
    {
        Color dark = new Color(0.290f, 0.188f, 0.110f, 1f);   // #4A301C
        Color light = new Color(0.545f, 0.384f, 0.247f, 1f);  // #8B623F
        FillRect(new Rect(rect.x, rect.y, rect.width, t), dark);
        FillRect(new Rect(rect.x, rect.y, t, rect.height), dark);
        FillRect(new Rect(rect.x, rect.yMax - t, rect.width, t), light);
        FillRect(new Rect(rect.xMax - t, rect.y, t, rect.height), light);
    }

    private static void DrawInsetSlot(Rect rect, bool hovered, bool hasItem, Color accentBorder, bool forceAccent)
    {
        Color fill = hovered ? new Color(0.50f, 0.35f, 0.21f, 1f) : new Color(0.431f, 0.294f, 0.173f, 1f); // #6E4B2C
        FillRect(rect, fill);
        DrawInsetBevel(rect, 2f);
        if (forceAccent || (hasItem && accentBorder.a > 0.05f))
            DrawBorder(rect, accentBorder, 2f);
    }

    // Read-only cache of empty-slot silhouette sprites from vanilla CharacterWindowUI InventorySlotUI + 16x16 pixel-art fallbacks.
    private static readonly System.Collections.Generic.Dictionary<string, Texture2D> _fallbackSilhouettes = new System.Collections.Generic.Dictionary<string, Texture2D>(10);
    private static readonly System.Collections.Generic.Dictionary<string, (Sprite sprite, Color color)> _vanillaSilhouettes = new System.Collections.Generic.Dictionary<string, (Sprite, Color)>(10);
    private static bool _vanillaSilhouettesScanned;

    private static void TryCacheVanillaSilhouettes()
    {
        if (_vanillaSilhouettesScanned) return;
        var cw = Manager.ui != null ? Manager.ui.characterWindow : null;
        if (cw == null) return;
        try
        {
            var uiSlots = cw.GetComponentsInChildren<InventorySlotUI>(true);
            for (int i = 0; i < uiSlots.Length; i++)
            {
                var u = uiSlots[i];
                if (u == null) continue;
                string key = null;
                switch (u.slotType)
                {
                    case ItemSlotsUIType.HelmSlot: key = "Helm"; break;
                    case ItemSlotsUIType.BreastSlot: key = "Chest"; break;
                    case ItemSlotsUIType.PantsSlot: key = "Legs"; break;
                    case ItemSlotsUIType.NecklaceSlot: key = "Neck"; break;
                    case ItemSlotsUIType.RingSlot1:
                    case ItemSlotsUIType.RingSlot2: key = "Ring"; break;
                    case ItemSlotsUIType.OffhandSlot: key = "Offhand"; break;
                    case ItemSlotsUIType.BagSlot: key = "Bag"; break;
                    case ItemSlotsUIType.LanternSlot: key = "Lantern"; break;
                }
                if (key == null || _vanillaSilhouettes.ContainsKey(key)) continue;
                // Strictly read backgroundIcon (fallback hintIcon), NEVER slot.icon (which can hold equipped items like SantaHelm).
                SpriteRenderer src = u.backgroundIcon != null && u.backgroundIcon.sprite != null ? u.backgroundIcon
                    : (u.hintIcon != null && u.hintIcon.sprite != null ? u.hintIcon : null);
                if (src != null)
                    _vanillaSilhouettes[key] = (src.sprite, src.color);
            }
            if (_vanillaSilhouettes.Count >= 6)
                _vanillaSilhouettesScanned = true;
        }
        catch { }
    }

    private static string NormalizeSilhouetteKey(string label)
    {
        if (string.IsNullOrEmpty(label)) return "Hand";
        string l = label.ToLowerInvariant();
        if (l.Contains("helm") || l.Contains("head") || l.Contains("hat")) return "Helm";
        if (l.Contains("neck")) return "Neck";
        if (l.Contains("ring")) return "Ring";
        if (l.Contains("chest") || l.Contains("breast") || l.Contains("body")) return "Chest";
        if (l.Contains("leg") || l.Contains("pant")) return "Legs";
        if (l.Contains("lantern")) return "Lantern";
        if (l.Contains("offhand") || l.Contains("shield")) return "Offhand";
        if (l.Contains("bag") || l.Contains("pouch")) return "Bag";
        return "Hand";
    }

    private static Texture2D GetFallbackSilhouette(string key)
    {
        if (_fallbackSilhouettes.TryGetValue(key, out Texture2D tex) && tex != null) return tex;
        string[] rows;
        switch (key)
        {
            case "Helm":
                rows = new[]
                {
                    "................",
                    ".....######.....",
                    "...##########...",
                    "..############..",
                    "..############..",
                    ".##############.",
                    ".###..####..###.",
                    ".###..####..###.",
                    ".##...####...##.",
                    ".##...####...##.",
                    "..##..####..##..",
                    "..###.####.###..",
                    "...##########...",
                    "....##....##....",
                    "................",
                    "................",
                };
                break;
            case "Neck":
                rows = new[]
                {
                    "................",
                    "....##....##....",
                    "...#........#...",
                    "..#..........#..",
                    "..#..........#..",
                    "..#..........#..",
                    "...#........#...",
                    "....#......#....",
                    ".....######.....",
                    "......####......",
                    ".....######.....",
                    ".....##..##.....",
                    "......####......",
                    ".......##.......",
                    "................",
                    "................",
                };
                break;
            case "Ring":
                rows = new[]
                {
                    "................",
                    "................",
                    "......####......",
                    ".....######.....",
                    "......####......",
                    "....###..###....",
                    "...##......##...",
                    "..##........##..",
                    "..##........##..",
                    "..##........##..",
                    "...##......##...",
                    "....###..###....",
                    ".....######.....",
                    "................",
                    "................",
                    "................",
                };
                break;
            case "Chest":
                rows = new[]
                {
                    "................",
                    "...###....###...",
                    "..#####..#####..",
                    ".##############.",
                    ".##############.",
                    ".###.######.###.",
                    ".##..######..##.",
                    ".....######.....",
                    ".....######.....",
                    ".....######.....",
                    ".....######.....",
                    "....########....",
                    "....###..###....",
                    "....##....##....",
                    "................",
                    "................",
                };
                break;
            case "Legs":
                rows = new[]
                {
                    "................",
                    "....########....",
                    "....########....",
                    "....########....",
                    "....########....",
                    "....###..###....",
                    "...####..####...",
                    "...####..####...",
                    "...###....###...",
                    "...###....###...",
                    "...###....###...",
                    "...###....###...",
                    "...###....###...",
                    "...###....###...",
                    "................",
                    "................",
                };
                break;
            case "Lantern":
                rows = new[]
                {
                    "................",
                    "......####......",
                    ".....#....#.....",
                    ".....######.....",
                    "....########....",
                    "....##.##.##....",
                    "....##.##.##....",
                    "....##.##.##....",
                    "....##.##.##....",
                    "....##.##.##....",
                    "....########....",
                    "...##########...",
                    "....########....",
                    "................",
                    "................",
                    "................",
                };
                break;
            case "Offhand":
                rows = new[]
                {
                    "................",
                    ".......##.......",
                    ".....####.##....",
                    "....########....",
                    "....########....",
                    "...#########....",
                    "..##########....",
                    "..##########....",
                    "...#########....",
                    "....#######.....",
                    ".....#####......",
                    ".....#####......",
                    ".....#####......",
                    "................",
                    "................",
                    "................",
                };
                break;
            case "Bag":
                rows = new[]
                {
                    "................",
                    "......####......",
                    ".....#....#.....",
                    "....########....",
                    "...##########...",
                    "..############..",
                    "..###.####.###..",
                    "..###.####.###..",
                    "..############..",
                    "..############..",
                    "..############..",
                    "...##########...",
                    "....########....",
                    "................",
                    "................",
                    "................",
                };
                break;
            default: // Hand (crossed-sword/weapon icon)
                rows = new[]
                {
                    "................",
                    "..##........##..",
                    "..###......###..",
                    "...###....###...",
                    "....###..###....",
                    ".....######.....",
                    "......####......",
                    ".....######.....",
                    "...####..####...",
                    "..####....####..",
                    "..###......###..",
                    "...#........#...",
                    ".###........###.",
                    ".##..........##.",
                    "................",
                    "................",
                };
                break;
        }
        tex = new Texture2D(16, 16, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
            name = "CC_Sil_" + key
        };
        var pixels = new Color32[256];
        Color32 ink = new Color32(255, 255, 255, 255);
        Color32 clear = new Color32(0, 0, 0, 0);
        for (int y = 0; y < 16; y++)
        {
            string row = rows[15 - y];
            for (int x = 0; x < 16; x++)
                pixels[y * 16 + x] = (x < row.Length && row[x] == '#') ? ink : clear;
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, false);
        _fallbackSilhouettes[key] = tex;
        return tex;
    }

    private static void DrawEmptySlotSilhouette(Rect rect, string label)
    {
        TryCacheVanillaSilhouettes();
        string key = NormalizeSilhouetteKey(label);
        Color old = GUI.color;
        if (_vanillaSilhouettes.TryGetValue(key, out var entry) && entry.sprite != null && entry.sprite.texture != null)
        {
            // Keep vanilla sprite's own cached tint (do NOT darken an already-brown sprite to black).
            GUI.color = entry.color.a > 0.05f ? entry.color : Color.white;
            DrawSprite(rect, entry.sprite);
        }
        else
        {
            Texture2D fb = GetFallbackSilhouette(key);
            if (fb != null)
            {
                GUI.color = new Color(0.24f, 0.15f, 0.09f, 0.90f); // warm dark-brown tint for white 16x16 fallback
                float side = Mathf.Floor(Mathf.Min(rect.width, rect.height));
                Rect r = new Rect(Mathf.Round(rect.x + (rect.width - side) * 0.5f), Mathf.Round(rect.y + (rect.height - side) * 0.5f), side, side);
                GUI.DrawTexture(r, fb, ScaleMode.ScaleToFit, true);
            }
        }
        GUI.color = old;
    }

    private static void DrawSprite(Rect rect, Sprite sprite)
    {
        if (sprite == null || sprite.texture == null) return;
        Texture2D tex = sprite.texture;
        Rect tr = sprite.textureRect;
        if (tr.width <= 0f || tr.height <= 0f) return;
        // Crisp integer-preferred aspect-locked scaling (min target height >= 58% of slot for short swords/rods)
        float fitScale = Mathf.Min(rect.width / tr.width, rect.height / tr.height);
        int intScale = Mathf.Clamp(Mathf.FloorToInt(fitScale), 1, 4);
        float scale = (tr.height * intScale >= rect.height * 0.58f && tr.width * intScale <= rect.width) ? intScale : fitScale;
        float drawW = Mathf.Round(tr.width * scale);
        float drawH = Mathf.Round(tr.height * scale);
        Rect drawRect = new Rect(
            Mathf.Round(rect.x + (rect.width - drawW) * 0.5f),
            Mathf.Round(rect.y + (rect.height - drawH) * 0.5f),
            drawW, drawH);
        Rect uv = new Rect(tr.x / tex.width, tr.y / tex.height, tr.width / tex.width, tr.height / tex.height);
        GUI.DrawTextureWithTexCoords(drawRect, tex, uv, true);
    }

    private static void FillRect(Rect rect, Color color)
    {
        Color old = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = old;
    }

    private static void DrawBorder(Rect rect, Color color, float t)
    {
        FillRect(new Rect(rect.x, rect.y, rect.width, t), color);
        FillRect(new Rect(rect.x, rect.yMax - t, rect.width, t), color);
        FillRect(new Rect(rect.x, rect.y, t, rect.height), color);
        FillRect(new Rect(rect.xMax - t, rect.y, t, rect.height), color);
    }

    private static void Label(Rect rect, string text, Color color) => AICompactFont.Draw(rect, text, 1, color);
    private static void LabelWrapped(Rect rect, string text, Color color) => AICompactFont.DrawWrapped(rect, text, color);
    private bool Button(Rect rect, string text, bool selected = false)
    {
        bool clicked = GUI.Button(rect, GUIContent.none, _button);
        Rect inner = new Rect(rect.x + 2f, rect.y, Mathf.Max(4f, rect.width - 4f), rect.height);
        AICompactFont.DrawFitted(inner, text, selected ? new Color(.4f, 1, .75f) : Color.white, TextAnchor.MiddleCenter, 9);
        return clicked;
    }

    private void DrawTeachChatterPanel(Rect panel)
    {
        Event ev = Event.current;
        if (ev != null && ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape)
        {
            _teachingChatter = false;
            _editingRule = null;
            ev.Use();
            return;
        }

        _teachBackRect = new Rect(panel.x + 8, panel.y + 5, 58, 20);
        if (Button(_teachBackRect, AILoc.T("ui.back")))
        {
            _teachingChatter = false;
            _editingRule = null;
            return;
        }
        Label(new Rect(panel.x + 70, panel.y + 6, 114, 18), "X5 AI Chatter", Color.white);
        bool chatOn = AIBanter.IsEnabled;
        _teachChatRect = new Rect(panel.x + 186, panel.y + 5, 90, 20);
        if (Button(_teachChatRect, AILoc.F("ui.chat_fmt", AILoc.T(chatOn ? "ui.state_on" : "ui.state_off")), chatOn))
        {
            AIBanter.SetEnabled(!chatOn);
            ShowNotice(AIBanter.IsEnabled ? AILoc.T("notice.chat_on") : AILoc.T("notice.chat_off"));
        }
        if (Button(new Rect(panel.xMax - 28, panel.y + 5, 22, 20), "X")) { _selected = -1; ResetSubModes(); return; }

        float sx = panel.x + 8f;
        float sy = panel.y + 30f;
        const float allW = 48f;
        float memberW = (Width - 16f - allW - 8f) / 4f;
        if (Button(new Rect(sx, sy, allW, 20), AILoc.T("ui.all"), _teachScopeIdx == 0)) { _teachScopeIdx = 0; _teachListPage = 0; }
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            Rect mr = new Rect(sx + allW + 2f + i * (memberW + 2f), sy, memberW, 20);
            if (Button(mr, AILoc.TruncateSafe(ag.DisplayName, 8), _teachScopeIdx == i + 1))
            {
                _teachScopeIdx = i + 1;
                _teachListPage = 0;
            }
        }
        string curScope = _teachScopeIdx == 0 ? "all" : AIAgent.All[_teachScopeIdx - 1].Id;

        string focused = GUI.GetNameOfFocusedControl();
        if (focused == "CC_TeachQ") _lastTeachField = 0;
        else if (focused == "CC_TeachA") _lastTeachField = 1;

        Label(new Rect(panel.x + 10, panel.y + 54, Width - 20, 16), AILoc.T("ui.teach_q"), new Color(.94f, .86f, .64f));
        _teachTriggerBuf = AICompactFont.DrawTextField(new Rect(panel.x + 10, panel.y + 71, Width - 20, 22), _teachTriggerBuf, "CC_TeachQ");
        if (_focusTeachTriggerNext)
        {
            _focusTeachTriggerNext = false;
            GUI.FocusControl("CC_TeachQ");
        }

        Label(new Rect(panel.x + 10, panel.y + 97, Width - 20, 16), AILoc.T("ui.teach_a"), new Color(.94f, .86f, .64f));
        _teachReplyBuf = AICompactFont.DrawTextField(new Rect(panel.x + 10, panel.y + 114, Width - 20, 22), _teachReplyBuf, "CC_TeachA");
        if (_focusTeachReplyNext)
        {
            _focusTeachReplyNext = false;
            GUI.FocusControl("CC_TeachA");
        }

        float cy = panel.y + 139f;
        float chipW = (Width - 20f - 8f) / 5f;
        string[] chipLabels = { AILoc.T("ui.chip_host"), AILoc.T("ui.chip_me"), AILoc.T("ui.chip_hp"), AILoc.T("ui.chip_hunger"), AILoc.T("ui.chip_or") };
        string[] chipTokens = { "{host}", "{me}", "{hp}", "{hunger}", " | " };
        for (int i = 0; i < 5; i++)
        {
            if (Button(new Rect(panel.x + 10f + i * (chipW + 2f), cy, chipW, 19f), chipLabels[i]))
            {
                string tok = chipTokens[i];
                if (tok == " | " && _lastTeachField == 0)
                {
                    _teachTriggerBuf = (_teachTriggerBuf ?? "").TrimEnd() + " | ";
                    _focusTeachTriggerNext = true;
                }
                else
                {
                    if (tok == " | ") _teachReplyBuf = (_teachReplyBuf ?? "").TrimEnd() + " | ";
                    else _teachReplyBuf = (_teachReplyBuf ?? "") + tok;
                    _focusTeachReplyNext = true;
                }
                GUIUtility.keyboardControl = 0;
                GUIUtility.hotControl = 0;
            }
        }

        bool isEditing = _editingRule != null;
        if (Button(new Rect(panel.x + 10, panel.y + 162, 132, 22), AILoc.T(isEditing ? "ui.teach_update" : "ui.teach_save"), true))
        {
            bool ok = isEditing
                ? AIBanter.UpdateTeachRule(_editingRule, curScope, _teachTriggerBuf, _teachReplyBuf, out string msg)
                : AIBanter.AddTeachRule(curScope, _teachTriggerBuf, _teachReplyBuf, out msg);
            if (ok)
            {
                _editingRule = null;
                _teachTriggerBuf = "";
                _teachReplyBuf = "";
                GUIUtility.keyboardControl = 0;
            }
            ShowNotice(msg);
        }
        if (Button(new Rect(panel.x + 146, panel.y + 162, 82, 22), AILoc.T("ui.teach_test")))
        {
            AIBanter.PreviewSpeak(_server, curScope, _teachReplyBuf, out string tMsg);
            ShowNotice(tMsg);
        }
        if (Button(new Rect(panel.x + 232, panel.y + 162, 68, 22), AILoc.T(isEditing ? "ui.teach_cancel" : "ui.teach_clear_input")))
        {
            _editingRule = null;
            _teachTriggerBuf = "";
            _teachReplyBuf = "";
            GUIUtility.keyboardControl = 0;
        }

        var rules = AIBanter.GetRules(curScope);
        int perPage = 4;
        int totalPages = Math.Max(1, (rules.Count + perPage - 1) / perPage);
        _teachListPage = Mathf.Clamp(_teachListPage, 0, totalPages - 1);

        string savedHdr = $"{AILoc.T("ui.teach_saved_hdr")} ({rules.Count})";
        Label(new Rect(panel.x + 10, panel.y + 191, 112, 16), AILoc.TruncateSafe(savedHdr, 24), new Color(.90f, .80f, .60f));
        if (Button(new Rect(panel.x + 124, panel.y + 190, 48, 18), AILoc.T("ui.teach_copy")))
        {
            AIBanter.ExportToClipboard(out string cMsg);
            ShowNotice(cMsg);
        }
        if (Button(new Rect(panel.x + 175, panel.y + 190, 42, 18), AILoc.T("ui.teach_paste")))
        {
            AIBanter.ImportFromClipboard(out string pMsg);
            ShowNotice(pMsg);
        }
        if (Button(new Rect(panel.xMax - 90, panel.y + 190, 22, 18), "<")) _teachListPage = (_teachListPage - 1 + totalPages) % totalPages;
        Label(new Rect(panel.xMax - 64, panel.y + 191, 36, 16), $"{_teachListPage + 1}/{totalPages}", Color.white);
        if (Button(new Rect(panel.xMax - 28, panel.y + 190, 22, 18), ">")) _teachListPage = (_teachListPage + 1) % totalPages;

        float ry = panel.y + 213f;
        int start = _teachListPage * perPage;
        for (int i = 0; i < perPage && start + i < rules.Count; i++)
        {
            var r = rules[start + i];
            Rect row = new Rect(panel.x + 8, ry + i * 38f, Width - 16, 34f);
            bool selectedRow = ReferenceEquals(_editingRule, r);
            FillRect(row, selectedRow ? new Color(.28f, .21f, .09f, .96f) : new Color(.18f, .13f, .07f, .92f));
            DrawBorder(row, selectedRow ? new Color(1f, .78f, .25f, .98f) : new Color(.44f, .33f, .20f, .8f), selectedRow ? 1.6f : 1f);

            string scopeTag = r.scope == "all" ? AILoc.T("ui.all") : (AIAgent.ById(r.scope)?.DisplayName ?? r.scope);
            string firstAns = r.responses != null && r.responses.Count > 0 ? r.responses[0] : "";
            string countSuffix = (r.responses != null && r.responses.Count > 1) ? $" (x{r.responses.Count})" : "";
            string lineText = $"[{scopeTag}] {r.trigger} -> {firstAns}{countSuffix}";
            Label(new Rect(row.x + 6, row.y + 7, row.width - 34, 20), AILoc.TruncateSafe(lineText, 35), new Color(1f, .96f, .86f));

            Rect editZone = new Rect(row.x, row.y, row.width - 28, row.height);
            if (ev != null && ev.type == EventType.MouseDown && ev.button == 0 && editZone.Contains(ev.mousePosition))
            {
                _editingRule = r;
                _teachScopeIdx = 0;
                if (r.scope != "all")
                {
                    var ag = AIAgent.ById(r.scope);
                    if (ag != null) _teachScopeIdx = ag.Index + 1;
                }
                _teachTriggerBuf = r.trigger;
                _teachReplyBuf = r.responses != null ? string.Join(" | ", r.responses) : "";
                GUIUtility.keyboardControl = 0;
                ShowNotice($"Editing '{r.trigger}'");
                ev.Use();
            }

            if (Button(new Rect(row.xMax - 24, row.y + 6, 20, 22), "X"))
            {
                if (ReferenceEquals(_editingRule, r)) _editingRule = null;
                AIBanter.RemoveRule(r);
                ShowNotice("Removed rule");
                return;
            }
        }

        FillRect(new Rect(panel.x + 8, panel.y + 370, Width - 16, 1f), new Color(.48f, .35f, .20f, .7f));
        bool showFootNotice = !string.IsNullOrEmpty(_equipNotice) && Time.unscaledTime < _equipNoticeUntil;
        AICompactFont.DrawWrapped(
            new Rect(panel.x + 10, panel.y + 375, Width - 20, 34),
            showFootNotice ? _equipNotice : AILoc.T("ui.teach_footer_tip"),
            showFootNotice ? MintColor : new Color(.78f, .72f, .60f));
    }

    private void DrawSpeechBubbles(int scale)
    {
        Camera cam = Camera.main;
        if (cam == null) return;
        var em = _server.EntityManager;
        float uiW = Screen.width / (float)scale;
        float uiH = Screen.height / (float)scale;
        Color oldCol = GUI.color;

        Color[] roleColors =
        {
            new Color(.35f, .78f, .95f, .95f),
            new Color(.95f, .62f, .28f, .95f),
            new Color(.72f, .52f, .98f, .95f),
            new Color(.38f, .90f, .62f, .95f),
        };

        var placedBubbles = new System.Collections.Generic.List<Rect>(4);

        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            if (!AIPlayerSpikeMod.IsJoined(ag)) continue;
            if (!AIBanter.TryGetBubble(ag, out string text, out float alpha)) continue;

            Vector3 worldPos;
            if (!AIAppearanceHelper.TryGetCompanionVisualPos(ag, out worldPos))
            {
                Entity pe = AIPlayerSpikeMod.ServerPlayerOf(ag);
                if (pe == Entity.Null || !em.Exists(pe) || !em.HasComponent<Unity.Transforms.LocalTransform>(pe)) continue;
                var lp = em.GetComponentData<Unity.Transforms.LocalTransform>(pe).Position;
                worldPos = new Vector3(lp.x, lp.y, lp.z);
            }

            Vector3 headWorldPos = worldPos + new Vector3(0f, 0f, 1.85f);
            Vector3 vp = cam.WorldToViewportPoint(headWorldPos);
            if (vp.z <= 0f || vp.x < -0.1f || vp.x > 1.1f || vp.y < -0.1f || vp.y > 1.1f) continue;

            float sx = (vp.x * Screen.width) / scale;
            float sy = ((1f - vp.y) * Screen.height) / scale;

            string display = $"{ag.DisplayName}: {text}";
            AICompactFont.MeasureWrapped(display, 260f, out string wrapped, out float innerW, out float innerH);
            float bubbleW = innerW + 16f;
            float bubbleH = innerH + 12f;
            float bx = Mathf.Clamp(sx - bubbleW * 0.5f, 6f, Mathf.Max(6f, uiW - bubbleW - 6f));
            float by = Mathf.Clamp(sy - bubbleH - 4f, 34f, Mathf.Max(34f, uiH - bubbleH - 6f));
            Rect box = new Rect(bx, by, bubbleW, bubbleH);

            for (int p = 0; p < placedBubbles.Count; p++)
            {
                if (box.Overlaps(placedBubbles[p]))
                {
                    box.y = Mathf.Max(34f, placedBubbles[p].y - bubbleH - 4f);
                }
            }
            placedBubbles.Add(box);

            Color border = WarboundAddonApi.GetBubbleColorOverride(i) ?? roleColors[i % roleColors.Length];
            border.a *= alpha;
            FillRect(box, new Color(.10f, .08f, .05f, .90f * alpha));
            DrawBorder(box, border, 1.4f);
            AICompactFont.DrawPreWrapped(new Rect(box.x + 8f, box.y + 5f, innerW + 4f, innerH + 4f), wrapped, new Color(1f, .97f, .88f, alpha));
        }
        GUI.color = oldCol;
    }

    internal static void AddonFillRect(Rect rect, Color color) => FillRect(rect, color);
    internal static void AddonDrawBorder(Rect rect, Color color, float thickness) => DrawBorder(rect, color, thickness);
    internal static void AddonDrawSprite(Rect rect, Sprite sprite, Color tint)
    {
        if (sprite == null || sprite.texture == null) return;
        Color old = GUI.color;
        GUI.color = tint;
        DrawSprite(rect, sprite);
        GUI.color = old;
    }
    internal static bool AddonDrawButton(Rect rect, string text, bool selected) =>
        _instance != null && _instance.Button(rect, text, selected);
    internal static bool AddonDrawButtonColored(Rect rect, string text, Color textColor) =>
        _instance != null && _instance.ButtonColored(rect, text, textColor);
    internal static void AddonShowNotice(string text)
    {
        if (_instance != null && !string.IsNullOrEmpty(text))
            _instance.ShowNotice(text);
    }

    internal static void Shutdown()
    {
        AIAppearanceHelper.Shutdown();
        if (_instance != null) { _instance._capture.Reset(); Destroy(_instance.gameObject); }
        _instance = null; _inputPatched = false;
    }
}
