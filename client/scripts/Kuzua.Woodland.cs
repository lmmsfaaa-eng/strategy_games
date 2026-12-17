using Godot;
using System;
using System.Linq;
using IH.Shared;

namespace IH.Client;

public partial class Kuzua
{
    private static (Vector2 Offset,float Height,float Variety) Sapling(Vector2 site,int i)
    {
        float seed=Mathf.PosMod(site.X*.317f+site.Y*.715f,Mathf.Tau);
        float v=Mathf.PosMod(seed*11.67f+i*.618f,1);
        var offset=Vector2.FromAngle(seed+i*2.39996f+.24f*Mathf.Sin(i*seed))*Mathf.Sqrt(i)*(.189f+.045f*v);
        return (offset,.69f+.46f*v+.14f*Mathf.Cos(seed+i),v);
    }
    private void DrawWoodland(MeshBuilder mesh,Site site,int count)
    {
        var biome=TerrainAt(site.Position);
        for(int i=0;i<count;i++)
        {
            var (offset,h,v)=Sapling(site.Position,i);
            var xy=site.Position+offset*50;
            var root=new Vector3(offset.X,WalkHeight(xy.X/50,xy.Y/50)-Ground(site.Position).Y-.024f,offset.Y);
            if(biome==GroundKind.Snow || (biome!=GroundKind.Jungle && v<.54f))
            {
                DrawPine(mesh,root,h*1.16f,biome==GroundKind.Snow,v);
                continue;
            }
            mesh.Column(root,.049f*h,.71f*h,Paint("#63442e"),6,.023f*h);
            var leaves=Paint("#166052").Lerp(Paint("#8cad49"),v*.84f);
            var crown=root+Vector3.Up*h*.71f;
            mesh.Gem(crown,.31f*h,leaves.Darkened(.12f),.91f,7);
            for(int k=0;k<3;k++)
            {
                var lobe=Vector2.FromAngle(k*2.09f+v*6)*.163f;
                mesh.Gem(crown+new Vector3(lobe.X,.039f*k,lobe.Y)*h,h*.204f,leaves.Lightened(k*.052f),1.08f,6);
            }
            mesh.Gem(crown+Vector3.Up*.183f*h,.214f*h,leaves.Lerp(Paint("#b8d768"),.29f),.91f,6);
        }
    }

    private Site? AdjacentWoodland(Site cleared, Worker worker, int index)
    {
        // Two stands have 32 map units of woodland footprint each.
        // Allow six units of open ground for irregular edges.
        const float touchRadius=70;
        int workerArea=_areas[CellOf(Access(worker.Position))];
        return _sites.Where(stand=>stand.Type==SiteType.Forest && stand.Remaining>0 &&
                GapSquared(cleared.Position,stand.Position)<=touchRadius*touchRadius)
            .OrderBy(stand=>GapSquared(cleared.Position,stand.Position))
            .FirstOrDefault(stand=>
            {
                var middle=Wrap(cleared.Position.Lerp(Near(cleared.Position,stand.Position),.5f));
                if(Region(middle) is GroundKind.Lake or GroundKind.Peak) return false;
                var approach=WorkPoint(stand,index);
                return Gap(approach,stand.Position)<=66 && !_blocked[CellOf(approach)] &&
                    _areas[CellOf(approach)]==workerArea;
            });
    }

    // Test the actual projected crowns as well as the ground. A tall tree may
    // cover a different tile at close zoom or when the camera is rotated.
    private Site? TreeAt(Vector2 pixel)
    {
        float scale=Size.Y/_camera.Size;
        Site? best=null;
        float distance=float.MaxValue;
        foreach(var (s,model) in _siteModels)
        {
            if(s.Type!=SiteType.Forest || KnownDepleted(s) || model.Look<1 || !model.Node.Visible || !SiteIsOnMap(s)) continue;
            if(ScreenAt(s.Position).DistanceSquaredTo(pixel)>4*scale*scale) continue;
            for(int i=0;i<model.Look;i++)
            {
                var (offset,h,_)=Sapling(s.Position,i);
                var origin=Ground(s.Position+offset*50);
                var basePixel=_camera.UnprojectPosition(origin);
                var crown=_camera.UnprojectPosition(origin+Vector3.Up*h*.86f);
                var d=pixel.DistanceSquaredTo(Geometry2D.GetClosestPointToSegment(pixel,basePixel,crown));
                if(d<distance && d<Mathf.Pow(.32f*h*scale+3,2)){distance=d;best=s;}
            }
        }
        return best;
    }
}
