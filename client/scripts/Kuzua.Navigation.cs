using System;
using Godot;
using System.Collections.Generic;
using System.Linq;

namespace IH.Client;

public partial class Kuzua
{
    private const int Cell=10;
    private int _nx,_ny,_revision;
    private bool[] _blocked=Array.Empty<bool>();
    private GroundKind[] _surface=Array.Empty<GroundKind>();
    private MapKind? _surfaceMap;
    private readonly Dictionary<(int start,int goal),int> _turns=new();
    private int CellIndex(int x,int y)=>((x+_nx)%_nx)+((y+_ny)%_ny)*_nx;
    private int CellOf(Vector2 p) {
        p=Wrap(p);
        return CellIndex(Mathf.FloorToInt(p.X/Cell),Mathf.FloorToInt(p.Y/Cell));
    }
    private Vector2 CenterOf(int cell)=>new((cell%_nx+.5f)*Cell,(cell/_nx+.5f)*Cell);
    private int[] _areas=Array.Empty<int>(),_wave=Array.Empty<int>();
    private void LabelAreas()
    {
        if(_areas.Length!=_blocked.Length)
        {
            _areas=new int[_blocked.Length];
            _wave=new int[_blocked.Length];
        }
        else Array.Clear(_areas);
        for(int i=0;i<_blocked.Length;i++)
        {
            if(_blocked[i] || _areas[i]!=0) continue;
            int tail=0;
            void Visit(int c)
            {
                if(_blocked[c] || _areas[c]!=0) return;
                _areas[c]=i+1;
                _wave[tail++]=c;
            }
            Visit(i);
            for(int j=0;j<tail;j++)
            {
                int x=_wave[j]%_nx,y=_wave[j]/_nx;
                Visit(CellIndex(x-1,y)); Visit(CellIndex(x+1,y));
                Visit(CellIndex(x,y-1)); Visit(CellIndex(x,y+1));
            }
        }
    }
    private void PrepareRoutes()
    {
        int hash=(int)_map+1;
        foreach(var s in _sites)
        {
            if(ExtractedGood(s.Type)>=0 && s.Type!=SiteType.Forest) continue;
            hash=unchecked(hash*31+HashCode.Combine(s.Type,s.Position,s.Yard,s.Ready,s.Open,s.Remaining>0,s.Wear>0 && !s.Ready));
        }
        if(_revision==hash && _surfaceMap==_map) return;
        _revision=hash;
        var routes=new Dictionary<int,List<int>>();
        if(_surfaceMap==_map && _turns.Count>0)
            foreach(var cart in _shipments.Where(s=>s.Origin>=0 && !s.Waiting))
            {
                int a=CellOf(PositionOf(cart)),b=CellOf(Access(cart.Via?.Vector??_sites[cart.Target].Position));
                var path=routes[cart.Id]=new();
                while(a!=b && _turns.TryGetValue((a,b),out int next) && next>=0 && path.Count<_blocked.Length)
                {
                    path.Add(next);
                    a=next;
                }
            }
        _turns.Clear();
        if(_surfaceMap!=_map)
        {
            _nx=(int)MapSize.X/Cell; _ny=(int)MapSize.Y/Cell;
            _surfaceMap=_map;
            _surface=new GroundKind[_nx*_ny];
            _blocked=new bool[_surface.Length];
            for(int i=0;i<_surface.Length;i++)
            {
                Vector2 center=CenterOf(i);
                _surface[i]=_map==MapKind.World && Bank(center)<8 ? GroundKind.Lake :
                    _map==MapKind.World && Crest(center)>-8 ? GroundKind.Peak : TerrainAt(center);
            }
        }
        for(int i=0;i<_blocked.Length;i++) _blocked[i]=_surface[i] is GroundKind.Lake or GroundKind.Peak;
        foreach(var s in _sites.Where(s=>s.Type==SiteType.Tunnel && s.Ready))
            PaintCells(s.Position,0,true);
        foreach(var s in _sites)
        {
            if(s.Type==SiteType.Gate && s.Open || s.Type is SiteType.Wall or SiteType.Gate && !s.Ready) continue;
            float r=Footprint(s);
            if(r>0) PaintCells(s.Position,r,false);
        }
        LabelAreas();
        foreach(var route in routes)
        {
            if(!route.Value.Any(cell=>_blocked[cell])) continue;
            int i=_shipments.FindIndex(s=>s.Id==route.Key);
            var cart=_shipments[i];
            ReplaceCart(i,cart with {Waiting=true});
            NotifyShipment(cart.Owner,"Маршрут перекрыт · караван ждёт приказа",Cue.Blocked);
        }
        void PaintCells(Vector2 p,float radius,bool tunnel)
        {
            int origin=CellOf(p), range=tunnel?30:(int)Math.Ceiling(radius/Cell)+1;
            for(int y=-range;y<=range;y++)
            for(int x=-range;x<=range;x++)
            {
                int i=CellIndex(origin%_nx+x,origin/_nx+y);
                var d=Near(p,CenterOf(i))-p;
                if(tunnel) {
                    if(_surface[i]==GroundKind.Peak && (Math.Abs(d.X)<16 || Math.Abs(d.Y)<16)) _blocked[i]=false;
                } else if(d.LengthSquared()<radius*radius) _blocked[i]=true;
            }
        }
    }
    private Vector2 Access(Vector2 p)
    {
        if(_blocked.Length==0 || _surfaceMap!=_map) return p;
        int o=CellOf(p);
        if(!_blocked[o]) return p;
        for(int r=1;r<=35;r++)
        {
            int best=-1; float distance=float.MaxValue;
            for(int y=-r;y<=r;y++)
            for(int x=-r;x<=r;x++)
            {
                if(Math.Abs(y)!=r && Math.Abs(x)!=r) continue;
                int i=CellIndex(o%_nx+x,o/_nx+y);
                if(_blocked[i]) continue;
                float d=GapSquared(p,CenterOf(i));
                if(d<distance) {distance=d;best=i;}
            }
            if(best>=0) return CenterOf(best);
        }
        return p;
    }

