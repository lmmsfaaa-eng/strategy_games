using System.Collections.Generic;
using Godot;
using System.Linq;
using IH.Shared;

namespace IH.Client;

public partial class Kuzua
{
    private enum PawnAction { Rest, Work, Build, Strike, Smoke }

    private sealed class PawnView(Node3D root, MeshInstance3D body, Node3D? leftLeg, Node3D? rightLeg,
        Node3D? tool, MeshInstance3D? load, Vector2 position, int health)
    {
        public readonly Node3D Root = root;
        public readonly MeshInstance3D Body = body;
        public readonly Node3D? LeftLeg = leftLeg, RightLeg = rightLeg, Tool = tool;
        public readonly MeshInstance3D? Load = load;
        public Vector2 Position = position;
        public float Step, ActionTime, Hit;
        public int Health = health, VisibleCargo = int.MinValue;
        public PawnAction Action;
        public Node3D? Pipe, IdlePuff;
    }

    private readonly Dictionary<Worker, PawnView> _people = new();
    private readonly Dictionary<int, Mesh?> _cargoModels = new();

    private static PawnAction WorkPose(Worker worker) => worker.Status switch
    {
        "Строит" => PawnAction.Build,
        "Добывает" or "Загружает" => PawnAction.Work,
        "Атакует" or "Отбивается" => PawnAction.Strike,
        _ when worker.Job==UnitJob.Laborer && worker.Amount==0 && worker.MoveTarget==null &&
            worker.Destination==null && worker.Enemy==null && worker.Escort==null && !worker.Aboard &&
            worker.Status!="Перехватывает караван" => PawnAction.Smoke,
        _ => PawnAction.Rest
    };

    private PawnView SpawnPawn(Worker worker, Race? previewRace = null)
    {
        var root = new Node3D { Position = Ground(worker.Position) };
        _land.AddChild(root);
        var race = previewRace ?? RaceOf(worker.Owner);
        var tint = FactionTint(worker.Owner);
        int id = Rules.UnitIndex(Units[worker.Job].Model);
        if (worker.Job != UnitJob.Laborer && id >= 0)
        {
            var unit = Model(Models.Unit(Rules.Units[id], (int)(worker.Owner - 1), FactionTint(worker.Owner), platform: false), root);
            unit.Scale = Vector3.One * (worker.Job == UnitJob.Armor ? .89f : .78f);
            if (worker.Job != UnitJob.Armor)
            {
                var detail = new MeshBuilder();
                bool scout = worker.Job == UnitJob.Scout;
                FolkHead(detail,race,worker.Job,tint,new(0,scout?.555f:.61f,.013f),scout?1.1f:1.23f);
                Model(detail.Commit(),unit);
            }
            return new PawnView(root, unit, null, null, null, null, worker.Position, worker.Health);
        }

        var body = new MeshBuilder { ContactShade = .06f };
        body.Box(new Vector3(0,.238f,0), new Vector3(.165f,.202f,.127f), tint);
        body.Box(new Vector3(0,.146f,0), new Vector3(.171f,.034f,.134f), Paint("#564131"));
        body.Box(new(0,.148f,.069f), new(.049f,.027f,.012f), Paint("#e6b25a"));
        body.Box(new(0,.295f,.071f), new(.17f,.037f,.032f), tint.Lightened(.34f));
        foreach (float side in new[]{-1f,1f})
        {
            body.Box(new(.097f*side,.275f,0),new(.05f,.08f,.115f),tint.Darkened(.14f));
            body.Box(new(.096f*side,.228f,.024f),new(.046f,.065f,.065f),Skin(race));
        }
        FolkHead(body,race,worker.Job,tint,new(0,.38f,.006f),.87f);
        var actor = Model(body.Commit(), root);

        var leg = new MeshBuilder();
        leg.Box(new Vector3(0,-.051f,0), new Vector3(.063f,.105f,.068f), Paint("#665749"));
        leg.Box(new Vector3(0,-.107f,.016f), new Vector3(.071f,.043f,.102f), Paint("#403a31"));
        var legMesh = leg.Commit();
        var left = Model(legMesh, root);
        var right = Model(legMesh, root);
        left.Position = new Vector3(-.044f,.129f,0);
        right.Position = new Vector3(.044f,.129f,0);

        var arm = new MeshBuilder();
        arm.Box(new Vector3(0,-.068f,.012f), new Vector3(.052f,.145f,.062f), tint.Darkened(.12f));
        arm.Box(new Vector3(0,-.176f,.035f), new Vector3(.028f,.234f,.028f), Paint("#9b7044"));
        arm.Box(new Vector3(0,-.28f,.043f), new Vector3(.040f,.045f,.17f), Paint("#778784"));
        var tool = Model(arm.Commit(), root);
        tool.Position = new Vector3(.108f,.294f,.014f);
        tool.Hide();
        var load = Model(null, root);
        load.Position = new Vector3(0,.24f,.108f);
        var hand=new MeshBuilder();
        hand.Box(new Vector3(0,-.039f,0),new Vector3(.046f,.105f,.054f),tint.Darkened(.12f));
        hand.Box(new Vector3(-.011f,-.09f,.029f),new Vector3(.042f,.046f,.043f),Skin(race));
        hand.Box(new Vector3(-.033f,-.088f,.069f),new Vector3(.028f,.025f,.086f),Paint("#755643"));
        hand.Column(new Vector3(-.033f,-.087f,.109f),.026f,.041f,Paint("#81533b"),7);
        var pipe=Model(hand.Commit(),root);
        pipe.Hide();
        var smoke=new MeshBuilder();
        smoke.Gem(Vector3.Zero,.076f,Paint("#c9d7cc"),.86f,7);
        var puff=Model(smoke.Commit(),root);
        puff.CastShadow=GeometryInstance3D.ShadowCastingSetting.Off;
        puff.Hide();
        return new PawnView(root,actor,left,right,tool,load,worker.Position,worker.Health)
            {Pipe=pipe,IdlePuff=puff};
    }

