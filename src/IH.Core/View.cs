using IH.Shared;

namespace IH.Core;

/// <summary>What one player is allowed to know right now.</summary>
public sealed class PlayerView
{
    public bool[] Visible = Array.Empty<bool>();
    public List<UnitDto> Units = new();
    public PlayerDto[] Players = Array.Empty<PlayerDto>();
    public MeDto Me = new();
}

public sealed partial class Game
{
    /// <summary>Recomputes line of sight and updates the player's fog-of-war memory and first contacts.</summary>
    public bool[] UpdateVisibility(Player p)
    {
        var vis = new bool[S.Tiles.Length];
        if (_sandboxReveal.Contains(p.Id) || (!p.Alive && !p.Neutral)) Array.Fill(vis, true);
        else
        {
            foreach (var u in UnitsOf(p.Id))
            {
                foreach (int t in VisibleFrom(u)) vis[t] = true;
            }
            for (int i = 0; i < S.Tiles.Length; i++)
            {
                if (S.Tiles[i].Owner != p.Id) continue;
                vis[i] = true;
                foreach (int n in Grid.Nb[i]) vis[n] = true;
            }
        }

        for (int i = 0; i < vis.Length; i++)
        {
            if (!vis[i]) { p.KnownTiles[i] &= ~(TileData.VisibleBit | TileData.WeatherMask); continue; }
            RememberVisibleTile(p, i);
        }
        return vis;
    }

    private int SightRadius(Unit u) => u.Def.Sight + (S.Tiles[u.Tile].Relief == Relief.Hills ? 1 : 0);

    private List<int> VisibleFrom(Unit u) => Grid.Range(u.Tile, SightRadius(u));

    private bool ObservesTile(int owner, int tile)
        => _sandboxReveal.Contains(owner) || S.Tiles[tile].Owner == owner
            || Grid.Nb[tile].Any(n => S.Tiles[n].Owner == owner)
            || UnitsOf(owner).Any(observer => Grid.Distance(observer.Tile, tile) <= SightRadius(observer));

    private void RememberVisibleTile(Player p, int idx)
    {
        var t = S.Tiles[idx];
        p.KnownTiles[idx] = Seen(p, t).Pack() | TileData.ExploredBit | TileData.VisibleBit;
        if (t.Owner >= 0 && t.Owner != p.Id) Meet(p.Id, t.Owner);
        if (t.CityId >= 0)
        {
            var c = S.Cities[t.CityId];
            p.KnownCities[c.Id] = c.Owner == p.Id ? CityOwnDto(c) : CityPublicDto(c);
        }
        var here = At(idx);
        for (int k = 0; k < here.Count; k++) if (here[k].Owner != p.Id) Meet(p.Id, here[k].Owner);
    }

    private void Meet(int a, int b)
    {
        if (P(a).Neutral || P(b).Neutral || !P(a).Alive) return;
        Rel(a, b).Met = true;
    }

    public CityDto CityPublicDto(City c) => new()
    {
        Id = c.Id, Owner = c.Owner, Tile = c.Tile, Pop = c.Pop, Radius = c.Radius, Name = c.Name,
        Capital = c.Capital, Religion = c.Religion,
        VisualEra = Rules.EraOf(P(c.Owner).Known, P(c.Owner).Future),
        Buildings = c.Buildings.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
        Houses = Housing.Materials.Select(h => c.HouseCount(h.Material)).ToArray(),
    };

    private CityDto CityOwnDto(City c)
    {
        var d = CityPublicDto(c);
        var p = P(c.Owner);
        d.Detail = new CityDetail
        {
            Food = c.Food, FoodNeed = Rules.FoodToGrow(c.Pop), FoodRate = c.FoodRate, Prod = c.Prod, ProdRate = c.ProdRate,
            Commerce = c.Commerce, Science = (int)Math.Round(c.SciRate), Gold = (int)Math.Round(c.GoldRate),
            Culture = c.Culture, CultureRate = Math.Max(1, (int)Math.Round(c.CulRate)), Happy = c.Happy, Unhappy = c.Unhappy,
            Maint = (int)Math.Round(c.Maint + c.BuildingUpkeep),
            HousingCapacity = CityHousingCapacity(c), EmpireHousingCapacity = p.HousingCapacity, EmpireHousingFree = p.HousingCapacity - p.HousingUsed,
            HasLumberMill = p.HasLumberMill, HasQuarry = p.HasQuarry,
            ManualCitizens = c.CitizenAssignments.Count > 0, Assignable = AvailableCitizenTiles(p, c),
            HouseCosts = Housing.Materials.Select(HouseCost).ToArray(), HousePlaces = Housing.Materials.Select(HousePlaces).ToArray(),
            Queue = c.Queue.ToArray(), Buildings = c.Buildings.OrderBy(x => x).ToArray(), Worked = c.Worked.ToArray(),
            Buffs = c.Buffs.Where(b => b.Until > S.Turn).Select(b => b.Stat == "Happy"
                ? $"Довольство +{b.Amount} (ещё {b.Until - S.Turn} х.)"
                : $"{b.Stat switch { "Food" => "пища", "Prod" => "производство", "Sci" => "наука", "Gold" => "золото", _ => "культура" }} +{b.Amount}% (ещё {b.Until - S.Turn} х.)").ToArray(),
            Pressure = c.Pressure.OrderByDescending(x => x.Value).SelectMany(x => new[] { x.Key, x.Value }).ToArray(),
        };
        return d;
    }

