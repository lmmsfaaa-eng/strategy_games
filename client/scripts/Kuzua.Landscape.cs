using System;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private float GroundStep => LargeWorld ? .24f : .2f;
    private const float WaterLevel = .018f;
    private MeshInstance3D? _waterModel;
    private MeshInstance3D? _sceneryModel;
    private ImageTexture? _minimapTerrain;
    private float LakeDistance(float x, float z)
    {
        var p = new Vector2(x,z) * 50;
        return Bank(p)/50;
    }

    private float BankDistance(float x, float z) => _map switch
    {
        MapKind.World or MapKind.Atlas => LakeDistance(x,z),
        MapKind.Tundra => z + .8f + .55f * Mathf.Sin(x * .51f) + .21f * Mathf.Cos(x * 1.04f),
        MapKind.Basin => 24.9f - x + 1.12f * Mathf.Sin(z * .4f) + .38f * Mathf.Cos(z * .86f),
        _ => 15.5f - z + .77f * Mathf.Sin(x * .33f) + .29f * Mathf.Sin(x * .83f)
    };

    private readonly System.Collections.Generic.Dictionary<(MapKind,int,int),float> _heightCache=new();
    private float HeightVertex(float x,float z)
    {
        int i=Mathf.RoundToInt(x/GroundStep),j=Mathf.RoundToInt(z/GroundStep);
        var key=(_map,i,j);
        if(_heightCache.TryGetValue(key,out var h)) return h;
        return _heightCache[key]=CalculateHeight(i*GroundStep,j*GroundStep);
    }
    private float CalculateHeight(float x,float z)
    {
        float shore = BankDistance(x, z);
        if (RingWorld)
        {
            var p = new Vector2(x,z) * 50;
            float crest=Crest(p);
            float baseNoise=LargeWorld?Fbm(p,10):0;
            float hills=.185f+.115f*baseNoise;
            float rock=0;
            if(crest>-34)
            {
                float fold=1-Math.Abs(Fbm(p,29));
                float lift=Mathf.SmoothStep(-34,55,crest);
                rock=lift*(.85f+.45f*baseNoise+.57f*fold)+Math.Clamp(crest-40,0,130)*.009f;
            }
            return WaterLevel + (2*Mathf.SmoothStep(-.83f,.83f,shore)-1)*hills+rock*Mathf.SmoothStep(0,.48f,shore);
        }
        float rolls = .13f * Mathf.Sin(x * .82f + z * .17f) * Mathf.Cos(z * .73f);
        float ridge = _map switch
        {
            MapKind.Tundra => .56f * Mound(x, z, 13, 4.8f, 7.1f, 2.8f)
                + .80f * Mound(x, z, 25, 9.8f, 3.8f, 5.8f),
            MapKind.Basin => .81f * Mound(x, z, 5.8f, 6.5f, 4.1f, 5.4f)
                + .63f * Mound(x, z, 16.5f, 1.5f, 4.2f, 3.7f)
                - .30f * Mound(x, z, BasinHazard.X / 50, BasinHazard.Y / 50, 3.1f, 3.1f),
            _ => .55f * Mound(x, z, 5.2f, 5.6f, 4.0f, 3.8f)
                + .6f * Mound(x, z, 20, 9.3f, 4.5f, 3.2f)
        };
        float land = .22f + rolls + .075f * Mathf.Sin(z * .52f - x * .63f) + ridge;
        if (shore <= 0) return WaterLevel + .16f * Mathf.Clamp(shore, -4, 0);
        return Mathf.Lerp(WaterLevel, land, Mathf.Min(1, shore / 1.5f));

        static float Mound(float x, float z, float cx, float cz, float rx, float rz)
        {
            float a = (x - cx) / rx, b = (z - cz) / rz;
            return Mathf.Exp(-(a * a + b * b));
        }
    }

    private float WalkHeight(float x, float z)
    {
        int i = Mathf.FloorToInt(x / GroundStep), j = Mathf.FloorToInt(z / GroundStep);
        float x0 = i * GroundStep, z0 = j * GroundStep;
        float u = (x - x0) / GroundStep, v = (z - z0) / GroundStep;
        float a = HeightVertex(x0, z0), c = HeightVertex(x0 + GroundStep, z0 + GroundStep);
        return u >= v
            ? a * (1 - u) + HeightVertex(x0 + GroundStep, z0) * (u - v) + c * v
            : a * (1 - v) + c * u + HeightVertex(x0, z0 + GroundStep) * (v - u);
    }

    private Color LandscapeColor(float x, float z)
    {
        float patch = Mathf.Clamp(.50f+(LargeWorld?Perlin(new Vector2(x,z)*50,16,11)*.7f:0) + .26f * Mathf.Sin(x * 1.1f + z * .67f)
            + .21f * Mathf.Cos(z * 1.24f - x * .43f), 0, 1);
        if (RingWorld)
        {
            var point = new Vector2(x,z) * 50;
            Color Shade(GroundKind kind) => kind switch
            {
                GroundKind.Snow => Paint("#d4e4ed").Lerp(Paint("#93b4c7"),patch),
                GroundKind.Jungle => Paint("#336047").Lerp(Paint("#719c50"),patch),
                GroundKind.Peak => Paint("#726965").Lerp(Paint("#c0b9a7"),patch),
                GroundKind.Barren => Paint("#d29951").Lerp(Paint("#f5d28a"),patch),
                _ => Paint("#64934f").Lerp(Paint("#9dbb6c"),patch)
            };
            var tint = Shade(Region(point));
            foreach (var offset in new[] {Vector2.Up, Vector2.Right, Vector2.Down, Vector2.Left})
                tint = tint.Lerp(Shade(Region(point + offset * 24)), .16f);
            return tint.Lerp(Paint("#e6cf98"),1-Mathf.SmoothStep(.035f,.50f+.23f*patch,LakeDistance(x,z)));
        }
        Color meadow = _map switch
        {
            MapKind.Tundra => Paint("#546e62").Lerp(Paint("#839376"), patch),
            MapKind.Basin => Paint("#606f48").Lerp(Paint("#8f9b65"), patch),
            _ => Paint("#537641").Lerp(Paint("#91a869"), patch)
        };
        Color biome = _map switch
        {
            MapKind.Tundra => Paint("#a4b7bb").Lerp(Paint("#e3eae5"), patch),
            MapKind.Basin => Paint("#584753").Lerp(Paint("#987576"), patch),
            _ => Paint("#896d43").Lerp(Paint("#baa06a"), patch)
        };
        float edge = Mathf.SmoothStep(-25, 41, BiomeDepth(new Vector2(x, z) * 50));
        Color color = meadow.Lerp(biome, edge);
        float shore = BankDistance(x, z);
        float dune = 1 - Mathf.SmoothStep(.10f, .97f, shore);
        return color.Lerp(Paint(_map == MapKind.Tundra ? "#aabbb4" : "#bd9f6f"), dune * .9f);
    }

    private void BuildLandscape()
    {
        _waterModel?.QueueFree();
        _sceneryModel?.QueueFree();
        using var land = new SurfaceTool();
        land.Begin(Mesh.PrimitiveType.Triangles);
        using var water=new SurfaceTool();
        water.Begin(Mesh.PrimitiveType.Triangles);
        var random = new Random(1977 + (int)_map * 128);
        int east = LargeWorld ? 300 : 120, south = LargeWorld ? 185 : 74;
        var extent = MapSize / 50;
        int stride=south+1;
        var banks=new float[(east+1)*stride];
        // One normal, colour and signed bank distance per shared vertex.
        for(int i=0;i<=east;i++)
        for(int j=0;j<=south;j++)
        {
            float x=i*GroundStep,z=j*GroundStep;
            float y=HeightVertex(x,z);
            float bank=BankDistance(x,z);
            banks[i*stride+j]=bank;
            float dx=HeightVertex(x-GroundStep,z)-HeightVertex(x+GroundStep,z);
            float dz=HeightVertex(x,z-GroundStep)-HeightVertex(x,z+GroundStep);
            var normal=new Vector3(dx,2*GroundStep,dz).Normalized();
            var color=LandscapeColor(x,z);
            land.SetColor(color);
            land.SetNormal(normal);
            land.AddVertex(new Vector3(x,y,z));
            water.SetUV(new Vector2(bank,0));
            water.SetNormal(Vector3.Up);
            water.AddVertex(new Vector3(x,WaterLevel,z));
        }
        for(int i=0;i<east;i++)
        for(int j=0;j<south;j++)
        {
            int a=i*stride+j,b=a+stride;
            Quad(land,a,b);
            if(a==0 || banks[a]<=0 || banks[b]<=0 || banks[a+1]<=0 || banks[b+1]<=0)
                Quad(water,a,b);
        }
        static void Quad(SurfaceTool mesh,int a,int b)
        {
            mesh.AddIndex(a); mesh.AddIndex(b); mesh.AddIndex(b+1);
            mesh.AddIndex(a); mesh.AddIndex(b+1); mesh.AddIndex(a+1);
        }
        _terrainModel = Model(land.Commit());
        if(RingWorld) _terrainModel.MaterialOverride=HillsMaterial(extent);
        _waterModel = Model(water.Commit());
        _waterModel.MaterialOverride=LakeMaterial(extent,_map==MapKind.Tundra,_map==MapKind.Basin);
        _waterModel.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;

        var scenery = new MeshBuilder();
        for(int i=0;i<(LargeWorld?8200:900);i++)
        {
            float x=random.NextSingle()*extent.X,z=random.NextSingle()*extent.Y;
            var p=new Vector3(x,WalkHeight(x,z),z);
            float bank=BankDistance(x,z);
            if(bank<.1f || p.Y>.44f) continue;
            float variation=random.NextSingle();
            if(bank<.24f && variation>.44f)
                for(int j=0;j<4;j++) scenery.Column(p+new Vector3(.023f*j,-.025f,.035f*Mathf.Sin(j*11)),.009f,.06f+variation*.14f,Paint("#a99a54"),4,.002f);
            else if(TerrainAt(new Vector2(x,z)*50) is GroundKind.Meadow or GroundKind.Jungle)
                DrawGrass(scenery,p,variation,i%7==0);
        }
        _sceneryModel = Model(scenery.Commit());
        foreach (var layer in new[] { _terrainModel, _waterModel, _sceneryModel })
        for (int dx = -1; dx <= 1; dx++)
        for (int dy = -1; dy <= 1; dy++)
        {
            if (dx == 0 && dy == 0) continue;
            var tile = Model(layer.Mesh, layer);
            tile.Position = new Vector3(extent.X * dx, 0, extent.Y * dy);
            tile.MaterialOverride = layer.MaterialOverride;
            tile.CastShadow = layer.CastShadow;
        }
        const int mapWidth = 192, mapHeight = 120;
        var miniature = Image.CreateEmpty(mapWidth, mapHeight, false, Image.Format.Rgb8);
        for (int x = 0; x < mapWidth; x++)
        for (int y = 0; y < mapHeight; y++)
        {
            float gx = (x + .5f) * extent.X / mapWidth, gz = (y + .5f) * extent.Y / mapHeight;
            float shade = Mathf.Clamp(.84f + (WalkHeight(gx, gz) - WalkHeight(gx - .3f, gz - .3f)) * 1.3f, .62f, 1.12f);
            var tint = BankDistance(gx, gz) <= 0 ? Paint("#4c7d77") : LandscapeColor(gx, gz);
            miniature.SetPixel(x, y, new Color(tint.R * shade, tint.G * shade, tint.B * shade));
        }
        _minimapTerrain = ImageTexture.CreateFromImage(miniature);

    }

    // A tileable, mipmapped grain field breaks up the snow line and meadow tint
    // independently of the triangle size. Sample it in map space so it stays still.
    private static ImageTexture? _terrainGrain;
    private static ShaderMaterial HillsMaterial(Vector2 extent)
    {
        if(_terrainGrain==null)
        {
            const int side=256;
            var field=Image.CreateEmpty(side,side,false,Image.Format.L8);
            for(int i=0;i<side;i++)
            for(int j=0;j<side;j++)
            {
                var p=new Vector2(i*3600f/side,j*2220f/side);
                float v=Mathf.Clamp(.5f+.66f*Fbm(p,18),0,1);
                field.SetPixel(i,j,new Color(v,v,v));
            }
            field.GenerateMipmaps();
            _terrainGrain=ImageTexture.CreateFromImage(field);
        }
        var shader=new Shader {Code=@"
shader_type spatial;
uniform sampler2D grain : repeat_enable, filter_linear_mipmap;
uniform vec2 extent;
varying vec3 pos;
varying float slope;
void vertex(){
    pos = VERTEX;
    slope = NORMAL.y;
}
void fragment(){
    vec2 uv = pos.xz/extent;
    float a = texture(grain,uv*vec2(8.,7.)).r-.5;
    float b = texture(grain,uv*vec2(31.,28.)+a*.013).r-.5;
    float grit = texture(grain,uv*vec2(86.,79.)).r-.5;
    float fleck = a + b*.53 + grit*.23;
    vec3 earth = pow((COLOR.rgb+.055)/1.055,vec3(2.4));
    float cliff = smoothstep(.265,.72,pos.y+.12*fleck);
    float beds = sin(38.*pos.y+4.*a+2.*b+1.8*sin(uv.x*81.68141));
    vec3 stone = mix(vec3(.075,.092,.118),vec3(.39,.322,.258),
        clamp(slope*.84+.38*fleck+.075*beds,0.,1.));
    float frost = smoothstep(1.18,1.42,pos.y+.26*slope+fleck*.28)
                * smoothstep(.49,.75,slope+.19*fleck);
    vec3 snow = mix(vec3(.48,.6,.72),vec3(.87,.914,.956),clamp(slope+fleck*.35,0.,1.));
    ALBEDO = mix(earth*(1.+.125*fleck),mix(stone,snow,frost),cliff);
    ROUGHNESS = .94;
    SPECULAR = .18;
}"};
        var material=new ShaderMaterial {Shader=shader};
        material.SetShaderParameter("grain",_terrainGrain);
        material.SetShaderParameter("extent",extent);
        return material;
    }

    // Local coordinates repeat with each world tile. Integer wave counts keep the seams quiet.
    private static ShaderMaterial LakeMaterial(Vector2 size,bool cold,bool basin)
    {
        var shader=new Shader { Code = @"
shader_type spatial;
uniform vec2 extent;
uniform vec3 shallows : source_color;
uniform vec3 depths : source_color;
varying vec2 place;
void vertex() { place = VERTEX.xz; }
void fragment() {
    vec2 p = place / extent * 6.2831853;
    float t = TIME * 0.55;
    float swell = sin(dot(p,vec2(9.,13.))+t) + sin(dot(p,vec2(31.,-7.))-t);
    float ripples = sin(dot(p,vec2(42.,135.))+swell+2.*t)
                  + sin(dot(p,vec2(-33.,107.))+1.5*swell-t);
    float d = max(0.,-UV.x);
    float fade = 1. - smoothstep(0.02,0.15,fwidth(place.y));
    float shoal = smoothstep(0.,1.95,d + 0.055*swell);
    vec3 pool = mix(shallows, depths, shoal);
    pool *= 0.97 + .028*swell + .024*ripples*fade;
    float edge = 1.-smoothstep(.0,.23,d+.018*ripples);
    float wash = 1.-smoothstep(.008,.03+fwidth(d),abs(d-.076-.025*swell));
    float glint = smoothstep(1.59,1.99,ripples);
    ALBEDO = mix(pool,vec3(.62,.88,.78),.42*edge + fade*(.16*wash+.13*glint));
    ROUGHNESS = .47;
    SPECULAR = .22;
}" };
        var material=new ShaderMaterial { Shader=shader };
        material.SetShaderParameter("extent",size);
        material.SetShaderParameter("shallows",Paint(cold?"#75a9b4":"#54b9b1"));
        material.SetShaderParameter("depths",Paint(basin?"#27596a":"#205876"));
        return material;
    }

    private static void DrawPine(MeshBuilder mesh, Vector3 p, float height, bool frosted, float lean)
    {
        mesh.Column(p, height * .046f, height * .48f, Paint("#65523d"), 5, height * .031f);
        var tint = Paint("#28523f").Lerp(Paint("#466e53"), lean);
        for (int tier = 0; tier < 3; tier++)
        {
            var foot = p + new Vector3(lean * tier * .023f, height * (.21f + tier * .17f), 0);
            float radius = height * (.32f - tier * .064f);
            float rotation = lean * Mathf.Tau + tier * .22f;
            mesh.Pyramid(foot, radius, height * .44f, 6, tint.Lightened(tier * .06f), rotation);
            if (frosted)
                mesh.Pyramid(foot + Vector3.Up * height * .13f, radius * .75f, height * .35f, 6, Paint("#b4cbc1"), rotation);
        }
    }

    private static void DrawGrass(MeshBuilder mesh, Vector3 p, float variation, bool flowers)
    {
        var leaves = Paint("#788d53").Lerp(Paint("#a6a366"), variation);
        for (int i = 0; i < 3; i++)
        {
            float angle = Mathf.Tau * (variation + i * .33f);
            var along = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
            var across = along.Cross(Vector3.Up) * .018f;
            float height = .095f + .072f * variation;
            var root = p + along * .036f - Vector3.Up * .023f;
            var tip = root + along * (.06f + i * .017f) + Vector3.Up * height;
            mesh.Tri(root - across, root + across, tip, Vector3.Up, leaves);
            mesh.Tri(root + across, root - across, tip, Vector3.Down, leaves.Darkened(.13f));
            if (flowers && i == 1) mesh.Gem(tip, .034f, Paint("#c7ae65"), .67f, 5);
        }
    }
}
