using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Collects flat shapes in the scene and draws them in one go: with hundreds of joints, one draw call each would be slow.
    /// Sizes are GUI pixels unless said otherwise. The edges fade out over a pixel, so they are smooth without antialiasing.
    /// </summary>
    internal sealed class GizmoBatch
    {
        private readonly List<Vector3> _points = new List<Vector3>(4096);
        private readonly List<Color32> _colors = new List<Color32>(4096);
        private readonly List<int> _triangles = new List<int>(12288);
        private GizmoCamera _camera;
        private float _pull;

        /// <summary>Everything added is this much fainter.</summary>
        public float Opacity = 1f;

        // One mesh for each batch drawn in a view: a mesh filled again before it is drawn would show the second shapes twice.
        private static readonly Mesh[] s_meshes = new Mesh[2];
        private static Material s_material;
        private readonly int _slot;
        private static readonly int s_zTest = Shader.PropertyToID("_ZTest"), s_color = Shader.PropertyToID("_Color");

        /// <summary>A circle's points, for a few numbers of them.</summary>
        private static readonly Vector2[][] s_circles = { Circle(12), Circle(20), Circle(32), Circle(64) };

        private static Vector2[] Circle(int count)
        {
            var points = new Vector2[count + 1];
            for (int i = 0; i <= count; i++) points[i] = new Vector2(Mathf.Cos(Mathf.PI * 2f * i / count), Mathf.Sin(Mathf.PI * 2f * i / count));
            return points;
        }

        public GizmoBatch(int slot) => _slot = slot;

        private static Vector2[] CircleFor(float radius) => s_circles[radius < 5f ? 0 : radius < 14f ? 1 : radius < 40f ? 2 : 3];

        public void Begin(in GizmoCamera camera, float pull = 0f)
        {
            _camera = camera;
            _pull = pull;
            _points.Clear();
            _colors.Clear();
            _triangles.Clear();
            Opacity = 1f;
        }

        // ── Shapes ──

        /// <summary>
        /// A colour as the points have it: multiplied by its alpha here, not when drawn. The Scene view collects all handles in a
        /// clear picture of its own and lays that over the scene; what is blended in there the usual way would have its alpha
        /// counted twice, and shine. Once for a shape, not for each point: that took most of the time.
        /// </summary>
        private Color32 Tone(Color color)
        {
            float a = color.a * Opacity;
            return new Color(color.r * a, color.g * a, color.b * a, a);
        }

        /// <summary>Where a shape fades out.</summary>
        private static readonly Color32 s_clear = new Color32(0, 0, 0, 0);

        private int Point(Vector3 at, Color32 tone)
        {
            _points.Add(_pull > 0f ? _camera.Pull(at, _pull) : at);
            _colors.Add(tone);
            return _points.Count - 1;
        }

        private void Triangle(int a, int b, int c)
        {
            _triangles.Add(a);
            _triangles.Add(b);
            _triangles.Add(c);
        }

        private void Strip(int a, int b, int c, int d)
        {
            Triangle(a, b, c);
            Triangle(b, d, c);
        }

        public void Disc(Vector3 at, float radius, Color color)
        {
            if (!_camera.Sees(at)) return;
            var circle = CircleFor(radius);
            float pixel = _camera.PixelAt(at), inner = Mathf.Max(0f, radius - 0.5f) * pixel, outer = (radius + 0.5f) * pixel;
            var tone = Tone(color);
            int middle = Point(at, tone), last = -1;
            foreach (var c in circle)
            {
                Vector3 way = _camera.Right * c.x + _camera.Up * c.y;
                int now = Point(at + way * inner, tone);
                Point(at + way * outer, s_clear);
                if (last >= 0)
                {
                    Triangle(middle, last, now);
                    Strip(last, last + 1, now, now + 1);
                }
                last = now;
            }
        }

        /// <summary>A circle's outline, level with the screen.</summary>
        public void Ring(Vector3 at, float radius, float width, Color color)
        {
            if (!_camera.Sees(at)) return;
            var circle = CircleFor(radius);
            float pixel = _camera.PixelAt(at);
            var tone = Tone(color);
            int last = -1;
            foreach (var c in circle)
            {
                Vector3 way = (_camera.Right * c.x + _camera.Up * c.y) * pixel;
                int now = Point(at + way * (radius - width * 0.5f - 0.5f), s_clear);
                Point(at + way * (radius - width * 0.5f + 0.5f), tone);
                Point(at + way * (radius + width * 0.5f - 0.5f), tone);
                Point(at + way * (radius + width * 0.5f + 0.5f), s_clear);
                if (last >= 0)
                    for (int k = 0; k < 3; k++) Strip(last + k, last + k + 1, now + k, now + k + 1);
                last = now;
            }
        }

        public void Line(Vector3 a, Vector3 b, float width, Color color) => Line(a, b, width, color, color);

        public void Line(Vector3 a, Vector3 b, float width, Color colorA, Color colorB)
        {
            if (!Clip(ref a, ref b)) return;
            // Thinner than a pixel can't be; fainter can.
            if (width < 1f)
            {
                colorA.a *= width;
                colorB.a *= width;
                width = 1f;
            }
            int first = End(a, b - a, width, colorA), second = End(b, b - a, width, colorB);
            for (int k = 0; k < 3; k++) Strip(first + k, first + k + 1, second + k, second + k + 1);
        }

        private int End(Vector3 at, Vector3 along, float width, Color color)
        {
            Vector3 side = Vector3.Cross(along, _camera.LookAt(at)).normalized * _camera.PixelAt(at);
            float half = width * 0.5f;
            var tone = Tone(color);
            int first = Point(at - side * (half + 0.5f), s_clear);
            Point(at - side * (half - 0.5f), tone);
            Point(at + side * (half - 0.5f), tone);
            Point(at + side * (half + 0.5f), s_clear);
            return first;
        }

        /// <summary>The part of a line that lies before the camera.</summary>
        private bool Clip(ref Vector3 a, ref Vector3 b)
        {
            if (_camera.Orthographic) return true;
            const float near = 0.02f;
            float da = _camera.DepthOf(a), db = _camera.DepthOf(b);
            if (da < near && db < near) return false;
            if (da < near) a = Vector3.LerpUnclamped(a, b, (near - da) / (db - da));
            else if (db < near) b = Vector3.LerpUnclamped(b, a, (near - db) / (da - db));
            return true;
        }

        /// <summary>Dashes as long as the gaps between them, <paramref name="dash"/> pixels.</summary>
        public void Dashed(Vector3 a, Vector3 b, float width, float dash, Color color)
        {
            if (!Clip(ref a, ref b)) return;
            float pixel = Mathf.Min(_camera.PixelAt(a), _camera.PixelAt(b));
            int count = Mathf.Clamp((int)((b - a).magnitude / (pixel * dash * 2f)), 1, 200);
            for (int i = 0; i < count; i++) Line(Vector3.Lerp(a, b, (i + 0.25f) / count), Vector3.Lerp(a, b, (i + 0.75f) / count), width, color);
        }

        public void Polyline(Vector3[] points, int count, float width, Color color)
        {
            for (int i = 1; i < count; i++) Line(points[i - 1], points[i], width, color);
        }

        public void Triangle(Vector3 a, Vector3 b, Vector3 c, Color color)
        {
            if (!_camera.Sees(a) || !_camera.Sees(b) || !_camera.Sees(c)) return;
            var tone = Tone(color);
            Triangle(Point(a, tone), Point(b, tone), Point(c, tone));
        }

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color fill, Color edge, float width)
        {
            Triangle(a, b, c, fill);
            Triangle(a, c, d, fill);
            if (width <= 0f) return;
            Line(a, b, width, edge);
            Line(b, c, width, edge);
            Line(c, d, width, edge);
            Line(d, a, width, edge);
        }

        /// <summary>A shape level with the screen: a square (turned by 45° a diamond).</summary>
        public void Square(Vector3 at, float half, bool diamond, Color fill, Color edge, float width)
        {
            float pixel = _camera.PixelAt(at) * half;
            Vector3 x = _camera.Right * pixel, y = _camera.Up * pixel;
            if (diamond) Quad(at - x, at + y, at + x, at - y, fill, edge, width);
            else Quad(at - x - y, at - x + y, at + x + y, at + x - y, fill, edge, width);
        }

        /// <summary>
        /// The outline of two balls and what lies between them, as it is seen, filled. The radii are metres.
        /// </summary>
        public void Capsule(Vector3 a, float ra, Vector3 b, float rb, Color fill, Color edge, float width)
        {
            if (!_camera.Sees(a) || !_camera.Sees(b)) return;
            Vector3 look = _camera.LookAt((a + b) * 0.5f), way = b - a;
            way -= look * Vector3.Dot(way, look);
            float far = way.magnitude;
            // One ball lies before the other.
            if (far <= Mathf.Abs(ra - rb) + 1e-5f)
            {
                if (rb > ra) (a, ra) = (b, rb);
                (b, rb, way) = (a, ra, _camera.Up);
                far = 1f;
            }
            Vector3 along = way / far, side = Vector3.Cross(look, along);
            // Where the tangent of both touches them.
            float lean = (a == b) ? 0f : Mathf.Asin(Mathf.Clamp((ra - rb) / far, -1f, 1f));
            const int steps = 10;
            var tone = Tone(fill);
            int middle = Point((a + b) * 0.5f, tone), last = -1, first = -1;
            Vector3 lastAt = default, firstAt = default;
            for (int end = 0; end < 2; end++)
                for (int i = 0; i <= steps; i++)
                {
                    // From one side over the far end to the other, then back over the near end.
                    float angle = end == 0 ? Mathf.Lerp(lean - Mathf.PI * 0.5f, Mathf.PI * 0.5f - lean, (float)i / steps) : Mathf.Lerp(Mathf.PI * 0.5f - lean, Mathf.PI * 1.5f + lean, (float)i / steps);
                    Vector3 at = (end == 0 ? b : a) + (along * Mathf.Cos(angle) + side * Mathf.Sin(angle)) * (end == 0 ? rb : ra);
                    int now = Point(at, tone);
                    if (last >= 0)
                    {
                        Triangle(middle, last, now);
                        if (width > 0f) Line(lastAt, at, width, edge);
                    }
                    else (first, firstAt) = (now, at);
                    // Line() adds points of its own.
                    last = now;
                    lastAt = at;
                }
            Triangle(middle, last, first);
            if (width > 0f) Line(lastAt, firstAt, width, edge);
        }

        private static readonly Vector3[] s_ring = new Vector3[4];

        /// <summary>
        /// A bone: a long diamond with four sides, thickest near its start. Only the sides that face the camera are drawn, the
        /// ones to the right darker. <paramref name="thick"/>: metres. <paramref name="facing"/>: turns it around its length.
        /// </summary>
        public void Bone(Vector3 from, Vector3 to, float thick, Vector3 facing, Color color, Color edge, float width)
        {
            Vector3 way = to - from;
            if (way.sqrMagnitude < 1e-10f || !_camera.Sees(from) || !_camera.Sees(to)) return;
            HandleMath.Across(way.normalized, facing, out var u, out var v);
            Vector3 belly = from + way * 0.2f;
            s_ring[0] = belly + u * thick;
            s_ring[1] = belly + v * thick;
            s_ring[2] = belly - u * thick;
            s_ring[3] = belly - v * thick;
            Vector3 middle = belly;
            for (int i = 0; i < 4; i++)
                for (int tip = 0; tip < 2; tip++)
                {
                    Vector3 a = s_ring[i], b = s_ring[(i + 1) & 3], c = tip == 0 ? from : to;
                    Vector3 normal = Vector3.Cross(b - a, c - a);
                    if (Vector3.Dot(normal, (a + b + c) / 3f - middle) < 0f) normal = -normal;
                    if (Vector3.Dot(normal, _camera.LookAt(a)) > 0f) continue;
                    float light = 0.82f - 0.2f * Vector3.Dot(normal.normalized, _camera.Right);
                    Triangle(a, b, c, new Color(color.r * light, color.g * light, color.b * light, color.a));
                    if (width <= 0f) continue;
                    Line(a, b, width, edge);
                    Line(b, c, width, edge);
                    Line(c, a, width, edge);
                }
        }

        /// <summary>An arrow's head. <paramref name="radius"/> and the way to its tip are metres.</summary>
        public void Cone(Vector3 from, Vector3 tip, float radius, Color color)
        {
            Vector3 way = tip - from;
            if (way.sqrMagnitude < 1e-12f) return;
            Vector3 axis = way.normalized;
            HandleMath.Across(axis, _camera.Up, out var u, out var v);
            var circle = s_circles[1];
            var dark = new Color(color.r * 0.72f, color.g * 0.72f, color.b * 0.72f, color.a);
            bool behind = Vector3.Dot(axis, _camera.LookAt(from)) > 0f;
            for (int i = 1; i < circle.Length; i++)
            {
                Vector3 wa = u * circle[i - 1].x + v * circle[i - 1].y, wb = u * circle[i].x + v * circle[i].y, a = from + wa * radius, b = from + wb * radius;
                Vector3 normal = ((wa + wb) * way.magnitude + axis * (2f * radius)).normalized;
                if (Vector3.Dot(normal, _camera.LookAt(a)) < 0f)
                {
                    float light = 0.86f - 0.14f * Vector3.Dot(normal, _camera.Right);
                    Triangle(a, b, tip, new Color(color.r * light, color.g * light, color.b * light, color.a));
                }
                if (behind) Triangle(from, a, b, dark);
            }
        }

        // ── Drawing ──

        /// <summary>Draws what was collected over the scene. <paramref name="covered"/>: what becomes of it behind something, down to <paramref name="faded"/>.</summary>
        public void Draw(CoveredShow covered = CoveredShow.Show, float faded = 0f)
        {
            if (_triangles.Count == 0 || Event.current.type != EventType.Repaint) return;
            if (s_meshes[_slot] == null || s_material == null) Make();
            var mesh = s_meshes[_slot];
            mesh.Clear();
            mesh.SetVertices(_points);
            mesh.SetColors(_colors);
            mesh.SetTriangles(_triangles, 0, false);
            if (covered == CoveredShow.Show) Pass(mesh, CompareFunction.Always, 1f);
            else
            {
                if (covered == CoveredShow.Fade && faded > 0f) Pass(mesh, CompareFunction.Greater, faded);
                Pass(mesh, CompareFunction.LessEqual, 1f);
            }
        }

        private static void Pass(Mesh mesh, CompareFunction test, float alpha)
        {
            s_material.SetInt(s_zTest, (int)test);
            // In a Linear project Unity converts the colour part of it on the way, but not the alpha: what is faded would turn dark.
            float shade = QualitySettings.activeColorSpace == ColorSpace.Linear ? Mathf.LinearToGammaSpace(alpha) : alpha;
            s_material.SetColor(s_color, new Color(shade, shade, shade, alpha));
            s_material.SetPass(0);
            Graphics.DrawMeshNow(mesh, Matrix4x4.identity);
        }

        private static void Make()
        {
            Forget();
            for (int i = 0; i < s_meshes.Length; i++)
            {
                s_meshes[i] = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32, name = "Pose Editor Handles" };
                s_meshes[i].MarkDynamic();
            }
            s_material = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave, name = "Pose Editor Handles" };
            s_material.SetInt("_SrcBlend", (int)BlendMode.One);
            s_material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            s_material.SetInt("_Cull", (int)CullMode.Off);
            s_material.SetInt("_ZWrite", 0);
            AssemblyReloadEvents.beforeAssemblyReload += Forget;
        }

        private static void Forget()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Forget;
            for (int i = 0; i < s_meshes.Length; i++)
            {
                if (s_meshes[i] != null) Object.DestroyImmediate(s_meshes[i]);
                s_meshes[i] = null;
            }
            if (s_material != null) Object.DestroyImmediate(s_material);
            s_material = null;
        }
    }
}
