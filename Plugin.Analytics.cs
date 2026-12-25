using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using SentinelCore.UI;
using SentinelCore.Ipc;
using System.Text.Json;

namespace SRankSentinel;

public sealed partial class Plugin
{
    private PlanningPort? performancePort;
    private HuntLeg? trip;
    private HuntAlertSnapshot? monitored;
    private Vector3? previousPoint;
    private int reportsReceived, reportsValid;
    private (int allied,int centurio,int nuts,long gil)? wallet;

    private static unsafe (int allied,int centurio,int nuts,long gil)? ReadBalances()
    {
        try
        {
            var inv=InventoryManager.Instance();
            if (inv==null) return null;
            var currency=inv->GetInventoryContainer(InventoryType.Currency);
            if (currency==null || !currency->IsLoaded) return null;
            return (inv->GetInventoryItemCount(27),inv->GetInventoryItemCount(10307),inv->GetInventoryItemCount(26533),inv->GetGil());
        }
        catch { return null; }
    }

    private long nextSample;
    private SentinelState lastState;
    private void ObserveAnalytics(Dalamud.Plugin.Services.IFramework _)
    {
        try
        {
            var now=Environment.TickCount64;
            if(now<nextSample && state==lastState)return;
            nextSample=now+250;
            if(trip!=null && (current==null || monitored?.Key!=current.Key || !config.Enabled || discardAtUldah || !huntJobPlayer.IsLoaded))
            {
                if(discardAtUldah)
                {
                    bool Mentions(string term)=>discardReason.Contains(term,StringComparison.OrdinalIgnoreCase);
                    NoteTrip(Mentions("instance")?"Instance issue":Mentions("mount")?"Mount issue":
                        Mentions("world visit")?"World visit issue":Mentions("teleport")?"Teleport issue":
                        Mentions("MappingTheRealm") || Mentions("MTR") || Mentions("navmesh") || Mentions("flight") || Mentions("route")?"Navigation issue":"Unknown");
                }
                CloseTrip();
            }
            if(current!=null)
            {
                ObserveTrip(DateTime.UtcNow);
                if(trip!=null && trip.EndUtc==null)
                {
                    if(state==SentinelState.WaitForTerritory && lastState!=state)
                        trip.Teleport(ReadBalances()?.gil);
                    if(mark!=null && mark.GameObjectId==identifiedMarkGameObjectId)NoteEntity(mark);
                    if(killConfirmed)FinishTrip(true,pullCycleTagged);
                }
            }
            lastState=state;
        }
        catch { /* Observations never block a hunt. */ }
    }
    private void ObserveTrip(DateTime now)
    {
        if (current==null || !config.Enabled || !huntLease.IsHeld || killConfirmed || discardAtUldah || !huntJobPlayer.IsLoaded) return;
        try
        {
            if (trip?.EndUtc!=null) return;
            if (monitored?.Key!=current.Key || trip==null)
            {
                monitored=current;
                previousPoint=null;
                wallet=ReadBalances();
                trip=new() {StartUtc=now,Territory=current.TerritoryId,World=current.World,
                    DataCenter=travel.GetDataCenterSlug(current.World),
                    Expansion=HuntCatalog.GetExpansion(current.TerritoryId).ToString(),
                    ReportAgeSeconds=(int)Math.Clamp((now-current.ReceivedAtUtc).TotalSeconds,0,86400)};
                History.Attach(current,trip);
            }
            var loading=condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
            var player=objects.LocalPlayer;
            var pos=loading?null:player?.Position;
            var moving=pos is {} p && previousPoint is {} prev && Vector3.DistanceSquared(prev,p)>.04f;
            previousPoint=pos;
            trip.Sample(Environment.TickCount64,loading,loading?null:player?.IsDead,condition[ConditionFlag.InFlight],
                moving,state==SentinelState.WorldVisit,trip.Teleports>0 && !loading && trip.TravelMs==null?ReadBalances()?.gil:null);
            if (previousLifestreamReadiness==LifestreamReadiness.Unavailable) trip.Evidence="Dependency unavailable";
        }
        catch { /* Passive only. */ }
    }
    private void NoteEntity(IBattleChara target)
    {
        if (trip==null || current==null || monitored?.Key!=current.Key || trip.TravelMs!=null) return;
        try
        {
            if (target.IsDead || target.CurrentHp==0) trip.Evidence="Dead on first sight";
            else if (HorizontalDistance(PlayerPosition(),target.Position)<=Math.Max(ActiveDistanceProfile.WaitingDistance,90))
                trip.Arrive(DateTime.UtcNow,CombatController.HpPercent(target));
        }
        catch { }
    }
    private void NoteTrip(string observation)
    {
        if (current!=null && monitored?.Key==current.Key && trip!=null && trip.EndUtc==null)
            trip.Evidence=observation;
    }
    private void FinishTrip(bool killed,bool tagged,bool failed=false)
    {
        var t=trip;
        if (current==null || t==null || monitored?.Key!=current.Key) return;
        if (t.EndUtc==null)
        {
            t.EndUtc=DateTime.UtcNow;
            t.Tagged|=tagged;
            t.Missed=!t.Credited && (failed || killed && !tagged);
            if (killed && !tagged && t.Evidence.Length==0)
                t.Evidence=t.TravelMs==null?"Mark killed before observed arrival":"No confirmed final tag";
        }
        if (wallet is {} w && huntJobPlayer!=null && huntJobPlayer.IsLoaded && ReadBalances() is {} after)
        {
            t.Allied=Math.Max(0,after.allied-w.allied);
            t.Centurio=Math.Max(0,after.centurio-w.centurio);
            t.Nuts=Math.Max(0,after.nuts-w.nuts);
        }
    }
    private void CloseTrip()
    {
        if (trip==null) return;
        try
        {
            FinishTrip(killConfirmed,pullCycleTagged,discardAtUldah);
            trip.EndUtc??=DateTime.UtcNow;
            if (monitored is {} alert && trip is {} leg) ObserveHistory(()=>History.Attach(alert,leg));
        }
        catch { }
        trip=null; monitored=null; previousPoint=null; wallet=null;
    }
    private void DrawPerformance(HuntHistoryEntry[] rows)
    {
        var legs=rows.Select(x=>x.Trip).OfType<HuntLeg>().ToArray();
        var money=legs.Where(x=>x.Allied.HasValue).ToArray();
        PerformanceView.Draw(pi,"SRankSentinel",legs,
            $"This session · {reportsReceived} incoming reports · {reportsValid} passed history checks. History · {rows.Count(r=>r.TaggedAtUtc.HasValue)} tags and {rows.Count(r=>r.CreditedAtUtc.HasValue)} confirmed credits.",
            money.Length==0?"Wallet changes unavailable":$"Observed gains during hunts · Allied {money.Sum(x=>x.Allied)} · Centurio {money.Sum(x=>x.Centurio)} · nuts {money.Sum(x=>x.Nuts)}. Separate from confirmed credits.");
    }
    private IEnumerable<ActivityOffer> HuntOffers()
    {
        if (!huntJobPlayer.IsLoaded || objects.LocalPlayer==null || clientState.IsPvP || !config.Enabled) yield break;
        var reports=History.VisibleReports();
        var recent=reports.FirstOrDefault(x=>x.KilledAtUtc==null && x.ReportedAtUtc<=DateTime.UtcNow &&
            DateTime.UtcNow-x.ReportedAtUtc<TimeSpan.FromMinutes(3));
        if (recent==null) yield break;
        var estimate=HuntLeg.Estimate(reports.Select(x=>x.Trip).OfType<HuntLeg>(),recent.TerritoryId);
        yield return new("Hunt","Review a recent S rank report","Reported within three minutes. Check for a kill before travel.",
            "Potential hunt credit",4,Urgency:94,Value:70,Territory:recent.TerritoryId,
            TravelMinutes:estimate is {} secs?Math.Clamp((secs+59)/60,1,60):3);
    }
    private bool ApplyHistory(string json,bool apply)
    {
        try
        {
            using var doc=JsonDocument.Parse(json);
            var root=doc.RootElement;
            if (root.EnumerateObject().Count()!=1 || !root.TryGetProperty("HistoryDays",out var d) ||
                !d.TryGetInt32(out var days) || days is not (7 or 14 or 30)) return false;
            if (apply) {config.HistoryDays=days;config.Save();}
            return true;
        }
        catch { return false; }
    }
}
