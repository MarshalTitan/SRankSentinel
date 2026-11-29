param(
    [Parameter(Mandatory)][string]$BossModRoot,
    [Parameter(Mandatory)][string]$HuntTrainRoot
)
$ErrorActionPreference = 'Stop'
# Offline characterization of the original v7.5.8.5 callbacks. The fixture never loads a plugin or game client.
function Source([string]$Path) {
    [IO.File]::ReadAllText((Join-Path $BossModRoot $Path)).Replace(([string][char]13), '')
}
function Between([string]$Source, [string]$Start, [string]$End) {
    $a = $Source.IndexOf($Start, [StringComparison]::Ordinal)
    if ($a -lt 0) { throw "Expected upstream contract block missing: $Start" }
    $b = $Source.IndexOf($End, $a + $Start.Length, [StringComparison]::Ordinal)
    if ($b -le $a) { throw "Expected upstream contract block missing: $Start" }
    $Source.Substring($a, $b - $a)
}
function Check([bool]$Ok, [string]$Case) {
    if (!$Ok) { throw $Case }
    Write-Output "PASS $Case"
}

$ipc = Source 'BossMod/Services/IpcService.cs'
$manager = Source 'BossMod/Autorotation/RotationModuleManager.cs'
$rotation = Between $ipc 'IEnumerable<Type> activeAutorotModules' 'Register("Rotation.ActionTweaks.IsManualQueueEnabled"'
$singlePreset = Between $ipc 'Register("Presets.GetActive"' 'Register("Presets.GetForceDisabled"'
$clear = Between $manager 'public void Clear()' 'public void SetForceDisabled()'
$presets = Between $ipc 'Register("Presets.Activate"' 'Register("Presets.SetActiveList"'
$activation = Between $manager 'public void Activate(Preset p' 'public void Toggle(Preset p'
$defaults = (Source 'BossMod/DefaultRotationPresets.json' | ConvertFrom-Json -AsHashtable).payload

# Compile the actual getter and activation/deactivation bodies. Stand-ins supply only module type names,
# the preset database and the active list. No simulated action, actor, AI, or movement counts as a live result.
Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

public sealed class BossModPresetProbe
{
    private sealed class Entry { public Type Type; }
    private sealed class Preset { public string Name; public List<Entry> Modules = new List<Entry>(); }
    private sealed class Definitions
    {
        public Dictionary<string, Preset> All = new Dictionary<string, Preset>();
        public Preset FindPresetByName(string name) => All.TryGetValue(name, out var p) ? p : null;
    }
    private sealed class Db { public Definitions Presets = new Definitions(); }
    private sealed class Manager
    {
        public Db Database = new Db();
        public List<Preset> Presets = new List<Preset>();
        private readonly Preset ForceDisable = new Preset();
        private void DirtyActiveModules(bool dirty) { } // outside the scope of preset-list IPC
        $activation
        $clear
    }

    private readonly Manager autorotation = new Manager();
    private readonly Dictionary<string, Delegate> calls = new Dictionary<string, Delegate>();
    private readonly ModuleBuilder types = AssemblyBuilder.DefineDynamicAssembly(
        new AssemblyName("BossModProbeTypes"), AssemblyBuilderAccess.Run).DefineDynamicModule("types");
    private void Register<T>(string name, Func<T> callback) => calls.Add(name, callback);
    private void Register<T, R>(string name, Func<T, R> callback) => calls.Add(name, callback);

    public BossModPresetProbe()
    {
        $rotation
        $singlePreset
        $presets
    }

    public void Define(string name, string[] modules)
    {
        var p = new Preset { Name = name };
        foreach (var module in modules)
        {
            var type = types.GetType(module) ?? types.DefineType(module).CreateType();
            p.Modules.Add(new Entry { Type = type });
        }
        autorotation.Database.Presets.All.Add(name, p);
    }

