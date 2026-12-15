using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private enum SiteKnowledge { Hidden, Remembered, Seen, TradePost }
    private const int FogWidth = 120, FogHeight = 74;
    private int FogCell => LargeWorld ? 30 : 10;
    private sealed class Survey
    {
        public readonly byte[] Area = new byte[FogWidth * FogHeight];
        public readonly Dictionary<int, MapSite> Sites = new();
        public readonly HashSet<Site> VisibleSites = new();
    }

    private readonly Dictionary<long, Survey> _surveys = new();
    private TextureRect _landDisplay = null!;
    private ShaderMaterial _fogMaterial = null!;
    private ImageTexture? _fogTexture;
    private ImageTexture? _minimapFog;
    private byte[]? _fogPixels;
    private double _fogClock;
    private bool _fogPreview;
    private bool FogActive => (_peer != null && !_lobbyWaiting) || _fogPreview;

    private Survey SurveyFor(long owner)
    {
        if (!_surveys.TryGetValue(owner, out var survey)) _surveys.Add(owner, survey = new Survey());
        return survey;
    }

    private void RefreshSurvey(long owner)
    {
        var survey = SurveyFor(owner);
        survey.VisibleSites.Clear();
        for (int i = 0; i < survey.Area.Length; i++)
            if (survey.Area[i] == 255) survey.Area[i] = 128;
        foreach (var source in _sites.Where(s => s.Owner == owner && s.Ready)) Reveal(source.Position, 160);
        foreach (var ship in _shipments.Where(s=>s.Owner==owner && s.Patrol)) Reveal(PositionOf(ship),165);
        foreach (var cart in _shipments.Where(s=>s.Origin>=0 && (s.Owner==owner || s.Partner==owner))) Reveal(PositionOf(cart),125);
        foreach (var scout in _workers.Where(w => w.Owner == owner && w.Health > 0 && !w.Aboard))
            Reveal(scout.Position, scout.Job == UnitJob.Scout ? 290 : 125);
        for (int i = 0; i < _sites.Count; i++)
        {
            var site = _sites[i];
            if (site.Owner == owner || Observes(owner, site.Position))
            {
                survey.VisibleSites.Add(site);
                survey.Sites[i] = RecordSite(site, SiteKnowledge.Remembered, Array.Empty<int>());
            }
        }

        void Reveal(Vector2 center, int radius)
        {
            int left = Mathf.FloorToInt((center.X - radius) / FogCell);
            int right = (int)((center.X + radius) / FogCell);
            int top = Mathf.FloorToInt((center.Y - radius) / FogCell);
            int bottom = (int)((center.Y + radius) / FogCell);
            for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
                if (new Vector2((x + .5f) * FogCell, (y + .5f) * FogCell).DistanceSquaredTo(center) < radius * radius)
                    survey.Area[(y + FogHeight) % FogHeight * FogWidth + (x + FogWidth) % FogWidth] = 255;
        }
    }

    private bool IsTradePost(Site site) => site.Owner > 0 && site.Type == SiteType.Warehouse && site.Ready &&
        (site.Position == MapPosition(new Vector2(520, 360)) || Starts.Any(start => site.Position == MapPosition(start)));

    private MapSite RecordSite(Site site, SiteKnowledge detail, int[] stock) => new(
        (int)site.Type, site.Position.X, site.Position.Y, site.Ready, site.Owner, stock, site.Remaining, detail, Wear:site.Wear,Yard:site.Yard,Open:site.Open,Active:Working(site));

    private MapSite? SiteIntel(long owner, int index)
    {
        var site = _sites[index];
        if (site.Owner == owner) return RecordSite(site, SiteKnowledge.Seen, site.Stock) with { Rally = site.Rally is { } goal ? Point.From(goal) : null, Recruits = site.Recruits.ToArray(), TrainingTime = site.TrainingTime, Tier = site.Tier, UpgradeLeft = site.UpgradeLeft, Course = site.Course, Studies = site.Studies, StudyLeft = site.StudyLeft, Filter=site.Filter, Boats=site.Boats, BoatLeft=site.BoatLeft };
        if (Observes(owner, site.Position)) return RecordSite(site, SiteKnowledge.Seen, Array.Empty<int>());
        if (SurveyFor(owner).Sites.TryGetValue(index, out var remembered)) return remembered;
        return IsTradePost(site) ? RecordSite(site, SiteKnowledge.TradePost, Array.Empty<int>()) : null;
    }

    private SiteKnowledge LocalKnowledge(Site site)
    {
        if (!FogActive) return SiteKnowledge.Seen;
        if (!IsAuthority) return site.Knowledge;
        var survey = SurveyFor(LocalOwner);
        if (site.Owner == LocalOwner || survey.VisibleSites.Contains(site)) return SiteKnowledge.Seen;
        return survey.Sites.ContainsKey(_sites.IndexOf(site)) ? SiteKnowledge.Remembered
            : IsTradePost(site) ? SiteKnowledge.TradePost : SiteKnowledge.Hidden;
    }

    private bool SiteIsOnMap(Site site) => LocalKnowledge(site) is SiteKnowledge.Seen or SiteKnowledge.Remembered;

    private bool VisibleGround(Vector2 point)
    {
        if (!FogActive) return true;
        if (IsAuthority) return Observes(LocalOwner, point);
        int x = Mathf.Clamp((int)(point.X / FogCell), 0, FogWidth - 1);
        int y = Mathf.Clamp((int)(point.Y / FogCell), 0, FogHeight - 1);
        return _fogPixels?[y * FogWidth + x] == 255;
    }

    private void DrawMiniMapFog(Rect2 frame)
    {
        if (FogActive && _minimapFog != null && _fogPixels != null)
            DrawTextureRect(_minimapFog, frame, false);
    }

    private void SetupFogOverlay()
    {
        var shader = new Shader
        {
            Code = """
                shader_type canvas_item;
                uniform sampler2D survey : filter_linear, repeat_enable;
                uniform bool active = false;
                uniform vec2 origin;
                uniform vec2 horizontal;
                uniform vec2 vertical;
                void fragment() {
                    vec4 base = texture(TEXTURE, UV);
                    if (active) {
                        vec2 location = origin + horizontal * UV.x + vertical * UV.y;
                        float chart = texture(survey, fract(location)).r;
                        float shade = mix(0.76, 0.35, smoothstep(0.0, 0.5, chart));
                        shade *= 1.0 - smoothstep(0.55, 1.0, chart);
                        base.rgb = mix(base.rgb, vec3(0.085, 0.15, 0.15), shade);
                    }
                    COLOR = base;
                }
                """
        };
        _fogMaterial = new ShaderMaterial { Shader = shader };
        _landDisplay = new TextureRect
        {
            Texture = _worldView.GetTexture(), Material = _fogMaterial, ShowBehindParent = true,
            MouseFilter = MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize
        };
        _landDisplay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_landDisplay);
    }

    private void ShowSurvey(byte[] data)
    {
        if (_fogPixels != null && data.AsSpan().SequenceEqual(_fogPixels)) return;
        _fogPixels = (byte[])data.Clone();
        using var image = Image.CreateFromData(FogWidth, FogHeight, false, Image.Format.L8, _fogPixels);
        if (_fogTexture == null)
        {
            _fogTexture = ImageTexture.CreateFromImage(image);
            _fogMaterial.SetShaderParameter("survey", _fogTexture);
        }
        else _fogTexture.Update(image);
        var mask = new byte[data.Length * 4];
        for (int i = 0; i < data.Length; i++)
        {
            mask[i * 4] = 12;
            mask[i * 4 + 1] = mask[i * 4 + 2] = 25;
            mask[i * 4 + 3] = data[i] switch { 255 => 0, 128 => 96, _ => 194 };
        }
        using var mini = Image.CreateFromData(FogWidth, FogHeight, false, Image.Format.Rgba8, mask);
        if (_minimapFog == null) _minimapFog = ImageTexture.CreateFromImage(mini);
        else _minimapFog.Update(mini);
    }

    private void UpdateFog(double dt)
    {
        _fogMaterial.SetShaderParameter("active", FogActive && _fogPixels != null);
        if (!FogActive) return;
        if (IsAuthority && (_fogClock += dt) >= .10)
        {
            _fogClock = 0;
            RefreshSurvey(LocalOwner);
            ShowSurvey(SurveyFor(LocalOwner).Area);
        }
        var topLeft = GroundAt(Vector2.Zero) / MapSize;
        _fogMaterial.SetShaderParameter("origin", topLeft);
        _fogMaterial.SetShaderParameter("horizontal", GroundAt(new Vector2(Size.X, 0)) / MapSize - topLeft);
        _fogMaterial.SetShaderParameter("vertical", GroundAt(new Vector2(0, Size.Y)) / MapSize - topLeft);
    }

    private void ResetVisibility()
    {
        _surveys.Clear();
        _fogPixels = null;
        _fogClock = .1;
    }

    private void VerifyVision()
    {
        var scout = _workers[0];
        scout.Job = UnitJob.Scout;
        scout.Health = Units[UnitJob.Scout].Health;
        var factory = new Site(SiteType.Assembly, new Vector2(1000, 400), false) { Owner = 2 };
        var enemy = new Worker(factory.Position) { Owner = 2 };
        _sites.Add(factory);
        RefreshSurvey(1);
        int index = _sites.Count - 1, cell = (400 / FogCell) * FogWidth + 1000 / FogCell;
        bool undisclosed = SiteIntel(1, index) == null && WorkerFor(1, enemy).Owner == 0 && SurveyFor(1).Area[cell] == 0;
        scout.Position = new Vector2(742, 400);
        RefreshSurvey(1);
        bool discovered = SiteIntel(1, index)?.Knowledge == SiteKnowledge.Seen &&
            WorkerFor(1, enemy).Owner == 2 && SurveyFor(1).Area[cell] == 255;
        scout.Position = _warehouse.Position;
        factory.Ready = true;
        RefreshSurvey(1);
        bool remembered = SiteIntel(1, index) is { Knowledge: SiteKnowledge.Remembered, Ready: false } &&
            WorkerFor(1, enemy).Owner == 0 && SurveyFor(1).Area[cell] == 128;
        var save = CaptureParty();
        RestoreParty(save);
        bool saved = SiteIntel(1, index) is { Knowledge: SiteKnowledge.Remembered, Ready: false } &&
            SurveyFor(1).Area[cell] == 128;
        GD.Print($"Vision: hidden={undisclosed}, scout={discovered}, memory={remembered}, saved={saved}");
        GetTree().Quit(undisclosed && discovered && remembered && saved ? 0 : 1);
    }
}
