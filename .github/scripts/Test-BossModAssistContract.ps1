param([Parameter(Mandatory)][string]$BossModRoot)
$ErrorActionPreference = 'Stop'
# Offline characterization of the original v7.5.8.5 callbacks. The fixture never loads a plugin or game client.
function Source([string]$Path) {
    [IO.File]::ReadAllText((Join-Path $BossModRoot $Path)).Replace(([string][char]13), '')
}
function Between([string]$Source, [string]$Start, [string]$End) {
    $a = $Source.IndexOf($Start, [StringComparison]::Ordinal)
    $b = $Source.IndexOf($End, [StringComparison]::Ordinal)
    if ($a -lt 0 -or $b -le $a) { throw "Expected upstream contract block missing: $Start" }
    $Source.Substring($a, $b - $a)
}
function Check([bool]$Ok, [string]$Case) {
    if (!$Ok) { throw $Case }
    Write-Output "PASS $Case"
}

$ipc = Source 'BossMod/Services/IpcService.cs'
$manager = Source 'BossMod/Autorotation/RotationModuleManager.cs'
$rotation = Between $ipc 'IEnumerable<Type> activeAutorotModules' 'Register("Rotation.ActionTweaks.IsManualQueueEnabled"'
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
