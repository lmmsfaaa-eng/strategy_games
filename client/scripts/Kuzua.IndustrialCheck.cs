using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private void VerifyIndustrialStart()
    {
        var argument = OS.GetCmdlineUserArgs().FirstOrDefault(option => option.StartsWith("--industrial-map=", StringComparison.Ordinal));
        if (argument != null && Enum.TryParse(argument[(argument.IndexOf('=') + 1)..], out MapKind map) && Enum.IsDefined(map))
            ChooseMap(map);
        int ticks = 0;
        var factories = new Dictionary<SiteType, Site>();
        var products = new HashSet<GoodsId>();
        var pace=OS.GetCmdlineUserArgs().FirstOrDefault(arg=>arg.StartsWith("--pace-crew=",StringComparison.Ordinal));
        int crew=pace!=null && int.TryParse(pace[12..],out int number)?Math.Clamp(number,1,6):1;
        int[] courier=Enumerable.Range(0,crew).ToArray();
        var timeByTask=new Dictionary<string,int>();
        try
        {
            var invalid = new Site(SiteType.Workshop, Vector2.Zero);
            var rock = _sites.First(site => site.Type == SiteType.Quarry);
            if (RouteIssue(1, rock, invalid) == null) throw new InvalidOperationException("The quarry supplied the sawmill.");

            var kiln = Factory(SiteType.Kiln);
            var forest = _sites.First(site => site.Type == SiteType.Forest);
            int unusedLogs = _warehouse.Stock[(int)GoodsId.Logs];
            Route(forest, kiln);
            Until(() => kiln.Stock[(int)GoodsId.Charcoal] > 0, "direct forest to kiln");
            bool direct = kiln.Stock[(int)GoodsId.Charcoal] > 0 && _warehouse.Stock[(int)GoodsId.Logs] == unusedLogs
                && kiln.Stock[(int)GoodsId.Logs] <= InputBuffer(SiteType.Kiln, (int)GoodsId.Logs);
            StopCourier();

            var assembly = Factory(SiteType.Assembly);
            var recipe = Recipes[SiteType.Assembly];
            foreach (var input in recipe.Input) Ensure((GoodsId)input.Good, input.Count);
            Route(_warehouse, assembly);
            Until(() => assembly.Stock[recipe.Output] >= 1, "vehicle assembly");
            StopCourier();
            var camp = Factory(SiteType.Barracks);
            while (camp.Tier < 3)
            {
                var next = CampStages[camp.Tier];
                foreach (var input in next.Cost)
                {
                    int missing = input.Count - camp.Stock[input.Good];
                    if (missing <= 0) continue;
                    Ensure((GoodsId)input.Good,missing);
                    Route(_warehouse,camp);
                    Until(()=>camp.Stock[input.Good]>=input.Count,"supply barracks");
                    StopCourier();
                }
                ApplyOrder(1,"advance",_sites.IndexOf(camp),0,Vector2.Zero,0,Array.Empty<int>());
                if (camp.UpgradeLeft == 0) throw new InvalidOperationException($"Barracks upgrade failed: {UpgradeIssue(camp)}");
                Until(()=>camp.UpgradeLeft==0,next.Name);
            }
            Route(assembly,camp);
            Until(()=>camp.Stock[recipe.Output] >= 1,"supply vehicle kit");
            StopCourier();
            ApplyOrder(1,"train",(int)UnitJob.Armor,_sites.IndexOf(camp),Vector2.Zero,0,Array.Empty<int>());
            Until(() => camp.Recruits.Count == 0, "train armor");
            bool vehicle = _workers.Any(w => w.Job == UnitJob.Armor && w.Owner == 1) && assembly.Stock[recipe.Output] == 0;
            int plants = factories.Keys.Count(Recipes.ContainsKey);
            bool reached = plants == Recipes.Count && camp.Tier == 3 && products.Contains(GoodsId.Engine) && products.Contains(GoodsId.Armor);
            GD.Print($"Industrial start {_map}: direct={direct}, factories={plants}, products={products.Count + 1}, vehicle={vehicle}, simulatedSeconds={ticks * .1:0.0}");
            if(pace!=null)
                GD.Print($"Pace crew={crew} " + string.Join(" ",timeByTask.Select(pair=>$"{pair.Key}={pair.Value*.1:0.0}s")));
            bool passed = direct && vehicle && reached;
            if (passed && OS.GetCmdlineUserArgs().Contains("--capture-industrial-start"))
            {
                _selected.Add(_workers.Last(w => w.Job == UnitJob.Armor && w.Owner == 1));
                _focus = _warehouse.Position;
                _zoom = 12;
                GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-first-armor.png");
            }
            else GetTree().Quit(passed ? 0 : 1);
        }
        catch (InvalidOperationException error)
        {
            GD.PrintErr($"Industrial start: {error.Message}; factories={factories.Count}; ticks={ticks}");
            GetTree().Quit(1);
        }


        void Ensure(GoodsId good, int quantity)
        {
            int id = (int)good;
            if (_warehouse.Stock[id] >= quantity) return;
            if (_sites.Any(site => ExtractedGood(site.Type) == id))
            {
                while (_warehouse.Stock[id] < quantity)
                {
                    var deposit = _sites.Where(site => ExtractedGood(site.Type) == id && site.Remaining > 0)
                        .MinBy(site => site.Position.DistanceSquaredTo(_warehouse.Position))
                        ?? throw new InvalidOperationException($"All {good} deposits are exhausted");
                    Route(deposit, _warehouse);
                    Until(() => _warehouse.Stock[id] >= quantity ||
                        deposit.Remaining == 0 && courier.All(i=>_workers[i].Amount==0), $"gather {good}");
                    StopCourier();
                }
                return;
            }

            var product = Recipes.Single(pair => pair.Value.Output == id);
            var factory = Factory(product.Key);
            int missing = quantity - _warehouse.Stock[id];
            while (factory.Stock[id] < missing)
            {
                int starting=factory.Stock[id];
                int batches=Math.Min(4,missing-starting);
                foreach(var input in product.Value.Input)
                {
                    int needed=Math.Max(0,batches*input.Count-factory.Stock[input.Good]);
                    if(needed==0) continue;
                    Ensure((GoodsId)input.Good,needed);
                    Route(_warehouse,factory);
                    Until(()=>factory.Stock[input.Good]>=batches*input.Count ||
                        factory.Stock[id]>starting,$"feed {good} with {Goods[input.Good]}");
                    StopCourier();
                }
                Until(()=>factory.Stock[id]>starting,$"manufacture {good}");
            }
            Route(factory, _warehouse);
            Until(() => _warehouse.Stock[id] >= quantity, $"move {good} to warehouse");
            StopCourier();
            products.Add(good);
        }

        Site Factory(SiteType type)
        {
            if (factories.TryGetValue(type, out var existing)) return existing;
            if (Requirements.TryGetValue(type,out var prerequisites))
                foreach (var prerequisite in prerequisites) Factory(prerequisite);
            while (_warehouse.Tier < RequiredStage(type))
            {
                var stage = Stages[_warehouse.Tier];
                foreach (var prerequisite in stage.Requires) Factory(prerequisite);
                foreach (var c in stage.Cost) Ensure((GoodsId)c.Good,c.Count);
                ApplyOrder(1,"advance",_sites.IndexOf(_warehouse),0,Vector2.Zero,0,Array.Empty<int>());
                if (_warehouse.UpgradeLeft == 0) throw new InvalidOperationException($"Upgrade failed: {UpgradeIssue(_warehouse)}");
                Until(() => _warehouse.UpgradeLeft == 0,stage.Name);
            }
            // Survey the ground reached by the last trip, just like the frame loop.
            // A production chain may outgrow the starting clearing. Place new sites
            // on the visible fringe of finished buildings before expanding further.
            RefreshSurvey(1);
            var points = from origin in _sites.Where(s => s.Owner == 1 && s.Ready)
                from radius in new[] { 107, 116, 130, 145, 155 }
                from i in Enumerable.Range(0, 32)
                let point = Wrap(origin.Position + Vector2.FromAngle(Mathf.Tau*i/32) * radius)
                where PlacementIssue(point, true, type) == null && PlacementIssue(point) == null
                orderby GapSquared(point, _warehouse.Position)
                select (Vector2?)point;
            var position = points.FirstOrDefault()
                ?? throw new InvalidOperationException($"No visible construction site for {type} on {_map}");
            int before = _sites.Count;
            ApplyOrder(1, "build", (int)type, 0, position, 0, Array.Empty<int>());
            if (_sites.Count != before + 1) throw new InvalidOperationException($"Could not place {type}");
            var site = _sites[^1];
            foreach (var input in ConstructionMaterials(type))
            {
                int missing = input.Count - site.Stock[input.Good];
                if (missing <= 0) continue;
                Ensure((GoodsId)input.Good, missing);
                Route(_warehouse, site);
                Until(() => site.Ready || site.Stock[input.Good] >= input.Count, $"supply {type} with {Goods[input.Good]}");
                StopCourier();
            }
            Route(_warehouse, site);
            Until(() => site.Ready, $"build {type}");
            StopCourier();
            factories.Add(type, site);
            return site;
        }

        void Route(Site source, Site destination)
        {
            var issue = RouteIssue(1, source, destination);
            if (issue != null) throw new InvalidOperationException($"{source.Type} → {destination.Type}: {issue}");
            var assigned=ExtractedGood(source.Type)>=0 ? courier : new[]{0};
            ApplyOrder(1, "order", _sites.IndexOf(source), _sites.IndexOf(destination), Vector2.Zero, 0, assigned);
        }

        void StopCourier()
        {
            ApplyOrder(1, "stop", 0, 0, Vector2.Zero, 0, courier);
            if (courier.All(i=>_workers[i].Amount==0)) return;
            ApplyOrder(1, "unload", 0, 0, Vector2.Zero, 0, courier);
            Until(() => courier.All(i=>_workers[i].Amount==0), "empty courier");
        }

        void Until(Func<bool> condition, string step)
        {
            int start=ticks;
            for (int i = 0; i < 20000 && !condition(); i++, ticks++) Simulate(.1);
            string category=step.Split(' ')[0];
            timeByTask[category]=timeByTask.GetValueOrDefault(category)+ticks-start;
            if (!condition()) throw new InvalidOperationException($"{step}: {_workers[0].Status} at {_workers[0].Position} from {_workers[0].Source?.Position} to {_workers[0].Destination?.Position} · goal={(_workers[0].Destination is { } dest ? WorkPoint(dest,0) : Vector2.Zero)} · peers={string.Join(",",_workers.Skip(1).Select(w=>w.Position))} · {_warehouse.Stock.Sum()}/{YardSize(_warehouse)} · {string.Join(",",_warehouse.Stock)}");
        }
    }
}
