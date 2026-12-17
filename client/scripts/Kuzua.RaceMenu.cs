using Godot;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace IH.Client;

public partial class Kuzua
{
    private const string LocalGame = "user://kuzua-local.json";
    private bool _localStarted;
    private Button _playLocal = null!, _continueGame = null!, _saveLocal = null!, _loadLocal = null!;
    private Label _menuNote = null!;
    private Control? _raceScreen;
    private Race _chosenRace;
    private bool _chosenCouncil;
    private OptionButton _modePicker = null!;
    private MapKind _chosenMap = MapKind.Atlas;
    private readonly Button[] _raceCards = new Button[Peoples.Length];
    private readonly Label[] _raceMarks = new Label[Peoples.Length];
    private Button _startLocal = null!;

    private void LocalMenu(VBoxContainer menu)
    {
        _continueGame = Ui.Btn("Продолжить", () => StartPlaying(_peer!=null),size:18,variation:"Primary");
        _playLocal = Ui.Btn("Локальная игра", ChoosePeople, size:18,variation:"Primary");
        _saveLocal = Ui.Btn("Сохранить игру", () => {
            SaveParty(LocalGame);
            RefreshLocalMenu();
            _menuNote.Text = _network.Text;
            _menuNote.Show();
        }, size: 16);
        _loadLocal = Ui.Btn("Загрузить сохранение", () => ReplaceLocal(() =>
        {
            try
            {
                var saved = ReadParty(LocalGame);
                LeaveTutorial();
                RestoreParty(saved);
                _chosenRace = RaceOf(1);
                _chosenMap = _map;
                _chosenCouncil = _neighbors!=null;
                _localStarted = true;
                StartPlaying(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                _menuNote.Text = "Не удалось загрузить игру. " + error.Message;
                _menuNote.Show();
            }
        }), size:16);
        _menuNote = Ui.Wrap("",320,14,Ui.Gold);
        foreach (var control in new Control[]{ _continueGame, _playLocal, _saveLocal, _loadLocal, _menuNote })
            menu.AddChild(control);
        RefreshLocalMenu();
    }

    private void RefreshLocalMenu()
    {
        _menuNote.Hide();
        _continueGame.Visible = _localStarted || _practiceBefore != null || _peer != null;
        _continueGame.Text = _practiceBefore != null ? "Продолжить обучение" : _peer != null ? "Вернуться в матч" : "Продолжить";
        _playLocal.Visible = _peer == null;
        _playLocal.Text = _localStarted ? "Новая локальная игра" : "Локальная игра";
        _saveLocal.Visible = _peer==null && _localStarted && _practiceBefore == null;
        _loadLocal.Visible = _peer==null && File.Exists(ProjectSettings.GlobalizePath(LocalGame));
    }

    private void ReplaceLocal(Action begin)
    {
        if (!_localStarted) { begin(); return; }
        var confirm = new ConfirmationDialog {
            Title = "Сменить партию?", DialogText = "Несохранённый прогресс текущей партии будет потерян.",
            OkButtonText = "Продолжить", CancelButtonText = "Назад"
        };
        confirm.Confirmed += () => { confirm.QueueFree(); begin(); };
        confirm.Canceled += confirm.QueueFree;
        AddChild(confirm);
        confirm.PopupCentered();
    }

    private void ChoosePeople()
    {
        if (_peer!=null || _raceScreen!=null || _frontMenu==null) return;
        _frontMenu.Show();
        _hud.Hide();
        var curtain = new ColorRect {Color=Paint("#10231f")};
        _raceScreen = curtain;
        _frontMenu.AddChild(curtain);
        curtain.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        curtain.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var map = new OptionButton { CustomMinimumSize = new Vector2(220,39) };
        foreach (var kind in Enum.GetValues<MapKind>()) map.AddItem(MapName(kind),(int)kind);
        map.Select((int)_chosenMap);
        var atlas = Ui.Lbl(MapTradeHint(_chosenMap),14,Ui.Dim);
        map.ItemSelected += id => {
            _chosenMap = (MapKind)map.GetItemId((int)id);
            atlas.Text = MapTradeHint(_chosenMap);
        };
        _startLocal = Ui.Btn("",()=>ReplaceLocal(StartLocalGame),size:17,variation:"Primary");
        _startLocal.FocusMode = FocusModeEnum.All;
        _startLocal.CustomMinimumSize = new Vector2(246,44);
        _modePicker = new OptionButton { CustomMinimumSize = new Vector2(222,39) };
        _modePicker.AddItem("Свободная игра");
        _modePicker.AddItem("Совет пяти");
        void SetMode(bool council)
        {
            _chosenCouncil=council;
            _modePicker.Select(council?1:0);
            map.Disabled=council;
            map.Select((int)(council?MapKind.Atlas:_chosenMap));
            atlas.Text=council ? "Четыре соседа строят и торгуют. Первым развейте склад до столицы и наладьте пути с тремя державами." :
                MapTradeHint(_chosenMap);
        }
        _modePicker.ItemSelected+=index=>SetMode(index==1);
        SetMode(_chosenCouncil);
        var heading = Ui.H(12,Ui.Lbl("Выберите расу",31,Ui.Gold,true),Ui.Spacer(),Ui.Lbl("Режим",15,Ui.Dim),
            _modePicker,Ui.Lbl("Карта",15,Ui.Dim),map);
        var cards = Ui.H(14);
        var actions = Ui.H(10,Ui.Btn("Назад",CloseRaceMenu,size:16),Ui.Spacer(),_startLocal);
        var layout = Ui.V(18,heading,cards,atlas,actions);
        center.AddChild(layout);
        for(int i=0;i<Peoples.Length;i++)
        {
            Race id=(Race)i;
            var spec = Peoples[i];
            var accent = Paint(spec.Accent);
            var card = Ui.Btn("",()=>SelectPeople(id));
            card.FocusMode = FocusModeEnum.All;
            card.CustomMinimumSize = new Vector2(289,368);
            card.AddThemeStyleboxOverride("hover", Ui.Box(Paint("#29433c"),accent,12,0,0,2));
            card.AddThemeStyleboxOverride("pressed", Ui.Box(Paint("#334e42"),accent,12,0,0,2));
            card.AddThemeStyleboxOverride("focus", Ui.Box(Colors.Transparent,new Color(accent,.8f),12,0,0,1));
            _raceCards[i] = card;
            cards.AddChild(card);
            var mark = Ui.Lbl("",13,accent,true);
            _raceMarks[i] = mark;
            var portrait = FolkPortrait(card,id);
            var name = Ui.H(8,Ui.Lbl(spec.Name,23,accent,true),Ui.Spacer(),mark);
            var passive = Ui.Wrap(spec.Passive,245,15);
            var details = Ui.Wrap(spec.Effect,245,14,Paint("#c2d1c8"));
            var body = Ui.V(8,name,portrait,passive,new HSeparator(),Ui.Lbl(spec.BuildingName,17,accent,true),details);
            card.AddChild(body);
            body.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect,margin:17);
            body.MouseFilter = MouseFilterEnum.Ignore;
            foreach(var child in body.FindChildren("*","Control",true,false).OfType<Control>()) child.MouseFilter=MouseFilterEnum.Ignore;
        }
        SelectPeople(_chosenRace);
        _raceCards[(int)_chosenRace].GrabFocus();
    }

