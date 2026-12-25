# Persistent Universe geography

**Baseline:** Star Citizen Alpha 5.0.0 LIVE, researched 2026-12-23 (client hotfix 13486822; server builds may differ). This is a curated location catalog, not a live Starmap API or an exhaustive game-file export.

`locations.json` is versioned with the repository. It has a schema version, game patch, research date, source URLs, playable jump connections, and a separate hierarchical catalog for each implemented system. Location IDs are stable, system-scoped identifiers; parents are names unique within the relevant system. Aliases assist retrieval. Each location lists source IDs. The primary official evidence is RSI's locations guide, 5.0 release announcement and 5.0 developer Q&A. The named inventory is supplemented by community wiki and community maps/trade data; some predate 5.0. No independent in-game flight verification was performed.

## Statuses

- `documented`: a source-backed place or body; not a guarantee of current access, services, markers, faction ownership, contracts, or NPC presence. Gas giants are not landable surfaces.
- `conditional`: an abandoned, restricted, mission-driven or unmarked location; require a current contract or player-confirmed access.
- `unverified`: not suitable as a mandatory named destination. Verify first.
- `retired`: historical, not a current destination.
- `not-playable`: lore or future content, not a current playable destination.

## Known gaps and conflicts

- Nyx I has numerous Starchitect-generated sites. Only five named settlements from Citadel's community map were captured, and all are **unverified** pending an independent LIVE check. Use routable Guild Hall hubs or real contract markers selected in-game. The official 5.0 Q&A confirms the hub mechanism, not those five names. Nyx II and III are excluded as active surfaces.
- Paradise Cove has conflicting Lyria/Wala placement in wiki listings; it is scoped to ArcCorp only and marked unverified. Port Olisar is retired; use Seraphim Station instead.
- Abandoned stations and restricted facilities are conditional. The community sources disagree on some Pyro abandoned-station placements; entries use the Pyro system wiki's placement, not a promise of access. Other abandoned stations, procedural locations, caves, race tracks, comm arrays, interiors, event-only or unmarked locations, and many bunkers are intentionally omitted. Do not assume omission means nonexistent.
- No independently checked LIVE faction-control snapshot, exact coordinates, shop inventory, economy, mission names, or landing service guarantees. Existing campaign history is intentionally independent of patch geography.

## Prompt integration

The catalog ships with the application (including Docker publish); it is read-only from the bot's perspective. A compact system/parent/type/status index is always present so the GM can choose a real destination even without location mentions. Additional details are selected by exact normalized name/alias, current player input first, then recent public dialogue, public state and canon, plus related bodies. A maximum of 24 detailed entries is injected. Private GM state/events are not used as retrieval input. Missing/invalid catalog produces a conservative prompt instead of silently allowing invented locations. Inspect `[RP UNIVERSE]` logs for patch, count and prompt length.

## Updating for a new patch

Review official LIVE release/Q&A and check new/changed locations against in-game Starmap or reliable player-facing sources. Update patch/date, source URLs and statuses, preserving IDs where possible; keep retired records for continuity. Rebuild the bot image. Do **not** reset campaign data or rerun initialization as part of a geography update.

Smoke tests (no API token, database or Discord connection required):
```sh
dotnet run --project tests/UniverseKnowledge.SmokeTests -- multicorp-bot
```
From the repository root, run the existing bot build separately:
```sh
dotnet build multicorp-bot/multicorp-bot.csproj
```

## Faction and political context

`factions.json` uses the same 5.0.0-LIVE baseline, with source-backed records for corporations, security forces, governments, outlaw groups and guilds. Each location includes `factionAffiliations` (empty means site-level unknown). Its source IDs resolve against the faction catalog, separately from the geography source dictionary. System-level context and parent-body jurisdiction are not inherited as ownership or local control. Relationships distinguish documented lore, historical events and unverified claims; none guarantees LIVE faction reputation, access or hostility. Pyro ownership is based on community wiki listings, not independent 5.0 shard observation; Ruin Station's historic controllers are explicitly historical. Some older settlement affiliations are historical or unverified; Nyx I site names remain unverified. Dead Saints and other interstellar haulers are documented from the 4.4 mission introduction, not verified current offers. The official 5.0 Q&A documents Nyx I guild and faction reputation separately. Faction profiles include source references, gameplay caveats and sourced political relationships where known.

Retrieval uses current input, six recent public messages, public state and canon; direct faction mentions also boost their documented sites, and relevant locations boost faction details. All documented links are available in a compact index; up to twelve detailed faction profiles are added. Missing, malformed, incompatible or reference-invalid faction data falls back to geography-only with explicit faction guardrails. No campaign state or database migrations are needed. Keep both catalog patch values in sync when updating.