    public UnitDto ToDto(Unit u, bool own) => new()
    {
        Expires = u.Expires > 0 ? Math.Max(1, u.Expires - S.Turn) : 0, Shield = u.ShieldUntil > S.Turn ? u.ShieldPct : 0,
        Id = u.Id, Owner = u.Owner, Type = u.Type, Tile = u.Tile, Hp = u.Hp, Moves = own ? u.Moves : 0,
        WorkTurns = own ? u.WorkTurns : 0, Goto = own ? u.Goto : -1, Work = (byte)u.Work, Fortified = u.Fortified,
        AutoExplore = own && u.AutoExplore,
    };

    private bool Spotted(Unit hidden, int viewer)
    {
        foreach (int t in Grid.Range(hidden.Tile, 1))
        {
            if (S.Tiles[t].CityId >= 0 && S.Cities[S.Tiles[t].CityId].Owner == viewer) return true;
            var here = At(t);
            for (int i = 0; i < here.Count; i++) if (here[i].Owner == viewer) return true;
        }
        return false;
    }

    public int Score(Player p)
    {
        int land = 0;
        for (int i = 0; i < S.Tiles.Length; i++) if (S.Tiles[i].Owner == p.Id) land++;
        return CitiesOf(p.Id).Sum(c => c.Pop * 2 + 5) + p.TechCount * 3 + land / 2;
    }

