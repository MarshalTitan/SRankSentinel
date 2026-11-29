# BossMod-only Full Combat Assist feasibility

Original BossMod v7.5.8.5 can run a Warrior job rotation and generate generic movement hints for an overworld enemy without a dedicated encounter module. Sentinel should evaluate those two capabilities separately from encounter-specific mechanics. Its remaining release conditions concern the current job, the exact actor and pull receiving actions, and safe cleanup after handoff.

## Auto Hunt Train reference

Reviewed Auto Hunt Train v1.4.1.0 at `a6557a568a37`. GitHub identifies the public `nxships` repository as a fork of XeldarAlz's project. Its release manifest credits XeldarAlz. The Grindless feed could not be retrieved for a byte-for-byte comparison to its current distribution. XeldarAlz separately describes both BossMod editions running preset-driven combat in Auto FATE Grind. [Hunt Train release manifest](https://github.com/nxships/FFXIV-AutoHuntTrain/blob/a6557a568a37b1fc733317e72926f99b3343742c/repo.json) · [Auto FATE Grind discussion](https://github.com/XeldarAlz/FFXIV-AutoFATEGrind/discussions/14)

| Question | Observed in the reference source |
| --- | --- |
| How does combat start? | Hunt Train serializes a full preset and a tag-only preset. It checks for missing or outdated definitions and uses `Presets.Create` with overwrite for a bundled update. Its fight loop checks `GetActive` and reapplies the chosen preset through `SetActive` as needed. |
| What handles damage and positioning? | The full preset combines Veyn WAR in single-target mode, other job rotations, role modules, AutoTarget, and NormalMovement with Pathfind. The tag preset omits the job rotations and leaves targeting and movement enabled. |
| Which BossMod? | The dependency card recognizes internal name `BossMod` and alias `BossModReborn`. Both provide the original single-preset calls used here. The optional `AI.PauseMovement`, `AI.IsNavigating` and `Movement.IsMoving` calls are present in the reviewed Reborn provider and absent from the reviewed original IPC service. |
| When can it engage or retarget? | Its one-off S-rank path tracks the same actor until HP drops or the game marks it in combat, then joins via the shared fight path. The full preset can acquire another attacker when the hard target disappears. The fight loop can also deliberately fight incidental attackers after a kill. Sentinel requires the configured threshold, its own confirmed tag and a handoff confined to that pull. |
| What happens at stop? | Mark cleanup, knockout and controller stop call `ClearActive`. The movement helper attempts to restore the previous movement prohibition when its optional pause call is available. The combat-preset code compares the active name to its own preset and has no equivalent restoration of the user's prior active list. |

