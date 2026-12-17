using System;
using System.IO;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    // Only the optional offline scenario owns these seats. Its clock advances
    // on simulation ticks, so pausing and reloading cannot reroll a decision.
    private static readonly string[] NeighborNames = { "Ваша держава","Липовый Яр","Каменный Брод","Вольные реки","Серый Порт" };
    private sealed record Delegation(int NextTrip,int Turn=0,int LastVote=0,int LastComponent=0);
    private sealed record NeighborWorld(double Clock, Delegation[] Players, int WinnerMask=0, int WonAt=0,
        int FirstTown=0, int TownAt=0);
    private NeighborWorld? _neighbors;

    private static NeighborWorld? CopyNeighbors(NeighborWorld? world) =>
        world==null ? null : world with { Players=(Delegation[])world.Players.Clone() };

    private static void ValidateNeighbors(SavedGame save)
    {
        if(save.Neighbors is not { } n) return;
        if(save.Map!=MapKind.Atlas || save.Seats.Count!=0 || save.Summit==null ||
            !double.IsFinite(n.Clock) || n.Clock is <0 or >1_000_000_000 ||
            n.WinnerMask is <0 or >31 || n.FirstTown is <0 or >31 || n.TownAt<0 || n.TownAt>n.Clock+1 || n.WonAt<0 || n.WonAt>n.Clock+1 ||
            n.Players is not { Length:5 } || n.Players.Any(p=>p==null || p.Turn is <0 or >100_000_000 ||
                p.NextTrip<0 || p.LastVote<0 || p.LastComponent<0 || p.LastComponent>n.Clock+1) ||
            Enumerable.Range(1,5).Any(seat=>!save.Sites.Any(s=>s.Type==SiteType.Warehouse && s.Owner==seat)))
            throw new InvalidDataException("Повреждены данные соседних держав");
    }

    private void StartNeighbors()
    {
        for(int i=2;i<=5;i++)
        {
            _races[i-1]=i switch { 2=>Race.Elves, 3=>Race.Orcs, _=>Race.Pigfolk };
            AddBase(i);
        }
        BalanceOpening();
        _neighbors=new NeighborWorld(0,Enumerable.Range(1,5).Select(i=>new Delegation(85+i*4)).ToArray());
        StartCouncil();
    }

    private int RouteCount(long seat) => _links.Count(l=>l.Includes(seat) && l.Level>0);

    private string ScenarioStatus()
    {
        if (_neighbors is not { } world || _peer!=null) return "";
        if(world.WinnerMask!=0)
        {
            var names=string.Join(", ",Nations(world.WinnerMask).Select(PartyName));
            return (Member(world.WinnerMask,1)?"Победа! ":"Гонка завершена. ")+names+$" · {Minutes(world.WonAt)}. Можно продолжать игру.";
        }
        var home=_sites.Where(s=>s.Owner==1 && s.Ready && s.Type==SiteType.Warehouse).MaxBy(s=>s.Tier);
        string development=home==null?"Восстановите склад":home.UpgradeLeft>0?$"База растёт · {Minutes(home.UpgradeLeft)}":
            home.Tier==3?"Столица готова":home.Tier==2?$"До столицы · детали {home.Stock[(int)GoodsId.MachineParts]}/{CapitalParts} · кирпичи {home.Stock[(int)GoodsId.Bricks]}/18 · камень {home.Stock[1]}/16":
            $"До города · кирпичи {home.Stock[(int)GoodsId.Bricks]}/16";
        return $"{development}    ·    Торговые пути {Math.Min(RouteCount(1),3)}/3    ·    {Minutes(world.Clock)}";
    }

    private void TickNeighbors(double dt)
    {
        if(_neighbors is not { } world || _peer!=null) return;
        int previous=(int)(world.Clock+.000001);
        world=world with {Clock=world.Clock+dt};
        _neighbors=world;
        int now=(int)(world.Clock+.000001);
        if(previous==now) return;
        for(int seat=1;seat<=5;seat++)
        {
            if(!IsComputer(seat)) continue;
            var store=_sites.FirstOrDefault(s=>s.Owner==seat && s.Ready && s.Type==SiteType.Warehouse);
            if(store==null) continue;
            if((now+seat)%3==0 || now==1) ManageTown(seat,store,now);
            var plan=world.Players[seat-1];
            plan=NeighborVote(seat,plan);
            if(HasMarket(seat)) plan=NeighborTrade(seat,plan,store,now);
            world.Players[seat-1]=plan;
        }
        if(world.WinnerMask!=0) return;
        int won=0, early=0;
        for(int seat=1;seat<=5;seat++)
        {
            if(BaseStage(seat)>=2 && RouteCount(seat)>=2) early|=SeatBit(seat);
            if(BaseStage(seat)>=3 && RouteCount(seat)>=3) won|=SeatBit(seat);
        }
        if(world.FirstTown==0 && early!=0)
        {
            world=world with { FirstTown=early,TownAt=now };
            _neighbors=world;
            NotifyShipment(1,"Город и два пути · "+string.Join(", ",Nations(early).Select(PartyName))+
                ". Гонка за столицу продолжается.",Cue.Done);
        }
        if(won==0) return;
        _neighbors=world with {WinnerMask=won,WonAt=now};
        NotifyShipment(1,ScenarioStatus(),Cue.Done);
    }

    private Delegation NeighborVote(int seat,Delegation plan)
    {
        if(_council is not {Voting:true} c || !Member(c.Members,seat) || plan.LastVote>=c.Round ||
            Charter.VoteSeconds-c.Left<25+seat*6) return plan;
        int preference=Strategy(seat).ProjectBias;
        Project preferred=preference switch
        {
            1=>Project.Road, 2=>Project.Guild,
            _=>c.Round==1 || _shipments.Count(s=>s.Owner==seat && !s.Returning)>=2 ? Project.Road:Project.Guild
        };
        if(ContributionStore(seat,preferred)<0)
        {
            if(c.Left>10) return plan;
            preferred=preferred==Project.Guild ? Project.Road:Project.Guild;
            if(ContributionStore(seat,preferred)<0) return plan;
        }
        Vote(seat,c.Round,preferred);
        return plan with {LastVote=c.Round};
    }

    private static readonly SiteType[] EarlyTown = {SiteType.Market,SiteType.Workshop,SiteType.Kiln,SiteType.Brickworks};

    private Vector2? TownPlot(int seat, Site store, SiteType type)
    {
        // An attractive first spot can block both follow-up shops in a narrow
        // valley. Find room for the whole remaining chain before taking it.
        int plots=EarlyTown.Count(t=>!_sites.Any(s=>s.Owner==seat && s.Type==t));
        int area=_areas[CellOf(Access(store.Position))];
        var options=new System.Collections.Generic.List<Vector2>();
        var chosen=new Vector2[plots];
        bool Search(int offset,int n)
        {
            if(n>=plots) return true;
            for(int i=offset;i<=options.Count-(plots-n);i++)
            {
                bool clear=true;
                for(int j=0;j<n;j++)
                    if(GapSquared(chosen[j],options[i])<109*109) {clear=false;break;}
                if(!clear) continue;
                chosen[n]=options[i];
                if(Search(i+1,n+1)) return true;
            }
            return false;
        }
        foreach(float radius in new[]{138f,117f,164f,192f,206f,225f,258f,295f,322f})
        {
            for(int i=0;i<48;i++)
            {
                var point=Wrap(store.Position+Vector2.FromAngle((i*13+seat*6)*Mathf.Tau/48)*radius);
                if(_sites.Any(s=>!(s.Type==SiteType.Forest && s.Remaining==0) && GapSquared(s.Position,point)<106*106)) continue;
                if(!Observes(seat,point) || PlacementIssue(point,true,type)!=null) continue;
                if(area==_areas[CellOf(Access(point))]) options.Add(point);
            }
            if(Search(0,0)) return chosen[0];
        }
        return options.Count>0 ? options[0]:null;
    }

    private void ManageTown(int seat,Site store,int now)
    {
        var people=_workers.Where(w=>w.Owner==seat && w.Job==UnitJob.Laborer && !w.Aboard && w.Health>0).ToArray();
        if(people.Length==0) return;
        if(store.Tier>=2)
        {
            ManageIndustry(seat,store,now,people);
            return;
        }
        Site? Shop(SiteType type)=>_sites.FirstOrDefault(s=>s.Owner==seat && s.Type==type);
        Site? Vein(SiteType type)=>_sites.Where(s=>s.Type==type && s.Remaining>0 &&
                GapSquared(s.Position,store.Position)<335*335 && Observes(seat,s.Position))
            .MinBy(s=>GapSquared(s.Position,store.Position));
        var wood=Vein(SiteType.Forest);
        var stone=Vein(SiteType.Quarry);
        var mill=Shop(SiteType.Workshop);
        var kiln=Shop(SiteType.Kiln);
        var bricks=Shop(SiteType.Brickworks);
        if(UpgradeIssue(store)==null) Advance(seat,_sites.IndexOf(store));
        int freeLogs=FreeStock(store,(int)GoodsId.Logs);
        int freeStone=FreeStock(store,(int)GoodsId.Stone);
        int freeBoards=FreeStock(store,(int)GoodsId.Boards);
        if(mill is {Ready:true} && freeLogs>=10 && people.Length<8 && store.Recruits.Count==0 &&
            store.UpgradeLeft<=0 && FreeStock(store,(int)GoodsId.Bricks)<16)
            Train(seat,(int)UnitJob.Laborer,_sites.IndexOf(store));

        // Re-use normal orders, including prerequisites and hand delivery.
        // Never discard cargo or restart a job that is already in progress.
        void Route(int slot,Site? source,Site? target)
        {
            if(slot>=people.Length) return;
            var worker=people[slot];
            if(worker.DefenceLeft>0 || worker.Enemy!=null) return;
            if(worker.Amount>0)
            {
                if(worker.Destination==null || worker.Status=="Получатель заполнен" && worker.Destination!=store)
                    ApplyOrder(seat,"unload",-1,0,Vector2.Zero,0,new[]{_workers.IndexOf(worker)});
                return;
            }
            if(worker.Source==source && worker.Destination==target) return;
            if(source==null || target==null)
            {
                if(worker.Destination!=null) { ResetOrders(worker); worker.Status="Без приказа"; }
                return;
            }
            ApplyOrder(seat,"order",_sites.IndexOf(source),_sites.IndexOf(target),Vector2.Zero,0,new[]{_workers.IndexOf(worker)});
        }
        Site? construction=null;
        foreach(var type in EarlyTown)
        {
            var existing=Shop(type);
            if(existing is {Ready:true}) continue;
            if(existing==null && MissingBuilding(seat,type)==null && TownPlot(seat,store,type) is { } point)
            {
                ApplyOrder(seat,"build",(int)type,0,point,0,Array.Empty<int>());
                existing=Shop(type);
            }
            construction=existing;
            break;
        }
        int woodLimit=Strategy(seat).Logs;
        int stoneLimit=Strategy(seat).Stone;
        Route(0,freeLogs<woodLimit ? wood:null,store);
        Route(1,freeStone<stoneLimit ? stone:null,store);
        if(bricks is not {Ready:true} || kiln is not {Ready:true})
        {
            Route(2,freeBoards<16?wood:null,mill is {Ready:true}?mill:store);
            Route(3,mill is {Ready:true}?mill:stone,store);
            Route(4,construction!=null?store:freeLogs<woodLimit?wood:null,construction??store);
            Route(5,kiln is {Ready:true}?wood:freeStone<stoneLimit?stone:null,kiln is {Ready:true}?kiln:store);
            Route(6,freeLogs<woodLimit?wood:null,store);
            Route(7,freeStone<stoneLimit?stone:null,store);
            return;
        }
        Route(2,store,kiln);
        Route(3,kiln,bricks);
        Route(4,store,bricks);
        Route(5,bricks,store);
        bool saw=freeBoards<6 && freeLogs>5 && now%90<45;
        Route(6,saw && freeBoards<14 ? wood:freeLogs<woodLimit?wood:null,saw && freeBoards<14 ? mill:store);
        Route(7,mill!=null && mill.Stock[(int)GoodsId.Boards]>0 ? mill:freeStone<stoneLimit?stone:null,store);
    }
}
