using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private Button _portButton = null!, _launchButton = null!;
    private OptionButton _portFilter = null!;
    private const float BoatSpeed = 75;

    private int LakeAt(Vector2 p) => !RingWorld ? -1 : Array.FindIndex(Obstacles,
        lake => !lake.Mountain && Gap(p,lake.Center)-lake.Radius is >= 42 and <= 91);

    private Vector2 Berth(Site site)
    {
        int lake = LakeAt(site.Position);
        if (lake < 0) return site.Position;
        var basin = Obstacles[lake];
        return Wrap(basin.Center + (Near(basin.Center,site.Position)-basin.Center).Normalized()*(basin.Radius-21));
    }

    private void PortOrder(long owner,string order,int index,int target,Vector2 data,int amount)
    {
        if (index<0 || index>=_sites.Count || _sites[index] is not { Ready:true, Type:SiteType.Port } port || port.Owner != owner) return;
        if (order == "portFilter")
        {
            if (target >= 0 && target < Goods.Length) port.Filter = target;
            return;
        }
        if (order == "boat")
        {
            if (port.BoatLeft > 0 || port.Stock[(int)GoodsId.Boards] < 6) return;
            port.Stock[(int)GoodsId.Boards] -= 6;
            port.BoatLeft = 15;
            return;
        }
        if (index==target || target<0 || target>=_sites.Count || amount is <1 or >20 || !data.IsFinite() ||
            data.X<0 || data.X>=Goods.Length || port.Boats<=0 || _shipments.Count>=80) return;
        var end = _sites[target];
        int good = (int)data.X;
        if (!end.Ready || end.Type!=SiteType.Port || LakeAt(port.Position)<0 || LakeAt(port.Position)!=LakeAt(end.Position)
            || port.Stock[good]<amount || (_peer != null && SiteIntel(owner,target)==null))
        {
            NotifyShipment(owner,"Проверьте груз и верфь назначения",Cue.Blocked);
            return;
        }
        port.Stock[good] -= amount;
        port.Boats--;
        var start = Berth(port);
        _shipments.Add(new Shipment(owner,target,good,amount,start.X,start.Y,_nextShipmentId++,index));
        NotifyShipment(owner,$"Баржа вышла · {Goods[good]} ×{amount}",Cue.Delivery);
    }

    private void TickShip(int index,Shipment ship,double dt)
    {
        var end = _sites[ship.Target];
        var start = PositionOf(ship);
        var goal = ShipGoal(ship);
        var p = Wrap(start.MoveToward(Near(start,goal),BoatSpeed*(float)dt));
        ship = ship with { X=p.X,Y=p.Y };
        _shipments[index]=ship;
        if (ship.Passengers!=null)
        {
            foreach(int id in ship.Passengers) _workers[id].Position=p;
            if(Gap(p,goal)<=.01f) Land(index,ship);
            return;
        }
        if (Gap(p,goal)>.01f || !end.Ready) return;
        if (ship.Amount==0)
        {
            end.Boats++;
            _shipments.RemoveAt(index);
            NotifyShipment(ship.Owner,"Баржа вернулась на верфь",Cue.Delivery);
            return;
        }
        int delivered = Math.Clamp(Capacity-end.Stock[ship.Good],0,ship.Amount);
        if (delivered <= 0) return;
        end.Stock[ship.Good] += delivered;
        NotifyShipment(end.Owner,$"Верфь приняла · {Goods[ship.Good]} ×{delivered}",Cue.Delivery);
        if (ship.Amount>delivered) _shipments[index]=ship with {Amount=ship.Amount-delivered};
        else
        {
            _shipments[index]=ship with {Amount=0,Target=ship.Home};
            NotifyShipment(ship.Owner,"Баржа разгружена · обратный рейс",Cue.Delivery);
        }
    }

    private Control SetupPort()
    {
        _portFilter = new OptionButton { TooltipText="Какой товар переносить между складом и верфью. Направление задаёт маршрут рабочего." };
        for (int i=0;i<Goods.Length;i++) _portFilter.AddItem(Goods[i],i);
        _portFilter.ItemSelected += i =>
        {
            if (_selectedSite != null) Send("portFilter",_sites.IndexOf(_selectedSite),(int)i,Vector2.Zero);
        };
        _portButton = Ui.Btn("Баржа",() =>
        {
            if (_selectedSite != null) Send("boat",_sites.IndexOf(_selectedSite),0,Vector2.Zero);
        },"Построить баржу · 6 досок на верфи · 15 с");
        _launchButton = Ui.Btn("Рейс",SailingWindow,"Отправить товары на другую верфь этого водоёма");
        return Ui.H(6,_portFilter,_portButton,_launchButton);
    }

    private void ShowPort()
    {
        bool show = _selectedSite is { Ready:true, Type:SiteType.Port } && _selectedSite.Owner==LocalOwner && _selected.Count==0;
        _fitOut.Visible=show;
        _portFilter.Visible = _portButton.Visible = _launchButton.Visible = show;
        if (!show) return;
        var port = _selectedSite!;
        var reason=FleetIssue(port);
        _fitOut.Text=reason==null ? "Переоборудовать в дозорный корабль" : $"Дозор · {reason}";
        _fitOut.Disabled=reason!=null;
        if (_portFilter.Selected!=port.Filter) _portFilter.Select(port.Filter);
        _portButton.Text=port.BoatLeft>0 ? $"Баржа · {Math.Ceiling(port.BoatLeft)} с" : "Баржа · 6 досок";
        _portButton.Disabled=port.BoatLeft>0 || port.Stock[(int)GoodsId.Boards]<6;
        _launchButton.Text=$"Рейс · {port.Boats}";
        _launchButton.Disabled=port.Boats==0;
    }

    private void SailingWindow()
    {
        if (_selectedSite is not { Type:SiteType.Port } port) return;
        int home = _sites.IndexOf(port);
        var to = new OptionButton();
        var goods = new OptionButton();
        for (int i=0;i<_sites.Count;i++)
        {
            var dest=_sites[i];
            if (i==home || dest.Type!=SiteType.Port || LakeAt(dest.Position)!=LakeAt(port.Position)) continue;
            if (FogActive && IsAuthority ? SiteIntel(LocalOwner,i) is not {Ready:true} :
                !dest.Ready || LocalKnowledge(dest)==SiteKnowledge.Hidden) continue;
            to.AddItem($"{PartyName(dest.Owner)} · {dest.Position.X:0}, {dest.Position.Y:0}",i);
        }
        if (to.ItemCount==0) { PresentNotice("Постройте или разведайте вторую верфь на этом водоёме",Cue.Blocked); return; }
        for (int i=0;i<Goods.Length;i++)
            if (port.Stock[i]>0) goods.AddItem($"{Goods[i]} ×{port.Stock[i]}",i);
        if (goods.ItemCount==0) { PresentNotice("Сначала доставьте товары на верфь",Cue.Blocked); return; }
        var dialog = new ConfirmationDialog { Title="Грузовой рейс",OkButtonText="Отправить",CancelButtonText="Закрыть" };
        var amount = new SpinBox { MinValue=1,Value=1 };
        void Limit() => amount.MaxValue=Math.Min(20,port.Stock[goods.GetSelectedId()]);
        goods.ItemSelected += _=>Limit();
        Limit();
        dialog.AddChild(Ui.V(8,Ui.Lbl("Верфь назначения"),to,Ui.Lbl("Груз · до 20 единиц"),goods,amount,
            Ui.Wrap("Груз перейдёт владельцу верфи. Баржа вернётся после разгрузки.",360)));
        dialog.Confirmed += () =>
        {
            Send("sail",home,to.GetSelectedId(),new Vector2(goods.GetSelectedId(),0),(int)amount.Value);
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        AddChild(dialog);
        dialog.PopupCentered(new Vector2I(415,350));
    }

    private void VerifyPort()
    {
        ChooseMap(MapKind.Atlas);
        var basin = Obstacles[4];
        Vector2 West() => basin.Center-new Vector2(basin.Radius+58,0);
        var east = basin.Center+new Vector2(basin.Radius+58,0);
        var mill = new Site(SiteType.Workshop,West()+new Vector2(-130,0));
        _sites.Add(mill);
        _warehouse.Position = West()+new Vector2(0,140);
        int a = _sites.Count;
        var idle = Array.Empty<int>();
        void SendPort(long owner,string cmd,int first,int second,int cargo=0,int amount=0) =>
            ApplyOrder(owner,cmd,first,second,new Vector2(cargo,0),amount,idle);
        void Ticks(int n) { for (int i=0;i<n;i++) Simulate(.1); }
        ApplyOrder(1,"build",(int)SiteType.Port,0,new Vector2(600,560),0,idle);
        bool inland = _sites.Count==a;
        _warehouse.Stock[2]=10;
        _warehouse.Stock[1]=5;
        _workers[0].Position=_warehouse.Position;
        ApplyOrder(1,"build",(int)SiteType.Port,0,West(),0,new[]{0});
        if (_sites.Count!=a+1) { GD.PrintErr($"Port: {PlacementIssue(West(),true,SiteType.Port)}"); GetTree().Quit(1); return; }
        Ticks(400);
        var dock=_sites[a];
        ApplyOrder(1,"order",0,a,Vector2.Zero,0,new[]{0});
        Ticks(160);
        bool supplied=dock.Ready && dock.Stock[2]==6 && _warehouse.Stock[2]==0;
        SendPort(1,"boat",a,0);
        Ticks(60);
        RestoreParty(CaptureParty());
        bool paid=Math.Abs(_sites[a].BoatLeft-9)<.01 && _sites[a].Stock[2]==0 && _sites[a].Boats==0;
        Ticks(90);
        _warehouse.Stock[3]=8;
        SendPort(1,"portFilter",a,3);
        Ticks(180);
        int b=_sites.Count;
        var dest = new Site(SiteType.Port,east){Owner=2};
        _sites.Add(dest);
        _sites.Add(new Site(SiteType.Port,new Vector2(238,101)){Owner=2});
        SendPort(2,"sail",a,b,3,8);
        SendPort(1,"sail",a,b+1,3,8);
        bool safe=_shipments.Count==0 && _sites[a].Boats==1 && _sites[a].Stock[3]==8;
        dest.Stock[3]=Capacity-3;
        SendPort(1,"sail",a,b,3,8);
        Ticks(12);
        RestoreParty(CaptureParty());
        bool moving=_shipments.Count==1 && _sites[a].Stock[3]==0 && _sites[a].Boats==0 &&
            TerrainAt(PositionOf(_shipments[0]))==GroundKind.Lake;
        Ticks(50);
        bool partial=_sites[b].Stock[3]==Capacity && _shipments.Count==1 && _shipments[0].Amount==5;
        _sites[b].Stock[3]-=5;
        Ticks(1);
        RestoreParty(CaptureParty());
        Ticks(60);
        bool returned=_sites[b].Stock[3]==Capacity && _sites[a].Boats==1 && _shipments.Count==0;
        GD.Print($"Port: inland={inland}, supplied={supplied}, paid={paid}, safe={safe}, moving={moving}, partial={partial}, returned={returned}");
        GetTree().Quit(inland && supplied && paid && safe && moving && partial && returned ? 0 : 1);
    }

    private void CapturePort()
    {
        ChooseMap(MapKind.Atlas);
        var lake=Obstacles[4];
        _focus=lake.Center;
        _zoom=8.4f;
        _selected.Clear();
        var port = new Site(SiteType.Port,lake.Center-new Vector2(lake.Radius+50,0)){Boats=2};
        _selectedSite=port;
        int home=_sites.Count;
        _sites.Add(port);
        _sites.Add(new Site(SiteType.Port,lake.Center+new Vector2(lake.Radius+50,0)){Owner=2});
        port.Stock[2]=18;
        PortOrder(1,"sail",home,home+1,new Vector2(2,0),8);
        GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-port.png");
    }

    private static Mesh? BoatModel()
    {
        var mesh = new MeshBuilder();
        mesh.Box(new Vector3(0,.06f,0),new Vector3(.44f,.18f,.91f),Paint("#693f2a"));
        mesh.Box(new Vector3(0,.17f,0),new Vector3(.48f,.05f,.95f),Paint("#daa963"));
        mesh.Column(new Vector3(0,.18f,-.12f),.023f,.83f,Paint("#483628"),7);
        mesh.Box(new Vector3(0,.65f,-.12f),new Vector3(.54f,.48f,.035f),Paint("#fff0c7"));
        mesh.Box(new Vector3(0,.79f,-.12f),new Vector3(.55f,.07f,.045f),Paint("#bb5242"));
        for(int i=0;i<2;i++) mesh.Box(new Vector3(i*.21f-.105f,.29f,.21f),new Vector3(.18f,.19f,.28f),Paint("#996437"));
        return mesh.Commit();
    }
}