    private Mesh? CargoModel(int good)
    {
        if (_cargoModels.TryGetValue(good, out var cached)) return cached;
        var art = new MeshBuilder();
        if (good == (int)GoodsId.Logs)
        {
            for (int i = 0; i < 3; i++)
            {
                float y = i == 2 ? .069f : 0;
                float x = i == 2 ? 0 : i * .077f - .0385f;
                art.Box(new Vector3(x,y,0), new Vector3(.072f,.064f,.16f), Paint("#805d3d"));
                art.Box(new Vector3(x,y,.079f), new Vector3(.060f,.055f,.012f), Paint("#c59c67"));
            }
        }
        else
        {
            Color tint = good switch
            {
                (int)GoodsId.Stone => Paint("#a1a096"), (int)GoodsId.Iron => Paint("#a17462"),
                (int)GoodsId.Coal or (int)GoodsId.Charcoal => Paint("#525456"),
                (int)GoodsId.Nickel => Paint("#88a091"), _ => Paint("#b68d54")
            };
            art.Box(Vector3.Zero, new Vector3(.185f,.128f,.134f), tint);
            foreach (float x in new[] { -.065f, .065f })
                art.Box(new Vector3(x,.004f,.003f), new Vector3(.018f,.136f,.140f), tint.Darkened(.22f));
        }
        return _cargoModels[good] = art.Commit();
    }

