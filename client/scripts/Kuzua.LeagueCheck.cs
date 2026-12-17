using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private void VerifyCoal()
    {
        int coal=(int)GoodsId.Coal, charcoal=(int)GoodsId.Charcoal;
        foreach(var (type, fast) in CoalFiring)
        {
            var plant=new Site(type,_warehouse.Position+new Vector2(165,(int)type*5));
            _sites.Add(plant);
            var normal=Recipes[type];
            int ore=normal.Input[0].Good;
            plant.Stock[ore]=4;
            plant.Stock[charcoal]=1;
            Simulate(1);
            plant.Stock[coal]=2;
            Simulate(fast.Seconds-1);
            Require(plant.Stock[normal.Output]==0 && ActiveRecipe(plant,normal)==normal &&
                RouteIssue(1,new Site(SiteType.CoalMine,Vector2.Zero),plant)==null,$"{type} coal delivery keeps current fuel");
            Simulate(normal.Seconds-fast.Seconds);
            Require(plant.Stock[normal.Output]==1 && plant.Stock[coal]==2 && plant.Stock[charcoal]==0,
                $"{type} charcoal batch pays only charcoal");
            Simulate(fast.Seconds-.1);
            RestoreParty(JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!);
            plant=_sites.Single(s=>s.Type==type);
            Require(plant.Stock[normal.Output]==1 && ActiveRecipe(plant,normal)==fast,$"{type} faster batch preserved");
            Simulate(.1);
            Require(plant.Stock[normal.Output]==2 && plant.Stock[coal]==1 && plant.Stock[ore]==0,$"{type} faster output exactly once");
        }
    }

    // Instruments are attached only by headless QA. Production decisions never
    // read these arrays. Training invokes Simulate and the same orders as play.
    private sealed class RunStats
    {
        public int Seat {get; init;}
        public string Race {get; init;}="";
        public int[] Mined {get;}=new int[Goods.Length];
        public int[] Made {get;}=new int[Goods.Length];
        public int[] Stock {get; set;}=Array.Empty<int>();
        public long[] Imports {get;}=new long[Goods.Length];
        public long[] Exports {get;}=new long[Goods.Length];
        public Dictionary<string,int> Times {get;}=new();
        public int Workers {get; set;}
        public int Waiting {get; set;}
        public int Queue {get; set;}
        public int Total {get; set;}
        public int Trips {get; set;}
        public int Routes {get; set;}
        public int Paid {get; set;}
        public int Saturated {get; set;}
        public int IdleMachine {get; set;}
        public int LackTools {get; set;}
        public int LackAlloy {get; set;}
        public int[]? At1500 {get;set;}
        public long[]? Imports1500 {get;set;}
        public long[]? Exports1500 {get;set;}
        public int Finish {get; set;}
    }
    private RunStats[]? _league;

    private void VerifyLeague()
    {
        var args=OS.GetCmdlineUserArgs();
        string? Flag(string flag)=>args.FirstOrDefault(token=>token.StartsWith(flag+"=",StringComparison.Ordinal))?[(flag.Length+1)..];
        int Option(string flag,int fallback)=>int.TryParse(Flag(flag),out int value)?value:fallback;
        int seed=Option("--layout",0);
        bool trial=args.Contains("--self-play");
        bool diagnostic=args.Contains("--inspect-plots");
        int limit=Math.Clamp(Option("--limit",3600),450,5400);
        _sites.RemoveRange(4,_sites.Count-4);
        AddIndustrialDeposits(seed);
        _freshWorld=CaptureParty();
        _chosenCouncil=true;
        StartLocalGame();
        if(trial)
        {
            _trialStrategies=Flag("--dna") is { } list ?
                list.Split('_').Select(dna=>Policy.Read(dna.Split(',').Select(int.Parse).ToArray())).ToArray() : DefaultStrategies;
            if(_trialStrategies.Length!=5) throw new InvalidDataException("Five policies required");
            if(Flag("--ablation")=="no-shipments")
                _trialStrategies=_trialStrategies.Select(p=>p with { Exposure=0 }).ToArray();
            int shift=Option("--race-shift",0);
            for(int i=0;i<5;i++) _races[i]=(Race)((i+shift)%3);
        }
        var stats=Enumerable.Range(1,5).Select(s=>new RunStats {Seat=s,Race=RaceOf(s).ToString()}).ToArray();
        _league=stats;
        var projects=new List<Project>();
        var clock=System.Diagnostics.Stopwatch.StartNew();
        int elapsed=0;
        for(int tick=1;tick<=limit*10;tick++)
        {
            Simulate(.1);
            if(tick%10!=0) continue;
            elapsed=tick/10;
            if(_council!.Result is { } r && projects.Count<r.Round)
            {
                projects.Add(r.Winner);
                for(int i=0;i<5;i++)
                    if(r.Winner!=Project.None && r.Votes[i].Funded==r.Winner) stats[i].Paid++;
            }
            if(elapsed==851 && !trial)
            {
                var saved=JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!;
                RestoreParty(saved);
                Require(_neighbors!.Clock>850 && _neighbors.FirstTown!=0,"mid-campaign save and resume");
            }
            foreach(var site in _sites)
            {
                if(site.Owner<1 || site.Owner>5 || !site.Ready) continue;
                var row=stats[site.Owner-1];
                if(site.Type==SiteType.Warehouse)
                {
                    if(site.Tier>=2) row.Times.TryAdd("City",elapsed);
                    if(site.Tier>=3) row.Times.TryAdd("Capital",elapsed);
                    if(elapsed==1500)
                    {
                        row.At1500=(int[])site.Stock.Clone();
                        row.Imports1500=new long[Goods.Length];
                        row.Exports1500=new long[Goods.Length];
                        foreach(var pair in _links.Where(l=>l.Includes(row.Seat)))
                            for(int g=0;g<Goods.Length;g++)
                            {
                                row.Exports1500[g]+=pair.Delivered(row.Seat)[g];
                                row.Imports1500[g]+=pair.Delivered(pair.A==row.Seat?pair.B:pair.A)[g];
                            }
                    }
                    if(site.Stock.Sum()>=YardSize(site)) row.Saturated++;
                }
                else
                {
                    if(site.Type==SiteType.MachineWorks && row.Finish==0)
                    {
                        if(site.Progress==0) row.IdleMachine++;
                        if(site.Stock[(int)GoodsId.Tools]==0) row.LackTools++;
                        if(site.Stock[(int)GoodsId.Alloy]==0) row.LackAlloy++;
                        if(row.Made[(int)GoodsId.MachineParts]>=CapitalParts) row.Times.TryAdd("CapitalParts",elapsed);
                    }
                    row.Times.TryAdd(site.Type.ToString(),elapsed);
                }
            }
            foreach(var w in _workers)
            {
                var row=stats[w.Owner-1];
                row.Total++;
                if(w.Source==null || w.Status.StartsWith("Не хватает",StringComparison.Ordinal) ||
                    w.Status.Contains("заполнен",StringComparison.Ordinal)) row.Waiting++;
                if(w.Source!=null && w.Source.Miners.IndexOf(w)>0) row.Queue++;
            }
            foreach(var row in stats)
            {
                row.Routes=RouteCount(row.Seat);
                if(row.Routes>=3 && row.Times.ContainsKey("Capital") && row.Finish==0) row.Finish=elapsed;
            }
            if(_neighbors!.WinnerMask!=0 && elapsed>=_neighbors.WonAt+90 && !args.Contains("--long-run")) break;
        }
        _league=null;
        foreach(var row in stats)
        {
            int s=row.Seat;
            var home=_sites.Single(b=>b.Owner==s && b.Type==SiteType.Warehouse);
            row.Stock=home.Stock;
            row.Workers=_workers.Count(w=>w.Owner==s);
            foreach(var link in _links.Where(l=>l.Includes(s)))
            {
                row.Trips+=link.Sent(s);
                for(int i=0;i<Goods.Length;i++)
                {
                    row.Imports[i]+=link.Delivered(link.A==s?link.B:link.A)[i];
                    row.Exports[i]+=link.Delivered(s)[i];
                }
            }
            if(!diagnostic) continue;
            GD.Print($"Nation {s}: {row.Finish}s links={row.Routes} crew={row.Workers} stock={ListGoods(home.Stock)}");
            foreach(var site in _sites.Where(b=>b.Owner==s && (Recipes.ContainsKey(b.Type) || !b.Ready)))
                GD.Print($"  {site.Type} ready={site.Ready} {ListGoods(site.Stock)}");
            foreach(var w in _workers.Where(w=>w.Owner==s && w.Destination!=null))
                GD.Print($"  {w.Source?.Type}→{w.Destination?.Type} {w.Status} {w.Position}");
        }
        int mask=_neighbors!.WinnerMask;
        var report=new { seed, elapsed, win=_neighbors.WonAt, mask, projects, stats };
        GD.Print("METRICS "+JsonSerializer.Serialize(report));
        GD.Print($"League seed={seed} first={_neighbors.TownAt}s win={_neighbors.WonAt}s winner={mask} projects={string.Join(',',projects)} exchanges={_links.Sum(l=>l.Trips)} real={clock.ElapsedMilliseconds}ms");
        if(trial) return;
        Require(mask>0 && Nations(mask).All(s=>s>=2 && BaseStage(s)==3 && RouteCount(s)>=3),"legitimate capital with three partners");
        Require(_warehouse.Stock.Sum()==11 && _workers.Count(w=>w.Owner==1)==6 && _links.All(l=>!l.Includes(1)),
            "independent of an idle human seat");
        Require(projects.Count>=3 && projects.Any(p=>p!=Project.None) && stats.Any(r=>r.Imports.Skip(3).Take(8).Sum()>0),
            "repeated decisions and industrial imports");
        RestoreParty(CaptureParty());
        Require(_neighbors!.WinnerMask==mask && ScenarioStatus().Contains("завершена"),"finish saved and play continues");
    }
}
