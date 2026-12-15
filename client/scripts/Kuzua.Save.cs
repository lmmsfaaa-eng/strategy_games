using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private sealed record Point(float X, float Y)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public Vector2 Vector => new(X, Y);
        public static Point From(Vector2 position) => new(position.X, position.Y);
    }
    private sealed record SavedSite(SiteType Type, Point Position, long Owner, bool Ready, int[] Stock,
        int Remaining, double Progress, Point? Rally = null, UnitJob[]? Recruits = null, double TrainingTime = 0, int Tier = 1, double UpgradeLeft = 0, int Studies = 0, int Course = 0, double StudyLeft = 0, int Wear = 0, double Reload = 0, int Filter = 2, int Boats = 0, double BoatLeft = 0,int Yard=0,bool Open=false);
    private sealed record SavedWorker(Point Position, long Owner, UnitJob Job, int Health, int Cargo, int Amount,
        int Source, int Destination, bool Building, double Work, Point? Move, int Enemy, int Escort,
        double Cooldown, string Status, Stance Stance = Stance.Normal, Point? ReturnPoint = null, int Structure = -1,int[]? Loot=null);
    private sealed record Raid(int Worker, int Shipment);
    private sealed record SavedSurvey(long Owner, byte[] Area, Dictionary<int, MapSite> Sites);
    private sealed record SavedGame(int Version, MapKind Map, SavedSite[] Sites, SavedWorker[] Workers,
        Shipment[] Shipments, Raid[] Raiders, Dictionary<string, long> Seats, SavedSurvey[]? Survey = null, Dictionary<long,Dictionary<int,Industry>>? Industry=null,Offer[]? Offers=null);
    private const string SaveLocation = "user://party.json";
    private readonly Dictionary<string, long> _seatOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<long, long> _connectedSeats = new();
    private long _clientSeat;

    private void AddSaveControls(HBoxContainer row)
    {
        var save = new Button { Text = "Сохранить" };
        row.AddChild(save);
        save.Pressed += () => SaveParty();
    }

    private static string SeatToken()
    {
        string? argument = OS.GetCmdlineUserArgs().FirstOrDefault(value => value.StartsWith("--kuzua-seat=", StringComparison.Ordinal));
        if (argument != null) return argument[13..];
        var path = ProjectSettings.GlobalizePath("user://seat.key");
        if (File.Exists(path)) return File.ReadAllText(path).Trim();
        var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        File.WriteAllText(path, token);
        return token;
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClaimSeat(string token, string name, string version)
    {
        if (!Multiplayer.IsServer()) return;
        long peer = Multiplayer.GetRemoteSenderId();
        if (_connectedSeats.ContainsKey(peer)) return;
        if (!string.Equals(version, BuildVersion, StringComparison.Ordinal))
        {
            RejectLobbyPeer(peer, $"Для этой партии нужна версия Kuzua {BuildVersion}");
            return;
        }
        if (token.Length < 16 || token.Length > 128) { _peer?.DisconnectPeer((int)peer); return; }
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        if (!_seatOwners.TryGetValue(key, out long seat))
        {
            if (_seatOwners.Count >= Starts.Length || (_managedParty && (!_lobbyWaiting || _lobbyResuming)))
            {
                RejectLobbyPeer(peer, "В этой партии нет свободного места для нового игрока");
                return;
            }
            seat = Enumerable.Range(2, Starts.Length).First(id => !_seatOwners.ContainsValue(id));
            if (!_managedParty) AddBase(seat);
            _seatOwners.Add(key, seat);
        }
        if (_connectedSeats.ContainsValue(seat)) { _peer?.DisconnectPeer((int)peer); return; }
        _connectedSeats.Add(peer, seat);
        if (_managedParty) RegisterLobbyGuest(seat, name);
        _network.Text = $"В партии: {_connectedSeats.Count + 1}/6";
        RpcId(peer, nameof(ShipmentNotice), $"Подключено · место {seat}", (int)Cue.None);
    }

    private static int ReferenceIndex<T>(List<T> list, T? value) where T : class =>
        value == null ? -1 : list.FindIndex(item => ReferenceEquals(item, value));

    private SavedGame CaptureParty() => new(1, _map,
        _sites.Select(s => new SavedSite(s.Type, Point.From(s.Position), s.Owner, s.Ready,
            (int[])s.Stock.Clone(), s.Remaining, s.Progress,s.Rally is { } rally ? Point.From(rally) : null, s.Recruits.ToArray(), s.TrainingTime, s.Tier, s.UpgradeLeft, s.Studies, s.Course, s.StudyLeft, s.Wear, s.Reload, s.Filter, s.Boats, s.BoatLeft,s.Yard,s.Open)).ToArray(),
        _workers.Select(w => new SavedWorker(Point.From(w.Position), w.Owner, w.Job, w.Health, w.Cargo, w.Amount,
            ReferenceIndex(_sites, w.Source), ReferenceIndex(_sites, w.Destination), w.Building, w.Work,
            w.MoveTarget is { } move ? Point.From(move) : null, ReferenceIndex(_workers, w.Enemy),
            ReferenceIndex(_shipments, w.Escort), w.AttackCooldown, w.Status,w.Stance,w.ReturnPoint is { } back ? Point.From(back) : null,ReferenceIndex(_sites,w.Structure),w.Loot)).ToArray(),
        _shipments.ToArray(), _raidTargets.Select(r => new Raid(ReferenceIndex(_workers, r.Worker),
            ReferenceIndex(_shipments, r.Target))).Where(r => r.Worker >= 0 && r.Shipment >= 0).ToArray(),
        new Dictionary<string, long>(_seatOwners, StringComparer.Ordinal),
        _surveys.OrderBy(pair => pair.Key).Select(pair => new SavedSurvey(pair.Key,
            pair.Value.Area.Select(value => value == 255 ? (byte)128 : value).ToArray(),
            new Dictionary<int, MapSite>(pair.Value.Sites))).ToArray(),null,_offers.ToArray());

    private void SaveParty(string location = SaveLocation)
    {
        if (!IsAuthority) { _network.Text = "Партию сохраняет хост"; return; }
        string path = ProjectSettings.GlobalizePath(location);
        try
        {
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(CaptureParty()));
            File.Move(path + ".tmp", path, overwrite: true);
            _network.Text = "Партия сохранена";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _network.Text = $"Ошибка сохранения: {error.Message}";
        }
    }

    private void LoadParty()
    {
        if (_peer != null) { _network.Text = "Сначала завершите текущее подключение"; return; }
        try
        {
            RestoreParty(ReadParty(SaveLocation));
            _network.Text = "Партия загружена";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            _network.Text = $"Ошибка загрузки: {error.Message}";
        }
    }

    private static SavedGame ReadParty(string location)
    {
        var path = ProjectSettings.GlobalizePath(location);
        if (new FileInfo(path).Length > 5_000_000) throw new InvalidDataException("Сохранение слишком большое");
        return JsonSerializer.Deserialize<SavedGame>(File.ReadAllText(path)) ??
            throw new InvalidDataException("Пустое сохранение");
    }

    private void RestoreParty(SavedGame save)
    {
        if (save.Version != 1 || !Enum.IsDefined(save.Map) || save.Sites is not { Length: > 0 and <= 800 }
            || save.Workers is not { Length: <= 240 } || save.Shipments is not { Length: <= 80 }
            || save.Raiders == null || save.Seats == null || save.Seats.Count > Starts.Length)
            throw new InvalidDataException("Неизвестный формат партии");
        if (save.Sites.Any(s => s == null || !Enum.IsDefined(s.Type) || !Valid(s.Position) || (s.Rally != null && !Valid(s.Rally))
                || s.Yard is <0 or >3 || s.Stock == null || s.Stock.Length != Goods.Length || s.Stock.Any(q => q is < 0 or > MaxCargo)
                || s.Filter < 0 || s.Filter >= Goods.Length || s.Boats<0 || !ValidNumber(s.BoatLeft) || s.BoatLeft>15
                || ((s.Boats>0 || s.BoatLeft>0) && (!s.Ready || s.Type!=SiteType.Port))
                || s.Wear < 0 || s.Wear > Strength(s.Type) || (s.Ready && s.Wear == Strength(s.Type)) || !ValidNumber(s.Reload)
                || s.Studies is < 0 or > 3 || s.Course is < 0 or > 2 || !ValidNumber(s.StudyLeft)
                || (s.Course == 0) != (s.StudyLeft == 0)
                || ((s.Course != 0 || s.Studies != 0) && s.Type != SiteType.Barracks) || (s.Course != 0 && !s.Ready)
                || (s.Course > 0 && (s.StudyLeft > Drills[s.Course-1].Seconds || s.Recruits is { Length: > 0 } || (s.Studies & (1 << (s.Course-1))) != 0))
                || s.Tier is < 1 or > 3 || !ValidNumber(s.UpgradeLeft) || s.UpgradeLeft < 0
                || ((s.Tier > 1 || s.UpgradeLeft > 0) && (!s.Ready || s.Type != SiteType.Warehouse))
                || (s.UpgradeLeft > 0 && (s.Tier == 3 || s.UpgradeLeft > Stages[s.Tier].Seconds || s.Recruits is { Length: > 0 }))
                || !ValidNumber(s.TrainingTime) || s.Recruits is { Length: > TrainingSlots }
                || (s.Recruits != null && s.Recruits.Any(job => !Units.TryGetValue(job,out var spec) || (spec.Trainer != s.Type && !LegacyTrainer(job,s.Type))))
                || !ValidNumber(s.Progress) || s.Remaining < 0)
            || !save.Sites.Any(s => s.Owner == 1 && s.Type == SiteType.Warehouse)
            || save.Workers.Any(w => w == null || !Valid(w.Position) || !Enum.IsDefined(w.Stance) || (w.ReturnPoint != null && !Valid(w.ReturnPoint)) || (w.Move != null && !Valid(w.Move))
                || !Units.ContainsKey(w.Job) || w.Health < 0 || w.Health > Units[w.Job].Health
                || (w.Loot!=null && !ValidLoad(w.Loot)) || w.Cargo < -1 || w.Cargo >= Goods.Length || w.Amount is < 0 or > MaxCargo
                || (w.Amount > 0 && w.Cargo < 0) || !ValidNumber(w.Work) || !ValidNumber(w.Cooldown)
                || !Index(w.Structure,save.Sites.Length)
                || (w.Structure >= 0 && (!save.Sites[w.Structure].Ready || ExtractedGood(save.Sites[w.Structure].Type) >= 0 ||
                    (save.Sites[w.Structure].Owner == w.Owner) != (w.Job == UnitJob.Laborer) ||
                    (w.Job == UnitJob.Laborer && w.Amount > 0 && w.Cargo != 0)))
                || !Index(w.Source, save.Sites.Length) || !Index(w.Destination, save.Sites.Length)
                || !Index(w.Enemy, save.Workers.Length) || !Index(w.Escort, save.Shipments.Length))
            || save.Shipments.Any(s => s == null || s.Target < 0 || s.Target >= save.Sites.Length
                || s.Hull<1 || s.Hull>(s.Patrol?PatrolLife:BargeLife) || !ValidNumber(s.Recovery)
                || (s.CoursePoint!=null && !Valid(s.CoursePoint))
                || (s.Patrol && (s.Home<0 || s.Target!=s.Home || s.Passengers!=null || s.Amount!=0 || s.Follow==s.Id))
                || s.Good < 0 || s.Good >= Goods.Length || s.Amount is < 0 or > MaxCargo || !Index(s.Home,save.Sites.Length)
                || (s.Home < 0 ? s.Amount==0 && !s.Returning : save.Sites[s.Home].Type!=SiteType.Port || save.Sites[s.Home].Owner!=s.Owner ||
                    save.Sites[s.Target].Type!=SiteType.Port || (s.Amount==0)!=(s.Home==s.Target))
                || s.Id is < 0 or >= int.MaxValue - 80 || !float.IsFinite(s.X) || !float.IsFinite(s.Y))
            || BadMarket(save)
            || BadFerry(save)
            || save.Shipments.Where(s => s.Id > 0).GroupBy(s => s.Id).Any(group => group.Count() != 1)
            || save.Raiders.Any(r => r == null || r.Worker < 0 || r.Worker >= save.Workers.Length
                || r.Shipment < 0 || r.Shipment >= save.Shipments.Length)
            || save.Seats.Values.Any(seat => seat < 2 || seat > Starts.Length + 1)
            || save.Seats.Values.Distinct().Count() != save.Seats.Count)
            throw new InvalidDataException("В партии есть повреждённые данные");

        if (save.Survey is { } charts && (charts.Length > Starts.Length + 1 ||
            charts.Any(chart => chart == null || chart.Owner < 1 || chart.Owner > Starts.Length + 1 ||
                chart.Area is not { Length: FogWidth * FogHeight } || chart.Area.Any(value => value is not (0 or 128)) ||
                chart.Sites == null || chart.Sites.Count > save.Sites.Length ||
                chart.Sites.Any(pair => pair.Key < 0 || pair.Key >= save.Sites.Length || pair.Value == null ||
                    pair.Value.Knowledge != SiteKnowledge.Remembered || pair.Value.Stock is not { Length: 0 } ||
                    !float.IsFinite(pair.Value.X) || !float.IsFinite(pair.Value.Y))) ||
            charts.Select(chart => chart.Owner).Distinct().Count() != charts.Length))
            throw new InvalidDataException("Повреждены сведения разведки");

        ResetVisibility();
        if (save.Survey != null)
            foreach (var chart in save.Survey)
            {
                var survey = SurveyFor(chart.Owner);
                chart.Area.CopyTo(survey.Area, 0);
                foreach (var pair in chart.Sites) survey.Sites.Add(pair.Key, pair.Value);
            }
        _sites.Clear();
        _workers.Clear();
        _offers.Clear();
        if (save.Offers!=null) _offers.AddRange(save.Offers);
        _offerId=_offers.Select(o=>o.Id).DefaultIfEmpty().Max();
        _shipments.Clear();
        _nextShipmentId = save.Shipments.Select(shipment => shipment.Id).DefaultIfEmpty().Max() + 1;
        foreach (var shipment in save.Shipments)
            _shipments.Add(shipment.Id > 0 ? shipment : shipment with { Id = _nextShipmentId++ });
        _raidTargets.Clear();
        _seatOwners.Clear();
        foreach (var seat in save.Seats) _seatOwners.Add(seat.Key, seat.Value);
        foreach (var item in save.Sites)
        {
            var site = new Site(item.Type, item.Position.Vector, item.Ready)
            { Owner = item.Owner, Remaining = item.Remaining, Progress = item.Progress, Rally = item.Rally?.Vector };
            item.Stock.CopyTo(site.Stock, 0);
            if (item.Recruits != null) site.Recruits.AddRange(item.Recruits);
            site.TrainingTime = item.TrainingTime;
            site.Tier = item.Tier;
            site.UpgradeLeft = item.UpgradeLeft;
            site.Course = item.Course;
            site.Studies = item.Studies;
            site.StudyLeft = item.StudyLeft;
            site.Wear = item.Wear;
            site.Reload = item.Reload;
            site.Filter = item.Filter;
            site.Boats = item.Boats;
            site.BoatLeft = item.BoatLeft;
            site.Yard=item.Yard; site.Open=item.Open;
            _sites.Add(site);
        }
        foreach (var item in save.Workers)
            _workers.Add(new Worker(item.Position.Vector)
            {
                Owner = item.Owner, Job = item.Job, Health = item.Health, Cargo = item.Cargo, Amount = item.Amount, Loot=item.Loot,
                Source = item.Source < 0 ? null : _sites[item.Source], Destination = item.Destination < 0 ? null : _sites[item.Destination],
                Structure = item.Structure < 0 ? null : _sites[item.Structure],
                Building = item.Building, Work = item.Work, MoveTarget = item.Move?.Vector, Stance = item.Stance, ReturnPoint = item.ReturnPoint?.Vector,
                Escort = item.Escort < 0 ? null : _shipments[item.Escort], AttackCooldown = item.Cooldown, Status = item.Status
            });
        for (int i = 0; i < _workers.Count; i++)
            if (save.Workers[i].Enemy >= 0) _workers[i].Enemy = _workers[save.Workers[i].Enemy];
        foreach(var ship in _shipments)
            if (ship.Passengers!=null)
                foreach(int id in ship.Passengers) _workers[id].Aboard=true;
        foreach (var raid in save.Raiders) _raidTargets.Add((_workers[raid.Worker], _shipments[raid.Shipment]));
        _map = save.Map;
        _warehouse = _sites.First(s => s.Owner == 1 && s.Type == SiteType.Warehouse);
        _focus = _warehouse.Position;
        _selected.Clear();
        _selectedSite = null;
        _selectedShipment = 0;
        _drag = null;
        ClearTargetMode();
        _routeSource = null;
        _alert = null;
        foreach (var entity in _people.Values) entity.Root.QueueFree();
        _people.Clear();
        ResetTerrain();

        static bool Valid(Point? point) => point != null && point.Vector.IsFinite();
        static bool ValidNumber(double number) => double.IsFinite(number) && number >= 0;
        static bool Index(int value, int count) => value >= -1 && value < count;
    }

    private void VerifyPersistence()
    {
        const string testFile = "user://qa-party.json";
        _seatOwners["test-slot"] = 2;
        AddBase(2);
        int target = _sites.FindIndex(s => s.Owner == 2 && s.Type == SiteType.Warehouse);
        ApplyOrder(1, "trade", 0, target, Vector2.Zero, 3, Array.Empty<int>());
        var mill = new Site(SiteType.Workshop, new Vector2(640, 360), false);
        _sites.Add(mill);
        ApplyOrder(1, "order", 0, _sites.Count - 1, Vector2.Zero, 0, new[] { 0 });
        for (int i = 0; i < 35 && _workers[0].Amount == 0; i++) Simulate(.1);
        SaveParty(testFile);
        string saved = JsonSerializer.Serialize(CaptureParty());
        bool hadCargo = _workers[0].Amount > 0;
        RestoreParty(ReadParty(testFile));
        bool restored = saved == JsonSerializer.Serialize(CaptureParty());
        for (int i = 0; i < 300; i++) Simulate(.1);
        bool delivered = _shipments.Count == 0 && _sites[target].Stock[0] == 11
            && _sites[^1].Stock[0] == 5 && _seatOwners["test-slot"] == 2;
        GD.Print($"Persistence: loaded={restored}, workerCargo={hadCargo}, continued={delivered}");
        GetTree().Quit(restored && hadCargo && delivered ? 0 : 1);
    }

    private void VerifyNetworkSave()
    {
        if (!IsAuthority || _peer == null) return;
        if (_connectedSeats.Count < 4)
        {
            GetTree().CreateTimer(.5).Timeout += VerifyNetworkSave;
            return;
        }
        if (OS.GetCmdlineUserArgs().Any(arg => arg is "--kuzua-load" or "--verify-lobby-resume"))
        {
            bool campaign = OS.GetCmdlineUserArgs().Contains("--campaign-check");
            bool combatState = !campaign || (_workers.Count(w => w.Owner == 2 && w.Health == 0) == 1
                && _workers.Any(w => w.Owner == 1 && w.Job == UnitJob.Guard && w.Health > 0)
                && _sites.Any(s => s.Owner == 2 && s.Type == SiteType.Warehouse && s.Stock[0] == 15));
            bool restored = combatState && _connectedSeats.Count == 4 && _workers.Count == (campaign ? 31 : 30) && _seatOwners.Count == 4
                && _shipments.Count == 1 && _shipments[0].Amount == (campaign ? 1 : 3) && _sites[0].Stock[0] == (campaign ? 0 : 5)
                && _sites.Count(s => s.Type == SiteType.Warehouse) == 5;
            for (int i = 0; i < 300; i++) Simulate(.1);
            bool delivered = _shipments.Count == 0 && _sites.Any(s => s.Owner == 2 && s.Type == SiteType.Warehouse && s.Stock[0] == (campaign ? 16 : 11));
            if (campaign) GD.Print($"Campaign restored: combat={combatState}, finalStock={_sites.First(s => s.Owner == 2 && s.Type == SiteType.Warehouse).Stock[0]}");
            GD.Print($"Network persistence: returningSeats={restored}, delivered={delivered}");
            GetTree().CreateTimer(1).Timeout += () => GetTree().Quit(restored && delivered ? 0 : 1);
            return;
        }
        int destination = _sites.FindIndex(s => s.Owner == 2 && s.Type == SiteType.Warehouse);
        ApplyOrder(1, "trade", 0, destination, Vector2.Zero, 3, Array.Empty<int>());
        if (_shipments.Count != 1) { GetTree().Quit(1); return; }
        SaveParty();
        GD.Print("Network persistence: saved four guest seats and cargo");
        GetTree().Quit();
    }
}