    public string SingleName() => ((Func<string>)calls["Presets.GetActive"])();
    public bool SetSingle(string name) => ((Func<string, bool>)calls["Presets.SetActive"])(name);
    public bool ClearAll() => ((Func<bool>)calls["Presets.ClearActive"])();
    public bool Active() => ((Func<bool>)calls["Rotation.IsAutorotationActive"])();
    public List<string> Modules() => ((Func<List<string>>)calls["Rotation.GetActiveModules"])();
    public List<string> Names() => ((Func<List<string>>)calls["Presets.GetActiveList"])();
    public bool Activate(string name) => ((Func<string, bool>)calls["Presets.Activate"])(name);
    public bool Deactivate(string name) => ((Func<string, bool>)calls["Presets.Deactivate"])(name);
}
"@

$probe = [BossModPresetProbe]::new()
foreach ($p in $defaults) { $probe.Define($p.Name, [string[]]$p.Modules.Keys) }
$war = 'BossMod.Autorotation.VeynWAR'
Check ($probe.Activate('VBM AI') -and $probe.Active() -and !$probe.Modules().Contains($war)) 'Shipped AI preset reports autorotation active without the Veyn WAR rotation'
Check ($probe.Activate('VBM Default') -and $probe.Modules().Contains($war)) 'Shipped default preset lists the Warrior rotation'
$before = $probe.Names() -join '|'
Check ($probe.Deactivate('VBM Default') -and $probe.Activate('VBM Default') -and ($probe.Names() -join '|') -eq $before) 'User reactivation of the same preset is indistinguishable in active-list readback'
Check ($probe.Deactivate('VBM Default') -and !$probe.Names().Contains('VBM Default') -and $probe.Names().Contains('VBM AI')) 'Name-based cleanup removes the reactivated preset'

$encounters = Source 'BossMod/BossModule/BossModuleManager.cs'
$hints = Source 'BossMod/BossModule/AIHintsBuilder.cs'
Check ($manager.Contains('!def.Classes[(int)player.Class] || player.Level < def.MinLevel || player.Level > def.MaxLevel') -and
    !$rotation.Contains('ActiveModulesFlat')) 'Job and level filtering happen separately from the public rotation getter'
Check ($ipc.Contains('Register("HasModuleByDataId", (uint dataId) => BossModuleRegistry.FindByOID(dataId) != null)') -and
    $encounters.Contains('DrawnModule is { StateMachine.ActivePhase: not null }') -and
    $hints.Contains('activeModule.CalculateAIHints(')) 'Registry support and active encounter avoidance use different state'
Check ($ipc.Contains('Register("AI.IsEnabled", () => aiConfig.Enabled)') -and
    (Source 'BossMod/AI/AIConfig.cs').Contains('public bool ForbidMovement')) 'AI enablement and movement permission are independent'
Check ($manager.Contains('if (PlayerInstanceId != actor.InstanceID)') -and
    $manager.Contains('if (!actor.InCombat && (IsForceDisabled ? Config.ClearForceDisableOnCombatEnd : Config.ClearPresetOnCombatEnd))')) 'Automatic end-of-combat cleanup watches the player, not the hunt actor'

# Compile the reference's preset serializer without loading its plugin assembly.
$huntPreset = [IO.File]::ReadAllText((Join-Path $HuntTrainRoot 'AutoHuntTrain/Core/Ipc/HuntCombatPreset.cs'))
Add-Type -TypeDefinition @"
#nullable enable
using System;
$huntPreset
public static class HuntPresetReader
{
    public static string Full() => HuntCombatPreset.GetSerialized(HuntCombatPreset.Name);
    public static string Tag() => HuntCombatPreset.GetSerialized(HuntCombatPreset.TagName);
}
"@
$full = [AutoHuntTrain.Core.Ipc.HuntPresetReader]::Full() | ConvertFrom-Json -AsHashtable
$tag = [AutoHuntTrain.Core.Ipc.HuntPresetReader]::Tag() | ConvertFrom-Json -AsHashtable
function HasTrack($preset, [string]$module, [string]$track, [string]$option) {
    foreach ($entry in $preset.Modules[$module]) {
        if ($entry.Track -ceq $track -and $entry.Option -ceq $option) { return $true }
    }
    return $false
}
$movement = 'BossMod.Autorotation.MiscAI.NormalMovement'
$targeting = 'BossMod.Autorotation.MiscAI.AutoTarget'
Check ((HasTrack $full $war 'AOE' 'SingleTarget') -and (HasTrack $full $movement 'Destination' 'Pathfind')) 'Train full preset configures Veyn WAR and pathfinding movement together'
Check (!$tag.Modules.Contains($war) -and (HasTrack $tag $movement 'Destination' 'Pathfind')) 'Train tag preset keeps movement and omits the Warrior rotation'
Check ((HasTrack $full $targeting 'General' 'Aggressive') -and (HasTrack $full $targeting 'Retarget' 'NoTarget')) 'Train full preset enables target selection when the current target disappears'

