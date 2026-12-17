using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private enum Stance { Normal, Patrol, Hold, Sweep }
    private string? _aim;
    private HBoxContainer _tactics = null!;
    private Button _rally = null!;

    private bool CanRally => _selectedSite is { Ready:true } s && s.Owner == LocalOwner &&
        _selected.Count == 0 && Units.Values.Any(spec => spec.Trainer == s.Type);
    private bool HasSoldiers => _selected.Any(w => w.Health > 0 && w.Job != UnitJob.Laborer);

    private void Aim(string order)
    {
        ClearTargetMode();
        _aim = order;
    }

    private void SetupTactics()
    {
        _tactics = Ui.H(6,
            Ui.Btn("Патруль  P", () => Aim("patrol"),"Ходить туда и обратно, перехватывать нападающих"),
            Ui.Btn("Держать  H", () => { ClearTargetMode(); Send("hold",0,0,Vector2.Zero); },
                "Защищать своих в радиусе атаки без преследования"),
            Ui.Btn("С боем  F", () => Aim("sweep"),"Атаковать чужие отряды по пути, включая мирных рабочих"));
        _rally = Ui.Btn("Точка сбора  R", () => Aim("rally"),"Укажите место назначения новых отрядов. Щелчок по самому зданию отменит сбор.");
        _tactics.Hide();
        _rally.Hide();
    }

    private bool TacticalKey(InputEvent input)
    {
        if (input is not InputEventKey {Pressed:true,Echo:false} key || key.CtrlPressed || key.AltPressed ||
            GetViewport().GuiGetFocusOwner() is LineEdit) return false;
        if (CanRally && key.PhysicalKeycode == Key.R) { Aim("rally"); return true; }
        if (!HasSoldiers) return false;
        switch (key.PhysicalKeycode)
        {
            case Key.P: Aim("patrol"); break;
            case Key.H: ClearTargetMode(); Send("hold",0,0,Vector2.Zero); break;
            case Key.F: Aim("sweep"); break;
            default: return false;
        }
        return true;
    }

    private void ConfirmPoint(Vector2 goal)
    {
        if (_aim=="landing" && _embark!=null)
        {
            if (!LandingPoint(_embark,goal,out _))
            {
                PresentNotice("Укажите берег этого озера по зелёным меткам",Cue.Blocked);
                return;
            }
            Send("ferry",_sites.IndexOf(_embark),0,goal);
        }
        else if (_aim == "rally" && CanRally)
            Send("rally", _sites.IndexOf(_selectedSite!), 0, goal);
        else if (_aim is "patrol" or "sweep" && HasSoldiers)
            Send(_aim,0,0,goal);
        else if (_aim == null && _selected.Count > 0)
            Send("move",0,0,goal);
        ShowOrderMarker(goal);
        ClearTargetMode();
    }

    private void AssignTactics(long owner,string order,Vector2 point,Worker[] selection)
    {
        if (!point.IsFinite() || !new Rect2(Vector2.Zero,MapSize).HasPoint(point)) return;
        int i = 0;
        foreach (var fighter in selection.Where(w => w.Job != UnitJob.Laborer))
        {
            ResetOrders(fighter);
            _raidTargets.RemoveAll(t => t.Worker == fighter);
            fighter.Stance = order switch { "hold" => Stance.Hold, "patrol" => Stance.Patrol, _ => Stance.Sweep };
            if (fighter.Stance == Stance.Hold) continue;
            var offset = Vector2.FromAngle(i * 2.4f) * (15 * Mathf.Sqrt(i++));
            fighter.MoveTarget = SafeGoal(Wrap(point + offset),HasPass(owner));
            if (fighter.Stance == Stance.Patrol) fighter.ReturnPoint = fighter.Position;
        }
    }

    private Worker? TacticalTarget(Worker actor, float range)
    {
        float radius = actor.Stance == Stance.Hold ? range : Mathf.Max(range,105);
        Worker? closest = null;
        float best = radius * radius;
        foreach (var candidate in _workers)
        {
            if (candidate.Aboard || candidate.Owner == actor.Owner || candidate.Health <= 0) continue;
            float distance = GapSquared(actor.Position,candidate.Position);
            if (distance > best) continue;
            if (actor.Stance != Stance.Sweep && candidate.Enemy?.Owner != actor.Owner &&
                candidate.Stance != Stance.Sweep &&
                !_raidTargets.Any(t => t.Worker == candidate && t.Target.Owner == actor.Owner)) continue;
            if (!Observes(actor.Owner,candidate.Position)) continue;
            best = distance;
            closest = candidate;
        }
        return closest;
    }

    private void VerifyTactics()
    {
        var origin = new Vector2(540,480);
        var end = new Vector2(720,480);
        int index = _workers.Count;
        var ids = new[] { index };
        _workers.Add(new Worker(origin) { Owner = 1, Job = UnitJob.Archer, Health = 65 });
        _workers.Add(new Worker(origin + new Vector2(50,0)) { Owner = 2, Health = 55 });
        ApplyOrder(1,"patrol",0,0,end,0,ids);
        ApplyOrder(1,"rally",0,0,end,0,Array.Empty<int>());
        for (int i = 0; i < 6; i++) Simulate(.1);
        RestoreParty(CaptureParty());
        var archer = _workers[index];
        var stranger = _workers[index+1];
        bool restored = archer.Stance == Stance.Patrol && archer.ReturnPoint == origin && _sites[0].Rally == end;
        bool outbound = false, returned = false;
        for (int i = 0; i < 65; i++)
        {
            Simulate(.1);
            outbound |= archer.Position == end;
            returned |= outbound && archer.Position == origin;
        }
        bool peaceful = stranger.Health == 55;
        ApplyOrder(1,"hold",0,0,Vector2.Zero,0,ids);
        var held = archer.Position;
        stranger.Job = UnitJob.Guard;
        stranger.Enemy = _workers[0];
        stranger.Position = held + new Vector2(80,0);
        TickFighter(archer,.1);
        bool defended = stranger.Health < 55;
        stranger.Position = held + new Vector2(150,0);
        TickFighter(archer,2);
        defended &= archer.Position == held;
        stranger.Enemy = null;
        stranger.Health = 1;
        stranger.Position = held + new Vector2(35,0);
        ApplyOrder(1,"sweep",0,0,end,0,ids);
        for (int i = 0; i < 32; i++) Simulate(.1);
        bool sweep = stranger.Health == 0 && archer.Position == end;
        ApplyOrder(1,"train",(int)UnitJob.Laborer,0,Vector2.Zero,0,Array.Empty<int>());
        bool queued = _sites[0].Recruits.Count == 1;
        for (int i = 0; i < 300; i++) Simulate(.1);
        bool rally = queued && _workers[^1].MoveTarget == end;
        ApplyOrder(1,"stop",0,0,Vector2.Zero,0,ids);
        bool stopped = archer.Stance == Stance.Normal && archer.MoveTarget == null;
        GD.Print($"Tactics: patrol={returned}, save={restored}, neutral={peaceful}, hold={defended}, sweep={sweep}, rally={rally}, stop={stopped}");
        GetTree().Quit(returned && restored && peaceful && defended && sweep && rally && stopped ? 0 : 1);
    }

    private void DrawTactics()
    {
        if (CanRally && _selectedSite!.Rally is { } rally)
        {
            var p = ScreenAt(rally);
            DrawDashedLine(ScreenAt(_selectedSite.Position),p,Ui.Gold,2,8);
            DrawLine(p,p+Vector2.Up*30,Colors.White,2);
            DrawColoredPolygon(new[] {p+new Vector2(0,-30),p+new Vector2(21,-24),p+new Vector2(0,-17)},Ui.Gold);
        }
        if (_aim == null) return;
        Vector2 target = GetLocalMousePosition();
        var color = _aim == "sweep" ? Paint("#ff9369") : Paint("#96efc9");
        DrawArc(target,16,0,Mathf.Tau,32,color,2,true);
        if (_aim=="landing") return;
        if (_aim == "rally" && CanRally) DrawDashedLine(ScreenAt(_selectedSite!.Position),target,color,2,8);
        else if (_selected.FirstOrDefault(w => w.Job != UnitJob.Laborer) is { } unit)
            DrawDashedLine(ScreenAt(unit.Position),target,color,2,8);
    }
}
