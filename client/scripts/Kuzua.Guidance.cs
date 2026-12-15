using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private readonly Label[] _totals = new Label[Goods.Length];
    private readonly Control[] _resourceCards = new Control[Goods.Length];
    private static readonly GoodsId[] IconGoods = { GoodsId.Logs, GoodsId.Stone, GoodsId.Boards, GoodsId.Steel };

    private static string Price(CargoNeed[] cost) =>
        string.Join("  ",cost.Select(c => $"{Goods[c.Good]} ×{c.Count}"));

    private static Texture2D Symbol(string paths)
    {
        using var image = new Image();
        var svg = "<svg xmlns='http://www.w3.org/2000/svg' width='24' height='24' viewBox='0 0 24 24'>" + paths + "</svg>";
        if (image.LoadSvgFromString(svg) != Error.Ok) throw new InvalidOperationException("Invalid HUD icon");
        return ImageTexture.CreateFromImage(image);
    }

    private static readonly string[] icons = {
            "<path fill='#aa633d' d='M3 12L14 3Q22 2 22 10L10 21Z'/><circle cx='7' cy='16' r='6' fill='#f1bc77'/><circle cx='7' cy='16' r='3' fill='#af7041'/><path stroke='#e29857' stroke-width='2' d='M9 11L17 4'/>",
            "<path fill='#7e8b9c' d='M1 17L6 6L15 3L23 14L19 20H6Z'/><path fill='#d5dfe3' d='M1 17L6 6L15 3L11 14Z'/><path fill='#a8b5c2' d='M15 3L11 14L23 14Z'/>",
            "<path fill='#ac6a37' d='M1 12L16 4L23 8V15L8 23L1 19Z'/><path fill='#ffcf81' d='M1 12L16 4L23 8L8 16Z'/><path stroke='#663e24' d='M8 16V22M8 19L23 11M5 14L20 6'/>",
            "<path fill='#8ba9c2' d='M1 16L4 10L16 4L21 6L23 13L9 20Z'/><path fill='#e5f2fa' d='M4 10L16 4L21 6L9 13Z'/><path fill='#59738f' d='M9 13L21 6L23 13L9 20Z'/>"
        };
    private static Texture2D GoodsPicture(int good)
    {
        int index=Array.IndexOf(IconGoods,(GoodsId)good);
        if(index>=0) return Symbol(icons[index]);
        string[] colors={"","","","#ce7755","#45536a","#85bf9b","#877366","","#c098e8","#f0b665","#9bcbd5","#829abe","#e89169","#87b39b","#df7957","#ffbc47"};
        string shape=(GoodsId)good switch {
            GoodsId.Alloy=>icons[3].Replace("#8ba9c2","#a580c2").Replace("#59738f","#735596"),
            GoodsId.Bricks=>icons[2].Replace("#ffcf81","#e5774b"),
            GoodsId.Tools=>"<path d='M4 20L17 7M10 3L22 9' stroke='current' stroke-width='4'/>",
            GoodsId.MachineParts=>"<path d='M12 1V23M1 12H23M4 4L20 20M20 4L4 20' stroke='current' stroke-width='4'/><circle cx='12' cy='12' r='7' fill='#334951' stroke='current' stroke-width='4'/>",
            GoodsId.Fuel=>"<path fill='current' d='M12 1Q28 21 12 23Q-4 21 12 1'/><path d='M7 14Q6 19 11 19' fill='none' stroke='white' stroke-width='2'/>",
            GoodsId.Armor=>"<path fill='current' d='M2 5L12 1L22 5Q22 18 12 23Q2 18 2 5'/><path fill='#c8dcf0' d='M12 4L19 7L12 19Z'/>",
            GoodsId.VehicleKit=>"<rect x='1' y='8' width='22' height='12' rx='3' fill='current'/><path d='M6 10V5H17V10M6 17H18' fill='none' stroke='#ddd9bb' stroke-width='3'/>",
            GoodsId.Engine=>"<path fill='current' d='M2 7H18V10H23V19H5V16H2Z'/><path stroke='#ffdfaa' stroke-width='3' d='M6 3H16M11 3V13'/>",
            _=>icons[1].Replace("#7e8b9c","current").Replace("#a8b5c2",new Color(colors[good]).Lightened(.21f).ToHtml(false).Insert(0,"#")).Replace("#d5dfe3","#e7ceaa")
        };
        return Symbol(shape.Replace("current",colors[good]));
    }

    private void BuildSummary(VBoxContainer layout)
    {
        var row=new HFlowContainer();
        row.AddThemeConstantOverride("h_separation",5);
        layout.AddChild(row);
        for (int i = 0; i < Goods.Length; i++)
        {
            var icon = new TextureRect { Texture = GoodsPicture(i), StretchMode = TextureRect.StretchModeEnum.KeepCentered };
            _totals[i] = Ui.Lbl("0", 16, Ui.Gold, true);
            var group = Ui.H(6,icon,_totals[i]);
            var card = Ui.Card(group,5);
            card.TooltipText = Goods[i] + " на складах и в зданиях";
            _resourceCards[i]=card;
            card.Hide();
            foreach (Control child in group.GetChildren()) child.MouseFilter = MouseFilterEnum.Ignore;
            group.MouseFilter = MouseFilterEnum.Ignore;
            row.AddChild(card);
        }
    }

    private void DrawGuidance()
    {
        var pointer = Mouse;
        foreach (var site in _sites)
        {
            if (!SiteIsOnMap(site) || site is {Type:SiteType.Forest, Remaining:<=0}) continue;
            if (site.Ready && site.Wear > 0 && LocalKnowledge(site) == SiteKnowledge.Seen)
            {
                var bar = ScreenAt(site.Position) - new Vector2(34,42);
                DrawRect(new Rect2(bar, new Vector2(68,7)),Paint("#342c25"));
                DrawRect(new Rect2(bar+Vector2.One,new Vector2(66*(1f-(float)site.Wear/Strength(site.Type)),5)),Paint("#f4a55c"));
            }
            bool hover = Gap(site.Position, pointer) < 44;
            bool target = _routing && (_routeSource == null
                ? site.Ready && (site.Owner == LocalOwner || ExtractedGood(site.Type) >= 0)
                : site != _routeSource && RouteIssue(LocalOwner,_routeSource,site) == null);
            if (!target && !hover && _selectedSite != site) continue;
            var center = ScreenAt(site.Position);
            var color = target ? new Color("#8effcc") : new Color("#ffd98b");
            float radius = 38 * Size.Y / (50 * _camera.Size);
            for (int i = 0; i < 4; i++)
            {
                float angle = i * Mathf.Pi / 2;
                DrawArc(center,radius,angle-.48f,angle+.48f,16,new Color("#192d30"),5,true);
                DrawArc(center,radius,angle-.48f,angle+.48f,16,color,2.5f,true);
            }
            if (target) DrawCircle(center+Vector2.Up*radius,5,color);
        }
    }
}
