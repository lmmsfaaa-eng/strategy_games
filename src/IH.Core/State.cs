using IH.Shared;

namespace IH.Core;

/// <summary>All tunable Anti-Snowball coefficients. Can be overridden from a JSON file on the server.</summary>
public sealed class BalanceConfig
{
    // ITR = (L_p - median(L_others)) / (median + ItrSmoothing), L = accumulated science level
    public double ItrSmoothing = 120;
    // Leader pressure g = sat((ITR - LeaderDeadzone) / LeaderScale), sat(x) = x / (1 + x), g in [0, 1)
    public double LeaderDeadzone = 0.25;
    public double LeaderScale = 1.0;
    // Readable for old balance files; scientific leadership no longer applies these penalties.
    public double SciencePenalty = 0.45;
    public double CulturePenalty = 0.35;
    public double UpkeepPenalty = 1.2;
    public double SprawlPenalty = 0.5;
    public int BaseHousingPlaces = Housing.BasePlaces;
    public int[] HouseCosts = Housing.Materials.Select(house => house.Cost).ToArray();
    public int[] HousePlaces = Housing.Materials.Select(house => house.Places).ToArray();
    // Laggard bonuses. lag = clamp((-ITR - LagDeadzone) * LagScale, 0, 1)
    public double LagDeadzone = 0.08;
    public double LagScale = 1.6;
    public double CatchUpStrength = 0.85;    // discount = min(MaxDiscount, k * lag * share_of_others_who_know_it)
    public double MaxDiscount = 0.7;
    public double EchoBase = 0.04;           // share of a more advanced contact's science received per turn
    public double EchoOpenBorders = 0.06;    // extra share with an open borders agreement
    public double EchoCap = 0.6;             // cap relative to own science
    public int RainChancePct = 25, ThunderstormChancePct = 5, LightningChancePct = 20, ClayWashChancePct = 10;
    public int ForestFireSpreadPct = 10, ForestFireTurns = 5, ForestRegrowthTurns = 12;
}

public sealed class Unit
{
    public int Id, Owner, Type, Tile, Hp = 100, Moves, WorkTurns, Goto = -1;
    /// <summary>For missionaries: the religion they spread.</summary>
    public int Religion;
    /// <summary>Summoned units vanish on this turn (0 = permanent). A shield adds ShieldPct to defence while the turn is below ShieldUntil.</summary>
    public int Expires, ShieldPct, ShieldUntil;
    public WorkKind Work;
    public bool Fortified, AutoExplore, QueuedRangedAttack;
    public List<int> Route = new();
    public UnitDef Def => Rules.Units[Type];
    public int MaxMoves => Def.Moves * Rules.MovePoint;
}

public sealed class City
{
    public int Id, Owner, Tile, Pop = 1, Food, Prod, Culture, FoundedTurn;
    public string Name = "";
    public bool Capital;
    public List<string> Queue = new();
    /// <summary>Tiles bought with gold; they stay with the city regardless of its cultural radius.</summary>
    public List<int> ExtraTiles = new();
    /// <summary>Majority religion (0 = none) and accumulated pressure per religion id.</summary>
    public int Religion;
    public Dictionary<int, int> Pressure = new();
    /// <summary>Temporary blessings from branch actions.</summary>
    public List<CityBuff> Buffs = new();
    public HashSet<string> Buildings = new();
    public Dictionary<HouseMaterial, int> Houses = new();
    /// <summary>Manually assigned work tiles, in priority order.</summary>
    public List<int> CitizenAssignments = new();
    public int HouseCount(HouseMaterial material) => Houses.GetValueOrDefault(material);
    public bool RemoveHouse(HouseMaterial material)
    {
        int count = HouseCount(material);
        if (count == 0) return false;
        if (count == 1) Houses.Remove(material);
        else Houses[material] = count - 1;
        return true;
    }
    // derived each refresh
    public List<int> Worked = new();
    public int FoodRate, ProdRate, Commerce, Happy, Unhappy;
    public double SciRate, GoldRate, CulRate, Maint, BuildingUpkeep;
    public int Radius => Rules.RadiusForCulture(Culture);
}

