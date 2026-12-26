#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK
{
    /// <summary>What shows of a skeleton, and how.</summary>
    internal struct SkeletonLook
    {
        public bool Bones, Fingers, ExtraBones, IkHandles;
        public float LineWidth;
        public Color Left, Right, Middle;

        /// <summary>A character without a <see cref="SkeletonDisplay"/>.</summary>
        public static SkeletonLook Default => new SkeletonLook
        {
            Bones = true, Fingers = true, IkHandles = true, LineWidth = SkeletonDisplay.kLineWidth, Left = SkeletonDisplay.kLeft, Right = SkeletonDisplay.kRight, Middle = SkeletonDisplay.kMiddle,
        };
    }

    /// <summary>
    /// Draws skeletons over a view, the same in the Game view and the Scene view: <see cref="Begin"/>, <see cref="Add"/> for each
    /// character, <see cref="Draw"/>. They are drawn opaque into a texture of its own, which then goes onto the view: where parts
    /// overlap, they don't add up when it is transparent. Edges fade out over a pixel, so they are smooth without antialiasing.
    /// </summary>
    internal sealed class SkeletonCanvas
    {
        private static readonly Color kEdge = new Color(0.06f, 0.07f, 0.08f);
        /// <summary>The dark edges cover 80 % of what is behind them.</summary>
        private const byte kEdgeAlpha = 204;

        /// <summary>Upper, middle and end bone of each limb: left arm, right arm, left leg, right leg.</summary>
        private static readonly HumanBodyBones[,] kLimbs =
        {
            { HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand },
            { HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand },
            { HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot },
            { HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot },
        };

        private RenderTexture _texture;

        // What is being drawn. All canvases share it: each is done before the next one begins.
        private static Camera s_camera;
        private static Vector2Int s_size;
        private static float s_scale, s_near;
        private static bool s_linear;
        private static Color32 s_edge;

        /// <summary>The bones of the character being added: in the scene, and in the view in pixels with their distance from the camera.</summary>
        private static Vector3[] s_world = new Vector3[256], s_at = new Vector3[256];
        private static bool[] s_there = new bool[256];

        // The shapes. Edges and fills are the same triangles as all, sorted into two kinds.
        private static readonly List<Vector3> s_points = new List<Vector3>(8192);
        private static readonly List<Color32> s_tones = new List<Color32>(8192);
        private static readonly List<int> s_edges = new List<int>(16384), s_fills = new List<int>(16384), s_all = new List<int>(32768), s_whole = new List<int>(6);

        // Some in turn, so none is filled again right after it was drawn.
        private static readonly Mesh[] s_meshes = new Mesh[4];
        private static int s_turn;
        /// <summary>One for each part of the mesh, as they blend differently.</summary>
        private static readonly Material[] s_materials = new Material[4];
        private static CommandBuffer s_buffer;

        /// <param name="size">The view in pixels.</param>
        /// <param name="scale">How many pixels a line of width 1 has.</param>
        public void Begin(Camera camera, Vector2Int size, float scale)
        {
            s_camera = camera;
            s_size = size;
            s_scale = scale;
            s_near = camera.orthographic ? camera.nearClipPlane : Mathf.Max(camera.nearClipPlane, 0.001f);
            // GUI shows a linear texture brighter in a linear project, in both views, so its colours are made linear first.
            s_linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            s_edge = Tone(kEdge);
            s_points.Clear();
            s_tones.Clear();
            s_edges.Clear();
            s_fills.Clear();
            s_all.Clear();
        }

        public void Add(SkeletonRig rig, in SkeletonLook look)
        {
            if (!rig.IsShown || !rig.IsBody && !look.ExtraBones || !rig.Find(look.ExtraBones)) return;
            int count = look.ExtraBones ? rig.Bones.Length : SkeletonRig.BodyCount;
            Place(rig.Bones, count);
            // The body lies over its hair and clothes.
            if (look.ExtraBones) AddBones(rig.Parents, SkeletonRig.BodyCount, count, look);
            if (!rig.IsBody) return;
            if (look.Bones) AddBones(rig.Parents, 0, SkeletonRig.BodyCount, look);
            if (look.IkHandles) AddIkHandles(rig.Animator.transform.forward, look);
        }

        /// <summary>Puts all that was added onto the view. Call it in a Repaint event, where GUI may be drawn.</summary>
        /// <param name="rect">The view in GUI coordinates.</param>
        public void Draw(Rect rect, float opacity)
        {
            if (s_all.Count == 0 || opacity <= 0f || s_size.x <= 0 || s_size.y <= 0 || !Prepare()) return;
            if (_texture == null || _texture.width != s_size.x || _texture.height != s_size.y)
            {
                Release();
                _texture = new RenderTexture(s_size.x, s_size.y, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { hideFlags = HideFlags.HideAndDontSave, name = "Skeleton Display" };
            }
            var mesh = Fill();

            // Not Graphics.DrawMeshNow: while the Scene view draws, that uses its camera whatever GL.LoadPixelMatrix has set.
            s_buffer.Clear();
            s_buffer.SetRenderTarget(_texture);
            // The edges' colour: where they fade out, it is mixed in.
            s_buffer.ClearRenderTarget(false, true, new Color32(s_edge.r, s_edge.g, s_edge.b, 0));
            s_buffer.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(0f, s_size.x, 0f, s_size.y, -1f, 100f));
            for (int i = 0; i < s_materials.Length; i++) s_buffer.DrawMesh(mesh, Matrix4x4.identity, s_materials[i], i, 0);

            var before = RenderTexture.active;
            // It leaves the camera's matrices behind, and GUI is drawn next.
            GL.PushMatrix();
            Graphics.ExecuteCommandBuffer(s_buffer);
            GL.PopMatrix();
            RenderTexture.active = before;

            var color = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, opacity);
            GUI.DrawTexture(rect, _texture, ScaleMode.StretchToFill, true);
            GUI.color = color;
        }

        public void Release()
        {
            if (_texture == null) return;
            _texture.Release();
            Object.DestroyImmediate(_texture);
            _texture = null;
        }

        // ── What is drawn ──

        private static void Place(Transform[] bones, int count)
        {
            if (s_there.Length < count)
            {
                int size = Mathf.NextPowerOfTwo(count);
                s_world = new Vector3[size];
                s_at = new Vector3[size];
                s_there = new bool[size];
            }
            for (int i = 0; i < count; i++)
            {
                if (!(s_there[i] = bones[i] != null)) continue;
                s_world[i] = bones[i].position;
                s_at[i] = s_camera.WorldToScreenPoint(s_world[i]);
            }
        }

        /// <summary>It isn't behind the camera.</summary>
        private static bool IsSeen(Vector3 at) => at.z > s_near;

        private static void AddBones(int[] parents, int first, int end, in SkeletonLook look)
        {
            Color32 middle = Tone(look.Middle), left = Tone(look.Left), right = Tone(look.Right);
            // Lines first, so every joint lies above them.
            for (int pass = 0; pass < 2; pass++)
                for (int i = first; i < end; i++)
                {
                    if (!s_there[i] || i < SkeletonRig.BodyCount && SkeletonRig.IsLeftOut(i)) continue;
                    bool finger = SkeletonRig.IsFinger(i), thin = finger || i >= SkeletonRig.BodyCount;
                    if (finger && !look.Fingers) continue;
                    int parent = parents[i];
                    bool joined = parent >= 0 && s_there[parent];
                    // Joints too small to tell apart only blur the hand or the hair.
                    bool small = thin && joined && IsSeen(s_at[i]) && IsSeen(s_at[parent]) && ((Vector2)(s_at[i] - s_at[parent])).magnitude < 4f * s_scale;
                    if (finger && small) continue;

                    int side = SkeletonRig.SideOf(i);
                    var tone = side == 1 ? left : side == 2 ? right : middle;
                    float width = thin ? look.LineWidth * 0.625f : look.LineWidth;
                    if (pass == 1)
                    {
                        if (!small && IsSeen(s_at[i])) Dot(s_at[i], 0.5f * width + (thin ? 1.5f : 2.9f), tone);
                    }
                    else if (joined) Line(s_world[parent], s_world[i], s_at[parent], s_at[i], width, tone);
                }
        }

        private static void AddIkHandles(Vector3 forward, in SkeletonLook look)
        {
            Color32 left = Tone(look.Left), right = Tone(look.Right);
            for (int limb = 0; limb < 4; limb++)
            {
                int upper = (int)kLimbs[limb, 0], middle = (int)kLimbs[limb, 1], end = (int)kLimbs[limb, 2];
                if (!s_there[upper] || !s_there[middle] || !s_there[end]) continue;
                var tone = (limb & 1) == 0 ? left : right;
                Vector3 root = s_world[upper], joint = s_world[middle], tip = s_world[end];

                // Where the elbow or knee points. Nearly straight, it leans to the side it naturally bends to.
                float length = (joint - root).magnitude;
                Vector3 bend = joint - root - Vector3.Project(joint - root, tip - root) + (limb < 2 ? -forward : forward) * (0.02f * length);
                Vector3 pole = joint + bend.normalized * (0.6f * length), at = s_camera.WorldToScreenPoint(pole);
                Line(joint, pole, s_at[middle], at, look.LineWidth * 0.5625f, tone);
                if (IsSeen(at))
                {
                    Diamond(at, 7.4f, s_edge, s_edges);
                    Diamond(at, 6f, tone, s_fills);
                }
                if (!IsSeen(s_at[end])) continue;
                float width = look.LineWidth * 0.75f;
                Frame(s_at[end], 9f, width + 2f, s_edge, s_edges);
                Frame(s_at[end], 9f, width, tone, s_fills);
            }
        }

        /// <summary>A line with dark edges between two points in the scene, as far as it lies before the camera.</summary>
        private static void Line(Vector3 worldA, Vector3 worldB, Vector3 a, Vector3 b, float width, Color32 tone)
        {
            bool seenA = IsSeen(a), seenB = IsSeen(b);
            if (!seenA && !seenB) return;
            if (!seenA) a = s_camera.WorldToScreenPoint(Vector3.LerpUnclamped(worldB, worldA, (b.z - s_near) / (b.z - a.z)));
            else if (!seenB) b = s_camera.WorldToScreenPoint(Vector3.LerpUnclamped(worldA, worldB, (a.z - s_near) / (a.z - b.z)));
            Stroke(a, b, width + 1.6f, s_edge, s_edges);
            Stroke(a, b, width, tone, s_fills);
        }

        private static void Dot(Vector2 at, float radius, Color32 tone)
        {
            Disc(at, radius + 1.2f, s_edge, s_edges);
            Disc(at, radius, tone, s_fills);
        }

        // ── Its shapes, in pixels ──

        private static readonly Color32 s_clear = new Color32(0, 0, 0, 0);
        private static readonly Vector2[][] s_circles = { Circle(12), Circle(20), Circle(32), Circle(64) };
        private static readonly Vector2[] s_diamond = { Vector2.left, Vector2.up, Vector2.right, Vector2.down, Vector2.left };
        private static readonly Vector2[] s_square = { new Vector2(-1f, -1f), new Vector2(-1f, 1f), new Vector2(1f, 1f), new Vector2(1f, -1f), new Vector2(-1f, -1f) };

        private static Vector2[] Circle(int count)
        {
            var points = new Vector2[count + 1];
            for (int i = 0; i <= count; i++) points[i] = new Vector2(Mathf.Cos(2f * Mathf.PI * i / count), Mathf.Sin(2f * Mathf.PI * i / count));
            return points;
        }

        /// <summary>A colour as the points have it. <see cref="SkeletonDisplay.opacity"/> is the only thing that makes a skeleton transparent.</summary>
        private static Color32 Tone(Color color)
        {
            Color32 tone = s_linear ? color.linear : color;
            tone.a = 255;
            return tone;
        }

        /// <summary>Thinner than a pixel can't be; fainter can.</summary>
        private static void Thin(ref float width, ref Color32 tone)
        {
            if (width >= 1f) return;
            float part = Mathf.Max(0f, width);
            tone = new Color32((byte)(tone.r * part), (byte)(tone.g * part), (byte)(tone.b * part), (byte)(tone.a * part));
            width = 1f;
        }

        private static int Point(Vector2 at, Color32 tone)
        {
            s_points.Add(at);
            s_tones.Add(tone);
            return s_points.Count - 1;
        }

        private static void Triangle(int a, int b, int c, List<int> kind)
        {
            kind.Add(a);
            kind.Add(b);
            kind.Add(c);
            s_all.Add(a);
            s_all.Add(b);
            s_all.Add(c);
        }

        private static void Strip(int a, int b, int c, int d, List<int> kind)
        {
            Triangle(a, b, c, kind);
            Triangle(b, d, c, kind);
        }

        private static void Stroke(Vector2 from, Vector2 to, float width, Color32 tone, List<int> kind)
        {
            Vector2 way = to - from;
            float length = way.magnitude;
            if (length < 0.001f) return;
            width *= s_scale;
            Thin(ref width, ref tone);
            Vector2 side = new Vector2(-way.y, way.x) / length, inner = side * (0.5f * width - 0.5f), outer = side * (0.5f * width + 0.5f);
            int first = Point(from - outer, s_clear);
            Point(from - inner, tone);
            Point(from + inner, tone);
            Point(from + outer, s_clear);
            int second = Point(to - outer, s_clear);
            Point(to - inner, tone);
            Point(to + inner, tone);
            Point(to + outer, s_clear);
            for (int k = 0; k < 3; k++) Strip(first + k, first + k + 1, second + k, second + k + 1, kind);
        }

        private static void Disc(Vector2 at, float radius, Color32 tone, List<int> kind)
        {
            radius *= s_scale;
            Shape(at, s_circles[radius < 5f ? 0 : radius < 14f ? 1 : radius < 40f ? 2 : 3], radius, 0.5f, tone, kind);
        }

        // Its sides lie aslant, so a pixel across them is more along the axes.
        private static void Diamond(Vector2 at, float half, Color32 tone, List<int> kind) => Shape(at, s_diamond, half * s_scale, 0.7071f, tone, kind);

        /// <param name="corners">Around the middle, the first one again at the end.</param>
        /// <param name="fade">Half of the way from full to nothing, along the way to a corner.</param>
        private static void Shape(Vector2 at, Vector2[] corners, float radius, float fade, Color32 tone, List<int> kind)
        {
            float inner = Mathf.Max(0f, radius - fade), outer = radius + fade;
            int middle = Point(at, tone), last = -1;
            foreach (var corner in corners)
            {
                int now = Point(at + corner * inner, tone);
                Point(at + corner * outer, s_clear);
                if (last >= 0)
                {
                    Triangle(middle, last, now, kind);
                    Strip(last, last + 1, now, now + 1, kind);
                }
                last = now;
            }
        }

        private static void Frame(Vector2 at, float half, float width, Color32 tone, List<int> kind)
        {
            half *= s_scale;
            width *= s_scale;
            Thin(ref width, ref tone);
            float inner = half - 0.5f * width, outer = half + 0.5f * width;
            int last = -1;
            foreach (var corner in s_square)
            {
                int now = Point(at + corner * Mathf.Max(0f, inner - 0.5f), s_clear);
                Point(at + corner * Mathf.Max(0f, inner + 0.5f), tone);
                Point(at + corner * (outer - 0.5f), tone);
                Point(at + corner * (outer + 0.5f), s_clear);
                if (last >= 0)
                    for (int k = 0; k < 3; k++) Strip(last + k, last + k + 1, now + k, now + k + 1, kind);
                last = now;
            }
        }

        // ── Drawing ──

        private static Mesh Fill()
        {
            // What the second pass takes the edges down with.
            var cover = new Color32(0, 0, 0, kEdgeAlpha);
            int corner = Point(Vector2.zero, cover);
            Point(new Vector2(0f, s_size.y), cover);
            Point(new Vector2(s_size.x, 0f), cover);
            Point(new Vector2(s_size.x, s_size.y), cover);
            s_whole.Clear();
            s_whole.Add(corner);
            s_whole.Add(corner + 1);
            s_whole.Add(corner + 2);
            s_whole.Add(corner + 1);
            s_whole.Add(corner + 3);
            s_whole.Add(corner + 2);

            s_turn = (s_turn + 1) % s_meshes.Length;
            var mesh = s_meshes[s_turn];
            mesh.Clear();
            mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(s_points);
            mesh.SetColors(s_tones);
            mesh.subMeshCount = 4;
            mesh.SetTriangles(s_edges, 0, false);
            mesh.SetTriangles(s_whole, 1, false);
            mesh.SetTriangles(s_fills, 2, false);
            mesh.SetTriangles(s_all, 3, false);
            return mesh;
        }

        private static bool Prepare()
        {
            if (s_materials[0] != null && s_meshes[0] != null) return true;
            var shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) return false;
            Forget();
            // First how much each pixel covers: the edges all alike, however many lie on each other, and all of it below a fill.
            s_materials[0] = Make(shader, BlendMode.One, BlendMode.OneMinusSrcAlpha);
            s_materials[1] = Make(shader, BlendMode.Zero, BlendMode.SrcAlpha);
            s_materials[2] = Make(shader, BlendMode.One, BlendMode.OneMinusSrcAlpha);
            // Then the colours, one shape over the other. This leaves the alpha as it is.
            s_materials[3] = Make(shader, BlendMode.DstAlpha, BlendMode.OneMinusSrcAlpha);
            s_buffer = new CommandBuffer { name = "Skeleton Display" };
            for (int i = 0; i < s_meshes.Length; i++)
            {
                s_meshes[i] = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "Skeleton Display" };
                s_meshes[i].MarkDynamic();
            }
            AssemblyReloadEvents.beforeAssemblyReload += Forget;
            return true;
        }

        private static Material Make(Shader shader, BlendMode source, BlendMode target)
        {
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, name = "Skeleton Display" };
            material.SetInt("_SrcBlend", (int)source);
            material.SetInt("_DstBlend", (int)target);
            material.SetInt("_Cull", (int)CullMode.Off);
            material.SetInt("_ZWrite", 0);
            material.SetInt("_ZTest", (int)CompareFunction.Always);
            return material;
        }

        private static void Forget()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Forget;
            for (int i = 0; i < s_meshes.Length; i++)
            {
                if (s_meshes[i] != null) Object.DestroyImmediate(s_meshes[i]);
                s_meshes[i] = null;
            }
            for (int i = 0; i < s_materials.Length; i++)
            {
                if (s_materials[i] != null) Object.DestroyImmediate(s_materials[i]);
                s_materials[i] = null;
            }
            s_buffer?.Release();
            s_buffer = null;
        }
    }
}
#endif
