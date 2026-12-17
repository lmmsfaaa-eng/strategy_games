using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private Control? _frontMenu;
    private HBoxContainer _networkTools = null!;

    private readonly Dictionary<Key, Worker[]> _groups = new();
    private Vector2 MapSize => LargeWorld ? new(3600,2220) : new(1200,740);

    private void SetupFrontEnd()
    {
        SetupTutorialCard();

        var veil = new ColorRect { Color = new Color(0.035f, 0.07f, 0.065f, .57f) };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _frontMenu = veil;
        AddChild(veil);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        veil.AddChild(center);
        var menu = Ui.V(12);
        menu.CustomMinimumSize = new Vector2(365, 0);
        menu.AddChild(Ui.Lbl("KUZUA", 48, Ui.Gold, true));
        LocalMenu(menu);
        menu.AddChild(Ui.Btn("Обучение", BeginTutorial, size: 17));
        menu.AddChild(Ui.Btn("Сетевая игра", () => { LeaveTutorial(); if (_peer != null && !_lobbyWaiting) StartPlaying(true); else OpenLobby(); }, size: 17));
        menu.AddChild(Ui.Btn("Настройки", OpenSettings, size: 17));
        menu.AddChild(Ui.Btn("Выход", () => QuitWithAudio(), size: 17));
        menu.AddChild(Ui.Lbl(BuildVersion, 12, Ui.Dim));
        center.AddChild(Ui.Card(menu, 28));
        var arguments = OS.GetCmdlineUserArgs();
        _frontMenu.Visible = arguments.Length == 0 || arguments.Any(arg => arg is "--capture-menu" or "--verify-release");
        _hud.Visible = !_frontMenu.Visible;
        var config = new ConfigFile();
        if (config.Load("user://video.cfg") == Error.Ok)
            GetWindow().Mode = (bool)config.GetValue("screen", "fullscreen", false) ? Window.ModeEnum.Fullscreen : Window.ModeEnum.Windowed;
    }

    private void OpenFrontMenu()
    {
        RefreshLocalMenu();
        _frontMenu?.Show();
        _hud.Hide();
        _commandPanel.Hide();
        _drag = null;
    }

    private void StartPlaying(bool network)
    {
        _networkTools.Visible = network || _peer != null;
        _frontMenu?.Hide();
        _hud.Show();
    }

    private void OpenSettings()
    {
        var dialog = new AcceptDialog { Title = "Настройки", OkButtonText = "Готово" };
        var fullscreen = new CheckButton { Text = "Полноэкранный режим", ButtonPressed = GetWindow().Mode == Window.ModeEnum.Fullscreen };
        fullscreen.Toggled += enabled =>
        {
            GetWindow().Mode = enabled ? Window.ModeEnum.Fullscreen : Window.ModeEnum.Windowed;
            var config = new ConfigFile();
            config.SetValue("screen", "fullscreen", enabled);
            config.Save("user://video.cfg");
        };
        dialog.AddChild(Ui.V(10, fullscreen, AudioSlider("Музыка", true), AudioSlider("Эффекты", false), Ui.Wrap(
            "Край экрана, WASD или зажатое колесо — камера\nQ/E — поворот · колесо — масштаб\nЛКМ или рамка — выделение · ПКМ — приказ\nCtrl+1…9 — сохранить группу · 1…9 — выбрать", 330, 14)));
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        AddChild(dialog);
        dialog.PopupCentered();
    }

    private bool HandleGroups(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false } key || key.Keycode < Key.Key1 || key.Keycode > Key.Key9)
            return false;
        if (key.CtrlPressed) _groups[key.Keycode] = _selected.Where(w => !w.Aboard && w.Health > 0 && w.Owner == LocalOwner).ToArray();
        else if (_groups.TryGetValue(key.Keycode, out var group))
        {
            _selectedSite = null;
            _selectedShipment = 0;
            _selected.Clear();
            foreach (var worker in group.Where(w => !w.Aboard && w.Health > 0 && w.Owner == LocalOwner && _workers.Contains(w)))
                _selected.Add(worker);
        }
        return true;
    }

    private Rect2 MiniMapBounds() => new(new Vector2(18, Math.Max(95, Size.Y - 151)), new Vector2(200, 126));

    private void DrawMiniMap()
    {
        if (_frontMenu?.Visible == true || _lobbyPanel?.Visible == true) return;
        var frame = MiniMapBounds();
        DrawRect(frame.Grow(4), new Color("#172c29"));
        if (_minimapTerrain != null) DrawTextureRect(_minimapTerrain, frame, false);
        else DrawRect(frame, new Color("#617953"));
        Vector2 Project(Vector2 p) => frame.Position + Wrap(p) / MapSize * frame.Size;
        foreach (var site in _sites)
            if (site.Type==SiteType.Forest && SiteIsOnMap(site) && !KnownDepleted(site))
                DrawCircle(Project(site.Position),1.9f,new Color("#265744bb"));
            else if (site.Type!=SiteType.Forest && SiteIsOnMap(site) && !KnownDepleted(site))
                DrawCircle(Project(site.Position), site.Type == SiteType.Warehouse ? 3 : 1.8f,
                    ExtractedGood(site.Type) >= 0 ? new Color("#d7bd83")
                    : site.Owner == LocalOwner ? new Color("#bce8d9") : new Color("#e19b80"));
        DrawMiniMapFog(frame);
        foreach (var worker in _workers.Where(VisibleToLocal))
            DrawCircle(Project(worker.Position), 1.5f, worker.Owner == LocalOwner ? new Color("#bce8d9") : new Color("#e19b80"));
        var center = Project(_focus);
        var cameraColor = new Color("#fff2cb");
        DrawArc(center, 4, 0, Mathf.Tau, 18, cameraColor, 1.1f, true);
        var corners = new[] { Vector2.Zero, new Vector2(Size.X,0), Size, new Vector2(0,Size.Y), Vector2.Zero }
            .Select(pixel => GroundAt(pixel) / MapSize * frame.Size).ToArray();
        var clip = new[] { frame.Position, new Vector2(frame.End.X, frame.Position.Y), frame.End, new Vector2(frame.Position.X, frame.End.Y) };
        for (int x = -1; x <= 1; x++)
        for (int y = -1; y <= 1; y++)
        {
            var offset = frame.Position + new Vector2(x,y) * frame.Size;
            var lines = Geometry2D.IntersectPolylineWithPolygon(corners.Select(p => p+offset).ToArray(), clip);
            foreach (var line in lines)
                if (line.Length >= 2) DrawPolyline(line, new Color(cameraColor,.65f),1,true);
        }
    }

    private void UpdateFrontEnd()
    {
        if (_mapPicker.Selected != (int)_map) _mapPicker.Select((int)_map);
        _mapPicker.Disabled = _peer != null || _practiceBefore != null;
        long owner=LocalOwner;
        var stores=_sites.Where(s=>s.Owner==owner && s.Ready && s.Type==SiteType.Warehouse).ToArray();
        var cost=_placing is { } type ? ConstructionMaterials(type) : Array.Empty<CargoNeed>();
        for (int i = 0; i < Goods.Length; i++)
        {
            int amount = stores.Sum(s => s.Stock[i]);
            _totals[i].Text = amount.ToString();
            int available=amount==0 ? 0:stores.Sum(s=>FreeStock(s,i));
            bool lacking = cost.Any(c => c.Good == i && c.Count > available);
            if(amount>0) _resourceCards[i].TooltipText=$"{Goods[i]} · на складах {amount}" +
                (amount==available?"":$"\nСвободно {available} · в резерве {amount-available}");
            _resourceCards[i].Visible = amount > 0;
            _totals[i].Modulate = lacking ? new Color("#ff886a") : Colors.White;
        }
        _population.Text = $"Люди  {Occupied(LocalOwner)}/{CapacityFor(LocalOwner)}";
        var nation = PeopleOf(LocalOwner);
        _population.TooltipText = $"{nation.Name} · {nation.Passive}\nЖители и очередь найма · ферма даёт {FarmSlots(LocalOwner)} мест\n{nation.BuildingName} · {nation.Effect}";
        UpdateTutorial();
    }

}