    private int NextCell(int start,int goal)
    {
        if(start==goal) return goal;
        if(_turns.TryGetValue((start,goal),out int next)) return next;
        if(_turns.Count>150000) _turns.Clear();
        var open=new PriorityQueue<int,float>();
        var visited=new Dictionary<int,(int from,float cost)>{{start,(start,0)}};
        var target=CenterOf(goal);
        open.Enqueue(start,0);
        while(open.TryDequeue(out int cell,out _))
        {
            if(cell==goal)
            {
                while(cell!=start)
                {
                    int prev=visited[cell].from;
                    _turns[(prev,goal)]=cell;
                    cell=prev;
                }
                return _turns[(start,goal)];
            }
            int x=cell%_nx,y=cell/_nx;
            for(int dy=-1;dy<=1;dy++)
            for(int dx=-1;dx<=1;dx++)
            {
                int adj=CellIndex(x+dx,y+dy);
                bool diag=dx!=0 && dy!=0;
                if(_blocked[adj] || diag && (_blocked[CellIndex(x+dx,y)] || _blocked[CellIndex(x,y+dy)])) continue;
                float cost=visited[cell].cost+(diag?1.414214f:1);
                if(visited.TryGetValue(adj,out var hit) && hit.cost<=cost) continue;
                visited[adj]=(cell,cost);
                open.Enqueue(adj,cost+Gap(target,CenterOf(adj))/Cell*1.08f);
            }
        }
        return _turns[(start,goal)]=-1;
    }

    private Vector2 RouteStep(Vector2 start,Vector2 goal,float step)
    {
        if(_blocked.Length==0 || _surfaceMap!=_map) PrepareRoutes();
        goal=Access(goal);
        int a=CellOf(start),b=CellOf(goal);
        if(_blocked[a]) return Access(start);
        if(Gap(start,goal)<=step && Gap(start,goal)<30 && !Enumerable.Range(1,5).Any(i=>_blocked[CellOf(start.Lerp(Near(start,goal),i/6f))])) return goal;
        if(a==b) return Gap(start,goal)<=step?goal:Wrap(start.MoveToward(Near(start,goal),step));
        int next=NextCell(a,b);
        if(next<0) return start;
        var aim=next==b?goal:CenterOf(next);
        var moved=Wrap(start.MoveToward(Near(start,aim),step));
        // An off-center approach can clip a different cell before crossing a corner.
        if(_blocked[CellOf(moved)] ||
            _blocked[CellOf(Wrap(start.Lerp(Near(start,moved),.5f)))])
            return Wrap(start.MoveToward(Near(start,CenterOf(a)),step));
        return moved;
    }

    private void Separate(Worker mover,Vector2 old)
    {
        if(mover.Position==old || mover.Aboard || mover.Health<=0) return;
        foreach(var peer in _workers)
        {
            if(peer==mover || peer.Health<=0 || peer.Aboard || GapSquared(peer.Position,mover.Position)>=81) continue;
            var dir=Near(old,mover.Position)-old;
            if(peer.MoveTarget==null && peer.Enemy==null && peer.Structure==null && (peer.Destination==null || mover.Amount>0 || peer.Amount==0))
            {
                var sideStep=dir.Normalized().Orthogonal();
                bool yielded=false;
                foreach(float radius in new[]{13f,19f,27f})
                for(int i=0;i<12 && !yielded;i++)
                {
                    // Active couriers yield locally. Idle workers can clear a wider doorway.
                    if(radius>13 && peer.Destination!=null) break;
                    var spot=Wrap(peer.Position+sideStep.Rotated(i*Mathf.Tau/12)*radius);
                    if(!CanStepAside(peer,spot) || Gap(spot,mover.Position)<10) continue;
                    peer.Position=spot;
                    yielded=true;
                    break;
                }
                if(yielded) continue;
            }
            var side=dir.Normalized().Orthogonal();
            bool moved=false;
            foreach(float k in new[]{1f,-1f,1.65f,-1.65f})
            {
                var candidate=Wrap(old+side*k*6+dir*.25f);
                if(!CanStepAside(mover,candidate)) continue;
                mover.Position=candidate;
                moved=true; break;
            }
            if(!moved) mover.Position=old;
            return;
        }

        bool CanStepAside(Worker worker,Vector2 spot)
        {
            var end=Near(worker.Position,spot);
            for(int i=1;i<=5;i++)
                if(_blocked[CellOf(Wrap(worker.Position.Lerp(end,i/5f)))]) return false;
            return !_workers.Any(w=>w!=worker && !w.Aboard && w.Health>0 && GapSquared(spot,w.Position)<81);
        }
    }
}
