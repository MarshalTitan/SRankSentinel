# BossMod-only Full Combat Assist feasibility

Reviewed the original Boss Mod v7.5.8.5 (`BossMod`) against the published SRankSentinel 0.7.81.0. BossMod provides Warrior rotation and mechanic movement. Its public IPC leaves three handoff requirements unverified: executing job rotation, the live actor supplying encounter-specific hints, and ownership that can be released on reset. The BossMod-only replacement is blocked at the validation step.

## Public capabilities

All names below use the original `BossMod.` prefix.

| IPC | Signature | What Sentinel can establish |
| --- | --- | --- |
| `AI.IsEnabled` | `() → bool` | User enabled the AI configuration. |
| `Configuration` | `(IReadOnlyList<string>, bool) → List<string>` | Querying `AIConfig ForbidMovement` reads movement permission. The second argument is deprecated. A permission read does not identify the encounter driving avoidance. |
| `HasModuleByDataId` | `(uint) → bool` | Registry entry for the boss type, using the actor's base ID. BossMod separately chooses a drawn encounter, checks its active phase, and generates hints. The original IPC has no getter for that encounter's actor instance ID. |
| `Rotation.IsAutorotationActive` | `() → bool` | At least one module declared in a selected preset has a namespace outside MiscAI. |
| `Rotation.GetActiveModules` | `() → List<string>` | Module types declared in selected presets. The execution path separately filters by class, level, transformation and PvP compatibility. |
| `Rotation.ActionQueue.HasEntries` | `() → bool` | Presence of a non-manual queued entry. It does not identify an action's source module, target actor or owner. |
| `Presets.GetActiveList` | `() → List<string>` | Global active preset names. |
| `Presets.Activate`, `Presets.Deactivate` | `(string) → bool` | Modify a named preset's membership in that global list. |
| `Presets.SetActiveList` | `(List<string>) → bool` | Replaces the active list after resolving the names. Restoring an earlier snapshot can undo intervening user edits. |

[Public IPC](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod/Services/IpcService.cs) · [Rotation execution](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod/Autorotation/RotationModuleManager.cs) · [Encounter selection](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod/BossModule/BossModuleManager.cs) · [Avoidance hint generation](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod/BossModule/AIHintsBuilder.cs)

## Warrior and preset ownership

The shipped `VBM Default` preset includes `BossMod.Autorotation.VeynWAR`. The shipped `VBM AI` preset satisfies the public autorotation-active predicate through other module types, even though it contains no Veyn WAR rotation. Checking a known Warrior module name removes that particular false positive. It still reads preset configuration. [Shipped presets](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod/DefaultRotationPresets.json) · [Warrior rotation](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod.Autorotation/Standard/veyn/VeynWAR.cs)

A temporary activation has an ambiguous cleanup case. Sentinel adds a preset, then the player deactivates and reactivates it. Public readback shows the same active names. Calling `Deactivate` removes the player's new activation. Transient strategy setters also address a shared preset, module and track. Their enemy-OID option refers to a type shared by actors and supplies no per-action actor-instance guard. Creating a dedicated preset writes to BossMod's user preset database. None of those paths supplies a revocable grant scoped to this pull.

A player can enable their own rotation. It may then run before Sentinel confirms its initial tag, and it can remain active when a mark resets while an incidental enemy keeps the player in combat. Clearing Sentinel's target or observing a queued action cannot verify that BossMod stopped attacking and controlling movement. A preset configured to clear on player combat exit does not cover that reset. Manual setup alone therefore does not meet the requested fallback contract.

BossMod Reborn has the distinct internal name `BossModReborn`. It also registers calls under the `BossMod.` prefix and exposes additional encounter queries. Importing a fork-only query would give a misleading compatibility claim for the original plugin. [Reborn manifest](https://github.com/FFXIV-CombatReborn/BossmodReborn/blob/d73435e03e75e3d81432d3f9155d741b175af537/BossMod/BossModReborn.json) · [Reborn IPC](https://github.com/FFXIV-CombatReborn/BossmodReborn/blob/d73435e03e75e3d81432d3f9155d741b175af537/BossMod/Framework/IPCProvider.cs)

## Verification and release decision

Run `.github/scripts/Test-BossModAssistContract.ps1 -BossModRoot <checkout>` in PowerShell 7 with the original upstream commit `02a16b4425ceed2b63994468da406adddefcd57b`. Four checks execute the original preset callbacks against the shipped preset definitions using an in-memory list. Four source checks trace job eligibility, encounter hints, movement permission and combat-exit cleanup. These checks characterize the public contract. They do not simulate a live Warrior, a Raise or a successful boss dodge.

The live plugin already gates assist after a confirmed initial tag and expects a combat grant it can release. Keep its current implementation and settings until a supported replacement can identify the executing job and encounter actor, bind actions to the current pull, and relinquish the handoff on reset, death or disable without overriding independent user state. [Current handoff](https://github.com/MarshalTitan/SRankSentinel/blob/759927871796813b1ed674017e65a99c60375a7a/Plugin.CombatAssist.cs)
