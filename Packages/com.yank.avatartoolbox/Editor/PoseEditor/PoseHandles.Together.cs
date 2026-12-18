using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    // The handle for all characters, with more than one: a ring on the ground around all of them.
    internal sealed partial class PoseHandles
    {
        /// <summary>
        /// The ring in <see cref="s_line"/>; returns how many points. <paramref name="at"/>: where it is taken to move, on its side
        /// toward the camera: in the middle the handles of the characters would lie over it, as they often stand on one point.
        /// </summary>
        private int AllCircle(out Vector3 middle, out Vector3 at, out float radius)
        {
            middle = _stage.TogetherPoint;
            radius = 0f;
            float widest = 0f;
            foreach (var actor in _stage.Actors)
            {
                Vector3 body = actor.ToWorld(actor.BodyPoint);
                body.y = middle.y;
                float unit = (actor.ToWorld(Vector3.up) - actor.ToWorld(Vector3.zero)).magnitude;
                radius = Mathf.Max(radius, (body - middle).magnitude);
                widest = Mathf.Max(widest, Mathf.Max(0.26f * actor.Rig.Scale * unit, 34f * _camera.PixelAt(body)));
            }
            radius += widest * 1.5f;
            // Seen from above: toward the lower edge of the view.
            Vector3 near = -_camera.LookAt(middle), flat = new Vector3(near.x, 0f, near.z);
            if (flat.sqrMagnitude < 0.01f) flat = new Vector3(-_camera.Up.x, 0f, -_camera.Up.z);
            flat = flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector3.back;
            at = middle + flat * radius;
            const int count = 64;
            for (int i = 0; i <= count; i++) s_line[i] = middle + HandleMath.Turned(flat, Vector3.up, 360f * i / count) * radius;
            return count + 1;
        }

        private void RegisterAll()
        {
            int count = AllCircle(out _, out var at, out _);
            if (RingSeen(count)) HandleUtility.AddControl(kAllTurn, Mathf.Max(0f, HandleMath.ToLine(_mouse, s_flat, count) - 2f));
            if (!Moves || !_camera.Sees(at)) return;
            if (BodyArrow(at, Vector3.up, out var neck, out var tip)) HandleUtility.AddControl(kAllUp, Mathf.Max(0f, HandleMath.ToSegment(_mouse, _camera.ToGui(neck), _camera.ToGui(tip)) - 4f));
            HandleUtility.AddControl(kAll, Mathf.Max(0f, (_mouse - _camera.ToGui(at)).magnitude - 9f));
        }

        /// <summary>The ring as it lies on the screen, in <see cref="s_flat"/>. False when a part of it is behind the camera: that can't be drawn or clicked.</summary>
        private bool RingSeen(int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (!_camera.Sees(s_line[i])) return false;
                s_flat[i] = _camera.ToGui(s_line[i]);
            }
            return true;
        }

        private void PressAll(Ray ray)
        {
            AllCircle(out _held.From, out _, out float radius);
            _held.Done = true;
            if (_held.Grip == Grip.AllTurn) Wind(ray, Vector3.up, radius);
            else Grab(ray, Vector3.up);
        }

        private void DrawAll()
        {
            int count = AllCircle(out _, out var at, out _);
            Color color = Handles.centerColor, lit = Color.white;
            bool turn = _hovered == kAllTurn, lift = _hovered == kAllUp, move = _hovered == kAll;
            if (RingSeen(count))
            {
                _over.Polyline(s_line, count, turn ? 5.2f : 3.8f, Faded(kEdge, 0.5f));
                _over.Polyline(s_line, count, turn ? 3.4f : 2f, turn ? lit : color);
            }
            if (!_camera.Sees(at)) return;
            if (_held.Grip == Grip.AllTurn && _held.Moving) Angle(at);
            if (!Moves) return;
            float pixel = _camera.PixelAt(at) * PoseView.HandleSize;
            if (BodyArrow(at, Vector3.up, out var neck, out var tip))
            {
                Vector3 head = Vector3.Lerp(neck, tip, 0.7f);
                _over.Line(neck, head, lift ? 3.4f : 2f, lift ? lit : color);
                _over.Cone(head, tip, pixel * 4.5f, lift ? lit : color);
            }
            // Flat on the ground, as the one of a single body.
            float half = pixel * (move ? 10f : 8f);
            Vector3 x = Vector3.right * half, z = Vector3.forward * half;
            _over.Quad(at - x, at + z, at + x, at - z, Faded(move ? lit : color, 0.9f), kEdge, 1.2f);
        }
    }
}
