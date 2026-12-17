using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private enum UnitJob { Laborer, Scout, Guard, Archer, Spear, Armor }
    private sealed record UnitSpec(string Name, string Model, int Health, float Speed, float Range, int Damage,
        double Interval, SiteType Trainer, CargoNeed[] Cost);
    private static readonly Dictionary<UnitJob, UnitSpec> Units = new()
    {
        [UnitJob.Laborer] = new("Строитель", "worker", 55, 84, 23, 7, 1.1, SiteType.Warehouse, new[] { Need(GoodsId.Logs, 6) }),
        [UnitJob.Scout] = new("Разведчик", "scout", 52, 116, 22, 6, .8, SiteType.Barracks, new[] { Need(GoodsId.Boards, 3) }),
        [UnitJob.Guard] = new("Страж", "warrior", 100, 77, 26, 18, .85, SiteType.Barracks, new[] { Need(GoodsId.Tools, 1), Need(GoodsId.Steel, 2) }),
        [UnitJob.Archer] = new("Лучник", "archer", 65, 79, 100, 13, 1.25, SiteType.Barracks, new[] { Need(GoodsId.Boards, 4) }),
        [UnitJob.Spear] = new("Копейщик", "spearman", 92, 71, 35, 13, .85, SiteType.Barracks, new[] { Need(GoodsId.Steel, 2), Need(GoodsId.Armor, 1) }),
        [UnitJob.Armor] = new("Бронемашина", "tank", 210, 65, 125, 28, 1.5, SiteType.Barracks, new[] { Need(GoodsId.VehicleKit, 1) }),
    };

    private static IEnumerable<int> SupplyGoods(SiteType type) =>
        (Recipes.TryGetValue(type, out var recipe) ? recipe.Input : Array.Empty<CargoNeed>())
        .Concat(CoalFiring.TryGetValue(type,out var alternative) ? alternative.Input : Array.Empty<CargoNeed>())
        .Concat(Units.Values.Where(u => u.Trainer == type).SelectMany(u => u.Cost))
        .Select(i => i.Good).Where(good => recipe == null || good != recipe.Output).Distinct();

    private void VerifyCombat()
    {
        var factory = new Site(SiteType.Barracks, new Vector2(720, 340)) { Tier = 3 };
        factory.Stock[(int)GoodsId.VehicleKit] = 1;
        _sites.Add(factory);
        int before = _workers.Count;
        ApplyOrder(1, "train", (int)UnitJob.Armor, _sites.IndexOf(factory), Vector2.Zero, 0, Array.Empty<int>());
        for (int i = 0; i < 200; i++) Simulate(.1);
        if (_workers.Count != before + 1 || _workers[^1].Job != UnitJob.Armor) { GetTree().Quit(1); return; }
        var armor = _workers[^1];
        var foe = new Worker(armor.Position + new Vector2(95, 0)) { Owner = 2, Job = UnitJob.Scout, Health = 52 };
        _workers.Add(foe);
        ApplyOrder(1, "attack", 0, 0, foe.Position, 0, new[] { before });
        for (int i = 0; i < 40; i++) Simulate(.1);
        bool combat = foe.Health == 0 && factory.Stock[(int)GoodsId.VehicleKit] == 0;

        var store = new Site(SiteType.Warehouse, new Vector2(910, 450)) { Owner = 2 };
        int destination = _sites.Count;
        _sites.Add(store);
        ApplyOrder(1, "trade", 0, destination, Vector2.Zero, 2, Array.Empty<int>());
        var caravan = _shipments.Single();
        armor.Position = PositionOf(caravan) + new Vector2(0, 12);
        ApplyOrder(1, "escort", 0, 0, PositionOf(caravan), 0, new[] { before });
        var thief = new Worker(PositionOf(caravan) + new Vector2(10, 0)) { Owner = 2 };
        _workers.Add(thief);
        ApplyOrder(2, "raid", 0, 0, PositionOf(caravan), 0, new[] { _workers.Count - 1 });
        for (int i = 0; i < 270; i++) Simulate(.1);
        bool escorted = thief.Health == 0 && store.Stock[0] == 2 && _shipments.Count == 0;
        GD.Print($"Combat: arsenal={combat}, escort={escorted}, raiderHP={thief.Health}, delivered={store.Stock[0]}");
        GetTree().Quit(combat && escorted ? 0 : 1);
    }

    private void CombatOrder(long owner, string order, int target, Vector2 point, Worker[] selection)
    {
        if (!point.IsFinite()) return;
        var enemy = order == "attack" ? _workers.Where(w => !w.Aboard && w.Owner != owner && w.Health > 0 && Gap(w.Position, point) < 19 && Observes(owner, w.Position))
            .MinBy(w => GapSquared(w.Position, point)) : null;
        var escort = order == "escort" ? FindShipment(owner, target, point, friendly: true) : null;
        if (enemy == null && escort == null) return;
        foreach (var fighter in selection.Where(w => w.Job != UnitJob.Laborer))
        {
            _raidTargets.RemoveAll(assignment => assignment.Worker == fighter);
            ResetOrders(fighter);
            fighter.Enemy = enemy;
            fighter.Escort = escort;
        }
    }

    private readonly record struct FighterStrike(Worker Attacker,Worker Defender,int Damage);
    private readonly List<FighterStrike> _fighterStrikes = new();
    private bool _collectFighterStrikes;

    private void TickFighter(Worker fighter, double seconds)
    {
        var spec = Units[fighter.Job];
        fighter.AttackCooldown = Math.Max(0, fighter.AttackCooldown - seconds);
        if (fighter.Enemy is { } quarry &&
            (quarry.Health <= 0 || quarry.Aboard || !Observes(fighter.Owner,quarry.Position))) fighter.Enemy = null;
        var enemy = fighter.Stance == Stance.Normal ? fighter.Enemy : TacticalTarget(fighter,spec.Range);
        if (enemy == null && _raidTargets.FirstOrDefault(item => item.Worker == fighter).Target is { } target)
        {
            var point = PositionOf(target);
            enemy = _workers.Where(w => w.Health > 0 && w.Owner != fighter.Owner && ReferenceEquals(w.Escort, target) &&
                Gap(w.Position, point) < 92).MinBy(w => GapSquared(w.Position, fighter.Position));
            if (enemy == null)
            {
                if (Gap(fighter.Position, point) > 25) Advance(point);
                fighter.Status = "Перехватывает караван";
                return;
            }
        }
        if (enemy == null && fighter.Escort is { } caravan)
        {
            var position = PositionOf(caravan);
            enemy = _raidTargets.Where(t => ReferenceEquals(t.Target, caravan) && t.Worker.Health > 0
                && Gap(t.Worker.Position, position) < 80).Select(t => t.Worker)
                .OrderBy(w => w.Job == UnitJob.Laborer).ThenBy(w => GapSquared(w.Position, fighter.Position)).FirstOrDefault();
            if (enemy == null)
            {
                var offset = Near(position,fighter.Position) - position;
                if (offset.Length() > 29) Advance(Wrap(position + offset.Normalized() * 24));
                fighter.Status = "Сопровождает";
                return;
            }
        }
        if (enemy != null)
        {
            if (Gap(fighter.Position, enemy.Position) > spec.Range) Advance(enemy.Position);
            else
            {
                if (fighter.AttackCooldown == 0)
                {
                    int damage=Impact(fighter,enemy);
                    if(_collectFighterStrikes) _fighterStrikes.Add(new FighterStrike(fighter,enemy,damage));
                    else Hurt(enemy,damage,fighter.Owner,fighter);
                    fighter.AttackCooldown = spec.Interval;
                }
                if (fighter.Escort is { } convoy && Gap(fighter.Position, PositionOf(convoy)) > 27)
                    Advance(PositionOf(convoy));
            }
            fighter.Status = "Атакует";
        }
        else if (fighter.MoveTarget is { } goal)
        {
            Advance(goal);
            fighter.Status = fighter.Stance switch { Stance.Patrol => "Патрулирует", Stance.Sweep => "Идёт с боем", _ => "Идёт" };
            if (fighter.Position == goal)
            {
                if (fighter.Stance == Stance.Patrol && fighter.ReturnPoint is { } back)
                    (fighter.MoveTarget,fighter.ReturnPoint) = (back,goal);
                else { fighter.MoveTarget = null; fighter.Stance = Stance.Normal; }
            }
        }
        else fighter.Status = fighter.Stance == Stance.Hold ? "Держит позицию" : "На позиции";

        void Advance(Vector2 to) => fighter.Position = Travel(fighter.Position, to, spec.Speed * (float)seconds, fighter.Owner);
    }
}
