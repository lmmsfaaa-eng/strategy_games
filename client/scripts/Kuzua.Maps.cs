using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private enum MapKind { Valley, Tundra, Basin, World, Atlas }
    private enum GroundKind { Meadow, Barren, Snow, Contaminated, Jungle, Lake, Peak }
    private static readonly Vector2 BasinHazard = new(753, 404);
    private MapKind _map = MapKind.Atlas;
    private bool LargeWorld => _map == MapKind.Atlas;
    private bool RingWorld => _map is MapKind.World or MapKind.Atlas;
    private int InitialSites => LargeWorld ? 28+BorderWoods : 8;
    private MeshInstance3D? _terrainModel;

    private static string MapName(MapKind map) => map switch
    {
        MapKind.Atlas => "Шесть земель",
        MapKind.World => "Кольцевой мир",
        MapKind.Tundra => "Северный тракт",
        MapKind.Basin => "Серая котловина",
        _ => "Янтарная долина"
    };

    private static string MapTradeHint(MapKind map) => map switch
    {
        MapKind.Atlas => "Железо в джунглях · Уголь в пустынях · Никель в снегах",
        MapKind.World => "Карта замкнута по обеим осям. Инструментальная открывает перевалы.",
        MapKind.Tundra => "Железо на западе, уголь на востоке, никель в снежной полосе.",
        MapKind.Basin => "Железо на юго-западе, два угольных участка, никель в заражённой котловине.",
        _ => "Два железных участка, уголь на юге и никель на востоке."
    };

    private Vector2 MapPosition(Vector2 point) => _map switch
    {
        MapKind.Tundra => new Vector2(1200 - point.X, point.Y),
        MapKind.Basin => new Vector2(point.X, 740 - point.Y),
        _ => point
    };

    private GroundKind TerrainAt(Vector2 point)
    {
        if (RingWorld) return Region(point);
        if (BiomeDepth(point) <= 0) return GroundKind.Meadow;
        return _map switch
        {
            MapKind.Tundra => GroundKind.Snow, MapKind.Basin => GroundKind.Contaminated, _ => GroundKind.Barren
        };
    }

    private float BiomeDepth(Vector2 p) => _map switch
    {
        MapKind.Tundra => Mathf.Min(Mathf.Min(p.X - 250 + 27 * Mathf.Sin(p.Y / 49), 930 - p.X + 47 * Mathf.Sin(p.Y / 85)),
            350 + 56 * Mathf.Sin(p.X / 113) + 14 * Mathf.Sin(p.X / 31) - p.Y),
        MapKind.Basin => 142 - p.DistanceTo(BasinHazard) +
            13 * Mathf.Sin(p.X / 38 + p.Y / 44) + 8 * Mathf.Cos(p.Y / 23 - p.X / 64),
        _ => Mathf.Min(p.X - 710 + 39 * Mathf.Sin(p.Y / 77), p.Y - 455 + 31 * Mathf.Sin(p.X / 81))
    };

    private float TravelSpeed(Vector2 point) => TerrainAt(point) switch
    {
        GroundKind.Jungle => .74f, GroundKind.Peak => .52f,
        GroundKind.Snow => .62f,
        GroundKind.Contaminated => .78f,
        _ => 1
    };

    private string GroundDescription(Vector2 point) => TerrainAt(point) switch
    {
        GroundKind.Lake => "Озеро · проход закрыт",
        GroundKind.Peak => LargeWorld ? "Горы · нужен тоннель" : HasPass(LocalOwner) ? "Перевал · медленный подъём" : "Горы · нужна инструментальная",
        GroundKind.Jungle => "Джунгли · железная руда · скорость −26%",
        GroundKind.Snow => "Снег · никелевая руда · скорость −38%",
        GroundKind.Barren => "Пустыня · уголь · медленная заготовка древесины",
        GroundKind.Contaminated => "Заражённая земля недоступна для строительства",
        _ => ""
    };

    private void ChooseMap(MapKind map)
    {
        if (map == _map) return;
        if ((_peer != null && !(IsAuthority && _lobbyWaiting && !_lobbyResuming)) || _sites.Count != InitialSites || _workers.Count != 6 ||
            _workers.Any(w => w.Destination != null || w.MoveTarget != null || w.Amount != 0) ||
            !_warehouse.Stock.SequenceEqual(_freshWorld.Sites[0].Stock))
        {
            _network.Text = "Карту выбирают до начала работ";
            return;
        }
        var old = _map;
        foreach (var site in _sites.Take(4))
        {
            _map = old;
            var canonical = MapPosition(site.Position);
            _map = map;
            site.Position = MapPosition(canonical);
        }
        foreach (var worker in _workers)
        {
            _map = old;
            var canonical = MapPosition(worker.Position);
            _map = map;
            worker.Position = MapPosition(canonical);
        }
        _map = map;
        // The four compact maps only have two woodlots for all chains,
        // including the extra boards and charcoal for barracks II and III.
        _sites[1].Remaining = LargeWorld ? 144 : 540;
        _sites[2].Remaining = LargeWorld ? 102 : 460;
        _sites.RemoveRange(4, _sites.Count - 4);
        AddIndustrialDeposits();
        ResetVisibility();
        ResetTerrain();
        UpdateSight(.1);
        _focus = _warehouse.Position;
        _network.Text = MapName(map);
    }

    private int UnitVision(Worker w) => w.Job != UnitJob.Scout ? 125 : RaceOf(w.Owner) == Race.Elves ? 370 : 290;
    private static int SiteVision(Site site) => site.Type switch
    {
        SiteType.Warehouse => 335, // The home clearing includes the starting wood and stone.
        SiteType.Watchtower => TowerAt(site.Tier).Range,
        SiteType.WatchTree => 385,
        _ => 160
    };
    private static int CargoVision(Shipment s,long owner) =>
        s.Patrol && s.Owner == owner ? 165 : s.Origin >= 0 && (s.Owner == owner || s.Partner == owner) ? 125 : 0;

    private bool Observes(long owner, Vector2 point)
    {
        foreach (var s in _sites)
            if (s.Owner == owner && s.Ready && InView(s.Position,SiteVision(s))) return true;
        foreach (var w in _workers)
            if (w.Owner == owner && !w.Aboard && w.Health > 0 && InView(w.Position,UnitVision(w))) return true;
        foreach (var cart in _shipments)
            if (CargoVision(cart,owner) is int radius && radius > 0 && InView(PositionOf(cart),radius)) return true;
        return false;
        bool InView(Vector2 from,int radius) => GapSquared(from,point) <= radius*radius;
    }

    private bool VisibleToLocal(Worker worker) =>
        !AwaitingWorld && !worker.Aboard && worker.Health > 0 && (worker.Owner == LocalOwner || (!IsAuthority ? worker.Owner > 0 : Observes(LocalOwner, worker.Position)));

    private MapWorker WorkerFor(long owner, Worker worker)
    {
        if (worker.Owner != owner && (worker.Aboard || !Observes(owner, worker.Position)))
            return new MapWorker(0, 0, 0, "", 0, -1, UnitJob.Laborer, 0, PawnAction.Rest);
        return new MapWorker(worker.Position.X, worker.Position.Y, worker.Owner,
            worker.Owner == owner ? worker.Status : "", worker.Owner == owner ? worker.Amount : worker.Amount > 0 ? 1 : 0,
            worker.Owner == owner ? worker.Cargo : -1, worker.Job, worker.Health, WorkPose(worker),worker.Aboard,
            worker.Owner==owner && worker.Source is { } source ? _sites.IndexOf(source) : -1,
            worker.Owner==owner && worker.Destination is { } target ? _sites.IndexOf(target) : -1,
            worker.Owner==owner && worker.Source is { } mine && IsMine(mine.Type) ? worker.Work : 0);
    }

    private void VerifyMapsAndFog()
    {
        var scout = new Worker(new Vector2(600, 360)) { Owner = 2, Job = UnitJob.Scout, Health = 52 };
        var foe = new Worker(new Vector2(870, 360)) { Owner = 3, Job = UnitJob.Armor, Health = 210 };
        _workers.Add(scout);
        bool revealed = WorkerFor(2, foe).Owner == 3;
        scout.Job = UnitJob.Guard;
        var obscured = WorkerFor(2, foe);
        bool hidden = obscured.Owner == 0 && obscured.Health == 0 && obscured.X == 0;
        _workers.Remove(scout);
        var start = _warehouse.Position;
        ChooseMap(MapKind.Valley);
        bool dry = TerrainAt(new Vector2(900, 550)) == GroundKind.Barren;
        ChooseMap(MapKind.Tundra);
        bool cold = _warehouse.Position.X == 1200 - start.X && TravelSpeed(new Vector2(600, 185)) < 1;
        ChooseMap(MapKind.Basin);
        bool contaminated = _warehouse.Position.Y == 740 - start.Y &&
            TerrainAt(BasinHazard) == GroundKind.Contaminated;
        bool clearStarts = Starts.Append(new Vector2(520, 360)).Select(MapPosition)
            .All(p => BiomeDepth(p) < -65);
        GD.Print($"Maps: barren={dry}, snow={cold}, contamination={contaminated}, safeStarts={clearStarts}, scouts={revealed}, fog={hidden}");
        GetTree().Quit(dry && cold && contaminated && clearStarts && revealed && hidden ? 0 : 1);
    }
}
