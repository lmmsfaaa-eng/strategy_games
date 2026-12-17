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
        public readonly Dictionary<Site,Site> LastSeen = new();
        public readonly Dictionary<Site,MapSite> Memory = new();
    }

    private readonly Dictionary<long, Survey> _surveys = new();
    private TextureRect _landDisplay = null!;
    private ShaderMaterial _fogMaterial = null!;
    private ImageTexture? _fogTexture;
    private ImageTexture? _minimapFog;
    private byte[]? _fogPixels;
    private double _fogClock;
    private bool AwaitingWorld => !IsAuthority && !_initialNetworkView;

    private Survey SurveyFor(long owner)
    {
        if (!_surveys.TryGetValue(owner, out var survey)) _surveys.Add(owner, survey = new Survey());
        return survey;
    }

    private void RefreshSurvey(long owner)
    {
        var survey = SurveyFor(owner);
        survey.VisibleSites.Clear();
        survey.Memory.Clear();
        for (int i = 0; i < survey.Area.Length; i++)
            if (survey.Area[i] == 255) survey.Area[i] = 128;
        foreach (var source in _sites.Where(s => s.Owner == owner && s.Ready)) Reveal(source.Position, SiteVision(source));
        foreach (var cart in _shipments)
        {
            int radius = CargoVision(cart,owner);
            if (radius > 0) Reveal(PositionOf(cart),radius);
        }
        foreach (var scout in _workers.Where(w => w.Owner == owner && w.Health > 0 && !w.Aboard))
            Reveal(scout.Position, UnitVision(scout));
        for (int i = 0; i < _sites.Count; i++)
        {
            var site = _sites[i];
            if (site.Owner == owner || Observes(owner, site.Position))
            {
                survey.VisibleSites.Add(site);
                if (site.Owner != owner)
                {
                    survey.Sites[i] = RecordSite(site, SiteKnowledge.Remembered, Array.Empty<int>());
                    survey.LastSeen.Remove(site);
                }
            }
            else if (survey.Sites.TryGetValue(i,out var remembered)) survey.Memory[site] = remembered;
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

    private bool IsTradePost(Site site) => site.Owner > 0 && site.Type == SiteType.Warehouse &&
        (site.Position == MapPosition(new Vector2(520, 360)) || Starts.Any(start => site.Position == MapPosition(start)));

    private MapSite RecordSite(Site site, SiteKnowledge detail, int[] stock) => new(
        (int)site.Type, site.Position.X, site.Position.Y, site.Ready, site.Owner, stock, site.Remaining, detail, Tier:site.Tier, Wear:site.Wear,Yard:site.Yard,Open:site.Open,
        Active:detail==SiteKnowledge.Seen && Working(site), Miners:detail==SiteKnowledge.Seen ? site.Miners.Count : 0,
        GoodsMask:site.Type==SiteType.Warehouse ? StockMask(site) : 0);

    private MapSite? SiteIntel(long owner, int index)
    {
        var site = _sites[index];
        if (site.Owner == owner) return RecordSite(site, SiteKnowledge.Seen, site.Stock) with { Rally = site.Rally is { } goal ? Point.From(goal) : null, Recruits = site.Recruits.ToArray(), TrainingTime = site.TrainingTime, Tier = site.Tier, UpgradeLeft = site.UpgradeLeft, Course = site.Course, Studies = site.Studies, StudyLeft = site.StudyLeft, Filter=site.Filter, Boats=site.Boats, BoatLeft=site.BoatLeft };
        if (Observes(owner, site.Position)) return RecordSite(site, SiteKnowledge.Seen, Array.Empty<int>());
        if (SurveyFor(owner).Sites.TryGetValue(index, out var remembered)) return remembered;
        // A partner can be addressed by seat without disclosing home coordinates,
        // upgrades, warehouse contents or whether the building still stands.
        return IsTradePost(site) ? new MapSite((int)SiteType.Warehouse,0,0,true,site.Owner,Array.Empty<int>(),0,
            SiteKnowledge.TradePost) : null;
    }

    private SiteKnowledge LocalKnowledge(Site site)
    {
        if (AwaitingWorld) return SiteKnowledge.Hidden;
        if (!IsAuthority) return site.Knowledge;
        var survey = SurveyFor(LocalOwner);
        if (site.Owner == LocalOwner || survey.VisibleSites.Contains(site)) return SiteKnowledge.Seen;
        return survey.Memory.ContainsKey(site) ? SiteKnowledge.Remembered
            : IsTradePost(site) ? SiteKnowledge.TradePost : SiteKnowledge.Hidden;
    }

    private bool SiteIsOnMap(Site site) => LocalKnowledge(site) is SiteKnowledge.Seen or SiteKnowledge.Remembered;

    private bool VisibleGround(Vector2 point)
    {
        if (AwaitingWorld) return false;
        if (IsAuthority) return Observes(LocalOwner, point);
        int x = Mathf.Clamp((int)(point.X / FogCell), 0, FogWidth - 1);
        int y = Mathf.Clamp((int)(point.Y / FogCell), 0, FogHeight - 1);
        return _fogPixels?[y * FogWidth + x] == 255;
    }

    private void DrawMiniMapFog(Rect2 frame)
    {
        if (_minimapFog != null && _fogPixels != null && !AwaitingWorld)
            DrawTextureRect(_minimapFog, frame, false);
        else DrawRect(frame,Paint("#0c1919"));
    }

    private void SetupFogOverlay()
    {
        var shader = new Shader
        {
            Code = """
                shader_type canvas_item;
                uniform sampler2D survey : filter_linear, repeat_enable;
                uniform bool chart_ready = false;
                uniform vec2 origin;
                uniform vec2 horizontal;
                uniform vec2 vertical;
                void fragment() {
                    vec4 base = texture(TEXTURE, UV);
                    vec3 ink = vec3(0.04, 0.085, 0.093);
                    if (chart_ready) {
                        vec2 location = origin + horizontal * UV.x + vertical * UV.y;
                        float chart = texture(survey, fract(location)).r;
                        float known = smoothstep(0.32, 0.52, chart);
                        float live = smoothstep(0.53, 0.98, chart);
                        float grey = dot(base.rgb, vec3(0.299, 0.587, 0.114));
                        vec3 memory = mix(vec3(grey), base.rgb, 0.62)*0.49 + ink*0.45;
                        base.rgb = mix(ink, mix(memory, base.rgb, live), known);
                    } else {
                        base.rgb = ink;
                    }
                    COLOR = vec4(base.rgb, 1.0);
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
            mask[i * 4 + 3] = data[i] switch { 255 => 0, 128 => 139, _ => 255 };
        }
        using var mini = Image.CreateFromData(FogWidth, FogHeight, false, Image.Format.Rgba8, mask);
        if (_minimapFog == null) _minimapFog = ImageTexture.CreateFromImage(mini);
        else _minimapFog.Update(mini);
    }

    private Site KnownSite(Site site)
    {
        if (!IsAuthority || LocalKnowledge(site) != SiteKnowledge.Remembered) return site;
        var survey = SurveyFor(LocalOwner);
        if (survey.LastSeen.TryGetValue(site,out var last)) return last;
        var data = survey.Memory[site];
        return survey.LastSeen[site] = new Site((SiteType)data.Type,new Vector2(data.X,data.Y),data.Ready)
        {
            Owner=data.Owner, Remaining=data.Remaining, Tier=data.Tier, Wear=data.Wear,
            Yard=data.Yard, Open=data.Open, Knowledge=SiteKnowledge.Remembered
        };
    }

    private static string LastSeenText(Site site) => "Последняя разведка · " +
        (ExtractedGood(site.Type) >= 0 ? $"осталось {site.Remaining}" :
            !site.Ready ? site.Wear > 0 ? "руины" : "стройка" :
            site.Type == SiteType.Gate ? site.Open ? "ворота открыты" : "ворота закрыты" :
            $"прочность {Strength(site.Type,site.Tier)-site.Wear}/{Strength(site.Type,site.Tier)}");

    private bool KnownDepleted(Site s) => ExtractedGood(s.Type)>=0 && KnownSite(s).Remaining<=0;

    private bool Explored(Vector2 point)
    {
        point=Wrap(point);
        int x=Math.Clamp((int)(point.X/FogCell),0,FogWidth-1);
        int y=Math.Clamp((int)(point.Y/FogCell),0,FogHeight-1);
        return !AwaitingWorld && _fogPixels?[y*FogWidth+x]>0;
    }

    private void UpdateSight(double dt)
    {
        if (!IsAuthority || _lobbyWaiting) return;
        _fogClock += dt;
        if (_fogPixels != null && _fogClock < .1) return;
        _fogClock = 0;
        RefreshSurvey(LocalOwner);
        ShowSurvey(SurveyFor(LocalOwner).Area);
    }

    private void UpdateFog()
    {
        _fogMaterial.SetShaderParameter("chart_ready", !AwaitingWorld && _fogPixels != null);
        // Project on the map plane, not on terrain at each corner. An individual
        // mountaintop must not stretch the whole mask while rotating the camera.
        var topLeft = _camera.ProjectRayOrigin(Vector2.Zero);
        var ray = _camera.ProjectRayNormal(Vector2.Zero);
        topLeft -= ray*(topLeft.Y/ray.Y);
        _fogMaterial.SetShaderParameter("origin",new Vector2(topLeft.X,topLeft.Z)*50/MapSize);
        _fogMaterial.SetShaderParameter("horizontal",ProjectDrag(new Vector2(Size.X,0))/MapSize);
        _fogMaterial.SetShaderParameter("vertical",ProjectDrag(new Vector2(0,Size.Y))/MapSize);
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
