using Godot;
using System;
using System.Linq;

namespace IH.Client;

public partial class Kuzua
{
    private Button _cross = null!;
    private Site? _embark;
    private const int Seats = 6;
    private const float BoardingRadius = 115;

    private static bool MayBoard(Worker w) => !w.Aboard && w.Health>0 && w.Job!=UnitJob.Armor;

    private Site? Departure() => _selected.Count==0 ? null : _sites
        .Where(s=>s.Owner==LocalOwner && s.Ready && s.Type==SiteType.Port &&
                  _selected.All(w=>Gap(s.Position,w.Position)<=BoardingRadius))
        .OrderByDescending(s=>s.Boats).FirstOrDefault();

    private void BoardingButton()
    {
        var pier=Departure();
        _cross.Visible=pier!=null;
        if (pier==null) return;
        _cross.Disabled=pier.Boats==0 || _selected.Count>Seats || !_selected.All(MayBoard);
        _cross.Text=pier.Boats==0 ? "Нужна баржа" : !_selected.All(MayBoard) ? "Без бронемашин" : $"Переправа · {_selected.Count}/{Seats}";
    }

    private bool LandingPoint(Site port,Vector2 click,out Vector2 shore)
    {
        shore=default;
        int i=LakeAt(port.Position);
        if (i<0 || !click.IsFinite() || !new Rect2(Vector2.Zero,MapSize).HasPoint(click)) return false;
        var lake=Obstacles[i];
        var offset=Near(lake.Center,click)-lake.Center;
        if (Math.Abs(offset.Length()-lake.Radius)>55 || offset.Length()<1) return false;
        shore=Wrap(lake.Center+offset.Normalized()*(lake.Radius+24));
        return Gap(shore,port.Position)>105 && Gap(shore,SafeGoal(shore,false))<1;
    }

    private void Ferry(long owner,int index,Worker[] group,Vector2 click)
    {
        if (index<0 || index>=_sites.Count || _sites[index] is not { Type:SiteType.Port, Ready:true } pier ||
            pier.Owner!=owner || pier.Boats==0 || _shipments.Count>=80 || group.Length is <1 or >Seats ||
            !group.All(w=>w.Owner==owner && MayBoard(w) && Gap(w.Position,pier.Position)<=BoardingRadius) ||
            !LandingPoint(pier,click,out var shore))
        {
            NotifyShipment(owner,"Проверьте отряд, свободную баржу и место высадки",Cue.Blocked);
            return;
        }
        var start=Berth(pier);
        _raidTargets.RemoveAll(r=>group.Contains(r.Worker));
        foreach(var w in group)
        {
            ResetOrders(w);
            w.Aboard=true;
            w.Status="На борту";
            w.Position=start;
        }
        foreach(var w in _workers)
            if(w.Enemy is { Aboard:true }) w.Enemy=null;
        pier.Boats--;
        _shipments.Add(new Shipment(owner,index,0,0,start.X,start.Y,_nextShipmentId++,index,
            group.Select(w=>_workers.IndexOf(w)).ToArray(),Point.From(shore)));
        NotifyShipment(owner,$"Переправа · на борту {group.Length}",Cue.Delivery);
    }

    private Vector2 ShipGoal(Shipment ship)
    {
        var pier=_sites[ship.Target];
        if (ship.Landing==null) return Berth(pier);
        int i=LakeAt(pier.Position);
        if (i<0) return Berth(pier);
        var lake=Obstacles[i];
        return Wrap(lake.Center+(Near(lake.Center,ship.Landing.Vector)-lake.Center).Normalized()*(lake.Radius-16));
    }

    private void Land(int index,Shipment ship)
    {
        var shore=ship.Landing!.Vector;
        var people=ship.Passengers!;
        var normal=(Near(ShipGoal(ship),shore)-ShipGoal(ship)).Normalized();
        for(int i=0;i<people.Length;i++)
        {
            var unit=_workers[people[i]];
            var offset=normal.Orthogonal()*((i%3-1)*17)+normal*(i/3*18);
            unit.Position=SafeGoal(Wrap(shore+offset),false);
            unit.Aboard=false;
            unit.Status=unit.Amount>0 ? "Груз в руках" : "Без приказа";
        }
        _shipments[index]=ship with { Passengers=null,Landing=null };
        NotifyShipment(ship.Owner,$"Отряд на берегу · {people.Length} чел.",Cue.Delivery);
    }

