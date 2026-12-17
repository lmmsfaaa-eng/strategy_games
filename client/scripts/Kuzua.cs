using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua : Control
{
    private enum SiteType { Forest, Quarry, Warehouse, Workshop, IronMine, CoalMine, NickelMine,
        Kiln, Foundry, AlloyWorks, Toolworks, MachineWorks, ArmorWorks, EngineWorks,
        Assembly, Brickworks, Fuelworks, Farm, Barracks, Watchtower, Port, Market, Wall, Gate, Tunnel,
        ClanForge, CaravanInn, WatchTree }
    private sealed class Site(SiteType type, Vector2 position, bool ready = true)
    {
        public readonly SiteType Type = type;
        public Vector2 Position = position;
        public readonly int[] Stock = new int[Goods.Length];
        public bool Ready = ready;
        public int Remaining = 48;
        public double Progress;
        public Vector2? Rally;
        public readonly List<UnitJob> Recruits = new();
        public readonly List<Worker> Miners = new();
        public double TrainingTime;
        public int Tier = 1;
        public int Yard, ObservedMiners;
        public bool Open,Active;
        public double UpgradeLeft;
        public int Course, Studies;
        public double StudyLeft;
        public int Wear;
        public double Reload;
        public int Filter = (int)GoodsId.Boards, Boats;
        public double BoatLeft;
        public SiteKnowledge Knowledge = SiteKnowledge.Seen;
        public long Owner = 1;
    }
    private sealed class Worker(Vector2 position)
    {
        public Vector2 Position = position;
        public Site? Source, Destination, Structure;
        public int Cargo = -1, Amount;
        public int LocalSlot = -1;
        public int[]? Loot;
        public double Work;
        public bool Building;
        public Vector2? MoveTarget, ReturnPoint;
        public Stance Stance;
        public UnitJob Job;
        public int Health = 55;
        public bool Aboard;
        public Worker? Enemy;
        public Shipment? Escort;
        public double AttackCooldown, DefenceLeft;
        public PawnAction ObservedAction;
        public string Status = "Без приказа";
        public long Owner = 1;
    }

    private readonly List<Site> _sites = new();
    private readonly List<Worker> _workers = new();
    private readonly HashSet<Worker> _selected = new();
    private Site _warehouse = null!;
    private Site? _routeSource;
    private SiteType? _placing;
    private PanelContainer _hud = null!;
    private OptionButton _mapPicker = null!;

    private Button _notice = null!;
    private Worker? _alert;
    private Vector2? _drag;
    private const int Capacity = 60;
    private static string BuildVersion => (string)ProjectSettings.GetSetting("application/config/version", "");

    public override void _Ready()
    {
        GetWindow().Title = $"Kuzua {BuildVersion}";
        MouseFilter = MouseFilterEnum.Ignore;
        Theme = Ui.BuildTheme();
        SetupScene();
        SetupFogOverlay();
        GetWindow().FocusExited += ResetMouseCamera;
        GetWindow().MouseExited += ResetMouseCamera;
        SetupAudio();
        _warehouse = new Site(SiteType.Warehouse, new Vector2(520, 360));
        _sites.Add(_warehouse);
        _warehouse.Stock[0] = 8;
        _warehouse.Stock[1] = 3;
        _sites.Add(new Site(SiteType.Forest, new Vector2(270, 270)) { Owner = 0, Remaining = 144 });
        _sites.Add(new Site(SiteType.Forest, new Vector2(360, 570)) { Owner = 0, Remaining = 102 });
        _sites.Add(new Site(SiteType.Quarry, new Vector2(820, 442)) { Owner = 0, Remaining = 460 });
        AddIndustrialDeposits();
        for (int i = 0; i < 6; i++) _workers.Add(new Worker(new Vector2(445 + i * 30, 435)));
        _freshWorld = CaptureParty();
        UpdateSight(.1);
        var panel = new PanelContainer();
        _hud = panel;
        panel.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        AddChild(panel);
        var layout = new VBoxContainer();
        panel.AddChild(layout);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        layout.AddChild(row);
        row.AddChild(Ui.Btn("KUZUA  ·  Меню", OpenFrontMenu));
        var networkTools = new HBoxContainer();
        layout.AddChild(networkTools);
        NetworkControls(networkTools);
        networkTools.Hide();
        _networkTools = networkTools;
        var maps = new OptionButton();
        _mapPicker = maps;
        foreach (MapKind map in Enum.GetValues<MapKind>()) maps.AddItem(MapName(map), (int)map);
        maps.ItemSelected += index =>
        {
            ChooseMap((MapKind)maps.GetItemId((int)index));
            maps.Select((int)_map);
        };
        row.AddChild(maps);
        maps.Hide();
        BuildSummary(layout);
        _population = Ui.Lbl("",15,Ui.Gold,true);
        row.AddChild(_population);
        _constructionMenu = Ui.Btn("Строительство", () => OpenCatalog(false));
        _enlistMenu = Ui.Btn("Набор отрядов", () => OpenCatalog(true));
        _enlistMenu.FocusMode = FocusModeEnum.All;
        row.AddChild(Ui.Spacer());
        _notice = Ui.Btn("Рабочие", FocusIdleWorker, "Выбрать рабочего, который ждёт приказа или материалов");
        SetupCouncilUi(row);
        row.AddChild(_notice);
        SetupJournal(row);
        SetupCommands(_constructionMenu, _enlistMenu);
        foreach (string arg in OS.GetCmdlineUserArgs())
        {
            if (arg is not ("--capture-buildings" or "--capture-troops")) continue;
            if (arg == "--capture-troops") PrepareRecruitPreview();
            GetTree().CreateTimer(.5).Timeout += () => OpenCatalog(arg == "--capture-troops");
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-" + arg[10..] + ".png");
        }
        SetupFrontEnd();
        SetupLobby();
        SetupGarrisonChecks();
        SetupDiplomacyCaptures();
        if (OS.GetCmdlineUserArgs().Contains("--capture-races"))
        {
            ChoosePeople();
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-races.png");
        }
        if (OS.GetCmdlineUserArgs().Contains("--verify-fleet") || OS.GetCmdlineUserArgs().Contains("--capture-fleet"))
            GetTree().CreateTimer(.25).Timeout += ()=>VerifyFleet(OS.GetCmdlineUserArgs().Contains("--capture-fleet"));
        if (OS.GetCmdlineUserArgs().Contains("--verify-landing"))
            GetTree().CreateTimer(.25).Timeout += VerifyLanding;
        if (OS.GetCmdlineUserArgs().Contains("--capture-landing")) PreviewLanding();
        if (OS.GetCmdlineUserArgs().Contains("--verify-port"))
            GetTree().CreateTimer(.25).Timeout += VerifyPort;
        if (OS.GetCmdlineUserArgs().Contains("--capture-port")) CapturePort();
        if (OS.GetCmdlineUserArgs().Contains("--verify-siege"))
            GetTree().CreateTimer(.25).Timeout += VerifySiege;
        if (OS.GetCmdlineUserArgs().Contains("--verify-development"))
            GetTree().CreateTimer(.25).Timeout += VerifyDevelopment;
        if (OS.GetCmdlineUserArgs().Contains("--verify-tactics"))
            GetTree().CreateTimer(.25).Timeout += VerifyTactics;
        if (OS.GetCmdlineUserArgs().Contains("--verify-release"))
        {
            bool valid = BuildVersion.Length > 0 && GetWindow().Title == $"Kuzua {BuildVersion}" &&
                _frontMenu?.Visible == true && !_hud.Visible;
            GD.Print($"Release: version={BuildVersion}, menu={valid}");
            GetTree().Quit(valid ? 0 : 1);
        }
        if(OS.GetCmdlineUserArgs().Contains("--capture-shore"))
        {
            _focus=new Vector2(565,132);
            _zoom=8;
            GetTree().CreateTimer(2).Timeout+=()=>CaptureScreen("Kuzua-shore.png");
        }
        if(OS.GetCmdlineUserArgs().Contains("--capture-range"))
        {
            _focus=new Vector2(1100,1550);
            _zoom=14;
            GetTree().CreateTimer(2).Timeout+=()=>CaptureScreen("Kuzua-range.png");
        }
        if (OS.GetCmdlineUserArgs().Contains("--capture-map"))
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-map.png");
        if (OS.GetCmdlineUserArgs().Contains("--capture-tundra"))
        {
            ChooseMap(MapKind.Tundra);
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-tundra.png");
        }
        if (OS.GetCmdlineUserArgs().Contains("--capture-basin"))
        {
            ChooseMap(MapKind.Basin);
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-basin.png");
        }
        if (OS.GetCmdlineUserArgs().Contains("--capture-industry")) CaptureIndustrialDistrict();
        if (OS.GetCmdlineUserArgs().Contains("--capture-siege"))
        {
            _sites.Add(new Site(SiteType.Watchtower,_warehouse.Position+new Vector2(110,-24)));
            _sites.Add(new Site(SiteType.Farm,_warehouse.Position+new Vector2(-112,-8),false){Wear=160});
            _warehouse.Wear=260;
            _selected.Clear();
            _selectedSite = _warehouse;
            _focus = _warehouse.Position;
            _zoom = 7;
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-siege.png");
        }
        if (OS.GetCmdlineUserArgs().Contains("--capture-barracks"))
        {
            _warehouse.Tier = 2;
            var camp = new Site(SiteType.Barracks,_warehouse.Position + new Vector2(109,40));
            _sites.Add(camp);
            _sites.Add(new Site(SiteType.Workshop,_warehouse.Position + new Vector2(-92,-47)));
            _selected.Clear();
            _selectedSite = camp;
            foreach (var drill in Drills)
                foreach (var cost in drill.Cost) camp.Stock[cost.Good] = cost.Count;
            Study(1,_sites.IndexOf(camp),0);
            _focus = _warehouse.Position + new Vector2(32,15);
            _zoom = 6;
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-barracks.png");
        }
        if (OS.GetCmdlineUserArgs().Contains("--capture-commands")) CaptureCommands();
        if (OS.GetCmdlineUserArgs().Contains("--capture-convoy")) CaptureConvoy();
        if (OS.GetCmdlineUserArgs().Contains("--capture-journal")) CaptureJournal();
        if (OS.GetCmdlineUserArgs().Contains("--capture-trade"))
        {
            for (int owner=2;owner<=3;owner++)
            {
                AddBase(owner);
                _sites.Add(new Site(SiteType.Market,Starts[owner-2]+new Vector2(124,98)){Owner=owner});
            }
            RegisterDelivery(new Shipment(1,0,1,8,0,0,Origin:0,Partner:2));
            RegisterDelivery(new Shipment(2,0,2,3,0,0,Origin:0,Partner:1));
            _sites.Add(new Site(SiteType.Market,new Vector2(640,390)));
            _warehouse.Stock[2]=16;_warehouse.Stock[3]=5;_warehouse.Stock[7]=13;
            GetTree().CreateTimer(.6).Timeout += TradeWindow;
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-trade.png");
        }
        if (OS.GetCmdlineUserArgs().Contains("--capture-menu"))
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-menu.png");
        if (OS.GetCmdlineUserArgs().Contains("--verify-frontiers")) GetTree().CreateTimer(.2).Timeout+=VerifyFrontiers;
        if (OS.GetCmdlineUserArgs().Contains("--verify-market")) GetTree().CreateTimer(.2).Timeout += VerifyMarket;
        if (OS.GetCmdlineUserArgs().Contains("--verify-parallel-suppliers"))
            GetTree().CreateTimer(.2).Timeout += VerifyParallelSuppliers;
        if (OS.GetCmdlineUserArgs().Contains("--verify-industry"))
            VerifyIndustry();
        if (OS.GetCmdlineUserArgs().Contains("--verify-industrial-start"))
            VerifyIndustrialStart();
        if (OS.GetCmdlineUserArgs().Contains("--capture-production-book"))
        {
            _selectedSite = new Site(SiteType.Assembly, new Vector2(668, 364));
            _sites.Add(_selectedSite);
            GetTree().CreateTimer(.5).Timeout += OpenProductionBook;
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-production-book.png");
        }
        if (OS.GetCmdlineUserArgs().Contains("--verify-economy"))
            VerifyEconomy();
        if (OS.GetCmdlineUserArgs().Contains("--verify-combat"))
            VerifyCombat();
        if (OS.GetCmdlineUserArgs().Contains("--verify-convoys"))
            VerifyConvoys();
        if (OS.GetCmdlineUserArgs().Contains("--verify-journal"))
            VerifyJournal();
        if (OS.GetCmdlineUserArgs().Contains("--verify-maps"))
            VerifyMapsAndFog();
        if (OS.GetCmdlineUserArgs().Contains("--verify-vision"))
            VerifyVision();
        if (OS.GetCmdlineUserArgs().Contains("--capture-vision"))
        {
            var scout = new Worker(new Vector2(815, 285)) { Job = UnitJob.Scout, Health = 52 };
            _workers.Add(scout);
            RefreshSurvey(1);
            scout.Position = new Vector2(575, 430);
            _selected.Add(scout);
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-fog.png");
        }
        if (OS.GetCmdlineUserArgs().Contains("--verify-terrain"))
            VerifyTerrainProjection();
        if (OS.GetCmdlineUserArgs().Contains("--verify-commands"))
            GetTree().CreateTimer(.2).Timeout += VerifyCommands;
        if (OS.GetCmdlineUserArgs().Contains("--verify-save"))
            VerifyPersistence();
        if (OS.GetCmdlineUserArgs().Contains("--verify-tutorial"))
            GetTree().CreateTimer(.25).Timeout += VerifyTutorial;
        if (OS.GetCmdlineUserArgs().Contains("--verify-audio"))
            GetTree().CreateTimer(.2).Timeout += VerifyAudio;

    }

    private void CaptureScreen(string fileName)
    {
        QuitWithAudio(WriteScreen(fileName) ? 0 : 1);
    }

    private bool WriteScreen(string fileName)
    {
        string path = OS.GetExecutablePath().GetBaseDir().PathJoin(fileName);
        return GetViewport().GetTexture().GetImage().SavePng(path) == Error.Ok;
    }

    private bool _routing;
    private Vector2 Mouse => Wrap(GroundAt(GetLocalMousePosition()));
    private void Place(SiteType type) { ClearTargetMode(); _placing = type; }

    public override void _Input(InputEvent input)
    {
        if (_councilSheet!=null)
        {
            if (input is InputEventKey { Keycode:Key.Escape, Pressed:true } or
                InputEventMouseButton { ButtonIndex:MouseButton.Right, Pressed:true })
            {
                CloseCouncil();
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        if (_raceScreen!=null && input is InputEventKey { Keycode:Key.Escape, Pressed:true, Echo:false } &&
            !GetChildren().OfType<Window>().Any(w=>w.Visible))
        {
            CloseRaceMenu();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (CameraPointer(input)) { GetViewport().SetInputAsHandled(); return; }
        if (_catalog != null && input is InputEventKey { Keycode: Key.Escape } or InputEventMouseButton { ButtonIndex: MouseButton.Right })
        {
            if (input is InputEventKey { Keycode: Key.Escape, Pressed:true } or InputEventMouseButton { Pressed:true }) CloseCatalog();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (input is InputEventKey { Keycode: Key.Escape } && JournalInput(input))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_drag is not { } start || input is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } mouse)
            return;
        _drag = null;
        if (_hud.Visible) FinishSelection(start, CanvasPosition(mouse), mouse.ShiftPressed, _doubleSelect || mouse.DoubleClick);
        GetViewport().SetInputAsHandled();
    }

    public override void _UnhandledInput(InputEvent input)
    {
        if (_councilSheet!=null || _catalog != null || _frontMenu?.Visible == true || _lobbyPanel?.Visible == true) return;
        if (JournalInput(input)) { GetViewport().SetInputAsHandled(); return; }
        if (TacticalKey(input)) return;
        if (HandleGroups(input)) { ClearTargetMode(); return; }
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            ClearTargetMode();
            _drag = null;
            return;
        }
        if (input is not InputEventMouseButton mouse) return;
        var pointer = CanvasPosition(mouse);
        if (mouse.ButtonIndex == MouseButton.Middle && mouse.Pressed && CameraAvailable)
        {
            _panPointer = pointer;
            _drag = null;
            GetViewport().SetInputAsHandled();
            return;
        }
        if (mouse.Pressed && MiniMapBounds().HasPoint(pointer) && mouse.ButtonIndex is MouseButton.Left or MouseButton.Right)
        {
            var bounds = MiniMapBounds();
            var goal = Wrap((pointer - bounds.Position) / bounds.Size * MapSize);
            if (mouse.ButtonIndex == MouseButton.Left && _aim == null) _focus = goal;
            else if (mouse.ButtonIndex == MouseButton.Right && _aim != null) ClearTargetMode();
            else ConfirmPoint(goal);
            _drag = null;
            return;
        }
        if (_aim != null && mouse.Pressed && mouse.ButtonIndex is MouseButton.Left or MouseButton.Right)
        {
            if (mouse.ButtonIndex == MouseButton.Left) ConfirmPoint(Mouse);
            else ClearTargetMode();
            return;
        }
        if (mouse.Pressed && mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            var anchor = GroundAt(pointer);
            _zoom = Mathf.Clamp(_zoom * (mouse.ButtonIndex == MouseButton.WheelUp ? .88f : 1.14f), 4, ZoomLimit);
            _camera.Size = _zoom;
            _focus = Wrap(_focus + anchor - GroundAt(pointer));
            return;
        }
        var point = Wrap(GroundAt(pointer));
        var site = SiteUnder(point,pointer);
        if (mouse.ButtonIndex == MouseButton.Left && mouse.Pressed)
        {
            if (_placing is { } type)
            {
                if (PlacementIssue(point) is { } issue) { PresentNotice(issue, Cue.Blocked); return; }
                Send("build", (int)type, 0, point);
                ShowOrderMarker(point);
                _placing = null;
                return;
            }
            if (_routing)
            {
                if (site == null) return;
                if (_routeSource == null)
                {
                    if (KnownSite(site).Ready && (site.Owner == LocalOwner || ExtractedGood(site.Type) >= 0)) _routeSource = site;
                    else PresentNotice("Выберите месторождение или готовое своё здание", Cue.Blocked);
                }
                else if (RouteIssue(LocalOwner, _routeSource, site) is { } issue)
                    PresentNotice(issue, Cue.Blocked);
                else
                {
                    Order(_routeSource, site);
                    ShowOrderMarker(site.Position);
                    ClearTargetMode();
                }
                return;
            }
            _drag = pointer;
            _doubleSelect = mouse.DoubleClick;
        }
        if (mouse.ButtonIndex != MouseButton.Right || !mouse.Pressed) return;
        if (_routing || _placing != null) { ClearTargetMode(); return; }
        if (InspectedCaravan is { Origin:>=0 } cart && cart.Owner==LocalOwner)
        {
            Send("via",cart.Id,0,point);
            ShowOrderMarker(point);
            return;
        }
        if (InspectedCaravan is { Patrol:true } ship && ship.Owner==LocalOwner)
        {
            var target=HitCaravan(pointer);
            Send("steer",ship.Id,target is {Home:>=0} && target.Id!=ship.Id ? target.Id : 0,point);
            ShowOrderMarker(point);
            return;
        }
        if (_selected.Count == 0) return;
        if (HitCaravan(pointer) is { } caravan && IssueCaravanOrder(caravan)) return;
        if (_selected.Any(w => w.Job != UnitJob.Laborer && w.Health > 0))
        {
            if (_workers.Any(w => VisibleToLocal(w) && w.Owner != LocalOwner && Gap(w.Position, point) < 19))
            {
                Send("attack", 0, 0, point);
                ShowOrderMarker(point);
                return;
            }
        }
        // A remembered target is a destination for another look. Branching
        // on its live readiness would disclose a siege through the fog.
        if(site!=null && site.Owner!=LocalOwner && ExtractedGood(site.Type)<0 &&
            LocalKnowledge(site)==SiteKnowledge.Remembered)
        {
            Send("move",0,0,site.Position);
            ShowOrderMarker(site.Position);
            return;
        }
        if (site is { Ready:true } && ExtractedGood(site.Type)<0 &&
            (site.Owner != LocalOwner ? HasSoldiers : site.Wear > 0 && _selected.Any(w => w.Job == UnitJob.Laborer && (w.Amount == 0 || w.Cargo == 0))))
        {
            Send(site.Owner == LocalOwner ? "repair" : "siege", _sites.IndexOf(site),0,point);
            ShowOrderMarker(site.Position);
            return;
        }
        if (site == null || !_selected.Any(w => w.Job == UnitJob.Laborer))
        {
            Send("move", 0, 0, point);
            ShowOrderMarker(point);
            return;
        }
        if (site is { Type: SiteType.Warehouse, Ready: true } && site.Owner == LocalOwner && _selected.Any(w => w.Amount > 0))
        {
            Send("unload", _sites.IndexOf(site), 0, point);
            ShowOrderMarker(point);
            return;
        }
        var store = _sites.Where(s => s.Ready && s.Type == SiteType.Warehouse && s.Owner == LocalOwner)
            .MinBy(s => GapSquared(s.Position, site.Position));
        if (store == null && site.Owner == LocalOwner && site.Type == SiteType.Warehouse && !site.Ready)
        {
            var missing = ConstructionMaterials(site.Type).FirstOrDefault(c => site.Stock[c.Good] < c.Count);
            var deposit = _sites.Where(s => ExtractedGood(s.Type) == missing.Good && SiteIsOnMap(s) && !KnownDepleted(s))
                .MinBy(s => GapSquared(s.Position,site.Position));
            if (deposit != null) Order(deposit,site);
            else PresentNotice("Найдите сырьё для восстановления склада",Cue.Blocked);
            return;
        }
        if (store == null) return;
        if (ExtractedGood(site.Type) >= 0) Order(site, store);
        else if (!site.Ready) Order(store, site);
        else Send("move", 0, 0, point);
        ShowOrderMarker(point);
    }

    private void Order(Site source, Site destination)
    {
        Send("order", _sites.IndexOf(source), _sites.IndexOf(destination), Vector2.Zero);
    }

    public override void _Process(double delta)
    {
        if (IsAuthority && !_lobbyWaiting && (_frontMenu?.Visible != true || _peer != null) && (_peer != null || _lobbyPanel?.Visible != true))
        {
            _simulationClock += Math.Min(delta, 0.5);
            while (_simulationClock >= .1)
            {
                _simulationClock -= .1;
                Simulate(.1);
            }
        }
        SyncWorld(delta);
        UpdateSight(delta);
        if (_selectedSite is { } selected && (!SiteIsOnMap(selected) || KnownDepleted(selected))) _selectedSite = null;
        if (_routeSource is { } route && (!SiteIsOnMap(route) || KnownDepleted(route))) ClearTargetMode();
        UpdateCommands(delta);
        UpdateScene(delta);
        UpdateFog();
        UpdateFrontEnd();
        UpdateNotices(delta);
        UpdateJournal();
        UpdateCouncilUi(delta);
        QueueRedraw();
    }

    private void Simulate(double delta)
    {
        PrepareRoutes();
        TickCouncil(delta);
        if (_neighbors!=null) TickNeighbors(delta);
        // Apply upgrades before an attacker can act. Built defenses keep their
        // masonry even when a warehouse is destroyed.
        foreach (var tower in _sites)
            if (tower is { Type:SiteType.Watchtower, Ready:true, Tier:<3 })
                tower.Tier = Math.Max(tower.Tier,BaseStage(tower.Owner));
        _collectFighterStrikes=true;
        for (int index = 0; index < _workers.Count; index++)
        {
            var worker = _workers[index];
            if (worker.Health > 0 && !worker.Aboard)
            {
                var before=worker.Position;
                if (worker.Job == UnitJob.Laborer && DefendingBuilder(worker,delta))
                {
                    Separate(worker,before);
                    continue;
                }
                if (worker.Structure is { } target)
                {
                    if (worker.Job == UnitJob.Laborer) TickRepair(worker,target,delta);
                    else TickSiege(worker,target,delta);
                }
                else if (worker.Job == UnitJob.Laborer) TickWorker(worker, index, delta);
                else TickFighter(worker, delta);
                Separate(worker,before);
            }
        }
        _collectFighterStrikes=false;
        // A fighter killed in this step still lands the shot already fired.
        foreach(var strike in _fighterStrikes)
            if(strike.Defender.Health>0)
                Hurt(strike.Defender,strike.Damage,strike.Attacker.Owner,strike.Attacker);
        _fighterStrikes.Clear();
        var plantRates=PlantRates();
        foreach (var shop in _sites)
        {
            if (shop.Ready && shop.BoatLeft > 0)
            {
                shop.BoatLeft -= delta;
                if (shop.BoatLeft < .000001)
                {
                    shop.BoatLeft = 0;
                    shop.Boats++;
                    NotifyShipment(shop.Owner,"Верфь · баржа готова",Cue.Build);
                }
            }
            if (shop.Ready && shop.Type == SiteType.Watchtower) Defend(shop,delta);
            if (shop.Course != 0) { TickStudy(shop,delta); continue; }
            if (shop.UpgradeLeft > 0)
            {
                shop.UpgradeLeft -= delta;
                if (shop.UpgradeLeft <= .000001)
                {
                    shop.UpgradeLeft = 0;
                    var stage = StagesFor(shop.Type)[shop.Tier++];
                    NotifyShipment(shop.Owner,$"{stage.Name} · {stage.Benefit}",Cue.Build);
                }
                continue;
            }
            if (shop.Ready && shop.Recruits.Count > 0)
            {
                TickTraining(shop,delta);
                continue;
            }
            if (!shop.Ready || !Recipes.TryGetValue(shop.Type, out var recipe)) continue;
            recipe=ActiveRecipe(shop,recipe);
            if(!HasInputs(shop,recipe)) continue;
            var lot=ProductionLot(shop,recipe);
            if(shop.Progress==0 && CoalFiring.ContainsKey(shop.Type))
                shop.Filter=recipe.Input[1].Good;
            shop.Progress += delta * plantRates.GetValueOrDefault(shop.Owner, 1) * ShopSpeed(shop.Owner,shop.Type);
            if (shop.Progress + 0.000001 < lot.Seconds) continue;
            shop.Progress = 0;
            foreach (var input in recipe.Input) shop.Stock[input.Good] -= input.Count*lot.Units;
            shop.Stock[recipe.Output]+=lot.Units;
            if(_league!=null) _league[shop.Owner-1].Made[recipe.Output]+=lot.Units;
        }
        TickCaravans(delta);
    }

    private Vector2 WorkPoint(Site site, int index)
    {
        // Seating and recruitment order in other nations must not change
        // which side of the workplace this carrier walks to.
        int slot=index%30;
        if(index>=0 && index<_workers.Count)
        {
            var worker=_workers[index];
            if(worker.LocalSlot<0)
            {
                int local=0;
                for(int i=0;i<index;i++) if(_workers[i].Owner==worker.Owner) local++;
                worker.LocalSlot=local%30;
            }
            slot=worker.LocalSlot;
        }
        float radius = Math.Max(41,Footprint(site)+9) + slot / 10 * 11;
        float angle = Mathf.Tau * (slot % 10) / 10 + slot / 10 * .28f;
        var requested=Wrap(site.Position+Vector2.FromAngle(angle)*radius);
        var goal=Access(LargeWorld?requested:SafeGoal(requested,false));
        if(_surfaceMap!=_map || index<0 || index>=_workers.Count) return goal;
        int area=_areas[CellOf(Access(_workers[index].Position))];
        float reach=Math.Max(64,Footprint(site)+32);
        if(!_blocked[CellOf(goal)] && _areas[CellOf(goal)]==area && GapSquared(goal,site.Position)<=reach*reach) return goal;
        // A cliff, narrow alley or second construction can isolate just one
        // work slot. Use a different reachable edge without crossing the wall.
        int center=CellOf(site.Position),range=(int)Math.Ceiling(reach/Cell);
        float best=float.MaxValue;
        Vector2 candidate=goal;
        for(int dy=-range;dy<=range;dy++)
        for(int dx=-range;dx<=range;dx++)
        {
            int cell=CellIndex(center%_nx+dx,center/_nx+dy);
            if(_areas[cell]!=area || _blocked[cell]) continue;
            var point=CenterOf(cell);
            float score=GapSquared(point,requested);
            if(score>=best || GapSquared(point,site.Position)>reach*reach) continue;
            candidate=point;
            best=score;
        }
        return candidate;
    }

    private void TickWorker(Worker worker, int index, double delta)
    {
        if (worker.MoveTarget is { } target)
        {
            worker.Position = Travel(worker.Position, target, Units[worker.Job].Speed * (float)delta, worker.Owner);
            if (worker.Position == target || Gap(worker.Position,Access(target))<1)
            {
                worker.MoveTarget = null;
                worker.Status = worker.Amount > 0 ? "Груз в руках" : "Без приказа";
            }
            return;
        }
        if (worker.Source is not { } source || worker.Destination is not { } destination) return;
        bool Move(Vector2 target, Site? depot = null)
        {
            if (depot is {Type:SiteType.Warehouse} && !_blocked[CellOf(worker.Position)] &&
                GapSquared(worker.Position,depot.Position)<(WarehouseRadius+15)*(WarehouseRadius+15))
                return true;
            if (GapSquared(worker.Position,target)<225) return true;
            worker.Position = Travel(worker.Position, target, Units[worker.Job].Speed * (float)delta, worker.Owner);
            return GapSquared(worker.Position, target) < 225;
        }
        if (worker.Amount > 0)
        {
            worker.Status = $"Несёт {Goods[worker.Cargo].ToLowerInvariant()} ×{worker.Amount}";
            if (!Move(WorkPoint(destination, index),destination)) return;
            int accepted = Math.Min(Room(destination,worker.Cargo),worker.Amount);
            destination.Stock[worker.Cargo] += accepted;
            worker.Amount -= accepted;
            if (worker.Amount==0 && worker.Loot!=null && destination.Type==SiteType.Warehouse)
            {
                Transfer(destination,worker.Loot,1);
                worker.Loot=null;
            }
            if (worker.Amount == 0 && source == destination)
            {
                worker.Source = worker.Destination = null;
                worker.Status = "Груз доставлен";
            }
            else if (worker.Amount == 0) worker.Status = "Идёт за грузом";
            else worker.Status = "Получатель заполнен";
            return;
        }
        if (worker.Building && destination.Ready)
        {
            worker.Destination = null;
            worker.Status = "Стройка завершена";
            _alert = worker;
            return;
        }
        var materials = ConstructionMaterials(destination.Type);
        if (!destination.Ready && materials.All(i => destination.Stock[i.Good] >= i.Count))
        {
            LeaveMine(worker);
            worker.Status = "Строит";
            if (Move(WorkPoint(destination, index))) destination.Progress += delta * ConstructionRate(worker.Owner);
            if (destination.Progress < BuildingSeconds(destination.Type)) return;
            foreach (var input in materials) destination.Stock[input.Good] -= input.Count;
            destination.Ready = true;
            destination.Wear = 0;
            destination.Progress = 0;
            NotifyShipment(worker.Owner, $"{NameOf(destination.Type)}: строительство завершено", Cue.Build);
            return;
        }
        if (source.Type==SiteType.Forest && source.Remaining==0 && destination.Ready)
        {
            var next=AdjacentWoodland(source,worker,index);
            if(next==null)
            {
                ResetOrders(worker);
                worker.Status="Лес вырублен";
                _alert=worker;
                NotifyShipment(worker.Owner,worker.Status,Cue.Done);
                return;
            }
            worker.Source=source=next;
            worker.Work=0;
            worker.Status="Идёт к соседнему лесу";
        }
        int extracted = ExtractedGood(source.Type);
        bool gather = extracted >= 0;
        var approach = IsMine(source.Type) ? MineStand(source, worker, 1) : WorkPoint(source,index);
        if(source.Type==SiteType.Forest && source.Remaining>0 && _surfaceMap==_map &&
            (Gap(approach,source.Position)>66 || _areas[CellOf(approach)]!=_areas[CellOf(Access(worker.Position))]))
        {
            worker.Status="Нет подхода · прорубите путь с опушки";
            _alert=worker;
            worker.Source=worker.Destination=null;
            return;
        }
        bool mine = IsMine(source.Type);
        if (mine)
        {
            // Take a ticket on arrival, never when a distant order is issued.
            if (!source.Miners.Contains(worker) && Gap(worker.Position,source.Position)>64 && !Move(approach, source)) return;
        }
        else if (!Move(approach, source)) return;
        var demand = RouteDemand(source, destination);
        var outstanding = demand.Where(i => destination.Stock[i.Good] + Incoming(i.Good) < i.Count).ToArray();
        if (outstanding.Length == 0)
        {
            LeaveMine(worker);
            if (gather && !destination.Ready && destination.Type == SiteType.Warehouse &&
                !_sites.Any(s => s.Owner == worker.Owner && s.Ready && s.Type == SiteType.Warehouse))
            {
                var next = materials.Where(c => destination.Stock[c.Good]+Incoming(c.Good)<c.Count)
                    .SelectMany(c => _sites.Where(s => ExtractedGood(s.Type)==c.Good && s.Remaining>0 &&
                        SiteIntel(worker.Owner,_sites.IndexOf(s)) != null))
                    .MinBy(s => GapSquared(s.Position,destination.Position));
                if (next != null)
                {
                    worker.Source = next;
                    worker.Work = 0;
                    worker.Status = "За материалами";
                    return;
                }
            }
            worker.Status = demand.Any(i => destination.Stock[i.Good] < i.Count)
                ? "Материалы уже в пути" : destination.Type == SiteType.Warehouse ? "Получатель заполнен" : "Буфер материалов заполнен";
            return;
        }
        var selected = outstanding.FirstOrDefault(i => gather || FreeStock(source,i.Good) > 0, outstanding[0]);
        int resource = selected.Good;
        int available = gather ? source.Remaining : FreeStock(source,resource);
        if (available == 0)
        {
            string status = gather ? "Добыча завершена" : $"Не хватает: {Goods[resource].ToLowerInvariant()}";
            if (worker.Status != status)
                NotifyShipment(worker.Owner, status, gather ? Cue.Done : Cue.Blocked);
            worker.Status = status;
            _alert = worker;
            if (gather)
            {
                LeaveMine(worker);
                worker.Destination = null;
            }
            return;
        }
        if (mine && !EnterMine(source, worker, delta)) return;
        int needed = selected.Count - destination.Stock[resource] - Incoming(resource);
        worker.Status = gather ? "Добывает" : "Загружает";
        worker.Work += delta;
        double workTime = gather ? GatherSeconds(source,worker.Owner) : .35;
        if (worker.Work + .000001 < workTime) return;
        if (mine) LeaveMine(worker);
        worker.Work = 0;
        worker.Amount = Math.Min(gather ? 1 : HaulLimit(worker.Owner), Math.Min(needed, available));
        worker.Cargo = resource;
        worker.Status = $"Несёт {Goods[resource].ToLowerInvariant()} ×{worker.Amount}";
        if (gather)
        {
            source.Remaining-=worker.Amount;
            if(_league!=null) _league[worker.Owner-1].Mined[resource]+=worker.Amount;
        }
        else source.Stock[resource] -= worker.Amount;

        int Incoming(int kind) => _workers.Where(w => w.Destination == destination && w.Cargo == kind).Sum(w => w.Amount);
    }


    public override void _Draw()
    {
        if (_worldView == null) return;
        if (!_hud.Visible) return;
        DrawGuidance();
        var mouse = Mouse;
        var hovered = SiteUnder(mouse,GetLocalMousePosition());
        if (hovered != null)
        {
            string stock = LocalKnowledge(hovered) == SiteKnowledge.Remembered ? "Данные разведки"
                : ExtractedGood(hovered.Type) >= 0 ? $"Осталось: {hovered.Remaining}"
                : hovered.Owner != LocalOwner ? "Чужая постройка"
                : StockSummary(hovered);
            var p = ScreenAt(hovered.Position) + new Vector2(18, -64);
            p = p.Clamp(new Vector2(12, 100), new Vector2(Math.Max(12, Size.X - 245), Math.Max(100, Size.Y - 62)));
            DrawRect(new Rect2(p, new Vector2(230, 53)), new Color("#1d302c"));
            DrawString(ThemeDB.FallbackFont, p + new Vector2(10, 20), hovered.Type==SiteType.Forest?"Лес · ПКМ рубить":NameOf(hovered.Type), fontSize: 16);
            DrawString(ThemeDB.FallbackFont, p + new Vector2(10, 41), stock, width: 215, fontSize: 13);
        }
        DrawPawnFeedback();
        DrawConvoyFeedback();
        if (_drag is { } start)
        {
            var rect = new Rect2(start, GetLocalMousePosition() - start).Abs();
            DrawRect(rect, new Color(0.91f, .83f, .49f, .12f));
            DrawRect(rect, new Color("#f7d781"), false, 1.5f);
        }
        DrawOrderFeedback();
        DrawTactics();
        DrawMiniMap();
        DrawTutorialMarker();
    }
}
