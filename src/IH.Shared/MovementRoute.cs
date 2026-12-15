using System.Globalization;

namespace IH.Shared;

public static class MovementRoute
{
    public static string Encode(IEnumerable<int> route) => string.Join(',', route);

    public static bool TryDecode(string text, int tileCount, out List<int> route)
    {
        route = new List<int>();
        if (text.Length > tileCount * 7) return false;
        foreach (string part in text.Split(','))
        {
            if (route.Count >= tileCount || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int tile)
                || tile < 0 || tile >= tileCount) return false;
            route.Add(tile);
        }
        return true;
    }
}
