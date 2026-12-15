using Godot;
using System;
using System.Linq;

namespace IH.Client;

public partial class Kuzua
{
    private static int Strength(SiteType type) => type switch
    {
        SiteType.Warehouse => 520, SiteType.Farm => 160, SiteType.Watchtower => 310,
        SiteType.Barracks => 360, _ => 260
    };

    private void StructureOrder(long owner, int index, Worker[] group, bool repair)
    {
        if (index < 0 || index >= _sites.Count) return;
        var site = _sites[index];
        if (!site.Ready || ExtractedGood(site.Type) >= 0 || (site.Owner == owner) != repair) return;
        if (repair ? site.Wear == 0 : !Observes(owner,site.Position)) return;
        foreach (var unit in group)
        {
            if ((unit.Job == UnitJob.Laborer) != repair || (repair && unit.Amount > 0 && unit.Cargo != (int)GoodsId.Logs)) continue;
            _raidTargets.RemoveAll(t => t.Worker == unit);
            ResetOrders(unit);
            unit.Structure = site;
        }
    }

    private void TickSiege(Worker unit, Site site, double dt)
    {
        var spec = Units[unit.Job];
        unit.AttackCooldown = Math.Max(0,unit.AttackCooldown-dt);
        unit.Status = "Осада · " + NameOf(site.Type);
        if (Gap(unit.Position,site.Position) > spec.Range + Math.Max(24,Footprint(site)))
        {
            unit.Position = Travel(unit.Position,site.Position,spec.Speed*(float)dt,unit.Owner);
            return;
        }
        if (unit.AttackCooldown > 0) return;
        unit.AttackCooldown = spec.Interval;
        if (site.Wear == 0) NotifyShipment(site.Owner,"Под атакой · " + NameOf(site.Type),Cue.Raid);
        BattleCue(unit.Owner);
        site.Wear += unit.Job == UnitJob.Armor ? spec.Damage * 2 : spec.Damage;
        if (site.Wear < Strength(site.Type)) return;
        site.Wear = Strength(site.Type);
        site.Ready = false;
        site.Progress = site.UpgradeLeft = site.StudyLeft = site.TrainingTime = site.Reload = 0;
        site.BoatLeft = site.Boats = 0;
        site.Tier = 1;
        site.Course = 0;
        site.Rally = null;
        site.Recruits.Clear();
        Array.Clear(site.Stock);
        foreach (var actor in _workers.Where(w => w.Structure == site || w.Destination == site || w.Source == site))
        {
            ResetOrders(actor);
            actor.Status = actor.Amount > 0 ? "Груз в руках" : "Без приказа";
        }
        NotifyShipment(site.Owner,$"Разрушено · {NameOf(site.Type)} · доставьте материалы для восстановления",Cue.Raid);
        NotifyShipment(unit.Owner,"Цель разрушена · " + NameOf(site.Type),Cue.Build);
    }

    private void TickRepair(Worker worker, Site target, double dt)
    {
        if (target.Wear == 0)
        {
            ResetOrders(worker);
            worker.Status = worker.Amount > 0 ? "Груз в руках" : "Без приказа";
            return;
        }
        bool Reach(Site goal)
        {
            if (Gap(worker.Position,goal.Position) <= Math.Max(31,Footprint(goal)+12)) return true;
            worker.Position = Travel(worker.Position,goal.Position,112*(float)dt,worker.Owner);
            return false;
        }
        if (worker.Amount == 0)
        {
            var depot = _sites.Where(s => s.Ready && s.Type == SiteType.Warehouse && s.Owner == worker.Owner && FreeStock(s,0) > 0)
                .MinBy(s => GapSquared(worker.Position,s.Position));
            if (depot == null)
            {
                if (worker.Status != "Не хватает: брёвна") NotifyShipment(worker.Owner,"Для ремонта нужны брёвна на складе",Cue.Blocked);
                worker.Status = "Не хватает: брёвна";
                return;
            }
            worker.Status = "За брёвнами";
            if (!Reach(depot)) return;
            worker.Cargo = (int)GoodsId.Logs;
            worker.Amount = Math.Min(Math.Min(4,(target.Wear+39)/40),FreeStock(depot,0));
            depot.Stock[0] -= worker.Amount;
        }
        worker.Status = "Ремонт · " + NameOf(target.Type);
        if (!Reach(target)) return;
        worker.Work += dt;
        if (worker.Work < 1) return;
        worker.Work = 0;
        worker.Amount--;
        target.Wear = Math.Max(0,target.Wear-40);
        if (target.Wear == 0) NotifyShipment(worker.Owner,"Ремонт завершён · " + NameOf(target.Type),Cue.Build);
    }

