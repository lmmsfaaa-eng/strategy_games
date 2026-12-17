using System.Linq;
using System;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private static Color Paint(string hex) => new(hex);

    private void CaptureIndustrialDistrict()
    {
        _sites.RemoveAll(site => site != _warehouse);
        _warehouse.Position = new Vector2(360, 310);
        int index = 0;
        foreach (var type in BuildableSites.Where(type => type != SiteType.Warehouse))
        {
            int slot = index < 5 ? index : index + 1;
            _sites.Add(new Site(type, new Vector2(210 + slot % 4 * 150, 170 + slot / 4 * 140)));
            index++;
        }
        for (int i = 0; i < _workers.Count; i++) _workers[i].Position = new Vector2(315 + i * 18, 380);
        _focus = new Vector2(460, 310);
        _zoom = 13;
        GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-industry.png");
    }

    private static Color FactionTint(long owner) => owner switch
    {
        1 => Paint("#3e8780"), 2 => Paint("#ba654c"), 3 => Paint("#746ea7"),
        4 => Paint("#b69148"), 5 => Paint("#65844e"), _ => Paint("#8f6582")
    };

    private static void DrawIndustry(MeshBuilder mesh, Site site)
    {
        var stone = Paint("#8a8473");
        var steel = Paint("#516164");
        var wood = Paint("#765539");
        var pale = Paint("#c8b796");
        var brick = Paint("#ad7157");
        var light = Paint("#e3bc73");
        var team = FactionTint(site.Owner);
        if(site.Type is SiteType.Gate or SiteType.Wall or SiteType.Tunnel)
        {
            bool passage=site.Type!=SiteType.Wall;
            foreach(float x in new[]{-.31f,.31f})
            {
                mesh.Box(new Vector3(x,.34f,0),new Vector3(.19f,.86f,.36f),stone);
                mesh.Box(new Vector3(x,.78f,0),new Vector3(.22f,.09f,.4f),team);
            }
            if (!passage || site.Type==SiteType.Gate && !site.Open)
                mesh.Box(new Vector3(0,.32f,0),new Vector3(.49f,.72f,.27f),passage?wood:stone);
            mesh.Box(new Vector3(0,.7f,0),new Vector3(.56f,.13f,.32f),passage?wood:stone);
            return;
        }
        if(site.Type==SiteType.Warehouse)
        {
            const float r=1.43f;
            var walls=site.Tier switch {2=>Paint("#a7543e"),3=>Paint("#a7ada9"),_=>wood};
            mesh.Box(new Vector3(0,-.04f,0),new Vector3(2*r,.26f,2*r),pale.Darkened(.14f));
            foreach(float side in new[]{-1f,1f})
            {
                mesh.Box(new Vector3(r*side,.24f,0),new Vector3(.09f,.36f,r*2),walls);
                mesh.Box(new Vector3(side*(r+.28f)/2,.24f,r),new Vector3(r-.28f,.36f,.1f),walls);
                foreach(float z in new[]{-r,r})
                {
                    mesh.Box(new Vector3(r*side,.32f,z),new Vector3(.25f,.7f,.25f),walls);
                    mesh.Pyramid(new Vector3(r*side,.66f,z),.24f,.2f,4,team);
                }
            }
            mesh.Box(new Vector3(0,.24f,-r),new Vector3(2*r,.36f,.09f),walls);
            if(site.Tier==2)
            {
                var mortar=walls.Lightened(.48f);
                for(int row=1;row<=3;row++)
                {
                    float y=.09f+row*.083f;
                    mesh.Box(new Vector3(0,y,-r-.047f),new Vector3(2*r,.012f,.009f),mortar);
                    foreach(float x in new[]{-1.05f,-.42f,.22f,.87f})
                        mesh.Box(new Vector3(x+(row%2)*.16f,y-.039f,-r-.047f),new Vector3(.012f,.073f,.009f),mortar);
                }
            }
            Hall(new Vector3(0,0,-r+.21f),1.18f,.49f, .46f+.19f*site.Tier,walls.Lightened(.25f),team,.23f,true);
            int pileCount=site.Stock.Sum(q=>(q+9)/10);
            int rows=Math.Max(1,(Math.Min(pileCount,80)+9)/10);
            int pile=0;
            for(int i=0;i<site.Stock.Length;i++)
            for(int shipped=0;shipped<site.Stock[i] && pile<80;shipped+=10,pile++)
            {
                int size=Math.Min(10,site.Stock[i]-shipped);
                var origin=new Vector3((pile%10-4.5f)*.244f,.142f,-.47f+(pile/10)*1.68f/rows);
                for(int j=0;j<size;j++)
                    Parcel(mesh,i,origin+Vector3.Up*(.043f*j),.56f);
            }
            return;
        }
        mesh.Box(new Vector3(0,-.11f,0), new Vector3(1.53f,.32f,1.36f), stone);
        mesh.Box(new Vector3(0,.074f,0), new Vector3(1.66f,.12f,1.46f), stone.Lightened(.12f));
        switch (site.Type)
        {
            case SiteType.ClanForge:
                // A flared stack, bronze bands and ivory tusks frame the hearth.
                var copper = Paint("#ba7548");
                var charcoal = Paint("#48484a");
                mesh.Column(new(-.31f,.13f,-.21f),.46f,.62f,charcoal,8,.35f);
                mesh.Column(new(-.31f,.75f,-.21f),.35f,.66f,brick.Darkened(.25f),8,.205f);
                foreach (float h in new[] { .66f, .78f, 1.36f })
                    mesh.Column(new(-.31f,h,-.21f),h>1?.265f:.393f,.09f,copper,8);
                mesh.Column(new(-.31f,1.45f,-.21f),.18f,.015f,Paint("#3b3335"),8);
                mesh.Box(new(-.31f,.325f,.18f),new(.42f,.38f,.08f),charcoal.Darkened(.44f));
                mesh.Box(new(-.31f,.25f,.24f),new(.32f,.2f,.12f),Paint("#ef8240"));
                foreach (float x in new[]{-.63f,.015f})
                    mesh.Pyramid(new(x,.15f,.26f),.12f,.58f,6,Paint("#ede3c4"));
                Hall(new(.43f,0,-.27f),.51f,.72f,.58f,wood,team,.31f);
                mesh.Column(new(.37f,.133f,.38f),.22f,.25f,wood,8);
                mesh.Box(new(.37f,.43f,.38f),new(.41f,.145f,.21f),steel);
                for(int i=0;i<3;i++) mesh.Box(new(.28f+.1f*i,.52f,.38f),new(.082f,.065f,.19f),copper);
                break;
            case SiteType.CaravanInn:
                Hall(new(0,0,-.27f),1.24f,.65f,.79f,pale,Paint("#b76447"),.4f,true);
                mesh.Box(new(0,.8f,.05f),new(1.31f,.08f,.09f),wood);
                for(int stripe=-3;stripe<=3;stripe++)
                {
                    Color fabric = stripe%2==0 ? Paint("#ffdd95") : team;
                    mesh.Box(new(stripe*.20f,.645f,.30f),new(.199f,.08f,.59f),fabric);
                    mesh.Box(new(stripe*.20f,.57f,.58f),new(.199f,.14f,.06f),fabric);
                }
                foreach(float x in new[]{-.62f,.62f})
                {
                    mesh.Column(new(x,.13f,.52f),.045f,.55f,wood);
                    mesh.Column(new(x*.76f,.13f,.36f),.135f,.23f,Paint("#99673e"),8);
                    mesh.Column(new(x*.76f,.30f,.36f),.143f,.04f,steel,8);
                    mesh.Gem(new(x*.76f,.37f,.36f),.114f,light,.57f,7);
                }
                mesh.Column(new(0,.94f,.07f),.088f,.35f,team,8);
                mesh.Pyramid(new(0,1.29f,.07f),.156f,.2f,8,light);
                break;
            case SiteType.WatchTree:
                var bark = Paint("#72503d");
                mesh.Column(new(0,.13f,0),.48f,.23f,bark,8,.22f);
                mesh.Column(new(0,.23f,0),.23f,1.44f,bark,8,.14f);
                for(int i=0;i<7;i++)
                {
                    float angle = Mathf.Tau*i/7;
                    var dir = new Vector3(Mathf.Sin(angle),0,Mathf.Cos(angle));
                    mesh.Gem(dir*.39f+Vector3.Up*.19f,.245f,Paint("#689151"),.57f);
                    mesh.Gem(dir*.42f+Vector3.Up*(1.38f+i%2*.13f),.43f,
                        Paint(i%2==0?"#45805b":"#72a961"),1.04f,7);
                    mesh.Column(dir*.485f+Vector3.Up*.745f,.034f,.21f,pale);
                }
                mesh.Gem(new(0,1.79f,0),.57f,Paint("#96bd68"),1.04f,8);
                mesh.Column(new(0,.68f,0),.58f,.125f,team,10);
                mesh.Column(new(0,.795f,0),.6f,.034f,light,10);
                mesh.Column(new(0,.98f,0),.55f,.054f,pale,10);
                for(int i=0;i<9;i++)
                    mesh.Box(new(-.31f+.053f*i,.21f+i*.056f,.49f),new(.22f,.04f,.12f),pale);
                break;
            case SiteType.Port:
                Hall(new Vector3(-.26f,0,-.16f),.82f,.79f,.55f,pale,team,.32f,true);
                for(int i=0;i<7;i++)
                    mesh.Box(new Vector3(.43f,.18f,-.60f+i*.19f),new Vector3(.46f,.095f,.17f),wood.Lightened(.22f));
                for(int i=0;i<2;i++) mesh.Column(new Vector3(.66f,.13f,i-.52f),.065f,.44f,wood,7);
                mesh.Column(new Vector3(.29f,.18f,-.12f),.048f,.99f,wood,7);
                mesh.Box(new Vector3(.5f,1.11f,-.12f),new Vector3(.58f,.08f,.09f),wood);
                Crate(-.61f,.45f,.25f);
                Crate(-.34f,.42f,.19f);
                break;
            case SiteType.Watchtower:
                mesh.Column(new Vector3(0,.12f,0),.47f,1.05f,site.Tier == 1 ? wood : site.Tier == 2 ? brick : stone,8);
                for(int i=1; i<site.Tier; i++)
                    mesh.Column(new Vector3(0,.21f+i*.31f,0),.495f,.07f,light,8);
                if (site.Tier == 3)
                    for (int i=0;i<8;i++)
                        mesh.Box(new Vector3(.5f*Mathf.Sin(i*Mathf.Pi/4),1.05f,.5f*Mathf.Cos(i*Mathf.Pi/4)),
                            new Vector3(.15f,.3f,.15f),stone.Lightened(.2f));
                Hall(new Vector3(0,.96f,0),.82f,.82f,.53f,wood,team,.43f,false,false);
                for (int i=-1;i<=1;i++)
                    mesh.Box(new Vector3(i*.21f,1.33f,.42f),new Vector3(.09f,.22f,.03f),light);
                mesh.Box(new Vector3(0,.47f,.46f),new Vector3(.25f,.65f,.05f),wood);
                break;
            case SiteType.Barracks:
                var masonry = site.Tier switch { 2 => brick, 3 => stone.Lightened(.21f), _ => wood };
                Hall(new Vector3(0,0,-.27f),1.33f,.55f,.68f,masonry,team,.3f,true);
                if (site.Tier > 1)
                {
                    for (int wing = 0; wing < site.Tier - 1; wing++)
                    {
                        float flank = wing == 0 ? -.60f : .60f;
                        mesh.Column(new Vector3(flank,.15f,-.4f),.215f,1.02f,masonry,8);
                        mesh.Column(new Vector3(flank,1.1f,-.4f),.25f,.09f,light,8);
                        mesh.Pyramid(new Vector3(flank,1.18f,-.4f),.28f,.32f,8,team);
                    }
                }
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    float x = .55f * sign;
                    Hall(new Vector3(x,0,.19f),.39f,.53f,.54f,pale,team.Darkened(.16f),.16f);
                    mesh.Column(new Vector3(x,.13f,.59f),.026f,.85f,wood,6);
                    mesh.Box(new Vector3(x-sign*.1f,.86f,.59f),new Vector3(.2f,.22f,.027f),team);
                    mesh.Box(new Vector3(x-sign*.1f,.86f,.61f),new Vector3(.05f,.22f,.013f),light);
                }
                break;
            case SiteType.Farm:
                Hall(new Vector3(-.36f,0,-.16f), .73f,.75f,.48f,pale,Paint("#b95738"),.27f);
                for (int i = 0; i < 5; i++)
                    mesh.Box(new Vector3(.08f+i*.145f,.21f,.02f),new Vector3(.11f,.17f,1.13f),Paint(i%2==0 ? "#f1bc50" : "#c69236"));
                mesh.Column(new Vector3(-.6f,.13f,.48f),.14f,.3f,wood,8);
                break;
            case SiteType.Market:
                Hall(new Vector3(0,0,-.32f),1.3f,.53f,.59f,pale,team,.27f,true);
                for(int k=0;k<7;k++)
                    mesh.Box(new Vector3((k-3)*.19f,.65f,.23f),new Vector3(.19f,.075f,.62f),k%2==0?brick:pale);
                foreach(float x in new[]{-.57f,.57f}) mesh.Column(new Vector3(x,.1f,.45f),.03f,.56f,wood,5);
                for(int k=0;k<4;k++) Crate(-.44f+k*.3f,.42f,.23f);
                break;
            case SiteType.Workshop:
                Hall(new Vector3(-.22f,0,-.10f), .85f, .97f, .55f, wood.Lightened(.13f), Paint("#766449"), .25f);
                mesh.Box(new Vector3(.42f,.31f,.16f), new Vector3(.49f,.08f,.57f), wood);
                foreach (float x in new[] { .27f, .45f, .62f })
                for (int tier = 0; tier < 2; tier++)
                    mesh.Box(new Vector3(x,.16f + tier * .11f,.27f), new Vector3(.13f,.11f,.61f),
                        wood.Lerp(light, .14f + tier * .17f));
                break;
            case SiteType.Kiln:
                for (int i = 0; i < 2; i++)
                {
                    var p = new Vector3(-.42f + i * .63f,.10f,-.11f);
                    mesh.Column(p, .32f,.36f, brick.Darkened(.29f), 9);
                    mesh.Pyramid(p + Vector3.Up * .36f, .32f,.36f, 9, brick);
                    Stack(p.X, p.Z, .56f, .10f, .27f);
                    mesh.Box(p + new Vector3(0,.14f,.31f), new Vector3(.24f,.26f,.05f), steel.Darkened(.4f));
                }
                break;
            case SiteType.Foundry:
                Hall(new Vector3(0,0,.06f), 1.42f, 1.03f, .67f, brick, steel, .18f, true);
                Stack(-.43f,-.35f,.78f,.16f,.64f);
                Stack(.39f,-.28f,.60f,.11f,.44f);
                mesh.Box(new Vector3(0,.31f,.596f), new Vector3(.34f,.16f,.025f), Paint("#d4934e"));
                break;
            case SiteType.AlloyWorks:
                Hall(new Vector3(-.27f,0,0), .76f, 1.0f, .59f, pale, Paint("#536e61"), .21f);
                for (int i = 0; i < 2; i++) Tank(.35f, -.27f + i * .53f, .235f, .65f - i * .09f, Paint("#799382"));
                break;
            case SiteType.Toolworks:
                Hall(Vector3.Zero, 1.26f, .89f, .55f, pale, Paint("#92684b"), .28f);
                mesh.Box(new Vector3(.47f,.28f,.54f), new Vector3(.39f,.08f,.24f), steel);
                mesh.Box(new Vector3(.42f,.37f,.55f), new Vector3(.12f,.12f,.13f), steel.Lightened(.2f));
                Stack(-.54f,-.23f,.53f,.09f,.40f);
                break;
            case SiteType.MachineWorks:
                for (int i = 0; i < 3; i++)
                    Hall(new Vector3(-.47f + i * .47f,0,-.03f), .43f, 1.15f, .64f + i * .06f,
                        pale.Darkened(.13f), steel.Lightened(.12f), .26f, i == 1, i != 1);
                break;
            case SiteType.ArmorWorks:
                Hall(new Vector3(0,0,-.12f), 1.42f, .89f, .65f, stone.Lightened(.29f), steel, .13f, true);
                for (int i = 0; i < 3; i++)
                    mesh.Box(new Vector3(.20f + i * .135f,.18f + i * .04f,.53f), new Vector3(.25f,.05f,.43f),
                        steel.Lightened(.11f + i * .07f));
                break;
            case SiteType.EngineWorks:
                Hall(new Vector3(-.17f,0,0), .96f, 1.05f, .75f, brick.Lightened(.18f), Paint("#6d6258"), .23f, true);
                Tank(.53f,-.18f,.22f,.74f,steel.Lightened(.28f));
                Stack(-.40f,-.30f,.85f,.10f,.43f);
                break;
            case SiteType.Assembly:
                Hall(new Vector3(0,0,-.16f), 1.46f, .92f, .66f, pale, team.Darkened(.17f), .32f, true);
                foreach (float x in new[] { -.59f, .59f })
                    mesh.Box(new Vector3(x,.39f,.52f), new Vector3(.09f,.67f,.09f), Paint("#ad8f53"));
                mesh.Box(new Vector3(0,.73f,.52f), new Vector3(1.26f,.09f,.10f), Paint("#bb9954"));
                mesh.Box(new Vector3(.22f,.52f,.52f), new Vector3(.047f,.32f,.047f), steel);
                break;
            case SiteType.Brickworks:
                Hall(new Vector3(-.19f,0,-.14f), 1.04f, .80f, .55f, brick, Paint("#935d48"), .16f);
                Stack(.54f,-.24f,.18f,.13f,.98f);
                for (int i = 0; i < 6; i++)
                    mesh.Box(new Vector3(-.53f + (i % 3) * .31f,.18f + (i / 3) * .09f,.47f),
                        new Vector3(.265f,.077f,.23f), brick.Lerp(light, (i % 3) * .10f));
                break;
            case SiteType.Fuelworks:
                Tank(-.40f,-.14f,.32f,.74f,Paint("#748581"));
                Tank(.29f,-.15f,.28f,.57f,Paint("#82918b"));
                Tank(.37f,.40f,.17f,.28f,Paint("#ac8654"));
                mesh.Box(new Vector3(-.04f,.61f,-.15f), new Vector3(.53f,.062f,.071f), steel);
                break;
        }
        mesh.Box(new Vector3(-.69f,.53f,.63f), new Vector3(.029f,.84f,.029f), wood.Darkened(.26f));
        mesh.Box(new Vector3(-.57f,.82f,.63f), new Vector3(.22f,.17f,.035f), team);

        void Hall(Vector3 p, float w, float d, float h, Color wall, Color roof, float rise, bool wideDoor = false, bool door = true)
        {
            mesh.Box(p + Vector3.Up * (h / 2 + .06f), new Vector3(w, h - .12f, d), wall);
            mesh.Box(p + Vector3.Up * .18f, new Vector3(w + .014f,.045f,d + .014f), stone);
            var gable = wall.Darkened(.17f);
            float x = w / 2 + .07f, z = d / 2 + .065f;
            mesh.Tri(p + new Vector3(-w / 2,h,d / 2), p + new Vector3(w / 2,h,d / 2),
                p + new Vector3(0,h + rise,d / 2), Vector3.Back, gable);
            mesh.Tri(p + new Vector3(-w / 2,h,-d / 2), p + new Vector3(w / 2,h,-d / 2),
                p + new Vector3(0,h + rise,-d / 2), Vector3.Forward, gable);
            foreach (float side in new[] { -1f, 1f })
            {
                mesh.Quad(p + new Vector3(side * x,h,-z), p + new Vector3(side * x,h,z),
                    p + new Vector3(0,h + rise,z), p + new Vector3(0,h + rise,-z), Vector3.Up, roof.Lightened(side < 0 ? .06f : 0));
                mesh.Box(p + new Vector3(side * x,h - .018f,0), new Vector3(.057f,.06f,2 * z), roof.Darkened(.19f));
            }
            mesh.Box(p + new Vector3(0,h + rise,0), new Vector3(.04f,.045f,z * 2), roof.Lightened(.1f));
            if (door)
            {
                float width = w * (wideDoor ? .51f : .31f);
                mesh.Box(p + new Vector3(0,.31f,d / 2), new Vector3(width,.43f,.064f), wood.Darkened(.24f));
                mesh.Box(p + new Vector3(0,.526f,d / 2 + .025f), new Vector3(width + .08f,.053f,.068f), wood);
            }
            foreach (float side in new[] { -1f, 1f })
            {
                mesh.Box(p + new Vector3(w * .34f * side,h * .72f,d / 2 + .012f),
                    new Vector3(w * .14f,.131f,.024f), steel.Darkened(.18f));
                mesh.Box(p + new Vector3(w * .34f * side,h * .72f + .024f,d / 2 + .026f),
                    new Vector3(w * .10f,.049f,.014f), light.Darkened(.13f));
            }
        }

        void Stack(float x, float z, float baseY, float radius, float height)
        {
            mesh.Column(new Vector3(x,baseY,z), radius, height, brick.Darkened(.30f), 7, radius * .72f);
            mesh.Column(new Vector3(x,baseY + height - .038f,z), radius * .88f, .07f, steel, 7);
            mesh.Column(new Vector3(x,baseY + height + .033f,z), radius * .61f, .009f, steel.Darkened(.50f), 7);
        }

        void Tank(float x, float z, float radius, float height, Color tint)
        {
            Vector3 p = new(x,.13f,z);
            mesh.Column(p, radius, height, tint, 9);
            mesh.Column(p + Vector3.Up * height, radius, .13f, tint.Lightened(.15f), 9, radius * .38f);
            for (int i = 1; i <= 2; i++)
                mesh.Column(p + Vector3.Up * (height * i / 3), radius * 1.032f, .028f, steel, 9, 0);
        }

        void Crate(float x, float z, float side)
        {
            mesh.Box(new Vector3(x,.17f + side / 2,z), new Vector3(side,side,side), wood.Lightened(.2f));
            mesh.Box(new Vector3(x,.17f + side / 2,z + side / 2), new Vector3(side * .18f,side,.014f), wood);
        }
    }
}
