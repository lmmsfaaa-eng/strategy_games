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
        bool Good(int g)=>g>=0 && g<Goods.Length;
        if (save.Offers is { Length: >80 } || save.Offers?.Any(o=>o==null || o.Id<=0 || o.Id==int.MaxValue ||
            !Store(o.From) || !Store(o.To) ||
            (o.Public ? o.From!=o.To : save.Sites[o.From].Owner==save.Sites[o.To].Owner) ||
            (o.Outgoing!=null && !ValidLoad(o.Outgoing)) || (o.Incoming!=null && !ValidLoad(o.Incoming)) || !Good(o.Give) || !Good(o.Want) || o.Count is <1 or >MaxCargo || o.Price is <1 or >MaxCargo)==true) return true;
        foreach (var s in save.Shipments.Where(s=>s.Origin>=0))
            if ((s.Load!=null && !ValidLoad(s.Load)) || (s.Reserve!=null && !ValidLoad(s.Reserve)) || !Store(s.Origin) || !Store(s.Target) || !Good(s.Want) || s.Price is <0 or >MaxCargo ||
                s.Owner!=save.Sites[s.Origin].Owner || s.Home>=0 ||
                (s.TollGood==-1 ? s.TollCount!=0 || s.Processing : !Good(s.TollGood) || s.TollCount is <1 or >Capacity) ||
                (s.Processing && (s.Returning || s.Amount!=0 || s.Partner==s.Owner)) ||
                (s.Returning ? s.Target!=s.Origin : s.Partner!=save.Sites[s.Target].Owner)) return true;
        return save.Shipments.Where(s=>s.Origin>=0 && !s.Returning).GroupBy(s=>s.Target)
            .Any(g=>Enumerable.Range(0,Goods.Length).Any(i=>g.Sum(cart=>Held(cart)[i])>save.Sites[g.Key].Stock[i]));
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
            void Deal(string action,int quantity)
            {
                MarketOrder(1,"offer",0,b,new Vector2(wood,coal),quantity,quantity);
                MarketOrder(2,action,_offers.Single().Id,0,Vector2.Zero,0,0);
            }
            Deal("accept",4);
            Check(FreeStock(_sites[b],coal)==4,"reserved");
            RestoreParty(JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!);
            Check(FreeStock(_sites[b],coal)==4,"restored");
            void Run() { for(int i=0;i<2000 && _shipments.Count>0;i++) Simulate(.1); Check(_shipments.Count==0,"round trip"); }
            Run();
            Check(new[]{0,b}.All(i=>_sites[i].Stock[wood]==4 && _sites[i].Stock[coal]==4),"both hold 4+4");
            Deal("accept",4);
            Check(FreeStock(_sites[b],coal)==0 && (StockMask(_sites[b])&(1<<coal))!=0,"fully reserved and visible");
            ApplyOrder(2,"trade",b,0,new Vector2(coal,0),1,Array.Empty<int>());
            Check(_shipments.Count==1,"no double spending");
            Run();
            _sites[0].Stock[wood]=30;
            _sites[b].Stock[coal]=1;
            _sites[b].Stock[wood]=60;
            Deal("deceive",30);
            Run();
            Check(_sites[b].Stock[wood]==90 && _sites[0].Stock[coal]==8,"empty return and overflow");
            var basket=new int[Goods.Length*2];
            basket[wood]=basket[0]=basket[Goods.Length+coal]=basket[Goods.Length+1]=1;
            _sites[0].Stock[wood]=3;
            _sites[0].Stock[1]=0;
            _sites[b].Stock[1]=3;
            int logs=_sites[b].Stock[0];
            ApplyOrder(1,"basket",0,b,Vector2.Zero,0,basket);
            ApplyOrder(2,"accept",_offers.Single().Id,0,Vector2.Zero,0,Array.Empty<int>());
            Check(_shipments.Count==1 && FreeStock(_sites[b],1)==2,"one basket");
            Run();
            Check(_sites[b].Stock[0]==logs+1 && _sites[0].Stock[coal]==9 && _sites[0].Stock[1]==1,"mixed goods");
            _sites[b].Stock[coal]=2;
            Deal("accept",1);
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
            Check(FreeStock(_sites[b],coal)==2,"released on recall");
            Run();
            Check(_sites[0].Stock[wood]==2,"cargo brought home");
            TradeWindow();
            foreach (var dialog in GetChildren().OfType<AcceptDialog>())
            {
                var fields=dialog.FindChildren("*","LineEdit",true,false).OfType<LineEdit>().ToArray();
                Check(fields.Length>=4 && fields.All(e=>e.Text=="0"),"all trade inputs zero");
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
            var gift=new int[Goods.Length*2];
            gift[bricks]=_sites[b].Stock[bricks];
            ApplyOrder(2,"basket",b,0,Vector2.Zero,0,gift);
            Run();
            Check(!_sites.Any(s=>s.Owner==1 && s.Type==SiteType.Brickworks) &&
                _warehouse.Stock[bricks]==gift[bricks] && UpgradeIssue(_warehouse)==null,"imported bricks unlock town");
            int fuel=(int)GoodsId.Fuel;
            _sites[b].Stock[fuel]=0;
            _warehouse.Stock[wood]=2;
            var advance=new int[Goods.Length*2];
            advance[wood]=2;
            advance[Goods.Length+fuel]=1;
            ApplyOrder(1,"basket",0,b,Vector2.Zero,0,advance);
            int advanceId=_offers.Single().Id;
            ApplyOrder(2,"accept",advanceId,0,Vector2.Zero,0,Array.Empty<int>());
            Check(_offers.Count==1 && _shipments.Count==0,"advance order waits for inventory");
            _sites[b].Stock[fuel]=1;
            ApplyOrder(2,"accept",advanceId,0,Vector2.Zero,0,Array.Empty<int>());
            Run();
            Check(_warehouse.Stock[fuel]==1 && _offers.Count==0,"advance order delivered after production");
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
            _warehouse.Stock[wood]=2;
            ApplyOrder(1,"basket",0,b,Vector2.Zero,0,advance);
            ApplyOrder(2,"accept",_offers.Single().Id,0,Vector2.Zero,0,Array.Empty<int>());
            Run();
            Check(_warehouse.Stock[fuel]==2,"city production and physical delivery");
            var depotPoint=Enumerable.Range(0,32)
                .Select(i=>Wrap(_warehouse.Position+Vector2.FromAngle(i*Mathf.Tau/32)*175))
                .First(point=>PlacementIssue(point,true,SiteType.Warehouse)==null);
            var localDepot=new Site(SiteType.Warehouse,depotPoint);
            _sites.Add(localDepot);
            int depotId=_sites.IndexOf(localDepot);
            _warehouse.Stock[wood]=2;
            var freight=new int[Goods.Length*2];
            freight[wood]=2;
            freight[fuel]=1;
            ApplyOrder(1,"basket",0,depotId,Vector2.Zero,0,freight);
            Check(_warehouse.Stock[wood]==0 && localDepot.Stock[wood]==0 && _shipments.Count==1,
                "freight leaves inventory and travels physically");
            var snapshot=JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!;
            Check(!BadMarket(snapshot),"domestic convoy is accepted by save validation");
            RestoreParty(snapshot);
            Run();
            Check(_sites[depotId].Stock[wood]==2 && _sites[depotId].Stock[fuel]==1 && _warehouse.Stock[fuel]==1,
                "domestic freight restores and delivers both goods exactly once");
            _warehouse.Stock[wood]=2;
            _sites[b].Stock[coal]=1;
            var listing=new int[Goods.Length*2];
            listing[wood]=2;
            listing[Goods.Length+coal]=1;
            ApplyOrder(1,"listing",0,0,Vector2.Zero,0,listing);
            var publicId=_offers.Single().Id;
            Check(!BadMarket(CaptureParty()),"public listing saves");
            ApplyOrder(2,"accept",publicId,b,Vector2.Zero,0,Array.Empty<int>());
            ApplyOrder(2,"accept",publicId,b,Vector2.Zero,0,Array.Empty<int>());
            Check(_offers.Count==0 && _shipments.Count==1,"listing can be bought only once");
            Run();

            var toll=new int[Goods.Length*2];
            toll[fuel]=1;
            toll[Goods.Length+(int)GoodsId.Coal]=3;
            _warehouse.Stock[(int)GoodsId.Coal]=3;
            _sites[b].Stock[fuel]=0;
            _sites[b].Stock[(int)GoodsId.Coal]=0;
            ApplyOrder(2,"toll",b,b,Vector2.Zero,0,toll);
            ApplyOrder(1,"accept",_offers.Single().Id,0,Vector2.Zero,0,Array.Empty<int>());
            for(int i=0;i<2400 && !_shipments.Single().Processing;i++) Simulate(.1);
            Check(_shipments.Single().Processing && _sites[b].Stock[(int)GoodsId.Coal]==3,
                "toll deposits physical raw materials before returning output");
            Check(!BadMarket(CaptureParty()),"waiting processing cart saves");
            var processor=_sites.First(s=>s.Owner==2 && s.Type==SiteType.Fuelworks);
            int carrierId=_workers.FindIndex(w=>w.Owner==2);
            int loaderId=_workers.FindIndex(carrierId+1,w=>w.Owner==2);
            ApplyOrder(2,"order",b,_sites.IndexOf(processor),Vector2.Zero,0,new[]{loaderId});
            ApplyOrder(2,"order",_sites.IndexOf(processor),b,Vector2.Zero,0,new[]{carrierId});
            Run();
            Check(_warehouse.Stock[fuel]==2 && _sites[b].Stock[fuel]==0 &&
                _sites[b].Stock[(int)GoodsId.Coal]+processor.Stock[(int)GoodsId.Coal]==1,
                "toll consumes recipe and delivers finished product");
            GetTree().CreateTimer(.15).Timeout+=()=>GetTree().Quit(0);
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
