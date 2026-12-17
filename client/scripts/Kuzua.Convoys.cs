using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private int _selectedShipment;

    private Shipment? FindShipment(long owner, int id, Vector2 position, bool friendly)
    {
        if (!position.IsFinite()) return null;
        return _shipments.Where(shipment => shipment.Home<0 && (shipment.Owner == owner) == friendly &&
                (friendly || Observes(owner, PositionOf(shipment))) &&
                (id > 0 ? shipment.Id == id : GapSquared(PositionOf(shipment), position) < 24 * 24))
            .MinBy(shipment => GapSquared(PositionOf(shipment), position));
    }

    private bool CaravanVisible(Shipment shipment) =>
        shipment.Owner == LocalOwner || shipment.Partner == LocalOwner || !IsAuthority || Observes(LocalOwner, PositionOf(shipment));

    private Vector2 WagonScreenAt(Shipment shipment) =>
        _camera.UnprojectPosition((_wagons.TryGetValue(shipment.Id, out var wagon)
            ? wagon.Position : Ground(PositionOf(shipment))) + Vector3.Up * .29f);

    private Shipment? HitCaravan(Vector2 pointer) => _shipments
        .Where(shipment => CaravanVisible(shipment) && WagonScreenAt(shipment).DistanceSquaredTo(pointer) < 23 * 23)
        .MinBy(shipment => WagonScreenAt(shipment).DistanceSquaredTo(pointer));

    private Shipment? InspectedCaravan => _selectedShipment == 0 ? null :
        _shipments.FirstOrDefault(shipment => shipment.Id == _selectedShipment && CaravanVisible(shipment));

    private bool IssueCaravanOrder(Shipment caravan)
    {
        if (caravan.Home>=0) { PresentNotice("Сухопутные отряды не выходят на воду",Cue.Blocked); return true; }
        if (caravan.Owner == LocalOwner)
        {
            if (!_selected.Any(w => w.Job != UnitJob.Laborer && w.Health > 0))
            {
                PresentNotice("Для сопровождения выделите бойцов", Cue.Blocked);
                return true;
            }
            Send("escort", caravan.Id, 0, PositionOf(caravan));
        }
        else
        {
            if (!_selected.Any(w => w.Job == UnitJob.Laborer && w.Amount == 0 && w.Health > 0))
            {
                PresentNotice("Для захвата груза нужен рабочий со свободными руками", Cue.Blocked);
                return true;
            }
            Send("raid", caravan.Id, 0, PositionOf(caravan));
        }
        ShowOrderMarker(PositionOf(caravan));
        return true;
    }

    private string CaravanDescription(Shipment caravan)
    {
        if (caravan.Patrol)
        {
            if (caravan.Owner!=LocalOwner) return PartyName(caravan.Owner);
            var follow=_shipments.Find(s=>s.Id==caravan.Follow);
            return follow==null ? "Дозор · защищает свои суда рядом" : follow.Owner==LocalOwner ? "Сопровождение" : "Перехват";
        }
        if (caravan.Home>=0)
        {
            if (caravan.Owner!=LocalOwner) return $"{PartyName(caravan.Owner)} · груз неизвестен";
            var goal = ShipGoal(caravan);
            var time = Gap(goal,PositionOf(caravan))/BoatSpeed;
            return (caravan.Passengers!=null ? $"На борту · {caravan.Passengers.Length} чел." : caravan.Amount==0 ? "Обратный рейс" : $"{Goods[caravan.Good]} ×{caravan.Amount}") +
                (time < .01 ? " · ожидание причала" : $" · {System.Math.Ceiling(time)} с");
        }
        if (caravan.Origin>=0 && (caravan.Owner==LocalOwner || caravan.Partner==LocalOwner))
        {
            int boost=ProjectPercent(Project.Road,caravan.Owner)+(BetweenNations(caravan)?RouteBoost(caravan.Owner,caravan.Partner):0);
            return (caravan.Waiting?"Путь закрыт · ПКМ для объезда\n":"")+(caravan.Returning?"Обратный путь":"К партнёру")+
                " · "+(caravan.Amount==0?"Пусто":ListGoods(LoadOf(caravan)))+(boost==0?"":$"\nСкорость без охраны +{boost}%");
        }
        if (caravan.Owner != LocalOwner)
            return $"{PartyName(caravan.Owner)} · груз неизвестен\nПКМ с рабочим — перехват. Бойцы вступят в бой с охраной.";
        var destination = _sites[caravan.Target];
        var arrival = ShipmentDuration(PositionOf(caravan), destination.Position);
        return $"{Goods[caravan.Good]} ×{caravan.Amount} · {PartyName(destination.Owner)}\n" +
            (arrival < .1 ? "Ожидает разгрузки" : $"Примерно {System.Math.Ceiling(arrival)} сек. до прибытия") +
            " · ПКМ с бойцами — сопровождение";
    }

    private void DrawConvoyFeedback()
    {
        var mouse = GetLocalMousePosition();
        var hovered = HitCaravan(mouse);
        foreach (var shipment in _shipments.Where(CaravanVisible))
        {
            var point = WagonScreenAt(shipment);
            if (shipment.Home>=0) FleetOverlay(shipment,point);
            var marker = point - new Vector2(0, 24);
            var tint = FactionTint(shipment.Owner).Lightened(.28f);
            var outline = new Color("#182b27");
            DrawCircle(marker, 7, outline, true, -1, true);
            DrawCircle(marker, 5, tint, true, -1, true);
            if (shipment.Id == _selectedShipment || shipment == hovered)
            {
                DrawArc(ScreenAt(PositionOf(shipment)), 17, 0, Mathf.Tau, 24, tint, 2, true);
                if (shipment.Home<0 && shipment == hovered && _selected.Count > 0)
                {
                    string action = shipment.Owner == LocalOwner ? "ПКМ · Сопроводить" : "ПКМ · Перехватить";
                    DrawRect(new Rect2(marker + new Vector2(10, -13), new Vector2(131, 25)), outline);
                    DrawString(ThemeDB.FallbackFont, marker + new Vector2(16, 4), action, fontSize: 12);
                }
            }
        }
    }

    private void VerifyConvoys()
    {
        AddBase(2);
        int remote = _sites.FindIndex(site => site.Owner == 2 && site.Type == SiteType.Warehouse);
        ApplyOrder(1, "trade", 0, remote, new Vector2((int)GoodsId.Logs, 0), 2, System.Array.Empty<int>());
        ApplyOrder(1, "trade", 0, remote, new Vector2((int)GoodsId.Stone, 0), 1, System.Array.Empty<int>());
        var first = _shipments[0];
        var second = _shipments[1];
        var escort = new Worker(_warehouse.Position + new Vector2(10, 0)) { Owner = 1, Job = UnitJob.Guard, Health = 100 };
        _workers.Add(escort);
        _selected.Add(escort);
        bool bound = IssueCaravanOrder(second) && ReferenceEquals(escort.Escort, second);
        Simulate(.1);
        bool moving = escort.Escort is { } later && later.Id == second.Id && PositionOf(later) != PositionOf(second);
        var pair = CaptureParty();
        _selectedShipment = second.Id;
        RestoreParty(pair);
        bool restored = _workers[^1].Escort?.Id == second.Id && _shipments[0].Id == first.Id &&
            _shipments[1].Id == second.Id && _nextShipmentId > second.Id;
        var militia = new Worker(_warehouse.Position + new Vector2(20, 0)) { Owner = 2, Job = UnitJob.Guard, Health = 100 };
        _workers.Add(militia);
        ApplyOrder(2, "raid", first.Id, 0, PositionOf(first), 0, new[] { _workers.Count - 1 });
        bool noCollector = !_raidTargets.Any(item => item.Worker == militia);
        var collector = new Worker(militia.Position) { Owner = 2 };
        _workers.Add(collector);
        ApplyOrder(2, "raid", first.Id, 0, PositionOf(first), 0, new[] { _workers.Count - 2, _workers.Count - 1 });
        bool group = _raidTargets.Count == 2 && _raidTargets.All(item => item.Target.Id == first.Id);
        for (int i = 0; i < 40 && collector.Amount == 0; i++) Simulate(.1);
        bool captured = collector.Amount == 2 && collector.Cargo == (int)GoodsId.Logs &&
            _shipments.All(shipment => shipment.Id != first.Id) && _shipments.Any(shipment => shipment.Id == second.Id);
        var guarded = _shipments.Single();
        var point = PositionOf(guarded);
        var defender = _workers.First(w => w.Owner == 1 && w.Job == UnitJob.Guard);
        defender.Position = point + new Vector2(-9, 7);
        var attacker = new Worker(point + new Vector2(6, 18)) { Owner = 2, Job = UnitJob.Armor, Health = 210 };
        var carrier = new Worker(point + new Vector2(25, 9)) { Owner = 2 };
        _workers.Add(attacker);
        _workers.Add(carrier);
        ApplyOrder(2, "raid", guarded.Id, 0, point, 0, new[] { _workers.Count - 2, _workers.Count - 1 });
        for (int i = 0; i < 90 && carrier.Amount == 0; i++) Simulate(.1);
        bool armedRaid = defender.Health < Units[UnitJob.Guard].Health && attacker.Health < Units[UnitJob.Armor].Health &&
            carrier.Amount == 1 && carrier.Cargo == (int)GoodsId.Stone && _shipments.Count == 0;
        GD.Print($"Convoys: target={bound}, follows={moving}, restored={restored}, workerRequired={noCollector}, group={group}, capturedOnlyTarget={captured}, armedRaid={armedRaid}, guardHP={defender.Health}, raiderHP={attacker.Health}, carrierHP={carrier.Health}, haul={carrier.Amount}, routes={_raidTargets.Count}");
        GetTree().Quit(bound && moving && restored && noCollector && group && captured && armedRaid ? 0 : 1);
    }

    private void CaptureConvoy()
    {
        AddBase(2);
        int destination = _sites.FindIndex(site => site.Owner == 2 && site.Type == SiteType.Warehouse);
        ApplyOrder(1, "trade", 0, destination, new Vector2((int)GoodsId.Logs, 0), 6, System.Array.Empty<int>());
        var cargo = _shipments[0];
        _selectedShipment = cargo.Id;
        _focus = new Vector2(431, 325);
        _zoom = 7.3f;
        var escort = new Worker(_warehouse.Position + new Vector2(-19, 24)) { Job = UnitJob.Guard, Health = 100 };
        _workers.Add(escort);
        ApplyOrder(1, "escort", cargo.Id, 0, PositionOf(cargo), 0, new[] { _workers.Count - 1 });
        GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-convoy.png");
    }
}
