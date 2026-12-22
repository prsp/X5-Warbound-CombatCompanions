# X5 Party Banter & X5 AI Chatter

This guide documents the party conversation systems implemented in the current main source.

## Overview

X5 Warbound has two related but separate conversation features:

1. **Party Banter** — event-driven roleplay lines spoken by companions, with overhead speech bubbles and occasional companion-to-companion replies.
2. **X5 AI Chatter** — responses to normal Host chat, including built-in Q&A and player-taught trigger/reply rules.

Both systems are local and work without external AI services or API keys. They share the Banter ON/OFF setting.

## Party Banter

### Event coverage

The current source defines these event types:

| Event | Trigger / condition |
|---|---|
| Spawn greeting | A companion joins; greeting check begins after about 4 seconds, staggered by companion index |
| Idle / exploration | Companion has been joined for more than 20 seconds and no higher-priority condition returned |
| Hunger | Host hunger is at or below 25; line pool distinguishes whether food is available in the bag |
| Combat engage | One or two living enemies are detected within 11 tiles |
| Combat swarm | At least three living enemies are detected within 11 tiles |
| Boss engage | A living enemy with max HP at least 1,800 is detected within 18 tiles |
| Boss low HP | Detected boss HP falls below 25% |
| Near death | Host HP is at or below 28% of effective max HP, or a sampled HP drop reaches at least 22% of effective max HP |
| Revived | Explicit revive notification |
| Mining | Companion is running the Mine skill |
| Fishing | Companion is running the Fish skill |
| Foraging | Forage Assist is active and the companion is running a Break skill |
| Quick Stack | Quick Stack completes with at least one deposited item |
| Mount | Explicit mount notification |
| Hookshot | Explicit hookshot notification |

World-state scans are throttled to once per second per current agent state. Boss engagement and low-HP reactions are tracked by entity identity to avoid repeating those boss milestones for the same entity during that state.

### Role personalities and dialogue selection

Dialogue pools are selected by role index (Tank, Fighter, Mage, Ranger) and active localization language. Some events use shared pools; greeting, combat, boss, and casual reply pools include role-specific variants.

The source keeps a short in-memory repeat guard: the last four selected line indices per event and agent are remembered, with up to six random attempts to avoid an immediate repeat.

### Cooldowns, chance, and reply chains

Current source defaults:

| Control | Value |
|---|---:|
| Normal global speech cooldown | 15 seconds |
| Urgent global speech cooldown | 6 seconds |
| Recent line history | 4 indices per event / agent |
| World scan interval | 1 second per agent |
| Companion reply chance | 45% when that event allows a reply |
| Reply delay | Random 2.3–3.2 seconds |
| Pending party reply | One at a time |

Each event call also supplies its own chance and event cooldown. These vary by event; examples include spawn greeting (90% / 120s), idle (35% / 110s), normal combat (35% / 60s), swarm (45% / 50s), boss engage (95% / 30s), and near-death (65% / 35s). Urgent events use the shorter global cooldown.

The reply is selected from a casual role-specific pool, or a shared boss-reply pool for boss events. A reply is only sent if the selected companion is still joined when the delay expires.

### Speech bubbles and chat output

Banter lines are sent through the mod's chat-line path and also recorded for overhead speech bubbles. The bubble is held for about 3.8 seconds and fades during its final 0.5 seconds. The HUD draws role-colored bubbles and stacks them to reduce overlap.

### Enable / disable

- In the **Cfg** tab, use the **Chat: ON/OFF** control.
- Or use /ai chat on and /ai chat off.
- /ai chat toggles the current state.
- /ai banter [on|off] is an alias.

The preference is saved locally with Unity PlayerPrefs. Disabling chat also clears the pending party reply.

## X5 AI Chatter

X5 AI Chatter lets the Host speak in the normal in-game chat and receive a companion response.

### Teach panel

Open **Cfg → Teach** (localized in the UI). The panel supports:

- Scope selection: **All**, Tank, Fighter, Mage, or Ranger.
- A trigger/question field and a reply field.
- Multiple trigger synonyms separated by |.
- Multiple alternative replies separated by |; one response is selected at random.
- Variable insertion chips:
  - {host} — Host display name / speaker name from the chat line.
  - {me} — responding companion's current display name.
  - {hp} — responding companion's current HP / effective maximum HP when available.
  - {hunger} — responding companion's hunger value when available.
  - | — inserts a separator for another trigger or reply option, depending on the focused field.
- Save / Update, live **Test**, click a saved rule to edit it, and remove a rule with its **X** button.
- Copy / Paste to exchange a chatter pack through the clipboard.
- Four saved rules are shown per page.

### Rule matching

- Matching is case-insensitive.
- Trigger alternatives are split on |.
- Exact message matches outrank substring matches; among matches of the same kind, the longer trigger wins.
- A role-specific rule is preferred over an All rule when the match strength is otherwise equal.
- If the Host addresses a companion by its current display name, base name, or @role-id, that companion can be selected as the responder when the rule scope allows it.
- Without a taught-rule match, the system tries its built-in Q&A responses.

Taught replies are user-authored text. The system substitutes the supported variables; it does not automatically translate custom text into another language.

### Limits and persistence

- Maximum saved rules: **200**.
- Rules are saved locally in PlayerPrefs as JSON under CombatCompanions_X5Chatter_v1.
- A legacy CombatCompanions_SimSimi_v1 value is migrated when the new key is empty.
- Clipboard packs use the X5CHAT1: prefix followed by serialized rule data.
- Import adds new rules and skips duplicate scope/trigger pairs; it does not overwrite existing matching rules.

### Chatter timing

- Host-chat response cooldown: **2 seconds**.
- A response is queued with a randomized **0.65–1.15 second** delay.
- Only one pending X5 AI Chatter response is held at a time.
- The shared Chat ON/OFF setting disables Chatter as well as Party Banter.

## Chat commands

```text
/ai chat [on|off]
/ai teach [tank|fighter|mage|ranger|all] <question> = <reply1> | <reply2>
/ai unteach [tank|fighter|mage|ranger|all] <question>
/ai teachlist [tank|fighter|mage|ranger|all]
/ai teachclear
```

If no scope is supplied to /ai teach, the rule applies to all. The unteach command removes a matching trigger; an optional role scope limits the removal.

Examples:

```text
/ai teach all hello | hi = Hey, {host}! | Welcome back!
/ai teach tank help me = I'm on my way, {host}!
/ai teach ranger fishing = Save me a spot, {host}!
/ai teachlist
/ai teachlist tank
/ai unteach tank help me
/ai teachclear
```

All /ai commands are Host-only in a world hosted by the player. Normal chat messages are passed to the chatter matcher while the Host is in their hosted world.

## Current boundaries

- This is a deterministic/local rule-and-dialogue system, not a generative AI model or external chatbot.
- The source has short-lived in-memory banter state and a pending reply; it does not currently implement persistent relationship scores or long-term narrative memory.
- Chatter rules persist locally; Party Banter repeat history and current bubble/reply state are runtime state.
- Custom taught replies are not automatically localized.
