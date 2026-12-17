using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private readonly record struct FreightJob(Site Source, Site Target, int Priority);

    // A planner may only work land seen by its own people. A convoy that
    // reached another valley can discover a fallback deposit there.
    private Site? KnownDeposit(int seat,Site home,SiteType type)
    {
        var chart=SurveyFor(seat);
        int area=_areas[CellOf(Access(home.Position))];
        return chart.Sites.Where(x=>x.Value.Type==(int)type && x.Value.Remaining>0)
            .Select(x=>_sites[x.Key])
            .Where(s=>_areas[CellOf(Access(s.Position))]==area)
            .MinBy(s=>GapSquared(home.Position,s.Position));
    }

    private Vector2? IndustrialPlot(int seat,Site home,SiteType type)
    {
        // Scan the whole revealed clearing, not only a handful of spokes
        // around existing buildings. Thin terraces often fall between them.
        int area=_areas[CellOf(Access(home.Position))];
        var nearby=_sites.Where(s=>GapSquared(home.Position,s.Position)<565*565 &&
            !(s.Type==SiteType.Forest && s.Remaining==0)).ToArray();
        for(int radius=112;radius<=450;radius+=8)
        {
            int samples=(int)(Mathf.Tau*radius/7);
            for(int i=0;i<samples;i++)
            {
                var point=Wrap(home.Position+Vector2.FromAngle(Mathf.Tau*(i+.5f)/samples)*radius);
                bool free=true;
                foreach(var site in nearby)
                    if(GapSquared(site.Position,point)<106*106) {free=false;break;}
                if(!free || !Observes(seat,point) || PlacementIssue(point,true,type)!=null) continue;
                if(_areas[CellOf(Access(point))]==area) return point;
            }
        }
        return null;
    }

    // Each town funds the first line that makes use of its local ore.
    // A second, expensive line becomes worthwhile if trade has dried up.
    private static SiteType FirstIndustry(int seat) => seat is 3 or 4 ? SiteType.AlloyWorks : SiteType.Toolworks;
    private static SiteType HomeOre(int seat) => seat switch
    {
        2=>SiteType.CoalMine, 3 or 4=>SiteType.NickelMine, _=>SiteType.IronMine
    };

    private bool NeedsSecondLine(int seat,Site home,GoodsId component,int now) =>
        now>Strategy(seat).SwitchAt && now-_neighbors!.Players[seat-1].LastComponent>210 &&
        LocalSupply(home,(int)component)<3 && FreeStock(home,(int)GoodsId.MachineParts)<CapitalParts;

    private void ManageIndustry(int seat,Site home,int now,Worker[] crew)
    {
        RefreshSurvey(seat);
        var buildings=_sites.Where(s=>s.Owner==seat).ToArray();
        Site? Works(SiteType type)=>buildings.FirstOrDefault(s=>s.Type==type && s.Ready);
        int Count(GoodsId good)=>FreeStock(home,(int)good);
        int homeId=_sites.IndexOf(home);
        if(home.Tier==2 && UpgradeIssue(home)==null) Advance(seat,homeId);
        if(home.Stock.Sum()>YardSize(home)-42 && home.Yard<3 && Count(GoodsId.Boards)>=8 &&
            Count(GoodsId.Stone)>=6) InfrastructureOrder(seat,"expandYard",homeId,Vector2.Zero);
        var policy=Strategy(seat);
        int farms=buildings.Count(s=>s.Type==SiteType.Farm && s.Ready);
        if(crew.Length<Math.Min(CapacityFor(seat),policy.Crew) && home.Recruits.Count==0 &&
            home.UpgradeLeft==0 && Count(GoodsId.Logs)>=9) Train(seat,(int)UnitJob.Laborer,homeId);

        var first=FirstIndustry(seat);
        var second=first==SiteType.AlloyWorks ? SiteType.Toolworks:SiteType.AlloyWorks;
        var complement=second==SiteType.AlloyWorks ? GoodsId.Alloy:GoodsId.Tools;
        bool fallbackDue=NeedsSecondLine(seat,home,complement,now);
        Site? construction=buildings.FirstOrDefault(s=>!s.Ready && s.Type!=SiteType.Warehouse);
        if(construction==null && home.Tier<3 && (now+seat)%9==0)
        {
            SiteType? next=farms==0 ? SiteType.Farm :
                Works(SiteType.Foundry)==null && (first==SiteType.Toolworks || fallbackDue) &&
                    (Count(GoodsId.Iron)>=4 || HomeOre(seat)==SiteType.IronMine)
                    ? SiteType.Foundry :
                Works(first)==null && (first==SiteType.AlloyWorks || Count(GoodsId.Steel)>=4) ? first :
                policy.Landmark==1 && Works(PeopleOf(seat).Landmark)==null && Count(GoodsId.Boards)>=6 ?
                    PeopleOf(seat).Landmark :
                farms<2 && crew.Length>=11 && policy.Crew>CapacityFor(seat) ? SiteType.Farm :
                Works(SiteType.MachineWorks)==null && Count(GoodsId.Tools)>=3 && Count(GoodsId.Alloy)>=3
                    ? SiteType.MachineWorks :
                fallbackDue && Works(second)==null &&
                    ConstructionMaterials(second).Where(c=>c.Good==(int)(second==SiteType.AlloyWorks?GoodsId.Nickel:GoodsId.Steel)).All(c=>FreeStock(home,c.Good)>=c.Count)
                    ? second : null;
            if(next is { } type && IndustrialPlot(seat,home,type) is { } point)
            {
                int index=_sites.Count;
                ApplyOrder(seat,"build",(int)type,0,point,0,Array.Empty<int>());
                if(_sites.Count>index) construction=_sites[index];
            }
        }

        var tasks=new List<FreightJob>();
        void Want(Site? source,Site? target,int priority,int count=1)
        {
            if(source==null || target==null || source==target || !source.Ready) return;
            for(int i=0;i<count;i++) tasks.Add(new FreightJob(source,target,priority-i));
        }
        if(construction!=null)
        {
            var materials=ConstructionMaterials(construction.Type);
            if(materials.All(i=>construction.Stock[i.Good]>=i.Count) ||
                materials.Any(i=>construction.Stock[i.Good]<i.Count && FreeStock(home,i.Good)>0))
                Want(home,construction,112);
        }
        bool room=home.Stock.Sum()<YardSize(home)-6;
        var primary=HomeOre(seat);
        var local=KnownDeposit(seat,home,primary);
        var forest=KnownDeposit(seat,home,SiteType.Forest);
        var quarry=KnownDeposit(seat,home,SiteType.Quarry);
        if(room)
        {
            int logs=Count(GoodsId.Logs), stone=Count(GoodsId.Stone);
            if(logs<21) Want(forest,home,logs<10 ? 105:56,logs<9 ? 4:2);
            if(stone<28) Want(quarry,home,stone<12 ? 103:55,stone<10 ? 3:2);
            int ore=FreeStock(home,ExtractedGood(primary));
            if(ore<32) Want(local,home,ore<9 ? 97:59,primary==SiteType.IronMine?4:2);
            // Distant mines are a slow insurance policy when partners refuse.
            foreach(var fallback in new[]{SiteType.IronMine,SiteType.NickelMine})
            {
                if(fallback==primary) continue;
                var plant=fallback==SiteType.IronMine ? SiteType.Foundry:SiteType.AlloyWorks;
                var good=ExtractedGood(fallback);
                bool needsOre=Works(plant)!=null || fallbackDue ||
                    now>720 && fallback==SiteType.IronMine && first==SiteType.Toolworks;
                if(needsOre && LocalSupply(home,good)<12)
                    Want(KnownDeposit(seat,home,fallback),home,fallbackDue?83:59,2);
            }
        }
        void Run(SiteType type,int target,int priority)
        {
            var shop=Works(type);
            if(shop==null) return;
            var recipe=ActiveRecipe(shop,Recipes[type]);
            int left=target-FreeStock(home,recipe.Output);
            int output=shop.Stock[recipe.Output];
            if(output>0 && room && left>0) Want(shop,home,102+Math.Min(output,4));
            if(left<=output) return;
            if(RouteDemand(home,shop).Any(i=>shop.Stock[i.Good]<i.Count && FreeStock(home,i.Good)>0))
                Want(home,shop,priority);
        }
        Run(SiteType.Workshop,22,Count(GoodsId.Boards)<8?96:70);
        Run(SiteType.Kiln,12,Count(GoodsId.Coal)+Count(GoodsId.Charcoal)<3?94:66);
        Run(SiteType.Brickworks,27,Count(GoodsId.Bricks)<16?98:74);
        Run(SiteType.Foundry,16,99);
        Run(SiteType.AlloyWorks,16,98);
        Run(SiteType.Toolworks,16,98);
        Run(SiteType.MachineWorks,CapitalParts+2,101);

        var idle=new HashSet<Worker>(crew.Where(w=>w.Amount==0 && w.DefenceLeft<=0 && w.Enemy==null && w.MoveTarget==null));
        foreach(var full in crew.Where(w=>w.Amount>0 && w.DefenceLeft<=0 &&
            (w.Destination==null || w.Destination!=home && w.Status=="Получатель заполнен")))
            ApplyOrder(seat,"unload",homeId,0,Vector2.Zero,0,new[]{_workers.IndexOf(full)});
        if((local==null || forest==null || quarry==null ||
            now>policy.SwitchAt && Works(SiteType.MachineWorks)==null &&
            (KnownDeposit(seat,home,SiteType.IronMine)==null || KnownDeposit(seat,home,SiteType.NickelMine)==null)) && idle.Count>0)
        {
            var scout=idle.Last();
            int radius=forest==null || quarry==null || local==null?416:930;
            var destination=Wrap(home.Position+Vector2.FromAngle((now/18%16)*Mathf.Tau/16)*radius);
            ApplyOrder(seat,"move",0,0,destination,0,new[]{_workers.IndexOf(scout)});
            idle.Remove(scout);
        }
        // Fulfil persistent jobs first. Resetting an order every time a worker
        // is waiting in a queue would give it no chance of ever reaching the face.
        var work=tasks.OrderByDescending(t=>t.Priority).Take(idle.Count).ToList();
        for(int i=work.Count-1;i>=0;i--)
        {
            var task=work[i];
            var match=idle.FirstOrDefault(w=>w.Source==task.Source && w.Destination==task.Target);
            if(match==null) continue;
            idle.Remove(match);
            work.RemoveAt(i);
        }
        foreach(var task in work)
        {
            var worker=idle.MinBy(w=>GapSquared(w.Position,task.Source.Position));
            if(worker==null) break;
            idle.Remove(worker);
            ApplyOrder(seat,"order",_sites.IndexOf(task.Source),_sites.IndexOf(task.Target),Vector2.Zero,0,new[]{_workers.IndexOf(worker)});
        }
        foreach(var worker in idle)
            if(worker.Destination!=null) { ResetOrders(worker);worker.Status="Без приказа"; }
    }
}
