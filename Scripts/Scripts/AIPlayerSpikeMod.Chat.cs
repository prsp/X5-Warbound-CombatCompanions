// AIPlayerSpikeMod.Chat — extracted from the existing implementation; behavior and state ownership are unchanged.
using System;
using System.Collections.Generic;
using WarboundSafeIO;
using System.Text;
using HarmonyLib;
using Pug.Properties;
using PugMod;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using Unity.Networking.Transport;
using Unity.Networking.Transport.Utilities;
using Unity.Transforms;
using UnityEngine;

public partial class AIPlayerSpikeMod
{
    internal static void SetStewardFromUi(World server, AIAgent a, bool steward)
    {
        if (a == null) return;
        if (steward)
        {
            AIBaseSteward.SaveStewardForWorld(a, true);
            if (!IsActive(a))
            {
                SpawnFromUi(a);
                return;
            }
            if (IsJoined(a))
            {
                using (AIAgent.Enter(a))
                {
                    AICombatCommander.SetBaseSteward(server, _serverPlayer, teleportToBase: true);
                }
            }
        }
        else
        {
            AICombatCommander.ReturnStewardToParty(server, a);
        }
    }

    // ---------------------------------------------------------------- per-world on/off (host chat command)

    // Called from the Harmony prefix on the host's own NetworkCommSystem.SendChatMessage. Returns true when the
    // message was an /ai command (then it is not sent to anyone). The game sends "<name>: <text>".
    internal static bool TryHandleChatCommand(string message)
    {
        AITeammates.NoteHostActivity(Time.realtimeSinceStartup);
        string text = message.Trim();
        if (!IsAiCommand(text))
        {
            int idx = message.IndexOf(": ", StringComparison.Ordinal);
            string hostSpeaker = idx >= 0 ? message.Substring(0, idx).Trim() : AIBody.HostName();
            string chatBody = idx >= 0 ? message.Substring(idx + 2).Trim() : text;
            if (!IsAiCommand(chatBody))
            {
                try { TryHandleMention(chatBody, hostSpeaker); } catch (Exception e) { LogError("mention handling failed", e); }
                try { if (InHostedGame(out World chatServer) && !WarboundAddonApi.TryInterceptHostChat(chatServer, chatBody, hostSpeaker)) AIBanter.OnHostChat(chatServer, chatBody, hostSpeaker); } catch { }
                return false;
            }
            text = chatBody;
        }
        if (!InHostedGame(out World server))
        {
            return false; // not our world (joined someone else's): leave the message alone
        }
        string[] parts = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        // Intercept raw /ai teach | unteach | teachlist | teachclear BEFORE whitespace splitting
        if (AIBanter.TryHandleTeachCommand(text)) return true;
        HostCommandSeq++;   // 제작쪽 검수 2 N1: one number per host /ai command (the instructions it gives every member share it)
        Log($"chat command from host: '{text}'");
        if (WorldId == null)
        {
            Reply("AI: Still loading world info. Please try again shortly.");
            return true;
        }
        // Which character: "/ai <member> <cmd ...>" (claude | gpt | gemini | grok, names too) or "/ai all <cmd>";
        // also "/ai on|off <member>". Without a member: the default character (Claude when it is in the world, else
        // the first character in the world); "/ai off" without a member turns every character off; "/ai" alone
        // shows every member.
        var targets = new List<AIAgent>();
        bool all = false;
        if (parts.Length > 1)
        {
            if (IsAll(parts[1])) { all = true; parts = Without(parts, 1); }
            else { var a = AIAgent.Find(parts[1]); if (a != null) { targets.Add(a); parts = Without(parts, 1); } }
        }
        string arg = parts.Length > 1 ? parts[1].ToLowerInvariant() : "status";
        bool onOff = arg == "on" || arg == "켜기" || arg == "off" || arg == "끄기";
        if (targets.Count == 0 && !all && onOff && parts.Length > 2)
        {
            if (IsAll(parts[2])) all = true;
            else { var a = AIAgent.Find(parts[2]); if (a != null) targets.Add(a); }
        }
        if (all) { targets.Clear(); targets.AddRange(AIAgent.All); }
        if (targets.Count == 0)
        {
            if (arg == "status") { Reply(StatusAll()); return true; }
            // stop and "goal 없음" without a member stop every member too (검수 F3, HEAD decision): members go on with
            // goals of their own (합의 3d), so stopping only the default one left the others running
            bool stopAll = arg == "stop" || arg == "멈춤" || ((arg == "goal" || arg == "목표") && parts.Length > 2 && AIGoals.IsNoGoalWord(parts[2]));
            if (arg == "off" || arg == "끄기" || stopAll) { foreach (var a in AIAgent.All) if (arg == "off" || arg == "끄기" || IsJoined(a)) targets.Add(a); }
            else targets.Add(DefaultAgent());
        }
        if (all && (arg == "stack" || arg == "quickstack"))
        {
            Reply(AISmartQuickStack.QuickStackAll(server));
            return true;
        }
        if (all && (arg == "perk" || arg == "perks"))
        {
            string pWord = parts.Length > 2 ? parts[2].ToLowerInvariant() : "auto";
            if (pWord == "reset")
            {
                int count = 0;
                for (int i = 0; i < AIAgent.All.Length; i++)
                {
                    var ag = AIAgent.All[i];
                    if (!IsJoined(ag)) continue;
                    Entity comp = ServerPlayerOf(ag);
                    if (comp != Entity.Null && AISkillTalentHelper.TryResetAllSkills(server, comp, ag, out _)) count++;
                }
                Reply($"Reset perks for {count} online companion(s) (free).");
            }
            else
            {
                Reply(AISkillTalentHelper.AutoAllocateParty(server, out _));
            }
            return true;
        }
        int order = 0;
        foreach (var a in targets)
        {
            // with "all", commands other than on/off/steward go only to characters that are in the world
            if (all && !onOff && arg != "steward" && !IsJoined(a)) continue;
            using (AIAgent.Enter(a))
            {
                try { Dispatch(server, arg, parts, order++); }
                catch (Exception e) { LogError($"chat command for {a.Name} failed", e); }
            }
        }
        return true;
    }
    internal static void InvalidateMentionNames() => _mentionNames = null;
    internal static List<MentionName> MentionNames
    {
        get
        {
            if (_mentionNames != null) return _mentionNames;
            var pairs = new List<(string id, string name)>(AIAgent.All.Length * 2);
            foreach (var a in AIAgent.All)
            {
                pairs.Add((a.Id, a.Name));
                string disp = a.DisplayName;
                if (!string.IsNullOrEmpty(disp) && !string.Equals(disp, a.Name, StringComparison.OrdinalIgnoreCase))
                    pairs.Add((a.Id, disp));
            }
            return _mentionNames = AIMention.Members(pairs.ToArray());
        }
    }