public sealed class Player
{
    public int Id, Color;
    public string Name = "";
    public bool IsAI, Alive = true, Neutral, EndedTurn;
    public int Gold = 30, Slider = 70, ResearchProgress;
    public string? Research;
    public List<string> ResearchQueue = new();
    public string? ResearchGoal; // build-21 save migration
    public HashSet<string> Known = new();
    public int[] Future = new int[4];
    public long TechPoints;
    public double SciFrac;
    public int Faith, Favor, Luxuries;
    public Dictionary<int, StatAccess> StatGrants = new();
    public int Reputation = -1, LastReputationCredit = -10;
    public bool HasBreachedContract;
    public ReputationHistory? ReputationClaims;
    public HashSet<int> Embargoes = new();
    public List<EspionageDto> Espionage = new();
    // social institutions
    public HashSet<string> Civics = new();
    public string? Civic;
    public List<string> CivicQueue = new();
    public string? CivicGoal; // build-21 save migration
    public int CivicLevel, CivicProgress;
    public double CultureRate;
    /// <summary>Sum of all adopted institutions (derived every refresh).</summary>
    public Rules.Bonus CivicFx = new();
    // custom branches: known node ids, and per branch id the node in progress, its points and income
    public HashSet<string> Nodes = new();
    public Dictionary<string, string> BranchCurrent = new();
    public Dictionary<string, int> BranchProgress = new();
    public Dictionary<string, double> BranchRate = new();
    public double FaithRate, FavorRate;
    /// <summary>Resources connected by this empire (derived every refresh).</summary>
    public List<int> Resources = new();
    public List<int> ImportedResources = new();
    public bool HasResource(Resource r) => r == Resource.None || Resources.Contains((int)r) || ImportedResources.Contains((int)r);
    /// <summary>Handicap: multiplier on production and commerce (1 = normal). Used for AI difficulty and balance experiments.</summary>
    public double Bonus = 1;
    public bool Connected = true;
    // fog-of-war memory
    public ulong[] KnownTiles = Array.Empty<ulong>();
    public Dictionary<int, CityDto> KnownCities = new();
    // anti-snowball state (recomputed at the end of every global turn)
    public double Itr, Pressure, Lag, Sprawl, SciMult = 1, CulMult = 1, UpkeepMult = 1;
    // derived economy
    public double SciRate, EchoBonus, Income, UnitUpkeep, BuildingUpkeep, CityMaint, RoadUpkeep, StrainCost;
    public int GoldRate;

    public long ScienceLevel => TechPoints + ResearchProgress;
    /// <summary>Cost of everything adopted in the institutions tree and in custom branches.</summary>
    public long CivicPoints, NodePoints;
    /// <summary>Overall development the Anti-Snowball system compares: science first, the other trees at half weight.</summary>
    public long DevLevel => ScienceLevel + (CivicPoints + NodePoints) / 2;
    // derived links between systems
    public int TradeLuxuries, WarWeariness, Brethren;
    /// <summary>Technology, social institution or custom branch node.</summary>
    public bool Has(string? tech) => tech == null || Rules.Satisfied(tech, Known, Future, Civics, CivicLevel, Nodes);
    /// <summary>Action id -> first turn it may be used again.</summary>
    public Dictionary<string, int> Cooldowns = new();
    /// <summary>Branch id -> stored power (mana, spirits...) and its income per turn.</summary>
    public Dictionary<string, int> Power = new(), PowerRate = new();
    public int TechCount => Known.Count + Future.Sum();
    // derived city and empire capacity, sent only to the owner
    public int HousingCapacity, HousingUsed;
    public bool HasLumberMill, HasQuarry;
}

public sealed class CityBuff { public string Stat = ""; public int Amount, Until; }
public sealed class Religion { public int Id, Founder, Belief, HolyCity; public string Name = ""; }
public sealed class Relation { public bool AtWar, OpenBorders, Met, Allied, Friendly; public int SinceTurn; }

public sealed class ReputationHistory
{
    public int Score, LastCredit;
    public bool HasBreached;
    public List<ReputationEvent> Events = new();
}

public sealed class ReputationEvent
{
    public int Id, Turn, Victim = -1;
}
public sealed class Proposal
{
    public int Id, From, To, Expires, ReplacesContract;
    public int[] OfferedClaims = Array.Empty<int>(), RequestedClaims = Array.Empty<int>();
    public ProposalKind Kind;
    public TradeSide Offered = new(), Requested = new();
}

public sealed class ActiveContract
{
    public ContractDto Terms = new();
    public int LastCreditFrom, LastCreditTo;
}

public sealed class DefenseCall
{
    public int Id, Recipient, Ally, Aggressor, Expires;
}

public sealed class GameState
{
    public int ContractFormat;
    public GameSettings Settings = new();
    public BalanceConfig Balance = new();
    public int W, H, Turn = 1, CurrentPlayer, NextId = 1;
    public ulong Rng = 0x9E3779B97F4A7C15;
    // Hosted matches use a private seed. Zero lets standalone simulations derive a reproducible one.
    public ulong WeatherSeed;
    public Dictionary<int, int> ForestRegrowth = new();
    public TileData[] Tiles = Array.Empty<TileData>();
    // Stable iteration survives save/load even when removing units leaves gaps in the IDs.
    public SortedDictionary<int, Unit> Units = new();
    public Dictionary<int, City> Cities = new();
    public List<Player> Players = new();
    public Dictionary<int, Relation> Relations = new();
    public List<Proposal> Proposals = new();
    public List<LuxuryAgreementDto> LuxuryAgreements = new();
    public List<ActiveContract> Contracts = new();
    public List<DefenseCall> DefenseCalls = new();
    /// <summary>World congress: favor spent per candidate this session, and the current chair.</summary>
    public Dictionary<int, int> Votes = new();
    public int Chair = -1;
    /// <summary>Milestone id -> the player who reached it first.</summary>
    public Dictionary<string, int> Milestones = new();
    /// <summary>Resolution in force until the next session (null = none), the one being voted on, and the favor cast.</summary>
    public string? Resolution;
    public string Proposed = Rules.Resolutions[0].Id;
    public int VotesFor, VotesAgainst;
    public List<Religion> Religions = new();
}

public sealed class GameEvent
{
    public EventDto Dto = new();
    /// <summary>Tiles that make the event visible to whoever sees one of them; null = no tile filter.</summary>
    public int[]? Tiles;
    /// <summary>If >= 0 the event is delivered only to this player.</summary>
    public int OnlyPlayer = -1;
}
