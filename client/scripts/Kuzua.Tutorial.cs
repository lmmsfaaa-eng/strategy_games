using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private enum TutorialStep { Off, Select, Quarry, Build, Supply, Collect, Kiln, Charcoal, Barracks, Recruit, Scout, Finished }
    private TutorialStep _lesson;
    private SavedGame? _practiceBefore;
    private bool _lessonDismissed;
    private PanelContainer _tutorialCard = null!;
    private Label _tutorialTitle = null!, _tutorialDetail = null!;
    private Button _tutorialFocus = null!, _tutorialBook = null!;
    private static readonly Vector2 ScoutDestination = new(710, 538);

    private void SetupTutorialCard()
    {
        _tutorialTitle = Ui.Lbl("", 17, Ui.Gold, true);
        _tutorialDetail = Ui.Wrap("", 309, 14);
        _tutorialFocus = Ui.Btn("Показать на карте", () =>
        {
            if (TutorialTarget() is { } point) _focus = point;
        });
        _tutorialBook = Ui.Btn("Показать рецепты", OpenProductionBook);
        var dismiss = Ui.Btn("Скрыть", () =>
        {
            _lessonDismissed = true;
            _tutorialCard.Hide();
        }, variation: "Flat");
        _tutorialCard = Ui.Card(Ui.V(8, _tutorialTitle, _tutorialDetail, Ui.H(6, _tutorialFocus, _tutorialBook, dismiss)), 13,
            new Color("#202d2b"), new Color("#526559"));
        _tutorialCard.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight);
        _tutorialCard.OffsetLeft = -349;
        _tutorialCard.OffsetRight = -18;
        _tutorialCard.OffsetTop = 87;
        _tutorialCard.OffsetBottom = 244;
        _tutorialCard.Hide();
        AddChild(_tutorialCard);
    }

    private void BeginTutorial()
    {
        if (_peer != null)
        {
            _network.Text = "Обучение доступно из главного меню после выхода из сетевой игры";
            StartPlaying(true);
            return;
        }
        if (_practiceBefore == null)
        {
            _practiceBefore = CaptureParty();
            RestoreParty(_freshWorld);
            _lesson = TutorialStep.Select;
        }
        _lessonDismissed = false;
        StartPlaying(false);
        UpdateTutorial();
    }

    private void LeaveTutorial()
    {
        if (_practiceBefore == null) return;
        var original = _practiceBefore;
        _practiceBefore = null;
        _lesson = TutorialStep.Off;
        _lessonDismissed = false;
        _tutorialCard.Hide();
        RestoreParty(original);
    }

    private void UpdateTutorial()
    {
        AdvanceTutorial();
        _tutorialCard.Visible = !_lessonDismissed && _lesson != TutorialStep.Off && _hud.Visible;
        if (!_tutorialCard.Visible) return;
        var (title, text) = _lesson switch
        {
            TutorialStep.Select => ("Рабочие", "Щёлкни по рабочему рядом со складом или выдели нескольких рамкой."),
            TutorialStep.Quarry => ("Камень", "Нажми ПКМ по каменоломне. Рабочий будет добывать камень и носить его на склад."),
            TutorialStep.Build => ("Лесопилка", "Выдели свободного рабочего. Выбери «Строительство → Лесопилка» и поставь её на свободном месте. Рабочий сам принесёт материалы."),
            TutorialStep.Supply => ("Лес → лесопилка", "Выдели свободного рабочего и нажми «Маршрут». Щёлкни ЛКМ по лесу, затем по лесопилке. Рабочий понесёт брёвна прямо в цех."),
            TutorialStep.Collect => ("Лесопилка → склад", "Другому рабочему задай маршрут от лесопилки до склада. Для следующей постройки нужно 4 доски."),
            TutorialStep.Kiln => ("Углевыжигательная печь", "Построй печь свободным рабочим. Для неё нужно 4 доски и 5 камня. Оставь действующие маршруты работать."),
            TutorialStep.Charcoal => ("Древесный уголь", "Свободному рабочему задай маршрут из леса в печь. Дождись первого древесного угля. Он нужен плавильне для выпуска стали."),
            TutorialStep.Barracks => ("Казармы", "Выбери свободного строителя. Накопи 4 доски и 5 камня, затем поставь казармы через «Строительство»."),
            TutorialStep.Recruit => ("Разведчик", "Назначь маршрут от лесопилки в казармы. Когда там будет 3 доски, выбери казармы → «Набор отрядов» → «Разведчик». Закрой окно клавишей Esc."),
            TutorialStep.Scout => ("Разведка", "Выдели разведчика и нажми ПКМ в отмеченной области. Он открывает больше местности, чем строитель."),
            _ => ("Обучение пройдено", "Ты запустил два производства и отправил разведчика. Открой «Цепочки», чтобы посмотреть путь к стали и первой бронемашине.")
        };
        _tutorialTitle.Text = _lesson == TutorialStep.Finished ? title : $"{(int)_lesson}/10 · {title}";
        _tutorialDetail.Text = text;
        _tutorialFocus.Visible = TutorialTarget() != null;
        _tutorialBook.Visible = _lesson == TutorialStep.Finished;
    }

    private Site? TrainingSite(SiteType type) => _sites.FirstOrDefault(site => site.Owner == LocalOwner && site.Type == type);

    private Vector2? TutorialTarget() => _lesson switch
    {
        TutorialStep.Select => _workers.FirstOrDefault(IsOwnLaborer)?.Position,
        TutorialStep.Quarry => _sites.FirstOrDefault(site => site.Type == SiteType.Quarry)?.Position,
        TutorialStep.Supply => _routeSource == null ? _sites.FirstOrDefault(site => site.Type == SiteType.Forest)?.Position : TrainingSite(SiteType.Workshop)?.Position,
        TutorialStep.Collect => _routeSource == null ? TrainingSite(SiteType.Workshop)?.Position : _warehouse.Position,
        TutorialStep.Charcoal => _routeSource == null ? _sites.FirstOrDefault(site => site.Type == SiteType.Forest)?.Position : TrainingSite(SiteType.Kiln)?.Position,
        TutorialStep.Recruit => TrainingSite(SiteType.Barracks)?.Position,
        TutorialStep.Scout => ScoutDestination,
        _ => null
    };

    private void DrawTutorialMarker()
    {
        if (!_tutorialCard.Visible || TutorialTarget() is not { } target) return;
        var center = ScreenAt(target);
        if (!new Rect2(new Vector2(12, 53), Size - new Vector2(24, 101)).HasPoint(center)) return;
        var tint = new Color("#efce82");
        float radius = _lesson is TutorialStep.Select or TutorialStep.Scout ? 18 : 28;
        DrawArc(center, radius, 0, Mathf.Tau, 32, tint, 1.6f, true);
        var pointer = center - new Vector2(0, radius + 15);
        DrawColoredPolygon(new[] { pointer + new Vector2(-7, -4), pointer + new Vector2(7, -4), pointer + new Vector2(0, 6) }, tint);
    }

    private void AdvanceTutorial()
    {
        _lesson = _lesson switch
        {
            TutorialStep.Select when _selected.Any(IsOwnLaborer) => TutorialStep.Quarry,
            TutorialStep.Quarry when _warehouse.Stock[(int)GoodsId.Stone] >= 6 => TutorialStep.Build,
            TutorialStep.Build when TrainingSite(SiteType.Workshop) is { Ready: true } => TutorialStep.Supply,
            TutorialStep.Supply when TrainingSite(SiteType.Workshop)?.Stock[(int)GoodsId.Boards] > 0 => TutorialStep.Collect,
            TutorialStep.Collect when _warehouse.Stock[(int)GoodsId.Boards] >= 4 => TutorialStep.Kiln,
            TutorialStep.Kiln when TrainingSite(SiteType.Kiln) is { Ready: true } => TutorialStep.Charcoal,
            TutorialStep.Charcoal when TrainingSite(SiteType.Kiln)?.Stock[(int)GoodsId.Charcoal] > 0 => TutorialStep.Barracks,
            TutorialStep.Barracks when TrainingSite(SiteType.Barracks) is { Ready: true } => TutorialStep.Recruit,
            TutorialStep.Recruit when _workers.Any(w => w.Owner == LocalOwner && w.Job == UnitJob.Scout) => TutorialStep.Scout,
            TutorialStep.Scout when _workers.Any(w => w.Owner == LocalOwner && w.Job == UnitJob.Scout &&
                w.Position.DistanceSquaredTo(ScoutDestination) < 37 * 37) => TutorialStep.Finished,
            _ => _lesson
        };
    }

    private void VerifyTutorial()
    {
        // A progressed local game must survive visiting and leaving the practice map.
        _warehouse.Stock[(int)GoodsId.Iron] = 7;
        var originalPosition = _workers[0].Position + Vector2.Right * 41;
        _workers[0].Position = originalPosition;
        BeginTutorial();
        try
        {
            if (_warehouse.Stock[(int)GoodsId.Iron] != 0) throw new InvalidOperationException("tutorial inherited local stock");
            Pick(_workers[0]);
            Expect(TutorialStep.Quarry);
            var stone = _sites.First(site => site.Type == SiteType.Quarry);
            Click(stone.Position, MouseButton.Right);
            Until(TutorialStep.Build);
            Build(SiteType.Workshop, new Vector2(635, 365), _workers[1]);
            Until(TutorialStep.Supply);
            var sawmill = TrainingSite(SiteType.Workshop)!;
            var forest = _sites.First(site => site.Type == SiteType.Forest);
            SetRoute(_workers[2], forest, sawmill);
            Until(TutorialStep.Collect);
            SetRoute(_workers[3], sawmill, _warehouse);
            Until(TutorialStep.Kiln);
            Build(SiteType.Kiln, new Vector2(505, 235), _workers[4]);
            Until(TutorialStep.Charcoal);
            SetRoute(_workers[5], forest, TrainingSite(SiteType.Kiln)!);
            Until(TutorialStep.Barracks);
            var buildSpot = Enumerable.Range(0,36)
                .Select(i=>_warehouse.Position+Vector2.FromAngle(i*Mathf.Tau/36)*145)
                .First(p=>PlacementIssue(p)==null && !_workers.Any(w=>Gap(p,w.Position)<25));
            Build(SiteType.Barracks,buildSpot,_workers[1]);
            Until(TutorialStep.Recruit);
            var camp = TrainingSite(SiteType.Barracks)!;
            SetRoute(_workers[3],sawmill,camp);
            for (int i=0; i<1600 && camp.Stock[(int)GoodsId.Boards]<3; i++) Simulate(.1);
            Click(camp.Position,MouseButton.Left);
            UpdateCommands(0);
            ChooseMenu(_enlistMenu, (int)UnitJob.Scout);
            if (_catalog == null || camp.Recruits.Count != 1) throw new InvalidOperationException("missing queue");
            CloseCatalog();
            Until(TutorialStep.Scout);
            var scout = _workers.Single(w => w.Job == UnitJob.Scout);
            Pick(scout);
            Click(ScoutDestination, MouseButton.Right);
            Until(TutorialStep.Finished);
            bool captured = OS.GetCmdlineUserArgs().Contains("--capture-tutorial");
            GD.Print("Tutorial: all ten lessons passed through the command UI");
            LeaveTutorial();
            bool restored = _warehouse.Stock[(int)GoodsId.Iron] == 7 && _workers[0].Position == originalPosition && _sites.Count == InitialSites;
            if (!restored) throw new InvalidOperationException("local game was not restored");
            GD.Print("Tutorial: previous local game restored");
            if (captured)
            {
                BeginTutorial();
                Pick(_workers[0]);
                _focus = _warehouse.Position.Lerp(stone.Position, .52f);
                GetTree().CreateTimer(1.25).Timeout += () => CaptureScreen("Kuzua-tutorial.png");
            }
            else QuitWithAudio();
        }
        catch (InvalidOperationException error)
        {
            GD.PrintErr($"Tutorial UI: {error.Message}");
            QuitWithAudio(1);
        }

        void Expect(TutorialStep expected)
        {
            if (_lesson != expected)
                throw new InvalidOperationException($"expected {expected}, got {_lesson} · {string.Join(", ", _workers.Select(w => w.Status+" "+w.Position))}");
        }

        void Until(TutorialStep expected)
        {
            for (int i = 0; i < 1200 && _lesson != expected; i++)
            {
                Simulate(.1);
                AdvanceTutorial();
            }
            Expect(expected);
        }

        void Build(SiteType type, Vector2 location, Worker worker)
        {
            Pick(worker);
            ChooseMenu(_constructionMenu, (int)type);
            Click(location, MouseButton.Left);
            if (TrainingSite(type) == null) throw new InvalidOperationException($"could not place {type}: {PlacementIssue(location)}");
        }

        void SetRoute(Worker worker, Site source, Site destination)
        {
            Pick(worker);
            _routeOrder.EmitSignal(Button.SignalName.Pressed);
            Click(source.Position, MouseButton.Left);
            Click(destination.Position, MouseButton.Left);
        }

        void Pick(Worker worker)
        {
            _focus = worker.Position;
            UpdateScene(0);
            ClickScreen(UnitScreenAt(worker), MouseButton.Left);
            UpdateTutorial();
            if (!_selected.Contains(worker)) throw new InvalidOperationException($"could not select {worker.Job}");
        }

        void Click(Vector2 point, MouseButton button)
        {
            _focus = point;
            UpdateScene(0);
            ClickScreen(ScreenAt(point), button);
        }

        void ClickScreen(Vector2 point, MouseButton button)
        {
            foreach (bool pressed in new[] { true, false })
                GetViewport().PushInput(new InputEventMouseButton { Position = point, ButtonIndex = button, Pressed = pressed }, true);
        }

        void ChooseMenu(Button menu, int item)
        {
            menu.EmitSignal(Button.SignalName.Pressed);
            if (!_choices.TryGetValue(item,out var card) || card.Disabled) throw new InvalidOperationException("card unavailable");
            card.EmitSignal(Button.SignalName.Pressed);
        }
    }
}
