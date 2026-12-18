using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>What of a Scene view's camera the handles need: where a point shows, how big a pixel is there, what the mouse points at.</summary>
    internal readonly struct GizmoCamera
    {
        public readonly Vector3 Position, Right, Up, Forward;
        public readonly bool Orthographic;
        /// <summary>Metres a GUI pixel covers: at 1 m from the camera, or anywhere when it is orthographic.</summary>
        public readonly float Pixel;
        /// <summary>The middle of the view in GUI coordinates.</summary>
        public readonly Vector2 Middle;

        public GizmoCamera(Vector3 position, Vector3 right, Vector3 up, Vector3 forward, bool orthographic, float pixel, Vector2 middle)
        {
            Position = position;
            Right = right;
            Up = up;
            Forward = forward;
            Orthographic = orthographic;
            Pixel = pixel;
            Middle = middle;
        }

        /// <summary>Where a point shows in the view, in GUI coordinates.</summary>
        public Vector2 ToGui(Vector3 point)
        {
            Vector3 way = point - Position;
            float pixel = PixelAt(point);
            return new Vector2(Middle.x + Vector3.Dot(way, Right) / pixel, Middle.y - Vector3.Dot(way, Up) / pixel);
        }

        /// <summary>What lies under a place in the view.</summary>
        public Ray RayAt(Vector2 gui)
        {
            Vector3 off = (Right * (gui.x - Middle.x) - Up * (gui.y - Middle.y)) * Pixel;
            return Orthographic ? new Ray(Position + off, Forward) : new Ray(Position, Forward + off);
        }

        /// <summary>How far a point lies before the camera, along its view.</summary>
        public float DepthOf(Vector3 point) => Vector3.Dot(point - Position, Forward);

        /// <summary>The length that covers one GUI pixel at a point.</summary>
        public float PixelAt(Vector3 point) => Orthographic ? Pixel : Pixel * Mathf.Max(DepthOf(point), 0.001f);

        /// <summary>From the camera to a point, length 1.</summary>
        public Vector3 LookAt(Vector3 point) => Orthographic ? Forward : (point - Position).normalized;

        /// <summary>Whether a point can be drawn at all.</summary>
        public bool Sees(Vector3 point) => Orthographic || DepthOf(point) > 0.01f;

        /// <summary>A point nearer to the camera that shows at the same place.</summary>
        public Vector3 Pull(Vector3 point, float by)
        {
            if (Orthographic) return point - Forward * by;
            Vector3 way = point - Position;
            float far = way.magnitude;
            // Never through the camera.
            return far < 1e-4f ? point : Position + way * (Mathf.Max(far - by, far * 0.1f) / far);
        }
    }

    /// <summary>The handles' geometry, without Unity's native calls, so it can be tested outside the editor.</summary>
    internal static class HandleMath
    {
        /// <summary>Below this (15°) a plane or ring is seen too much from its edge to find the mouse on it.</summary>
        public const float Edge = 0.259f;

        // ── The mouse in space ──

        /// <summary>Where a ray meets a plane; false when it runs along it or away from it.</summary>
        public static bool OnPlane(Ray ray, Vector3 through, Vector3 normal, out Vector3 point)
        {
            float slant = Vector3.Dot(ray.direction, normal);
            point = through;
            if (Mathf.Abs(slant) < 1e-5f) return false;
            float far = Vector3.Dot(through - ray.origin, normal) / slant;
            if (far <= 0f) return false;
            point = ray.origin + ray.direction * far;
            return true;
        }

        /// <summary>The point of an axis nearest to a ray.</summary>
        public static bool OnAxis(Ray ray, Vector3 through, Vector3 axis, out Vector3 point)
        {
            Vector3 to = through - ray.origin;
            float slant = Vector3.Dot(axis, ray.direction), square = 1f - slant * slant;
            point = through;
            if (square < 1e-4f) return false;
            float along = (slant * Vector3.Dot(to, ray.direction) - Vector3.Dot(to, axis)) / square;
            point = through + axis * along;
            // Past the axis' vanishing point the nearest one lies behind the camera.
            return Vector3.Dot(to, ray.direction) + slant * along > 0f;
        }

        /// <summary>
        /// The mouse on a plane to drag along. A plane seen from its edge has no place under the mouse that makes sense: the
        /// drag then goes level with the screen, and only what of it lies in the plane counts.
        /// </summary>
        public static bool Along(Ray ray, Vector3 through, Vector3 normal, Vector3 look, out Vector3 point)
        {
            if (Mathf.Abs(Vector3.Dot(normal, look)) >= Edge) return OnPlane(ray, through, normal, out point);
            if (!OnPlane(ray, through, look, out point)) return false;
            point -= normal * Vector3.Dot(point - through, normal);
            return true;
        }

        // ── Turning ──

        /// <summary>Degrees <paramref name="from"/> has to turn around an axis to point the way of <paramref name="to"/>, −180 … 180.</summary>
        public static float AngleAround(Vector3 from, Vector3 to, Vector3 axis)
        {
            axis = axis.normalized;
            from -= axis * Vector3.Dot(from, axis);
            to -= axis * Vector3.Dot(to, axis);
            return Mathf.Atan2(Vector3.Dot(axis, Vector3.Cross(from, to)), Vector3.Dot(from, to)) * Mathf.Rad2Deg;
        }

        public static Quaternion Turn(Vector3 axis, float degrees)
        {
            axis = axis.normalized;
            float half = degrees * 0.5f * Mathf.Deg2Rad, sin = Mathf.Sin(half);
            return new Quaternion(axis.x * sin, axis.y * sin, axis.z * sin, Mathf.Cos(half));
        }

        /// <summary>A vector turned around an axis of length 1.</summary>
        public static Vector3 Turned(Vector3 vector, Vector3 axis, float degrees)
        {
            float angle = degrees * Mathf.Deg2Rad, cos = Mathf.Cos(angle);
            return vector * cos + Vector3.Cross(axis, vector) * Mathf.Sin(angle) + axis * (Vector3.Dot(axis, vector) * (1f - cos));
        }

        /// <summary>The turn of a ball whose front goes with the mouse. <paramref name="by"/>: GUI pixels, down is positive.</summary>
        public static Quaternion Roll(Vector2 by, Vector3 right, Vector3 up, float radius)
        {
            float way = by.magnitude;
            return way < 1e-4f ? Quaternion.identity : Turn(-(up * by.x + right * by.y), way / radius * Mathf.Rad2Deg);
        }

        public static float Snap(float value, float step) => step > 0f ? Mathf.Round(value / step) * step : value;

        /// <summary>A vector snapped along three axes.</summary>
        public static Vector3 Snap(Vector3 value, float step, Vector3 x, Vector3 y, Vector3 z) =>
            step > 0f ? x * Snap(Vector3.Dot(value, x), step) + y * Snap(Vector3.Dot(value, y), step) + z * Snap(Vector3.Dot(value, z), step) : value;

        /// <summary>Two directions across an axis and each other, with <paramref name="toward"/> in the first one's half.</summary>
        public static void Across(Vector3 axis, Vector3 toward, out Vector3 u, out Vector3 v)
        {
            u = toward - axis * Vector3.Dot(toward, axis);
            if (u.sqrMagnitude < 1e-8f) u = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right);
            u = u.normalized;
            v = Vector3.Cross(axis, u);
        }

        // ── Distances in the window ──

        public static float ToSegment(Vector2 point, Vector2 a, Vector2 b)
        {
            Vector2 way = b - a;
            float square = way.sqrMagnitude, t = square < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(point - a, way) / square);
            return (point - a - way * t).magnitude;
        }

        /// <summary>To a shape that is <paramref name="ra"/> wide around one point and <paramref name="rb"/> around another; 0 inside.</summary>
        public static float ToCapsule(Vector2 point, Vector2 a, float ra, Vector2 b, float rb)
        {
            Vector2 way = b - a;
            float square = way.sqrMagnitude, t = square < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(point - a, way) / square);
            return Mathf.Max(0f, (point - a - way * t).magnitude - Mathf.Lerp(ra, rb, t));
        }

        public static float ToLine(Vector2 point, Vector2[] line, int count)
        {
            float nearest = float.MaxValue;
            for (int i = 1; i < count; i++) nearest = Mathf.Min(nearest, ToSegment(point, line[i - 1], line[i]));
            return nearest;
        }

        /// <summary>To a four-sided shape without dents; 0 inside.</summary>
        public static float ToQuad(Vector2 point, Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float ab = Side(point, a, b), bc = Side(point, b, c), cd = Side(point, c, d), da = Side(point, d, a);
            if (ab >= 0f && bc >= 0f && cd >= 0f && da >= 0f || ab <= 0f && bc <= 0f && cd <= 0f && da <= 0f) return 0f;
            return Mathf.Min(Mathf.Min(ToSegment(point, a, b), ToSegment(point, b, c)), Mathf.Min(ToSegment(point, c, d), ToSegment(point, d, a)));
        }

        private static float Side(Vector2 point, Vector2 a, Vector2 b) => (b.x - a.x) * (point.y - a.y) - (b.y - a.y) * (point.x - a.x);

        /// <summary>
        /// How little a strand of hair is meant, for the one with the least to be picked: pixels from the mouse, and up to 60 for one that
        /// lies behind another. <paramref name="behind"/>: by how much, 1 is enough for all 60. <paramref name="kept"/>: it is the one now.
        /// </summary>
        public static float StrandScore(float off, float behind, bool kept) => off + 60f * Mathf.Clamp01(behind) - (kept ? 4f : 0f);

        /// <summary>1 near the mouse, 0 farther off than <paramref name="limit"/>, fading in between. No limit: always 1.</summary>
        public static float Nearness(float distance, float limit) => limit <= 0f ? 1f : Mathf.Clamp01((limit - distance) / (limit * 0.3f));
    }

    /// <summary>
    /// The mouse as an angle around an axis, for rings. Seen from the side, where the circle is hardly more than a line, the
    /// mouse moves over a cylinder around the axis instead, on the side that was grabbed. Which of both is decided at the start
    /// and stays so for the whole drag.
    /// </summary>
    internal struct TurnDrag
    {
        private Vector3 _centre, _axis, _look, _side, _first;
        private float _radius, _far, _last;
        private bool _flat, _back;

        /// <summary>The way from the centre to where it was grabbed.</summary>
        public Vector3 From => _first;

        /// <summary>
        /// <paramref name="look"/>: from the camera to the centre, as long as it is far; length 1 will do for an orthographic one
        /// (<paramref name="level"/>). <paramref name="grabbed"/>: the way from the centre to what is dragged, across the axis;
        /// <paramref name="radius"/>: how far off that is.
        /// </summary>
        public void Begin(Ray ray, Vector3 centre, Vector3 axis, Vector3 look, bool level, Vector3 grabbed, float radius)
        {
            _centre = centre;
            _axis = axis.normalized;
            _look = look.normalized;
            _radius = Mathf.Max(radius, 1e-5f);
            // The camera is outside the cylinder.
            _far = level ? 1e6f : Mathf.Max(look.magnitude / _radius, 1.1f);
            _last = 0f;
            _first = grabbed;
            _flat = Mathf.Abs(Vector3.Dot(_axis, _look)) >= HandleMath.Edge;
            if (_flat)
            {
                if (HandleMath.OnPlane(ray, _centre, _axis, out var point) && (point - _centre).sqrMagnitude > 1e-10f) _first = point - _centre;
                return;
            }
            // The way the front of the cylinder goes when it turns; its back goes the other way.
            _side = Vector3.Cross(_axis, -_look).normalized;
            _back = Vector3.Dot(grabbed.normalized, _look) > 0.1f;
            HandleMath.Across(_axis, _back ? _look : -_look, out var near, out _);
            _first = HandleMath.Turned(near, _axis, AngleOf(ray));
        }

        /// <summary>Degrees; only the difference between two of them means something. Where the mouse isn't on it, the last one.</summary>
        public float AngleOf(Ray ray)
        {
            if (_flat)
            {
                if (HandleMath.OnPlane(ray, _centre, _axis, out var point) && (point - _centre).sqrMagnitude > 1e-10f)
                    _last = HandleMath.AngleAround(_first, point - _centre, _axis);
            }
            else if (HandleMath.OnPlane(ray, _centre, _look, out var level))
            {
                float off = Vector3.Dot(level - _centre, _side) / _radius;
                _last = Mathf.Sign(off) * (_back ? -1f : 1f) * Around(Mathf.Abs(off)) * Mathf.Rad2Deg;
            }
            return _last;
        }

        /// <summary>
        /// How far around the cylinder a place is that shows so many radii beside its middle. Near the edge the surface runs
        /// away from the eye and a pixel would be many degrees: from there on it goes evenly, and past the edge with the mouse.
        /// </summary>
        private float Around(float off)
        {
            float edge = _far / Mathf.Sqrt(_far * _far - 1f), last = edge * 0.9f;
            if (off <= last) return On(off);
            return On(last) + 2.5f * (Mathf.Min(off, edge) - last) + Mathf.Max(0f, off - edge);
        }

        /// <summary>Solves far · sin a = off · (far ∓ cos a): the nearer half shows larger than the farther one.</summary>
        private float On(float off)
        {
            float shift = Mathf.Atan2(off, _far), angle = Mathf.Asin(Mathf.Min(1f, off * _far / Mathf.Sqrt(_far * _far + off * off)));
            return _back ? angle + shift : angle - shift;
        }
    }

    /// <summary>
    /// The mouse as the angle of an elbow's or knee's direction. The elbow itself goes around the line from shoulder to hand, so the
    /// circle of its handle has its middle on that line, and not in the elbow. What is grabbed never goes faster than the mouse, from
    /// wherever it is seen: near the middle of the circle, where a pixel would be many degrees, it is slower.
    /// </summary>
    internal struct SwivelDrag
    {
        /// <summary>Pixels: a smaller circle turns as slowly as one of this size.</summary>
        private const float kLeast = 60f;

        private Vector3 _centre, _axis, _look, _side, _last;
        private float _radius, _pixels;
        private Vector2 _mouse;
        private bool _flat, _back;

        /// <summary>
        /// <paramref name="centre"/>: on the axis. <paramref name="grabbed"/>: the way from there to what is dragged, across the axis.
        /// <paramref name="look"/>: from the camera to the centre. <paramref name="pixel"/>: the length that covers a GUI pixel there.
        /// </summary>
        public void Begin(Ray ray, Vector2 mouse, Vector3 centre, Vector3 axis, Vector3 look, Vector3 grabbed, float pixel)
        {
            _centre = centre;
            _axis = axis.normalized;
            _look = look.normalized;
            _radius = Mathf.Max(grabbed.magnitude, 1e-5f);
            _pixels = Mathf.Max(_radius / Mathf.Max(pixel, 1e-9f), kLeast);
            _mouse = mouse;
            // Its circle is seen as one, or too much from its edge: then only what goes across the axis on the screen counts.
            _flat = Mathf.Abs(Vector3.Dot(_axis, _look)) >= 0.5f;
            _side = Vector3.Cross(_axis, -_look).normalized;
            _back = Vector3.Dot(grabbed.normalized, _look) > 0.1f;
            if (!Find(ray, out _last)) _last = _centre + grabbed;
        }

        /// <summary>Degrees since the last time.</summary>
        public float By(Ray ray, Vector2 mouse)
        {
            // Where the mouse isn't on it, the next place that is counts from the last one that was.
            if (!Find(ray, out var now)) return 0f;
            // In short steps, so it makes no difference how many events the way came in: back along it ends where it began.
            int steps = _flat ? Mathf.Clamp(Mathf.CeilToInt((now - _last).magnitude / _radius * 20f), 1, 64) : 1;
            float most = (mouse - _mouse).magnitude / _pixels / steps, turned = 0f;
            Vector3 from = _last - _centre, step = (now - _last) / steps;
            for (int i = 0; i < steps; i++)
            {
                Vector3 to = from + step;
                float turn = _flat
                    ? HandleMath.AngleAround(from, to, _axis) * Mathf.Deg2Rad * Mathf.Min(1f, Mathf.Min(from.magnitude, to.magnitude) / _radius)
                    : Vector3.Dot(step, _side) / _radius * (_back ? -1f : 1f);
                turned += Mathf.Clamp(turn, -most, most);
                from = to;
            }
            _last = now;
            _mouse = mouse;
            return turned * Mathf.Rad2Deg;
        }

        private bool Find(Ray ray, out Vector3 point) => HandleMath.OnPlane(ray, _centre, _flat ? _axis : _look, out point);
    }
}
