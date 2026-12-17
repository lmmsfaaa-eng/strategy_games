using Godot;
using System;
using System.Linq;
using System.Collections.Generic;

namespace IH.Client;

public partial class Kuzua
{
    private Label _population = null!;
    private Button _cancelRecruit = null!;
    private const int TrainingSlots = 5;

    private static readonly Dictionary<SiteType, SiteType[]> Requirements = new()
    {
        [SiteType.ClanForge] = new[] { SiteType.Workshop },
        [SiteType.CaravanInn] = new[] { SiteType.Workshop },
        [SiteType.WatchTree] = new[] { SiteType.Workshop },
        [SiteType.Port] = new[] { SiteType.Workshop },
        [SiteType.Watchtower] = new[] { SiteType.Barracks },
        [SiteType.Barracks] = new[] { SiteType.Workshop },
        [SiteType.Kiln] = new[] { SiteType.Workshop },
        [SiteType.Foundry] = new[] { SiteType.Kiln },
        [SiteType.Brickworks] = new[] { SiteType.Kiln },

    };

    private SiteType? MissingBuilding(long owner, SiteType type)
    {
        if (Requirements.TryGetValue(type,out var required))
            foreach (var dependency in required)
                if (!_sites.Any(s => s.Owner == owner && s.Ready && s.Type == dependency)) return dependency;
        return null;
    }

    private static int RecruitSeconds(UnitJob role) => role switch
    {
        UnitJob.Laborer => 30, UnitJob.Scout => 6, UnitJob.Archer => 8,
        UnitJob.Guard => 10, UnitJob.Spear => 12, _ => 20
    };

    private int CapacityFor(long owner) => 8 + FarmSlots(owner) * _sites.Count(s => s.Owner == owner && s.Ready && s.Type == SiteType.Farm);
    private int Occupied(long owner) => _workers.Count(w => w.Owner == owner && w.Health > 0)
        + _sites.Where(s => s.Owner == owner).Sum(s => s.Recruits.Count);

    private static int RequiredBarracks(UnitJob role) => role switch
    {
        UnitJob.Guard => 2,
        UnitJob.Spear or UnitJob.Armor => 3,
        _ => 1
    };

    private static int QueueCapacity(Site site) => site.Type == SiteType.Warehouse ? 1 : TrainingSlots;

    private static bool Unlocked(Site site, UnitJob role) =>
        site.Ready && Units.TryGetValue(role, out var spec) && site.Type == spec.Trainer &&
        site.Tier >= RequiredBarracks(role);

    private string? RecruitIssue(long owner, Site trainer, UnitJob role)
    {
        if (trainer.Owner != owner || !Unlocked(trainer,role)) return "Набор недоступен";
        if (trainer.UpgradeLeft > 0) return "Идёт развитие";
        if (trainer.Course != 0) return "Идут учения";
        if (trainer.Recruits.Count >= QueueCapacity(trainer)) return "Очередь заполнена";
        if (Occupied(owner) >= CapacityFor(owner)) return "Нужна ферма";
        if (_workers.Count + _sites.Sum(s => s.Recruits.Count) >= 240) return "Достигнут предел отрядов";
        foreach (var c in Units[role].Cost)
        {
            int missing = c.Count - FreeStock(trainer,c.Good);
            if (missing > 0) return $"Нужно ещё · {Goods[c.Good]} ×{missing}";
        }
        return null;
    }

    private void Train(long owner, int role, int index)
    {
        if (index < 0 || index >= _sites.Count || _sites[index].Owner != owner ||
            !Units.TryGetValue((UnitJob)role, out var spec)) return;
        var trainer = _sites[index];
        var job = (UnitJob)role;
        if (RecruitIssue(owner,trainer,job) is { } reason)
        {
            NotifyShipment(owner,reason,Cue.Blocked);
            return;
        }
        foreach (var cost in spec.Cost) trainer.Stock[cost.Good] -= cost.Count;
        trainer.Recruits.Add(job);
        NotifyShipment(owner,$"{NameOf(trainer.Type)} · {spec.Name} · {trainer.Recruits.Count}/{QueueCapacity(trainer)}");
    }

    private void CancelRecruit(long owner, int index, int slot = -1)
    {
        if (index < 0 || index >= _sites.Count) return;
        var site = _sites[index];
        if (site.Owner != owner || site.Recruits.Count == 0) return;
        if (slot == -1) slot = site.Recruits.Count - 1;
        if (slot < 0 || slot >= site.Recruits.Count) return;
        var spec = Units[site.Recruits[slot]];
        if (site.Type==SiteType.Warehouse ? site.Stock.Sum()+spec.Cost.Sum(c=>c.Count)>YardSize(site) : spec.Cost.Any(c => site.Stock[c.Good] + c.Count > Capacity))
        {
            NotifyShipment(owner,"Освободите место для возврата материалов",Cue.Blocked);
            return;
        }
        foreach (var c in spec.Cost) site.Stock[c.Good] += c.Count;
        site.Recruits.RemoveAt(slot);
        if (slot == 0) site.TrainingTime = 0;
        NotifyShipment(owner,$"{spec.Name} · материалы возвращены");
    }

