using Godot;
using System;
using System.Linq;

namespace IH.Client;

public partial class Kuzua
{
    private static readonly string[] ParcelColors = { "#995332","#aaaea2","#d9a758","#b36850","#434251","#7ab78f","#664c44","#90b3d0","#ad8acc","#ebaf6a","#6d928c","#737fa0","#cd744d","#728669","#b94d32","#d4a344" };
    private static void Parcel(MeshBuilder m,int g,Vector3 p,float scale)
    {
        Color c=Paint(ParcelColors[g]);
        if(g is 1 or 3 or 4 or 5 or 6) {
            m.Gem(p,.13f*scale,c,.73f,6);
            m.Gem(p+Vector3.Right*.08f*scale,.08f*scale,c.Lightened(.15f),.9f,5);
        }
        else if(g==15) m.Column(p-Vector3.Up*.055f*scale,.085f*scale,.14f*scale,c,9);
        else {
            m.Box(p,new Vector3(.28f,.1f,.18f)*scale,c);
            foreach(int side in new[]{-1,1}) m.Box(p+Vector3.Right*side*.086f*scale,new Vector3(.024f,.11f,.19f)*scale,c.Darkened(.33f));
        }
    }
    private static void DisplayCargo(MeshInstance3D wagon,Shipment cart)
    {
        if(wagon.HasMeta("returning") && wagon.GetMeta("returning").AsBool()==cart.Returning) return;
        wagon.SetMeta("returning",cart.Returning);
        foreach(var child in wagon.GetChildren()) child.QueueFree();
        if(cart.Amount<=0) return;
        var model=new MeshBuilder();
        int k=0;
        var load=LoadOf(cart);
        for(int g=0;g<load.Length;g++)
        for(int j=0;j<Math.Min(3,(load[g]+5)/6);j++,k++)
            Parcel(model,g,new Vector3((k%2-.5f)*.2f,.54f+.078f*(k/8),(k/2%4-1.5f)*.15f),.71f);
        wagon.AddChild(new MeshInstance3D {Mesh=model.Commit(),MaterialOverride=TerrainMaterial});
    }