    /// <summary>Builds the fog-of-war filtered view the server is allowed to send to this player.</summary>
    public PlayerView BuildView(int pid)
    {
        var p = P(pid);
        if (p.Alive && !p.Neutral) RefreshEconomy(p);
        var view = new PlayerView { Visible = UpdateVisibility(p) };

        foreach (var u in S.Units.Values)
        {
            if (!view.Visible[u.Tile]) continue;
            // stealth: a hidden enemy is reported only to players who have something right next to it
            if (u.Owner != pid && u.Def.X.Stealth && p.Alive && !_sandboxReveal.Contains(pid) && !Spotted(u, pid)) continue;
            view.Units.Add(ToDto(u, u.Owner == pid));
        }

        view.Players = S.Players.Select(o =>
        {
            var rel = o.Id == pid ? null : Rel(pid, o.Id);
            bool met = o.Id == pid || rel!.Met || !p.Alive;
            var access = GrantedBy(o, p);
            bool economy = access.HasFlag(StatAccess.Economy);
            bool development = access.HasFlag(StatAccess.Development);
            bool territory = access.HasFlag(StatAccess.Territory);
            if ((economy || development) && o.Id != pid && o.Alive && !o.Neutral) RefreshEconomy(o);
            return new PlayerDto
            {
                // a civilisation nobody has met yet stays anonymous
                Id = o.Id, Name = met || o.Neutral ? o.Name : "Неизвестная цивилизация", Color = o.Color, AI = o.IsAI, Alive = o.Alive, Neutral = o.Neutral,
                Connected = o.Connected, EndedTurn = o.EndedTurn, Met = met,
                Reputation = o.Reputation, HasBreachedContract = o.HasBreachedContract,
                Friendly = rel?.Friendly == true, GuaranteesPeace = GuaranteesNonAggression(pid, o.Id),
                PeaceGuaranteed = GuaranteesNonAggression(o.Id, pid), HasClaim = OwesClaim(o, pid), TheyHaveClaim = OwesClaim(p, o.Id),
                ParticipantName = !o.IsAI && !o.Neutral ? o.Name : "",
                SharedStats = (byte)access, SharingStats = (byte)GrantedBy(p, o),
                Score = territory ? Score(o) : -1, Cities = territory ? CitiesOf(o.Id).Count() : -1,
                Era = development ? Rules.EraOf(o.Known, o.Future) : -1, Techs = development ? o.TechCount : -1,
                Gold = economy ? o.Gold : -1, GoldRate = economy ? ProjectedGold(o) : 0,
                SharedScience = development ? (int)Math.Round(o.SciRate + o.EchoBonus) : 0,
                SharedCulture = development ? (int)Math.Round(o.CultureRate) : 0,
                Allied = Allied(pid, o.Id), Embargo = p.Embargoes.Contains(o.Id), Embargoed = o.Embargoes.Contains(pid),
                AtWar = o.Id != pid && AtWar(pid, o.Id), OpenBorders = rel != null && AllowsPassage(o.Id, pid),
            };
        }).ToArray();

        view.Me = new MeDto
        {
            Gold = p.Gold, GoldRate = ProjectedGold(p), SciRate = (int)Math.Round(p.SciRate + p.EchoBonus), Slider = p.Slider,
            IncomeLines = BuildIncomeLines(p),
            Contracts = S.Contracts.Where(c => c.Terms.From == pid || c.Terms.To == pid)
                .Select(c => new ContractDto { Id = c.Terms.Id, From = c.Terms.From, To = c.Terms.To,
                    Started = c.Terms.Started, EndRequestedBy = c.Terms.EndRequestedBy,
                    Offered = LiveClauses(c, c.Terms.From), Requested = LiveClauses(c, c.Terms.To) }).ToArray(),
            ResearchProgress = p.ResearchProgress, EchoBonus = (int)Math.Round(p.EchoBonus),
            Income = (int)Math.Round(p.Income), UnitUpkeep = (int)Math.Round(p.UnitUpkeep),
            BuildingUpkeep = (int)Math.Round(p.BuildingUpkeep), CityMaint = (int)Math.Round(p.CityMaint),
            RoadUpkeep = (int)Math.Round(p.RoadUpkeep), StrainCost = (int)Math.Round(p.StrainCost),
            Research = p.Research ?? "", Known = p.Known.OrderBy(x => x).ToArray(), Future = (int[])p.Future.Clone(),
            ResearchPlan = p.ResearchQueue.ToArray(), CivicPlan = p.CivicQueue.ToArray(),
            Itr = (float)p.Itr, Pressure = (float)p.Pressure, Lag = (float)p.Lag, SciMult = (float)p.SciMult,
            CulMult = (float)p.CulMult, UpkeepMult = (float)p.UpkeepMult, Sprawl = (float)p.Sprawl,
            Available = Rules.AvailableTechs(p.Known, p.Future)
                .Select(t => new TechCostDto { Id = t.Id, BaseCost = t.Cost, Cost = AntiSnowball.TechCost(this, p, t) }).ToArray(),
            Proposals = S.Proposals.Where(x => x.Expires > S.Turn && (x.To == pid || x.From == pid))
                .Select(x => new ProposalDto { Id = x.Id, From = x.From, To = x.To, Kind = (byte)x.Kind, Expires = x.Expires,
                    Offered = x.Offered, Requested = x.Requested, ReplacesContract = x.ReplacesContract }).ToArray(),
            LuxuryAgreements = S.LuxuryAgreements.Where(x => (x.To == pid || x.From == pid) && ValidLuxuryAgreement(x)).ToArray(),
            DefenseCalls = S.DefenseCalls.Where(x => x.Recipient == pid && ValidDefenseCall(x))
                .Select(x => new DefenseCallDto { Id = x.Id, Ally = x.Ally, Aggressor = x.Aggressor, Expires = x.Expires,
                    AggressorName = P(x.Aggressor).Name }).ToArray(),
            Espionage = p.Espionage.Select(x => new EspionageDto { Target = x.Target, Completes = x.Completes, Observed = x.Observed,
                Expires = x.Expires, Gold = x.Gold, GoldRate = x.GoldRate, Era = x.Era, Techs = x.Techs }).ToArray(),
            Demo = Demographics(p),
            Nodes = p.Nodes.OrderBy(x => x).ToArray(),
            CivicCosts = Rules.AvailableCivics(p.Civics, p.CivicLevel)
                .Select(c => new TechCostDto { Id = c.Id, BaseCost = c.Cost, Cost = AntiSnowball.CivicCost(this, p, c) }).ToArray(),
            NodeCosts = Rules.Branches.SelectMany(b => b.Nodes).Where(n => !p.Nodes.Contains(n.Id))
                .Select(n => new TechCostDto { Id = n.Id, BaseCost = n.Cost, Cost = AntiSnowball.NodeCost(this, p, n) }).ToArray(),
            TradeLuxuries = p.TradeLuxuries, WarWeariness = p.WarWeariness, Brethren = p.Brethren, StateReligion = StateReligion(pid),
            Power = Rules.Branches.Select(b => p.Power.GetValueOrDefault(b.Id)).ToArray(),
            PowerRate = Rules.Branches.Select(b => p.PowerRate.GetValueOrDefault(b.Id)).ToArray(),
            Cooldowns = Rules.Actions.Select(a => Math.Max(0, p.Cooldowns.GetValueOrDefault(a.Id) - S.Turn)).ToArray(),
            BranchCurrent = Rules.Branches.Select(b => p.BranchCurrent.GetValueOrDefault(b.Id) ?? "").ToArray(),
            BranchProgress = Rules.Branches.Select(b => p.BranchProgress.GetValueOrDefault(b.Id)).ToArray(),
            BranchRate = Rules.Branches.Select(b => (int)Math.Round(p.BranchRate.GetValueOrDefault(b.Id))).ToArray(),
            Civic = p.Civic ?? "", Civics = p.Civics.OrderBy(x => x).ToArray(), CivicProgress = p.CivicProgress, CivicLevel = p.CivicLevel,
            CultureRate = (int)Math.Round(p.CultureRate), MyReligion = FoundedBy(pid)?.Id ?? 0,
            Religions = S.Religions.Select(r => new ReligionDto
            {
                Id = r.Id, Name = r.Name, Founder = r.Founder, Belief = r.Belief, HolyCity = r.HolyCity,
                Cities = S.Cities.Values.Count(c => c.Religion == r.Id),
            }).ToArray(),
            Faith = p.Faith, FaithRate = (int)p.FaithRate, Favor = p.Favor, FavorRate = (int)p.FavorRate, Luxuries = p.Luxuries,
            Milestones = Rules.Milestones.Select(m => S.Milestones.TryGetValue(m.Id, out int who) ? who : -1).ToArray(),
            Resolution = S.Resolution ?? "", Proposed = S.Proposed, VotesFor = S.VotesFor, VotesAgainst = S.VotesAgainst,
            Chair = S.Chair, CongressIn = Rules.CongressPeriod - S.Turn % Rules.CongressPeriod,
            Resources = p.Resources.ToArray(), ImportedResources = p.ImportedResources.ToArray(),
            Votes = S.Players.Select(o => S.Votes.GetValueOrDefault(o.Id)).ToArray(),
        };
        return view;
    }

