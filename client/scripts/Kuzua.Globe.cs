using Godot;
using System;
using System.Linq;

namespace IH.Client;

public partial class Kuzua
{
    private float ZoomLimit => LargeWorld ? Mathf.Min(24, 65 * Size.Y / Mathf.Max(1, Size.X)) : Mathf.Min(12.7f / (1.24f + .18f * Size.X / Mathf.Max(1, Size.Y)), 21.6f * Size.Y / Mathf.Max(1, Size.X));
    private Vector2 Wrap(Vector2 p) => p.PosMod(MapSize);
    private Vector2 Near(Vector2 origin, Vector2 p) =>
        origin + Wrap(p - origin + MapSize / 2) - MapSize / 2;
    private float GapSquared(Vector2 a, Vector2 b) => a.DistanceSquaredTo(Near(a,b));
    private float Gap(Vector2 a, Vector2 b) => Mathf.Sqrt(GapSquared(a,b));

    private readonly record struct Barrier(Vector2 Center, float Radius, bool Mountain);
    private Barrier[] Obstacles => LargeWorld ? AtlasBarriers : OldBarriers;
    private static readonly Barrier[] AtlasBarriers =
    {
        new(new(6,445),120,false), new(new(381,101),67,false),
        new(new(864,68),82,true), new(new(530,740),100,true),
        new(new(1050,960),180,false), new(new(2140,180),158,false),
        new(new(2620,1000),186,false), new(new(1600,1950),149,false),
        new(new(1100,1550),170,true), new(new(2020,930),172,true),
        new(new(3440,1450),159,true), new(new(2790,1960),160,true)
    };
    private static readonly Barrier[] OldBarriers =
    {
        new(new(6, 445), 79, false), new(new(381, 101), 67, false),
        new(new(864, 68), 82, true), new(new(530, 624), 65, true)
    };

    private bool HasPass(long owner) => _sites.Any(s => s.Owner == owner && s.Ready && s.Type == SiteType.Toolworks);

    private GroundKind Region(Vector2 p)
    {
        if (Bank(p)<=0) return GroundKind.Lake;
        if (Crest(p)>=0) return GroundKind.Peak;
        p = Wrap(p);
        float wave = 22 * Mathf.Sin(p.X * Mathf.Tau / 300) + 12 * Mathf.Cos(p.X * Mathf.Tau / 120);
        if (LargeWorld)
        {
            float edge = 55 * Mathf.Sin(p.Y * Mathf.Tau / 370) + wave;
            if (Gap(p,new(2800,290)) < 481 + edge || Gap(p,new(470,1530)) < 476 + edge) return GroundKind.Snow;
            if (Gap(p,new(1680,370)) < 454 + edge || Gap(p,new(2860,1520)) < 480 + edge) return GroundKind.Barren;
            if (Gap(p,new(215,440)) < 284 + edge || Gap(p,new(1670,1470)) < 449 + edge) return GroundKind.Jungle;
            return GroundKind.Meadow;
        }
        if (p.Y < 140 + wave || p.Y > 701 + wave) return GroundKind.Snow;
        if (Gap(p, new Vector2(957,515)) < 213 + wave) return GroundKind.Barren;
        if (Gap(p, new Vector2(185,427)) < 176 + wave) return GroundKind.Jungle;
        return GroundKind.Meadow;
    }

    private Vector2 SafeGoal(Vector2 goal, bool pass)
    {
        if (!RingWorld) return goal;
        foreach (var o in Obstacles)
        {
            if (pass && o.Mountain) continue;
            var offset = Near(o.Center,goal) - o.Center;
            if (offset.Length() < o.Radius + 2)
                return Wrap(o.Center + (offset.IsZeroApprox() ? Vector2.Right : offset.Normalized()) * (o.Radius + 3));
        }
        return goal;
    }

    private Vector2 Travel(Vector2 start, Vector2 goal, float distance, long owner)
    {
        float step = distance * TravelSpeed(start);
        if(_map==MapKind.World && HasPass(owner) && (Region(start)==GroundKind.Peak || Region(goal)==GroundKind.Peak))
            return Wrap(start.MoveToward(Near(start,goal),step));
        return RouteStep(start,goal,step);
    }
}