$probe.Define($full.Name, [string[]]$full.Modules.Keys)
Check ($probe.Activate('VBM Default') -and $probe.Names().Count -eq 2 -and [string]::IsNullOrEmpty($probe.SingleName())) 'GetActive cannot distinguish two prior active presets from none'
Check ($probe.SetSingle($full.Name) -and $probe.Names().Count -eq 1 -and $probe.SingleName() -eq $full.Name) 'Setting the train preset replaces both original presets'
Check ($probe.ClearAll() -and $probe.Names().Count -eq 0) 'Clearing the train preset leaves the previous presets inactive'

Check ($manager.Contains('Presets.Count > 0 ? [.. Presets.SelectMany((p, i) => RebuildActiveModules(p.Modules, i))] : Planner?.Plan') -and
    $manager.Contains('m.Module.Execute(values, ref target,')) 'Selected preset modules execute independently of an encounter plan'
Check ($hints -match '(?s)else\s*\{\s*CalculateAutoHints\(hints, player, true\);' -and
    $hints.Contains('hints.AddForbiddenZone(')) 'The no-encounter path generates generic hints for recognized casts'

# Exercise the original primary-target expression and the Veyn WAR combo queue branch with
# a single-target combo step. Record only the candidate; no action manager or client is simulated.
$warSource = Source 'BossMod.Autorotation/Standard/veyn/VeynWAR.cs'
$select = Between $manager 'var target = Hints.ForcedTarget ??' 'foreach (var (slot, m) in _activeModules'
$combo = Between $warSource 'var selfTarget = comboAction is' "`n        }`n`n        if (ShouldUseTomahawk"
Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
public sealed class WarriorTargetProbe
{
    private static class WAR { public enum AID { HeavySwing, Overpower, MythrilTempest } }
    private sealed record Actor(ulong Id, bool IsAlly, bool InCombat, ulong TargetID = 0);
    private sealed class Actors : Dictionary<ulong, Actor>
    {
        public Actor Find(ulong id) => TryGetValue(id, out var actor) ? actor : null;
    }
    public static ulong Candidate(ulong selected, ulong forced, bool markInCombat)
    {
        var actors = new Actors {
            [100] = new Actor(100, false, markInCombat),
            [200] = new Actor(200, false, true)
        };
        var Player = new Actor(1, true, true, selected);
        var WorldState = new { Actors = actors };
        var Hints = new { ForcedTarget = actors.Find(forced) };
        $select
        var primaryTarget = target;
        var comboAction = WAR.AID.HeavySwing;
        const int comboPrio = 1;
        ulong candidate = 0;
        void QueueGCD(WAR.AID action, Actor recipient, int priority) => candidate = recipient.Id;
        $combo
        return candidate;
    }
}
"@
Check ([WarriorTargetProbe]::Candidate(100, 0, $true) -eq 100 -and
    [WarriorTargetProbe]::Candidate(0, 0, $true) -eq 0) 'The ordinary combo follows the selected enemy and has no candidate without a target'
Check ([WarriorTargetProbe]::Candidate(100, 0, $false) -eq 100) 'A reset mark can remain a combo candidate while an add keeps the player in combat'
Check ([WarriorTargetProbe]::Candidate(200, 0, $true) -eq 200 -and
    [WarriorTargetProbe]::Candidate(100, 200, $true) -eq 200) 'A new or forced target can receive the combo candidate even under single-target rotation'
