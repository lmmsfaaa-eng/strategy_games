using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private Button _hireBuilder = null!;
    private Label _hireCaption = null!;
    private Control _hireClock = null!;
    private float _hireProgress;
    private Site? _openRecruiter;
    private readonly Dictionary<UnitJob, Label> _recruitLabels = new();
    private readonly Dictionary<UnitJob, Texture2D> _badges = new();
    private sealed record QueueView(Control Panel, Label Title, Button[] Slots, ProgressBar Progress);
    private QueueView _localQueue = null!;
    private QueueView? _catalogQueue;

    private bool SelectedCamp => CanRally && _selectedSite!.Type == SiteType.Barracks;

    private Control SetupRecruitment()
    {
        _hireBuilder = Ui.Btn("", () => OrderRecruit(_selectedSite,UnitJob.Laborer), variation:"Primary");
        _hireBuilder.FocusMode = FocusModeEnum.All;
        _hireBuilder.CustomMinimumSize = new Vector2(0,40);
        _hireBuilder.ClipContents = true;
        _hireClock = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _hireBuilder.AddChild(_hireClock);
        _hireClock.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect,margin:2);
        _hireClock.Draw += DrawHireClock;
        _hireCaption = Ui.Lbl("",15,Colors.White,true);
        _hireCaption.HorizontalAlignment = HorizontalAlignment.Center;
        _hireCaption.VerticalAlignment = VerticalAlignment.Center;
        _hireCaption.MouseFilter = MouseFilterEnum.Ignore;
        _hireBuilder.AddChild(_hireCaption);
        _hireCaption.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _hireBuilder.Hide();
        _localQueue = MakeQueue(false);
        _localQueue.Panel.Hide();
        return Ui.V(0,_hireBuilder,_localQueue.Panel);
    }

    // Draw a sector clipped to the button, so the advancing edge behaves like
    // a clock hand even when the HUD changes width. The label stays on top.
    private void DrawHireClock()
    {
        var half = _hireClock.Size * .5f;
        if (half.X < 1 || half.Y < 1 || _hireProgress >= 1) return;
        float from = _hireProgress * Mathf.Tau;
        var dir = Vector2.Up.Rotated(from);
        var edge = half + dir * Mathf.Min(half.X / Math.Max(.00001f,Math.Abs(dir.X)),
                                          half.Y / Math.Max(.00001f,Math.Abs(dir.Y)));
        var outline = new List<Vector2> { half,edge };
        foreach (var corner in new[] { new Vector2(half.X,-half.Y),half,new Vector2(-half.X,half.Y),-half })
            if (Mathf.PosMod(Vector2.Up.AngleTo(corner),Mathf.Tau)>from+.00001f)
                outline.Add(half+corner);
        outline.Add(Vector2.Right * half.X);
        _hireClock.DrawColoredPolygon(outline.ToArray(),Paint("#051112ce"));
        _hireClock.DrawLine(half,edge,Paint("#ffd68b"),2,true);
        _hireClock.DrawRect(new Rect2(0,2*half.Y-3,2*half.X*_hireProgress,3),Paint("#91ebbe"));
    }

    private Texture2D RecruitBadge(UnitJob job)
    {
        if (_badges.TryGetValue(job,out var badge)) return badge;
        string emblem = job switch
        {
            UnitJob.Scout => "<path fill='#a6e7bf' d='M2 12Q12 -3 22 12Q12 27 2 12'/><circle cx='12' cy='12' r='4' fill='#21413e'/>",
            UnitJob.Archer => "<path stroke='#efba74' stroke-width='2' fill='none' d='M4 2Q26 12 4 22L4 2M1 12H22L18 9M22 12L18 15'/>",
            UnitJob.Guard => "<path fill='#abcee7' d='M3 4L12 1L21 4V11Q20 19 12 23Q4 19 3 11Z'/><path fill='#45608e' d='M12 4L18 6V12L12 19Z'/>",
            UnitJob.Spear => "<path d='M3 22L17 8M4 13L11 20' stroke='#f2bf7e' stroke-width='3'/><path fill='#f8e5bd' d='M11 7L23 1L18 14Z'/>",
            _ => "<path fill='#c8b1ec' d='M1 11H5V6H15V9H23V12H17V15H2Z'/><rect fill='#c8b1ec' x='1' y='16' width='19' height='5' rx='2'/>"
        };
        return _badges[job] = Symbol(emblem);
    }

    private QueueView MakeQueue(bool expanded)
    {
        var title = Ui.Lbl("",14,Ui.Gold,true);
        var row = Ui.H(6);
        var slots = new Button[TrainingSlots];
        for (int i=0; i<slots.Length; i++)
        {
            int slot = i;
            var b = Ui.Btn("",() =>
            {
                var site = expanded ? _openRecruiter : _selectedSite;
                if (site == null || !SelectedCamp || site != _selectedSite || slot >= site.Recruits.Count) return;
                Send("cancelRecruit",_sites.IndexOf(site),slot+1,Vector2.Zero);
                RefreshRecruitment();
            });
            b.FocusMode = FocusModeEnum.All;
            b.CustomMinimumSize = new Vector2(54,expanded ? 48 : 36);
            b.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(b);
            slots[i] = b;
        }
        var progress = new ProgressBar { ShowPercentage = false, MaxValue = 1, CustomMinimumSize = new Vector2(0,5) };
        progress.AddThemeStyleboxOverride("fill",new StyleBoxFlat { BgColor = Paint("#8bd9ae") });
        var body = Ui.V(5,title,row,progress);
        if (expanded) body.AddChild(Ui.Lbl("Щелчок по заказу отменяет его и возвращает материалы.",13,Paint("#b0c7bd")));
        return new QueueView(body,title,slots,progress);
    }

    private void OrderRecruit(Site? building, UnitJob job)
    {
        if (building == null || building != _selectedSite || !CanRally) return;
        Send("train",(int)job,_sites.IndexOf(building),Vector2.Zero);
        RefreshRecruitment();
    }

    private void RefreshRecruitment()
    {
        var s = _selectedSite;
        bool store = CanRally && s!.Type == SiteType.Warehouse;
        _enlistMenu.Visible = SelectedCamp;
        _hireBuilder.Visible = store;
        _cancelRecruit.Visible = store && s!.Recruits.Count > 0;
        _localQueue.Panel.Visible = SelectedCamp && s!.Recruits.Count > 0;
        if (store)
        {
            bool busy = s!.Recruits.Count > 0;
            var issue = RecruitIssue(LocalOwner,s,UnitJob.Laborer);
            int seconds = RecruitSeconds(UnitJob.Laborer);
            _hireBuilder.Disabled = issue != null;
            _hireClock.Visible = busy;
            _hireProgress = Math.Clamp((float)s.TrainingTime/seconds,0,1);
            if (busy) _hireClock.QueueRedraw();
            _hireCaption.Text = busy ? $"Строитель  ·  {Math.Ceiling(seconds-s.TrainingTime-.000001)} с"
                : $"Нанять строителя  ·  {seconds} с";
            _hireCaption.Modulate = busy || issue == null ? Colors.White : Paint("#b6c0ba");
            _hireBuilder.TooltipText = Price(Units[UnitJob.Laborer].Cost) + "  ·  1 место\n" +
                (busy ? "Следующий найм станет доступен после завершения этого заказа." : issue ?? "Нанять здесь");
        }
        if (_localQueue.Panel.Visible) RefreshQueue(_localQueue,s!);
        if (_openRecruiter == null || _catalogQueue == null) return;
        if (!SelectedCamp || _openRecruiter != s || !_sites.Contains(_openRecruiter) ||
            _recruitLabels.Count != Units.Keys.Count(j=>Unlocked(_openRecruiter,j)))
        {
            CloseCatalog();
            return;
        }
        RefreshQueue(_catalogQueue,s!);
        foreach (var (role,label) in _recruitLabels)
        {
            var issue = RecruitIssue(LocalOwner,s!,role);
            var button = _choices[(int)role];
            button.Disabled = issue != null;
            label.Text = issue ?? "Нанять";
            label.AddThemeColorOverride("font_color",Paint(issue == null ? "#91ebbe" : "#f1b385"));
            button.TooltipText = $"{Units[role].Name} · {Price(Units[role].Cost)}\n{issue ?? "Добавить в очередь этих казарм"}";
        }
    }

    private void RefreshQueue(QueueView ui, Site site)
    {
        var list = site.Recruits;
        string summary = "Очередь  ·  " + list.Count + "/" + TrainingSlots;
        if (list.Count > 0)
        {
            int seconds = RecruitSeconds(list[0]);
            summary += $"     {Units[list[0]].Name}  ·  {Math.Ceiling(seconds-site.TrainingTime-.000001)} с";
            ui.Progress.Value = site.TrainingTime / seconds;
        }
        ui.Title.Text = summary;
        ui.Progress.Visible = list.Count > 0;
        for (int i=0; i<ui.Slots.Length; i++)
        {
            var slot = ui.Slots[i];
            slot.Disabled = i >= list.Count;
            slot.Text = (i+1).ToString();
            slot.Icon = i < list.Count ? RecruitBadge(list[i]) : null;
            slot.TooltipText = i < list.Count ? $"Отменить · {Units[list[i]].Name}\nВернуть · {Price(Units[list[i]].Cost)}" : "Свободное место";
        }
    }

    private void PrepareRecruitPreview()
    {
        _warehouse.Tier = 3;
        _sites.Add(new Site(SiteType.Farm, new Vector2(500,220)));
        var camp = new Site(SiteType.Barracks, new Vector2(650,350)) { Tier=3 };
        _sites.Add(camp);
        foreach (var cost in Units.Values.SelectMany(u=>u.Cost)) camp.Stock[cost.Good] = 18;
        _selected.Clear();
        _selectedSite = camp;
        foreach (var role in new[]{UnitJob.Guard,UnitJob.Archer,UnitJob.Archer,UnitJob.Spear})
            Train(1,(int)role,_sites.IndexOf(camp));
        camp.TrainingTime = 2;
    }
}