[Bundled presets](https://github.com/nxships/FFXIV-AutoHuntTrain/blob/a6557a568a37b1fc733317e72926f99b3343742c/AutoHuntTrain/Core/Ipc/HuntCombatPreset.cs) · [Provider detection](https://github.com/nxships/FFXIV-AutoHuntTrain/blob/a6557a568a37b1fc733317e72926f99b3343742c/AutoHuntTrain/Core/External/ExternalPlugin.cs) · [Preset and movement IPC](https://github.com/nxships/FFXIV-AutoHuntTrain/blob/a6557a568a37b1fc733317e72926f99b3343742c/AutoHuntTrain/Core/Ipc/BossModIPC.cs) · [S-rank pull check](https://github.com/nxships/FFXIV-AutoHuntTrain/blob/a6557a568a37b1fc733317e72926f99b3343742c/AutoHuntTrain/Core/Tasks/AutoCommon.SRank.cs) · [Fight and cleanup](https://github.com/nxships/FFXIV-AutoHuntTrain/blob/a6557a568a37b1fc733317e72926f99b3343742c/AutoHuntTrain/Core/Tasks/AutoCommon.HuntFight.cs) · [Controller stop](https://github.com/nxships/FFXIV-AutoHuntTrain/blob/a6557a568a37b1fc733317e72926f99b3343742c/AutoHuntTrain/Core/Tasks/AutoHuntController.cs)

## Generic rotation and encounter-specific avoidance

BossMod rebuilds selected preset modules even when there is no encounter plan. Its hint builder also processes recognizable enemy casts without a drawn encounter and supplies forbidden zones to movement. Special mechanics can depend on encounter-authored hints and an active phase. A positive `HasModuleByDataId` identifies a registered boss type. It establishes neither the active actor nor coverage of a particular mechanic. A missing registry entry should never by itself reject generic rotation. [Rotation execution](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod/Autorotation/RotationModuleManager.cs) · [Generic and encounter hints](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod/BossModule/AIHintsBuilder.cs) · [Movement](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod.Autorotation/MiscAI/NormalMovement.cs)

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

A temporary activation has an ambiguous cleanup case. Sentinel adds a preset, then the player deactivates and reactivates it. Public readback shows the same active names. Calling `Deactivate` removes the player's new activation. Transient strategy setters also address a shared preset, module and track. Their enemy-OID option refers to a type shared by actors and supplies no per-action actor-instance guard. A uniquely named Sentinel preset, created without overwrite and activated additively, could avoid replacing existing presets. It would still write a saved definition. More importantly, even if it omitted AutoTarget entirely and restored its own activation correctly, the rotation manager takes a forced target or the player's current target on each update. The ordinary Warrior combo accepts that hostile target without checking the grant's actor ID or the mark's combat flag. Rechecking Sentinel's target on its next frame cannot veto a candidate already selected by BossMod. The tested public IPC supplies no per-action guard or owner-scoped cancellation. [Warrior combo](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod.Autorotation/Standard/veyn/VeynWAR.cs) · [Action selection](https://github.com/awgil/ffxiv_bossmod/blob/02a16b4425ceed2b63994468da406adddefcd57b/BossMod/Framework/ActionManagerEx.cs)

A player can enable their own rotation. It may then run before Sentinel confirms its initial tag, and it can remain active when a mark resets while an incidental enemy keeps the player in combat. Clearing Sentinel's target or observing a queued action cannot verify that BossMod stopped attacking and controlling movement. A preset configured to clear on player combat exit does not cover that reset. Manual setup alone therefore does not meet the requested fallback contract.

BossMod Reborn has the distinct internal name `BossModReborn`. It also registers calls under the `BossMod.` prefix and exposes additional encounter queries. Importing a fork-only query would give a misleading compatibility claim for the original plugin. [Reborn manifest](https://github.com/FFXIV-CombatReborn/BossmodReborn/blob/d73435e03e75e3d81432d3f9155d741b175af537/BossMod/BossModReborn.json) · [Reborn IPC](https://github.com/FFXIV-CombatReborn/BossmodReborn/blob/d73435e03e75e3d81432d3f9155d741b175af537/BossMod/Framework/IPCProvider.cs)

## Verification and release decision

Run the following in PowerShell 7 with the upstream checkouts pinned in the PR workflow.

```powershell
./.github/scripts/Test-BossModAssistContract.ps1 -BossModRoot ./upstream-bossmod -HuntTrainRoot ./upstream-hunt-train
```

Thirteen checks exercise the original preset callbacks, the train's actual preset serializer, or BossMod's target selection and Warrior combo queue branch with controlled inputs. Six source checks verify how the pinned versions select job modules, produce hints, read movement permission and clear presets. In the fixture, a reset mark can still receive a combo candidate while an add keeps the player in combat. A changed player target or a forced target can also receive that candidate. The probe stops at candidate selection. It does not send a game action or measure dodging in a live client.

The live 0.7.81.0 plugin requires a confirmed initial tag and supports stopping its combat grant. Retain its existing providers until a replacement validates current-job readiness, can confine actions to the exact engaged actor and pull, and can release its changes on death, reset, completion, disable or interruption while preserving independent user settings. An active encounter module is relevant only when claiming encounter-specific mechanic support. Automatic activation and manual preactivation both leave the exact-target and reset checks unresolved on the reviewed original IPC. [Live Sentinel handoff](https://github.com/MarshalTitan/SRankSentinel/blob/759927871796813b1ed674017e65a99c60375a7a/Plugin.CombatAssist.cs)
