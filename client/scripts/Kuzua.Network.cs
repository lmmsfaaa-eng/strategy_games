using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private sealed record MapSite(int Type, float X, float Y, bool Ready, long Owner, int[] Stock, int Remaining, SiteKnowledge Knowledge, Point? Rally = null, UnitJob[]? Recruits = null, double TrainingTime = 0, int Tier = 1, double UpgradeLeft = 0, int Studies = 0, int Course = 0, double StudyLeft = 0, int Wear = 0, double Reload = 0, int Filter = 2, int Boats = 0, double BoatLeft = 0,int Yard=0,bool Open=false,bool Active=false);
    private sealed record MapWorker(float X, float Y, long Owner, string Status, int Amount, int Cargo,
        UnitJob Job, int Health, PawnAction Action, bool Aboard=false, int SupplyFrom=-1, int SupplyTo=-1);
    private sealed record Shipment(long Owner, int Target, int Good, int Amount, float X, float Y, int Id = 0, int Home = -1, int[]? Passengers=null, Point? Landing=null, bool Patrol=false, int Hull=BargeLife, int Follow=0, Point? CoursePoint=null, double Recovery=0, int Flash=0, int Origin=-1, int Want=-1, int Price=0, long Partner=0, bool Returning=false,int[]? Load=null,int[]? Reserve=null,bool Gift=false,bool Waiting=false,Point? Via=null,int TollGood=-1,int TollCount=0,bool Processing=false);
    private sealed record Snapshot(MapKind Map, long Seat, MapSite?[] Sites, MapWorker[] Workers, Shipment[] Shipments, byte[] Survey, Dictionary<long,Dictionary<int,Industry>> Industry, Offer[] Offers, Dictionary<int,int> Market);
    private readonly List<Shipment> _shipments = new();
    private int _nextShipmentId = 1;
    private const int Port = 27125;
    private static readonly Vector2[] AtlasStarts = { new(1640,360), new(2920,360), new(520,1470), new(1720,1470), new(2920,1470) };
    private Vector2[] Starts => LargeWorld ? AtlasStarts : OldStarts;
    private static readonly Vector2[] OldStarts = { new(140, 175), new(1030, 180), new(160, 600), new(1040, 610), new(590, 125) };
    private ENetMultiplayerPeer? _peer;
    private double _sendClock;
    private double _simulationClock;
    private bool _initialNetworkView;
    private SavedGame? _beforeJoin;
    private Label _network = null!;
    private bool IsAuthority => _peer == null || Multiplayer.IsServer();
    private long LocalOwner => IsAuthority ? 1 : _clientSeat;
    private bool PeerCanReceive(long id) => Multiplayer.GetPeers().Contains((int)id) && _peer?.GetPeer((int)id) is { } peer &&
        peer.GetState() == ENetPacketPeer.PeerState.Connected && peer.GetChannels() > 0;

    private void NetworkControls(HBoxContainer row)
    {
        if (Multiplayer is SceneMultiplayer transport) transport.ServerRelay = false;
        var leave = new Button { Text = "Отключиться" };

        _network = new Label { Text = "Локально" };
        foreach (Control control in new Control[] { leave, _network }) row.AddChild(control);
        leave.Pressed += () => Leave("Подключение закрыто");

        AddSaveControls(row);
        Multiplayer.PeerDisconnected += id =>
        {
            if (IsAuthority)
            {
                if (_connectedSeats.Remove(id, out long seat)) LobbyPeerLeft(seat);
                _network.Text = $"В партии: {_connectedSeats.Count + 1}/6";
            }
        };
        Multiplayer.ConnectedToServer += () =>
        {
            _network.Text = "Возвращаем место в партии…";
            RpcId(1, nameof(ClaimSeat), SeatToken(), _playerName, BuildVersion);
        };
        Multiplayer.ConnectionFailed += () => Leave("Нет соединения");
        Multiplayer.ServerDisconnected += () => Leave("Хост отключился");
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument == "--kuzua-load") LoadParty();
            if (argument == "--kuzua-host") ConnectGame(true, "");
            if (argument.StartsWith("--kuzua-join=", StringComparison.Ordinal)) ConnectGame(false, argument[13..]);
        }
        if (OS.GetCmdlineUserArgs().Contains("--kuzua-smoke"))
            GetTree().CreateTimer(1).Timeout += SmokeCheck;
        if (OS.GetCmdlineUserArgs().Contains("--verify-network-save"))
            GetTree().CreateTimer(1).Timeout += VerifyNetworkSave;
    }

    private void SmokeCheck()
    {
        if (_sites.Count(s => s.Type == SiteType.Warehouse && s.Ready) != 5)
        {
            GetTree().CreateTimer(1).Timeout += SmokeCheck;
            return;
        }
        if (!IsAuthority)
        {
            GD.Print("KUZUA: client sees five bases");
            GetTree().CreateTimer(4).Timeout += () => GetTree().Quit();
            return;
        }
        int receiver = _sites.FindIndex(s => s.Type == SiteType.Warehouse && s.Owner == 2);
        var destination = _sites[receiver];
        int before = destination.Stock[0];
        ApplyOrder(1, "trade", 0, receiver, Vector2.Zero, 3, Array.Empty<int>());
        for (int i = 0; i < 300 && _shipments.Count > 0; i++) Simulate(.1);
        bool delivered = destination.Stock[0] == before + 3 && _sites[0].Stock[0] == 5;
        ApplyOrder(1, "trade", 0, receiver, Vector2.Zero, 2, Array.Empty<int>());
        int robber = _workers.FindIndex(w => w.Owner == destination.Owner);
        _workers[robber].Position = _sites[0].Position + new Vector2(20, 0);
        ApplyOrder(destination.Owner, "raid", 0, 0, _sites[0].Position, 0, new[] { robber });
        for (int i = 0; i < 450; i++) Simulate(.1);
        bool robbed = destination.Stock[0] == before + 5 && _shipments.Count == 0
            && _network.Text != "Караван доставил груз";
        bool defended = false;
        if (robbed)
        {
            ApplyOrder(1, "trade", 0, receiver, Vector2.Zero, 2, Array.Empty<int>());
            Simulate(.1);
            var point = PositionOf(_shipments.Single());
            var guard = new Worker(Access(Wrap(point+new Vector2(0, 12)))) { Owner = 1, Job = UnitJob.Guard, Health = Units[UnitJob.Guard].Health };
            _workers.Add(guard);
            _workers[robber].Position = Access(Wrap(point+new Vector2(12, 0)));
            ApplyOrder(1, "escort", 0, 0, point, 0, new[] { _workers.Count - 1 });
            ApplyOrder(destination.Owner, "raid", 0, 0, point, 0, new[] { robber });
            for (int i = 0; i < 400 && _shipments.Count > 0; i++) Simulate(.1);
            defended = _workers[robber].Health == 0 && destination.Stock[0] == before + 7 && _shipments.Count == 0;
        }
        GD.Print($"KUZUA: peers={Multiplayer.GetPeers().Length}, delivery={delivered}, robbery={robbed}, escortCombat={defended}");
        if (delivered && robbed && defended && OS.GetCmdlineUserArgs().Contains("--campaign-check"))
        {
            ApplyOrder(1, "trade", 0, receiver, Vector2.Zero, 1, Array.Empty<int>());
            for (int i = 0; i < 5; i++) Simulate(.1);
            if (_shipments.Count != 1 || _sites[0].Stock[0] != 0 || _connectedSeats.Count != 4)
            {
                GetTree().Quit(1);
                return;
            }
            SaveParty();
            GD.Print($"Campaign checkpoint: receiver={destination.Stock[0]}, cargo={_shipments[0].Amount}, {_network.Text}");
        }
        GetTree().CreateTimer(3).Timeout += () => GetTree().Quit(delivered && robbed && defended ? 0 : 1);
    }

    private void Leave(string message)
    {
        if (_peer == null) return;
        var closing = _peer;
        _peer = null;
        Multiplayer.MultiplayerPeer = new OfflineMultiplayerPeer();
        closing.Close();
        _connectedSeats.Clear();
        ClearJournal();
        bool wasManaged = _managedParty;
        ResetLobby();
        _clientSeat = 0;
        if (_beforeJoin is { } local)
        {
            _beforeJoin = null;
            RestoreParty(local);
        }
        _network.Text = message;
        if (wasManaged) OpenLobby(message);
    }

    private bool ConnectGame(bool host, string address)
    {
        if (_peer != null) return false;
        var peer = new ENetMultiplayerPeer();
        var result = host ? peer.CreateServer(Port, 5) : peer.CreateClient(address.Trim(), Port);
        if (result != Error.Ok) { peer.Close(); _network.Text = $"Не удалось подключиться ({result})"; return false; }
        if (!_managedParty) _beforeJoin = host ? null : CaptureParty();
        _peer = peer;
        Multiplayer.MultiplayerPeer = peer;
        _initialNetworkView = false;
        if (!host) { _network.Text = "Подключение…"; return true; }
        _network.Text = $"UDP {Port}";
        return true;
    }

    private void AddBase(long owner)
    {
        var open = Starts.Where(p => !_sites.Any(s => s.Type == SiteType.Warehouse && s.Position == MapPosition(p))).ToArray();
        if (open.Length == 0)
        {
            _peer?.DisconnectPeer((int)owner);
            return;
        }
        var canonical = open[0];
        var start = MapPosition(canonical);
        _network.Text = $"В партии: {_connectedSeats.Count + 1}/6";
        var store = new Site(SiteType.Warehouse, start) { Owner = owner };
        store.Stock[0] = 8;
        store.Stock[1] = 3;
        _sites.Add(store);
        int outward = canonical.X < 600 ? -1 : 1;
        int coast = canonical.Y < 370 ? -1 : 1;
        float woodDistance = owner % 2 == 0 ? 70 : 90;
        float stoneDistance = owner % 2 == 0 ? 127 : 96;
        _sites.Add(new Site(SiteType.Forest, MapPosition(canonical + new Vector2(woodDistance * outward, 46 * coast)))
            { Owner = 0, Remaining = 120 });
        _sites.Add(new Site(SiteType.Quarry, MapPosition(canonical + new Vector2(54 * outward, -stoneDistance * coast)))
            { Owner = 0, Remaining = 120 });
        for (int i = 0; i < 6; i++)
            _workers.Add(new Worker(start + new Vector2((i - 3) * 23, 56)) { Owner = owner });
    }

    private void Send(string order, int a, int b, Vector2 position, int amount = 0, int price = 0)
    {
        if (_lobbyWaiting) return;
        int[] workers = order=="offer" ? new[]{price} : _selected.Select(w => _workers.IndexOf(w)).Where(i => i >= 0).ToArray();
        if (IsAuthority) ApplyOrder(LocalOwner, order, a, b, position, amount, workers);
        else RpcId(1, nameof(ReceiveOrder), order, a, b, position, amount, workers);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveOrder(string order, int a, int b, Vector2 position, int amount, int[] workers)
    {
        if (!Multiplayer.IsServer() || _lobbyWaiting || order is "trade" or "offer") return;
        if (_connectedSeats.TryGetValue(Multiplayer.GetRemoteSenderId(), out long seat))
            ApplyOrder(seat, order, a, b, position, amount, workers);
    }

    private void ApplyOrder(long owner, string order, int a, int b, Vector2 position, int amount, int[] ids)
    {
        if (InfrastructureOrder(owner,order,a,position)) return;
        if (ids.Length > 240 || MarketOrder(owner,order,a,b,position,amount,ids.Length==1 ? ids[0] : 0,ids)) return;
        var workers = ids.Distinct().Where(id => id >= 0 && id < _workers.Count)
            .Select(id => _workers[id]).Where(w => w.Owner == owner && w.Health > 0 && !w.Aboard).ToArray();
        if (order is "patrol" or "hold" or "sweep") { AssignTactics(owner,order,position,workers); return; }
        if (order == "rally")
        {
            if (a < 0 || a >= _sites.Count || !position.IsFinite() || !new Rect2(Vector2.Zero,MapSize).HasPoint(position)) return;
            var trainer = _sites[a];
            if (trainer.Owner != owner || !trainer.Ready || !Units.Values.Any(spec => spec.Trainer == trainer.Type)) return;
            trainer.Rally = Gap(position,trainer.Position) < 44 ? null : SafeGoal(position,HasPass(owner));
            NotifyShipment(owner,trainer.Rally == null ? "Сбор отменён" : "Точка сбора назначена");
            return;
        }
        if (order=="fitOut") { FitOut(owner,a); return; }
        if (order=="steer") { Steer(owner,a,b,position); return; }
        if (order=="ferry") { Ferry(owner,a,workers,position); return; }
        if (order is "sail" or "portFilter" or "boat") { PortOrder(owner,order,a,b,position,amount); return; }
        if (order is "siege" or "repair") { StructureOrder(owner,a,workers,order == "repair"); return; }
        if (order == "study") { Study(owner,a,b); return; }
        if (order == "advance") { Advance(owner,a); return; }
        if (order == "cancelRecruit") { CancelRecruit(owner,a); return; }
        if (order == "train") { Train(owner, a); return; }
        if (order is "attack" or "escort") { CombatOrder(owner, order, a, position, workers); return; }
        if (order == "stop")
        {
            _raidTargets.RemoveAll(target => workers.Contains(target.Worker));
            foreach (var worker in workers)
            {
                ResetOrders(worker);
                worker.Status = worker.Amount > 0 ? "Груз в руках" : "Без приказа";
            }
            return;
        }
        if (order == "unload")
        {
            bool noSpace = false;
            foreach (var worker in workers.Where(w => w.Job == UnitJob.Laborer && w.Amount > 0 && w.Cargo is >= 0 && w.Cargo < Goods.Length))
            {
                bool AvailableStore(Site s) => s.Ready && s.Owner == owner && s.Type == SiteType.Warehouse &&
                    Room(s,worker.Cargo)>0;
                var warehouse = a == -1 ? _sites.Where(AvailableStore).MinBy(s => GapSquared(s.Position, worker.Position))
                    : a >= 0 && a < _sites.Count && AvailableStore(_sites[a]) ? _sites[a] : null;
                if (warehouse == null)
                {
                    noSpace = true;
                    continue;
                }
                ResetOrders(worker);
                worker.Source = worker.Destination = warehouse;
                worker.Status = "Идёт разгружаться";
            }
            if (noSpace) NotifyShipment(owner, "На складе нет места для груза", Cue.Blocked);
            return;
        }
        if (order == "move")
        {
            if (!position.IsFinite() || !new Rect2(Vector2.Zero, MapSize).HasPoint(position)) return;
            if (Gap(LargeWorld?Access(position):SafeGoal(position, HasPass(owner)),position) > 2)
                NotifyShipment(owner, TerrainAt(position) == GroundKind.Peak ? LargeWorld?"Нужен тоннель":"Для прохода нужна инструментальная" : "Отряд остановится у берега", Cue.Blocked);
            _raidTargets.RemoveAll(target => workers.Contains(target.Worker));
            int slot = 0;
            foreach (var worker in workers)
            {
                ResetOrders(worker);
                var offset = workers.Length == 1 ? Vector2.Zero : new Vector2((slot % 4 - 1.5f) * 13, slot / 4 * 13);
                worker.MoveTarget = LargeWorld?Access(Wrap(position+offset)):SafeGoal(Wrap(position + offset), HasPass(owner));
                worker.Status = "Идёт";
                slot++;
            }
            return;
        }
        if (order == "build")
        {
            if (!Enum.IsDefined((SiteType)a) || ExtractedGood((SiteType)a) >= 0 || !position.IsFinite()) return;
            if (_peer != null && !Observes(owner, position))
            {
                NotifyShipment(owner, "Для строительства нужен обзор этой местности", Cue.Blocked);
                return;
            }
            if (MissingBuilding(owner,(SiteType)a) is { } dependency)
            {
                NotifyShipment(owner,$"Сначала постройте: {NameOf(dependency)}",Cue.Blocked);
                return;
            }
            if (BaseStage(owner) < RequiredStage((SiteType)a))
            {
                NotifyShipment(owner,"Развейте склад: " + Stages[RequiredStage((SiteType)a)-1].Name,Cue.Blocked);
                return;
            }
            if (PlacementIssue(position, authority:true, planned:(SiteType)a) is { } issue)
            {
                NotifyShipment(owner, issue, Cue.Blocked);
                return;
            }
            var site = new Site((SiteType)a, position, false) { Owner = owner };
            _sites.Add(site);
            var store = _sites.Where(s => s.Owner == owner && s.Ready && s.Type == SiteType.Warehouse)
                .MinBy(s => GapSquared(s.Position, position));
            if (store != null) ApplyOrder(owner, "order", _sites.IndexOf(store), _sites.Count - 1, Vector2.Zero, 0, ids);
            return;
        }
        if (order == "raid")
        {
            var shipment = FindShipment(owner, a, position, friendly: false);
            if (shipment == null)
            {
                NotifyShipment(owner, "Караван потерян из виду", Cue.Blocked);
                return;
            }
            if (!workers.Any(w => w.Amount == 0 && w.Job == UnitJob.Laborer))
            {
                NotifyShipment(owner, "Для захвата груза нужен рабочий со свободными руками", Cue.Blocked);
                return;
            }
            _raidTargets.RemoveAll(target => workers.Contains(target.Worker));
            foreach (var worker in workers.Where(w => w.Amount == 0))
            {
                ResetOrders(worker);
                worker.Status = "Перехватывает караван";
                _raidTargets.Add((worker, shipment));
            }
            return;
        }
        if (a < 0 || b < 0 || a >= _sites.Count || b >= _sites.Count || a == b) return;
        var source = _sites[a];
        var destination = _sites[b];
        if (order == "trade")
        {
            if (_peer != null && SiteIntel(owner, b) == null) return;
            int good = (int)position.X;
            if (source.Owner != owner || destination.Owner == owner || !source.Ready || !destination.Ready
                || source.Type != SiteType.Warehouse || destination.Type != SiteType.Warehouse
                || !position.IsFinite() || good < 0 || good >= Goods.Length || amount < 1 || amount > MaxCargo) return;
            if (FreeStock(source,good) < amount)
            {
                NotifyShipment(owner, "Груза на складе больше не хватает для отправки", Cue.Blocked);
                return;
            }
            if (_shipments.Count >= 80)
            {
                NotifyShipment(owner, "Достигнут предел караванов на карте", Cue.Blocked);
                return;
            }
            source.Stock[good] -= amount;
            _shipments.Add(new Shipment(owner, b, good, amount, source.Position.X, source.Position.Y, _nextShipmentId++));
            return;
        }
        if (order != "order") return;
        bool gather = ExtractedGood(source.Type) >= 0;
        if (gather && _peer != null && SiteIntel(owner, a) == null) return;
        if (RouteIssue(owner, source, destination) is { } routeIssue)
        {
            NotifyShipment(owner, routeIssue, Cue.Blocked);
            return;
        }
        _raidTargets.RemoveAll(target => workers.Contains(target.Worker));
        foreach (var worker in workers.Where(w => w.Amount == 0 && w.Job == UnitJob.Laborer))
        {
            ResetOrders(worker);
            worker.Source = source;
            worker.MoveTarget = null;
            worker.Destination = destination;
            worker.Building = !destination.Ready;
            worker.Work = 0;
            worker.Status = gather ? "Идёт к месторождению" : "Идёт за грузом";
        }
    }

    private static void ResetOrders(Worker worker)
    {
        worker.Structure = null;
        worker.Source = worker.Destination = null;
        worker.MoveTarget = null;
        worker.Enemy = null;
        worker.ReturnPoint = null;
        worker.Stance = Stance.Normal;
        worker.Escort = null;
        worker.Work = 0;
        worker.Building = false;
    }

    private readonly List<(Worker Worker, Shipment Target)> _raidTargets = new();
    private static Vector2 PositionOf(Shipment item) => new(item.X, item.Y);

    private void TickCaravans(double delta)
    {
        TickFleet(delta);
        for (int i = _shipments.Count - 1; i >= 0; i--)
        {
            var cargo = _shipments[i];
            if (cargo.Patrol) continue;
            if (cargo.Home>=0) { TickShip(i,cargo,delta); continue; }
            var destination = _sites[cargo.Target];
            if(cargo.Processing && !cargo.Returning && destination.Ready && destination.Owner==cargo.Partner)
            {
                if(FreeStock(destination,cargo.TollGood)<cargo.TollCount) continue;
                destination.Stock[cargo.TollGood]-=cargo.TollCount;
                ReplaceCart(i,cargo with {Processing=false,Returning=true,Waiting=false,Target=cargo.Origin,
                    Good=cargo.TollGood,Amount=cargo.TollCount,Load=SingleLoad(cargo.TollGood,cargo.TollCount)});
                NotifyShipment(cargo.Owner,"Продукция готова · караван едет домой",Cue.Delivery);
                continue;
            }
            if (!destination.Ready && cargo.Origin>=0 && !cargo.Returning)
            {
                var retreat=cargo with { Returning=true,Target=cargo.Origin,Price=0,Waiting=false,Via=null,Reserve=null,Processing=false };
                _shipments[i]=retreat;
                foreach (var guard in _workers.Where(w=>ReferenceEquals(w.Escort,cargo))) guard.Escort=retreat;
                _raidTargets.RemoveAll(x=>ReferenceEquals(x.Target,cargo));
                NotifyShipment(cargo.Owner,"Склад разрушен · караван возвращается с грузом",Cue.Blocked);
                continue;
            }
            var goal=Access(cargo.Via?.Vector??destination.Position);
            var position=cargo.Waiting?PositionOf(cargo):Travel(PositionOf(cargo),goal,CaravanSpeed*(float)delta,cargo.Owner);
            bool stuck=position==PositionOf(cargo) && Gap(position,goal)>1 && cargo.Origin>=0;
            if(stuck && !cargo.Waiting) NotifyShipment(cargo.Owner,"Путь закрыт. Выберите караван и укажите объезд правой кнопкой.",Cue.Blocked);
            bool arrived = cargo.Via==null && Gap(position,goal)<1;
            var interceptors = _raidTargets.Where(x => ReferenceEquals(x.Target, cargo) && x.Worker.Health > 0).ToArray();
            var escorts = _workers.Where(w => w.Health > 0 && ReferenceEquals(w.Escort, cargo)).ToArray();
            foreach (var (worker, _) in interceptors.Where(item => item.Worker.Job == UnitJob.Laborer))
            {
                worker.Position = Travel(worker.Position, position, 112 * (float)delta, worker.Owner);
                worker.Status = "Перехватывает караван";
            }
            var robber = interceptors.Select(x => x.Worker).FirstOrDefault(w => w.Job == UnitJob.Laborer && Gap(w.Position, position) < 14 && w.Amount == 0
                && !escorts.Any(guard => Gap(guard.Position, position) < 55));
            if (robber != null && cargo.Amount>0)
            {
                var refuge = _sites.Where(s => s.Owner == robber.Owner && s.Ready && s.Type == SiteType.Warehouse)
                    .MinBy(s => GapSquared(s.Position, position));
                if (refuge != null)
                {
                    robber.Cargo = cargo.Good;
                    robber.Amount = cargo.Amount;
                    var loot=LoadOf(cargo);
                    robber.Loot=loot.Where((n,k)=>k!=cargo.Good && n>0).Any() ? (int[])loot.Clone() : null;
                    if (robber.Loot!=null) robber.Loot[cargo.Good]=0;
                    robber.Source = refuge;
                    robber.Destination = refuge;
                    robber.Building = false;
                    _shipments.RemoveAt(i);
                    foreach (var guard in escorts) guard.Escort = null;
                    _raidTargets.RemoveAll(x => ReferenceEquals(x.Target, cargo));
                    foreach (var (worker, _) in interceptors)
                        if (worker != robber && worker.Job == UnitJob.Laborer) worker.Status = "Без приказа";
                    if (cargo.Partner>0) NotifyShipment(cargo.Partner,"Караван ограблен · обмен прерван",Cue.Raid);
                    NotifyShipment(cargo.Owner, "Ваш караван ограблен", Cue.Raid);
                    NotifyShipment(robber.Owner, $"Перехвачен груз: {Goods[cargo.Good]} ×{cargo.Amount}", Cue.Delivery);
                    continue;
                }
            }
            int delivered = arrived && destination.Ready ? cargo.Amount : 0;
            if (delivered>0) Transfer(destination,LoadOf(cargo),1);
            _raidTargets.RemoveAll(x => ReferenceEquals(x.Target, cargo));
            if(arrived && destination.Ready && cargo.TollGood>=0 && !cargo.Returning)
            {
                ReplaceCart(i,cargo with {Processing=true,Amount=0,Load=SingleLoad(cargo.Good,0),Via=null,X=position.X,Y=position.Y});
                NotifyShipment(cargo.Partner,$"Сырьё получено · доставьте на склад {Goods[cargo.TollGood]} ×{cargo.TollCount}",Cue.Delivery);
                NotifyShipment(cargo.Owner,"Сырьё доставлено · караван ждёт переработки",Cue.Delivery);
                continue;
            }
            if (arrived && destination.Ready && cargo.Origin>=0 && !cargo.Returning)
            {
                Transfer(destination,Held(cargo),-1);
                var back = cargo with { Returning=true,Via=null,Waiting=false,Target=cargo.Origin,Good=cargo.Want,Amount=cargo.Price,Load=Held(cargo),Reserve=null,X=position.X,Y=position.Y };
                _shipments[i]=back;
                foreach (var guard in escorts) guard.Escort=back;
                foreach (var item in interceptors) _raidTargets.Add((item.Worker,back));
                NotifyShipment(cargo.Owner,cargo.Owner==cargo.Partner ? "Груз доставлен на свой склад" : cargo.Gift ? "Подарок доставлен" : cargo.Price==0 ? $"{PartyName(cargo.Partner)} вас обманул · караван пуст" :
                    $"На обратном пути · {ListGoods(Held(cargo))}",cargo.Price==0 && !cargo.Gift ? Cue.Raid : Cue.Delivery);
                if(cargo.Owner!=cargo.Partner) NotifyShipment(cargo.Partner,$"Получено · {ListGoods(LoadOf(cargo))}",Cue.Delivery);
            }
            else if (arrived && destination.Ready)
            {
                _shipments.RemoveAt(i);
                foreach (var guard in escorts) guard.Escort = null;
                foreach (var (worker, _) in interceptors)
                    if (worker.Job == UnitJob.Laborer) worker.Status = "Караван ушёл";
                if (cargo.Amount==0) continue;
                if (cargo.Owner!=destination.Owner) NotifyShipment(cargo.Owner, "Караван доставил груз", Cue.Delivery);
                NotifyShipment(destination.Owner, $"Принят груз: {Goods[cargo.Good]}", Cue.Delivery);
            }
            else
            {
                var next = cargo with { Waiting=stuck,Via=Gap(position,goal)<1?null:cargo.Via,X = position.X, Y = position.Y, Amount = cargo.Amount - delivered };
                _shipments[i] = next;
                foreach (var guard in escorts) guard.Escort = next;
                foreach (var item in interceptors) _raidTargets.Add((item.Worker, next));
            }
        }
    }

    private void NotifyShipment(long player, string message, Cue cue = Cue.None)
    {
        if (player == LocalOwner) ShipmentNotice(message, (int)cue);
        else if (_peer != null)
            foreach (var connected in _connectedSeats.Where(x => x.Value == player))
                if (PeerCanReceive(connected.Key)) RpcId(connected.Key, nameof(ShipmentNotice), message, (int)cue);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ShipmentNotice(string message, int cue)
    {
        if (message.Length > 0) _network.Text = message;
        PresentNotice(message, (Cue)cue);
        if (OS.GetCmdlineUserArgs().Any(arg => arg is "--kuzua-smoke" or "--verify-lobby-host" or "--verify-lobby-guest")
            && (Cue)cue is Cue.Delivery or Cue.Raid)
            GD.Print($"KUZUA: seat={LocalOwner}, cargoCue={(Cue)cue}");
    }

    private void TradeWindow()
    {
        var stores = _sites.Select((site, id) => (site, id)).Where(x =>
            FogActive && IsAuthority ? SiteIntel(LocalOwner, x.id) is { Type: (int)SiteType.Warehouse, Ready: true }
            : x.site.Ready && x.site.Type == SiteType.Warehouse && LocalKnowledge(x.site) != SiteKnowledge.Hidden).ToArray();
        var from=new OptionButton();
        var to=new OptionButton();
        foreach (var (site,id) in stores)
        {
            string label=$"{site.Position.X:0}, {site.Position.Y:0}";
            if (site.Owner==LocalOwner) from.AddItem("Склад · "+label,id);
            else to.AddItem(PartyName(site.Owner)+" · "+label,id);
        }
        foreach(var (site,id) in stores.Where(item=>item.site.Owner==LocalOwner))
            to.AddItem($"Свой склад · {site.Position.X:0}, {site.Position.Y:0}",id);
        if (from.ItemCount==0) { from.Free();to.Free(); _network.Text="Нужен действующий склад"; return; }
        var dialog=new AcceptDialog { Title="Рынок", OkButtonText="Закрыть" };
        void Close() { dialog.Hide(); dialog.QueueFree(); }
        dialog.Canceled+=Close;
        dialog.Confirmed+=Close;
        var tabs=new TabContainer { CustomMinimumSize=new Vector2(730,Math.Clamp(Size.Y-205,310,485)) };
        var surface=new StyleBoxFlat {BgColor=new Color("#192925"),ContentMarginLeft=12,ContentMarginRight=12,ContentMarginTop=10,ContentMarginBottom=10};
        surface.SetCornerRadiusAll(6);
        tabs.AddThemeStyleboxOverride("panel",surface);
        tabs.AddThemeStyleboxOverride("tab_selected",new StyleBoxFlat {BgColor=new Color("#34554b"),ContentMarginLeft=16,ContentMarginRight=16,ContentMarginTop=8,ContentMarginBottom=8});
        var trade=Ui.V(10);
        trade.Name="Обмен";
        tabs.AddChild(trade);
        var give=new int[Goods.Length*2];
        var status=Ui.Wrap("",695);
        status.MaxLinesVisible=2;
        var publicOffer=new CheckButton { Text="На доску объявлений" };
        var toll=new CheckButton { Text="Объявление о переработке сырья" };
        var send=Ui.Btn("Предложить обмен",()=>{
            if (_lobbyWaiting) return;
            string order=toll.ButtonPressed?"toll":publicOffer.ButtonPressed?"listing":"basket";
            if (IsAuthority) ApplyOrder(LocalOwner,order,from.GetSelectedId(),to.GetSelectedId(),Vector2.Zero,0,give);
            else RpcId(1,nameof(ReceiveOrder),order,from.GetSelectedId(),to.GetSelectedId(),Vector2.Zero,0,give);
            Close();
        });
        var left=Ui.V(4);
        var right=Ui.V(4);
        Control Column(string heading, OptionButton selector,VBoxContainer rows)
        {
            var list=new ScrollContainer { HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical=SizeFlags.ExpandFill };
            rows.SizeFlagsHorizontal=SizeFlags.ExpandFill;
            list.AddChild(rows);
            var column=Ui.V(5,Ui.Lbl(heading,16,Ui.Gold,true),selector,list);
            column.SizeFlagsHorizontal=SizeFlags.ExpandFill;
            return column;
        }
        var columns=Ui.H(12,Column("Отдаю",from,left),new VSeparator(),Column("Получаю",to,right));
        columns.SizeFlagsVertical=SizeFlags.ExpandFill;
        trade.AddChild(columns);
        var advanceOrder=new CheckButton { Text="Заказать будущий товар" };
        trade.AddChild(advanceOrder);
        trade.AddChild(publicOffer);
        trade.AddChild(toll);
        trade.AddChild(status);
        trade.AddChild(send);
        void UpdateTrade()
        {
            bool gift=!give.Skip(Goods.Length).Any(v=>v>0);
            bool conflict=Enumerable.Range(0,Goods.Length).Any(i=>give[i]>0 && give[i+Goods.Length]>0);
            if(publicOffer.ButtonPressed || toll.ButtonPressed)
            {
                send.Disabled=gift || conflict || !give.Take(Goods.Length).Any(v=>v>0) || !HasMarket(LocalOwner);
                send.Text="Опубликовать";
                status.Text=toll.ButtonPressed?"Слева готовый товар. Справа сырьё и плата. Караван сначала привезёт сырьё.":
                    "Любая контактная держава может принять объявление по этой цене.";
                return;
            }
            bool domestic=to.Selected>=0 && _sites[to.GetSelectedId()].Owner==LocalOwner;
            bool same=domestic && from.GetSelectedId()==to.GetSelectedId();
            send.Disabled=conflict || !give.Take(Goods.Length).Any(v=>v>0) || to.Selected<0 ||
                same || (domestic ? !gift : !HasMarket(LocalOwner));
            send.Text=domestic ? "Перевезти" : gift ? "Подарить" : "Предложить обмен";
            status.Text=same ? "Выберите другой склад" :
                !domestic && !HasMarket(LocalOwner)?"Постройте рынок для отправки караванов." :
                to.Selected<0 ? "Нет доступного партнёра" : conflict ? "Укажите товар только с одной стороны." :
                $"В одну сторону ≈ {Math.Ceiling(ShipmentDuration(_sites[from.GetSelectedId()].Position,_sites[to.GetSelectedId()].Position))} с";
        }
        void Line(VBoxContainer rows,int g,bool mine)
        {
            var depot=_sites[from.GetSelectedId()];
            int index=mine?g:g+Goods.Length;
            int limit=mine?(toll.ButtonPressed?Capacity:FreeStock(depot,g)):MaxCargo;
            var edit=new LineEdit { Text="0", SelectAllOnFocus=true, Alignment=HorizontalAlignment.Right, MaxLength=7,
                CustomMinimumSize=new Vector2(78,32),Editable=limit>0,TooltipText=mine?"Сколько отдать":"Сколько запросить" };
            var picture=new TextureRect {Texture=GoodsPicture(g),StretchMode=TextureRect.StretchModeEnum.KeepCentered};
            var name=Ui.Lbl(Goods[g],13);
            name.SizeFlagsHorizontal=SizeFlags.ExpandFill;
            name.TextOverrunBehavior=TextServer.OverrunBehavior.TrimEllipsis;
            name.TooltipText=Goods[g];
            var number=Ui.Lbl(mine && !toll.ButtonPressed?(limit==depot.Stock[g]?limit.ToString():$"{limit}/{depot.Stock[g]}"):"",14,Ui.Gold,true);
            number.TooltipText="Свободно / всего";
            var line=Ui.H(6,picture,name,number,edit);
            var panel=new PanelContainer();
            panel.AddChild(line);
            rows.AddChild(panel);
            var style=new StyleBoxFlat {ContentMarginLeft=8,ContentMarginRight=5,ContentMarginTop=4,ContentMarginBottom=4};
            style.SetCornerRadiusAll(6);
            panel.AddThemeStyleboxOverride("panel",style);
            void Change(string value)
            {
                int n=int.TryParse(value,out var typed)?Math.Clamp(typed,0,limit):0;
                if (value!="" && value!=n.ToString()) { edit.Text=n.ToString(); edit.CaretColumn=edit.Text.Length; }
                give[index]=n;
                style.BgColor=new Color(n==0?"#243533":mine?"#66502d":"#185846");
                style.BorderColor=new Color(mine?"#f6c36b":"#6fe4b2");
                style.SetBorderWidthAll(n==0?0:1);
                UpdateTrade();
            }
            edit.TextChanged+=Change;
            edit.FocusExited+=()=>edit.Text=give[index].ToString();
            Change("0");
            if(OS.GetCmdlineUserArgs().Contains("--capture-trade") && (mine?g==0:g==1))
            {
                edit.Text=mine?"4":"2";
                Change(edit.Text);
            }
        }
        void Refresh()
        {
            Array.Clear(give);
            foreach(var parent in new[]{left,right})
                foreach(var child in parent.GetChildren()) {parent.RemoveChild(child);child.QueueFree();}
            int target=to.GetSelectedId();
            bool domestic=to.Selected>=0 && _sites[target].Owner==LocalOwner;
            advanceOrder.Visible=!domestic && !publicOffer.ButtonPressed;
            int mask=to.Selected<0?0:IsAuthority?StockMask(_sites[target]):_marketGoods.GetValueOrDefault(target);
            for(int i=0;i<Goods.Length;i++)
            {
                if (toll.ButtonPressed ? Recipes.Values.Any(recipe=>recipe.Output==i) : _sites[from.GetSelectedId()].Stock[i]>0) Line(left,i,true);
                if (toll.ButtonPressed || publicOffer.ButtonPressed || !domestic && (advanceOrder.ButtonPressed || (mask&(1<<i))!=0)) Line(right,i,false);
            }
            UpdateTrade();
        }
        var deals=_offers.Where(o=>o.Public || _sites[o.To].Owner==LocalOwner || _sites[o.From].Owner==LocalOwner).ToArray();
        if(deals.Length>0)
        {
            var scroll=new ScrollContainer {Name=$"Предложения ({deals.Length})"};
            var list=Ui.V(10);
            scroll.AddChild(list);
            tabs.AddChild(scroll);
            foreach(var o in deals)
            {
                if(o.Public)
                {
                    bool own=_sites[o.From].Owner==LocalOwner;
                    list.AddChild(Ui.Card(Ui.V(6,
                        Ui.Lbl(PartyName(_sites[o.From].Owner)+(o.Toll?" · переработка сырья":" · объявление"),16,Ui.Gold,true),
                        Ui.Wrap(ListGoods(GoodsOut(o))+" за "+ListGoods(GoodsIn(o)),640),
                        Ui.Btn(own?"Снять":"Принять с выбранного склада",()=>{
                            Send(own?"withdraw":"accept",o.Id,from.GetSelectedId(),Vector2.Zero);
                            Close();
                        })),10));
                    continue;
                }
                bool incoming=_sites[o.To].Owner==LocalOwner;
                Button Reply(string label,string action)=>Ui.Btn(label,()=>{ Send(action,o.Id,0,Vector2.Zero);Close(); });
                var yes=Reply("Принять","accept");
                yes.Disabled=!HasGoods(_sites[o.To],GoodsIn(o));
                yes.TooltipText=yes.Disabled?"Недостаточно свободного товара":"Ответный груз будет зарезервирован";
                var actions=Ui.H(8,yes,Reply("Обмануть","deceive"),Reply("Отклонить","decline"));
                if(!incoming){actions.Free();actions=Ui.H(8,Reply("Отозвать","withdraw"));}
                list.AddChild(Ui.Card(Ui.V(6,Ui.Lbl(PartyName(_sites[o.From].Owner)+" → "+PartyName(_sites[o.To].Owner),16,Ui.Gold,true),
                    Ui.Wrap("Отдаю   "+ListGoods(incoming?GoodsIn(o):GoodsOut(o)),640),
                    Ui.Wrap("Получаю   "+ListGoods(incoming?GoodsOut(o):GoodsIn(o)),640),actions),10));
            }
            if(deals.Any(o=>_sites[o.To].Owner==LocalOwner)) tabs.CurrentTab=1;
        }
        advanceOrder.Toggled+=_=>Refresh();
        publicOffer.Toggled+=_=>Refresh();
        toll.Toggled+=_=>Refresh();
        from.ItemSelected+=_=>Refresh();
        to.ItemSelected+=_=>Refresh();
        Refresh();
        dialog.AddChild(tabs);
        AddChild(dialog);
        dialog.PopupCentered();
    }
    private const float CaravanSpeed = 52;

    private double ShipmentDuration(Vector2 from, Vector2 to)
    {
        to = Near(from, to);
        const int steps = 32;
        double seconds = 0;
        double step = from.DistanceTo(to) / (steps * CaravanSpeed);
        for (int i = 0; i < steps; i++) seconds += step / TravelSpeed(from.Lerp(to, (i + .5f) / steps));
        return seconds;
    }

    private void SyncWorld(double delta)
    {
        if (_peer == null || !IsAuthority || _lobbyWaiting || Multiplayer.GetPeers().Length == 0) return;
        _sendClock += delta;
        if (_sendClock < .1) return;
        _sendClock = 0;
        foreach (var connection in _connectedSeats)
        {
            if (!PeerCanReceive(connection.Key)) continue;
            long peer = connection.Value;
            RefreshSurvey(peer);
            var snapshot = new Snapshot(_map, peer,
                _sites.Select((_, index) => SiteIntel(peer, index)).ToArray(),
                _workers.Select(w => WorkerFor(peer, w)).ToArray(),
                _shipments.Where(s => s.Owner == peer || s.Partner==peer || Observes(peer, PositionOf(s)))
                    .Select(s => s.Partner==peer ? s : s.Owner == peer ? s with { Price=0,Reserve=null } : s with { Load=null,Reserve=null,Via=null,Origin=-1,Partner=0,Price=0,Want=-1, Amount = 0, Good = 0, Passengers=null, Landing=null, Follow=0, CoursePoint=null }).ToArray(), SurveyFor(peer).Area,new(),
                _offers.Where(o=>_sites[o.From].Owner==peer || _sites[o.To].Owner==peer ||
                    o.Public && SiteIntel(peer,o.From)!=null).ToArray(),
                Enumerable.Range(0,_sites.Count).Where(i=>_sites[i].Type==SiteType.Warehouse && SiteIntel(peer,i)!=null)
                    .ToDictionary(i=>i,i=>StockMask(_sites[i])));
            using var bytes = new MemoryStream();
            using (var compressor = new BrotliStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
                JsonSerializer.Serialize(compressor, snapshot);
            RpcId(connection.Key, nameof(ReceiveWorld), bytes.ToArray());
        }
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    private void ReceiveWorld(byte[] data)
    {
        if (IsAuthority || _lobbyWaiting) return;
        using var bytes = new MemoryStream(data);
        using var decompressor = new BrotliStream(bytes, CompressionMode.Decompress);
        if (JsonSerializer.Deserialize<Snapshot>(decompressor) is not { } world) return;
        _clientSeat = world.Seat;
        if (_map != world.Map)
        {
            _map = world.Map;
            ResetTerrain();
        }
        for (int i = 0; i < world.Sites.Length; i++)
        {
            var item = world.Sites[i];
            if (item == null)
            {
                if (i == _sites.Count) _sites.Add(new Site(SiteType.Forest, Vector2.Zero, false) { Owner = 0 });
                _sites[i].Knowledge = SiteKnowledge.Hidden;
                continue;
            }
            if (i == _sites.Count) _sites.Add(new Site((SiteType)item.Type, new Vector2(item.X, item.Y)));
            if (_sites[i].Type != (SiteType)item.Type || _sites[i].Position != new Vector2(item.X, item.Y))
            {
                if (_siteModels.Remove(_sites[i], out var oldModel)) oldModel.Node.QueueFree();
                _sites[i] = new Site((SiteType)item.Type, new Vector2(item.X, item.Y));
            }
            var site = _sites[i];
            site.Ready = item.Ready;
            site.Owner = item.Owner;
            site.Remaining = item.Remaining;
            site.Knowledge = item.Knowledge;
            site.Rally = item.Rally?.Vector;
            site.Recruits.Clear();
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
            site.Yard=item.Yard;site.Open=item.Open;site.Active=item.Active;
            Array.Clear(site.Stock);
            item.Stock.CopyTo(site.Stock, 0);
        }
        if (world.Survey is { Length: FogWidth * FogHeight }) ShowSurvey(world.Survey);
        for (int i = 0; i < world.Workers.Length; i++)
        {
            var item = world.Workers[i];
            if (i == _workers.Count) _workers.Add(new Worker(Vector2.Zero));
            var worker = _workers[i];
            if ((worker.Job != item.Job || worker.Owner != item.Owner) && _people.Remove(worker, out var oldModel))
                oldModel.Root.QueueFree();
            worker.Position = new Vector2(item.X, item.Y);
            worker.Owner = item.Owner;
            worker.Status = item.Status;
            worker.Amount = item.Amount;
            worker.Cargo = item.Cargo;
            worker.Job = item.Job;
            worker.Health = item.Health;
            worker.Aboard = item.Aboard;
            worker.ObservedAction = item.Action;
            worker.Source=item.Owner==LocalOwner && item.SupplyFrom>=0 && item.SupplyFrom<_sites.Count ? _sites[item.SupplyFrom] : null;
            worker.Destination=item.Owner==LocalOwner && item.SupplyTo>=0 && item.SupplyTo<_sites.Count ? _sites[item.SupplyTo] : null;
        }
        _shipments.Clear();
        _shipments.AddRange(world.Shipments);
        _marketGoods=world.Market;
        _offers.Clear();
        _offers.AddRange(world.Offers);
        if (!_initialNetworkView && _sites.FirstOrDefault(s => s.Owner == LocalOwner && s.Type == SiteType.Warehouse) is { } home)
        {
            _focus = home.Position;
            _initialNetworkView = true;
        }
    }
}
