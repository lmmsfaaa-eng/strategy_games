using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private void SetupDiplomacyCaptures()
    {
        var args=OS.GetCmdlineUserArgs();
        if(args.FirstOrDefault(s=>s.StartsWith("--capture-size=",StringComparison.Ordinal)) is { } size &&
            args.Any(s=>s.StartsWith("--capture-",StringComparison.Ordinal) && s!=size) &&
            size[15..].Split('x') is [var w,var h] && int.TryParse(w,out int x) && int.TryParse(h,out int y)
            && x is >=800 and <=3840 && y is >=450 and <=2160)
        {
            GetWindow().Mode=Window.ModeEnum.Windowed;
            GetWindow().Size=new Vector2I(x,y);
        }
        bool finished=args.Contains("--capture-result");
        if(!finished && !args.Contains("--capture-council")) return;
        _chosenCouncil=true;
        StartLocalGame();
        foreach(var warehouse in _sites.Where(s=>s.Type==SiteType.Warehouse))
        {
            warehouse.Stock[1]=10;
            warehouse.Stock[2]=8;
        }
        TickCouncil(Charter.FirstBallotSeconds);
        for(int i=1;i<=5;i++)
            Vote(i,1,i==2?Project.Guild:i==4?Project.None:Project.Road);
        if(finished) TickCouncil(Charter.VoteSeconds);
        RegisterDelivery(new Shipment(1,0,1,8,0,0,Origin:0,Partner:3));
        RegisterDelivery(new Shipment(3,0,2,4,0,0,Origin:0,Partner:1));
        RegisterDelivery(new Shipment(4,0,0,5,0,0,Origin:0,Partner:1));
        OpenCouncil();
        GetTree().CreateTimer(1.5).Timeout+=()=>CaptureScreen(finished?"Kuzua-result.png":"Kuzua-council.png");
    }

    private void VerifyCouncil()
    {
        AddBase(2);
        StartCouncil();
        Require(_council==null,"no vote below three seats");
        for(int i=3;i<=5;i++) AddBase(i);
        StartCouncil();
        foreach(var depot in _sites.Where(s=>s.Type==SiteType.Warehouse))
        {
            depot.Stock[1]=Charter.RoadStone;
            depot.Stock[2]=8;
        }
        Require(_council is { Voting:false } && Majority(_council.Members)==3 &&
            Majority(7)==2 && Majority(15)==3 && Majority(63)==4,"strict majority for 3–6");
        TickCouncil(Charter.FirstBallotSeconds);
        void Choose(int seat,Project id) =>
            ApplyOrder(seat,"contribute",_council!.Round,(int)id,Vector2.Zero,0,Array.Empty<int>());
        Choose(1,Project.Road);
        Choose(2,Project.Guild);
        Choose(3,Project.Road);
        Choose(4,Project.Road);
        Choose(6,Project.Road);
        Vote(1,0,Project.None);
        Vote(1,1,(Project)999);
        var view=CouncilView(2)!;
        Require(view.Votes[0]==new Ballot() && view.Votes[1].Funded==Project.Guild &&
            view.Votes[5]==new Ballot() && _council!.Votes[0].Funded==Project.Road,"private ballots, stale vote and invalid seat rejected");
        Require(_warehouse.Stock[1]==Charter.RoadStone && FreeStock(_warehouse,1)==0,"reserved stock stays visible");
        InfrastructureOrder(1,"expandYard",0,Vector2.Zero);
        Require(_warehouse.Yard==0,"no double spending on construction");
        Choose(1,Project.Guild);
        Require(FreeStock(_warehouse,1)==Charter.RoadStone && FreeStock(_warehouse,2)==8-Charter.GuildBoards,"switch releases first deposit");
        Choose(1,Project.None);
        Require(FreeStock(_warehouse,2)==8,"withdrawal");
        Choose(1,Project.Road);
        var initial=JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!;
        var invalid=initial.Summit! with { Votes=(Ballot[])initial.Summit!.Votes.Clone() };
        invalid.Votes[0]=new Ballot(Project.Road,99_999);
        bool rejected=false;
        try { RestoreParty(initial with { Summit=invalid }); } catch(InvalidDataException) {rejected=true;}
        Require(rejected,"invalid deposit rejected");
        ReleaseContribution(_warehouse);
        Require(FreeStock(_warehouse,1)==Charter.RoadStone && _council!.Votes[0]==new Ballot(),"destroyed depot releases vote");
        RestoreParty(initial);
        Require(FreeStock(_warehouse,1)==0 && _council!.Voting,"private vote restored from disk format");
        OpenCouncil();
        Require(_councilSheet!=null && !CameraAvailable,"modal isolates input");
        TickCouncil(Charter.VoteSeconds);
        UpdateCouncilUi(1);
        CloseCouncil();
        var result=CouncilView(5)!.Result!;
        Require(result.Winner==Project.Road && result.Votes[0]==new Ballot(Project.Road) &&
            result.Votes.All(v=>v.Store<0) && _warehouse.Stock[1]==0 && _sites.First(s=>s.Owner==2 && s.Type==SiteType.Warehouse).Stock[2]==8,
            "contributions disclosed at deadline, only winners pay");
        var cart=new Shipment(1,1,0,4,0,0,Origin:0,Partner:2);
        Require(ProjectPercent(Project.Road,1)==Charter.RoadSponsor && ProjectPercent(Project.Road,2)==Charter.RoadPublic &&
            Math.Abs(CartSpeed(cart,Array.Empty<Worker>())-CaravanSpeed*(1+Charter.RoadSponsor*.01f))<.001,"road changes simulation speed");
        TickCouncil(Charter.TermSeconds);
        Require(ProjectPercent(Project.Road,1)==0,"effect expires at new round");
        Choose(1,Project.Road);
        Require(_council!.Votes[0].Funded==Project.None,"no unsecured vote");
        foreach(int voter in new[]{1,2}) Choose(voter,Project.Guild);
        Choose(5,Project.Road);
        TickCouncil(Charter.VoteSeconds);
        Require(_council!.Result!.Winner==Project.None && FreeStock(_warehouse,2)==8 &&
            _sites.Single(s=>s.Owner==5 && s.Type==SiteType.Warehouse).Stock[1]==Charter.RoadStone,"split vote refunds all");
        TickCouncil(Charter.TermSeconds);
        foreach(int voter in new[]{1,3,5}) Choose(voter,Project.Guild);
        TickCouncil(Charter.VoteSeconds);
        var mill=new Site(SiteType.Workshop,new Vector2(600,240));
        _sites.Add(mill);
        mill.Stock[0]=4;
        Simulate(1);
        Require(_council!.Result!.Winner==Project.Guild && Math.Abs(mill.Progress-1-Charter.GuildSponsor*.01)<.0001 &&
            ProjectPercent(Project.Guild,2)==Charter.GuildPublic,"factory tick applies guild");
        RestoreParty(CaptureParty());
        Require(ProjectPercent(Project.Guild,1)==Charter.GuildSponsor,"active bonus survives reloading");
    }

    private void VerifyRelations()
    {
        AddBase(2);
        AddBase(3);
        _sites.Add(new Site(SiteType.Market,new Vector2(435,240)));
        _sites.Add(new Site(SiteType.Market,new Vector2(995,310)){Owner=2});
        int second=_sites.FindIndex(s=>s.Type==SiteType.Warehouse && s.Owner==2);
        _warehouse.Stock[0]=55;
        _sites[second].Stock[1]=55;
        void SendGoods(int seat,int good,int amount)
        {
            ApplyOrder(seat,"dispatch",seat==1?0:second,seat==1?second:0,Vector2.Zero,0,SingleLoad(good,amount));
            Require(_shipments.Count==1,"dispatched exactly one cart");
        }
        int Run(bool untilTurn=false)
        {
            int ticks=0;
            while(_shipments.Count>0 && (!untilTurn || !_shipments.Single().Returning) && ticks++<1800) Simulate(.1);
            if(ticks>=1800) throw new InvalidOperationException("caravan timeout");
            return ticks;
        }
        int min=Charter.MinBasket;
        SendGoods(1,0,min);
        int first=Run();
        SendGoods(2,0,min);
        Run();
        Require(RouteBoost(1,2)==0 && RouteProgress(Link(1,2),1)==(0,0),"circulating logs cannot level a route");
        SendGoods(1,0,min);
        Run();
        SendGoods(2,1,min);
        Require(RouteBoost(1,2)==0,"nothing credited before arrival");
        Run(true);
        Require(_shipments.Single().Amount==0 && RouteBoost(2,1)==Charter.RouteStep,"independent deliveries level both directions");
        RestoreParty(JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!);
        Run();
        SendGoods(1,0,min);
        int secondTrip=Run();
        SendGoods(2,1,min);
        Run();
        SendGoods(1,0,min);
        int third=Run();
        Require(RouteBoost(2,1)==Charter.RouteStep*Charter.RouteMax && first>secondTrip && secondTrip>third,
            $"real round trips {first*.1:0.0} / {secondTrip*.1:0.0} / {third*.1:0.0} s, capped");
        Require(LinkView(3).Length==0 && RouteBoost(1,3)==0 && Link(1,2).Sent(1)==4,"private delivered history");
        SendGoods(1,0,4);
        var robber=_workers.First(w=>w.Owner==3);
        robber.Position=PositionOf(_shipments.Single());
        _raidTargets.Add((robber,_shipments.Single()));
        TickCaravans(.01);
        Require(_shipments.Count==0 && robber.Amount==4 && Link(1,2).Raids==1 &&
            Link(1,2).Sent(1)==4 && Link(1,2).Level==Charter.RouteMax,"ambush cannot create a delivery");
        RestoreParty(CaptureParty());
        Require(Link(1,2).Delivered(2)[1]==2*min && Link(1,2).Delivered(1)[0]==4*min,"ledger round trip");
    }

    private void VerifyNeighbors()
    {
        string? layout=OS.GetCmdlineUserArgs().FirstOrDefault(arg=>arg.StartsWith("--neighbors-seed=",StringComparison.Ordinal));
        if(layout!=null && int.TryParse(layout.Split('=')[1],out int seed))
        {
            _sites.RemoveRange(4,_sites.Count-4);
            AddIndustrialDeposits(seed);
            _freshWorld=CaptureParty();
            GD.Print($"Layout {seed}");
        }
        _playLocal.EmitSignal(Button.SignalName.Pressed);
        _modePicker.EmitSignal(OptionButton.SignalName.ItemSelected,1);
        _startLocal.EmitSignal(Button.SignalName.Pressed);
        Require(_chosenCouncil && _council?.Members==31 && _neighbors!=null &&
            _workers.Count==30 && _sites.Where(s=>s.Type==SiteType.Warehouse).All(s=>s.Stock.Sum()==11),
            "five identical starts via local scenario picker");
        var before=CaptureParty();
        for(int step=0;step<10;step++) Simulate(.1);
        GD.Print($"Starts: tasks={_workers.Count(w=>w.Owner!=1 && w.Destination!=null)} markets={_sites.Count(s=>s.Type==SiteType.Market && !s.Ready)} stocks={string.Join(",",_sites.Where(s=>s.Type==SiteType.Warehouse).Select(s=>s.Stock.Sum()))}");
        foreach(var home in _sites.Where(s=>s.Type==SiteType.Warehouse && s.Owner>1 && !_sites.Any(m=>m.Owner==s.Owner && m.Type==SiteType.Market)))
        {
            GD.Print($"No plot seat={home.Owner}, area={_areas[CellOf(Access(home.Position))]}");
            var points=from r in new[]{112,130,160,180,200,225,270,300} from d in Enumerable.Range(0,48)
                select Wrap(home.Position+Vector2.FromAngle(d*Mathf.Tau/48)*r);
            foreach(var group in points.GroupBy(p=>PlacementIssue(p,true,SiteType.Market)??"clear")) GD.Print($"  {group.Key}={group.Count()}");
            foreach(var near in _sites.Where(s=>Gap(s.Position,home.Position)<280)) GD.Print($"  {near.Type} {near.Position-home.Position}");
        }
        Require(_workers.Count(w=>w.Owner!=1 && w.Destination!=null)>=16 &&
            _sites.Count(s=>s.Type==SiteType.Market && !s.Ready)==4 && !HasMarket(1) &&
            _sites.Where(s=>s.Type==SiteType.Warehouse).All(s=>s.Stock.Sum()==11),"orders without free materials");
        RestoreParty(before);
        bool sawCart=false, passed=false, restored=false;
        int[] firstTown=new int[6];
        int[] firstTrade=new int[6];
        int[] firstMarket=new int[6];
        int[] firstPath=new int[6];
        for(int t=1;t<=14000;t++)
        {
            Simulate(.1);
            sawCart|=_shipments.Any(cart=>BetweenNations(cart) && cart.Amount>0);
            passed|=_council!.Result is {Winner:not Project.None};
            if(t==2020)
            {
                var current=CopyNeighbors(_neighbors)!;
                var parties=CaptureParty().Summit!;
                var copy=JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!;
                Simulate(2);
                RestoreParty(copy);
                restored=_neighbors!.WinnerMask==0 && _neighbors.Players.SequenceEqual(current.Players) &&
                    _neighbors.Clock==current.Clock && _council!.Votes.SequenceEqual(parties.Votes);
            }
            if(t%10!=0) continue;
            for(int i=2;i<=5;i++)
            {
                if(firstMarket[i]==0 && HasMarket(i)) firstMarket[i]=t/10;
                if(firstTown[i]==0 && BaseStage(i)>=2) firstTown[i]=t/10;
                if(firstTrade[i]==0 && RouteCount(i)>0) firstTrade[i]=t/10;
                if(firstPath[i]==0 && RouteCount(i)>=2) firstPath[i]=t/10;
            }
            if(t%1800==0) GD.Print($"At {t/10}s · links={_links.Sum(l=>l.Trips)} carts={_shipments.Count} decisions={_council.Round} cities={firstTown.Count(town=>town!=0)}");
            if(_neighbors!.FirstTown>0 && firstTown.Skip(2).All(town=>town!=0)) break;
        }
        foreach(int seat in Enumerable.Range(2,4))
        {
            GD.Print($"{seat} market={firstMarket[seat]} first={firstTrade[seat]} second={firstPath[seat]} city={firstTown[seat]}");
            if(firstTown[seat]>0 && firstPath[seat]>0) continue;
            foreach(var s in _sites.Where(s=>s.Owner==seat)) GD.Print($"  {s.Type} ready={s.Ready} {ListGoods(s.Stock)}");
            foreach(var w in _workers.Where(w=>w.Owner==seat)) GD.Print($"  {w.Source?.Type}→{w.Destination?.Type} {w.Status} {w.Position}");
        }
        GD.Print($"Scenario: time={_neighbors!.TownAt} mask={_neighbors.FirstTown} shipments={_links.Sum(l=>l.Trips)}");
        Require(restored && _warehouse.Stock.Sum()==11 && _sites.Count(s=>s.Owner==1)==1,"human seat untouched, reload in voting period");
        Require(sawCart && _links.Sum(l=>l.Trips)>=3 && passed,"NPCs negotiated, delivered and coordinated a project");
        Require(_neighbors.FirstTown>0 && firstTown.Count(t=>t>0)==4,"four functioning industrial bases, first milestone");
        var final=CaptureParty();
        RestoreParty(_freshWorld);
        Require(_neighbors==null && _council==null && _links.Count==0,"return to solo sandbox has no AI");
        RestoreParty(final);
        Require(_neighbors!.FirstTown==final.Neighbors!.FirstTown && _links.Count>0,"saved outcome preserved");
    }
}
