using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private SubViewport _worldView = null!;
    private Node3D _land = null!;
    private Camera3D _camera = null!;
    private readonly Dictionary<Site, (Node3D Node, int Look)> _siteModels = new();
    private readonly Dictionary<int, MeshInstance3D> _wagons = new();
    private Mesh? _wagon, _boat;
    private Vector2 _focus = new(560, 365);
    private float _zoom = 10;
    private Vector3 Ground(Vector2 p)
    {
        var xz = Near(_focus, p) / 50;
        return new Vector3(xz.X, WalkHeight(xz.X, xz.Y), xz.Y);
    }
    private Vector2 ScreenAt(Vector2 p) => _camera.UnprojectPosition(Ground(p));

    private Vector2 GroundAt(Vector2 pixel)
    {
        var origin = _camera.ProjectRayOrigin(pixel);
        var direction = _camera.ProjectRayNormal(pixel);
        var hit = origin + direction * (-origin.Y / direction.Y);
        for (int i = 0; i < 28; i++)
            hit = origin + direction * ((WalkHeight(hit.X, hit.Z) - origin.Y) / direction.Y);
        if (Math.Abs(hit.Y-WalkHeight(hit.X,hit.Z))>.002f)
        {
            float lo=(-4-origin.Y)/direction.Y,hi=(4-origin.Y)/direction.Y;
            for(int k=0;k<22;k++)
            {
                float mid=(lo+hi)*.5f;
                hit=origin+direction*mid;
                if(hit.Y<WalkHeight(hit.X,hit.Z)) lo=mid; else hi=mid;
            }
        }
        return new Vector2(hit.X, hit.Z) * 50;
    }

    private static readonly StandardMaterial3D TerrainMaterial = new()
    {
        VertexColorUseAsAlbedo = true, VertexColorIsSrgb = true, Roughness = .92f
    };

    private MeshInstance3D Model(Mesh? mesh, Node3D? parent = null)
    {
        var model = new MeshInstance3D { Mesh = mesh, MaterialOverride = TerrainMaterial };
        (parent ?? _land).AddChild(model);
        return model;
    }

    private void SetupScene()
    {
        _worldView = new SubViewport { OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            Msaa3D = Viewport.Msaa.Msaa4X, Size = new Vector2I(1280, 720) };
        AddChild(_worldView);
        _land = new Node3D();
        _worldView.AddChild(_land);
        _land.AddChild(new WorldEnvironment { Environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("#304745"),
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color("#baceda"),
            AmbientLightEnergy = .39f, SsaoEnabled = true,
            FogEnabled = true, FogLightColor = new Color("#9fb6a9"), FogDensity = .0035f
        } });
        _land.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-52, -28, 0),
            LightColor = new Color("#fff0d2"), LightEnergy = 1.0f, ShadowEnabled = true, ShadowBlur=1.65f, ShadowNormalBias=.45f });
        _camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Current = true };
        _land.AddChild(_camera);
        ResetTerrain();
        var cart = new MeshBuilder();
        cart.Box(new Vector3(0,.22f,0), new Vector3(.51f,.12f,.77f), Paint("#8c6544"));
        cart.Box(new Vector3(0,.39f,0), new Vector3(.43f,.23f,.59f), Paint("#b48957"));
        foreach (float x in new[] { -.21f, .21f })
        {
            cart.Box(new Vector3(x,.49f,0), new Vector3(.045f,.095f,.65f), Paint("#735539"));
            cart.Box(new Vector3(x,.23f,.50f), new Vector3(.043f,.043f,.34f), Paint("#765b3f"));
        }
        foreach (float x in new[] { -.27f, .27f })
        foreach (float z in new[] { -.23f, .23f })
        {
            const float wheelRadius = .128f;
            cart.Xf = new Transform3D(new Basis(Vector3.Back, Mathf.Pi / 2), new Vector3(x + .026f,.134f,z));
            cart.Column(Vector3.Zero, wheelRadius, .055f, Paint("#4c4033"), 9);
            cart.Column(new Vector3(0, .057f, 0), .048f, .012f, Paint("#a68e68"), 8);
        }
        cart.Xf = Transform3D.Identity;
        DrawDraftMule(cart);
        _wagon = cart.Commit();
        _boat = BoatModel();
        _patrolHull=PatrolModel();
        UpdateScene(0);
    }

    private static void DrawDraftMule(MeshBuilder cart)
    {
        var coat = Paint("#8a6d53");
        var mane = Paint("#483a31");
        cart.Box(new Vector3(0,.284f,.81f), new Vector3(.23f,.22f,.42f), coat);
        cart.Box(new Vector3(0,.379f,.996f), new Vector3(.14f,.23f,.14f), coat.Darkened(.1f));
        cart.Box(new Vector3(0,.454f,1.078f), new Vector3(.14f,.117f,.22f), coat.Lightened(.12f));
        cart.Box(new Vector3(0,.424f,1.17f), new Vector3(.12f,.076f,.06f), Paint("#c3a182"));
        cart.Box(new Vector3(0,.467f,.939f), new Vector3(.087f,.113f,.065f), mane);
        cart.Box(new Vector3(0,.245f,.572f), new Vector3(.073f,.18f,.058f), mane);
        cart.Box(new Vector3(0,.304f,.78f), new Vector3(.239f,.206f,.045f), Paint("#564438"));
        foreach (float x in new[] { -.07f, .07f })
        {
            cart.Pyramid(new Vector3(x * .66f,.50f,1.026f), .028f,.11f,4, coat);
            foreach (float z in new[] { .68f, .96f })
            {
                cart.Box(new Vector3(x,.131f,z), new Vector3(.050f,.218f,.056f), coat.Darkened(.13f));
                cart.Box(new Vector3(x,.028f,z + .008f), new Vector3(.053f,.048f,.068f), mane);
            }
        }
    }

    private void ResetTerrain()
    {
        _terrainModel?.QueueFree();
        foreach (var model in _siteModels.Values) model.Node.QueueFree();
        _siteModels.Clear();
        BuildLandscape();
    }

    private void VerifyTerrainProjection()
    {
        float worstError = 0;
        foreach (var map in Enum.GetValues<MapKind>())
        {
            ChooseMap(map);
            UpdateScene(0);
            for (int x = 50; x <= 1150; x += 75)
            for (int y = 100; y <= 690; y += 55)
            {
                var location = new Vector2(x, y);
                worstError = Math.Max(worstError, Gap(GroundAt(ScreenAt(location)), location));
            }
        }
        ChooseMap(MapKind.World);
        var start = new Vector2(1188,734);
        var end = new Vector2(12,6);
        bool seam = Gap(start,end) < 28 && Travel(start,end,100,1) == end;
        bool lakes = Cross(new Vector2(1090,445), new Vector2(122,445), 0);
        bool hills = Cross(new Vector2(751,68), new Vector2(975,68), 2);
        _sites.Add(new Site(SiteType.Toolworks, new Vector2(630,365)) { Owner = 1 });
        bool unlocked = Travel(new Vector2(780,68), new Vector2(850,68), 30,1).X > 790;
        GD.Print($"World: wrap={seam}, lake={lakes}, mountain={hills}, pass={unlocked}");
        if (!seam || !lakes || !hills || !unlocked) { GetTree().Quit(1); return; }

        bool Cross(Vector2 current, Vector2 target, int index)
        {
            var obstacle = Obstacles[index];
            for (int i = 0; i < 200 && current != target; i++)
            {
                current = Travel(current, target, 9, 1);
                if (Gap(current, obstacle.Center) < obstacle.Radius) return false;
            }
            return current == target;
        }
        GD.Print($"Landscape: ground picking max error={worstError:F4} map units");
        GetTree().Quit(worstError < .2f ? 0 : 1);
    }

    private void DrawOreDeposit(MeshBuilder mesh, Site site, int clusters)
    {
        if (clusters == 0) return;

        var origin = Ground(site.Position);
        var saved = mesh.Xf;
        Cluster(Vector2.Zero, 1f, 0f);
        for (int i = 0; i < clusters - 1; i++)
        {
            float angle = .5f + i * 2.4f;
            var offset = Vector2.FromAngle(angle) * (.43f + i * .035f);
            Cluster(offset, .48f - i * .035f, angle);
        }
        mesh.Xf = saved;

        void Cluster(Vector2 offset, float scale, float turn)
        {
            var height = Ground(site.Position + offset * 50).Y - origin.Y;
            var center = new Vector3(offset.X, height, offset.Y);
            var basis = new Basis(Vector3.Up, turn).Scaled(Vector3.One * scale);
            mesh.Xf = saved * new Transform3D(basis, center);
            switch (site.Type)
            {
                case SiteType.IronMine:
                    // Broken rust-red strata sandwich a band of dark hematite.
                    mesh.Xf *= new Transform3D(
                        new Basis(Vector3.Back, .19f).Scaled(new Vector3(1.25f, 1f, .78f)),
                        Vector3.Zero);
                    mesh.Column(new Vector3(0, -.12f, 0), .39f, .28f, Paint("#9c4935"), 5, .35f);
                    mesh.Column(new Vector3(0, .16f, 0), .35f, .11f, Paint("#4c3840"), 5, .32f);
                    mesh.Column(new Vector3(0, .27f, 0), .32f, .19f, Paint("#ba6046"), 5, .23f);
                    mesh.Column(new Vector3(-.23f, -.07f, .33f), .20f, .26f, Paint("#bb7351"), 5, .13f);
                    break;
                case SiteType.CoalMine:
                    // Broad, stepped plates with graphite edges.
                    mesh.Xf *= new Transform3D(
                        new Basis(Vector3.Right, -.12f).Scaled(new Vector3(1.28f, 1f, .84f)),
                        Vector3.Zero);
                    mesh.Column(new Vector3(0, -.10f, 0), .46f, .21f, Paint("#2e3039"), 6, .44f);
                    mesh.Column(new Vector3(-.06f, .10f, -.03f), .36f, .11f, Paint("#535961"), 6, .33f);
                    mesh.Column(new Vector3(-.14f, .20f, -.10f), .25f, .10f, Paint("#363943"), 6, .20f);
                    mesh.Column(new Vector3(.26f, -.09f, .32f), .21f, .23f, Paint("#414650"), 5, .16f);
                    break;
                case SiteType.NickelMine:
                    // Upright spears with silver-green faces rise out of a dark host rock.
                    mesh.Column(new Vector3(0, -.13f, 0), .41f, .28f, Paint("#3b5654"), 6, .29f);
                    Spear(new Vector3(-.09f, .09f, -.04f), .17f, .48f, Paint("#79b5a7"));
                    Spear(new Vector3(.17f, .03f, .11f), .13f, .32f, Paint("#a8cbb9"));
                    Spear(new Vector3(-.23f, .01f, .19f), .11f, .23f, Paint("#649789"));
                    break;
            }
        }

        void Spear(Vector3 foot, float radius, float height, Color color)
        {
            mesh.Column(foot, radius, height, color, 5, radius * .78f);
            mesh.Pyramid(foot + Vector3.Up * height, radius * .78f, radius * .9f, 5, color.Lightened(.14f));
        }
    }

    private void UpdateScene(double dt)
    {
        _worldView.Size = new Vector2I(Math.Max(1,(int)Size.X), Math.Max(1,(int)Size.Y));
        if (_catalog == null && GetViewport().GuiGetFocusOwner() is not LineEdit)
        {
            var direction = new Vector2((Input.IsKeyPressed(Key.D) ? 1 : 0) - (Input.IsKeyPressed(Key.A) ? 1 : 0),
                (Input.IsKeyPressed(Key.S) ? 1 : 0) - (Input.IsKeyPressed(Key.W) ? 1 : 0));
            _focus = Wrap(_focus + direction.Normalized().Rotated(-_orbit) * (float)dt * 420);
        }

        var target = Ground(_focus);
        _camera.Position = target + new Vector3(2.2f, 16, 12).Rotated(Vector3.Up,_orbit);
        _camera.LookAt(target);
        _camera.Size = Mathf.Min(_zoom, ZoomLimit);
        for (int index = 0; index < _sites.Count; index++)
        {
            var site = _sites[index];
            var visibility = LocalKnowledge(site);
            _siteModels.TryGetValue(site, out var prior);
            if (visibility is SiteKnowledge.Hidden or SiteKnowledge.TradePost || site.Type==SiteType.Forest && GapSquared(site.Position,_focus)>Mathf.Pow(_camera.Size*65+145,2))
            {
                prior.Node?.Hide();
                continue;
            }
            MapSite? remembered = IsAuthority && visibility == SiteKnowledge.Remembered ? SiteIntel(LocalOwner, index) : null;
            bool complete = remembered?.Ready ?? site.Ready;
            int remaining = remembered?.Remaining ?? site.Remaining;
            bool ore = OreMine(site.Type);
            int look = site.Type == SiteType.Forest ? Math.Min(20, (remaining + 5) / 6) : complete ? site.Tier : (remembered?.Wear ?? site.Wear) > 0 ? -1 : 0;
            if (site.Type == SiteType.Quarry || ore)
            {
                look = Math.Clamp((remaining + 15) / 16, 0, 15);
                if (ore && look > 0) look = 1 + look / 3;
            }
            if(site.Type==SiteType.Warehouse && complete) look=site.Stock.Aggregate(31*site.Tier+site.Yard,(hash,v)=>unchecked(hash*37+v));
            if(site.Type==SiteType.Gate && complete && site.Open) look=5;
            if (prior.Node != null && prior.Look == look)
            {
                prior.Node.Position = Ground(site.Position);
                prior.Node.Show();
                AnimateSite(site,prior.Node,visibility==SiteKnowledge.Seen);
                continue;
            }
            prior.Node?.QueueFree();
            var mesh = new MeshBuilder { ContactShade = .18f };
            if (site.Type == SiteType.Forest)
            {
                DrawWoodland(mesh,site,look);
                for (int i = 0; i < Math.Min(3, 8 - look); i++)
                {
                    var p = new Vector3(i * .23f - .25f, 0, .44f + .1f * Mathf.Sin(i * 2));
                    p.Y = Ground(site.Position + new Vector2(p.X, p.Z) * 50).Y - Ground(site.Position).Y - .02f;
                    mesh.Column(p, .082f, .12f, Paint("#8c6c46"), 6, .076f);
                    mesh.Column(p + Vector3.Up * .117f, .065f, .012f, Paint("#bea178"), 6);
                }
            }
            else if (ore)
                DrawOreDeposit(mesh, site, look);
            else if (site.Type == SiteType.Quarry)
            {
                for (int i = 0; i < look; i++)
                    mesh.Gem(new Vector3(Mathf.Sin(i * 2.4f) * .44f,.13f,Mathf.Cos(i * 2.4f) * .42f),
                        .24f + i % 3 * .1f, Paint("#91958b"), .8f, 5);
            }
            else if (!complete && look == -1)
            {
                mesh.Box(new Vector3(0,.03f,0),new Vector3(1.45f,.08f,1.2f),Paint("#554a43"));
                for (int i=0;i<12;i++) mesh.Gem(new Vector3(Mathf.Sin(i*3.7f)*.54f,.1f,Mathf.Cos(i*1.7f)*.42f),.15f+i%3*.065f,Paint(i%2==0 ? "#726b63" : "#433832"),.7f,5);
            }
            else if (!complete)
            {
                mesh.Box(new Vector3(0,.05f,0), new Vector3(1.35f,.1f,1.10f), Paint("#b39a6b"));
                for (int i = -2; i <= 2; i++)
                    mesh.Box(new Vector3(i * .23f,.13f,0), new Vector3(.08f,.15f,1.1f), Paint("#8b6242"));
            }
            else if(site.Type==SiteType.Warehouse && LocalOwner!=site.Owner)
                DrawIndustry(mesh,new Site(site.Type,site.Position){Tier=site.Tier,Yard=site.Yard,Owner=site.Owner});
            else DrawIndustry(mesh, site);
            var node = Model(mesh.Commit());
            node.Position = Ground(site.Position);
            if (site.Type==SiteType.Port && complete)
            {
                var dir = Near(site.Position,Berth(site))-site.Position;
                node.Rotation = new Vector3(0,Mathf.Atan2(-dir.Y,dir.X),0);
                var pier = new MeshBuilder();
                float span=dir.Length()/50;
                for (float x=.73f;x<span;x+=.14f)
                {
                    pier.Box(new Vector3(x,.12f,0),new Vector3(.131f,.073f,.43f),Paint("#a67b54"));
                    if (x+.28f>=span || x<.9f)
                        foreach(float z in new[]{-.18f,.18f})
                            pier.Column(new Vector3(x,-.6f,z),.038f,.84f,Paint("#664c35"),6);
                }
                if (span>.73f) node.AddChild(new MeshInstance3D { Mesh=pier.Commit() });
            }
            _siteModels[site] = (node, look);
            if(complete && ExtractedGood(site.Type)<0) AddActivity(site,node);
        }
        foreach (var worker in _workers)
        {
            if (!VisibleToLocal(worker))
            {
                if (_people.TryGetValue(worker, out var hidden)) hidden.Root.Hide();
                continue;
            }
            if (!_people.TryGetValue(worker, out var view)) _people.Add(worker, view = SpawnPawn(worker));
            UpdatePawn(worker, view, (float)dt);
        }
        var visible = new HashSet<int>();
        foreach (var shipment in _shipments)
        {
            if (!CaravanVisible(shipment)) continue;
            visible.Add(shipment.Id);
            var goal = Ground(PositionOf(shipment));
            if (shipment.Home >= 0) goal.Y = WaterLevel + .01f;
            if (!_wagons.TryGetValue(shipment.Id, out var wagon))
            {
                _wagons.Add(shipment.Id, wagon = Model(shipment.Patrol ? _patrolHull : shipment.Home>=0 ? _boat : _wagon));
                wagon.Position = goal;
                if (shipment.Owner == LocalOwner)
                {
                    var path = _sites[shipment.Target].Position - PositionOf(shipment);
                    wagon.Rotation = new Vector3(0, Mathf.Atan2(path.X, path.Y), 0);
                }
            }
            var hull=shipment.Patrol ? _patrolHull : shipment.Home>=0 ? _boat : _wagon;
            if (wagon.Mesh!=hull) wagon.Mesh=hull;
            var next = wagon.Position.DistanceSquaredTo(goal) > 2 ? goal : wagon.Position.MoveToward(goal, (float)dt * (shipment.Patrol ? 2.1f : shipment.Home>=0 ? 1.8f : 1.4f));
            var step = next - wagon.Position;
            if (step.X * step.X + step.Z * step.Z > .000004f)
                wagon.Rotation = new Vector3(0, Mathf.Atan2(step.X, step.Z), 0);
            wagon.Position = next;
            if(shipment.Home<0) DisplayCargo(wagon,shipment);
        }
        foreach (var id in _wagons.Keys.Where(id => !visible.Contains(id)).ToArray())
        {
            _wagons[id].QueueFree();
            _wagons.Remove(id);
        }
    }
}
