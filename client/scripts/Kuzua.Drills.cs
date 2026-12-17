using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private sealed record Drill(string Name, string Effect, int Seconds, CargoNeed[] Cost);
    private static readonly Drill[] Drills =
    {
        new("Строй", "Стражи, копейщики и лучники получают на 3 меньше урона за попадание.",18,
            new[]{Need(GoodsId.Boards,4),Need(GoodsId.Armor,2)}),
        new("Выучка", "Стражи, копейщики и лучники наносят на 4 больше урона за удар.",22,
            new[]{Need(GoodsId.Tools,2),Need(GoodsId.Steel,3)})
    };
    private readonly Button[] _drillButtons = new Button[2];

    private static bool Infantry(UnitJob job) => job is UnitJob.Guard or UnitJob.Spear or UnitJob.Archer;
    private int Doctrine(long owner)
    {
        int flags = 0;
        foreach (var site in _sites)
            if (site.Owner == owner) flags |= site.Studies;
        return flags;
    }

    private int Impact(Worker attacker, Worker defender)
    {
        int power = Units[attacker.Job].Damage;
        if (Infantry(attacker.Job) && (Doctrine(attacker.Owner) & 2) != 0) power += 4;
        if (attacker.Job == UnitJob.Spear && defender.Job == UnitJob.Armor) power *= 3;
        if (attacker.Job == UnitJob.Armor && defender.Job == UnitJob.Spear) power = power * 4 / 5;
        if (Infantry(defender.Job) && (Doctrine(defender.Owner) & 1) != 0) power -= 3;
        return Math.Max(1,power);
    }

    private string? DrillIssue(Site site,int id)
    {
        if (!site.Ready || site.Type != SiteType.Barracks) return "Нужны казармы";
        if ((Doctrine(site.Owner) & (1 << id)) != 0) return "Изучено";
        if (_sites.Any(s => s.Owner == site.Owner && s.Course == id+1)) return "Уже изучается";
        if (site.Course != 0 || site.Recruits.Count > 0 || site.UpgradeLeft > 0) return "Казармы заняты";
        if (BaseStage(site.Owner) < 2) return "Развейте склад до города";
        foreach (var cost in Drills[id].Cost)
            if (site.Stock[cost.Good] < cost.Count) return $"Доставьте в казармы: {Goods[cost.Good]} ×{cost.Count-site.Stock[cost.Good]}";
        return null;
    }

    private void Study(long owner,int index,int id)
    {
        if (index < 0 || index >= _sites.Count || id < 0 || id >= Drills.Length) return;
        var site = _sites[index];
        if (site.Owner != owner) return;
        if (DrillIssue(site,id) is { } reason) { NotifyShipment(owner,reason,Cue.Blocked); return; }
        foreach (var cost in Drills[id].Cost) site.Stock[cost.Good] -= cost.Count;
        site.Course = id+1;
        site.StudyLeft = Drills[id].Seconds;
        NotifyShipment(owner,$"Казармы · {Drills[id].Name} · {site.StudyLeft} с");
    }

    private void TickStudy(Site site,double delta)
    {
        site.StudyLeft -= delta;
        if (site.StudyLeft > .000001) return;
        site.StudyLeft = 0;
        int id = site.Course-1;
        site.Studies |= 1 << id;
        site.Course = 0;
        NotifyShipment(site.Owner,$"Изучено · {Drills[id].Name} · {Drills[id].Effect}",Cue.Build);
    }

    private Control SetupDrills()
    {
        for (int i = 0; i < Drills.Length; i++)
        {
            int id = i;
            _drillButtons[i] = Ui.Btn(Drills[i].Name,() =>
            {
                if (_selectedSite != null) Send("study",_sites.IndexOf(_selectedSite),id,Vector2.Zero);
            },Drills[i].Effect);
            _drillButtons[i].Hide();
        }
        return Ui.H(6,_drillButtons[0],_drillButtons[1]);
    }

    private void ShowDrills()
    {
        for (int id = 0; id < Drills.Length; id++)
        {
            var button = _drillButtons[id];
            if (_selectedSite is not { Ready:true, Type:SiteType.Barracks } site || site.Owner != LocalOwner || _selected.Count > 0)
            {
                button.Hide();
                continue;
            }
            var drill = Drills[id];
            var reason = DrillIssue(site,id);
            button.Text = drill.Name + (site.Course == id+1 ? $" · {Math.Ceiling(site.StudyLeft)} с" :
                (Doctrine(site.Owner) & (1 << id)) != 0 ? " · изучено" : $" · {drill.Seconds} с");
            button.TooltipText = $"{drill.Effect}\n{Price(drill.Cost)}\n{reason ?? "На время учений найм здесь недоступен"}";
            button.Disabled = reason != null;
            button.Show();
        }
    }

    private bool VerifyDrills()
    {
        var camp = new Site(SiteType.Barracks,_warehouse.Position + new Vector2(105,100));
        int index = _sites.Count;
        _sites.Add(camp);
        int boards = (int)GoodsId.Boards;
        _warehouse.Stock[boards] = 8;
        ApplyOrder(1,"order",0,index,Vector2.Zero,0,new[]{0});
        for (int i=0; i<200 && camp.Stock[boards]<8; i++) Simulate(.1);
        if (camp.Stock[boards] != 8) return false;
        Train(1,(int)UnitJob.Archer,index);
        camp.Stock[(int)GoodsId.Armor] = 4;
        Study(1,index,0);
        if (camp.Recruits.Count != 1 || camp.Course != 0) return false;
        for (int i=0;i<80;i++) Simulate(.1);
        if (_workers[^1].Job != UnitJob.Archer) return false;
        Study(2,index,0);
        if (camp.Course != 0) return false;
        ApplyOrder(1,"study",index,0,Vector2.Zero,0,Array.Empty<int>());
        Study(1,index,0);
        for (int i=0;i<60;i++) Simulate(.1);
        RestoreParty(CaptureParty());
        camp = _sites[index];
        if (Math.Abs(camp.StudyLeft-12)>.001 || camp.Stock[(int)GoodsId.Armor]!=2 || camp.Stock[boards]!=0) return false;
        for (int i=0;i<120;i++) Simulate(.1);
        camp.Stock[(int)GoodsId.Steel]=3;
        camp.Stock[(int)GoodsId.Tools]=2;
        Study(1,index,1);
        for (int i=0;i<220;i++) Simulate(.1);
        RestoreParty(CaptureParty());
        var archer = _workers[^1];
        var foe = new Worker(Vector2.Zero){ Owner=2,Job=UnitJob.Archer };
        return Doctrine(1)==3 && Doctrine(2)==0 && Impact(archer,foe)==17 && Impact(foe,archer)==10;
    }

    private static bool LegacyTrainer(UnitJob job,SiteType type) => (job,type) is
        (UnitJob.Scout,SiteType.Warehouse) or (UnitJob.Armor,SiteType.Assembly) or
        (UnitJob.Guard,SiteType.Toolworks) or (UnitJob.Archer,SiteType.Workshop) or (UnitJob.Spear,SiteType.ArmorWorks);
}
