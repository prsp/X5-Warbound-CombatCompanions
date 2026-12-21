using System;
using Unity.Entities;
using UnityEngine;

// Compact IMGUI companion panel with a Core Keeper-style 3-column Equipment Grid.
// Reads live ECS data from the server world; swaps go through UIActionBuffer (Inventory.Create.Swap).
// Never modifies CharacterWindowUI, playerInventoryUI, or X5MultiPet.
internal sealed class AIInfoPanel : MonoBehaviour
{
    private static AIInfoPanel _instance;
    private static bool _inputPatched;
    private readonly AIUiPointerCapture _capture = new AIUiPointerCapture();
    private World _server;
    private bool _hosted;
    private int _selected = -1;
    private int _tab; // 0 = Skills, 1 = Equipment, 2 = Bag
    private int _equipSlotIndex = -1;
    private int _equipPage;
    private int _bagPage;
    private string _equipNotice = "";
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
        if (_instance.Visible && _instance._selected >= 0 && Time.unscaledTime >= _instance._refreshAt)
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
            catch (Exception e) { _instance._snapshot = new AIInfoSnapshot { Status = "Loading info..." }; AIPlayerSpikeMod.LogError("AI-UI snapshot failed", e); }
        }
    }

    // Always hides when Map or Pause Menu is active.
    // Top bar shows when hudEnabled OR inventory (TAB) is open (TAB overrides hudEnabled=false).
    // Detail panel only opens while inventory (TAB) is open.
    private bool IsMapOrMenuOpen => Manager.ui == null || Manager.ui.isShowingMap || (Manager.menu != null && Manager.menu.IsAnyMenuActive());
    private bool IsInventoryOpen => Manager.ui != null && (Manager.ui.isAnyInventoryShowing || Manager.ui.isPlayerEquipmentShowing || Manager.ui.isVanitySlotsShowing);
    private bool CanDrawBase => _hosted && _inputPatched && AICompactFont.Ready && Layout.Fits && Manager.main != null && Manager.main.player != null && !IsMapOrMenuOpen;
    private bool ShowTopBar => CanDrawBase && (HudEnabled || IsInventoryOpen);
    private bool ShowPanel => ShowTopBar && _selected >= 0;
    private bool Visible => ShowPanel;

    private bool SampleCapture()
    {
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

    private void DrawPanel()
    {
        if (_button == null) _button = new GUIStyle(GUI.skin.button) { padding = new RectOffset(0, 0, 0, 0) };
        Rect bar = Bar;
        HandleDrag(bar, ShowPanel ? Panel : Rect.zero);
        bar = Bar;
        FillRect(bar, new Color(.08f, .06f, .04f, .94f));
        DrawBorder(bar, new Color(.48f, .35f, .20f, .9f), 1f);
        // Sleek drag grip on the left side of the tab bar (R-Click resets position)
        Rect grip = new Rect(bar.x + 2, bar.y + 3, 18, 22);
        FillRect(grip, new Color(.22f, .16f, .09f, .95f));
        Label(new Rect(grip.x + 3, grip.y + 3, 14, 16), "::", new Color(.78f, .64f, .44f));
        // Compact hide/fold button next to grip (saves hudEnabled=false; TAB still overrides visibility)
        Rect hideBtn = new Rect(bar.x + 22, bar.y + 3, 16, 22);
        if (Button(hideBtn, HudEnabled ? "-" : "+", !HudEnabled))
        {
            SetHudEnabled(!HudEnabled);
        }
        float tabsX = bar.x + 40f;
        float tabsW = Width - 44f;
        float bw = (tabsW - (AIAgent.All.Length - 1) * 2f) / AIAgent.All.Length;
        for (int i = 0; i < AIAgent.All.Length; i++)
        {
            var ag = AIAgent.All[i];
            Rect r = new Rect(tabsX + i * (bw + 2f), bar.y + 3, bw, 22);
            if (Button(r, ag.Name, _selected == i))
            {
                _selected = _selected == i ? -1 : i;
                _equipSlotIndex = -1;
                _equipPage = 0;
                _equipNotice = "";
                _snapshot = new AIInfoSnapshot { Status = "Loading info..." };
                _refreshAt = 0;
            }
            // Compact HP bar along the bottom edge of each online companion's tab button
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
        if (!ShowPanel) { DrawCursorOverlay(bar, Rect.zero); return; }

        Rect panel = Panel;
        FillRect(panel, new Color(.14f, .10f, .06f, .96f));
        DrawBorder(panel, new Color(.56f, .40f, .22f, 1f), 2f);

        Label(new Rect(panel.x + 10, panel.y + 6, Width - 150, 20), ":: " + AIAgent.All[_selected].Name + " · Info", Color.white);
        Entity selEnt = AIPlayerSpikeMod.ServerPlayerOf(AIAgent.All[_selected]);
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
        if (Button(new Rect(panel.xMax - 28, panel.y + 5, 22, 20), "X")) { _selected = -1; _equipSlotIndex = -1; return; }
        if (Button(new Rect(panel.x + 8, panel.y + 29, 96, 22), "Skills", _tab == 0)) { _tab = 0; _equipSlotIndex = -1; }
        if (Button(new Rect(panel.x + 107, panel.y + 29, 96, 22), "Equipment", _tab == 1)) { _tab = 1; _equipSlotIndex = -1; _equipPage = 0; }
        if (Button(new Rect(panel.x + 206, panel.y + 29, 96, 22), "Bag", _tab == 2)) { _tab = 2; _equipSlotIndex = -1; _bagPage = 0; }

        bool showNotice = !string.IsNullOrEmpty(_equipNotice) && Time.unscaledTime < _equipNoticeUntil;
        Label(new Rect(panel.x + 10, panel.y + 54, Width - 20, 16), showNotice ? _equipNotice : _snapshot.Status, showNotice ? new Color(.4f, 1f, .75f) : new Color(.78f, .74f, .64f));

        var agent = AIAgent.All[_selected];
        bool active = AIPlayerSpikeMod.IsActive(agent);
        bool joined = AIPlayerSpikeMod.IsJoined(agent);

        if (_tab == 1 && joined)
        {
            DrawEquipmentUI(panel, agent);
        }
        else if (_tab == 2 && joined)
        {
            DrawBagUI(panel, agent);
        }
        else
        {
            bool showEquip = _tab == 1;
            var rows = showEquip ? _snapshot.Equipment : _snapshot.Skills;
            if (rows.Length == 0) Label(new Rect(panel.x + 10, panel.y + 84, Width - 20, 20), "No info to display", Color.white);
            for (int i = 0; i < rows.Length; i++)
            {
                int column = showEquip ? 0 : i / 6, row = showEquip ? i : i % 6;
                Label(new Rect(panel.x + 10 + column * 148, panel.y + 82 + row * (showEquip ? 22 : 34), showEquip ? Width - 20 : 140, showEquip ? 20 : 30), rows[i], Color.white);
            }
        }

        bool combatOn = AICombatCommander.ModeText(agent).StartsWith("CombatAssist");
        bool mineOn = AICombatCommander.IsMiningAssist(agent);
        bool forageOn = AICombatCommander.IsForageAssist(agent);
        float ay = panel.yMax - 28;
        // 5 buttons sized cleanly for Width = 310px (6px margins, 3px gaps: 6+58+3+52+3+62+3+62+3+52 = 304)
        if (Button(new Rect(panel.x + 6, ay, 58, 22), active ? "Dismiss" : "Spawn", active))
        {
            if (active) AIPlayerSpikeMod.DismissFromUi(_server, agent);
            else AIPlayerSpikeMod.SpawnFromUi(agent);
            _equipSlotIndex = -1;
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 67, ay, 52, 22), joined ? (combatOn ? "Stop" : "Fight") : "Offline", joined && combatOn))
        {
            if (joined)
            {
                AIPlayerSpikeMod.SetCombatFromUi(_server, agent, !combatOn);
                _refreshAt = 0;
            }
        }
        if (Button(new Rect(panel.x + 122, ay, 62, 22), mineOn ? "Mine ON" : "MineOFF", mineOn))
        {
            AICombatCommander.SetMiningAssist(!mineOn, agent);
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 187, ay, 62, 22), forageOn ? "Food ON" : "FoodOFF", forageOn))
        {
            AICombatCommander.SetForageAssist(!forageOn, agent);
            _refreshAt = 0;
        }
        if (Button(new Rect(panel.x + 252, ay, 52, 22), "Recall"))
        {
            int n = AICombatCommander.RecallAll(_server);
            ShowNotice(n > 0 ? $"Recalling {n} companion(s)..." : "No online companions to recall");
        }

        // Draw cursor + dragged item icon ON TOP of the IMGUI panel so it never disappears behind our window!
        DrawCursorOverlay(bar, panel);
    }

    private void DrawCursorOverlay(Rect bar, Rect panel)
    {
        var ev = Event.current;
        if (ev == null) return;
        Vector2 mp = ev.mousePosition;
        bool inside = bar.Contains(mp) || (_selected >= 0 && panel.Contains(mp));
        if (!inside) return;

        // Draw dragged item icon + stack count on top of the panel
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

        // Draw crisp pixel arrow cursor matching Core Keeper's cyan/blue cursor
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

    // Core Keeper Character Window-style 3-column equipment grid:
    //   Left:   Helm, Chest, Legs, Lantern
    //   Center: Neck, Character box (rows 1-2), Hand
    //   Right:  Ring 1, Ring 2, Offhand, Bag
    private void DrawEquipmentUI(Rect panel, AIAgent agent)
    {
        Entity companion = AIPlayerSpikeMod.ServerPlayerOf(agent);
        var slots = AIEquipHelper.GetSlots(_server, companion);
        if (slots.Count < 10)
        {
            Label(new Rect(panel.x + 10, panel.y + 88, Width - 20, 20), "Equipment unavailable", Color.white);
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

        // Center character preview / status box (rows 1-2)
        Rect portrait = new Rect(col1 - 4f, baseY + rowStep, slotSize + 8f, slotSize * 2f + 6f);
        FillRect(portrait, new Color(.22f, .15f, .08f, .96f));
        DrawBorder(portrait, new Color(.48f, .35f, .20f, 1f), 1.5f);
        string pName = agent.Name;
        float ptw = AICompactFont.TextWidth(pName);
        Label(new Rect(portrait.x + Mathf.Max(2, (portrait.width - ptw) / 2), portrait.y + 18, portrait.width - 4, 18), pName, new Color(1f, .95f, .82f));
        string hpText = ReadCompanionHp(companion);
        float htw = AICompactFont.TextWidth(hpText);
        Label(new Rect(portrait.x + Mathf.Max(2, (portrait.width - htw) / 2), portrait.y + 44, portrait.width - 4, 18), hpText, new Color(.95f, .55f, .45f));
        string modeShort = AICombatCommander.ModeText(agent).StartsWith("CombatAssist") ? "FIGHT" : "IDLE";
        float mtw = AICompactFont.TextWidth(modeShort);
        Label(new Rect(portrait.x + Mathf.Max(2, (portrait.width - mtw) / 2), portrait.y + 74, portrait.width - 4, 18), modeShort, modeShort == "FIGHT" ? new Color(.4f, 1f, .75f) : new Color(.8f, .75f, .6f));

        // Slot index map from AIEquipHelper.GetSlots:
        // 0=Hand, 1=Helm, 2=Chest, 3=Legs, 4=Neck, 5=Ring1, 6=Ring2, 7=Offhand, 8=Bag, 9=Lantern
        int[] indices = { 1, 2, 3, 9, 4, 0, 5, 6, 7, 8 };
        Rect[] rects =
        {
            new Rect(col0, baseY + 0 * rowStep, slotSize, slotSize), // Helm
            new Rect(col0, baseY + 1 * rowStep, slotSize, slotSize), // Chest
            new Rect(col0, baseY + 2 * rowStep, slotSize, slotSize), // Legs
            new Rect(col0, baseY + 3 * rowStep, slotSize, slotSize), // Lantern
            new Rect(col1, baseY + 0 * rowStep, slotSize, slotSize), // Neck
            new Rect(col1, baseY + 3 * rowStep, slotSize, slotSize), // Hand
            new Rect(col2, baseY + 0 * rowStep, slotSize, slotSize), // Ring 1
            new Rect(col2, baseY + 1 * rowStep, slotSize, slotSize), // Ring 2
            new Rect(col2, baseY + 2 * rowStep, slotSize, slotSize), // Offhand
            new Rect(col2, baseY + 3 * rowStep, slotSize, slotSize), // Bag
        };

        string hoveredHint = "";
        Vector2 mp = Event.current != null ? Event.current.mousePosition : Vector2.zero;

        for (int i = 0; i < indices.Length; i++)
        {
            int slotIdx = indices[i];
            var def = slots[slotIdx];
            var rect = rects[i];
            var vis = AIEquipHelper.ReadSlotVisual(_server, companion, def.TargetSlot);
            bool hovered = rect.Contains(mp);

            // Background & border (Core Keeper warm brown slot + rarity border or drag highlight)
            Color bg = hovered ? new Color(.48f, .34f, .19f, 1f) : new Color(.36f, .25f, .14f, 1f);
            Color border = vis.ItemId != ObjectID.None ? vis.RarityColor : new Color(.56f, .40f, .22f, .9f);
            if (hovered && drag.IsHolding)
            {
                bool fits = AIEquipHelper.MatchesSlot(def, drag.ItemId, drag.Variation);
                border = fits ? new Color(.35f, 1f, .70f, 1f) : new Color(1f, .32f, .32f, 1f);
            }

            FillRect(rect, bg);
            DrawBorder(rect, border, vis.ItemId != ObjectID.None || hovered ? 2f : 1f);

            // Icon or empty silhouette label
            if (vis.Icon != null)
            {
                DrawSprite(new Rect(rect.x + 6, rect.y + 4, rect.width - 12, rect.height - 14), vis.Icon);
            }
            else if (vis.ItemId != ObjectID.None)
            {
                string shortName = vis.Name.Length > 7 ? vis.Name.Substring(0, 6) + "." : vis.Name;
                float sw = AICompactFont.TextWidth(shortName);
                Label(new Rect(rect.x + Mathf.Max(2, (rect.width - sw) / 2), rect.y + 18, rect.width - 4, 16), shortName, Color.white);
            }
            else
            {
                float lw = AICompactFont.TextWidth(def.Label);
                Label(new Rect(rect.x + Mathf.Max(2, (rect.width - lw) / 2), rect.y + 20, rect.width - 4, 16), def.Label, new Color(.65f, .50f, .34f, .85f));
            }

            // Durability bar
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
                    hoveredHint = $"Drop {drag.Name} -> {def.Label}";
                else if (vis.ItemId != ObjectID.None)
                    hoveredHint = vis.HasDurability ? $"{vis.Name} ({vis.Amount}/{vis.MaxDurability}) · R-Click unequip" : $"{vis.Name} · R-Click unequip";
                else
                    hoveredHint = $"{def.Label} · L-Click pick or drop item";
            }

            // Interaction: Drag & Drop release, Left-Click (drop or open picker), Right-Click (unequip)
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
                    // Swallow MouseUp so it never clicks through to the slot picker after dropping on MouseDown.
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

        string footer = !string.IsNullOrEmpty(hoveredHint) ? hoveredHint : "Drag item · L-Click pick · R-Click unequip";
        Label(new Rect(panel.x + 10, panel.y + 322, Width - 20, 14), footer, new Color(.84f, .78f, .64f));
    }

    // 6x5 draggable grid view of the companion's hotbar + main bag.
    private void DrawBagUI(Rect panel, AIAgent agent)
    {
        Entity companion = AIPlayerSpikeMod.ServerPlayerOf(agent);
        int totalSlots = AIEquipHelper.GetBagEnd(_server, companion);
        if (totalSlots <= 0)
        {
            Label(new Rect(panel.x + 10, panel.y + 88, Width - 20, 20), "Bag unavailable", Color.white);
            return;
        }

        const int cols = 6, rows = 5;
        const int perPage = cols * rows; // 30 slots per page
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

        for (int s = first; s < last; s++)
        {
            int idx = s - first;
            int col = idx % cols;
            int row = idx / cols;
            Rect rect = new Rect(startX + col * (slotSize + gap), startY + row * (slotSize + gap), slotSize, slotSize);
            var vis = AIEquipHelper.ReadSlotVisual(_server, companion, s);
            bool hovered = rect.Contains(mp);
            bool isHotbar = s < 10;

            Color bg = hovered
                ? new Color(.48f, .34f, .19f, 1f)
                : (isHotbar ? new Color(.38f, .28f, .15f, 1f) : new Color(.30f, .21f, .12f, 1f));
            Color border = vis.ItemId != ObjectID.None
                ? vis.RarityColor
                : (isHotbar ? new Color(.70f, .54f, .26f, .9f) : new Color(.50f, .36f, .20f, .85f));
            if (hovered && drag.IsHolding) border = new Color(.35f, 1f, .70f, 1f);

            FillRect(rect, bg);
            DrawBorder(rect, border, hovered || vis.ItemId != ObjectID.None ? 2f : 1f);

            if (vis.Icon != null)
            {
                DrawSprite(new Rect(rect.x + 5, rect.y + 4, rect.width - 10, rect.height - 12), vis.Icon);
            }
            else if (vis.ItemId != ObjectID.None)
            {
                string shortName = vis.Name.Length > 5 ? vis.Name.Substring(0, 4) + "." : vis.Name;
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

            if (hovered)
            {
                if (drag.IsHolding)
                    hoveredHint = $"Drop {drag.Name} -> Bag #{s}";
                else if (vis.ItemId != ObjectID.None)
                    hoveredHint = vis.HasDurability ? $"{vis.Name} ({vis.Amount}/{vis.MaxDurability}) · R-Click take" : $"{vis.Name} x{vis.Amount} · R-Click take";
                else
                    hoveredHint = isHotbar ? $"Hotbar #{s} · Drop item here" : $"Bag #{s} · Drop item here";
            }

            var ev = Event.current;
            if (hovered && ev != null)
            {
                if (ev.type == EventType.MouseDown && ev.button == 0 && drag.IsHolding)
                {
                    AIEquipHelper.TryDropToBagSlot(_server, companion, drag, s, out string msg);
                    ShowNotice(msg);
                    _refreshAt = 0;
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
            if (Button(new Rect(panel.x + 8, panel.y + 314, 56, 20), "Prev")) _bagPage = Math.Max(0, _bagPage - 1);
            string pg = $"{_bagPage + 1}/{totalPages}";
            float pw = AICompactFont.TextWidth(pg);
            Label(new Rect(panel.x + (Width - pw) / 2, panel.y + 315, pw + 4, 16), pg, Color.white);
            if (Button(new Rect(panel.xMax - 64, panel.y + 314, 56, 20), "Next")) _bagPage = Math.Min(totalPages - 1, _bagPage + 1);
        }
        else
        {
            string footer = !string.IsNullOrEmpty(hoveredHint) ? hoveredHint : "Drag from your bag · R-Click take back";
            Label(new Rect(panel.x + 10, panel.y + 318, Width - 20, 14), footer, new Color(.84f, .78f, .64f));
        }
    }

    private void DrawSlotPicker(Rect panel, Entity companion, AIEquipHelper.SlotDef sel)
    {
        var worn = AIEquipHelper.ReadSlotVisual(_server, companion, sel.TargetSlot);
        if (Button(new Rect(panel.x + 8, panel.y + 74, 68, 22), "< Back")) { _equipSlotIndex = -1; _equipPage = 0; return; }
        if (worn.ItemId != ObjectID.None && Button(new Rect(panel.x + 80, panel.y + 74, 74, 22), "Unequip"))
        {
            AIEquipHelper.UnequipSlot(_server, companion, sel, out string msg);
            ShowNotice(msg);
            _refreshAt = 0;
        }
        Label(new Rect(panel.x + 162, panel.y + 76, 138, 18), sel.Label, new Color(.4f, 1f, .75f));

        var items = AIEquipHelper.ListCandidates(_server, companion, sel);
        const int perPage = 7;
        int totalPages = Math.Max(1, (items.Count + perPage - 1) / perPage);
        if (_equipPage >= totalPages) _equipPage = totalPages - 1;
        if (_equipPage < 0) _equipPage = 0;

        if (items.Count == 0)
        {
            Label(new Rect(panel.x + 10, panel.y + 114, Width - 20, 20), "No matching items in AI or your bag", new Color(.85f, .75f, .5f));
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
                string label = "[" + c.SourceTag + "] " + c.DisplayName;
                if (label.Length > 30) label = label.Substring(0, 29) + ".";
                Label(new Rect(r.x + 28, r.y + 5, r.width - 32, 16), label, c.SourceTag == "You" ? new Color(.4f, 1f, .75f) : Color.white);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    AIEquipHelper.EquipItem(_server, companion, c, sel, out string msg);
                    ShowNotice(msg);
                    _equipSlotIndex = -1;
                    _refreshAt = 0;
                    return;
                }
            }
        }
        if (totalPages > 1)
        {
            if (Button(new Rect(panel.x + 8, panel.y + 314, 60, 20), "Prev")) _equipPage = Math.Max(0, _equipPage - 1);
            Label(new Rect(panel.x + 124, panel.y + 315, 62, 18), $"{_equipPage + 1}/{totalPages}", Color.white);
            if (Button(new Rect(panel.xMax - 68, panel.y + 314, 60, 20), "Next")) _equipPage = Math.Min(totalPages - 1, _equipPage + 1);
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
        bool onHandle = barGrip.Contains(mp) || (panelHandle.width > 0f && panelHandle.Contains(mp));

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

    private static void DrawSprite(Rect rect, Sprite sprite)
    {
        if (sprite == null || sprite.texture == null) return;
        Texture2D tex = sprite.texture;
        Rect tr = sprite.textureRect;
        Rect uv = new Rect(tr.x / tex.width, tr.y / tex.height, tr.width / tex.width, tr.height / tex.height);
        GUI.DrawTextureWithTexCoords(rect, tex, uv, true);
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
    private bool Button(Rect rect, string text, bool selected = false)
    {
        bool clicked = GUI.Button(rect, GUIContent.none, _button);
        float w = AICompactFont.TextWidth(text);
        Label(new Rect(rect.x + Mathf.Max(3, (rect.width - w) / 2), rect.y, rect.width - 6, rect.height), text, selected ? new Color(.4f, 1, .75f) : Color.white);
        return clicked;
    }
    internal static void Shutdown()
    {
        if (_instance != null) { _instance._capture.Reset(); Destroy(_instance.gameObject); }
        _instance = null; _inputPatched = false;
    }
}
