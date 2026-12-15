using IH.Core;
using IH.Shared;

namespace IH.Tests;

public class AccumulatedPlanTests
{
    private static TradeSide Terms(DealKind kind, int value = 1, int turns = 0) => new()
    {
        Clauses = new[] { new DealClause { Kind = (byte)kind, Value = value, Turns = turns } },
    };

    private static string? Offer(Game g, int from, int to, TradeSide offered, TradeSide? requested = null, int replace = 0, int amend = 0) =>
        g.Execute(from, new GameCommand(CmdType.OfferContract, to, replace, amend, TradeTerms.Encode(offered, requested ?? new TradeSide())));

    private static Game Diplomacy()
    {
        var g = GameTests.New(2, 0);
        g.Rel(0, 1).Met = true;
        return g;
    }

    private static void Breach(Game g)
    {
        Assert.Null(Offer(g, 0, 1, Terms(DealKind.NonAggression)));
        int contract = g.S.Contracts.Single().Terms.Id;
        Assert.Null(g.Execute(0, new GameCommand(CmdType.ManageContract, contract, (int)ContractAction.Breach)));
    }

    [Fact]
    public void Cancel_ready_is_bound_to_the_global_turn_and_does_not_reset_moves()
    {
        var g = Diplomacy();
        int turn = g.S.Turn;
        var unit = g.UnitsOf(0).First();
        unit.Moves = 0;
        Assert.Null(g.Execute(0, new GameCommand(CmdType.EndTurn)));
        Assert.True(g.P(0).EndedTurn);
        Assert.NotNull(g.Execute(0, new GameCommand(CmdType.CancelEndTurn, turn - 1)));
        Assert.True(g.P(0).EndedTurn);
        Assert.Null(g.Execute(0, new GameCommand(CmdType.CancelEndTurn, turn)));
        Assert.False(g.BuildView(0).Players.Single(p => p.Id == 0).EndedTurn);
        Assert.Equal(turn, g.S.Turn);
        Assert.Equal(0, unit.Moves);
        Assert.Null(g.Execute(0, new GameCommand(CmdType.EndTurn)));
        Assert.Null(g.Execute(1, new GameCommand(CmdType.EndTurn)));
        Assert.NotNull(g.Execute(0, new GameCommand(CmdType.CancelEndTurn, turn)));
        g.S.Settings.Simultaneous = false;
        Assert.NotNull(g.Execute(0, new GameCommand(CmdType.CancelEndTurn, g.S.Turn)));
    }

    [Fact]
    public void Forgiveness_is_an_atomic_trade_and_never_forgives_new_violations()
    {
        var g = Diplomacy();
        Breach(g);
        Assert.Null(Offer(g, 1, 0, Terms(DealKind.WaiveClaims), new TradeSide { Gold = 7 }));
        var proposal = Assert.Single(g.S.Proposals);
        int firstClaim = Assert.Single(proposal.OfferedClaims);
        Breach(g);
        g = new Game(SaveGame.FromJson<GameState>(SaveGame.ToJson(g.S)));
        int gold = g.P(1).Gold;
        Assert.Null(g.Execute(0, new GameCommand(CmdType.Respond, proposal.Id, 1)));
        Assert.Equal(gold + 7, g.P(1).Gold);
        Assert.True(g.P(0).HasBreachedContract);
        Assert.DoesNotContain(g.P(0).ReputationClaims!.Events, e => e.Id == firstClaim);
        Assert.Single(g.P(0).ReputationClaims!.Events.Where(e => e.Victim == 1));
        Assert.True(g.BuildView(1).Players.Single(p => p.Id == 0).HasClaim);
        Assert.Empty(g.S.Contracts);
    }

    [Fact]
    public void Stale_forgiveness_cannot_charge_the_counterparty()
    {
        var g = Diplomacy();
        Breach(g);
        Assert.Null(Offer(g, 1, 0, Terms(DealKind.WaiveClaims), new TradeSide { Gold = 7 }));
        int proposal = Assert.Single(g.S.Proposals).Id;
        Assert.Null(g.Execute(1, new GameCommand(CmdType.WaiveClaims, 0)));
        int a = g.P(0).Gold, b = g.P(1).Gold;
        Assert.NotNull(g.Execute(0, new GameCommand(CmdType.Respond, proposal, 1)));
        Assert.Equal(a, g.P(0).Gold);
        Assert.Equal(b, g.P(1).Gold);
    }

