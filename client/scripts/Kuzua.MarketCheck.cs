using Godot;
using System;
using System.Linq;
using System.Text.Json;

namespace IH.Client;

public partial class Kuzua
{
    private static bool BadMarket(SavedGame save)
    {
        bool Store(int i)=>i>=0 && i<save.Sites.Length && save.Sites[i].Type==SiteType.Warehouse;
        foreach(var s in save.Shipments)
        {
            if(s.Origin<0)
            {
                if(s.Processing || s.Returning || s.Load!=null || s.Partner!=0) return true;
                continue;
            }
            if(s.Home>=0 || !Store(s.Origin) || !Store(s.Target) || s.Partner is <1 or >LobbyCapacity ||
                s.Owner!=save.Sites[s.Origin].Owner ||
                (s.Load!=null && (!ValidLoad(s.Load) || s.Load[s.Good]!=s.Amount || s.Amount==0 && s.Load.Any(n=>n>0))) ||
                (s.Processing && (s.Returning || s.Amount!=0 || s.Partner==s.Owner)) ||
                (s.Returning ? s.Target!=s.Origin : s.Partner!=save.Sites[s.Target].Owner || s.Origin==s.Target) ||
                (s.Via!=null && !s.Via.Vector.IsFinite())) return true;
        }
        return false;
    }

