using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private Button _advance = null!;
    private const int CapitalParts=12;
    private sealed record Stage(string Name, int Seconds, SiteType[] Requires, CargoNeed[] Cost, string Benefit);
    private static readonly Stage[] Stages =
    {
        new("Поселение",0,Array.Empty<SiteType>(),Array.Empty<CargoNeed>(),""),
        new("Город",32,Array.Empty<SiteType>(),new[]{Need(GoodsId.Bricks,16)},"Промышленность и заводы компонентов для торговли"),
        new("Столица",50,Array.Empty<SiteType>(),new[]{Need(GoodsId.MachineParts,CapitalParts),Need(GoodsId.Bricks,18),Need(GoodsId.Stone,16)},"Бетонный двор и сборка бронемашин")
    };

    private static readonly Stage[] CampStages =
    {
        new("Казармы I",0,Array.Empty<SiteType>(),Array.Empty<CargoNeed>(),""),
        new("Казармы II",22,Array.Empty<SiteType>(),new[]{Need(GoodsId.Boards,4),Need(GoodsId.Steel,2)},"Открыт страж"),
        new("Казармы III",34,Array.Empty<SiteType>(),new[]{Need(GoodsId.Tools,2),Need(GoodsId.Armor,2)},"Открыты копейщик и бронемашина")
    };

    private static Stage[] StagesFor(SiteType type) => type == SiteType.Barracks ? CampStages : Stages;

    private static int RequiredStage(SiteType type) => type switch
    {
        SiteType.Assembly or SiteType.Tunnel => 3,
        SiteType.EngineWorks or SiteType.ArmorWorks or SiteType.Fuelworks
            or SiteType.Foundry or SiteType.Toolworks or SiteType.AlloyWorks or SiteType.MachineWorks => 2,
        _ => 1
    };

    private int BaseStage(long owner) => _sites.Where(s => s.Owner == owner && s.Type == SiteType.Warehouse && s.Ready)
        .Select(s => s.Tier).DefaultIfEmpty(1).Max();

    private string? UpgradeIssue(Site s)
    {
        if (!s.Ready || s.Type is not (SiteType.Warehouse or SiteType.Barracks) || s.Tier >= Stages.Length) return "Недоступно";
        if (s.Recruits.Count > 0) return "Дождитесь найма";
        if (s.UpgradeLeft > 0) return "Идёт развитие";
        if (s.Type == SiteType.Barracks)
        {
            if (s.Course != 0) return "Идут учения";
            if (s.Tier >= BaseStage(s.Owner)) return "Сначала · " + Stages[s.Tier].Name;
        }
        else
        {
            if (_sites.Any(other => other.Owner == s.Owner && other.Type == SiteType.Warehouse && other.UpgradeLeft > 0)) return "Идёт развитие";
            if (s.Tier < BaseStage(s.Owner)) return "Выберите главный склад";
        }
        var next = StagesFor(s.Type)[s.Tier];
        foreach (var required in next.Requires)
            if (!_sites.Any(t => t.Ready && t.Type == required && t.Owner == s.Owner)) return "Нужно: " + NameOf(required);
        foreach (var c in next.Cost)
            if (FreeStock(s,c.Good) < c.Count) return $"Нужно: {Goods[c.Good]} ×{c.Count-FreeStock(s,c.Good)}";
        return null;
    }

    private void Advance(long owner,int index)
    {
        if (index < 0 || index >= _sites.Count || _sites[index].Owner != owner) return;
        var site = _sites[index];
        if (UpgradeIssue(site) is { } issue) { NotifyShipment(owner,issue,Cue.Blocked); return; }
        var next = StagesFor(site.Type)[site.Tier];
        foreach (var c in next.Cost) site.Stock[c.Good] -= c.Count;
        site.UpgradeLeft = next.Seconds;
        NotifyShipment(owner,$"Развитие · {next.Name} · {next.Seconds} с");
    }

    private void UpdateAdvance()
    {
        if (_selectedSite is not { Ready:true, Type:SiteType.Warehouse or SiteType.Barracks, Tier:<3 } site ||
            site.Owner != LocalOwner || site.Type == SiteType.Warehouse && site.Tier != BaseStage(LocalOwner) ||
            site.Recruits.Count > 0 || _selected.Count > 0)
        {
            _advance.Hide();
            return;
        }
        var next = StagesFor(site.Type)[site.Tier];
        var reason = UpgradeIssue(site);
        _advance.Disabled = reason != null;
        _advance.Text = site.UpgradeLeft > 0 ? $"{next.Name} · {Math.Ceiling(site.UpgradeLeft)} с" : $"Развить · {next.Name}";
        var benefit = site.Type == SiteType.Barracks ? "Новые виды отрядов в этих казармах" : next.Benefit;
        _advance.TooltipText = $"{next.Name} · {next.Seconds} с\n{benefit}\nДоставьте сюда · {Price(next.Cost)}\n{reason ?? "Во время развития найм здесь приостановлен."}";
        _advance.Show();
    }
}