    private TextureRect FolkPortrait(Button card,Race id)
    {
        var view = new SubViewport { OwnWorld3D=true, TransparentBg=true, Size=new Vector2I(610,320),
            Msaa3D=Viewport.Msaa.Msaa4X, RenderTargetUpdateMode=SubViewport.UpdateMode.Once };
        card.AddChild(view);
        view.AddChild(new WorldEnvironment {Environment=new Godot.Environment {
            AmbientLightSource=Godot.Environment.AmbientSource.Color, AmbientLightColor=Paint("#c9d9ec"),
            AmbientLightEnergy=.30f, BackgroundMode=Godot.Environment.BGMode.ClearColor
        }});
        var character = SpawnPawn(new Worker(Vector2.Zero) {Owner=1},id);
        character.Root.Reparent(view,false);
        character.Root.Scale = Vector3.One*3.45f;
        character.Root.Position = new(-1.02f,.03f,.53f);
        character.Root.RotationDegrees = new(0,21,0);
        var yard = new MeshBuilder();
        var grass = Paint(id==Race.Orcs?"#917952":id==Race.Elves?"#539161":"#a89456");
        yard.Column(new(0,-.21f,0),1.48f,.23f,grass.Darkened(.25f),12,1.62f);
        yard.Column(new(0,.02f,0),1.62f,.07f,grass,12);
        for (int i=0;i<8;i++)
            yard.Gem(new(Mathf.Sin(i*2.13f)*1.33f,.12f,Mathf.Cos(i*2.13f)*1.31f),.11f,
                grass.Lightened(.23f),.74f,6);
        yard.Xf = new Transform3D(new Basis(Vector3.Up,-.34f).Scaled(Vector3.One*(id==Race.Elves?.85f:1.03f)),new(.46f,.16f,-.32f));
        DrawIndustry(yard,new Site(Peoples[(int)id].Landmark,Vector2.Zero) {Owner=1});
        view.AddChild(new MeshInstance3D {Mesh=yard.Commit(),MaterialOverride=TerrainMaterial});
        var camera = new Camera3D {Current=true,Projection=Camera3D.ProjectionType.Orthogonal,Size=2.64f};
        view.AddChild(camera);
        camera.Position = new(.1f,3.1f,6);
        camera.LookAt(new(-.1f,.88f,0));
        view.AddChild(new DirectionalLight3D { RotationDegrees=new(-54,27,0),LightEnergy=1.21f });
        view.AddChild(new DirectionalLight3D { RotationDegrees=new(-26,-130,0),LightEnergy=.65f });
        return new TextureRect {Texture=view.GetTexture(),CustomMinimumSize=new(0,140),
            ExpandMode=TextureRect.ExpandModeEnum.IgnoreSize,StretchMode=TextureRect.StretchModeEnum.KeepAspectCentered};
    }