    // A host chat line with @mentions (자연어 명령 합의 1): kept in the world talk (AIPlanner.Chat) and given to each named
    // member in the world as host_said. @모두: every member in the world. A named member not in the world is told once.
    private static void TryHandleMention(string text, string speaker = null)
    {
        var ids = AIMention.Parse(text, MentionNames, out bool all);
        // review-C 확인10 (HEAD): a line naming no member answers the base's open move question too (nothing else of it is read)
        if (ids.Count == 0) { try { AIBasePlan.HostLine(text); } catch (Exception e) { LogError("baseplan: host line failed", e); } }
        if (ids.Count == 0) { NoteHostLine(text, speaker); return; }   // M2 (나): a host line without an @mention goes to the world chat file only (X5 AI Chatter handled in TryHandleChatCommand)
        if (!InHostedGame(out World server) || WorldId == null) return;
        var targets = new List<AIAgent>();
        foreach (var id in ids) { var a = AIAgent.ById(id); if (a != null && (!all || IsJoined(a))) targets.Add(a); }
        Log($"MENTION from host to [{string.Join(",", targets.ConvertAll(a => a.Id))}]{(all ? " (모두)" : "")}: '{text}'");
        // the host by their character name (호스트-기억): the AIs call them by it and "나" in their words is that name
        if (!string.IsNullOrEmpty(speaker)) AIBody.NoteHostSpeaker(speaker);
        string host = !string.IsNullOrEmpty(speaker) ? speaker : AIBody.HostName();
        var hostLine = AIPlanner.Chat.Add(Time.realtimeSinceStartup, "host", host != "" ? host : "Host", targets.ConvertAll(a => a.Id), all, text, AIExperience.ChatExtra(text, AIExperience.HostTile(server)), unix: DateTimeOffset.UtcNow.ToUnixTimeSeconds(), timelineSeq: AITimelineSeq.Next());
        if (targets.Count == 0) { Reply("AI: No companions are currently in the world. (/ai <member> on)"); return; }
        foreach (var a in targets)
        {
            using (AIAgent.Enter(a))
            {
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) { Reply($"{a.Name} is not in the world yet. ({StageText()})"); continue; }
                AIExperience.ChatHeard(host, text, targets.ConvertAll(t => t.Name), all);   // kept in this character's memory
                // 제작쪽 검수 2 N1: the host's line (its Chat seq) goes with it, the same for every member
                // 기지범위LLM S4 C6 (설계 9.3): an answer / ask-back to this member's open base area question — the text itself otherwise
                // (the switch off, no question of this member, any other line: byte for byte as before); null: the mod handled it
                string said = text;
                try { said = AIBaseArea.HostSaid(server, _serverPlayer, a, text, all); } catch (Exception e) { LogError($"basearea: host line for {a.Name} failed", e); }
                // 기지 설계 ②단계 N7 (3.3): an answer to the base's open move question (review-C 확인10: whichever member it names), or
                // '(물건) 옮겨도 돼' — the text itself otherwise
                if (said != null) try { said = AIBasePlan.HostSaid(server, _serverPlayer, a, said, all); } catch (Exception e) { LogError($"baseplan: host line for {a.Name} failed", e); }
                if (said == null) continue;
                try { AIPlanner.OnHostSaid(server, _serverPlayer, said, hostLine.Seq, AIMention.Spans(text, MentionNames).Exists(s => s.Name.Id == a.Id)); } catch (Exception e) { LogError($"host_said for {a.Name} failed", e); }
            }
        }
    }

    private static bool IsAll(string t) { t = t.ToLowerInvariant(); return t == "all" || t == "모두" || t == "다"; }

    private static string[] Without(string[] a, int i)
    {
        var l = new List<string>(a); l.RemoveAt(i); return l.ToArray();
    }

    // The character a command without a member goes to: Claude when it is in the world, else the first one in the
    // world, else Claude.
    internal static AIAgent DefaultAgent()
    {
        if (IsJoined(AIAgent.All[0])) return AIAgent.All[0];
        foreach (var a in AIAgent.All) if (IsJoined(a)) return a;
        return AIAgent.All[0];
    }

    // One command for the character in scope (AIAgent.Cur).
    private static void Dispatch(World server, string arg, string[] parts, int order)
    {
        // 상자분류정리 K7 (design 5-2, review-k12 B6): /ai <member> sort now|plan|off is a host command while chestsort is active — not behind
        // testcmds.on; off, and every other word after sort (facts): the test command below as before
        if (arg == "sort" && AIShare.SortHostWord(parts))
        {
            if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})");
            else AIShare.SortCommand(server, _serverPlayer, parts);
            return;
        }
        // a held member can always be released (hold off), also after the switch file is gone (검수 F2)
        // Host assistant commands (mine/forage/food/fish/fishing/hud/recall/steward) are never test-only, with or without testcmds.on
        bool hostAssistCmd = arg == "mine" || arg == "forage" || arg == "food" || arg == "fish" || arg == "fishing" || arg == "hud" || arg == "chat" || arg == "banter" || arg == "devlog" || arg == "ration" || arg == "recall" || arg == "stack" || arg == "quickstack" || arg == "perk" || arg == "perks" || arg == "steward" || WarboundAddonApi.HasChatCommand(arg);
        if (!hostAssistCmd && AIBody.IsTestCommand(arg) && !AIBody.TestCommandsOn && !(arg == "hold" && AIAgent.Cur.Hold))
        {
            Log($"chat command '/ai {arg}' refused: test-only commands are off (switch file {AIBody.TestSwitchPath} not present)");
            Reply($"'/ai {arg}' is a test-only command and is disabled. Commands: /ai on|off|fight|stop|steward|recall|status");
            return;
        }
        if (WarboundAddonApi.TryHandleChatCommand(arg, server, AIAgent.Cur.Index, parts))
            return;
        switch (arg)
        {
            case "on":
            case "켜기":
                TurnOn(order);
                break;
            case "off":
            case "끄기":
                TurnOff(server);
                break;
            case "status":
            case "상태":
                Reply($"{StatusText()} | Mode: {AICombatCommander.ModeText()}");
                break;
            case "recall":
            case "tp":
                if (order > 0) break;
                int recalled = AICombatCommander.RecallAll(server);
                Reply(recalled > 0 ? $"Recalling {recalled} companion(s) to your position." : "No online party companions to recall.");
                break;
            case "steward":
            {
                string sArg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                if (sArg == "pin" || sArg == "here")
                {
                    if (order > 0) break;
                    if (AIBody.TryHostPosition(server, out float3 hp))
                    {
                        int2 ht = AIBody.TileOf(hp);
                        AIBaseSteward.SetBasePin(server, ht.x, ht.y);
                        Reply($"Base Steward anchor pinned at ({ht.x}, {ht.y}).");
                    }
                    break;
                }
                if (sArg == "core" || sArg == "reset")
                {
                    if (order > 0) break;
                    AIBaseSteward.ResetBasePinToCore(server);
                    Reply("Base Steward anchor reset to Core (0, 0).");
                    break;
                }
                if (sArg == "16" || sArg == "24" || sArg == "32")
                {
                    if (order > 0) break;
                    int nr = int.Parse(sArg);
                    AIBaseSteward.SetBaseRadius(nr);
                    Reply($"Base Steward radius set to {nr} tiles.");
                    break;
                }
                bool nextSteward = sArg == "on" ? true : sArg == "off" ? false : !AICombatCommander.IsBaseSteward(AIAgent.Cur);
                SetStewardFromUi(server, AIAgent.Cur, nextSteward);
                Reply(nextSteward
                    ? $"{AIAgent.Cur.DisplayName}: Base Steward ON (staying at base, tending crops/furnaces/chests)."
                    : $"{AIAgent.Cur.DisplayName}: Returned to party (CombatAssist).");
                break;
            }
            case "fight":
            case "follow":
            case "combat":
            case "assist":
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"{AiName} is not in the world yet ({StageText()}).");
                else
                {
                    if (AICombatCommander.IsBaseSteward(AIAgent.Cur))
                        AICombatCommander.ReturnStewardToParty(server, AIAgent.Cur);
                    else
                        AICombatCommander.SetCombatAssist(server, _serverPlayer);
                    Reply($"{AiName}: CombatAssist mode ON (following you & fighting enemies).");
                }
                break;
            case "hud":
            {
                if (order > 0) break;
                string hudArg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                bool nextHud = hudArg == "on" ? true : hudArg == "off" ? false : !AIInfoPanel.HudEnabled;
                AIInfoPanel.SetHudEnabled(nextHud);
                Reply($"HUD bar: {(nextHud ? "ON" : "OFF")} (TAB always shows it).");
                break;
            }
            case "chat":
            case "banter":
            {
                if (order > 0) break;
                string cArg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                bool nextChat = cArg == "on" ? true : cArg == "off" ? false : !AIBanter.IsEnabled;
                AIBanter.SetEnabled(nextChat);
                Reply(nextChat ? AILoc.T("notice.chat_on") : AILoc.T("notice.chat_off"));
                break;
            }
            case "devlog":
            {
                if (order > 0) break;
                string dArg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                bool nextDevLog = dArg == "on" ? true : dArg == "off" ? false : !DevLogEnabled;
                SetDevLog(nextDevLog);
                Reply($"Developer verbose log: {(nextDevLog ? "ON" : "OFF")}.");
                break;
            }
            case "ration":
            {
                if (order > 0) break;
                string rArg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                bool nextRation = rArg == "on" ? true : rArg == "off" ? false : !AISmartQuickStack.AutoRationEnabled;
                AISmartQuickStack.SetAutoRationEnabled(nextRation);
                Reply(AILoc.T(nextRation ? "notice.ration_on" : "notice.ration_off"));
                break;
            }
            case "forage":
            case "food":
            {
                string fArg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                bool nextForage = fArg == "on" ? true : fArg == "off" ? false : !AICombatCommander.IsForageAssist();
                AICombatCommander.SetForageAssist(nextForage);
                Reply($"{AiName}: Forage Assist {(nextForage ? "ON" : "OFF")}.");
                break;
            }
            case "perk":
            case "perks":
            {
                // /ai [tank|fighter|mage|ranger|all] perk [auto|reset]
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) { Reply($"{AiName} is not in the world yet ({StageText()})."); break; }
                string pWord = parts.Length > 2 ? parts[2].ToLowerInvariant() : "auto";
                if (pWord == "reset")
                {
                    AISkillTalentHelper.TryResetAllSkills(server, _serverPlayer, AIAgent.Cur, out string rMsg);
                    Reply(rMsg);
                }
                else
                {
                    int n = AISkillTalentHelper.AutoAllocateForAgent(server, _serverPlayer, AIAgent.Cur, out _);
                    Reply(n > 0 ? $"{AiName}: auto-perked {n} pt(s)." : $"{AiName}: no unspent perk points.");
                }
                break;
            }
            case "stack":
            case "quickstack":
            {
                // /ai [tank|fighter|mage|ranger|all] stack (one-way filtered deposit into nearby chests)
                Reply(AISmartQuickStack.QuickStackOne(server, AIAgent.Cur));
                break;
            }
            case "fish":
            case "fishing":
            {
                // /ai [tank|fighter|mage|ranger|all] fish [on|off]
                string fishArg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                bool nextFish = fishArg == "on" ? true : fishArg == "off" ? false : !AICombatCommander.IsFishingAssist();
                AICombatCommander.SetFishingAssist(nextFish);
                Reply($"{AiName}: Fish Assist {(nextFish ? "ON" : "OFF")}.");
                break;
            }
            case "mine":
            {
                // parts[0] = "/ai", parts[1] = "mine" (member/all already stripped), parts[2] = "on"|"off"
                string mineArg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                bool nextMine = mineArg == "on" ? true : mineArg == "off" ? false : !AICombatCommander.IsMiningAssist();
                AICombatCommander.SetMiningAssist(nextMine);
                Reply($"{AiName}: Mining Assist {(nextMine ? "ON" : "OFF")}.");
                break;
            }
            case "idle":
            case "holdpos":
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"{AiName} is not in the world yet ({StageText()}).");
                else
                {
                    AICombatCommander.SetIdle();
                    Reply($"{AiName}: Idle (auto-follow paused). Use /ai fight to resume.");
                }
                break;
            case "stop":
            case "멈춤":
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"{AiName} is not in the world yet ({StageText()}).");
                else
                {
                    // Keep Base Stewards working at base unless explicitly addressed or turned off via /ai steward off
                    if (parts.Length == 2 && AICombatCommander.IsBaseSteward(AIAgent.Cur)) break;
                    AICombatCommander.SetIdle();
                    Reply($"{AiName}: Stopped (Idle). Use /ai fight to resume.");
                }
                break;
            case "verbose":
            case "자세히":
                // the program's own status lines in the chat too (합의 4; same switch as /ai goal 자세히)
                if (order > 0) break;   // one switch for everyone: "/ai all verbose" toggles once
                AIBrain.Verbose = !AIBrain.Verbose;
                Reply($"AI progress notices in chat: {(AIBrain.Verbose ? "ON" : "OFF")}");
                break;
            case "upper":
                // TEST ONLY (치트모드-전투보완 4): the upper LLM off / on for every member
                if (order > 0) break;
                AITestControl.UpperCommand(parts);
                break;
            case "run":
                // TEST ONLY (치트모드-전투보완 6): a command script (not a member's command)
                if (order > 0) break;
                AITestScript.Command(server, parts);
                break;
            case "mark":
                // TEST ONLY (치트모드-전투보완 7): a scene mark in the log (not a member's command)
                if (order > 0) break;
                AITestControl.MarkCommand(server, parts);
                break;
            case "hostsafe":
                // TEST ONLY (치트모드-전투보완 1): the host takes no damage (not a member's command)
                if (order > 0) break;
                AITestControl.HostSafeCommand(server, parts);
                break;
            case "base":
            case "기지":
                // the world's bases (제작쪽 실기결함 2, AIBase.Command): one set per world whichever member is named, so a
                // command to several members (/ai all base …) runs once
                if (order > 0) break;
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})");
                else AIBase.Command(server, _serverPlayer, parts);
                break;
            case "kgdump":
                if (order > 0) break;
                AIKnowledge.Dump(server);
                break;
            case "farm":
            case "밭":
                // the AI's own field (먹거리 자급 2, AIFarm): /ai farm (state: plots, crops, stage times, seeds, tools, water)
                // · /ai farm 잊기 (forget the plots, test)
                // · TEST ONLY /ai farm size <k> [nohold|press] (farmflow C3): turn the farm tool's size by rotate presses
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})");
                else if (parts.Length >= 3 && (parts[2].Equals("size", StringComparison.OrdinalIgnoreCase) || parts[2] == "크기")) AIBody.ToolSizeCommand(server, _serverPlayer, parts);
                else AIFarm.Command(server, _serverPlayer, parts);
                break;
            case "share":
                // TEST ONLY 공용생활 (AIShare): /ai share [item] — this member's claims, owed, backed shares, the others' claims, the board; with an item its counts
                // · /ai share owe <item> <n> <owner> | owe clear — mark / drop a test owed entry (AIShare.OweCommand)
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})");
                else AIShare.Command(server, _serverPlayer, parts);
                break;
            case "basestock":
                // TEST ONLY 기지 자원 동기화 (AIBaseStockReader): /ai basestock [read] — the base stock table; read: every base read now.
                // One table per world whichever member is named (run once)
                if (order > 0) break;
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})");
                else AIBaseStockReader.Command(server, _serverPlayer, parts);
                break;
            case "sort":
                // TEST ONLY 상자분류정리 K2 (AIChestSortFacts): /ai sort facts [item] — the game facts of the six chest groups
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})");
                else AIChestSortFacts.Command(server, _serverPlayer, parts);
                break;
            case "unused":   // 안 쓰는 물건 정리 X5 (design 6장): /ai <member> unused facts [kind] — the gear facts read now (TEST: 실기 전 대조). Off (unused not active): the default branch as before
                if (!AITestSwitches.ChestSortActive) goto default; if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})"); else AIUnusedGearFacts.Command(server, _serverPlayer, parts); break;
            case "상자":
                // 상자분류정리 K3 (3-2 · 12장): /ai 상자 놓기 — whether one more chest may be placed at this base now (a host command, not a test
                // one; a K7 'sort' never collides with it). Off (chestsort not active): the default branch as before
                if (!AITestSwitches.ChestSortActive) goto default;
                if (order > 0 && parts.Length > 3 && parts[2] == "용도") break;   // K4: one roles change per world whichever members are named (/ai all 상자 용도 뺌 …)
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})");
                else AIShare.ChestCommand(server, _serverPlayer, parts);
                break;
            case "smelt":
            case "제련":
                // 2026-11-08 자동 가공 (AISmelt): /ai smelt — known ProcessResources stations, their state, this character's shares, recipes
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})");
                else AISmelt.Command(server, _serverPlayer, parts);
                break;
            case "cook":
            case "요리":
                // the base's cooking pots (먹거리 자급 3, AICook): /ai cook (pots, ingredients, every pair's prediction,
                // cooked food in the bag) · /ai cook 잊기 (forget the pots, test)
                if (_stage != Stage.Walking || _serverPlayer == Entity.Null) Reply($"AI {AiName} is not in the world yet. ({StageText()})");
                else AICook.Command(server, _serverPlayer, parts);
                break;
            case "route":
                // Diagnostic only: send the AI's input via route A (thin-client commands, normal) or B (write the
                // server's input buffer directly).
                SetRoute(parts.Length > 2 && parts[2].Equals("b", StringComparison.OrdinalIgnoreCase));
                break;
            default:
                if (AIBody.IsSkillCommand(arg))
                {
                    if (_stage != Stage.Walking || _serverPlayer == Entity.Null)
                    {
                        Reply($"AI {AiName} is not in the world yet. ({StageText()})");
                    }
                    else
                    {
                        AIBody.HandleCommand(server, _serverPlayer, arg, parts);
                    }
                    break;
                }
                Reply("Combat Companions: /ai [tank|fighter|mage|ranger|all] on|off|fight|stop|steward|recall|status");
                break;
        }
    }

    private static bool IsAiCommand(string text)
    {
        return text.Equals("/ai", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("/ai ", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("/ai\t", StringComparison.OrdinalIgnoreCase);
    }

    private static string StageText()
    {
        switch (_stage)
        {
            case Stage.Disabled: return "Offline";
            case Stage.CountingDown: return "Joining soon";
            case Stage.ThinWorldCreated:
            case Stage.Connected:
            case Stage.Accepted:
            case Stage.StartGameSent: return "Joining";
            case Stage.PlayerSpawned:
            case Stage.Walking: return "Online";
            case Stage.Stopped: return "Stopped (error, check log)";
            default: return _stage.ToString();
        }
    }

    private static string StatusText()
    {
        bool on = AIWorldSettings.Members(WorldId).Contains(AIAgent.Cur.Id);
        return $"AI {AiName}({AIAgent.Cur.Id}): {(on ? "ON" : "OFF")} · {StageText()}{(_stage == Stage.Walking ? " · Goal: " + AIBrain.Goal.Text : "")}{(AIAgent.Cur.Hold ? " · Hold ON: /ai " + AIAgent.Cur.Id + " hold off" : "")}{(AITestControl.UpperOff ? " · Upper LLM OFF (test): /ai upper on" : "")} · Cmd: /ai {AIAgent.Cur.Id} on|off|fight|stop|steward|status";
    }

    private static string StatusAll()
    {
        var l = new List<string>();
        foreach (var a in AIAgent.All)
            using (AIAgent.Enter(a))
            {
                bool on = AIWorldSettings.Members(WorldId).Contains(a.Id);
                l.Add($"{a.Name} {(on ? "ON" : "OFF")}/{StageText()}{(_stage == Stage.Walking ? "/" + AIBrain.Goal.Text : "")}{(a.Hold ? "/HOLD" : "")}");
            }
        return "AI: " + string.Join(" · ", l) + (AITestControl.UpperOff ? " · Upper LLM OFF (test)" : "") + " · Cmd: /ai <member|all> on|off|fight|stop|steward|status";
    }
    // Dedicated banter chat line (always shows [speaker.DisplayName] + records overhead speech bubble).
    internal static void SendBanterLine(AIAgent speaker, string text)
    {
        if (speaker == null || string.IsNullOrEmpty(text)) return;
        AIBanter.RecordBubble(speaker, text);
        string msg = ChatPolicy.FontSafe($"[{speaker.DisplayName}] {text}");
        Log("banter: " + msg);
        _pendingReplies.Enqueue(msg);
    }

    // file / line (M2 (나)): where the line was said, for the world chat file's notice source (filled by the compiler)
    internal static void Reply(string msg, ChatKind kind = ChatKind.Command, string repeatKey = null,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "", [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        var who = AIAgent.InScope;
        if (who != null && !msg.StartsWith("[") && (who.Index != 0 || Joined().Count > 1)) msg = $"[{who.DisplayName}] " + msg;
        msg = ChatPolicy.FontSafe(msg);   // the game font has no arrows (실게임2 N5)
        if (!ChatPolicy.Show(kind, AIBrain.Verbose)) { Log("chat hidden (status): " + msg); return; }
        if (repeatKey != null && !_repeatGate.Allow((who?.Id ?? "-") + "|" + repeatKey, Time.realtimeSinceStartup)) { Log("chat hidden (same notice within 5 min): " + msg); return; }
        Log("chat reply: " + msg);
        _pendingReplies.Enqueue(msg);
        NoteShown(who, msg, kind, file, line);   // M2 (나): the shown line also goes to the world chat file (never throws)
    }

    // ---- 기록 쪽 엮기 M2 (나) (2026-11-15): the world chat file (Core/AIChatLog AIChatFile) beyond the talk. Each never throws.
    private static AIChatFile ChatFile => AIPlanner.Chat.File;

    // A host line without an @mention: the file only (not the talk, so the reports stay as they were).
    private static void NoteHostLine(string text, string speaker)
    {
        try
        {
            var f = ChatFile; if (f == null) return;
            string host = !string.IsNullOrEmpty(speaker) ? speaker : AIBody.HostName();
            InHostedGame(out World server);
            f.WriteHostLine(host, text, AIExperience.ChatExtra(text, AIExperience.HostTile(server)));
        }
        catch (Exception e) { NoteFail("host line", e); }
    }

    // A line Reply showed: a notice (the member's say AIPlanner.Say just put into the talk is skipped inside Shown).
    private static void NoteShown(AIAgent who, string msg, ChatKind kind, string file, int line)
    {
        try
        {
            var f = ChatFile; if (f == null) return;
            string source = (string.IsNullOrEmpty(file) ? "?" : Path.GetFileName(file)) + ":" + line;
            f.Shown(who?.Id ?? "mod", who?.Name ?? "AI", msg, kind.ToString().ToLowerInvariant(), source,
                () => AIExperience.ChatExtra(null, who != null ? AIExperience.TileNow() : null));
        }
        catch (Exception e) { NoteFail("notice", e); }
    }

    // The game's own chat window notice (Harmony postfix on ChatWindow.AddInfoText, AIPlayerSpikePatches.InfoTextPostfix).
    internal static void NoteGameNotice(string type, string[] fields, string rarity)
    {
        try
        {
            var f = ChatFile; if (f == null) return;
            if (!InHostedGame(out _)) return;
            f.GameNotice(type, fields, rarity, AIExperience.ChatExtra(null, null));
        }
        catch (Exception e) { NoteFail("game notice", e); }
    }

    private static bool _chatNoteFailSaid;
    private static void NoteFail(string what, Exception e)
    {
        if (_chatNoteFailSaid) return;
        _chatNoteFailSaid = true;
        LogError($"chat file: {what} not written (logged once; the chat window and the other records go on)", e);
    }

    private static void FlushReplies()
    {
        var cw = Manager.ui != null ? Manager.ui.chatWindow : null;
        if (cw == null) return;
        while (_pendingReplies.Count > 0)
        {
            string msg = _pendingReplies.Dequeue();
            if (string.IsNullOrEmpty(msg)) continue;
            try
            {
                // Render as a visible white chat line via ChatWindow.MessageTextType.Sent (single formatField, wakes ChatWindow fade).
                try
                {
                    cw.AddInfoText(new[] { msg }, Rarity.Common, ChatWindow.MessageTextType.Sent, false);
                }
                catch (KeyNotFoundException)
                {
                    try { cw.AddInfoText(new[] { msg }, ChatWindow.MessageTextType.Received); }
                    catch { Log("[chat fallback] " + msg); }
                }
            }
            catch (Exception e)
            {
                LogError("chat reply failed: " + msg, e);
            }
        }
    }
}
