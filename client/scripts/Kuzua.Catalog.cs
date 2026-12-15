using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private Control? _catalog;
    private readonly Dictionary<int, Button> _choices = new();
    private Button _constructionMenu = null!, _enlistMenu = null!;

    private void CloseCatalog()
    {
        _catalog?.Hide();
        _catalog?.QueueFree();
        _catalog = null;
        _choices.Clear();
    }

    private void OpenCatalog(bool troops)
    {
        CloseCatalog();
        ClearTargetMode();
        _drag = null;
        var veil = new ColorRect { Color = new Color("#071d23b8"), MouseFilter = MouseFilterEnum.Stop };
        _catalog = veil;
        AddChild(veil);
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        veil.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton { Pressed:true, ButtonIndex:MouseButton.Left }) CloseCatalog();
        };
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        veil.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var heading = Ui.H(14, Ui.Lbl(troops ? "Набор отрядов" : "Строительство",23,Ui.Gold,true),
            Ui.Spacer(), Ui.Btn("Закрыть   Esc", CloseCatalog));
        var grid = new GridContainer();
        grid.AddThemeConstantOverride("h_separation",10);
        grid.AddThemeConstantOverride("v_separation",10);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        scroll.AddChild(grid);
        var panel = Ui.Card(Ui.V(12,heading,scroll),18,Paint("#152927"),Paint("#53786a"));
        panel.MouseFilter = MouseFilterEnum.Stop;
        center.AddChild(panel);

        if (troops)
        {
            foreach (var (job,spec) in Units)
            {
                string? reason = RecruitIssue(LocalOwner,spec,out var trainer);
                bool available = reason == null;
                string status = reason ?? $"Нанять · {RecruitSeconds(job)} с · очередь {trainer!.Recruits.Count}/{TrainingSlots}";
                AddChoice((int)job,spec.Name,NameOf(spec.Trainer),Price(spec.Cost),status,available);
            }
        }
        else
        {
            foreach (var type in BuildableSites.OrderBy(t => t == SiteType.Warehouse ? 0 : t == SiteType.Farm ? 1 : t == SiteType.Workshop ? 2 : t == SiteType.Barracks ? 3 : 4 + RequiredStage(t)))
            {
                if (BaseStage(LocalOwner)<RequiredStage(type)) continue;
                var cost = ConstructionMaterials(type);
                bool enough = cost.All(c => _sites.Where(s => s.Owner == LocalOwner && s.Ready && s.Type == SiteType.Warehouse)
                    .Sum(s => s.Stock[c.Good]) >= c.Count);
                string product = Recipes.TryGetValue(type,out var recipe) ? Goods[recipe.Output] : "Хранение и караваны";
                if (!LargeWorld && type == SiteType.Toolworks) product += " и перевалы";
                if (type == SiteType.Port) product = "Баржи и перевозки";
                if (type == SiteType.Watchtower) product = "Оборона · радиус 155";
                if (type == SiteType.Barracks) product = "Пехота и учения";
                if (type == SiteType.Market) product = "Обмен и караваны";
                if (type == SiteType.Wall) product = "Перекрыть путь";
                if (type == SiteType.Gate) product = "Ручное управление";
                if (type == SiteType.Tunnel) product = "Общий проход сквозь горы";
                if (type == SiteType.Farm) product = "Снабжение · +6 мест";
                var missing = MissingBuilding(LocalOwner,type);
                bool locked = (type == SiteType.Port && !RingWorld) || BaseStage(LocalOwner) < RequiredStage(type);
                string status = type == SiteType.Port && !RingWorld ? "Карты Атлас и Мир" : locked ? "Развить склад: " + Stages[RequiredStage(type)-1].Name : missing is { } next ? $"Нужно: {NameOf(next)}" : enough ? "Разместить" : "План · не хватает сырья";
                AddChoice((int)type,NameOf(type),product,Price(cost),status,enough && !locked && missing == null,locked || missing != null);
            }
        }

        void Layout()
        {
            grid.Columns = Math.Clamp((int)((Size.X-72)/254),1,troops ? 3 : 4);
            int rows = (_choices.Count+grid.Columns-1)/grid.Columns;
            scroll.CustomMinimumSize = new Vector2(grid.Columns*254+8,Math.Min(rows*182-10,Math.Max(180,Size.Y-130)));
        }
        Layout();
        veil.Resized += Layout;

        void AddChoice(int id,string title,string subtitle,string cost,string action,bool ready,bool locked = false)
        {
            var button = Ui.Btn("", () =>
            {
                CloseCatalog();
                if (troops) Send("train",id,0,Mouse);
                else Place((SiteType)id);
            });
            button.CustomMinimumSize = new Vector2(244,172);
            button.Disabled = locked || troops && !ready;
            button.TooltipText = title + " · " + cost;
            _choices.Add(id,button);
            grid.AddChild(button);
            var image = Preview(button,troops,id);
            var body = Ui.V(2,Ui.Lbl(title,16,Ui.Gold,true),image,Ui.Lbl(subtitle,13,Paint("#c3d5cc")),
                Ui.Lbl(cost,12),Ui.Lbl(action,13,Paint(ready ? "#91ebbe" : "#f1b385"),true));
            body.MouseFilter = MouseFilterEnum.Ignore;
            foreach (Control child in body.GetChildren())
            {
                child.MouseFilter = MouseFilterEnum.Ignore;
                if (child is Label label) label.HorizontalAlignment = HorizontalAlignment.Center;
            }
            button.AddChild(body);
            body.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect,margin:7);
        }
    }

    private TextureRect Preview(Button button,bool troops,int id)
    {
        var view = new SubViewport { OwnWorld3D = true, TransparentBg = true, Size = new Vector2I(400,156),
            Msaa3D = Viewport.Msaa.Msaa4X, RenderTargetUpdateMode = SubViewport.UpdateMode.Once };
        button.AddChild(view);
        Node3D model;
        if (troops)
        {
            model = SpawnPawn(new Worker(Vector2.Zero) { Owner = LocalOwner, Job = (UnitJob)id }).Root;
            model.Reparent(view,false);
            model.Position = Vector3.Zero;
        }
        else
        {
            var mesh = new MeshBuilder();
            DrawIndustry(mesh,new Site((SiteType)id,Vector2.Zero) { Owner = LocalOwner });
            model = new MeshInstance3D { Mesh = mesh.Commit(), MaterialOverride = TerrainMaterial };
            view.AddChild(model);
        }
        var bounds = new Aabb();
        foreach (var node in model.FindChildren("*","MeshInstance3D",true,false).OfType<MeshInstance3D>().Prepend(model as MeshInstance3D))
            if (node?.Mesh != null && node.Visible) bounds = bounds.Merge(node.GlobalTransform * node.GetAabb());
        var camera = new Camera3D { Current = true, Projection = Camera3D.ProjectionType.Orthogonal,
            Size = Mathf.Max(.35f, bounds.Size.Y + .58f * Mathf.Max(bounds.Size.X,bounds.Size.Z)) };
        view.AddChild(camera);
        camera.Position = bounds.GetCenter() + new Vector3(3,3,5);
        camera.LookAt(bounds.GetCenter());
        view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-48,26,0), LightEnergy = 1.3f });
        view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-36,-115,0), LightEnergy = .65f });
        return new TextureRect { Texture = view.GetTexture(), CustomMinimumSize = new Vector2(0,74),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
    }
}