    private static bool BadFerry(SavedGame game)
    {
        var taken=new System.Collections.Generic.HashSet<int>();
        foreach(var ship in game.Shipments)
        {
            if(ship.Passengers==null && ship.Landing==null) continue;
            if(ship.Passengers is not { Length:>=1 and <=Seats } || ship.Landing==null ||
                !ship.Landing.Vector.IsFinite() || ship.Home<0 || ship.Home!=ship.Target || ship.Amount!=0) return true;
            foreach(int id in ship.Passengers)
            {
                if(id<0 || id>=game.Workers.Length || !taken.Add(id)) return true;
                var w=game.Workers[id];
                if(w.Owner!=ship.Owner || w.Health<=0 || w.Job==UnitJob.Armor) return true;
            }
        }
        return false;
    }

    private void NavalCheck()
    {
        var lake=Obstacles[4];
        Vector2 west=lake.Center-Vector2.Right*(lake.Radius+56);
        Vector2 east=lake.Center+Vector2.Right*(lake.Radius+56);
        if (IsAuthority)
        {
            var pier=new Site(SiteType.Port,west){Owner=2,Boats=3};
            pier.Stock[(int)GoodsId.Steel]=3;
            pier.Stock[(int)GoodsId.Tools]=1;
            pier.Stock[2]=8;
            _sites.Add(pier);
            _sites.Add(new Site(SiteType.Port,east){Owner=3});
            _workers.First(w=>w.Owner==2).Position=west;
            _workers.First(w=>w.Owner==2 && w.Position!=west).Position=east;
        }
        bool sent=false,boarded=false,arrived=false,escorted=false,ordered=false;
        int attempts=0;
        void Check()
        {
            var port=_sites.FindIndex(s=>s.Type==SiteType.Port && s.Owner==2);
            var receiver=_sites.FindIndex(s=>s.Type==SiteType.Port && s.Owner==3);
            var person=_workers.FirstOrDefault(w=>w.Owner==2);
            if(LocalOwner==2 && !sent && port>=0 && receiver>=0 && person!=null)
            {
                _selected.Clear();
                _selected.Add(person);
                Send("ferry",port,0,lake.Center+Vector2.Down*lake.Radius);
                Send("sail",port,receiver,new Vector2(2,0),8);
                Send("fitOut",port,0,Vector2.Zero);
                sent=true;
            }
            var patrol=_shipments.Find(s=>s.Patrol && s.Owner==2);
            var barge=_shipments.Find(s=>s.Home>=0 && !s.Patrol && s.Amount>0 && s.Owner==2);
            if (LocalOwner==2 && !ordered && patrol!=null && barge!=null)
            {
                Send("steer",patrol.Id,barge.Id,PositionOf(barge));
                ordered=true;
            }
            if (patrol!=null && barge!=null && patrol.Follow==barge.Id && Gap(PositionOf(patrol),west)>120) escorted=true;
            if (LocalOwner<=2 && person!=null)
            {
                boarded |= person.Aboard && _shipments.Any(s=>s.Passengers?.Length==1);
                arrived |= boarded && !person.Aboard && Gap(person.Position,lake.Center+Vector2.Down*lake.Radius)<50;
            }
            bool cargo=receiver>=0 && _sites[receiver].Stock[2]==8;
            bool done=LocalOwner switch
            {
                1 => escorted && arrived && cargo && port>=0 && _sites[port].Boats==2,
                2 => escorted && arrived && port>=0 && _sites[port].Boats==2,
                3 => cargo,
                _ => true
            };
            if(done || ++attempts>150)
            {
                GD.Print($"Naval seat={LocalOwner}, landed={arrived}, cargo={cargo}, success={done}, escort={escorted}");
                GetTree().CreateTimer(IsAuthority ? 1.2 : LocalOwner==2 ? .4 : 10).Timeout += ()=>GetTree().Quit(done?0:1);
                return;
            }
            GetTree().CreateTimer(.1).Timeout += Check;
        }
        Check();
    }