    private bool Working(Site s)
    {
        if(!s.Ready) return false;
        if (Recipes.TryGetValue(s.Type,out var r))
        {
            r=ActiveRecipe(s,r);
            bool Linked(Worker w) => w.Owner==s.Owner && w.Health>0 && !w.Aboard;
            bool Supply(CargoNeed input) => s.Stock[input.Good]>=input.Count || _workers.Any(w =>
                Linked(w) && w.Destination==s &&
                (w.Cargo==input.Good && w.Amount>0 ||
                 w.Source is {Ready:true} source && ExtractedGood(source.Type)==input.Good && source.Remaining>0 ||
                 w.Source is {Ready:true} vendor && FreeStock(vendor,input.Good)>0 &&
                 RouteDemand(vendor,s).Any(c=>c.Good==input.Good)));
            bool Drain() => _workers.Any(w=>Linked(w) && w.Source==s && w.Destination is { } target &&
                Room(target,r.Output)>0 && RouteDemand(s,target).Any(c=>c.Good==r.Output && target.Stock[c.Good]<c.Count));
            return r.Input.All(Supply) && (s.Stock[r.Output]<Capacity || Drain());
        }
        return s.Type switch {
            SiteType.WatchTree=>true,
            SiteType.CaravanInn=>_workers.Any(w=>w.Owner==s.Owner && w.Health>0 && w.Amount>0 && !w.Aboard),
            SiteType.ClanForge=>_sites.Any(f=>f.Owner==s.Owner && f.Ready &&
                (f.Type is SiteType.Foundry or SiteType.ArmorWorks or SiteType.Toolworks) && HasInputs(f,Recipes[f.Type])),
            SiteType.Port=>s.BoatLeft>0 || s.Boats>0,
            SiteType.Farm=>_workers.Any(w=>w.Owner==s.Owner && w.Health>0),
            SiteType.Barracks=>s.UpgradeLeft>0 || s.Course!=0 || s.Recruits.Count>0,
            SiteType.Warehouse=>s.UpgradeLeft>0 || s.Recruits.Count>0 || _workers.Any(w=>w.Source==s || w.Destination==s),
            SiteType.Watchtower=>s.Reload>0,
            SiteType.Market=>_shipments.Any(c=>c.Partner==s.Owner || c.Owner==s.Owner),
            _=>false
        };
    }
    private static bool Smoke(SiteType t)=>t is SiteType.ClanForge or SiteType.Foundry or SiteType.Kiln or SiteType.Brickworks or SiteType.EngineWorks;
    private static bool Rotor(SiteType t)=>t is SiteType.Farm or SiteType.MachineWorks or SiteType.Workshop or SiteType.AlloyWorks;
    private void AddActivity(Site s,Node3D node)
    {
        if(s.Type is SiteType.Gate or SiteType.Wall or SiteType.Tunnel) return;
        var m=new MeshBuilder();
        if(Smoke(s.Type)) {
            for(int i=0;i<3;i++) m.Gem(new Vector3(.05f*i,.155f*i,0),.10f+.036f*i,Paint("#cbc7bb"),1,7);
        } else if(s.Type==SiteType.WatchTree) {
            m.Gem(Vector3.Zero,.092f,Paint("#f9f6b2"),1.35f,6);
            m.Column(Vector3.Up*.102f,.061f,.032f,Paint("#cf933c"));
        } else if(s.Type==SiteType.CaravanInn) {
            Parcel(m,(int)GoodsId.Boards,Vector3.Zero,.86f);
        } else if(Rotor(s.Type)) {
            int blades=s.Type==SiteType.Farm?4:s.Type==SiteType.Workshop?9:7;
            for(int i=0;i<blades;i++) {
                m.Xf=new Transform3D(new Basis(Vector3.Back,i*Mathf.Tau/blades),Vector3.Zero);
                m.Box(Vector3.Up*.155f,new Vector3(.074f,.235f,.04f),Paint(blades==4?"#fff0ba":"#bd8d56"));
            }
            m.Xf=Transform3D.Identity;
            m.Gem(Vector3.Zero,blades==4?.068f:.18f,Paint("#675345"),1,8);
        } else {
            var color=s.Type is SiteType.Toolworks or SiteType.ArmorWorks or SiteType.Assembly ? "#6a6e75":"#ffe290";
            m.Box(Vector3.Zero,new Vector3(.22f,.14f,.13f),Paint(color));
        }
        var part=Model(m.Commit(),node);
        part.Name="Motion";
        part.Hide();
    }
    private void AnimateSite(Site s,Node3D node,bool seen)
    {
        if(ExtractedGood(s.Type)>=0 || !s.Ready || node.GetNodeOrNull<Node3D>("Motion") is not {} part) return;
        bool on=seen && (IsAuthority?Working(s):s.Active);
        part.Visible=on || Rotor(s.Type);
        if(!part.Visible) return;
        float t=Time.GetTicksMsec()*.001f+s.Position.X;
        float rise=(t%1.4f)*.38f,beat=.5f+.5f*Mathf.Sin(t*5);
        if(on && Rotor(s.Type)) part.Rotation=new Vector3(0,0,t*(s.Type==SiteType.Farm?1.3f:4));
        part.Position=s.Type switch {
            SiteType.ClanForge=>new(-.31f,1.48f+rise,-.21f),
            SiteType.CaravanInn=>new(.27f*Mathf.Sin(t*1.32f),.24f,.49f),
            SiteType.WatchTree=>new(.66f*Mathf.Cos(t),.995f+.13f*Mathf.Sin(2*t),.66f*Mathf.Sin(t)),
            SiteType.Foundry=>new(-.43f,1.47f+rise,-.35f),
            SiteType.Kiln=>new(-.4f,.93f+rise,-.11f),
            SiteType.EngineWorks=>new(-.4f,1.36f+rise,-.30f),
            SiteType.Brickworks=>new(.54f,1.19f+rise,-.24f),
            SiteType.Farm=>new(-.35f,.61f,.27f),
            SiteType.Workshop=>new(.4f,.45f,.37f),
            SiteType.AlloyWorks=>new(.4f,.54f,.56f),
            SiteType.MachineWorks=>new(-.28f,.61f,.59f),
            SiteType.Toolworks=>new(.43f,.5f+beat*.19f,.56f),
            SiteType.ArmorWorks=>new(.36f,.38f+beat*.25f,.56f),
            SiteType.Assembly=>new(.45f*Mathf.Sin(t),.62f,.53f),
            SiteType.Fuelworks=>new(.3f,.87f+beat*.055f,-.15f),
            SiteType.Port=>new(.41f,.85f+.28f*beat,-.12f),
            SiteType.Market=>new(.42f*Mathf.Sin(t),.27f,.56f),
            SiteType.Warehouse=>new(.24f,.39f,-.92f),
            SiteType.Watchtower=>new(0,1.56f,0),
            _=>new(0,.41f,.55f)
        };
        if(Smoke(s.Type)) part.Scale=Vector3.One*(.7f+.43f*Mathf.Sin(t*4.49f));
    }
}
