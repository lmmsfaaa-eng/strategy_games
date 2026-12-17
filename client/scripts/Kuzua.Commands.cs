using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private PanelContainer _commandPanel = null!;
    private Label _selectionTitle = null!, _selectionDetails = null!, _commandHint = null!;
    private Button _stopOrder = null!, _routeOrder = null!, _unloadOrder = null!;
    private Site? _selectedSite;
    private Vector2? _orderMarker;
    private double _orderMarkerTime;
    private bool _doubleSelect;

    private void SetupCommands(Control construction, Control enlist)
    {
        _selectionTitle = Ui.Lbl("", 18, Ui.Gold, true);
        _selectionDetails = Ui.Wrap("", 390, 14);
        _selectionDetails.MaxLinesVisible = 3;
        _commandHint = Ui.Wrap("", 390, 13);
        _commandHint.Modulate = new Color("#b6c9bf");
        _stopOrder = Ui.Btn("Стоп", () => { ClearTargetMode(); Send("stop", 0, 0, Vector2.Zero); }, "Отменить приказ и оставить груз у рабочего");
        _routeOrder = Ui.Btn("Маршрут", BeginRoute, "Рабочие будут носить товары между выбранными зданиями");
        _unloadOrder = Ui.Btn("Разгрузить", () => Send("unload", -1, 0, Vector2.Zero), "Отнести груз на ближайший склад, где есть место");
        var actions = Ui.H(6, construction, enlist, Ui.Btn("Цепочки", OpenProductionBook, "Рецепты и стоимость строительства"));
        _routeOrder.Icon = Symbol("<path fill='none' stroke='#91dfc4' stroke-width='2' d='M5 18H15Q23 18 19 12L6 12Q0 6 8 6H19M15 2L20 6L15 10'/><circle cx='5' cy='18' r='3' fill='#91dfc4'/>");
        _stopOrder.Icon = Symbol("<rect x='5' y='5' width='14' height='14' rx='3' fill='#f09879'/>");
        _unloadOrder.Icon = Symbol("<path fill='#f1c783' d='M10 2H14V10H19L12 17L5 10H10ZM3 15H6V19H18V15H21V22H3Z'/>");
        var orders = Ui.H(6, _routeOrder, _stopOrder, _unloadOrder);
        SetupTactics();
        SetupFleet();
        _cancelRecruit = Ui.Btn("Отменить найм", () =>
        {
            if (_selectedSite != null) Send("cancelRecruit", _sites.IndexOf(_selectedSite),0,Vector2.Zero);
        }, "Вернуть материалы за последний заказ");
        _cancelRecruit.Hide();
        _advance = Ui.Btn("Развить", () =>
        {
            if (_selectedSite != null) Send("advance",_sites.IndexOf(_selectedSite),0,Vector2.Zero);
        }, "Развитие базы");
        _advance.Hide();
        _cross=Ui.Btn("Переправа",() =>
        {
            Aim("landing");
            _embark=Departure();
            if (_embark==null) ClearTargetMode();
        },"Подведите до шести человек к своей верфи, затем выберите берег. Бронемашины остаются на суше.");
        _cross.Hide();
        _commandPanel = Ui.Card(Ui.V(6, _selectionTitle, _selectionDetails, actions, SetupRecruitment(), InfrastructureButtons(), orders, _tactics, Ui.H(5,_rally,_cancelRecruit,_advance,_cross), SetupDrills(), SetupPort(), _fitOut, _commandHint), 13,
            new Color("#202d2b"), new Color("#526559"));
        _commandPanel.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
        _commandPanel.GrowVertical = GrowDirection.Begin;
        _commandPanel.OffsetLeft = 237;
        _commandPanel.OffsetTop = -208;
        _commandPanel.OffsetRight = 663;
        _commandPanel.OffsetBottom = -18;
        AddChild(_commandPanel);
    }

    private void BeginRoute()
    {
        if (!_selected.Any(w => w.Job == UnitJob.Laborer && w.Health > 0 && w.Amount == 0)) return;
        ClearTargetMode();
        _routing = true;
    }

    private void ClearTargetMode()
    {
        _aim = null;
        _embark=null;
        _placing = null;
        _routing = false;
        _routeSource = null;
    }

    private void FocusIdleWorker()
    {
        var worker = _alert is { } alert && IsOwnLaborer(alert) && NeedsAttention(alert) && !_selected.Contains(alert) ? alert
            : _workers.FirstOrDefault(w => IsOwnLaborer(w) && NeedsAttention(w) && !_selected.Contains(w))
            ?? _workers.FirstOrDefault(w => IsOwnLaborer(w) && NeedsAttention(w));
        if (worker == null) return;
        ClearTargetMode();
        _selected.Clear();
        _selected.Add(worker);
        _selectedSite = null;
        _selectedShipment = 0;
        _focus = worker.Position;
    }

    private bool IsOwnLaborer(Worker worker) => !worker.Aboard && worker.Owner == LocalOwner && worker.Health > 0 && worker.Job == UnitJob.Laborer;

    private static bool NeedsAttention(Worker worker) =>
        worker.Status is "Без приказа" or "Добыча завершена" or "Стройка завершена" or "Получатель заполнен" or "Груз в руках" or "Груз доставлен" or "Караван ушёл"
        || worker.Status.StartsWith("Не хватает:", StringComparison.Ordinal);

    private void UpdateCommands(double delta)
    {
        _commandPanel.Visible = _hud.Visible;
        _orderMarkerTime = Math.Max(0, _orderMarkerTime - delta);
        _selected.RemoveWhere(w => w.Aboard || w.Health <= 0 || w.Owner != LocalOwner);
        int attention = _workers.Count(w => IsOwnLaborer(w) && NeedsAttention(w));
        _notice.Text = $"Рабочие · {attention}";
        _notice.Disabled = attention == 0;
        if (!_commandPanel.Visible) return;
        _tactics.Visible = HasSoldiers;
        _rally.Visible = CanRally;
        UpdateAdvance();
        RefreshInfrastructure();
        ShowDrills();
        ShowPort();
        BoardingButton();
        RefreshRecruitment();
        bool labor = _selected.Any(w => w.Job == UnitJob.Laborer);
        _routeOrder.Visible = _unloadOrder.Visible = labor;
        _stopOrder.Visible = _selected.Count > 0;
        _stopOrder.Disabled = _selected.Count == 0;
        _routeOrder.Disabled = !_selected.Any(w => w.Job == UnitJob.Laborer && w.Amount == 0);
        _unloadOrder.Disabled = !_selected.Any(w => w.Job == UnitJob.Laborer && w.Amount > 0);
        if (_selected.Count == 1)
        {
            var unit = _selected.First();
            _selectionTitle.Text = Units[unit.Job].Name;
            if (Infantry(unit.Job) && unit.Owner == LocalOwner)
            {
                int flags = Doctrine(unit.Owner);
                if ((flags & 1) != 0) _selectionTitle.Text += " · защита +3";
                if ((flags & 2) != 0) _selectionTitle.Text += " · атака +4";
            }
            _selectionDetails.Text = unit.Amount > 0 && !unit.Status.StartsWith("Несёт", StringComparison.Ordinal)
                ? $"{unit.Status}\nГруз: {(unit.Cargo >= 0 ? Goods[unit.Cargo] : "товар")} ×{unit.Amount}"
                : $"{unit.Status}  ·  Здоровье {unit.Health}/{Units[unit.Job].Health}";
        }
        else if (_selected.Count > 1)
        {
            _selectionTitle.Text = $"Выбрано: {_selected.Count}";
            _selectionDetails.Text = string.Join("  ·  ", _selected.GroupBy(w => w.Job).OrderBy(group => group.Key)
                .Select(group => $"{Units[group.Key].Name} ×{group.Count()}"));
        }
        else if (InspectedCaravan is { } caravan)
        {
            _selectionTitle.Text = caravan.Patrol ? $"Дозорный корабль · {caravan.Hull}/{PatrolLife}" :
                caravan.Home>=0 ? $"Баржа · {caravan.Hull}/{BargeLife}" : "Караван";
            _selectionDetails.Text = CaravanDescription(caravan);
        }
        else if (_selectedSite is { } site && _sites.Contains(site) && SiteIsOnMap(site))
        {
            _selectionTitle.Text = site.Type == SiteType.Warehouse && site.Owner == LocalOwner && site.Ready
                ? $"Склад · {Stages[site.Tier-1].Name}"
                : site.Type == SiteType.Barracks && KnownSite(site).Ready ? CampStages[KnownSite(site).Tier-1].Name : NameOf(site.Type);
            if (LocalKnowledge(site) == SiteKnowledge.Seen && ExtractedGood(site.Type)<0)
                _selectionTitle.Text += site.Ready ? $" · {Strength(site.Type,site.Tier)-site.Wear}/{Strength(site.Type,site.Tier)}" : site.Wear>0 ? " · Руины" : " · Стройка";
            _selectionDetails.Text = LocalKnowledge(site) == SiteKnowledge.Remembered ? LastSeenText(KnownSite(site))
                : ExtractedGood(site.Type) >= 0 ? DepositInfo(site)
                : site.Owner == LocalOwner ? TrainingSummary(site) + StockSummary(site)
                : "Чужое здание";
            if(site.Owner==LocalOwner && site.Ready && Recipes.ContainsKey(site.Type))
            {
                if (ProjectPercent(Project.Guild,site.Owner) is int guild && guild>0)
                    _selectionDetails.Text+=$"\nГильдия мастеров · скорость +{guild}%";
                if (MetalRate(site.Owner,site.Type) > 1) _selectionDetails.Text += "\nКлановая кузня · скорость +25%";
                if(PlantRates().TryGetValue(site.Owner,out double rate) && rate<.999)
                    _selectionDetails.Text+=$"\nСнабжение цехов {rate:P0} · фермы добавляют мощность";
            }
        }
        else
        {
            _selectionTitle.Text = "Команды";
            _selectionDetails.Text = "Выделите юнита щелчком или группу рамкой.";
        }

        _commandHint.Text = _aim == "landing" ? "ЛКМ · выберите берег по зелёным меткам. ПКМ · отмена"
            : _aim == "patrol" ? "ЛКМ · вторая точка патруля   /   ПКМ · отмена"
            : _aim == "sweep" ? "ЛКМ · атаковать всех чужих по пути, включая рабочих"
            : _aim == "rally" ? "ЛКМ · точка сбора   /   по зданию · сбросить"
            : _placing is { } type ? PlacementIssue(Mouse) ?? $"ЛКМ: поставить {NameOf(type)} · Esc для отмены"
            : _routing ? (_routeSource == null ? "ЛКМ по месторождению, складу или цеху, откуда брать груз"
                : $"Источник: {NameOf(_routeSource.Type)} · теперь выберите получателя")
            : InspectedCaravan is { Origin:>=0 } cart && cart.Owner==LocalOwner ? "ПКМ · промежуточная точка объезда"
            : InspectedCaravan is { Patrol:true } ship && ship.Owner==LocalOwner ? "ПКМ по воде · идти. По своему судну · сопровождение. По чужому · атака."
            : _selectedSite is {Ready:true,Type:SiteType.Port} dock && dock.Owner==LocalOwner
                ? "Выберите товар для маршрута склад ↔ верфь. Для постройки баржи привезите 6 досок."
            : _selectedSite is { Wear: > 0 } damaged && damaged.Owner == LocalOwner
                ? damaged.Ready ? "Ремонт · выберите рабочего и нажмите ПКМ по зданию. 1 бревно = 40 прочности."
                    : "Восстановление · выберите рабочих и нажмите ПКМ по руинам."
            : _selected.Count > 0 ? "ПКМ: приказ · Shift: добавить к выделению · Ctrl+1–9: группа"
            : !Explored(Mouse) ? "Неизведанные земли · отправьте отряд на разведку"
            : GroundDescription(Mouse) is { Length: > 0 } terrain ? terrain
            : "Край экрана или зажатое колесо · камера    Q/E · поворот";
    }

    private string? PlacementIssue(Vector2 point, bool authority = false, SiteType? planned = null)
    {
        if (!point.IsFinite() || !new Rect2(Vector2.Zero, MapSize).HasPoint(point))
            return "За пределами зоны строительства";
        if (!authority && !VisibleGround(point)) return "Для строительства нужен обзор этой местности";
        if ((authority ? planned : _placing) == SiteType.Port && LakeAt(point)<0)
            return "Верфь · выберите берег озера на карте Атлас или Мир";
        var kind=(authority?planned:_placing)??SiteType.Farm;
        if (kind==SiteType.Tunnel) {
            if(TerrainAt(point)!=GroundKind.Peak) return "Выберите горный хребет";
            if(_sites.Any(s=>s.Type==SiteType.Tunnel && Gap(s.Position,point)<90)) return "Тоннель уже рядом";
            return _sites.Count>=800?"Достигнут предел построек":null;
        }
        bool narrow=kind is SiteType.Wall or SiteType.Gate;
        if (RingWorld && (TerrainAt(point) is GroundKind.Peak or GroundKind.Lake || (!narrow && Obstacles.Any(o => Gap(point, o.Center) < o.Radius + 42)))) return "Нужна площадка вдали от гор и воды";
        if (RingWorld && !narrow && (Bank(point)<38 || Crest(point)>-38)) return "Нужна ровная площадка";
        if (TerrainAt(point) == GroundKind.Contaminated) return "Строительство здесь запрещено из-за заражения";
        if (_sites.Any(s => (authority ? !(s.Type==SiteType.Forest && s.Remaining==0) : SiteIsOnMap(s) && !KnownDepleted(s)) && Gap(s.Position,point)<(narrow && (s.Type is SiteType.Gate or SiteType.Wall)?26:(kind==SiteType.Warehouse || s.Type==SiteType.Warehouse ? WarehouseRadius+36 : 105))))
            return "Слишком близко к зданию или месторождению";
        if (Starts.Any(start => GapSquared(MapPosition(start), point) < 105 * 105 &&
                !_sites.Any(s => s.Position == MapPosition(start)))) return "Стартовое место другого игрока";
        return _sites.Count >= 800 ? "Достигнут предел построек на карте" : null;
    }

    private void DrawRouteArrow(Vector2 start,Vector2 end,Color color)
    {
        if(start.DistanceSquaredTo(end)<196) return;
        var forward=(end-start).Normalized();
        var neck=end-forward*18;
        var side=forward.Orthogonal()*7;
        DrawDashedLine(start,neck,color,2,8);
        DrawColoredPolygon(new[]{end,neck+side,neck-side},color);
    }

    private void FinishSelection(Vector2 start, Vector2 end, bool append, bool entireRole)
    {
        if (!append) _selected.Clear();
        _selectedSite = null;
        _selectedShipment = 0;
        var eligible = _workers.Where(w => !w.Aboard && w.Owner == LocalOwner && w.Health > 0);
        if (start.DistanceSquaredTo(end) >= 8 * 8)
        {
            var box = new Rect2(start, end - start).Abs();
            foreach (var unit in eligible.Where(w => box.HasPoint(UnitScreenAt(w)))) _selected.Add(unit);
            return;
        }
        var worker = eligible.MinBy(w => UnitScreenAt(w).DistanceSquaredTo(end));
        if (worker != null && UnitScreenAt(worker).DistanceSquaredTo(end) < 21 * 21)
        {
            if (entireRole)
                foreach (var unit in eligible.Where(w => w.Job == worker.Job)) _selected.Add(unit);
            else if (!append || !_selected.Remove(worker)) _selected.Add(worker);
            return;
        }
        if (HitCaravan(end) is { } caravan)
        {
            if (!append) _selectedShipment = caravan.Id;
            return;
        }
        var point = Wrap(GroundAt(end));
        _selectedSite=SiteUnder(point,end);
    }

    private Site? SiteUnder(Vector2 point, Vector2? screen = null)
    {
        var tree=TreeAt(screen ?? ScreenAt(point));
        if(tree!=null) return tree;
        return _sites.Where(s=>s.Type!=SiteType.Forest && SiteIsOnMap(s) && !KnownDepleted(s) &&
            Gap(s.Position,point)<Math.Max(44,Footprint(s))).MinBy(s=>GapSquared(s.Position,point));
    }

    private Vector2 UnitScreenAt(Worker worker)
    {
        var ground = _people.TryGetValue(worker, out var view) && view.Root.Visible ? view.Root.Position : Ground(worker.Position);
        return _camera.UnprojectPosition(ground + Vector3.Up * (worker.Job == UnitJob.Armor ? .24f : .20f));
    }

    private Vector2 CanvasPosition(InputEventMouseButton mouse) =>
        GetGlobalTransformWithCanvas().AffineInverse() * mouse.Position;

    private void CaptureCommands()
    {
        var lumber = _sites.First(site => site.Type == SiteType.Forest);
        _focus = new Vector2(433, 340);
        _zoom = 8.2f;
        for (int i = 0; i < 3; i++)
        {
            _workers[i].Position = lumber.Position + new Vector2(11 * i, 6);
            ApplyOrder(1, "order", _sites.IndexOf(lumber), 0, Vector2.Zero, 0, new[] { i });
        }
        _selected.Add(_workers[0]);
        GetTree().CreateTimer(2.4).Timeout += () => CaptureScreen("Kuzua-commands.png");
    }

    private void VerifyCommands()
    {
        UpdateScene(0);
        var actor = _workers[0];
        var other = _workers[1];
        Click(UnitScreenAt(actor));
        bool selected = _selected.SetEquals(new[] { actor });
        Click(UnitScreenAt(other), shift: true);
        bool added = _selected.SetEquals(new[] { actor, other });
        Click(UnitScreenAt(other), shift: true);
        bool removed = _selected.SetEquals(new[] { actor });
        var distant=new Worker(Wrap(actor.Position+MapSize*.44f));
        var rival=new Worker(distant.Position){Owner=LocalOwner+1};
        var scout=new Worker(distant.Position){Job=UnitJob.Scout};
        _workers.AddRange(new[]{distant,rival,scout});
        Click(UnitScreenAt(actor), doubleClick: true);
        bool sameRole = _selected.Count==7 && _selected.Contains(distant) &&
            !_selected.Contains(rival) && !_selected.Contains(scout);
        _workers.RemoveAll(w=>w==distant || w==rival || w==scout);
        var positions = _workers.Select(UnitScreenAt).ToArray();
        var low = new Vector2(positions.Min(p => p.X), positions.Min(p => p.Y)) - new Vector2(6, 6);
        var high = new Vector2(positions.Max(p => p.X), positions.Max(p => p.Y)) + new Vector2(6, 6);
        Press(high, true);
        Press(low, false);
        bool drag = _selected.Count == 6;

        var view = _people[actor];
        UpdatePawn(actor,view,.8f);
        bool idleAnimation=view.Pipe is {Visible:true} && WorkPose(actor)==PawnAction.Smoke;
        actor.Status = "Добывает";
        UpdatePawn(actor, view, .1f);
        bool workAnimation = view.Tool is { Visible: true } && view.Tool.Rotation.X != 0;
        actor.Amount = 4;
        actor.Cargo = (int)GoodsId.Logs;
        actor.Destination = _warehouse;
        actor.Source = _sites[1];
        Click(ScreenAt(_warehouse.Position));
        bool buildingRoutes=_selectedSite==_warehouse && VisibleWorkRoutes().SingleOrDefault()==(_sites[1],_warehouse);
        var mine=WorkerFor(LocalOwner,actor);
        var theirs=WorkerFor(LocalOwner+1,actor);
        bool routePrivacy=mine.SupplyFrom==1 && mine.SupplyTo==0 && theirs.SupplyFrom==-1 && theirs.SupplyTo==-1;
        _selected.Add(actor);
        Send("stop", 0, 0, Vector2.Zero);
        bool halted = actor.Destination == null && actor.Amount == 4 && actor.Status == "Груз в руках";
        UpdatePawn(actor, view, .05f);
        bool shownCargo = view.Load is { Visible: true, Mesh: not null } && view.Tool is { Visible: false };
        int stock = _warehouse.Stock[actor.Cargo];
        Send("unload", -1, 0, Vector2.Zero);
        for (int i = 0; i < 60 && actor.Amount > 0; i++) Simulate(.1);
        bool unloaded = actor.Amount == 0 && _warehouse.Stock[actor.Cargo] == stock + 4;

        _selected.UnionWith(_workers);
        for (int i = 0; i < 34; i++)
        {
            var worker = new Worker(_warehouse.Position);
            _workers.Add(worker);
            _selected.Add(worker);
        }
        Send("move", 0, 0, new Vector2(690, 420));
        bool group = _selected.Count == 40 && _selected.All(unit => unit.MoveTarget.HasValue);
        Simulate(.1);
        UpdatePawn(actor, view, .08f);
        bool walking = view.LeftLeg != null && view.RightLeg != null &&
            view.LeftLeg.Rotation.X != 0 && Mathf.IsEqualApprox(view.LeftLeg.Rotation.X, -view.RightLeg.Rotation.X);
        bool validation = PlacementIssue(_warehouse.Position) != null && PlacementIssue(new Vector2(635, 365)) == null;
        bool space = WorkPoint(_sites[1], 0).DistanceTo(WorkPoint(_sites[1], 1)) > 20;
        GD.Print($"Commands: selected={selected}, added={added}, removed={removed}, role={sameRole}, drag={drag}, haltCargo={halted}, unload={unloaded}, group={group}, placement={validation}, workSpace={space}, walking={walking}, workAnimation={workAnimation}, visibleCargo={shownCargo}, idle={idleAnimation}, buildingRoutes={buildingRoutes}, routePrivacy={routePrivacy}");
        GetTree().Quit(selected && added && removed && sameRole && drag && halted && unloaded && group && validation &&
            space && walking && workAnimation && shownCargo && idleAnimation && buildingRoutes && routePrivacy ? 0 : 1);

        void Click(Vector2 position, bool shift = false, bool doubleClick = false)
        {
            Press(position, true, shift, doubleClick);
            Press(position, false, shift);
        }

        void Press(Vector2 position, bool pressed, bool shift = false, bool doubleClick = false)
        {
            var mouse = new InputEventMouseButton
            {
                ButtonIndex = MouseButton.Left, Position = position, Pressed = pressed,
                ShiftPressed = shift, DoubleClick = doubleClick
            };
            GetViewport().PushInput(mouse, true);
        }
    }

    private void ShowOrderMarker(Vector2 point)
    {
        _orderMarker = point;
        _orderMarkerTime = .58;
    }

    private System.Collections.Generic.IEnumerable<(Site Source,Site Destination)> VisibleWorkRoutes()
    {
        var building=_selectedSite;
        if(building!=null && ExtractedGood(building.Type)>=0) building=null;
        return _workers.Where(w=>w.Owner==LocalOwner && w.Health>0 && !w.Aboard &&
                w.Source is { } source && w.Destination is { } destination && source!=destination &&
                SiteIsOnMap(source) && SiteIsOnMap(destination) &&
                (_selected.Contains(w) || building!=null && (source==building || destination==building)))
            .Select(w=>(w.Source!,w.Destination!)).Distinct();
    }

    private void DrawOrderFeedback()
    {
        DrawLanding();
        if (_orderMarkerTime > 0 && _orderMarker is { } marker)
        {
            var center = ScreenAt(marker);
            var color = new Color(.84f, .94f, .74f, (float)_orderMarkerTime / .58f);
            DrawArc(center, Mathf.Lerp(14, 4, (float)_orderMarkerTime / .58f), 0, Mathf.Tau, 24, color, 1.6f, true);
        }
        if (_routing && _routeSource is { } from)
        {
            DrawRouteArrow(ScreenAt(from.Position), GetLocalMousePosition(), new Color("#ead188"));
            DrawArc(ScreenAt(from.Position), 22, 0, Mathf.Tau, 28, new Color("#ead188"), 2, true);
        }
        foreach (var (source,destination) in VisibleWorkRoutes())
            DrawRouteArrow(ScreenAt(source.Position),ScreenAt(destination.Position),
                Paint(destination==_selectedSite ? "#a7deb8" : source==_selectedSite ? "#ead188" : "#a7deb8"));
        if (_placing != null)
        {
            if (_placing == SiteType.Port && RingWorld)
            {
                foreach (var lake in Obstacles.Where(b=>!b.Mountain))
                    for (int i=0;i<48;i++)
                    {
                        var sample = Wrap(lake.Center+Vector2.FromAngle(i*Mathf.Tau/48)*(lake.Radius+62));
                        var screen = ScreenAt(sample);
                        if (GetViewportRect().HasPoint(screen) && PlacementIssue(sample)==null)
                            DrawCircle(screen,3,Paint("#97ebc5"));
                    }
            }
            var point = Mouse;
            var tint = PlacementIssue(point) == null ? new Color("#a5dd95") : new Color("#e6a294");
            var points = Enumerable.Range(0, 37).Select(i =>
            {
                Vector2 world = point + Vector2.FromAngle(Mathf.Tau * i / 36) * 40;
                return ScreenAt(world);
            }).ToArray();
            DrawPolyline(points, tint, 2, true);
        }
    }
}