    private void VerifyMarket()
    {
        try
        {
            void Check(bool ok,string name) { if (!ok) throw new Exception(name); GD.Print("Market OK "+name); }
            AddBase(2);
            _sites.Add(new Site(SiteType.Market,new Vector2(435,240)));
            _sites.Add(new Site(SiteType.Market,new Vector2(995,310)){Owner=2});
            int b=_sites.FindIndex(s=>s.Owner==2 && s.Type==SiteType.Warehouse);
            int wood=(int)GoodsId.Boards,coal=(int)GoodsId.Charcoal;
            var mill=new Site(SiteType.Workshop,new Vector2(445,340));
            var kiln=new Site(SiteType.Kiln,new Vector2(970,210)){Owner=2};
            _sites.Add(mill);
            _sites.Add(kiln);
            mill.Stock[0]=kiln.Stock[0]=16;
            Simulate(Recipes[SiteType.Workshop].Seconds);
            Check(mill.Stock[wood]==1,"one output per cycle");
            mill.Stock[wood]=kiln.Stock[coal]=0;
            mill.Stock[0]=kiln.Stock[0]=16;
            for(int i=0;i<800;i++) Simulate(.1);
            Check(mill.Stock[wood]==8 && kiln.Stock[coal]==8,"8 boards and 8 charcoal from 16 logs");
            _sites[0].Stock[wood]=mill.Stock[wood]; mill.Stock[wood]=0;
            _sites[b].Stock[coal]=kiln.Stock[coal]; kiln.Stock[coal]=0;
            void Run()
            {
                for(int i=0;i<2000 && _shipments.Count>0;i++) Simulate(.1);
                Check(_shipments.Count==0,"round trip");
            }
            var goods=SingleLoad(wood,4);
            goods[0]=2;
            Dispatch(2,0,b,goods);
            Dispatch(1,0,0,goods);
            Dispatch(1,0,b,SingleLoad(wood,-1));
            Dispatch(1,0,b,SingleLoad(wood,9));
            Dispatch(1,0,b,new int[Goods.Length*2]);
            Dispatch(1,0,b,new int[Goods.Length]);
            ApplyOrder(1,"listing",0,b,Vector2.Zero,0,goods);
            ApplyOrder(2,"accept",1,0,Vector2.Zero,0,Array.Empty<int>());
            Check(_shipments.Count==0 && _warehouse.Stock[wood]==8,"foreign, empty, overspent and obsolete orders rejected");
            ApplyOrder(1,"dispatch",0,b,Vector2.Zero,0,goods);
            goods[0]=20;
            Check(_shipments.Count==1 && _warehouse.Stock[wood]==4 && _warehouse.Stock[0]==6 &&
                _sites[b].Stock[wood]==0 && FreeStock(_sites[b],coal)==8,"only the sender pays, no remote reservation");
            var saved=JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!;
            Check(BadMarket(saved with {Shipments=new[]{saved.Shipments[0] with {Load=SingleLoad(0,-1)}}}),
                "invalid cargo refused");
            RestoreParty(saved);
            Run();
            Check(_sites[b].Stock[wood]==4 && _sites[b].Stock[0]==10 &&
                _sites[b].Stock[coal]==8 && _warehouse.Stock[coal]==0,"mixed goods");
            Dispatch(2,b,0,SingleLoad(coal,4));
            Run();
            Check(_sites[b].Stock[coal]==4 && _warehouse.Stock[coal]==4,"separate return shipment");
            _sites[b].Stock[wood]=YardSize(_sites[b]);
            Dispatch(1,0,b,SingleLoad(wood,2));
            Run();
            Check(_sites[b].Stock[wood]==YardSize(_sites[b])+2 && _warehouse.Stock[coal]==4,"empty return and overflow");
            _sites[b].Stock[wood]=0;
            _sites[b].Stock[coal]=2;
            Dispatch(1,0,b,SingleLoad(wood,1));
            for(int i=0;i<14;i++) Simulate(.1);
            var cart=_shipments.Single();
            int node=CellOf(PositionOf(cart)), goal=CellOf(Access(_sites[b].Position));
            for(int i=0;i<6;i++) node=NextCell(node,goal);
            _sites.Add(new Site(SiteType.Gate,CenterOf(node)));
            Simulate(.1);
            Check(_shipments.Single().Waiting,"blocked cart");
            InfrastructureOrder(2,"recallCart",cart.Id,Vector2.Zero);
            Check(!_shipments.Single().Returning,"owner only");
            InfrastructureOrder(1,"recallCart",cart.Id,Vector2.Zero);
            Check(FreeStock(_sites[b],coal)==2,"untouched on recall");
            Run();
            Check(_sites[0].Stock[wood]==2,"cargo brought home");
            TradeWindow();
            Check(GetChildren().OfType<AcceptDialog>().Any(d=>d.Visible),"dispatch panel visible");
            foreach (var dialog in GetChildren().OfType<AcceptDialog>())
            {
                var fields=dialog.FindChildren("*","LineEdit",true,false).OfType<LineEdit>().ToArray();
                Check(fields.Length==_warehouse.Stock.Count(q=>q>0) && fields.All(e=>e.Text=="0"),"all trade inputs zero");
                var field=fields.First(e=>e.Editable);
                var style=(StyleBoxFlat)field.GetParent().GetParent<PanelContainer>().GetThemeStylebox("panel");
                field.Text="1";
                field.EmitSignal(LineEdit.SignalName.TextChanged,"1");
                Check(style.BorderWidthTop==1,"highlight entered amount");
                field.EmitSignal(LineEdit.SignalName.TextChanged,"0");
                Check(style.BorderWidthTop==0,"remove highlight");
                dialog.QueueFree();
            }
            int bricks=(int)GoodsId.Bricks;
            _sites.RemoveAll(s=>s.Type==SiteType.Gate && s.Owner==1);
            _sites[b].Stock[bricks]=Stages[1].Cost.Single().Count;
            var gift=new int[Goods.Length];
            gift[bricks]=_sites[b].Stock[bricks];
            ApplyOrder(2,"dispatch",b,0,Vector2.Zero,0,gift);
            Run();
            Check(!_sites.Any(s=>s.Owner==1 && s.Type==SiteType.Brickworks) &&
                _warehouse.Stock[bricks]==gift[bricks] && UpgradeIssue(_warehouse)==null,"imported bricks unlock town");
            int fuel=(int)GoodsId.Fuel;
            _sites[b].Stock[fuel]=0;
            _warehouse.Stock[wood]=2;
            Dispatch(2,b,0,SingleLoad(fuel,1));
            Check(_shipments.Count==0,"cannot send unmade goods");
            // The partner can export a capital component while it is still a city.
            var supplier=_sites[b];
            supplier.Tier=2;
            var sitePosition=Enumerable.Range(0,32)
                .Select(i=>Wrap(supplier.Position+Vector2.FromAngle(i*Mathf.Tau/32)*144))
                .First(point=>PlacementIssue(point,true,SiteType.Fuelworks)==null);
            var factory=new Site(SiteType.Fuelworks,sitePosition){Owner=supplier.Owner};
            _sites.Add(factory);
            factory.Stock[(int)GoodsId.Coal]=2;
            var carrier=_workers.First(w=>w.Owner==supplier.Owner);
            PrepareRoutes();
            carrier.Position=Access(WorkPoint(factory,_workers.IndexOf(carrier)));
            ApplyOrder(supplier.Owner,"order",_sites.IndexOf(factory),b,Vector2.Zero,0,new[]{_workers.IndexOf(carrier)});
            for(int i=0;i<2200 && supplier.Stock[fuel]==0;i++) Simulate(.1);
            Check(BaseStage(supplier.Owner)==2 && RequiredStage(factory.Type)==2 && supplier.Stock[fuel]==1,
                $"city partner supplies a late component, depot={supplier.Stock[fuel]}, plant={factory.Stock[fuel]}, worker={carrier.Status}");
            Dispatch(2,b,0,SingleLoad(fuel,1));
            Run();
            Check(_warehouse.Stock[fuel]==1,"city production and physical delivery");
            var depotPoint=Enumerable.Range(0,32)
                .Select(i=>Wrap(_warehouse.Position+Vector2.FromAngle(i*Mathf.Tau/32)*175))
                .First(point=>PlacementIssue(point,true,SiteType.Warehouse)==null);
            var localDepot=new Site(SiteType.Warehouse,depotPoint);
            _sites.Add(localDepot);
            int depotId=_sites.IndexOf(localDepot);
            _warehouse.Stock[wood]=2;
            var freight=new int[Goods.Length];
            freight[wood]=2;
            freight[fuel]=1;
            ApplyOrder(1,"dispatch",0,depotId,Vector2.Zero,0,freight);
            Check(_warehouse.Stock[wood]==0 && localDepot.Stock[wood]==0 && _shipments.Count==1,
                "freight leaves inventory and travels physically");
            var snapshot=JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!;
            Check(!BadMarket(snapshot),"domestic convoy is accepted by save validation");
            RestoreParty(snapshot);
            Run();
            Check(_sites[depotId].Stock[wood]==2 && _sites[depotId].Stock[fuel]==1 && _warehouse.Stock[fuel]==0,
                "domestic freight restores and delivers both goods exactly once");
            var legacy=new Shipment(1,b,0,0,0,0,Id:24,Origin:0,Partner:2,Processing:true);
            var v1=CaptureParty() with {Shipments=new[]{legacy}};
            RestoreParty(v1);
            Check(_shipments.Single() is {Returning:true,Processing:false,Amount:0,Target:0},"legacy waiting cart returns empty");
            GetTree().CreateTimer(.15).Timeout+=()=>GetTree().Quit(0);
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
