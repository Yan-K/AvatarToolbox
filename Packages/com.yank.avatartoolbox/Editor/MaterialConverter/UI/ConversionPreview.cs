using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using YanK.MaterialConverter.Bake;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    internal enum PreviewShape { Sphere, Plane, Cube, UsedMesh }

    /// <summary>What the materials are shown on: one part of a mesh, and how it stands before the camera.</summary>
    internal readonly struct PreviewBody : IEquatable<PreviewBody>
    {
        public readonly PreviewShape shape;
        public readonly Mesh mesh;                                 // only for UsedMesh
        public readonly int part;
        public readonly Matrix4x4 place;                           // puts its middle at zero, its front towards −Z
        public readonly float radius;

        public PreviewBody(PreviewShape shape) : this() { this.shape = shape; }
        PreviewBody(Mesh mesh, int part, Matrix4x4 place, float radius) { shape = PreviewShape.UsedMesh; this.mesh = mesh; this.part = part; this.place = place; this.radius = radius; }

        public bool Equals(PreviewBody other) => shape == other.shape && mesh == other.mesh && part == other.part && place == other.place;
        public override bool Equals(object o) => o is PreviewBody other && Equals(other);
        public override int GetHashCode() => (int)shape * 31 + part;

        /// <summary>The mesh of a renderer that can be shown here, or null.</summary>
        public static Mesh MeshOf(Renderer renderer)
        {
            var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
            return mesh != null && mesh.subMeshCount > 0 ? mesh : null;
        }

        /// <summary>The part of a renderer that has the material, seen from the front of its avatar. Null when there is nothing to see.</summary>
        public static PreviewBody? Of(Renderer renderer, Material material)
        {
            var mesh = renderer == null ? null : MeshOf(renderer);
            if (mesh == null) return null;
            int part = Mathf.Clamp(Array.IndexOf(renderer.sharedMaterials, material), 0, mesh.subMeshCount - 1);

            // A skinned mesh is where its bones are, whatever its own object says.
            var place = renderer.transform.localToWorldMatrix;
            if (renderer is SkinnedMeshRenderer skinned && skinned.bones.Length > 0 && skinned.bones[0] != null && mesh.bindposes.Length > 0) place = skinned.bones[0].localToWorldMatrix * mesh.bindposes[0];
            place = Matrix4x4.Rotate(Quaternion.Euler(0f, 180f, 0f) * Quaternion.Inverse(renderer.transform.root.rotation)) * place;

            var bounds = mesh.GetSubMesh(part).bounds;
            if (bounds.extents == Vector3.zero) bounds = mesh.bounds;
            Vector3 e = bounds.extents, x = place.MultiplyVector(new Vector3(e.x, 0f, 0f)), y = place.MultiplyVector(new Vector3(0f, e.y, 0f)), z = place.MultiplyVector(new Vector3(0f, 0f, e.z));
            float radius = Mathf.Sqrt(x.sqrMagnitude + y.sqrMagnitude + z.sqrMagnitude);
            if (!(radius > 1e-6f) || float.IsInfinity(radius)) return null;
            return new PreviewBody(mesh, part, Matrix4x4.Translate(-place.MultiplyPoint3x4(bounds.center)) * place, radius);
        }
    }

    /// <summary>Takes the pictures: one light, an ambient light that comes from somewhere, nothing of the open scene.
    /// Not with PreviewRenderUtility.Render, which makes the ambient light even: lilToon's shadows are black then (v1 §7.1).</summary>
    internal sealed class PreviewStudio : IDisposable
    {
        const float kFov = 30f, kSize = 0.1f;                      // as large as a head, so outlines are as thick as on an avatar

        readonly PreviewRenderUtility _utility = new PreviewRenderUtility();
        readonly Dictionary<PreviewShape, Mesh> _meshes = new Dictionary<PreviewShape, Mesh>();
        readonly Cubemap _surroundings;
        CommandBuffer _sun;
        Material _solid;

        public PreviewStudio()
        {
            var camera = _utility.camera;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.allowHDR = true; camera.allowMSAA = false;
            camera.depthTextureMode = DepthTextureMode.Depth;
            camera.fieldOfView = kFov;
            var light = _utility.lights[0];
            // No shadows on itself: how good those are depends on the quality settings.
            light.color = Color.white; light.intensity = 1f; light.shadows = LightShadows.None;
            light.transform.rotation = Quaternion.Euler(35f, 35f, 0f);
            // While Built-in draws the depth texture the direction of the light is not set yet, and some shaders ask for it (v1 §7.1).
            _sun = new CommandBuffer { name = "Light direction" };
            var toLight = -light.transform.forward;
            _sun.SetGlobalVector("_WorldSpaceLightPos0", new Vector4(toLight.x, toLight.y, toLight.z, 0f));
            camera.AddCommandBuffer(CameraEvent.BeforeDepthTexture, _sun);
            // Unity's own, as around an opened prefab. Without it there would be those of the open scene.
            _surroundings = EditorGUIUtility.Load("PrefabMode/DefaultReflectionForPrefabMode.exr") as Cubemap;
        }

        public void Dispose()
        {
            if (_sun == null) return;
            if (_utility.camera != null) _utility.camera.RemoveCommandBuffer(CameraEvent.BeforeDepthTexture, _sun);
            _sun.Release();
            _sun = null;
            foreach (var mesh in _meshes.Values) Object.DestroyImmediate(mesh);
            _meshes.Clear();
            if (_solid != null) Object.DestroyImmediate(_solid);
            _utility.Cleanup();
        }

        /// <param name="turn">Degrees to the right and down, from the front.</param>
        /// <param name="size">In pixels of the screen.</param>
        /// <param name="fine">Drawn with twice as many each way, for smooth edges.</param>
        /// <param name="into">Null = only so that the shaders get ready.</param>
        public void Shoot(Material material, in PreviewBody body, Vector2 turn, Vector2Int size, bool fine, RenderTexture into)
        {
            bool pipeline = Unsupported.useScriptableRenderPipeline, srgb = GL.sRGBWrite;
            var active = RenderTexture.active;
            Texture picture;
            // It multiplies by the scale of whatever screen Unity thinks of at the moment, and cuts off what is behind the point.
            int times = fine ? 2 : 1;
            _utility.BeginPreview(new Rect(0f, 0f, (size.x * times + 0.5f) / EditorGUIUtility.pixelsPerPoint, (size.y * times + 0.5f) / EditorGUIUtility.pixelsPerPoint), null);
            try
            {
                SetLight();
                Frame(body, (float)size.x / size.y);
                bool used = body.shape == PreviewShape.UsedMesh;
                // The camera stays where it is, and so does the light.
                var place = Matrix4x4.Rotate(Quaternion.Euler(-turn.y, 0f, 0f) * Quaternion.Euler(0f, -turn.x, 0f) * Front(body.shape)) * (used ? body.place : Matrix4x4.identity);
                Graphics.DrawMesh(used ? body.mesh : Shape(body.shape), place, material, 0, _utility.camera, body.part, null, ShadowCastingMode.On, true, null, LightProbeUsage.Off);
                Unsupported.useScriptableRenderPipeline = true;
                _utility.camera.Render();
            }
            finally
            {
                Unsupported.useScriptableRenderPipeline = pipeline;
                picture = _utility.EndPreview();
            }
            if (into == null) return;
            try
            {
                // The picture is linear and this one is not; in the update of the editor nobody has switched that on.
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                Graphics.Blit(picture, into);
                Solidify(into);
            }
            finally { RenderTexture.active = active; GL.sRGBWrite = srgb; }
        }

        // ── The scene ──

        /// <summary>From BeginPreview to EndPreview these are the settings of the preview's own scene.</summary>
        void SetLight()
        {
            _utility.lights[1].enabled = false;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.ambientSkyColor = Grey(0.38f); RenderSettings.ambientEquatorColor = Grey(0.32f); RenderSettings.ambientGroundColor = Grey(0.24f);
            RenderSettings.fog = false;
            if (_surroundings != null) RenderSettings.customReflectionTexture = _surroundings;
            _utility.camera.backgroundColor = Grey(EditorGUIUtility.isProSkin ? 0.25f : 0.55f);
        }

        static Color Grey(float v) => new Color(v, v, v, 1f);

        void Frame(in PreviewBody body, float aspect)
        {
            float radius = body.shape == PreviewShape.UsedMesh ? body.radius : body.shape == PreviewShape.Cube ? kSize * 1.5f : kSize * 1.1f;
            float up = kFov * 0.5f * Mathf.Deg2Rad, angle = Mathf.Min(up, Mathf.Atan(Mathf.Tan(up) * aspect));
            // A flat sheet reaches the edges with its sides, a ball with its outline.
            float distance = radius / (body.shape == PreviewShape.Plane ? Mathf.Tan(angle) : Mathf.Sin(angle));
            var camera = _utility.camera;
            camera.transform.SetPositionAndRotation(new Vector3(0f, 0f, -distance), Quaternion.identity);
            camera.nearClipPlane = Mathf.Max(distance - radius * 2f, distance * 0.01f);
            camera.farClipPlane = distance + radius * 2f;
        }

        static Quaternion Front(PreviewShape shape) => shape == PreviewShape.Cube ? Quaternion.Euler(-22f, 0f, 0f) * Quaternion.Euler(0f, 32f, 0f) : Quaternion.identity;

        /// <summary>Shaders leave anything at all in alpha, and the window would show through it.</summary>
        void Solidify(RenderTexture picture)
        {
            if (_solid == null)
            {
                _solid = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
                _solid.SetFloat("_SrcBlend", (float)BlendMode.One); _solid.SetFloat("_DstBlend", (float)BlendMode.One);
                _solid.SetFloat("_Cull", (float)CullMode.Off); _solid.SetFloat("_ZWrite", 0f); _solid.SetFloat("_ZTest", (float)CompareFunction.Always);
            }
            RenderTexture.active = picture;
            GL.PushMatrix();
            GL.LoadOrtho();
            _solid.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.Color(new Color(0f, 0f, 0f, 1f));
            GL.Vertex3(0f, 0f, 0f); GL.Vertex3(0f, 1f, 0f); GL.Vertex3(1f, 1f, 0f); GL.Vertex3(1f, 0f, 0f);
            GL.End();
            GL.PopMatrix();
        }

        // ── Shapes ──

        Mesh Shape(PreviewShape shape)
        {
            if (_meshes.TryGetValue(shape, out var mesh) && mesh != null) return mesh;
            mesh = new Mesh { name = shape.ToString(), hideFlags = HideFlags.HideAndDontSave };
            if (shape == PreviewShape.Plane) Sheets(mesh, Vector3.back);
            else if (shape == PreviewShape.Cube) Sheets(mesh, Vector3.back, Vector3.right, Vector3.forward, Vector3.left, Vector3.up, Vector3.down);
            else Ball(mesh, 96, 48);
            mesh.RecalculateTangents(); mesh.RecalculateBounds();
            return _meshes[shape] = mesh;
        }

        /// <summary>The texture goes around it twice; one whole of it is at the front.</summary>
        static void Ball(Mesh mesh, int around, int up)
        {
            var normals = new List<Vector3>(); var uvs = new List<Vector2>(); var triangles = new List<int>();
            for (int j = 0; j <= up; j++)
                for (int i = 0; i <= around; i++)
                {
                    float a = 2f * Mathf.PI * i / around, b = Mathf.PI * j / up;
                    normals.Add(new Vector3(-Mathf.Sin(b) * Mathf.Sin(a), -Mathf.Cos(b), Mathf.Sin(b) * Mathf.Cos(a)));
                    uvs.Add(new Vector2(2f * i / around - 0.5f, (float)j / up));
                    if (i == around || j == up) continue;
                    int k = j * (around + 1) + i;
                    triangles.AddRange(new[] { k, k + around + 1, k + 1, k + 1, k + around + 1, k + around + 2 });
                }
            mesh.SetVertices(normals.Select(n => n * kSize).ToList()); mesh.SetNormals(normals); mesh.SetUVs(0, uvs); mesh.SetTriangles(triangles, 0);
        }

        /// <summary>A square for each side, with the texture upright on it.</summary>
        static void Sheets(Mesh mesh, params Vector3[] sides)
        {
            var vertices = new List<Vector3>(); var normals = new List<Vector3>(); var uvs = new List<Vector2>(); var triangles = new List<int>();
            foreach (var side in sides)
            {
                // Up and right for somebody who looks at it.
                var up = Mathf.Abs(side.y) > 0.5f ? Vector3.forward * side.y : Vector3.up;
                var right = Vector3.Cross(side, up);
                int k = vertices.Count;
                foreach (var uv in new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) })
                {
                    vertices.Add((side + right * (uv.x * 2f - 1f) + up * (uv.y * 2f - 1f)) * kSize);
                    normals.Add(side); uvs.Add(uv);
                }
                triangles.AddRange(new[] { k, k + 1, k + 2, k, k + 2, k + 3 });
            }
            mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetUVs(0, uvs); mesh.SetTriangles(triangles, 0);
        }
    }

    /// <summary>What is to be seen.</summary>
    internal sealed class PreviewRequest
    {
        public Material source;
        public bool broken;                                        // it can't be drawn: something like it is made from what the file has
        public ShaderFamily family;                                // null = only the source
        public WriteOptions options;                               // only with a family, and so is the next
        public int maxTextureSize;
        public PreviewBody body;

        public bool SameMaterials(PreviewRequest other) => other != null && source == other.source && broken == other.broken && family == other.family
            && (family == null || maxTextureSize == other.maxTextureSize && Key(options) == Key(other.options));

        static string Key(WriteOptions o) => $"{o.variant} {o.renderMode} {o.copy} {o.allowBake} {o.bakeKinds} {o.avatarSafeLight} {string.Join(" ", o.toggles.Where(t => t.Value).Select(t => t.Key))}";
    }

    /// <summary>A material and what it would become, as pictures. The new one is made by the same code as in a real conversion, with small textures, and only in memory.
    /// Somebody has to call <see cref="Tick"/>; every call does one piece. Dispose frees everything, so it has to happen before scripts are loaded again.</summary>
    internal sealed class ConversionPreview : IDisposable
    {
        /// <summary>The longest side of a texture; the smaller one while the source is being changed.</summary>
        internal const int kTextures = 512, kTexturesMoving = 256;
        const double kSettled = 0.4, kPatience = 30d;

        enum Phase { Nothing, Work, Warm, Wait, Draw, Done }

        /// <summary>How many there are, and how many pieces of work they did. For tests.</summary>
        internal static int Alive, Pieces;

        readonly BakePreview _plan = new BakePreview(kTextures);
        readonly RenderTexture[] _pictures = new RenderTexture[2];
        readonly Material[] _shown = new Material[2];
        PreviewStudio _studio;
        PreviewRequest _request;
        IEnumerator<int> _work;
        ConversionRun _left, _right;                               // they own the materials that are shown
        Material _plain;
        Phase _phase;
        bool _again, _moving, _compiled, _madeTextures, _dragged, _disposed;
        int _edits;
        double _settles, _gives, _next;
        Vector2 _turn, _size;
        float _scale = 1f;

        public ConversionPreview()
        {
            Alive++;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        /// <summary>There are other pictures, or none any more.</summary>
        public event Action Changed;
        /// <summary>The source was edited, and that is over for now.</summary>
        public event Action SourceEdited;

        public bool IsReady { get; private set; }
        public bool IsIdle => _phase == Phase.Nothing || _phase == Phase.Done && !_moving;
        /// <summary>The left one is only similar to the source.</summary>
        public bool IsRebuilt { get; private set; }
        /// <summary>0 = the source, 1 = the new one. Null when there is none, or not yet.</summary>
        public RenderTexture Picture(int side) => IsReady && _shown[side] != null ? _pictures[side] : null;
        internal Material Shown(int side) => _shown[side];
        internal int TextureSize => _plan.size;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Alive--;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            _work?.Dispose();
            _work = null;
            try
            {
                FreeMaterials();
                _plan.Dispose();
                FreePicture(0); FreePicture(1);
            }
            finally { FreeStudio(); }
        }

        // ── What to show ──

        public void Show(PreviewRequest request)
        {
            var before = _request;
            _request = request;
            if (request.SameMaterials(before))
            {
                if (request.body.Equals(before.body)) return;
                if (request.body.shape != before.body.shape) _turn = Vector2.zero;
                Redraw();
                return;
            }
            // Until the new pictures are there the old ones stay, but not under the name of another material.
            if (before == null || before.source != request.source)
            {
                _turn = Vector2.zero;
                _moving = false;
                _plan.size = kTextures;
                _edits = EditorUtility.GetDirtyCount(request.source);
                IsReady = false;
                Changed?.Invoke();
            }
            Restart();
        }

        /// <param name="size">Of one picture, in points.</param>
        /// <param name="scale">Pixels for a point. Nobody can be asked for it here: outside its own events Unity does not know which window is meant.</param>
        public void Resize(Vector2 size, float scale = 1f)
        {
            if (size == _size && scale == _scale || !(size.x >= 1f) || !(size.y >= 1f) || !(scale > 0f)) return;
            _size = size;
            _scale = scale;
            Redraw();
        }

        Vector2Int Pixels => new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(_size.x * _scale)), Mathf.Max(1, Mathf.RoundToInt(_size.y * _scale)));

        /// <param name="by">In points, as the mouse went.</param>
        public void Turn(Vector2 by)
        {
            by *= 140f / Mathf.Max(1f, Mathf.Min(_size.x, _size.y));
            _turn = new Vector2(Mathf.Repeat(_turn.x + by.x, 360f), Mathf.Clamp(_turn.y + by.y, -90f, 90f));
            Redraw();
        }

        public void TurnBack()
        {
            _turn = Vector2.zero;
            Redraw();
        }

        /// <summary>Fewer pixels as long as the mouse is down.</summary>
        public void Drag(bool on)
        {
            if (on == _dragged) return;
            _dragged = on;
            Redraw();
        }

        void Redraw() { if (_phase == Phase.Done) _phase = Phase.Draw; }

        void Restart()
        {
            _work?.Dispose();
            _again = false;
            _next = 0d;
            _work = Work(_request);
            _phase = Phase.Work;
        }

        // ── The work, in pieces ──

        /// <summary>False = there was nothing to do.</summary>
        public bool Tick()
        {
            if (_request == null || _disposed) return false;
            if (_request.source == null) { Forget(); return false; }
            double now = EditorApplication.timeSinceStartup;
            Follow(now);
            // Unity drops what is in these when the graphics device starts again.
            if (_phase == Phase.Done && (IsLost(0) || IsLost(1))) _phase = Phase.Draw;
            if (_phase == Phase.Nothing || _phase == Phase.Done || now < _next) return false;
            Pieces++;
            try { Advance(now); }
            catch (Exception e)
            {
                // Once is enough: the next try would come in the next tick.
                Debug.LogException(e, _request.source);
                Forget();
            }
            return true;
        }

        void Forget()
        {
            _work?.Dispose();
            _work = null;
            FreeMaterials();
            FreeStudio();
            _phase = Phase.Nothing;
            _moving = _again = false;
            if (!IsReady) return;
            IsReady = false;
            Changed?.Invoke();
        }

        /// <summary>The user can edit the source meanwhile.</summary>
        void Follow(double now)
        {
            int edits = EditorUtility.GetDirtyCount(_request.source);
            if (edits != _edits)
            {
                _edits = edits;
                _settles = now + kSettled;
                _moving = true;
                _plan.size = kTexturesMoving;
                // What is under way is finished first, or nothing would be shown as long as a slider moves.
                if (_phase == Phase.Nothing || _phase == Phase.Done) Restart(); else _again = true;
            }
            else if (_moving && now > _settles && _phase == Phase.Done)
            {
                _moving = false;
                _plan.size = kTextures;
                if (_madeTextures) Restart();
                SourceEdited?.Invoke();
            }
        }

        void Advance(double now)
        {
            switch (_phase)
            {
                case Phase.Work:
                    if (_work.MoveNext()) return;
                    _work.Dispose();
                    _work = null;
                    _phase = Phase.Warm;
                    _gives = now + kPatience;
                    break;
                case Phase.Warm:
                    if (!(_size.x >= 1f)) return;
                    // The first picture of a shader variant can be wrong, and while it compiles there is only a stand-in (v1 §9.7).
                    Shoot(false);
                    _compiled = false;
                    _phase = Phase.Wait;
                    break;
                case Phase.Wait:
                    if (ShaderUtil.anythingCompiling && now < _gives) { _compiled = true; _next = now + 0.1; return; }
                    _phase = _compiled && now < _gives ? Phase.Warm : Phase.Draw;
                    break;
                case Phase.Draw:
                    Shoot(true);
                    IsReady = true;
                    _phase = Phase.Done;
                    if (_again) Restart();
                    Changed?.Invoke();
                    break;
            }
        }

        IEnumerator<int> Work(PreviewRequest request)
        {
            ConversionRun left = null, right = null;
            Material plain = null, source = request.source;
            bool done = false;
            try
            {
                if (request.broken)
                {
                    // The nearest there is: what Unity's own shader makes of it.
                    var usual = ActivePipeline.Current == PipelineMask.BuiltIn ? "standard" : ActivePipeline.Current == PipelineMask.Urp ? "urp" : null;
                    if (usual != null) left = Run(request.source, ShaderFamilies.Find(usual), new WriteOptions(), 0);
                    while (left != null && left.Step()) yield return 0;
                    source = left?.Items[0].result;
                    if (source == null) source = plain = Plain(request.source);
                }
                if (request.family != null)
                {
                    right = Run(request.source, request.family, request.options, request.maxTextureSize);
                    while (right.Step()) yield return 0;
                }
                FreeMaterials();
                _left = left; _right = right; _plain = plain;
                _shown[0] = source; _shown[1] = right?.Items[0].result;
                // Opening a scene destroys materials without this flag, and a finished run has taken it away.
                foreach (var run in new[] { left, right }) if (run?.Items[0].result != null) run.Items[0].result.hideFlags = HideFlags.HideAndDontSave;
                _madeTextures = new[] { left, right }.Any(r => r != null && r.Items[0].bakes.Count > 0);
                IsRebuilt = request.broken;
                done = true;
            }
            finally
            {
                if (!done)
                {
                    left?.Dispose(); right?.Dispose();
                    if (plain != null) Object.DestroyImmediate(plain);
                }
            }
        }

        ConversionRun Run(Material source, ShaderFamily family, WriteOptions options, int maxTextureSize) =>
            new ConversionRun(new[] { new ConversionItem(source) }, family, options, _plan, null, maxTextureSize);

        /// <summary>For a material nobody knows: its main texture and color, if they are called what they usually are.</summary>
        static Material Plain(Material source)
        {
            var usual = GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.defaultMaterial : null;
            var plain = new Material(usual != null ? usual.shader : Shader.Find("Standard")) { name = source.name, hideFlags = HideFlags.HideAndDontSave };
            var saved = new SavedMaterial(source);
            foreach (string name in new[] { "_BaseColor", "_Color" }) if (saved.vectors.TryGetValue(name, out var color)) { plain.color = color; break; }
            foreach (string name in new[] { "_BaseMap", "_BaseColorMap", "_MainTex" })
            {
                if (!saved.textures.TryGetValue(name, out var map) || map.texture == null) continue;
                plain.mainTexture = map.texture; plain.mainTextureScale = map.tiling; plain.mainTextureOffset = map.offset;
                break;
            }
            return plain;
        }

        // ── Drawing ──

        void Shoot(bool keep)
        {
            _studio ??= new PreviewStudio();
            for (int i = 0; i < 2; i++)
            {
                if (_shown[i] != null) _studio.Shoot(_shown[i], _request.body, _turn, Pixels, !_dragged, keep ? Paper(i) : null);
                else if (keep) FreePicture(i);
            }
        }

        /// <summary>What the window shows, as large as it is there.</summary>
        RenderTexture Paper(int side)
        {
            var size = Pixels;
            var paper = _pictures[side];
            if (paper != null && paper.width == size.x && paper.height == size.y) { if (!paper.IsCreated()) paper.Create(); return paper; }
            FreePicture(side);
            // sRGB, like any picture a window loads.
            paper = new RenderTexture(size.x, size.y, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "Material Preview", hideFlags = HideFlags.HideAndDontSave };
            paper.Create();
            return _pictures[side] = paper;
        }

        bool IsLost(int side) => _shown[side] != null && _pictures[side] != null && !_pictures[side].IsCreated();

        // ── Letting go ──

        void FreeMaterials()
        {
            _left?.Dispose(); _right?.Dispose();
            _left = _right = null;
            if (_plain != null) Object.DestroyImmediate(_plain);
            _shown[0] = _shown[1] = null;
        }

        void FreePicture(int side)
        {
            if (_pictures[side] == null) return;
            _pictures[side].Release();
            Object.DestroyImmediate(_pictures[side]);
            _pictures[side] = null;
        }

        void FreeStudio()
        {
            var studio = _studio;
            _studio = null;
            studio?.Dispose();
        }

        /// <summary>The scene of the studio need not outlive this.</summary>
        void OnPlayMode(PlayModeStateChange change)
        {
            if (change != PlayModeStateChange.ExitingEditMode && change != PlayModeStateChange.ExitingPlayMode) return;
            FreeStudio();
            Redraw();
        }
    }

    /// <summary>Both pictures side by side on screen. In the list each of several rows shows one strip of them.</summary>
    internal sealed class PreviewView : VisualElement
    {
        sealed class Side : VisualElement
        {
            readonly Image _picture = new Image { scaleMode = ScaleMode.StretchToFill, pickingMode = PickingMode.Ignore };
            readonly Label _note = YanKUI.Text(null, "ymc-view__note"), _instead = YanKUI.Text(null, "ymc-view__text");

            /// <param name="drawn">Called whenever it is drawn.</param>
            public Side(Action drawn)
            {
                generateVisualContent += _ => drawn();
                _picture.generateVisualContent += _ => drawn();
                AddToClassList("ymc-view");
                _picture.AddToClassList("ymc-view__picture");
                _note.pickingMode = _instead.pickingMode = PickingMode.Ignore;
                Add(_picture); Add(_note); Add(_instead);
            }

            public void Show(Texture picture, Rect uv, string note, string instead)
            {
                _picture.image = picture;
                _picture.uv = uv;
                // The texture stays the same when something else is drawn into it.
                _picture.MarkDirtyRepaint();
                _note.text = note; _instead.text = instead;
                YanKUI.Show(_picture, picture != null); YanKUI.Show(_note, note != null); YanKUI.Show(_instead, instead != null);
            }
        }

        readonly int _strips;
        readonly float _rowHeight;
        readonly Side _left, _right;
        Vector2 _from;

        /// <summary>One picture as a whole, in points; nothing as long as this is not laid out. To be asked again and again: a view that comes back with its old size sends no event.</summary>
        public Vector2 Size => _left.layout.width >= 1f ? new Vector2(_left.layout.width, _strips == 1 ? _left.layout.width : _rowHeight * _strips) : Vector2.zero;
        /// <summary>Pixels for a point on the screen it was last seen on.</summary>
        public float Scale { get; private set; } = 1f;
        public event Action<Vector2> Turned;
        public event Action<bool> Dragged;
        public event Action TurnedBack;

        /// <param name="strips">In how many rows the pictures are cut. 1 = all of them are here, as high as they are wide.</param>
        /// <param name="rowHeight">Only with more than one.</param>
        public PreviewView(int strips = 1, float rowHeight = 0f)
        {
            _strips = strips; _rowHeight = rowHeight;
            AddToClassList("ymc-views");
            EnableInClassList("ymc-views--strip", strips > 1);
            void Measure() => Scale = EditorGUIUtility.pixelsPerPoint;
            _left = new Side(Measure); _right = new Side(Measure);
            RegisterCallback<PointerEnterEvent>(_ => Measure());
            _left.RegisterCallback<GeometryChangedEvent>(_ => Measure());
            _right.AddToClassList("ymc-view--right");
            Add(_left); Add(_right);
            if (strips == 1) _left.RegisterCallback<GeometryChangedEvent>(e => { if (e.newRect.width >= 1f) style.height = e.newRect.width; });
            RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                e.StopPropagation();
                if (e.clickCount == 2) { TurnedBack?.Invoke(); return; }
                _from = e.position;
                this.CapturePointer(e.pointerId);
                Dragged?.Invoke(true);
            });
            RegisterCallback<PointerMoveEvent>(e =>
            {
                if (!this.HasPointerCapture(e.pointerId)) return;
                Vector2 now = e.position;
                Turned?.Invoke(now - _from);
                _from = now;
                e.StopPropagation();
            });
            RegisterCallback<PointerUpEvent>(e => { if (this.HasPointerCapture(e.pointerId)) this.ReleasePointer(e.pointerId); });
            RegisterCallback<PointerCaptureOutEvent>(_ => Dragged?.Invoke(false));
        }

        /// <param name="note">In the corner of the left one, or null.</param>
        /// <param name="instead">In the place of the right one, or null.</param>
        /// <param name="both">False = there is no right one.</param>
        public void Show(Texture left, Texture right, string note, string instead, bool both, int strip = 0)
        {
            var uv = new Rect(0f, 1f - (strip + 1f) / _strips, 1f, 1f / _strips);
            _left.Show(left, uv, strip == 0 ? note : null, null);
            _right.Show(right, uv, null, strip == _strips / 2 ? instead : null);
            _right.style.visibility = both ? new StyleEnum<Visibility>(StyleKeyword.Null) : new StyleEnum<Visibility>(Visibility.Hidden);
        }
    }
}