    private void UpdatePawn(Worker worker, PawnView view, float dt)
    {
        if (!view.Root.Visible)
        {
            view.Position = worker.Position;
            view.Health = worker.Health;
            view.Root.Show();
        }
        var previous = view.Position;
        var distance = previous.DistanceTo(worker.Position);
        float speed = Units[worker.Job].Speed * 1.40f;
        view.Position = distance > 90 ? worker.Position : previous.MoveToward(worker.Position, dt * speed);
        Vector2 travel = view.Position - previous;
        bool moving = travel.LengthSquared() > .015f;
        view.Step = moving ? view.Step + travel.Length() * .31f : 0;
        if (moving)
            view.Root.Rotation = new Vector3(0, Mathf.Atan2(travel.X, travel.Y), 0);
        view.Root.Position = Ground(view.Position);
        float swing = moving ? Mathf.Sin(view.Step) : 0;
        var action = IsAuthority ? WorkPose(worker) : worker.ObservedAction;
        if (action != view.Action) view.ActionTime = 0;
        view.Action = action;
        view.ActionTime += dt;
        bool working = !moving && (action is PawnAction.Work or PawnAction.Build ||
            action == PawnAction.Strike && worker.Job == UnitJob.Laborer);
        if (working && action == PawnAction.Strike && worker.Enemy is { } enemy)
        {
            var toward = Near(worker.Position, enemy.Position) - worker.Position;
            view.Root.Rotation = new Vector3(0,Mathf.Atan2(toward.X,toward.Y),0);
        }
        else if (working && worker.Source is { } mine && IsMine(mine.Type))
        {
            var toward = Near(worker.Position, mine.Position) - worker.Position;
            view.Root.Rotation = new Vector3(0, Mathf.Atan2(toward.X, toward.Y), 0);
        }
        float hammer = working ? Mathf.Sin(view.ActionTime * (action == PawnAction.Build ? 17 : 11)) : 0;
        float stride = worker.Job == UnitJob.Armor ? 0 : swing;
        view.Body.Position = Vector3.Up * Mathf.Abs(stride) * .029f;
        view.Body.Rotation = new Vector3(working ? -.10f - .17f * hammer
            : !moving && action == PawnAction.Strike ? .085f * Mathf.Sin(view.ActionTime * 17) : 0, 0, stride * .065f);
        if (view.LeftLeg != null && view.RightLeg != null)
        {
            view.LeftLeg.Rotation = new Vector3(stride * .73f, 0, 0);
            view.RightLeg.Rotation = new Vector3(-stride * .73f, 0, 0);
        }
        if (view.Tool != null)
        {
            view.Tool.Visible = working;
            if (working) view.Tool.Rotation = new Vector3(-.83f - hammer * .95f, 0, -.24f);
        }
        if(view.Pipe is { } pipe && view.IdlePuff is { } puff)
        {
            bool idle=!moving && action==PawnAction.Smoke && view.ActionTime>.65f;
            pipe.Visible=idle;
            float rhythm=(view.ActionTime+worker.Position.X*.009f)%3.5f;
            float lift=idle?1-Mathf.SmoothStep(.4f,1.45f,rhythm):0;
            pipe.Position=new Vector3(.103f,.29f+lift*.034f,.017f);
            pipe.Rotation=new Vector3(-lift*1.76f,0,-lift*.34f);
            puff.Visible=idle && rhythm>.25f && rhythm<1.65f;
            if(puff.Visible)
            {
                float rise=(rhythm-.25f)/1.4f;
                puff.Position=new Vector3(.036f+rise*.15f,.465f+rise*.42f,.118f+rise*.063f);
                puff.Scale=Vector3.One*(.54f+.65f*Mathf.Sin(rise*Mathf.Pi));
            }
        }
        if (view.Load != null)
        {
            view.Load.Visible = worker.Amount > 0;
            if (view.Load.Visible && view.VisibleCargo != worker.Cargo)
            {
                view.VisibleCargo = worker.Cargo;
                view.Load.Mesh = CargoModel(worker.Cargo);
            }
            view.Load.Position = new Vector3(0,.24f + Mathf.Abs(swing) * .026f,.108f);
        }
        view.Hit = worker.Health < view.Health ? .55f : Mathf.Max(0, view.Hit - dt);
        view.Health = worker.Health;
    }

    private void DrawPawnFeedback()
    {
        foreach (var (worker, view) in _people)
        {
            if (!view.Root.Visible) continue;
            bool selected = _selected.Contains(worker);
            var point = view.Root.Position;
            if (selected)
                DrawArc(_camera.UnprojectPosition(point), 12, 0, Mathf.Tau, 28, new Color("#f7d781"), 1.7f, true);
            var pixel=UnitScreenAt(worker);
            if(worker.Owner==LocalOwner && _siteModels.Any(kv=>kv.Value.Node.Visible && (ScreenAt(kv.Key.Position)-pixel) is var offset &&
                Mathf.Abs(offset.X)<Size.Y/_camera.Size && offset.Y>0 && offset.Y<Size.Y/_camera.Size*1.55f))
            {
                DrawCircle(pixel,7,Paint("#152722"));
                DrawCircle(pixel,5,selected?Ui.Gold:Paint("#87e6bd"));
                DrawArc(pixel,9,0,Mathf.Tau,20,Colors.White,1);
            }
            if (worker.Owner==LocalOwner && worker.Source is { } mine && IsMine(mine.Type) && worker.Work>0 &&
                view.Action==PawnAction.Work)
            {
                var anchor = _camera.UnprojectPosition(point+Vector3.Up*.69f);
                var back = new Rect2(anchor-new Vector2(14,2),new Vector2(28,4));
                DrawRect(back.Grow(1.5f),Paint("#172421"));
                DrawRect(new Rect2(back.Position,new Vector2(28*Mathf.Clamp((float)(worker.Work/GatherSeconds(mine)),0,1),4)),Ui.Gold);
            }
            if (!selected && view.Hit <= 0) continue;
            int max = Units[worker.Job].Health;
            if (worker.Health >= max && view.Hit <= 0) continue;
            var center = _camera.UnprojectPosition(point + Vector3.Up * (worker.Job == UnitJob.Armor ? .64f : .59f));
            var track = new Rect2(center - new Vector2(14, 3), new Vector2(28, 4));
            DrawRect(track.Grow(1), new Color("#172421"));
            DrawRect(new Rect2(track.Position, new Vector2(track.Size.X * worker.Health / max, track.Size.Y)),
                view.Hit > 0 ? new Color("#f0a179") : new Color("#acd788"));
        }
    }
}