    private void VerifyLanding()
    {
        ChooseMap(MapKind.Atlas);
        var lake=Obstacles[0];
        var port=new Site(SiteType.Port,Wrap(lake.Center-Vector2.Right*(lake.Radius+56))){Boats=1};
        int index=_sites.Count;
        _sites.Add(port);
        var beach=lake.Center+Vector2.Right*lake.Radius;
        var ids=Enumerable.Range(0,6).ToArray();
        foreach(int id in ids) _workers[id].Position=port.Position;
        _workers[0].Cargo=1;
        _workers[0].Amount=3;
        _workers[1].Job=UnitJob.Guard;
        _workers[1].Health=37;
        _workers[2].Job=UnitJob.Armor;
        ApplyOrder(1,"ferry",index,0,beach,0,ids);
        bool restricted=_shipments.Count==0 && port.Boats==1;
        _workers[2].Job=UnitJob.Laborer;
        ApplyOrder(1,"ferry",index,0,lake.Center,0,ids);
        restricted &= _shipments.Count==0;
        ApplyOrder(1,"ferry",index,0,beach,0,ids);
        for(int i=0;i<10;i++) Simulate(.1);
        RestoreParty(CaptureParty());
        ApplyOrder(1,"move",0,0,new Vector2(400,500),0,ids);
        bool aboard=Occupied(1)==6 && _workers.All(w=>w.Aboard && !VisibleToLocal(w) &&
            w.MoveTarget==null && WorkerFor(2,w).Owner==0) && _shipments.Count==1;
        for(int i=0;i<20;i++) Simulate(.1);
        bool landed=_workers.Count==6 && _workers.All(w=>!w.Aboard && Gap(w.Position,beach)<54 &&
            TerrainAt(w.Position)!=GroundKind.Lake) && _workers.Select(w=>w.Position).Distinct().Count()==6 &&
            _workers[0].Amount==3 && _workers[0].Cargo==1 && _workers[1].Health==37;
        RestoreParty(CaptureParty());
        for(int i=0;i<35;i++) Simulate(.1);
        bool returned=_sites[index].Boats==1 && _shipments.Count==0 && _workers.Count==6;
        GD.Print($"Landing: restricted={restricted}, aboard={aboard}, landed={landed}, returned={returned}");
        GetTree().Quit(restricted && aboard && landed && returned ? 0 : 1);
    }

    private void PreviewLanding()
    {
        ChooseMap(MapKind.Atlas);
        var lake=Obstacles[4];
        _focus=lake.Center;
        _zoom=8.4f;
        var pier=new Site(SiteType.Port,lake.Center-new Vector2(lake.Radius+50,0)){Boats=1};
        _sites.Add(pier);
        _selected.Clear();
        _selectedSite=null;
        for(int i=0;i<6;i++)
        {
            var w=_workers[i];
            w.Position=pier.Position+new Vector2((i%3-1)*19,59+i/3*21);
            if(i%2==0) w.Job=UnitJob.Guard;
            _selected.Add(w);
        }
        Aim("landing");
        _embark=pier;
        GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-landing.png");
    }

    private void DrawLanding()
    {
        if (_aim!="landing" || _embark==null || LakeAt(_embark.Position)<0) return;
        var lake=Obstacles[LakeAt(_embark.Position)];
        for(int i=0;i<48;i++)
        {
            var point=Wrap(lake.Center+Vector2.FromAngle(i*Mathf.Tau/48)*lake.Radius);
            if (LandingPoint(_embark,point,out var beach) && Explored(beach)) DrawCircle(ScreenAt(beach),3,Paint("#b8f2bd"));
        }
        if(LandingPoint(_embark,Mouse,out var goal) && Explored(goal))
        {
            var end=ScreenAt(goal);
            DrawDashedLine(ScreenAt(Berth(_embark)),end,Paint("#ffdf9c"),2,8);
            DrawArc(end,18,0,Mathf.Tau,32,Paint("#fddc91"),3,true);
        }
    }
}
