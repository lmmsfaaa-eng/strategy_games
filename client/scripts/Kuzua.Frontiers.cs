using Godot;
using System;

namespace IH.Client;

public partial class Kuzua
{
    // Periodic gradient noise keeps both seams continuous, including the corners.
    private static float Perlin(Vector2 p,int nx,int ny)
    {
        float x=p.X*nx/3600, y=p.Y*ny/2220;
        int ix=Mathf.FloorToInt(x),iy=Mathf.FloorToInt(y);
        float u=x-ix,v=y-iy;
        static float Fade(float t)=>t*t*t*(t*(t*6-15)+10);
        float Dot(int i,int j)
        {
            uint h=unchecked((uint)(((ix+i)%nx+nx)%nx*73856093 ^ ((iy+j)%ny+ny)%ny*19349663 ^ 33421));
            h=unchecked((h^(h>>13))*1274126177);
            return (h>>29) switch {
                0=>u-i,1=>i-u,2=>v-j,3=>j-v,
                4=>(u-i+v-j)*.707f,5=>(u-i-v+j)*.707f,6=>(i-u+v-j)*.707f,_=>(i-u-v+j)*.707f
            };
        }
        return Mathf.Lerp(Mathf.Lerp(Dot(0,0),Dot(1,0),Fade(u)),Mathf.Lerp(Dot(0,1),Dot(1,1),Fade(u)),Fade(v));
    }
    // Sample a continuous, warped height field once. Navigation, picking, mesh and map
    // interpolate the same two signed distances (shore and rock face).
    private readonly Vector2[] _relief = new Vector2[360*222];
    private bool _reliefReady;
    private Vector2 Relief(Vector2 point)
    {
        if(!_reliefReady)
        {
            for(int j=0;j<222;j++)
            for(int i=0;i<360;i++) _relief[j*360+i]=SampleRelief(new Vector2(i*10,j*10));
            _reliefReady=true;
        }
        Vector2 q=Wrap(point)*.1f;
        int x=Math.Min(359,(int)q.X),y=Math.Min(221,(int)q.Y);
        int a=y*360,b=((y+1)%222)*360,e=(x+1)%360;
        return _relief[a+x].Lerp(_relief[a+e],q.X-x).Lerp(
            _relief[b+x].Lerp(_relief[b+e],q.X-x),q.Y-y);
    }
    private static float Fbm(Vector2 p,int n)=>Perlin(p,n,n*2/3)+.45f*Perlin(p,n*2,n*4/3)+.19f*Perlin(p,n*4,n*8/3);
    private Vector2 SampleRelief(Vector2 p)
    {
        float rough=Fbm(p,18);
        Vector2 warp=new(Fbm(p+new Vector2(721,335),5),Fbm(p+new Vector2(157,851),6));
        var q=Wrap(p+warp*295);
        // Watersheds form around the competing valleys rather than along map axes.
        float first=9999,second=9999;
        Vector2 nearest=default,other=default;
        foreach(var home in Valleys)
        {
            float d=Gap(q,home);
            if(d<first){second=first; other=nearest; first=d;nearest=home;}
            else if(d<second){second=d;other=home;}
        }
        float divide=(second-first)*.5f;
        var line=Near(nearest,other)-nearest;
        var delta=Near(nearest,q)-nearest;
        float saddle=Math.Abs(delta.Cross(line.Normalized()))-69-rough*43;
        float height=Fbm(q+new Vector2(400,200),9);
        float river=Fbm(q,7);
        float depth=divide-53-rough*53-height*76;
        // Round the ends of the ridges at saddles, vary which side is flooded.
        float barrier=Math.Max(depth,-saddle)+Math.Max(0,36-Math.Abs(depth+saddle))*.24f;
        float water=Math.Max(barrier,river*220-4);
        float rock=Math.Min(-barrier,river*220+23);
        foreach(var basin in AtlasBarriers)
        {
            float d=Gap(p,basin.Center);
            if(basin.Mountain)
                rock=Math.Max(rock,basin.Radius-Gap(p+warp*83,basin.Center)+rough*48);
            else
                water=Math.Min(water,d-basin.Radius+Math.Clamp(rough*52+warp.Y*47,-42,18));
        }
        // Keep harbours, starting ground and access to the two banks intact.
        foreach(var home in Valleys)
        {
            float pad=245-Gap(p,home);
            water=Math.Max(water,pad);
            rock=Math.Min(rock,-pad);
        }
        foreach(float side in new[]{-1f,1f})
        {
            float clear=62-Gap(p,new Vector2(1050+side*238,960));
            if(side<0) clear=Math.Max(clear,142-Gap(p,new Vector2(772,1060)));
            rock=Math.Min(rock,-clear);
            water=Math.Max(water,Math.Min(50,clear));
        }
        return new Vector2(water,Math.Min(rock,water-8));
    }
    private static readonly Vector2[] Valleys={new(520,360),new(1640,360),new(2920,360),new(520,1470),new(1720,1470),new(2920,1470)};
    private float Bank(Vector2 p)
    {
        if(LargeWorld) return Relief(p).X;
        float min=float.MaxValue;
        foreach(var lake in OldBarriers) if(!lake.Mountain) min=Math.Min(min,Gap(p,lake.Center)-lake.Radius);
        return min;
    }
    private float Crest(Vector2 p)
    {
        if(LargeWorld) return Relief(p).Y;
        float depth=float.MinValue;
        foreach(var mountain in OldBarriers) if(mountain.Mountain) depth=Math.Max(depth,mountain.Radius-Gap(p,mountain.Center));
        return depth;
    }
    private const int BorderWoods=235;
    private Vector2 DrySite(Vector2 point)
    {
        if(Region(point) is not (GroundKind.Lake or GroundKind.Peak)) return point;
        for(int r=15;r<=300;r+=15)
        for(int i=0;i<24;i++)
        {
            var candidate=Wrap(point+Vector2.FromAngle(i*Mathf.Tau/24)*r);
            if(Bank(candidate)>12 && Crest(candidate)<-8 && !_sites.Exists(s=>Gap(candidate,s.Position)<34)) return candidate;
        }
        return point;
    }
    private void AddWoods()
    {
        // All trees belong to a harvestable stand, including the broadleaf understory.
        int left=BorderWoods;
        var rng=new Random(8117);
        void Plant(Vector2 p,int logs)
        {
            p=Wrap(p);
            if(left==0 || Bank(p)<40 || Crest(p)>-32 || Region(p)==GroundKind.Barren) return;
            // Keep a plantable inner ring on both sides of each starting yard.
            // A forest stand blocks placement up to 105 units from its centre.
            // The western starter grove is fixed on the host's resource side.
            foreach(var home in Valleys)
            {
                float angle=(Near(home,p)-home).Angle();
                float radius=home==Valleys[0] && p.X<home.X ? 181 : 306+24*Mathf.Sin(angle*3+home.Y);
                if(GapSquared(p,home)<radius*radius) return;
            }
            if(Gap(p,new Vector2(809,1015))<178) return;
            if(_sites.Exists(s=>Gap(p,s.Position)<(s.Type==SiteType.Forest?53:99))) return;
            _sites.Add(new Site(SiteType.Forest,p){Owner=0,Remaining=logs});
            left--;
        }
        foreach(var p in new Vector2[]{new(217,320),new(177,366),new(282,330),new(320,268),new(308,211),new(358,484),new(291,533),new(287,595),new(230,593),new(352,640),new(188,543)})
            Plant(p,72);
        for(int i=0;i<10000 && left>0;i++)
        {
            var p=new Vector2(rng.Next(3600),rng.Next(2220));
            float density=Fbm(p,13)+(Region(p)==GroundKind.Jungle?.34f:0);
            if(density<.24f && i<2500) continue;
            Plant(p,96);
            for(int k=0;k<11;k++)
                Plant(p+Vector2.FromAngle(k*2.39996f+rng.NextSingle()*.4f)*(58+6*k),60+6*rng.Next(6));
        }
        if(left>0) throw new InvalidOperationException("Could not place woodland");
    }
}