    private DemoDto[] Demographics(Player me)
    {
        var active = Active.ToList();
        if (!active.Contains(me)) return Array.Empty<DemoDto>();
        var land = new int[S.Players.Count];
        for (int i = 0; i < S.Tiles.Length; i++) if (S.Tiles[i].Owner >= 0) land[S.Tiles[i].Owner]++;
        DemoDto Row(string key, Func<Player, double> f, StatAccess category = StatAccess.None)
        {
            var values = active.Where(p => p.Id != me.Id && category != StatAccess.None && GrantedBy(p, me).HasFlag(category))
                .Select(f).ToList();
            double mine = f(me);
            int peers = values.Count;
            if (peers == 0) return new DemoDto { Key = key, Mine = (int)Math.Round(mine) };
            values.Add(mine);
            return new DemoDto
            {
                Key = key, Mine = (int)Math.Round(mine), Best = (int)Math.Round(values.Max()), Worst = (int)Math.Round(values.Min()),
                Avg = (int)Math.Round(values.Average()), Rank = 1 + values.Count(v => v > mine), Peers = peers,
            };
        }
        return new[]
        {
            Row("Наука за ход", p => p.SciRate + p.EchoBonus),
            Row("Уровень науки", p => p.ScienceLevel),
            Row("Доход золота", p => p.GoldRate, StatAccess.Economy),
            Row("Городов", p => CitiesOf(p.Id).Count(), StatAccess.Territory),
            Row("Производство", p => CitiesOf(p.Id).Sum(c => c.ProdRate)),
            Row("Население", p => CitiesOf(p.Id).Sum(c => c.Pop)),
            Row("Территория", p => land[p.Id]),
            Row("Военная мощь", p => Power(p.Id)),
        };
    }
}
