using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private readonly record struct TowerStats(int Health,int Range,int Damage,double Interval);
    private static TowerStats TowerAt(int tier) => tier switch
    {
        3 => new(740,215,55,.7),
        2 => new(565,190,38,.8),
        _ => new(440,170,26,.9)
    };

    private void Hurt(Worker victim, int damage, long owner, Worker? attacker = null)
    {
        victim.Health = Math.Max(0,victim.Health-damage);
        BattleCue(owner);
        BattleCue(victim.Owner);
        if (victim.Health == 0)
        {
            victim.Amount = 0;
            victim.Loot = null;
            _raidTargets.RemoveAll(t=>t.Worker==victim);
            ResetOrders(victim);
            return;
        }
        if (victim.Job != UnitJob.Laborer || attacker == null || attacker.Job == UnitJob.Laborer ||
            victim.MoveTarget != null || _raidTargets.Any(t=>t.Worker==victim)) return;
        // Do not replace a haul/repair order. The worker only responds to a hit,
        // and a direct move command always lets the player evacuate them.
        LeaveMine(victim);
        victim.ReturnPoint ??= victim.Position;
        victim.DefenceLeft = 2.5;
        if (victim.Enemy is not { Health:>0 } current ||
            GapSquared(attacker.Position,victim.Position)<GapSquared(current.Position,victim.Position))
            victim.Enemy = attacker;
    }

    private bool DefendingBuilder(Worker worker, double dt)
    {
        worker.AttackCooldown = Math.Max(0,worker.AttackCooldown-dt);
        if (worker.DefenceLeft <= 0) return false;
        worker.DefenceLeft -= dt;
        var anchor = worker.ReturnPoint ?? worker.Position;
        if (worker.Enemy is not { Health:>0, Aboard:false } enemy || worker.DefenceLeft<=0 ||
            GapSquared(anchor,enemy.Position)>125*125 || !Observes(worker.Owner,enemy.Position))
        {
            worker.DefenceLeft = 0;
            worker.ReturnPoint = null;
            worker.Enemy = null;
            if (worker.Destination == null && worker.Structure == null && Gap(anchor,worker.Position)>8)
                worker.MoveTarget = anchor;
            worker.Status = worker.Destination != null || worker.Structure != null ? "Возвращается к работе" :
                worker.Amount > 0 ? "Груз в руках" : "Без приказа";
            return false;
        }
        var spec = Units[worker.Job];
        worker.Status = "Отбивается";
        if (Gap(worker.Position,enemy.Position)>spec.Range)
            worker.Position = Travel(worker.Position,enemy.Position,spec.Speed*(float)dt,worker.Owner);
        else if (worker.AttackCooldown <= .000001)
        {
            Hurt(enemy,Impact(worker,enemy),worker.Owner,worker);
            worker.AttackCooldown = spec.Interval;
        }
        return true;
    }

    private bool Threatens(Worker unit,long owner) =>
        unit.Structure?.Owner == owner ||
        unit.Job != UnitJob.Laborer && unit.Enemy?.Owner == owner ||
        unit.Stance == Stance.Sweep && _workers.Any(w=>w.Owner==owner && !w.Aboard && w.Health>0 &&
            GapSquared(w.Position,unit.Position)<=125*125) ||
        _raidTargets.Any(r=>r.Worker==unit && r.Target.Owner==owner);

    private void Defend(Site tower,double dt)
    {
        var stats=TowerAt(tower.Tier);
        tower.Reload=Math.Max(0,tower.Reload-dt);
        if (tower.Reload>.000001) return;
        var intruder = _workers.Where(w=>w.Health>0 && !w.Aboard && w.Owner!=tower.Owner &&
            GapSquared(w.Position,tower.Position)<=stats.Range*stats.Range && Threatens(w,tower.Owner))
            .MinBy(w=>GapSquared(w.Position,tower.Position));
        if (intruder == null) return;
        tower.Reload=stats.Interval;
        Hurt(intruder,stats.Damage,tower.Owner);
    }
}
