using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private static Color Skin(Race race) => Paint(race switch
    {
        Race.Orcs => "#87aa62", Race.Pigfolk => "#e7a081", _ => "#efbd89"
    });

    // The portrait, worker and barracks preview share facial geometry. Small
    // details stay on the face mesh instead of becoming extra scene nodes.
    private static void FolkHead(MeshBuilder b, Race race, UnitJob job, Color cloth, Vector3 at, float size)
    {
        var skin = Skin(race);
        var ink = Paint("#30282a");
        var ivory = Paint("#fff1c7");
        var brass = Paint("#f0bc63");
        var prev = b.Xf;
        var basis = prev * new Transform3D(Basis.Identity.Scaled(Vector3.One*size),at);
        b.Xf = basis;
        b.Column(new(0,-.075f,0),.083f,.145f,skin,8,.099f);
        b.Column(new(0,-.083f,0),.063f,.026f,skin.Darkened(.09f),8,.087f);
        if (race == Race.Pigfolk)
        {
            var rose = Paint("#cc746b");
            b.Box(new(0,-.02f,.102f),new(.113f,.071f,.057f),rose);
            foreach (float side in new[]{-1f,1f})
            {
                b.Box(new(.024f*side,-.018f,.132f),new(.018f,.028f,.008f),ink);
                b.Xf = basis * new Transform3D(new Basis(Vector3.Back,-.52f*side),new(.084f*side,.034f,.007f));
                b.Pyramid(Vector3.Zero,.052f,.105f,4,skin);
                b.Pyramid(new(0,0,.024f),.032f,.073f,4,rose);
                b.Xf = basis;
            }
        }
        else if (race == Race.Orcs)
        {
            b.Box(new(0,-.048f,.065f),new(.147f,.066f,.078f),skin.Darkened(.035f));
            b.Box(new(0,-.028f,.106f),new(.103f,.011f,.008f),ink);
            b.Box(new(0,-.001f,.095f),new(.054f,.033f,.023f),skin.Darkened(.13f));
            foreach (float side in new[]{-1f,1f})
            {
                b.Pyramid(new(.053f*side,-.053f,.109f),.019f,.062f,6,ivory);
                b.Xf = basis * new Transform3D(new Basis(Vector3.Back,-1.06f*side),new(.078f*side,.006f,0));
                b.Pyramid(Vector3.Zero,.04f,.078f,5,skin);
                b.Xf = basis;
                b.Gem(new(.119f*side,.009f,.021f),.015f,brass,1.25f);
            }
        }
        else
        {
            b.Box(new(0,-.038f,.087f),new(.046f,.008f,.006f),Paint("#8c5440"));
            b.Column(new(0,-.105f,-.057f),.079f,.163f,Paint("#e4bb72"),7,.071f);
            foreach (float side in new[]{-1f,1f})
            {
                b.Xf = basis * new Transform3D(new Basis(Vector3.Back,-1.14f*side),new(.072f*side,-.002f,0));
                b.Pyramid(Vector3.Zero,.046f,.134f,5,skin);
                b.Pyramid(new(0,.017f,.02f),.026f,.086f,5,Paint("#d58c68"));
                b.Xf = basis;
                b.Gem(new(.105f*side,-.025f,.018f),.014f,Paint("#6ae8c2"),1.77f);
            }
        }
        foreach (float side in new[]{-1f,1f})
        {
            float x = side*(race==Race.Pigfolk?.053f:.04f);
            b.Box(new(x,.014f,.087f),new(.019f,.03f,.017f),ink);
            b.Box(new(x-.003f,.022f,.096f),new(.007f,.009f,.003f),ivory);
            if(race==Race.Orcs)
            {
                b.Xf = basis * new Transform3D(new Basis(Vector3.Back,.22f*side),new(x,.036f,.086f));
                b.Box(Vector3.Zero,new(.063f,.016f,.014f),Paint("#455031"));
                b.Xf = basis;
            }
        }
        var cap = job is UnitJob.Guard or UnitJob.Spear ? Paint("#88929a") : cloth;
        if (job==UnitJob.Laborer && race==Race.Orcs)
        {
            b.Column(new(0,.054f,0),.108f,.043f,Paint("#784331"),8);
            b.Column(new(0,.092f,0),.091f,.031f,ink,8,.074f);
            b.Gem(new(0,.14f,-.016f),.057f,ink,.88f);
            b.Box(new(0,.076f,.102f),new(.054f,.034f,.008f),brass);
        }
        else if (job==UnitJob.Laborer && race==Race.Pigfolk)
        {
            b.Column(new(0,.07f,0),.124f,.023f,Paint("#d5a762"),10);
            b.Column(new(0,.09f,0),.088f,.06f,Paint("#efd088"),8,.059f);
            b.Column(new(0,.094f,0),.09f,.017f,cloth,8,.085f);
        }
        else
        {
            b.Column(new(0,.05f,0),.107f,.03f,brass,8);
            b.Column(new(0,.078f,0),.109f,.047f,cap,8,.083f);
            b.Pyramid(new(0,.122f,0),.089f,race==Race.Elves?.096f:.043f,8,cap);
            if (race==Race.Elves) b.Gem(new(0,.082f,.108f),.023f,Paint("#a0efd2"),1.7f,5);
        }
        b.Xf = prev;
    }
}