    [Fact]
    public void Forgiveness_can_be_a_gift_or_a_requested_condition()
    {
        var g = Diplomacy();
        Breach(g);
        Assert.Null(Offer(g, 1, 0, Terms(DealKind.WaiveClaims)));
        Assert.False(g.P(0).HasBreachedContract);
        Assert.Empty(g.S.Proposals);
        Breach(g);
        Assert.Null(Offer(g, 0, 1, new TradeSide { Gold = 3 }, Terms(DealKind.WaiveClaims)));
        int id = Assert.Single(g.S.Proposals).Id;
        Assert.True(g.P(0).HasBreachedContract);
        Assert.Null(g.Execute(1, new GameCommand(CmdType.Respond, id, 1)));
        Assert.False(g.P(0).HasBreachedContract);
    }

    [Fact]
    public void Outgoing_edit_replaces_only_after_successful_validation()
    {
        var g = Diplomacy();
        Assert.Null(Offer(g, 0, 1, new TradeSide { Gold = 4 }, new TradeSide { Favor = 1 }));
        var original = Assert.Single(g.S.Proposals);
        Assert.NotNull(Offer(g, 0, 1, new TradeSide { Gold = 9999 }, new TradeSide { Favor = 1 }, replace: original.Id));
        Assert.Same(original, Assert.Single(g.S.Proposals));
        Assert.Null(Offer(g, 0, 1, new TradeSide { Gold = 6 }, new TradeSide { Favor = 1 }, replace: original.Id));
        var updated = Assert.Single(g.S.Proposals);
        Assert.NotEqual(original.Id, updated.Id);
        Assert.Equal(6, updated.Offered.Gold);
        Assert.NotNull(g.Execute(1, new GameCommand(CmdType.Respond, original.Id, 1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void One_time_forgiveness_does_not_require_a_recurring_contract_slot(bool paid)
    {
        var g = Diplomacy();
        g.P(0).Gold = 1000;
        Breach(g);
        for (int i = 0; i < 32; i++) Assert.Null(Offer(g, 0, 1, Terms(DealKind.GoldPerTurn, 1)));
        Assert.Null(Offer(g, 1, 0, Terms(DealKind.WaiveClaims), paid ? new TradeSide { Gold = 5 } : null));
        if (paid) Assert.Null(g.Execute(0, new GameCommand(CmdType.Respond, Assert.Single(g.S.Proposals).Id, 1)));
        Assert.False(g.P(0).HasBreachedContract);
        Assert.Equal(32, g.S.Contracts.Count);
    }

    [Fact]
    public void Ai_evaluates_the_obligations_lost_when_a_contract_is_amended()
    {
        var g = GameTests.New(1, 1);
        g.Rel(0, 1).Met = true;
        g.P(0).Gold = 1000;
        Assert.Null(Offer(g, 0, 1, Terms(DealKind.GoldPerTurn, 100)));
        int old = Assert.Single(g.S.Contracts).Terms.Id;
        Assert.Null(Offer(g, 0, 1, new TradeSide { Gold = 1 }, amend: old));
        Assert.Equal(old, Assert.Single(g.S.Contracts).Terms.Id);
        Assert.Equal(1000, g.P(0).Gold);
        Assert.Null(Offer(g, 0, 1, Terms(DealKind.GoldPerTurn, 110), amend: old));
        Assert.NotEqual(old, Assert.Single(g.S.Contracts).Terms.Id);
    }

    [Fact]
    public void Active_contract_stays_until_the_amendment_is_accepted()
    {
        var g = Diplomacy();
        Assert.Null(Offer(g, 0, 1, Terms(DealKind.Passage)));
        int original = Assert.Single(g.S.Contracts).Terms.Id;
        Assert.Null(Offer(g, 0, 1, Terms(DealKind.GoldPerTurn, 3, 5), amend: original));
        int proposal = Assert.Single(g.S.Proposals).Id;
        Assert.True(g.AllowsPassage(0, 1));
        Assert.Null(g.Execute(1, new GameCommand(CmdType.Respond, proposal, 0)));
        Assert.True(g.AllowsPassage(0, 1));
        Assert.Null(Offer(g, 0, 1, Terms(DealKind.GoldPerTurn, 3, 5), amend: original));
        proposal = Assert.Single(g.S.Proposals).Id;
        g = new Game(SaveGame.FromJson<GameState>(SaveGame.ToJson(g.S)));
        Assert.True(g.AllowsPassage(0, 1));
        Assert.Null(g.Execute(1, new GameCommand(CmdType.Respond, proposal, 1)));
        Assert.False(g.AllowsPassage(0, 1));
        Assert.Equal(DealKind.GoldPerTurn, (DealKind)Assert.Single(Assert.Single(g.S.Contracts).Terms.Offered).Kind);
        Assert.Equal(-1, g.P(0).Reputation);
    }

    [Fact]
    public void Accepted_route_is_saved_and_stops_instead_of_replanning()
    {
        var g = Diplomacy();
        foreach (ref var tile in g.S.Tiles.AsSpan())
        { tile.Terrain = Terrain.Grassland; tile.Relief = Relief.Flat; tile.Forest = false; }
        var unit = g.UnitsOf(0).First(u => u.Def.Id == "warrior");
        int start = unit.Tile;
        var route = g.Grid.Range(start, 3).Where(t => g.Grid.Distance(start, t) == 3)
            .Select(t => g.PathFor(unit, t)).First(path => path is { Count: 3 })!;
        for (int i = 0; i < g.Grid.Count; i++) g.P(0).KnownTiles[i] = g.S.Tiles[i].Pack() | TileData.ExploredBit;
        unit.Moves = 0;
        Assert.Null(g.Execute(0, new GameCommand(CmdType.MoveUnit, unit.Id, route[^1], s: MovementRoute.Encode(route))));
        Assert.Equal(route, unit.Route);
        g = new Game(SaveGame.FromJson<GameState>(SaveGame.ToJson(g.S)));
        unit = g.S.Units[unit.Id];
        Assert.Equal(route, unit.Route);
        g.S.Tiles[route[0]].Relief = Relief.Mountain;
        g.ForceEndTurn(0); g.ForceEndTurn(1);
        Assert.Equal(start, unit.Tile);
        Assert.Equal(-1, unit.Goto);
        Assert.Empty(unit.Route);
    }

    [Fact]
    public void Peaceful_trespass_notifies_the_owner_without_war()
    {
        var g = Diplomacy();
        var unit = g.UnitsOf(0).First(u => u.Def.Id == "warrior");
        int target = g.Grid.Nb[unit.Tile].First(t => g.At(t).Count == 0);
        g.S.Tiles[target] = new TileData { Terrain = Terrain.Grassland, Owner = 1, CityId = -1 };
        Assert.Null(g.Execute(0, new GameCommand(CmdType.MoveUnit, unit.Id, target)));
        Assert.Equal(target, unit.Tile);
        Assert.False(g.AtWar(0, 1));
        Assert.Contains(g.Events, e => e.OnlyPlayer == 1 && e.Dto.Type == EventKind.ContractHarm);
    }

    [Fact]
    public void All_recruits_consume_one_resident_at_spawn_without_an_extra_housing_slot()
    {
        var g = Diplomacy();
        var settler = g.UnitsOf(0).Single(u => u.Def.Role == UnitRole.Settler);
        Assert.Null(g.Execute(0, new GameCommand(CmdType.FoundCity, settler.Id)));
        var city = g.CitiesOf(0).Single();
        city.Pop = 3;
        g.P(0).Gold = 999;
        Assert.Equal(g.CityHousingCapacity(city), g.HousingUsed(g.P(0)));
        int used = g.HousingUsed(g.P(0));
        Assert.Null(g.Execute(0, new GameCommand(CmdType.SetProduction, city.Id, s: "u:worker")));
        Assert.Equal(3, city.Pop);
        Assert.Null(g.Execute(0, new GameCommand(CmdType.Buy, city.Id, s: "u:worker")));
        Assert.Equal(2, city.Pop);
        Assert.Equal(used, g.HousingUsed(g.P(0)));
        Assert.Equal("Строитель", Rules.Units[Rules.UnitIndex("worker")].Name);
        Assert.Null(g.Execute(0, new GameCommand(CmdType.Buy, city.Id, s: "u:warrior")));
        Assert.Equal(1, city.Pop);
        int gold = g.P(0).Gold;
        Assert.NotNull(g.Execute(0, new GameCommand(CmdType.Buy, city.Id, s: "u:warrior")));
        Assert.Equal(gold, g.P(0).Gold);
        Assert.Equal(used, g.HousingUsed(g.P(0)));
    }
}
