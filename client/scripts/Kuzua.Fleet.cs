using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private Button _fitOut = null!;
    private Mesh? _patrolHull;
    private const int PatrolLife = 120, BargeLife = 60;

    private void SetupFleet()
    {
        _fitOut=Ui.Btn("Дозорный корабль",() =>
        {
            if (_selectedSite!=null) Send("fitOut",_sites.IndexOf(_selectedSite),0,Vector2.Zero);
        },"Переоборудовать свободную баржу · 3 стали и 1 инструмент на верфи. Защищает суда своей державы.");
        _fitOut.Hide();
    }

    private static string? FleetIssue(Site port)
    {
        if (port.Boats<1) return "нужна баржа";
        if (port.Stock[(int)GoodsId.Steel]<3) return "нужно 3 стали";
        if (port.Stock[(int)GoodsId.Tools]<1) return "нужен инструмент";
        return null;
    }

    private void FitOut(long owner,int id)
    {
        if(id<0 || id>=_sites.Count || _sites[id] is not { Type:SiteType.Port,Ready:true } port ||
            port.Owner!=owner || FleetIssue(port)!=null || LakeAt(port.Position)<0 || _shipments.Count>=80) return;
        port.Stock[(int)GoodsId.Steel]-=3;
        port.Stock[(int)GoodsId.Tools]--;
        port.Boats--;
        var start=Berth(port);
        _shipments.Add(new Shipment(owner,id,0,0,start.X,start.Y,_nextShipmentId++,id,Patrol:true,Hull:PatrolLife));
        NotifyShipment(owner,"Дозорный корабль готов · выберите его у причала",Cue.Build);
    }

    private void Steer(long owner,int id,int follow,Vector2 point)
    {
        int i=_shipments.FindIndex(s=>s.Owner==owner && s.Patrol && s.Id==id);
        if(i<0 || !point.IsFinite() || !new Rect2(Vector2.Zero,MapSize).HasPoint(point)) return;
        var ship=_shipments[i];
        int basin=LakeAt(_sites[ship.Home].Position);
        if(basin<0) return;
        if(follow!=0)
        {
            var target=_shipments.Find(s=>s.Id==follow && s.Id!=id && s.Home>=0);
            if(target==null || LakeAt(_sites[target.Home].Position)!=basin ||
               (target.Owner!=owner && !Observes(owner,PositionOf(target)))) return;
            if (target.Owner!=owner && ship.Follow!=target.Id)
                NotifyShipment(target.Owner,$"{PartyName(owner)} атакует ваше судно",Cue.Raid);
            _shipments[i]=ship with { Follow=follow, CoursePoint=null };
            return;
        }
        var lake=Obstacles[basin];
        var offset=Near(lake.Center,point)-lake.Center;
        if(offset.Length()>lake.Radius+5)
        {
            NotifyShipment(owner,"Укажите воду в пределах этого озера",Cue.Blocked);
            return;
        }
        _shipments[i]=ship with {Follow=0, CoursePoint=Point.From(Wrap(lake.Center+offset.LimitLength(lake.Radius-10)))};
    }

    private void TickFleet(double dt)
    {
        if (!_shipments.Any(s=>s.Patrol)) return;
        var hits=new Dictionary<int,int>();
        for(int i=0;i<_shipments.Count;i++)
        {
            var ship=_shipments[i];
            if(!ship.Patrol) continue;
            var here=PositionOf(ship);
            var watch=_shipments.Find(s=>s.Id==ship.Follow && s.Home>=0);
            if (watch!=null && watch.Owner!=ship.Owner && !Observes(ship.Owner,PositionOf(watch))) watch=null;
            var enemy=watch!=null && watch.Owner!=ship.Owner ? watch :
                _shipments.Where(s=>s.Patrol && s.Owner!=ship.Owner && s.Follow!=0 &&
                    Gap(here,PositionOf(s))<=105 && LakeAt(_sites[s.Home].Position)==LakeAt(_sites[ship.Home].Position) &&
                    _shipments.Any(t=>t.Id==s.Follow && t.Owner==ship.Owner))
                    .MinBy(s=>GapSquared(here,PositionOf(s)));
            var destination=watch!=null ? PositionOf(watch) : ship.CoursePoint?.Vector ?? here;
            float standOff=watch==null ? 0 : watch.Owner==ship.Owner ? 27 : 75;
            float distance=Gap(here,destination);
            var next=Wrap(here.MoveToward(Near(here,destination),Math.Min(96*(float)dt,Math.Max(0,distance-standOff))));
            double reload=Math.Max(0,ship.Recovery-dt);
            int flash=ship.Flash;
            if (enemy!=null && Gap(here,PositionOf(enemy))<=105 && reload<=.00001)
            {
                hits[enemy.Id]=hits.GetValueOrDefault(enemy.Id)+20;
                reload=.85;
                flash=enemy.Id;
                BattleCue(ship.Owner);
                BattleCue(enemy.Owner);
            }
            _shipments[i]=ship with {X=next.X,Y=next.Y,Follow=watch?.Id??0,Recovery=reload,Flash=flash};
        }
        for(int i=_shipments.Count-1;i>=0;i--)
        {
            var ship=_shipments[i];
            if (!hits.TryGetValue(ship.Id,out int damage)) continue;
            if(ship.Hull>damage) { _shipments[i]=ship with {Hull=ship.Hull-damage}; continue; }
            if(ship.Passengers!=null)
                foreach(int id in ship.Passengers)
                {
                    var unit=_workers[id];
                    unit.Aboard=false;
                    unit.Health=unit.Amount=0;
                    unit.Status="Погиб";
                }
            _shipments.RemoveAt(i);
            string loss=ship.Patrol ? "Дозорный корабль" : ship.Passengers!=null ? $"Транспорт с отрядом · {ship.Passengers.Length} чел." :
                ship.Amount>0 ? $"Баржа · {Goods[ship.Good]} ×{ship.Amount}" : "Баржа";
            NotifyShipment(ship.Owner,"Судно потеряно · "+loss,Cue.Raid);
        }
    }

    private void FleetOverlay(Shipment ship,Vector2 p)
    {
        int max=ship.Patrol?PatrolLife:BargeLife;
        if(ship.Hull<max || ship.Id==_selectedShipment)
        {
            DrawRect(new Rect2(p.X-23,p.Y+20,46,6),Paint("#182b27"));
            DrawRect(new Rect2(p.X-22,p.Y+21,44f*ship.Hull/max,4),Paint("#e7b668"));
        }
        if (!ship.Patrol || ship.Recovery<.57) return;
        var target=_shipments.Find(s=>s.Id==ship.Flash && CaravanVisible(s));
        if(target==null) return;
        var end=WagonScreenAt(target);
        DrawLine(p,end,Paint("#ffe2a5"),1.8f,true);
        DrawCircle(end,6,Paint("#ffbe71"));
    }

    private void VerifyFleet(bool preview)
    {
        ChooseMap(MapKind.Atlas);
        var lake=Obstacles[4];
        int home=_sites.Count;
        _focus=lake.Center;
        _zoom=7.8f;
        for(int j=0;j<2;j++)
        {
            var dock=new Site(SiteType.Port,lake.Center+Vector2.Right*(2*j-1)*(lake.Radius+52)){Owner=j+1,Boats=2};
            dock.Stock[(int)GoodsId.Tools]=1;
            dock.Stock[(int)GoodsId.Steel]=3;
            _sites.Add(dock);
            ApplyOrder(j+1,"fitOut",home+j,0,Vector2.Zero,0,Array.Empty<int>());
        }
        if (_shipments.Count!=2) { GetTree().Quit(1); return; }
        int guard=_shipments[0].Id, stranger=_shipments[1].Id;
        void MoveShip(long owner,int id,int target,Vector2 point) =>
            ApplyOrder(owner,"steer",id,target,point,0,Array.Empty<int>());
        void Ticks(int count) { for(int n=0;n<count;n++) Simulate(.1); }
        MoveShip(2,guard,0,lake.Center);
        bool secure=_shipments[0].CoursePoint==null && _sites[home].Boats==1 && _sites[home].Stock[(int)GoodsId.Tools]==0;
        MoveShip(1,guard,0,lake.Center-Vector2.Right*45);
        MoveShip(2,stranger,0,lake.Center+Vector2.Right*45);
        Ticks(22);
        bool peaceful=_shipments.All(s=>s.Hull==PatrolLife && Gap(PositionOf(s),lake.Center)<50);
        MoveShip(2,stranger,guard,lake.Center);
        Ticks(1);
        if (preview)
        {
            _selected.Clear();
            _selectedSite=null;
            _selectedShipment=guard;
            GetTree().CreateTimer(1.88).Timeout+=()=>CaptureScreen("Kuzua-fleet.png");
            return;
        }
        RestoreParty(CaptureParty());
        bool returnedFire=_shipments.All(s=>s.Hull==100 && s.Recovery>0);
        Ticks(55);
        bool mutual=_shipments.Count==0;
        var enemyPort=_sites[home+1];
        enemyPort.Stock[(int)GoodsId.Tools]=1;
        enemyPort.Stock[(int)GoodsId.Steel]=3;
        FitOut(2,home+1);
        if(_shipments.Count!=1) { GetTree().Quit(1); return; }
        MoveShip(2,_shipments[0].Id,0,lake.Center);
        Ticks(20);
        _workers[0].Position=_sites[home].Position;
        Ferry(1,home,new[]{_workers[0]},lake.Center+Vector2.Right*lake.Radius);
        if (_shipments.Count!=2) { GetTree().Quit(1); return; }
        MoveShip(2,_shipments[0].Id,_shipments[1].Id,lake.Center);
        Ticks(55);
        RestoreParty(CaptureParty());
        bool lost=Occupied(1)==5 && _workers[0].Health==0 && !_workers[0].Aboard && _shipments.Count==1 && _sites[home].Boats==0;
        GD.Print($"Fleet: secure={secure}, neutral={peaceful}, reply={returnedFire}, mutual={mutual}, lost={lost}");
        GetTree().Quit(secure && peaceful && returnedFire && mutual && lost ? 0 : 1);
    }

    private static Mesh? PatrolModel()
    {
        var mesh=new MeshBuilder();
        mesh.Box(new Vector3(0,.08f,0),new Vector3(.54f,.22f,1.16f),Paint("#283c43"));
        mesh.Box(new Vector3(0,.2f,0),new Vector3(.57f,.065f,1.18f),Paint("#bf8850"));
        mesh.Box(new Vector3(0,.38f,-.27f),new Vector3(.41f,.31f,.4f),Paint("#ede0bc"));
        mesh.Box(new Vector3(0,.55f,-.27f),new Vector3(.47f,.07f,.46f),Paint("#295061"));
        mesh.Column(new Vector3(0,.54f,-.28f),.026f,.55f,Paint("#705441"),6);
        mesh.Box(new Vector3(.15f,.99f,-.28f),new Vector3(.31f,.2f,.032f),Paint("#d76b48"));
        for(int side=-1;side<=1;side+=2)
            mesh.Box(new Vector3(side*.25f,.29f,.13f),new Vector3(.05f,.14f,.79f),Paint("#526570"));
        return mesh.Commit();
    }
}
