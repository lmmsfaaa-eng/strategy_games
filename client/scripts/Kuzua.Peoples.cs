using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    // Save and network order. Keep existing site IDs and seat numbers stable.
    private enum Race { Orcs, Pigfolk, Elves }
    private sealed record People(string Name, string Accent, string Passive,
        SiteType Landmark, string BuildingName, string Effect, string ShortEffect);
    private static readonly People[] Peoples =
    {
        new("Орки", "#e9aa78", "Скорость строительства +25%",
            SiteType.ClanForge, "Клановая кузня",
            "Выпуск стали, инструментов и брони ускоряется на 25%.", "Металлообработка +25%"),
        new("Свинолюди", "#f1cb78", "Ферма даёт 8 мест вместо 6",
            SiteType.CaravanInn, "Караванный двор",
            "Между зданиями строитель носит до 6 единиц вместо 4. С добычи по-прежнему приносит одну.", "До 6 единиц за рейс"),
        new("Эльфы", "#8de0b4", "Обзор разведчиков 370 вместо 290",
            SiteType.WatchTree, "Древо дозора",
            "Обзор вокруг древа 385. Все лесорубы заготавливают древесину на 25% быстрее.", "Дальний обзор · рубка +25%")
    };
    private Race[] _races = new Race[LobbyCapacity];

    private Race RaceOf(long owner) => owner is >= 1 and <= LobbyCapacity ? _races[owner - 1] : Race.Orcs;
    private People PeopleOf(long owner) => Peoples[(int)RaceOf(owner)];
    private static bool IsLandmark(SiteType type) =>
        type is SiteType.ClanForge or SiteType.CaravanInn or SiteType.WatchTree;
    private bool AvailableTo(long owner, SiteType type) =>
        !IsLandmark(type) || PeopleOf(owner).Landmark == type;
    private bool HasLandmark(long owner, SiteType type) =>
        PeopleOf(owner).Landmark == type && _sites.Any(s => s.Owner == owner && s.Type == type && s.Ready);

    private string? LandmarkIssue(long owner, SiteType type)
    {
        if (!IsLandmark(type)) return null;
        if (!AvailableTo(owner,type)) return "Это здание другой расы";
        var existing = _sites.FirstOrDefault(s => s.Owner == owner && s.Type == type);
        if (existing == null) return null;
        return existing.Ready ? "Уже построено" : existing.Wear > 0 ? "Восстановите руины" : "Уже строится";
    }

    private int FarmSlots(long owner) => RaceOf(owner) == Race.Pigfolk ? 8 : 6;
    private double ConstructionRate(long owner) => RaceOf(owner) == Race.Orcs ? 1.25 : 1;
    private int HaulLimit(long owner) => HasLandmark(owner, SiteType.CaravanInn) ? 6 : 4;
    private double MetalRate(long owner, SiteType type) =>
        (type is SiteType.Foundry or SiteType.Toolworks or SiteType.ArmorWorks) && HasLandmark(owner, SiteType.ClanForge) ? 1.25 : 1;
}
