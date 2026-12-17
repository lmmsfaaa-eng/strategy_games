using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    // The deposit owns one working face, shared even by rival players. A worker
    // can keep their route while losing a place (full receiver or self-defence).
    private static void LeaveMine(Worker worker)
    {
        if (worker.Source is { } deposit && deposit.Miners.Remove(worker)) worker.Work = 0;
    }

    private Vector2 MineStand(Site mine, Worker worker, int place)
    {
        // Curve the waiting line around the face, keeping the exit clear. On the
        // edge of a lake use the first reachable spot on the same shore.
        int area = _areas[CellOf(Access(worker.Position))];
        float angle = place == 0 ? 0 : .28f + ((place - 1) % 15) * .32f;
        float radius = place == 0 ? 29 : 53 + ((place - 1) / 15) * 16;
        for (int attempt = 0; attempt < 24; attempt++)
        {
            var p = Wrap(mine.Position + Vector2.Down.Rotated(angle + attempt * Mathf.Tau / 24) * radius);
            int cell = CellOf(p);
            if (!_blocked[cell] && _areas[cell] == area) return p;
        }
        return Access(mine.Position);
    }

    private bool EnterMine(Site mine, Worker worker, double dt)
    {
        int place = mine.Miners.IndexOf(worker);
        if (place < 0)
        {
            place = mine.Miners.Count;
            worker.Work = 0;
            mine.Miners.Add(worker);
        }
        var goal = MineStand(mine, worker, place);
        if (Gap(worker.Position, goal) > (place == 0 ? 8 : 5))
        {
            worker.Position = Travel(worker.Position, goal, Units[worker.Job].Speed * (float)dt, worker.Owner);
            if (place == 0)
            {
                worker.Status = "К забою";
                return false;
            }
        }
        if (place == 0) return true;
        worker.Status = $"Очередь у забоя · №{place}";
        return false;
    }

    private string MineSummary(Site mine)
    {
        int count = IsAuthority ? mine.Miners.Count : mine.ObservedMiners;
        return count == 0 ? "Забой свободен" : $"Забой занят · ожидают {count - 1}";
    }
}
