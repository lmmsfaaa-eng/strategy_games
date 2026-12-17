using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private const int LobbyCapacity = 6;
    private const int MinimumPlayers = 3;
    private sealed record LobbyMember(string Name, bool Ready);
    private readonly Dictionary<long, LobbyMember> _lobbyMembers = new();
    private SavedGame _freshWorld = null!;
    private bool _managedParty, _lobbyWaiting, _lobbyResuming;
    private string _playerName = "";
    private ColorRect _lobbyPanel = null!;
    private Control _lobbySetup = null!, _lobbyRoom = null!;
    private LineEdit _lobbyName = null!, _lobbyAddress = null!;
    private OptionButton _lobbyMap = null!, _lobbyRace = null!;
    private Label _lobbyRaceMessage = null!;
    private Button _lobbyReady = null!, _lobbyStart = null!;
    private Label _lobbyStatus = null!, _lobbyHeading = null!;
    private Label[] _lobbySeats = null!;
    private int _lobbyReadyMask;
    private int _lobbyCount;
    private string[] _partyNames = Array.Empty<string>();

    private string PartyName(long owner) => _neighbors!=null && owner is >=1 and <=5
        ? NeighborNames[owner-1] : owner >= 1 && owner <= _partyNames.Length &&
        !string.IsNullOrEmpty(_partyNames[(int)owner - 1]) ? _partyNames[(int)owner - 1] : $"Игрок {owner}";

    private void SetupLobby()
    {
        _lobbyPanel = new ColorRect { Color = new Color("#1c2e2d") };
        _lobbyPanel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _lobbyPanel.Hide();
        AddChild(_lobbyPanel);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _lobbyPanel.AddChild(center);
        var title = Ui.Lbl("Сетевая игра", 34, Ui.Gold, true);
        _lobbyName = new LineEdit { PlaceholderText = "Ваше имя", MaxLength = 24 };
        var profile = new ConfigFile();
        if (profile.Load("user://lobby.cfg") == Error.Ok)
            _lobbyName.Text = (string)profile.GetValue("player", "name", "");
        _lobbyAddress = new LineEdit { PlaceholderText = "Адрес хоста", MaxLength = 128, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _lobbyAddress.TextSubmitted += _ => StartConnection(false, false);
        _lobbySetup = Ui.V(10, _lobbyName,
            Ui.H(8, _lobbyAddress, Ui.Btn("Подключиться", () => StartConnection(false, false), variation: "Primary")),
            Ui.H(8, Ui.Btn("Создать лобби", () => StartConnection(true, false)),
                Ui.Btn("Продолжить сохранённую", () => StartConnection(true, true))));
        _lobbyMap = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (var map in Enum.GetValues<MapKind>()) _lobbyMap.AddItem(MapName(map), (int)map);
        _lobbyMap.ItemSelected += index =>
        {
            if (!IsAuthority || !_lobbyWaiting || _lobbyResuming) return;
            var prior = _map;
            ChooseMap((MapKind)_lobbyMap.GetItemId((int)index));
            if (prior != _map)
                foreach (long seat in _connectedSeats.Values)
                    _lobbyMembers[seat] = _lobbyMembers[seat] with { Ready = false };
            PublishLobby();
        };
        _lobbyRace = new OptionButton {SizeFlagsHorizontal = SizeFlags.ExpandFill};
        for (int id=0;id<Peoples.Length;id++) _lobbyRace.AddItem(Peoples[id].Name,id);
        _lobbyRace.ItemSelected += idx => RequestLobbyRace((Race)_lobbyRace.GetItemId((int)idx));
        _lobbyRaceMessage = Ui.Wrap("",455,14,Paint("#bedfcf"));
        _lobbyHeading = Ui.Lbl("", 17, Ui.Gold, true);
        _lobbySeats = Enumerable.Range(0, LobbyCapacity).Select(_ => Ui.Lbl("", 16)).ToArray();
        var seats = Ui.V(5);
        foreach (var seat in _lobbySeats)
        {
            seat.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            seats.AddChild(seat);
        }
        _lobbyReady = Ui.Btn("Готов", ChangeLocalReady, variation: "Primary");
        _lobbyStart = Ui.Btn("Начать матч", StartLobbyMatch, variation: "Primary");
        _lobbyRoom = Ui.V(10, _lobbyHeading, Ui.H(10, Ui.Lbl("Карта", 15), _lobbyMap),
            Ui.H(10,Ui.Lbl("Ваша раса",15),_lobbyRace),_lobbyRaceMessage,Ui.Card(seats, 12),
            Ui.H(8, _lobbyReady, _lobbyStart));
        _lobbyStatus = Ui.Wrap("", 430, 14);
        var content = Ui.V(14, title, _lobbySetup, _lobbyRoom, _lobbyStatus, Ui.Btn("Назад", () =>
        {
            if (_peer != null) Leave("");
            _lobbyPanel.Hide();
            OpenFrontMenu();
        }));
        content.CustomMinimumSize = new Vector2(504, 0);
        center.AddChild(Ui.Card(content, 24));
        if (OS.GetCmdlineUserArgs().Contains("--capture-lobby"))
        {
            OpenLobby();
            GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-lobby.png");
        }
        StartLobbyVerification();
    }

    private void OpenLobby(string message = "")
    {
        _frontMenu?.Hide();
        _hud.Hide();
        _eventSeconds = 0;
        _lobbyPanel.Show();
        _lobbySetup.Visible = _peer == null;
        _lobbyRoom.Visible = _peer != null && (IsAuthority || _clientSeat > 0);
        if (_peer != null && IsAuthority) PublishLobby();
        else _lobbyStatus.Text = message.Length > 0 ? message : "Создайте лобби или введите адрес хоста.";
    }

    private bool StartConnection(bool host, bool resume)
    {
        if (_peer != null) return false;
        string address = _lobbyAddress.Text.Trim();
        if (!host && address.Length == 0) { _lobbyStatus.Text = "Введите адрес хоста"; return false; }
        _playerName = CleanName(_lobbyName.Text, host ? 1 : 0);
        var profile = new ConfigFile();
        profile.SetValue("player", "name", _playerName);
        profile.Save("user://lobby.cfg");

        SavedGame local = CaptureParty();
        if (host)
        {
            try
            {
                RestoreParty(resume ? ReadParty(SaveLocation) : _freshWorld);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                _lobbyStatus.Text = $"Не удалось открыть сохранение: {error.Message}";
                return false;
            }
        }
        _beforeJoin = local;
        _managedParty = _lobbyWaiting = true;
        _lobbyResuming = resume;
        if (!ConnectGame(host, address))
        {
            if (host) RestoreParty(local);
            _beforeJoin = null;
            ResetLobby();
            _lobbyStatus.Text = _network.Text;
            return false;
        }
        _neighbors=null;
        if (host) _lobbyMembers[1] = new LobbyMember(_playerName, true);
        _lesson = TutorialStep.Off;
        OpenLobby(host ? "" : "Подключение к хосту…");
        return true;
    }

    private static string CleanName(string name, long seat)
    {
        string clean = new string(name.Take(48).Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > 24)
            clean = clean[..(char.IsHighSurrogate(clean[23]) ? 23 : 24)].TrimEnd();
        return clean.Length > 0 ? clean : seat == 1 ? "Хост" : seat > 1 ? $"Игрок {seat}" : "";
    }

    private void ResetLobby()
    {
        _managedParty = _lobbyWaiting = _lobbyResuming = false;
        _lobbyMembers.Clear();
        _partyNames = Array.Empty<string>();
        _lobbyReadyMask = _lobbyCount = 0;
    }

    private void LobbyPeerLeft(long seat)
    {
        if (!_managedParty) return;
        _lobbyMembers.Remove(seat);
        if (_lobbyWaiting && !_lobbyResuming)
        {
            if (seat is >=2 and <=LobbyCapacity) _races[seat-1] = Race.Orcs;
            var key = _seatOwners.FirstOrDefault(pair => pair.Value == seat).Key;
            if (key != null) _seatOwners.Remove(key);
        }
        CallDeferred(nameof(PublishLobby));
    }

    private void RegisterLobbyGuest(long seat, string name)
    {
        _lobbyMembers[seat] = new LobbyMember(CleanName(name, seat), !_lobbyWaiting);
        PublishLobby();
    }

    private void RejectLobbyPeer(long peer, string message)
    {
        RpcId(peer, nameof(ReceiveLobbyRejection), message);
        var current = _peer;
        GetTree().CreateTimer(.75).Timeout += () =>
        {
            if (current != null && current == _peer && Multiplayer.GetPeers().Contains((int)peer))
                current.DisconnectPeer((int)peer);
        };
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveLobbyRejection(string message) => Leave(message);

    private void RequestLobbyRace(Race race)
    {
        if (!_managedParty || !_lobbyWaiting || _lobbyResuming || !Enum.IsDefined(race)) return;
        if (IsAuthority) CommitRace(1,race);
        else if (_clientSeat >= 2 && !_lobbyRace.Disabled) RpcId(1,nameof(SetLobbyRace),(int)race);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer,TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void SetLobbyRace(int id)
    {
        if (!Multiplayer.IsServer() || !_connectedSeats.TryGetValue(Multiplayer.GetRemoteSenderId(),out long seat)) return;
        CommitRace(seat,(Race)id);
    }

    private void CommitRace(long seat,Race race)
    {
        if (!IsAuthority || !_managedParty || !_lobbyWaiting || _lobbyResuming ||
            seat is <1 or >LobbyCapacity || !Enum.IsDefined(race) ||
            !_lobbyMembers.TryGetValue(seat,out var member) || seat!=1 && member.Ready) return;
        _races[seat-1] = race;
        PublishLobby();
    }

    private void ChangeLocalReady()
    {
        if (!_lobbyWaiting || IsAuthority || _clientSeat < 2) return;
        RpcId(1, nameof(SetLobbyReady), (_lobbyReadyMask & (1 << ((int)_clientSeat - 1))) == 0);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void SetLobbyReady(bool ready)
    {
        if (!Multiplayer.IsServer() || !_managedParty || !_lobbyWaiting ||
            !_connectedSeats.TryGetValue(Multiplayer.GetRemoteSenderId(), out long seat) ||
            !_lobbyMembers.TryGetValue(seat, out var player) || player.Ready == ready) return;
        _lobbyMembers[seat] = player with { Ready = ready };
        PublishLobby();
    }

    private bool CanStartLobby => _managedParty && IsAuthority && _lobbyWaiting &&
        _lobbyMembers.Count >= (_lobbyResuming ? _seatOwners.Count + 1 : MinimumPlayers) &&
        _lobbyMembers.Values.All(player => player.Ready);

    private void StartLobbyMatch()
    {
        if (!CanStartLobby) return;
        if (!_lobbyResuming)
        {
            foreach (long seat in _lobbyMembers.Keys.Order().Where(seat => seat > 1))
                AddBase(seat);
            BalanceOpening();
        }
        FinishLobby();
        PublishLobby();
    }

    private void FinishLobby()
    {
        _lobbyWaiting = false;
        if (IsAuthority) StartCouncil();
        _lobbyPanel.Hide();
        _simulationClock = 0;
        StartPlaying(true);
    }

    private void PublishLobby()
    {
        if (!_managedParty || !IsAuthority || _peer == null) return;
        var names = new string[LobbyCapacity];
        int ready = 0;
        int count = 0;
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = _lobbyMembers.TryGetValue(i + 1, out var member) ? member.Name : "";
            if (member == null) continue;
            count++;
            if (member.Ready) ready |= 1 << i;
        }
        int expected = _lobbyResuming ? _seatOwners.Count + 1 : MinimumPlayers;
        ShowLobbyRoster(_map, names, ready, count, expected, _lobbyResuming);
        foreach (var pair in _connectedSeats)
            if (PeerCanReceive(pair.Key))
                RpcId(pair.Key, nameof(ReceiveLobby), (int)_map, names, ready, count, expected, pair.Value, _lobbyWaiting, _lobbyResuming,
                    Array.ConvertAll(_races, race=>(int)race));
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveLobby(int map, string[] names, int ready, int count, int expected, long seat, bool waiting, bool resumed, int[] races)
    {
        if (IsAuthority || !_managedParty || races.Length!=LobbyCapacity || races.Any(i=>!Enum.IsDefined((Race)i))) return;
        _clientSeat = seat;
        _races = Array.ConvertAll(races,id=>(Race)id);
        _lobbyResuming = resumed;
        ShowLobbyRoster((MapKind)map, names, ready, count, expected, resumed);
        if (!waiting && _lobbyWaiting) FinishLobby();
        else if (waiting)
        {
            _lobbySetup.Hide();
            _lobbyRoom.Show();
        }
    }

    private void ShowLobbyRoster(MapKind map, string[] names, int ready, int count, int expected, bool resumed)
    {
        _partyNames = names;
        if (_journal.Visible && _journalTabs.CurrentTab == 0) RefreshRecipients();
        _lobbyReadyMask = ready;
        _lobbyCount = count;
        _lobbyMap.Select((int)map);
        _lobbyMap.Disabled = true;
        _lobbyRace.Select((int)RaceOf(LocalOwner));
        _lobbyRace.Disabled = resumed || !IsAuthority && (ready & (1 << ((int)LocalOwner - 1))) != 0;
        _lobbyRace.TooltipText = resumed ? "В продолжении партии расы сохранены" :
            _lobbyRace.Disabled ? "Чтобы сменить расу, снимите готовность" : "Сменить расу до начала матча";
        var people = PeopleOf(LocalOwner);
        _lobbyRaceMessage.Text = $"{people.Passive}\n{people.BuildingName} · {people.Effect}";
        _lobbyHeading.Text = $"{(resumed ? "Продолжение партии" : "Новое лобби")} · {count}/{LobbyCapacity}";
        for (int i = 0; i < _lobbySeats.Length; i++)
        {
            string name = names[i];
            string self = i + 1 == LocalOwner ? " (вы)" : "";
            string state = i == 0 ? "Хост" : (ready & (1 << i)) != 0 ? "Готов" : "Ожидание";
            _lobbySeats[i].Text = name.Length == 0 ? $"{i + 1}  ·  Свободно"
                : $"{i + 1}  ·  {PeopleOf(i+1).Name}  ·  {state}  ·  {name}{self}";
            _lobbySeats[i].TooltipText = _lobbySeats[i].Text;
        }
        _lobbyReady.Visible = !IsAuthority;
        _lobbyReady.Text = LocalOwner >= 2 && (ready & (1 << ((int)LocalOwner - 1))) != 0 ? "Снять готовность" : "Готов";
        _lobbyStart.Visible = IsAuthority;
        _lobbyStart.Disabled = !CanStartLobby;
        _lobbyStatus.Text = count < expected
            ? resumed ? "Ждём игроков из сохранения." : $"Для старта нужно от {MinimumPlayers} игроков. Хост принимает подключения на UDP {Port}."
            : "Хост может начать, когда все готовы.";
        _lobbyStatus.Text += "\n" + MapTradeHint(map);
    }

    private HashSet<long>? _verifiedViews;

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ConfirmVerificationView()
    {
        if (_verifiedViews != null && _connectedSeats.TryGetValue(Multiplayer.GetRemoteSenderId(), out var seat))
            _verifiedViews.Add(seat);
    }

    private void StartLobbyVerification()
    {
        var args = OS.GetCmdlineUserArgs();
        bool council=args.Contains("--council-check");
        bool exchange=args.Contains("--basket-check");
        bool checkRace=args.Contains("--race-check");
        static Race Desired(long seat) => (Race)(seat%3);
        bool RosterMatches() => !checkRace || Enumerable.Range(1,5).All(s=>RaceOf(s)==Desired(s));
        bool resume = args.Contains("--verify-lobby-resume");
        bool save = args.Contains("--verify-lobby-save");
        bool naval = args.Contains("--naval-check");
        bool journal = args.Any(arg => arg is "--verify-chat-host" or "--verify-chat-guest");
        bool host = args.Any(arg => arg is "--verify-lobby-host" or "--verify-chat-host") || resume || save;
        bool guest = args.Any(arg => arg is "--verify-lobby-guest" or "--verify-chat-guest");
        if (!host && !guest) return;
        _lobbyName.Text = host ? "Северный хост" : "Участник";
        _lobbyAddress.Text = "127.0.0.1";
        if (!StartConnection(host, resume))
        {
            GD.Print($"Lobby verification: {_lobbyStatus.Text}");
            GetTree().Quit(1);
            return;
        }
        if (host)
        {
            var prior = _sites.Count;
            StartLobbyMatch();
            Send("build", (int)SiteType.Workshop, 0, new Vector2(625, 365));
            if (!_lobbyWaiting || _sites.Count != prior || CanStartLobby)
            {
                GD.Print("Lobby verification: lobby did not gate the start or orders");
                GetTree().Quit(1);
                return;
            }
            if (!resume)
            {
                ChooseMap(MapKind.Atlas);
                if(checkRace) RequestLobbyRace(Desired(1));
                PublishLobby();
            }
        }
        bool completed = false;
        if (host) _verifiedViews = new();
        void WaitForViews()
        {
            if (_verifiedViews?.Count != 4 || _connectedSeats.Count != 4)
            {
                GetTree().CreateTimer(.1).Timeout += WaitForViews;
                return;
            }
            completed = true;
            GD.Print("Lobby: four guest views confirmed");
            if(council) VerifyCouncilNetwork();
            else if(exchange) VerifyBasketNetwork();
            else if (naval) NavalCheck();
            else if (journal) VerifyNetworkJournal();
            else if (resume || save) VerifyNetworkSave();
            else SmokeCheck();
        }
        void Poll()
        {
            if (!_managedParty) return;
            if (host && CanStartLobby && _lobbyCount == 5)
            {
                StartLobbyMatch();
                bool started = !_lobbyWaiting && !_lobbyPanel.Visible && _map == MapKind.Atlas &&
                    _sites.Count(s => s.Type == SiteType.Warehouse) == 5 && RosterMatches();
                if(checkRace) GD.Print($"Lobby races: host={string.Join(",",_races.Take(5))}, resumed={resume}");
                GD.Print($"Lobby: hostStarted={started}, players={_lobbyCount}, map={_map}");
                if (!started) GetTree().Quit(1);
                else WaitForViews();
                return;
            }
            if (guest && _clientSeat > 1 && _lobbyWaiting && !_lobbyReady.Text.StartsWith("Снять", StringComparison.Ordinal))
            {
                if (checkRace && !_lobbyResuming && RaceOf(_clientSeat)!=Desired(_clientSeat))
                    RequestLobbyRace(Desired(_clientSeat));
                else RpcId(1, nameof(SetLobbyReady), true);
            }
            if (guest && !_lobbyWaiting && _map == MapKind.Atlas && _sites.Count(s => s.Type == SiteType.Warehouse) == 5)
            {
                bool blinded = _fogPixels is { } fog && fog.Contains((byte)0) && fog.Contains((byte)255) &&
                    _workers.Any(worker => worker is { Owner: 0, Position: { X: 0, Y: 0 } }) &&
                    _sites.Any(site => site.Knowledge == SiteKnowledge.Hidden);
                bool started = !_lobbyPanel.Visible && _lobbyCount == 5 && _initialNetworkView && blinded && RosterMatches();
                if(checkRace) GD.Print($"Lobby races: guest={string.Join(",",_races.Take(5))}, resumed={_lobbyResuming}");
                GD.Print($"Lobby: guestStarted={started}, seat={_clientSeat}, map={_map}, filteredWorld={blinded}");
                completed = started;
                if (started) RpcId(1, nameof(ConfirmVerificationView));
                if(started && council) VerifyCouncilNetwork();
                else if(started && exchange) VerifyBasketNetwork();
                else if (started && naval) NavalCheck();
                else if (started && journal) VerifyNetworkJournal();
                else GetTree().CreateTimer(4).Timeout += () => GetTree().Quit(started ? 0 : 1);
                return;
            }
            GetTree().CreateTimer(.15).Timeout += Poll;
        }
        GetTree().CreateTimer(.15).Timeout += Poll;
        GetTree().CreateTimer(15).Timeout += () =>
        {
            if (completed) return;
            GD.Print($"Lobby verification timed out: connected={_lobbyCount}, seat={_clientSeat}");
            GetTree().Quit(1);
        };
    }
}
