using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private enum GoodsId
    {
        Logs, Stone, Boards, Iron, Coal, Nickel, Charcoal, Steel, Alloy, Tools,
        MachineParts, Armor, Engine, VehicleKit, Bricks, Fuel
    }

    private static readonly string[] Goods =
    {
        "Брёвна", "Камень", "Доски", "Железная руда", "Уголь", "Никелевая руда",
        "Древесный уголь", "Сталь", "Никелевый сплав", "Инструменты", "Детали станков",
        "Броня", "Двигатель", "Комплект бронемашины", "Кирпич", "Топливо"
    };

    private readonly record struct CargoNeed(int Good, int Count);
    private sealed record Recipe(int Output, double Seconds, CargoNeed[] Input);
    private static readonly Recipe TemporaryAssembly = Make(GoodsId.VehicleKit,95,
        Need(GoodsId.MachineParts,3),Need(GoodsId.Alloy,2),Need(GoodsId.Armor,2),Need(GoodsId.Fuel,2));

    // Nickel districts can supply their half of the chain without an iron
    // monopoly. Direct delivery of steel still supports the old recipe.
    private static readonly Recipe SteelAlloy=Make(GoodsId.Alloy,26,Need(GoodsId.Nickel,1),Need(GoodsId.Steel,1));
    private static readonly Dictionary<SiteType,Recipe> CoalFiring = new()
    {
        [SiteType.AlloyWorks] = Make(GoodsId.Alloy,26,Need(GoodsId.Nickel,2),Need(GoodsId.Coal,1)),
        [SiteType.Foundry] = Make(GoodsId.Steel,11,Need(GoodsId.Iron,2),Need(GoodsId.Coal,1)),
        [SiteType.Brickworks] = Make(GoodsId.Bricks,6,Need(GoodsId.Stone,2),Need(GoodsId.Coal,1))
    };

    private static Recipe ActiveRecipe(Site site,Recipe normal)
    {
        if(site.Type==SiteType.Assembly && site.Filter==(int)GoodsId.MachineParts) return TemporaryAssembly;
        // Lock the fuel at ignition. A late coal delivery only accelerates the
        // next batch. Filter is already serialized with progress in saves.
        if(site.Type==SiteType.AlloyWorks && (site.Progress>0 ? site.Filter==(int)GoodsId.Steel :
            site.Stock[(int)GoodsId.Steel]>0)) return SteelAlloy;
        bool coal=site.Progress>0 ? site.Filter==(int)GoodsId.Coal : site.Stock[(int)GoodsId.Coal]>0;
        return coal && CoalFiring.TryGetValue(site.Type,out var faster) ? faster : normal;
    }

    private static int PlantStaff(SiteType type) => RequiredStage(type)>=2 ? 2 : 1;
    private bool HasInputs(Site site,Recipe recipe) => site.Stock[recipe.Output]<Capacity &&
        recipe.Input.All(input=>site.Stock[input.Good]>=input.Count);

    private System.Collections.Generic.Dictionary<long,double> PlantRates()
    {
        var demand=new System.Collections.Generic.Dictionary<long,int>();
        foreach(var site in _sites)
        {
            if(!site.Ready || site.Recruits.Count>0 || !Recipes.TryGetValue(site.Type,out var standard) ||
                !HasInputs(site,ActiveRecipe(site,standard))) continue;
            demand[site.Owner]=demand.GetValueOrDefault(site.Owner)+PlantStaff(site.Type);
        }
        return demand.ToDictionary(row=>row.Key,row=>
        {
            int farms=_sites.Count(site=>site.Ready && site.Owner==row.Key && site.Type==SiteType.Farm);
            int budget=6+(int)Math.Floor(4*Math.Sqrt(farms));
            return Math.Min(1.0,(double)budget/row.Value);
        });
    }

    private static (int Units,double Seconds) ProductionLot(Site shop,Recipe recipe)
    {
        const int batchSize=4;
        if(shop.Type==SiteType.ArmorWorks && shop.Stock[recipe.Output]<=Capacity-batchSize &&
            recipe.Input.All(input=>shop.Stock[input.Good]>=input.Count*batchSize))
            return (batchSize,104);
        return (1,recipe.Seconds);
    }

    private static CargoNeed Need(GoodsId good, int quantity) => new((int)good, quantity);
    private static Recipe Make(GoodsId output, double seconds, params CargoNeed[] input) => new((int)output, seconds, input);
    private static readonly Dictionary<SiteType, Recipe> Recipes = new()
    {
        [SiteType.Workshop] = Make(GoodsId.Boards, 6, Need(GoodsId.Logs, 2)),
        [SiteType.Kiln] = Make(GoodsId.Charcoal, 9, Need(GoodsId.Logs, 2)),
        [SiteType.Foundry] = Make(GoodsId.Steel, 16, Need(GoodsId.Iron, 2), Need(GoodsId.Charcoal, 1)),
        [SiteType.AlloyWorks] = Make(GoodsId.Alloy, 34, Need(GoodsId.Nickel, 2), Need(GoodsId.Charcoal, 1)),
        [SiteType.Toolworks] = Make(GoodsId.Tools, 23, Need(GoodsId.Steel, 1), Need(GoodsId.Boards, 1)),
        [SiteType.MachineWorks] = Make(GoodsId.MachineParts, 44, Need(GoodsId.Tools, 1), Need(GoodsId.Alloy, 1)),
        [SiteType.ArmorWorks] = Make(GoodsId.Armor, 34, Need(GoodsId.Steel, 2), Need(GoodsId.Charcoal, 1)),
        [SiteType.EngineWorks] = Make(GoodsId.Engine, 38, Need(GoodsId.Alloy, 1), Need(GoodsId.MachineParts, 1)),
        [SiteType.Assembly] = Make(GoodsId.VehicleKit, 52, Need(GoodsId.Engine, 1), Need(GoodsId.Armor, 2), Need(GoodsId.Fuel, 1)),
        [SiteType.Brickworks] = Make(GoodsId.Bricks, 9, Need(GoodsId.Stone, 2), Need(GoodsId.Charcoal, 1)),
        [SiteType.Fuelworks] = Make(GoodsId.Fuel, 24, Need(GoodsId.Coal, 2)),
    };

    private static bool OreMine(SiteType type) => type is SiteType.IronMine or SiteType.CoalMine or SiteType.NickelMine;
    private static bool IsMine(SiteType type) => type == SiteType.Quarry || OreMine(type);

    private double GatherSeconds(Site source, long owner = 0)
    {
        double seconds = source.Type switch
        {
            SiteType.Forest when TerrainAt(source.Position) == GroundKind.Barren => 3.5,
            SiteType.Quarry => 3.0,
            _ when OreMine(source.Type) => source.Yard > 0 ? 2.2 : 3.3,
            _ => 2.2
        };
        return source.Type == SiteType.Forest && HasLandmark(owner, SiteType.WatchTree) ? seconds / 1.25 : seconds;
    }

    private static double BuildingSeconds(SiteType type) => type switch
    {
        SiteType.EngineWorks or SiteType.ArmorWorks or SiteType.Fuelworks => 32,
        SiteType.Assembly => 45,
        _ => 5
    };

    private IEnumerable<SiteType> BuildableSites => Enum.GetValues<SiteType>().Where(s => ExtractedGood(s) < 0 && AvailableTo(LocalOwner,s));
    private static int ExtractedGood(SiteType site) => site switch
    {
        SiteType.Forest => (int)GoodsId.Logs, SiteType.Quarry => (int)GoodsId.Stone,
        SiteType.IronMine => (int)GoodsId.Iron, SiteType.CoalMine => (int)GoodsId.Coal,
        SiteType.NickelMine => (int)GoodsId.Nickel, _ => -1
    };

    private static CargoNeed[] ConstructionMaterials(SiteType type) => type switch
    {
        SiteType.ClanForge or SiteType.CaravanInn or SiteType.WatchTree => new[] { Need(GoodsId.Boards, 6), Need(GoodsId.Stone, 4) },
        SiteType.Watchtower => new[] { Need(GoodsId.Boards, 2), Need(GoodsId.Stone, 3) },
        SiteType.Market => new[]{Need(GoodsId.Logs,4),Need(GoodsId.Stone,2)},
        SiteType.Wall => new[]{Need(GoodsId.Stone,2)},
        SiteType.Gate => new[]{Need(GoodsId.Stone,2),Need(GoodsId.Logs,3)},
        SiteType.Tunnel => new[]{Need(GoodsId.Tools,6),Need(GoodsId.Steel,10),Need(GoodsId.Boards,12)},
        SiteType.AlloyWorks => new[]{Need(GoodsId.Bricks,25),Need(GoodsId.Boards,22),Need(GoodsId.Nickel,7)},
        SiteType.Foundry => new[]{Need(GoodsId.Bricks,10),Need(GoodsId.Boards,8),Need(GoodsId.Iron,4)},
        SiteType.Toolworks => new[]{Need(GoodsId.Bricks,15),Need(GoodsId.Boards,14),Need(GoodsId.Steel,4)},
        SiteType.MachineWorks => new[]{Need(GoodsId.Bricks,12),Need(GoodsId.Tools,3),Need(GoodsId.Alloy,3)},
        SiteType.ArmorWorks => new[]{Need(GoodsId.Bricks,28),Need(GoodsId.Steel,10),Need(GoodsId.MachineParts,3)},
        SiteType.EngineWorks => new[]{Need(GoodsId.Bricks,28),Need(GoodsId.MachineParts,6),Need(GoodsId.Alloy,5)},
        SiteType.Fuelworks => new[]{Need(GoodsId.Bricks,26),Need(GoodsId.Coal,12),Need(GoodsId.Tools,5)},
        SiteType.Farm => new[] { Need(GoodsId.Logs, 5), Need(GoodsId.Stone, 2) },
        SiteType.Warehouse or SiteType.Workshop => new[] { Need(GoodsId.Logs, 8), Need(GoodsId.Stone, 6) },
        SiteType.Assembly => new[]{Need(GoodsId.Bricks,28),Need(GoodsId.MachineParts,8),Need(GoodsId.Armor,3),Need(GoodsId.Engine,2),Need(GoodsId.Fuel,4)},
        _ => new[] { Need(GoodsId.Boards, 4), Need(GoodsId.Stone, 5) }
    };

    private static CargoNeed[] RouteDemand(Site source, Site destination)
    {
        if (destination.Ready && destination.Type == SiteType.Port && source.Type == SiteType.Warehouse)
            return new[]{new CargoNeed(destination.Filter,Capacity)};
        if (destination.Ready && destination.Type == SiteType.Warehouse && source.Type == SiteType.Port)
            return new[]{new CargoNeed(source.Filter,destination.Stock[source.Filter]+Room(destination,source.Filter))};
        if (destination.Ready && destination.Type == SiteType.Port && source.Type == SiteType.Port)
            return Array.Empty<CargoNeed>();
        int extracted = ExtractedGood(source.Type);
        int product = extracted >= 0 ? extracted : Recipes.TryGetValue(source.Type, out var output) ? output.Output : -1;
        CargoNeed[] demand = !destination.Ready ? ConstructionMaterials(destination.Type)
            : destination.Type is SiteType.Warehouse or SiteType.Port ? new[] { new CargoNeed(product, product<0?0:destination.Stock[product]+Room(destination,product)) }
            : SupplyGoods(destination.Type)
                .Concat(destination.Type==SiteType.AlloyWorks && source.Type==SiteType.Foundry ?
                    new[]{(int)GoodsId.Steel}:Array.Empty<int>())
                .Concat(destination.Type == SiteType.Barracks && destination.Tier < 3
                    ? CampStages[destination.Tier].Cost.Select(c=>c.Good) : Array.Empty<int>())
                .Concat(destination.Type==SiteType.Assembly ? TemporaryAssembly.Input.Select(input=>input.Good) : Array.Empty<int>())
                .Distinct().Select(good => new CargoNeed(good, InputBuffer(destination.Type, good))).ToArray();
        return product < 0 ? demand : demand.Where(input => input.Good == product).ToArray();
    }

    private static int InputBuffer(SiteType target, int good)
    {
        int recipe = Recipes.TryGetValue(target, out var production)
            ? production.Input.Where(input => input.Good == good).Sum(input => input.Count) * 4 : 0;
        if(target==SiteType.Assembly)
            recipe=Math.Max(recipe,TemporaryAssembly.Input.Where(input=>input.Good==good).Sum(input=>input.Count)*4);
        int training = Units.Values.Where(unit => unit.Trainer == target)
            .SelectMany(unit => unit.Cost).Where(input => input.Good == good).Select(input => input.Count * 3).DefaultIfEmpty().Max();
        if (target == SiteType.Barracks)
            training = Math.Max(training, CampStages.SelectMany(stage=>stage.Cost).Where(c=>c.Good==good)
                .Select(c=>c.Count).DefaultIfEmpty().Max());
        return Math.Max(4, Math.Max(recipe, training));
    }

    private static string? RouteIssue(long owner, Site source, Site target)
    {
        if (IsLandmark(source.Type) || source.Type is SiteType.Farm or SiteType.Barracks or SiteType.Watchtower) return "Здесь нет продукции для вывоза";
        if (source == target) return "Выберите другой пункт назначения";
        if (target.Owner != owner) return "Выберите свой склад, цех или стройку";
        if (!source.Ready) return "Источник ещё строится";
        if (ExtractedGood(source.Type) < 0 && source.Owner != owner) return "Источник должен быть вашим";
        if (source.Type == SiteType.Warehouse && target.Type == SiteType.Warehouse && target.Ready)
            return "Укажите сырьё, цех или площадку строительства";
        return RouteDemand(source, target).Length == 0 ? "Получателю не нужен этот товар" : null;
    }

    private static string NameOf(SiteType type) => type switch
    {
        SiteType.ClanForge => Peoples[0].BuildingName, SiteType.CaravanInn => Peoples[1].BuildingName, SiteType.WatchTree => Peoples[2].BuildingName,
        SiteType.Market=>"Рынок", SiteType.Wall=>"Стена", SiteType.Gate=>"Ворота", SiteType.Tunnel=>"Тоннель",
        SiteType.Port => "Верфь", SiteType.Watchtower => "Дозорная башня", SiteType.Barracks => "Казармы", SiteType.Farm => "Ферма", SiteType.Forest => "Лес", SiteType.Quarry => "Каменоломня", SiteType.Warehouse => "Склад",
        SiteType.Workshop => "Лесопилка", SiteType.IronMine => "Железный рудник",
        SiteType.CoalMine => "Угольная шахта", SiteType.NickelMine => "Никелевый рудник",
        SiteType.Kiln => "Углевыжигательная печь", SiteType.Foundry => "Плавильня",
        SiteType.AlloyWorks => "Цех сплавов", SiteType.Toolworks => "Инструментальная",
        SiteType.MachineWorks => "Механический цех", SiteType.ArmorWorks => "Броневой цех",
        SiteType.EngineWorks => "Моторный завод", SiteType.Assembly => "Сборочный завод",
        SiteType.Brickworks => "Кирпичный завод", SiteType.Fuelworks => "Топливный завод",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private string StockSummary(Site site)
    {
        if (!site.Ready)
            return string.Join(", ", ConstructionMaterials(site.Type)
                .Where(i => site.Stock[i.Good] < i.Count).Select(i => $"{Goods[i.Good]} {site.Stock[i.Good]}/{i.Count}"))
                +$" · Монтаж {Math.Max(0,Math.Ceiling((BuildingSeconds(site.Type)-site.Progress)/ConstructionRate(site.Owner)))} с";
        if (site.Type==SiteType.Warehouse) return $"Двор {site.Stock.Sum()} / {YardSize(site)} · "+ListGoods(site.Stock);
        if (site.Type==SiteType.Market) return "Отправка караванов между складами";
        if (site.Type==SiteType.Gate) return site.Open?"Проход открыт для всех":"Ворота закрыты";
        if (site.Type==SiteType.Tunnel) return "Общий проход для всех держав";
        if (site.Type==SiteType.Wall) return "Преграда для отрядов и повозок";
        if (site.Type == SiteType.Port)
        {
            var cargo = string.Join(" · ",site.Stock.Select((q,i)=>(q,i)).Where(t=>t.q>0).Select(t=>$"{Goods[t.i]} ×{t.q}"));
            return $"Барж у причала: {site.Boats} · " + (cargo.Length==0 ? "Нет груза" : cargo);
        }
        if (site.Type == SiteType.Watchtower)
        {
            var stats=TowerAt(site.Tier);
            return $"Уровень {site.Tier} · обзор и защита {stats.Range} · урон {stats.Damage} каждые {stats.Interval:0.#} с\nУсиливается с развитием склада";
        }
        if (site.Type == SiteType.Barracks && !site.Stock.Any(q => q > 0)) return "Проложите маршрут со склада или из цеха";
        if (IsLandmark(site.Type)) return PeopleOf(site.Owner).Effect;
        if (site.Type == SiteType.Farm) return $"Снабжение · +{FarmSlots(site.Owner)} мест для жителей";
        if (Recipes.TryGetValue(site.Type, out var recipe))
        {
            recipe=ActiveRecipe(site,recipe);
            if (site.Stock[recipe.Output] >= Capacity) return $"Выход заполнен: {Goods[recipe.Output]} · назначьте вывоз";
            var lot=ProductionLot(site,recipe);
            var shortage = recipe.Input.Where(i => site.Stock[i.Good] < i.Count)
                .Select(i => i.Good==(int)GoodsId.Charcoal && CoalFiring.ContainsKey(site.Type) ?
                    "Уголь или древесный уголь" : $"{Goods[i.Good]} {site.Stock[i.Good]}/{i.Count}");
            return $"{Goods[recipe.Output]} ×{site.Stock[recipe.Output]} · " +
                (recipe.Input.All(i => site.Stock[i.Good] >= i.Count) ? $"Партия ×{lot.Units} · {Math.Max(0,Math.Ceiling((lot.Seconds-site.Progress)/(ShopSpeed(site.Owner,site.Type)*PlantRates().GetValueOrDefault(site.Owner,1))))} с" : $"Нет: {string.Join(", ", shortage)}");
        }
        return string.Join(" · ", site.Stock.Select((quantity, good) => (quantity, good))
            .Where(item => item.quantity > 0).Select(item => $"{Goods[item.good]} {item.quantity}"));
    }

    private void AddIndustrialDeposits(int? regionalSeed=null)
    {
        var regionalRandom=new Random(regionalSeed??Random.Shared.Next());
        switch (_map)
        {
            case MapKind.Atlas:
                for(int i=0;i<Valleys.Length;i++)
                {
                    var center=Valleys[i];
                    bool timber=i%2==0;
                    Deposit(SiteType.Forest,center.X+287,center.Y-204,timber?355:145);
                    Deposit(SiteType.Quarry,center.X-235,center.Y+322,timber?150:360);
                }
                // Each pair of provinces produces the same strategic ore. All
                // other provinces must travel, expand, or trade for it.
                RegionalOre(SiteType.IronMine, GroundKind.Jungle, new(235,476),0);
                RegionalOre(SiteType.CoalMine, GroundKind.Barren, new(1450,535),1);
                RegionalOre(SiteType.NickelMine, GroundKind.Snow, new(2750,225),2);
                RegionalOre(SiteType.NickelMine, GroundKind.Snow, new(740,1590),3);
                RegionalOre(SiteType.IronMine, GroundKind.Jungle, new(1830,1240),4);
                RegionalOre(SiteType.CoalMine, GroundKind.Barren, new(2770,1300),5);
                AddWoods();
                break;
            case MapKind.Tundra:
                Deposit(SiteType.IronMine, 274, 423, 148);
                Deposit(SiteType.IronMine, 370, 220, 91);
                Deposit(SiteType.CoalMine, 1002, 401, 173);
                Deposit(SiteType.NickelMine, 680, 290, 168);
                break;
            case MapKind.Basin:
                Deposit(SiteType.IronMine, 365, 507, 270);
                Deposit(SiteType.CoalMine, 721, 594, 155);
                Deposit(SiteType.CoalMine, 311, 295, 106);
                Deposit(SiteType.NickelMine, 837, 382, 168);
                break;
            default:
                Deposit(SiteType.IronMine, 716, 214, 180);
                Deposit(SiteType.IronMine, 416, 520, 120);
                Deposit(SiteType.CoalMine, 690, 550, 120);
                Deposit(SiteType.NickelMine, 940, 325, 168);
                break;
        }

        void RegionalOre(SiteType type, GroundKind biome, Vector2 origin,int district)
        {
            var center=Valleys[district];
            bool Valid(Vector2 point) => Region(point)==biome && Bank(point)>=39 && Crest(point)<=-34 &&
                Gap(center,point)>=245 && Gap(center,point)<=490 &&
                Valleys.MinBy(home=>GapSquared(home,point))==center &&
                !_sites.Any(site=>Gap(site.Position,point)<113);
            Vector2 Find(Vector2 around)
            {
                var candidates=Enumerable.Range(0,1400)
                    .Select(_=>Wrap(around+Vector2.FromAngle(regionalRandom.NextSingle()*Mathf.Tau)*regionalRandom.Next(0,565)))
                    .Where(Valid).OrderBy(point=>GapSquared(point,around)).Take(12).ToArray();
                if(candidates.Length>0) return candidates[regionalRandom.Next(candidates.Length)];
                return Enumerable.Range(0,36).SelectMany(r=>Enumerable.Range(0,96)
                        .Select(i=>Wrap(center+Vector2.FromAngle(i*Mathf.Tau/96)*(190+8*r))))
                    .Where(Valid).OrderBy(point=>GapSquared(point,around)).First();
            }
            var rich=Find(origin);
            Deposit(type,rich.X,rich.Y,regionalRandom.Next(500,621));
            var smaller=Find(rich);
            Deposit(type,smaller.X,smaller.Y,regionalRandom.Next(145,226));
        }

        void Deposit(SiteType type, float x, float y, int reserve) =>
            _sites.Add(new Site(type, LargeWorld?DrySite(new Vector2(x,y)):new Vector2(x, y)) { Owner = 0, Remaining = reserve });
    }

    private void VerifyIndustry()
    {
        var sawmill = new Site(SiteType.Workshop, _warehouse.Position + new Vector2(110, 0));
        int mill = _sites.Count;
        _sites.Add(sawmill);
        ApplyOrder(1, "order", 0, mill, Vector2.Zero, 0, new[] { 0 });
        ApplyOrder(1, "order", mill, 0, Vector2.Zero, 0, new[] { 1 });
        for (int i = 0; i < 300; i++) Simulate(.1);
        bool hauled = _warehouse.Stock[(int)GoodsId.Boards] == 4 && _warehouse.Stock[(int)GoodsId.Logs] == 0;

        var assembly = new Site(SiteType.Assembly, new Vector2(700, 410));
        _sites.Add(assembly);
        assembly.Stock[(int)GoodsId.Engine] = 1;
        assembly.Stock[(int)GoodsId.Armor] = 2;
        for (int i = 0; i < 90; i++) Simulate(.1);
        bool waits = assembly.Stock[(int)GoodsId.VehicleKit] == 0 && assembly.Stock[(int)GoodsId.Engine] == 1;
        assembly.Stock[(int)GoodsId.Fuel] = 1;
        for (int i = 0; i < 530; i++) Simulate(.1);
        bool assembled = assembly.Stock[(int)GoodsId.VehicleKit] == 1 && assembly.Stock[(int)GoodsId.Engine] == 0
            && assembly.Stock[(int)GoodsId.Armor] == 0 && assembly.Stock[(int)GoodsId.Fuel] == 0;
        GD.Print($"Industry: hauled={hauled}, waitsForFuel={waits}, assembled={assembled}");
        var armor=new Site(SiteType.ArmorWorks, new Vector2(930,320));
        _sites.Add(armor);
        var armorRecipe=Recipes[SiteType.ArmorWorks];
        foreach(var input in armorRecipe.Input) armor.Stock[input.Good]=input.Count*4;
        Simulate(103);
        bool batchWaits=armor.Stock[armorRecipe.Output]==0;
        Simulate(1);
        bool batchPaid=armor.Stock[armorRecipe.Output]==4 && armorRecipe.Input.All(input=>armor.Stock[input.Good]==0);
        armor.Stock[armorRecipe.Output]=Capacity-1;
        foreach(var input in armorRecipe.Input) armor.Stock[input.Good]=input.Count*4;
        Simulate(34);
        bool batchCapped=armor.Stock[armorRecipe.Output]==Capacity &&
            armorRecipe.Input.All(input=>armor.Stock[input.Good]==input.Count*3);
        GD.Print($"Lab batch: waits={batchWaits}, pays={batchPaid}, capped={batchCapped}");
        assembly.Stock[(int)GoodsId.VehicleKit]=0;
        assembly.Filter=(int)GoodsId.MachineParts;
        foreach(var input in TemporaryAssembly.Input) assembly.Stock[input.Good]=input.Count;
        Simulate(94);
        bool fallbackWaits=assembly.Stock[(int)GoodsId.VehicleKit]==0;
        Simulate(1);
        bool fallbackBuilt=assembly.Stock[(int)GoodsId.VehicleKit]==1 &&
            TemporaryAssembly.Input.All(input=>assembly.Stock[input.Good]==0);
        foreach(int i in Enumerable.Range(0,4))
        {
            var line=new Site(SiteType.Foundry,new Vector2(850+50*i,600));
            foreach(var input in Recipes[line.Type].Input) line.Stock[input.Good]=input.Count;
            _sites.Add(line);
        }
        bool limited=Math.Abs(PlantRates()[1]-.75)<.00001;
        _sites.Add(new Site(SiteType.Farm,new Vector2(900,680)));
        bool provisioned=PlantRates()[1]==1;
        GD.Print($"Industrial policy: fallbackWaits={fallbackWaits}, fallbackBuilt={fallbackBuilt}, limited={limited}, provisioned={provisioned}");
        GetTree().Quit(hauled && waits && assembled && batchWaits && batchPaid && batchCapped &&
            fallbackWaits && fallbackBuilt && limited && provisioned ? 0 : 1);
    }

    private void VerifyEconomy()
    {
        if(!VerifyRegionalStarts())
        {
            GetTree().Quit(1);
            return;
        }
        bool starts = true, niches = true;
        foreach (MapKind map in Enum.GetValues<MapKind>())
        {
            RestoreParty(_freshWorld);
            ChooseMap(map);
            for (int owner = 2; owner <= Starts.Length + 1; owner++) AddBase(owner);
            var stores = _sites.Where(s => s.Type == SiteType.Warehouse).ToArray();
            var nearest = new HashSet<long>();
            bool viable = stores.Length == 6;
            if (LargeWorld)
            {
                float minGap = stores.Min(a => stores.Where(b => b != a).Min(b => Gap(a.Position,b.Position)));
                bool zoned = _sites.All(s => s.Type switch
                {
                    SiteType.IronMine => Region(s.Position) == GroundKind.Jungle,
                    SiteType.NickelMine => Region(s.Position) == GroundKind.Snow,
                    SiteType.CoalMine => Region(s.Position) == GroundKind.Barren,
                    _ => Region(s.Position) is not (GroundKind.Lake or GroundKind.Peak)
                });
                foreach(var bad in _sites.Where(s=>Region(s.Position) is GroundKind.Peak or GroundKind.Lake)) GD.Print($"Blocked {bad.Type} {bad.Position}");
                GD.Print($"Atlas: spacing={minGap}, regions={zoned}, sites={_sites.Count}");
                viable &= zoned && minGap >= 1000;
            }
            foreach (var home in stores)
            {
                bool wood = _sites.Any(s => s.Type == SiteType.Forest && s.Remaining >= 100 && s.Position.DistanceTo(home.Position) < 320);
                bool stone = _sites.Any(s => s.Type == SiteType.Quarry && s.Remaining >= 110 && s.Position.DistanceTo(home.Position) < 320);
                bool expansion = new[] { 110, 145, 180 }.Any(radius => Enumerable.Range(0, 32)
                    .Any(i => PlacementIssue(home.Position + Vector2.FromAngle(i * Mathf.Tau / 32) * radius,authority:true,planned:SiteType.Farm) == null));
                viable &= wood && stone && expansion;
                if (!wood || !stone || !expansion)
                    GD.Print($"Start {map} {home.Owner}: wood={wood}, stone={stone}, expansion={expansion}");
            }
            foreach (var good in new[] { GoodsId.Iron, GoodsId.Coal, GoodsId.Nickel })
            {
                var closest = (from store in stores
                    from deposit in _sites
                    where ExtractedGood(deposit.Type) == (int)good
                    orderby ShipmentDuration(store.Position, deposit.Position)
                    select store.Owner).First();
                nearest.Add(closest);
            }
            GD.Print($"Economy map {map}: starts={viable}, distinct ore suppliers={nearest.Count}");
            starts &= viable;
            niches &= nearest.Count >= 2;
        }

        RestoreParty(_freshWorld);
        for (int owner = 2; owner <= 3; owner++) AddBase(owner);
        var exporters = from depot in _sites
                        where depot.Owner>1 && depot.Type==SiteType.Warehouse
                        from ore in _sites
                        where ore.Type==SiteType.NickelMine
                        orderby ShipmentDuration(depot.Position,ore.Position)/ShipmentDuration(_warehouse.Position,ore.Position)
                        select (depot,ore);
        var (partner,mine)=exporters.First();
        int miner = _workers.FindIndex(w => w.Owner == partner.Owner);
        int nickel = (int)GoodsId.Nickel;
        ApplyOrder(partner.Owner, "order", _sites.IndexOf(mine), _sites.IndexOf(partner), Vector2.Zero, 0, new[] { miner });
        int ticks = 0;
        for (; ticks < 1800 && partner.Stock[nickel] < 4; ticks++) Simulate(.1);
        bool mined = partner.Stock[nickel] == 4;
        ApplyOrder(partner.Owner, "trade", _sites.IndexOf(partner), 0, new Vector2(nickel, 0), 4, Array.Empty<int>());
        bool dispatched = partner.Stock[nickel] == 0 && _shipments.Count == 1 && _warehouse.Stock[nickel] == 0;
        for (int i = 0; i < 1600 && _shipments.Count > 0; i++) Simulate(.1);
        bool received = _warehouse.Stock[nickel] == 4 && _shipments.Count == 0;
        var alloy = new Site(SiteType.AlloyWorks, new Vector2(650, 360));
        _sites.Add(alloy);
        alloy.Stock[(int)GoodsId.Steel] = 4;
        ApplyOrder(1, "order", 0, _sites.Count - 1, Vector2.Zero, 0, new[] { 0 });
        for (int i = 0; i < 1300; i++) Simulate(.1);
        bool refined = alloy.Stock[(int)GoodsId.Alloy] == 4 && _warehouse.Stock[nickel] == 0;

        var reachable = Enum.GetValues<SiteType>().Select(ExtractedGood).Where(good => good >= 0).ToHashSet();
        for (int i = 0; i < Recipes.Count; i++)
            foreach (var recipe in Recipes.Values)
                if (recipe.Input.All(input => reachable.Contains(input.Good))) reachable.Add(recipe.Output);
        bool fullChain = reachable.Count == Goods.Length;
        double guestCost = ShipmentDuration(partner.Position, mine.Position);
        double hostCost = ShipmentDuration(_warehouse.Position, mine.Position);
        bool laborAdvantage = guestCost < hostCost * .65;
        GD.Print($"Economy: mined={mined}, dispatched={dispatched}, received={received}, refined={refined}, allGoods={fullChain}, shippingEquivalent={guestCost:F1}/{hostCost:F1}, extractionTicks={ticks}");
        GetTree().Quit(starts && niches && mined && dispatched && received && refined && fullChain && laborAdvantage ? 0 : 1);
    }

    private bool VerifyRegionalStarts()
    {
        RestoreParty(_freshWorld);
        if(!LargeWorld) ChooseMap(MapKind.Atlas);
        var atlas=CaptureParty();
        // Test generation, not one lucky map. Positions and reserves remain
        // the responsibility of the host and are already serialized.
        for(int seed=0;seed<12;seed++)
        {
            RestoreParty(atlas);
            _sites.RemoveRange(4,_sites.Count-4);
            AddIndustrialDeposits(seed);
            if(_sites.Count!=InitialSites) return false;
            for(int owner=2;owner<=6;owner++) AddBase(owner);
            PrepareRoutes();
            var exports=new System.Collections.Generic.Dictionary<SiteType,int>();
            foreach(var home in _sites.Where(site=>site.Type==SiteType.Warehouse))
            {
                int area=_areas[CellOf(Access(home.Position))];
                var nearby=_sites.Where(site=>Gap(home.Position,site.Position)<=490).ToArray();
                var mines=nearby.Where(site=>OreMine(site.Type)).ToArray();
                bool reachable=nearby.Any(site=>site.Type==SiteType.Forest &&
                        site.Remaining>=100 && Gap(home.Position,site.Position)<320) &&
                    nearby.Any(site=>site.Type==SiteType.Quarry && site.Remaining>=110 && Gap(home.Position,site.Position)<320) &&
                    mines.All(site=>_areas[CellOf(Access(site.Position))]==area);
                if(!reachable || mines.Length!=2 || mines[0].Type!=mines[1].Type ||
                    mines.Count(site=>site.Remaining>=500)!=1)
                {
                    GD.PrintErr($"Regional Atlas seed {seed}, seat {home.Owner}: mines={mines.Length}, reachable={reachable}");
                    return false;
                }
                exports[mines[0].Type]=exports.GetValueOrDefault(mines[0].Type)+1;
            }
            if(exports.Count!=3 || exports.Values.Any(count=>count!=2)) return false;
        }
        RestoreParty(_freshWorld);
        GD.Print("Atlas regional resources: 12 layouts, 6 viable starts, 2 suppliers per ore");
        return true;
    }
}
