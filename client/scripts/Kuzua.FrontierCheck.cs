using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private void VerifyFrontiers()
    {
        try {
            void Check(bool condition,string message) {
                if(!condition) throw new InvalidOperationException(message);
                GD.Print("Frontier OK "+message);
            }
            for(int owner=2;owner<=5;owner++) AddBase(owner);
            PrepareRoutes();
            int start=CellOf(Access(_warehouse.Position));
            foreach(var home in _sites.Where(s=>s.Type==SiteType.Warehouse))
                Check(NextCell(start,CellOf(Access(home.Position)))>=0,"connected "+home.Owner);
            Check(_blocked[CellOf(_warehouse.Position)],"solid store");
            UpdateScene(0);
            var fresh=_sites.First(s=>s.Type==SiteType.Forest && s.Remaining==72 && Gap(s.Position,_warehouse.Position)<450 && AdjacentWoodland(s,_workers[0],0)!=null);
            _focus=fresh.Position;
            UpdateScene(0);
            var (offset,h,_)=Sapling(fresh.Position,0);
            var pixel=_camera.UnprojectPosition(Ground(fresh.Position+offset*50)+Vector3.Up*h*.78f);
            var clicked=TreeAt(pixel);
            Check(clicked==fresh,"tree crown hit");
            _selected.Clear();
            _selected.Add(_workers[0]);
            _UnhandledInput(new InputEventMouseButton{ButtonIndex=MouseButton.Right,Pressed=true,Position=GetGlobalTransformWithCanvas()*pixel});
            Check(_workers[0].Source==fresh,"right click assigned");
            int logs=_warehouse.Stock[0];
            for(int i=0;i<400 && _warehouse.Stock[0]==logs;i++) Simulate(.1);
            Check(fresh.Remaining==71 && _warehouse.Stock[0]==logs+1,$"wood delivered {fresh.Position} {_workers[0].Status} {_workers[0].Position} goal={WorkPoint(fresh,0)} stock={_warehouse.Stock[0]} left={fresh.Remaining}");
            Check(_blocked[CellOf(fresh.Position)],"forest closed");
            for(int i=0;i<12500 && _warehouse.Stock[0]<logs+72;i++) Simulate(.1);
            Check(fresh.Remaining==0 && _warehouse.Stock[0]==logs+72,"full harvest");
            PrepareRoutes();
            Check(!_blocked[CellOf(fresh.Position)],"forest cleared");
            Check(TreeAt(pixel)!=fresh && SiteUnder(fresh.Position,pixel)!=fresh,"clear-cut is not selectable");
            var neighbor=AdjacentWoodland(fresh,_workers[0],0);
            Check(neighbor!=null,"adjacent forest available");
            Simulate(.1);
            Check(_workers[0].Source==neighbor && _workers[0].Destination==_warehouse,"continues the same supply route");

            // Clear only the immediate neighbors to leave live forest across a gap.
            var patch=_sites.Where(s=>s.Type==SiteType.Forest && Gap(neighbor!.Position,s.Position)<=70 &&
                s.Remaining>0).Select(s=>(Site:s,Stock:s.Remaining)).ToArray();
            foreach(var (site,_) in patch) site.Remaining=0;
            Simulate(.1);
            Check(_workers[0].Source==null && _workers[0].Destination==null &&
                WorkPose(_workers[0])==PawnAction.Smoke,"stops at a gap and idles");
            foreach(var (site,stock) in patch) site.Remaining=stock;
            ResetOrders(_workers[0]);
            _warehouse.Stock[0]=logs;
            _warehouse.Stock[1]=6;_warehouse.Stock[2]=8;
            float yardFootprint=Footprint(_warehouse);
            InfrastructureOrder(1,"expandYard",0,Vector2.Zero);
            Check(Footprint(_warehouse)==yardFootprint,"same footprint after yard expansion");
            var mine=new Site(SiteType.IronMine,Wrap(_warehouse.Position+new Vector2(175,0))){Owner=0};
            var otherMine=new Site(SiteType.CoalMine,Wrap(_warehouse.Position+new Vector2(190,30))){Owner=0};
            _sites.AddRange(new[]{mine,otherMine});
            // Approach both deposits at the same time. Each has one active face.
            var diggers = new[] { new Worker(MineStand(mine,_workers[0],0)),
                new Worker(MineStand(mine,_workers[0],1)), new Worker(MineStand(otherMine,_workers[0],0)) };
            foreach (var digger in diggers)
            {
                digger.Source = digger == diggers[2] ? otherMine : mine;
                digger.Destination = _warehouse;
                _workers.Add(digger);
                TickWorker(digger,_workers.IndexOf(digger),.1);
            }
            Check(mine.Miners.Count == 2 && otherMine.Miners.Count == 1 && diggers[0].Work > 0 &&
                diggers[1].Work == 0 && diggers[2].Work > 0,"ore limit is shared per deposit");
            double regular = GatherSeconds(mine);
            var mineCost=OreExpansion.Select(p=>_warehouse.Stock[p.Good]).ToArray();
            _warehouse.Tier=2;
            foreach(var p in OreExpansion) _warehouse.Stock[p.Good]=p.Count;
            int mineId=_sites.IndexOf(mine);
            InfrastructureOrder(2,"expandMine",mineId,Vector2.Zero);
            Check(mine.Yard==0,"remote nation cannot expand mine");
            InfrastructureOrder(1,"expandMine",mineId,Vector2.Zero);
            Check(mine.Yard==1 && OreExpansion.All(p=>_warehouse.Stock[p.Good]==0),"nearby town pays for faster extraction");
            for (int i=0; i<21; i++)
                foreach (var digger in diggers.Take(2)) TickWorker(digger,_workers.IndexOf(digger),.1);
            Check(Math.Abs(regular/GatherSeconds(mine)-1.5)<.0001 && mine.Remaining==47 &&
                diggers[0].Amount==1 && diggers[1].Amount==0 && mine.Miners.Single()==diggers[1],
                "expanded mine remains capped");
            foreach (var digger in diggers) { ResetOrders(digger); _workers.Remove(digger); }
            for(int i=0;i<OreExpansion.Length;i++) _warehouse.Stock[OreExpansion[i].Good]=mineCost[i];
            _warehouse.Tier=1;
            _sites.Remove(otherMine); _sites.Remove(mine);
            Check(_warehouse.Yard==1 && Room(_warehouse,2)==272,"shared yard");
            var gate=new Site(SiteType.Gate,new Vector2(710,350));
            _sites.Add(gate);
            PrepareRoutes();
            Check(_blocked[CellOf(gate.Position)],"closed gate");
            InfrastructureOrder(2,"toggleGate",_sites.Count-1,Vector2.Zero);
            Check(!gate.Open,"gate ownership");
            InfrastructureOrder(1,"toggleGate",_sites.Count-1,Vector2.Zero);
            PrepareRoutes();
            Check(!_blocked[CellOf(gate.Position)],"open gate");
            var tunnel=new Site(SiteType.Tunnel,Enumerable.Range(0,_surface.Length).Where(i=>_surface[i]==GroundKind.Peak).Select(CenterOf).First(p=>Crest(p)>35));
            Check(_blocked[CellOf(tunnel.Position)],"ridge");
            _sites.Add(tunnel);
            PrepareRoutes();
            Check(!_blocked[CellOf(tunnel.Position)],"common tunnel");
            tunnel.Ready=false;
            PrepareRoutes();
            Check(_blocked[CellOf(tunnel.Position)],"tunnel lost");
            RestoreParty(CaptureParty());
            Check(_warehouse.Yard==1 && _sites[^2].Open,"restored yard and gate");
            GetTree().Quit(0);
        } catch(Exception e) {GD.PushError(e.Message);GetTree().Quit(1);}
    }
}