    private void TickTraining(Site site,double delta)
    {
        var role = site.Recruits[0];
        site.TrainingTime += delta;
        if (site.TrainingTime + .000001 < RecruitSeconds(role)) return;
        var spec = Units[role];
        long owner = site.Owner;
        var offset = new Vector2((_workers.Count % 5 - 2) * 14, 48 + _workers.Count % 3 * 13);
        var recruit = new Worker(SafeGoal(Wrap(site.Position+offset),HasPass(owner)))
            { MoveTarget = site.Rally, Owner = owner, Job = role, Health = spec.Health };
        _workers.Add(recruit);
        site.Recruits.RemoveAt(0);
        site.TrainingTime = 0;
        NotifyShipment(owner,$"Набор завершён · {spec.Name}",Cue.Build);
    }

    private void VerifyDevelopment()
    {
        int before = _sites.Count;
        ApplyOrder(1,"build",(int)SiteType.Assembly,0,new Vector2(637,365),0,Array.Empty<int>());
        bool gated = _sites.Count == before && RequiredStage(SiteType.Assembly) == 3 &&
            new[]{SiteType.Fuelworks,SiteType.EngineWorks,SiteType.ArmorWorks}.All(type=>RequiredStage(type)==2);
        _warehouse.Stock[0] = 30;
        for (int i = 0; i < 3; i++) Train(1,(int)UnitJob.Laborer,0);
        bool capped = _warehouse.Recruits.Count == 1 && _warehouse.Stock[0] == 24;
        for (int i = 0; i < 23; i++) Simulate(.1);
        RestoreParty(CaptureParty());
        bool kept = _warehouse.Recruits.Count == 1 && Math.Abs(_warehouse.TrainingTime - 2.3) < .001;
        CancelRecruit(1,0);
        bool refund = _warehouse.Stock[0] == 30 && _warehouse.Recruits.Count == 0 && _warehouse.TrainingTime == 0;
        Train(1,(int)UnitJob.Laborer,0);
        for (int i = 0; i < 299; i++) Simulate(.1);
        capped &= _workers.Count == 6 && _warehouse.Recruits.Count == 1;
        Simulate(.1);
        bool trained = _workers.Count == 7 && _warehouse.Recruits.Count == 0;
        ApplyOrder(1,"build",(int)SiteType.Farm,0,new Vector2(637,365),0,new[] {0});
        for (int i = 0; i < 900 && !_sites[^1].Ready; i++) Simulate(.1);
        bool farm = _sites[^1].Type == SiteType.Farm && _sites[^1].Ready && CapacityFor(1) == 14;
        _sites.Add(new Site(SiteType.Workshop,new Vector2(460,340)));
        _sites.Add(new Site(SiteType.Kiln,new Vector2(420,340)));
        int boards = (int)GoodsId.Boards, stone = (int)GoodsId.Stone;
        _warehouse.Stock[boards] = 8;
        _warehouse.Stock[stone] = 8;
        _warehouse.Stock[(int)GoodsId.Bricks]=16;
        Advance(2,0);
        bool secure = _warehouse.UpgradeLeft == 0 && _warehouse.Stock[boards] == 8;
        Advance(1,0);
        Advance(1,0);
        Train(1,(int)UnitJob.Laborer,0);
        for (int i = 0; i < 52; i++) Simulate(.1);
        RestoreParty(CaptureParty());
        bool paid = _warehouse.Stock[(int)GoodsId.Bricks] == 0 && _warehouse.Stock[boards] == 8 && _warehouse.Stock[stone] == 8 && _warehouse.Recruits.Count == 0
            && Math.Abs(_warehouse.UpgradeLeft-(Stages[1].Seconds-5.2)) < .001 && BaseStage(1) == 1;
        for (int i = 0; _warehouse.UpgradeLeft > 0 && i < 500; i++) Simulate(.1);
        RestoreParty(CaptureParty());
        bool town = BaseStage(1) == 2 && BaseStage(2) == 1 && _warehouse.UpgradeLeft == 0;
        bool drills = VerifyDrills();
        GD.Print($"Drills: {drills}");
        GD.Print($"Capital: secure={secure}, paid={paid}, town={town}");
        GD.Print($"Development: gated={gated}, cap={capped}, saved={kept}, refund={refund}, trained={trained}, farm={farm}");
        GetTree().Quit(gated && capped && kept && refund && trained && farm && secure && paid && town && drills ? 0 : 1);
    }

    private static string TrainingSummary(Site s)
    {
        if (s.Recruits.Count == 0) return "";
        var role = s.Recruits[0];
        int remaining = (int)Math.Ceiling(RecruitSeconds(role)-s.TrainingTime);
        return $"Найм · {Units[role].Name} · {remaining} с · {s.Recruits.Count}/{QueueCapacity(s)}\n";
    }
}
