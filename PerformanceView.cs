using System;
using System.Linq;
using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using SentinelCore.UI;

namespace SRankSentinel;

internal static class PerformanceView
{
    private static string feedback="";
    private static int page;
    private static int group;
    private static readonly string[] Views=["Expansion","World","Data center","Territory","Route"];
    private static string Name(string? name)=>string.IsNullOrWhiteSpace(name)?"Unknown":name;
    private static string Average(IEnumerable<double?> source,string unit="s")
    {
        var values=source.OfType<double>().ToArray();
        return values.Length==0?"Unknown":$"{values.Average():0.0}{unit}";
    }
    internal static void Draw(IDalamudPluginInterface pi,string owner,HuntLeg[] legs,string reports,string rewards)
    {
        if (!ImGui.CollapsingHeader("Hunting performance")) return;
        ImGui.PushID("huntAnalytics");
        try
        {
            ImGui.TextWrapped(reports);
            ImGui.TextWrapped(rewards);
            if (ImGui.Button("Report Issue"))
                feedback=PlanningPort.Report(pi,owner)?"Review the report in Rewind.":"Rewind is unavailable.";
            if (feedback!="") ImGui.TextWrapped(feedback);
            if (legs.Length==0) { ImGui.TextWrapped("Trip details begin with the first monitored hunt after this update."); return; }
            var dates=legs.Where(l=>l.Credited && l.EndUtc!=null).Select(x=>x.EndUtc!.Value).Order().ToArray();
            var gaps=dates.Skip(1).Zip(dates,(b,a)=>(double?)(b-a).TotalSeconds).Where(x=>x is >0 and <=1800);
            ImGui.TextWrapped($"Routes {legs.Length} · arrivals {legs.Count(x=>x.TravelMs!=null)} · observed tags {legs.Count(x=>x.Tagged)} · credits {legs.Count(x=>x.Credited)} · misses {legs.Count(x=>x.Missed)} · unresolved {legs.Count(x=>!x.Resolved)}");
            ImGui.TextWrapped($"Credit rate among resolved attempts {HuntLeg.Rate(legs)} · deaths {legs.Sum(x=>x.Deaths)} · revivals {legs.Sum(x=>x.Revivals)}");
            ImGui.TextWrapped($"Travel {Average(legs.Select(x=>x.TravelMs/1000d))} · HP on first sight {Average(legs.Select(x=>x.ArrivalHp),"%")} · between credits {Average(gaps)} (gaps up to 30 min)");
            var g=legs.Where(x=>x.GilDown.HasValue).ToArray();
            ImGui.TextWrapped(g.Length==0?"Teleport spend unknown":"Observed gil decrease across teleport loads · "+g.Sum(x=>x.GilDown.GetValueOrDefault()).ToString("N0")+" gil. Other wallet changes may overlap.");
            ImGui.TextWrapped("Miss evidence · "+string.Join(" · ",legs.Where(l=>l.Missed).GroupBy(x=>x.Reason).OrderByDescending(x=>x.Count()).Take(6).Select(x=>$"{x.Key} ×{x.Count()}").DefaultIfEmpty("No resolved misses")));
            ImGui.SetNextItemWidth(Math.Min(260,ImGui.GetContentRegionAvail().X));
            ImGui.Combo("##split",ref group,Views,Views.Length);
            foreach (var rows in legs.GroupBy(x=>group switch{0=>Name(x.Expansion),1=>Name(x.World),2=>Name(x.DataCenter),3=>"Zone "+x.Territory,_=>x.Method}).OrderByDescending(r=>r.Count()))
            {
                var successes=rows.Where(x=>x.Credited && x.TravelMs.HasValue).ToArray();
                ImGui.TextWrapped($"{rows.Key} · {HuntLeg.Rate(rows)} · successful travel {Average(successes.Select(x=>x.TravelMs/1000d))} · sampled load {Average(successes.Select(x=>(double?)x.LoadMs/1000))}");
            }
            ImGui.TextWrapped("Journey observations · click a row to locate it in Rewind. Timing and symptoms alone cannot prove a cause.");
            if (ImGui.Button("Newer")) page--;
            ImGui.SameLine();
            if (ImGui.Button("Older")) page++;
            page=Math.Clamp(page,0,(legs.Length-1)/8);
            ImGui.SameLine();
            ImGui.TextUnformatted($"{page+1} / {(legs.Length+7)/8}");
            int index=0;
            foreach(var leg in legs.OrderByDescending(x=>x.StartUtc).Skip(page*8).Take(8))
            {
                var label=leg.Credited?"Credit":leg.Missed?leg.Reason:"Unresolved";
                var travel=leg.TravelMs is {} ms?$"{ms/1000d:0.0}s":"No arrival";
                var estimate=HuntLeg.Estimate(legs.Where(other=>other.StartUtc<leg.StartUtc),leg.Territory);
                if (ImGui.Selectable($"{leg.StartUtc.ToLocalTime():MM-dd HH:mm} · Zone {leg.Territory} · {label}##leg{index++}"))
                {
                    try
                    {
                        var focus=pi.GetIpcSubscriber<long,bool>("SentinelRewind.Focus.v1");
                        feedback=focus.HasFunction && focus.InvokeFunc(new DateTimeOffset(leg.EndUtc??leg.StartUtc).ToUnixTimeMilliseconds())?
                            "Opened the closest event.":"No matching recording available.";
                    }
                    catch { feedback="Rewind unavailable."; }
                }
                ImGui.TextWrapped($"{leg.Method} · {travel} · prior median {(estimate is {} e?$"{e}s":"unknown")} · loading {leg.LoadMs/1000d:0.0}s · transfer {leg.VisitMs/1000d:0.0}s");
            }
        }
        finally { ImGui.PopID(); }
    }
}
