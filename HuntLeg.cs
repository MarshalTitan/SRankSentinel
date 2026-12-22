using System;
using System.Collections.Generic;
using System.Linq;

namespace SRankSentinel;

// Measurements stay separate from route decisions. Unknown wall-clock gaps, wallet reads,
// or results cannot become zero-duration trips, savings or missed marks.
[Serializable]
public sealed class HuntLeg
{
    public DateTime StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public uint Territory { get; set; }
    public int? ReportAgeSeconds { get; set; }
    public string World { get; set; }="";
    public string DataCenter { get; set; }="";
    public string Expansion { get; set; }="";
    public int? TravelMs { get; set; }
    public int LoadMs { get; set; }
    public int VisitMs { get; set; }
    public int FlightMs { get; set; }
    public int GroundMs { get; set; }
    public int Teleports { get; set; }
    public long? GilDown { get; set; }
    public int Deaths { get; set; }
    public int Revivals { get; set; }
    public double? ArrivalHp { get; set; }
    public bool Tagged { get; set; }
    public bool Credited { get; set; }
    public bool Missed { get; set; }
    public string Evidence { get; set; }="";
    public int? Allied { get; set; }
    public int? Centurio { get; set; }
    public int? Nuts { get; set; }
    private bool? dead;
    private long? priceBefore;
    private long last,tracked;
    private bool loading;
    private bool port;

    internal string Method=>Teleports>0 ? "Teleport" : FlightMs>0 ? "Direct flight" :
        GroundMs>0 ? "Ground" : "Unknown";
    internal bool Resolved=>Credited || Missed;
    internal string Reason=>Evidence.Length>0 ? Evidence :
        Deaths>0 ? "Character death observed" : VisitMs>=30000 ? "World visit over 30s" :
        LoadMs>=15000 ? "Loading over 15s" : ReportAgeSeconds>=90 ? "Report over 90s old" : "Unknown";

    internal void Teleport(long? gil)
    {
        Teleports++;
        priceBefore=gil;
        port=true;
        loading=false;
    }
    internal void Sample(long now,bool zone,bool? down,bool flying,bool moving,bool visiting,long? gil)
    {
        var delta=last==0?0:now-last;
        last=now;
        if (down!=null)
        {
            if (down==true && dead==false) Deaths++;
            if (down==false && dead==true) Revivals++;
            dead=down;
        }
        if (TravelMs!=null) return;
        if (delta>0 && delta<2000)
        {
            var ms=(int)delta;
            if (zone) LoadMs+=ms;
            else if (visiting) VisitMs+=ms;
            else if (moving && flying) FlightMs+=ms;
            else if (moving) GroundMs+=ms;
        }
        if (zone && port) { loading=true; tracked=now; }
        if (!zone && loading && port && now-tracked<=10000 && gil.HasValue)
        {
            if (priceBefore is {} before && before>=gil.Value)
                GilDown=GilDown.GetValueOrDefault()+before-gil.Value;
            port=false;
        }
    }
    internal void Arrive(DateTime now,double? hp)
    {
        var ms=(now-StartUtc).TotalMilliseconds;
        if (TravelMs==null && ms is >=0 and <7200000) TravelMs=(int)ms;
        if (hp is >0 and <=100 && ArrivalHp==null) ArrivalHp=hp;
    }
    internal static string Rate(IEnumerable<HuntLeg> legs)
    {
        int n=0,c=0;
        foreach(var r in legs) if (r.Resolved) { n++; if (r.Credited)c++; }
        return n==0?"Unknown":$"{c}/{n} · {(double)c/n:P0}";
    }
    internal static int? Estimate(IEnumerable<HuntLeg> legs,uint territory)
    {
        var arr=legs.Where(x=>x.Credited && x.Territory==territory && x.TravelMs>0)
            .OrderByDescending(x=>x.StartUtc).Take(15).Select(x=>x.TravelMs!.Value).Order().ToArray();
        return arr.Length<2?null:(int)Math.Ceiling(arr[arr.Length/2]/1000d);
    }
}