    private void SelectPeople(Race race)
    {
        _chosenRace=race;
        for(int i=0;i<Peoples.Length;i++)
        {
            var accent=Paint(Peoples[i].Accent);
            bool chosen=i==(int)race;
            _raceMarks[i].Text=chosen?"ВЫБРАНО":"";
            _raceCards[i].AddThemeStyleboxOverride("normal",
                Ui.Box(Paint(chosen?"#243e37":"#192f2c"),chosen?accent:Paint("#39514a"),12,0,0,chosen?2:1));
        }
        _startLocal.Text = "Начать  ·  " + Peoples[(int)race].Name;
    }

    private void CloseRaceMenu()
    {
        _raceScreen?.QueueFree();
        _raceScreen = null;
        Array.Clear(_raceCards);
        Array.Clear(_raceMarks);
    }

    private void StartLocalGame()
    {
        if (_peer != null) return;
        LeaveTutorial();
        RestoreParty(_freshWorld);
        ChooseMap(_chosenCouncil?MapKind.Atlas:_chosenMap);
        _races[0] = _chosenRace;
        if(_chosenCouncil) StartNeighbors();
        _groups.Clear();
        _localStarted = true;
        _simulationClock = 0;
        _orbit = 0;
        _focus = _warehouse.Position;
        CloseRaceMenu();
        StartPlaying(false);
        UpdateSight(.1);
        NotifyShipment(1,_chosenCouncil ? "Совет пяти · цель — столица и три торговых пути. Начните с рынка и лесопилки." :
            $"{PeopleOf(1).Name} · {PeopleOf(1).Passive}",Cue.None);
    }
}
