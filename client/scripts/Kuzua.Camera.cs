using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private float _orbit;
    private Vector2? _panPointer;
    private bool _edgeArmed;
    private const float OrbitSpeed = Mathf.Pi * .56f;
    private const float ScrollBand = 14f;

    private bool CameraAvailable => _hud?.Visible == true && _councilSheet==null && _catalog == null && !_journal.Visible &&
        !_lobbyPanel.Visible && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit) &&
        !GetChildren().OfType<Window>().Any(dialog => dialog.Visible);

    private void ResetMouseCamera()
    {
        _panPointer = null;
        _edgeArmed = false;
    }

    private bool CameraPointer(InputEvent input)
    {
        if (input is InputEventMouseButton { ButtonIndex:MouseButton.Middle, Pressed:false })
        {
            bool wasPanning = _panPointer.HasValue;
            _panPointer = null;
            return wasPanning;
        }
        if (input is not InputEventMouseMotion motion) return false;
        if (!CameraAvailable) { ResetMouseCamera(); return false; }
        _edgeArmed = true;
        if (_panPointer is not { } previous) return false;
        if ((motion.ButtonMask & MouseButtonMask.Middle) == 0) { _panPointer = null; return false; }
        var pointer = GetGlobalTransformWithCanvas().AffineInverse() * motion.Position;
        _focus = Wrap(_focus + ProjectDrag(previous - pointer));
        _panPointer = pointer;
        return true;
    }

    private Vector2 ProjectDrag(Vector2 pixels)
    {
        // Compare the two rays on the same plane. Terrain heights would otherwise
        // yank the camera sideways when the cursor crosses a ridge.
        Vector2 OnPlane(Vector2 pixel)
        {
            var origin = _camera.ProjectRayOrigin(pixel);
            var ray = _camera.ProjectRayNormal(pixel);
            var hit = origin - ray * (origin.Y / ray.Y);
            return new Vector2(hit.X,hit.Z) * 50;
        }
        return OnPlane(Size*.5f+pixels) - OnPlane(Size*.5f);
    }

    private static Vector2 EdgeVector(Vector2 pointer, Vector2 size)
    {
        if (pointer.X < 0 || pointer.Y < 0 || pointer.X > size.X || pointer.Y > size.Y) return Vector2.Zero;
        static float Axis(float x, float length) => Mathf.SmoothStep(length-ScrollBand,length-1,x)
            - (1-Mathf.SmoothStep(1,ScrollBand,x));
        return new Vector2(Axis(pointer.X,size.X),Axis(pointer.Y,size.Y)).LimitLength();
    }

    private void ReadCamera(double dt)
    {
        if (dt <= 0) return;
        if (!CameraAvailable || !GetWindow().HasFocus()) { ResetMouseCamera(); return; }
        if (_panPointer != null) return;
        static int Axis(Key positive, Key negative) =>
            (Input.IsPhysicalKeyPressed(positive) ? 1 : 0) - (Input.IsPhysicalKeyPressed(negative) ? 1 : 0);
        var keys = new Vector2(Axis(Key.D, Key.A), Axis(Key.S, Key.W));
        var edge = _edgeArmed ? EdgeVector(GetLocalMousePosition(),Size) : Vector2.Zero;
        MoveCamera(keys,edge,Axis(Key.E,Key.Q),(float)Math.Min(dt,.1));
    }

    private void MoveCamera(Vector2 keys, Vector2 edge, float turn, float step)
    {
        _orbit = Mathf.Wrap(_orbit + turn*step*OrbitSpeed,-Mathf.Pi,Mathf.Pi);
        if (edge.IsZeroApprox() && keys.IsZeroApprox()) return;
        var scroll = edge.IsZeroApprox() ? keys.Normalized()*.84f : edge*1.55f;
        _focus = Wrap(_focus + ProjectDrag(scroll*Size.Y*step));
    }
}
