using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private Button _advance = null!;
    private sealed record Stage(string Name, int Seconds, SiteType[] Requires, CargoNeed[] Cost, string Benefit);
    private static readonly Stage[] Stages =
    {
        new("Поселение",0,Array.Empty<SiteType>(),Array.Empty<CargoNeed>(),""),
        new("Город",32,Array.Empty<SiteType>(),new[]{Need(GoodsId.Bricks,16)},"Промышленность и заводы компонентов для торговли"),
        new("Столица",50,Array.Empty<SiteType>(),new[]{Need(GoodsId.MachineParts,8),Need(GoodsId.Bricks,18),Need(GoodsId.Stone,16)},"Бетонный двор и сборка бронемашин")
    };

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
        if (!s.Ready || s.Type != SiteType.Warehouse || s.Tier >= Stages.Length) return "Недоступно";
        if (s.Recruits.Count > 0) return "Дождитесь найма";
        if (_sites.Any(other => other.Owner == s.Owner && other.UpgradeLeft > 0)) return "Идёт развитие";
        if (s.Tier < BaseStage(s.Owner)) return "Выберите главный склад";
        var next = Stages[s.Tier];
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
        var next = Stages[site.Tier];
        foreach (var c in next.Cost) site.Stock[c.Good] -= c.Count;
        site.UpgradeLeft = next.Seconds;
        NotifyShipment(owner,$"Развитие · {next.Name} · {next.Seconds} с");
    }

    private void UpdateAdvance()
    {
        if (_selectedSite is not { Ready:true, Type:SiteType.Warehouse, Tier:<3 } site ||
            site.Owner != LocalOwner || site.Tier != BaseStage(LocalOwner) || site.Recruits.Count > 0)
        {
            _advance.Hide();
            return;
        }
        var next = Stages[site.Tier];
        var reason = UpgradeIssue(site);
        _advance.Disabled = reason != null;
        _advance.Text = site.UpgradeLeft > 0 ? $"{next.Name} · {Math.Ceiling(site.UpgradeLeft)} с" : reason ?? $"Развить · {next.Name}";
        _advance.TooltipText = $"{next.Name} · {next.Seconds} с\n{next.Benefit}\n{string.Join(" + ", next.Requires.Select(NameOf))}\nНа этом складе: {Price(next.Cost)}\nВо время развития найм здесь приостановлен.";
        _advance.Show();
    }
}