    private void VerifySiege()
    {
        int id = _workers.Count;
        _workers.Add(new Worker(_warehouse.Position + new Vector2(40,0)){Owner=2,Job=UnitJob.Armor,Health=210});
        var attackers = new[]{id};
        ApplyOrder(2,"siege",0,0,Vector2.Zero,0,attackers);
        Simulate(.1);
        RestoreParty(CaptureParty());
        bool hit = _warehouse.Wear == 56 && _workers[id].Structure == _warehouse;
        ApplyOrder(2,"stop",0,0,Vector2.Zero,0,attackers);
        ApplyOrder(1,"repair",0,0,Vector2.Zero,0,new[]{0});
        for (int i=0;i<100;i++) Simulate(.1);
        bool fixedUp = _warehouse.Wear == 0 && _warehouse.Stock[0] == 6;
        var origin = new Site(SiteType.Warehouse,_warehouse.Position+new Vector2(210,0)){Owner=2};
        origin.Stock[0]=4;
        _sites.Add(origin);
        ApplyOrder(2,"siege",0,0,Vector2.Zero,0,attackers);
        for (int i=0;i<250 && _warehouse.Wear<504;i++) Simulate(.1);
        ApplyOrder(2,"trade",_sites.IndexOf(origin),0,Vector2.Zero,4,Array.Empty<int>());
        for (int i=0;i<100;i++) Simulate(.1);
        RestoreParty(CaptureParty());
        bool ruins = !_warehouse.Ready && _warehouse.Wear == Strength(SiteType.Warehouse)
            && _warehouse.Stock[0]==0 && _shipments.Count==1;
        ApplyOrder(1,"order",1,0,Vector2.Zero,0,new[]{0});
        // The sole builder must switch from timber to stone without a depot.
        for (int i=0;i<2600 && !_warehouse.Ready;i++) Simulate(.1);
        Simulate(.1);
        bool rebuilt = _warehouse.Ready && _warehouse.Wear==0 && _warehouse.Stock[0]==4 && _shipments.Count==0;
        _sites.Add(new Site(SiteType.Watchtower,_warehouse.Position+new Vector2(110,0)));
        Simulate(.1);
        bool neutral = _workers[id].Health == 210;
        ApplyOrder(2,"siege",0,0,Vector2.Zero,0,attackers);
        for (int i=0;i<125;i++) Simulate(.1);
        bool defended = _workers[id].Health == 0 && _warehouse.Ready;
        GD.Print($"Siege: hit={hit}, repair={fixedUp}, ruins={ruins}, rebuilt={rebuilt}, neutral={neutral}, defended={defended}");
        GetTree().Quit(hit && fixedUp && ruins && rebuilt && neutral && defended ? 0 : 1);
    }

    private void Defend(Site tower,double dt)
    {
        tower.Reload = Math.Max(0,tower.Reload-dt);
        if (tower.Reload > 0) return;
        var intruder = _workers.Where(w => w.Health > 0 && w.Owner != tower.Owner && Gap(w.Position,tower.Position) <= 155 &&
            (w.Structure?.Owner == tower.Owner || w.Enemy?.Owner == tower.Owner ||
             _raidTargets.Any(r => r.Worker == w && r.Target.Owner == tower.Owner)))
            .MinBy(w => GapSquared(w.Position,tower.Position));
        if (intruder == null) return;
        tower.Reload = 1;
        intruder.Health = Math.Max(0,intruder.Health-22);
        BattleCue(tower.Owner);
        if (intruder.Health == 0)
        {
            intruder.Amount = 0;
            _raidTargets.RemoveAll(r => r.Worker == intruder);
        }
    }
}
