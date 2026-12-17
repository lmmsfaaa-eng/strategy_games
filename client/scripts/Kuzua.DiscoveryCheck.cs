using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private void VerifyPeoples()
    {
        static SavedGame Clone(SavedGame save) => JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(save))!;
        foreach (var race in Enum.GetValues<Race>())
        {
            OpenFrontMenu();
            _playLocal.EmitSignal(Button.SignalName.Pressed);
            _raceCards[(int)race].EmitSignal(Button.SignalName.Pressed);
            Require(_raceScreen != null && _chosenRace==race && _startLocal.Text.Contains(Peoples[(int)race].Name)
                && _raceMarks.Count(m=>m.Text.Length>0)==1 && !CameraAvailable, $"{race} selectable");
            _chosenMap = MapKind.Valley;
            _localStarted = false; // This test starts an independent party per card.
            _startLocal.EmitSignal(Button.SignalName.Pressed);
            var people=PeopleOf(1);
            var type=people.Landmark;
            Require(_map==MapKind.Valley && _hud.Visible && _raceScreen==null && RaceOf(1)==race &&
                BuildableSites.Single(IsLandmark)==type && _workers.Count==6,$"{race} local start");
            var scout=new Worker(new Vector2(0,0)){Job=UnitJob.Scout};
            Require(UnitVision(scout)==(race==Race.Elves?370:290) && UnitVision(_workers[0])==125,
                $"{race} sight");
            _sites.Add(new Site(SiteType.Workshop,new Vector2(622,530)));
            var farm = new Site(SiteType.Farm,new Vector2(442,500));
            _sites.Add(farm);
            Require(CapacityFor(1)==(race==Race.Pigfolk?16:14),$"{race} farm capacity");
            OpenCatalog(false);
            Require(_choices.ContainsKey((int)type) && !_choices[(int)type].Disabled &&
                Peoples.Where(p=>p!=people).All(p=>!_choices.ContainsKey((int)p.Landmark)), $"{race} construction menu");
            CloseCatalog();
            var buildAt=(from x in Enumerable.Range(1,30)
                         from y in Enumerable.Range(1,20)
                         let p = new Vector2(x*32,y*32)
                         where VisibleGround(p) && PlacementIssue(p,true,type)==null
                         orderby GapSquared(_warehouse.Position,p)
                         select p).First();
            int start=_sites.Count;
            foreach (var other in Peoples.Where(p=>p!=people))
                ApplyOrder(1,"build",(int)other.Landmark,0,buildAt,0,new[]{0});
            Require(_sites.Count==start,$"{race} server rejects foreign landmarks");
            ApplyOrder(1,"build",(int)type,0,buildAt,0,new[]{0});
            Require(_sites.Count==start+1 && _sites[^1].Type==type && LandmarkIssue(1,type)!=null,
                $"{race} unique construction site");
            var site=_sites[^1];
            foreach(var need in ConstructionMaterials(type)) site.Stock[need.Good]=need.Count;
            PrepareRoutes();
            _workers[0].Position=WorkPoint(site,0);
            for (int i=0;i<40;i++) TickWorker(_workers[0],0,.1);
            Require(site.Ready == (race==Race.Orcs), $"{race} construction at 4s");
            for (int i=0;i<11;i++) TickWorker(_workers[0],0,.1);
            Require(site.Ready && StockSummary(site).Contains(people.Effect) && LandmarkIssue(1,type)!=null,
                $"{race} active and not stackable");
            var worker=_workers[1];
            var bench=_sites.First(s=>s.Type==SiteType.Workshop);
            _warehouse.Stock[0]=20;
            ApplyOrder(1,"order",0,_sites.IndexOf(bench),Vector2.Zero,0,new[]{1});
            worker.Position=WorkPoint(_warehouse,1);
            for(int i=0;i<4;i++) TickWorker(worker,1,.1);
            Require(worker.Amount==(race==Race.Pigfolk?6:4),$"{race} measured haul");
            ResetOrders(worker);
            worker.Amount=0; worker.Cargo=-1;
            var forest=_sites[1];
            double normal = GatherSeconds(forest,2);
            Require(Math.Abs(normal/GatherSeconds(forest,1)-(race==Race.Elves?1.25:1))<.00001 &&
                SiteVision(site)==(race==Race.Elves?385:160),$"{race} wood and watch");
            ApplyOrder(1,"order",1,0,Vector2.Zero,0,new[]{1});
            worker.Position=WorkPoint(forest,1);
            for(int i=0;i<50 && worker.Amount==0;i++) TickWorker(worker,1,.1);
            Require(worker.Amount==1,$"{race} extraction stays single");
            ResetOrders(worker);
            var shop=new Site(SiteType.Foundry,new Vector2(639,331));
            _sites.Add(shop);
            foreach (var need in Recipes[shop.Type].Input) shop.Stock[need.Good]=need.Count;
            for (int i=0;i<128;i++) Simulate(.1);
            Require(shop.Stock[(int)GoodsId.Steel]==(race==Race.Orcs?1:0),$"{race} measured smelting");
            var save=Clone(CaptureParty());
            RestoreParty(save);
            Require(RaceOf(1)==race && HasLandmark(1,type) && !HasLandmark(2,type),$"{race} persisted, owner bound");
            var invalid=Clone(save);
            invalid.Races![0]=(Race)(((int)race+1)%3);
            bool blocked=false;
            try { RestoreParty(invalid); } catch (InvalidDataException) { blocked=true; }
            Require(blocked && RaceOf(1)==race, $"{race} inconsistent save rejected");
            _sites[start].Ready=false;
            _sites[start].Wear=Strength(type);
            Require(!HasLandmark(1,type) && MetalRate(1,SiteType.Foundry)==1 && HaulLimit(1)==4 &&
                GatherSeconds(_sites[1],1)==normal && LandmarkIssue(1,type)!=null,$"{race} ruins disable bonuses");
        }
    }

    private void VerifyFogMemory()
    {
        var scout=_workers[0];
        scout.Job=UnitJob.Scout;
        scout.Health=Units[UnitJob.Scout].Health;
        var first=scout.Position;
        var far=new Vector2(1760,540);
        var forest = new Site(SiteType.Forest,far) {Owner=0,Remaining=70};
        var gate = new Site(SiteType.Gate,far+new Vector2(0,120)) {Owner=2,Open=true,Wear=7};
        var store = new Site(SiteType.Warehouse,far+new Vector2(-130,0)) {Owner=2,Tier=2,Yard=1};
        int start=_sites.Count;
        _sites.AddRange(new[]{forest,gate,store});
        store.Stock[0]=10;
        var enemy=new Worker(gate.Position){Owner=2};
        _workers.Add(enemy);
        _focus=far;
        void Refresh() { UpdateSight(.11); UpdateScene(0); UpdateFog(); }
        Refresh();
        Require(!Explored(far) && !VisibleGround(far) && SiteUnder(far)==null && !_siteModels.ContainsKey(gate) &&
            !VisibleToLocal(enemy) && SiteIntel(1,start+2)==null && _minimapFog!=null,"opaque unknown terrain and masked units");
        scout.Position=far;
        Refresh();
        int model=_siteModels[gate].Look;
        Require(Explored(far) && VisibleGround(far) && VisibleToLocal(enemy) && SiteIntel(1,start+2) is
            {Knowledge:SiteKnowledge.Seen, GoodsMask:1, Stock.Length:0}, "scout reveals buildings and types, no private amount");
        scout.Position=first;
        Refresh();
        gate.Open=false; gate.Wear=36;
        forest.Remaining=0;
        store.Tier=3; store.Yard=2; store.Stock[0]=0; store.Stock[1]=7;
        Refresh();
        _selectedSite=gate;
        UpdateCommands(0);
        Require(Explored(far) && !VisibleGround(far) && !VisibleToLocal(enemy) && !KnownDepleted(forest) &&
            KnownSite(gate).Open && KnownSite(gate).Wear==7 && KnownSite(store).Tier==2 && _siteModels[gate].Look==model &&
            _selectionDetails.Text.Contains("открыты") && SiteIntel(1,start+2) is
                {Knowledge:SiteKnowledge.Remembered, Tier:2, Yard:1, GoodsMask:1} &&
            _fogPixels!.Contains((byte)128), "memory freezes models, inspection, cargo mask and minimap");
        var save=CaptureParty();
        RestoreParty(save);
        _focus=far;
        Refresh();
        Require(KnownSite(_sites[start]).Remaining==70 && KnownSite(_sites[start+1]).Open &&
            KnownSite(_sites[start+2]).Tier==2 && !VisibleGround(far), "unseen changes stay hidden after reload");
        _workers[0].Position=far;
        Refresh();
        Require(KnownDepleted(_sites[start]) && !KnownSite(_sites[start+1]).Open &&
            _siteModels[_sites[start+1]].Look!=model && SiteIntel(1,start+2) is
                {Knowledge:SiteKnowledge.Seen, Tier:3, Yard:2, GoodsMask:2}, "reconnaissance updates the whole area");
        _workers[0].Position=new Vector2(10,10);
        Refresh();
        var across=MapSize-new Vector2(20,20);
        Require(Explored(across) && VisibleGround(across),"sight crosses both map seams");
    }

    private static void VerifyWorldPackets()
    {
        var inbox=new FrameInbox();
        var body=new byte[PartSize]; body[17]=123;
        byte[] end={7,5,1};
        byte[]? Part(long id,int index) => inbox.Add(id,index,2,index==0?body:end);
        Require(Part(2,1)==null && Part(2,1)==null && Part(1,0)==null && Part(2,0) is { } done &&
            done.Length==PartSize+3 && done[17]==123 && done[^1]==1, "reordered pieces and duplicate suppression");
        Require(Part(1,1)==null && Part(2,0)==null && Part(3,1)==null && Part(4,1)==null && Part(5,1)==null &&
            Part(3,0)==null && Part(5,0)!=null && Part(4,0)==null, "dropped fragments cannot roll back time");
        inbox.Reset();
        Require(inbox.Add(1,0,2,end)==null && inbox.Add(1,1,1,end)==null && inbox.Add(1,0,1,end)==end,
            "new session and invalid lengths");
    }
}
