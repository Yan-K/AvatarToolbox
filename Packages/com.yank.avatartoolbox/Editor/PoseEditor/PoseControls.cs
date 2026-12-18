using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PoseEditor
{
    /// <summary>The avatar seen from the front: click a bone to select it, a lock to pin a hand or foot.</summary>
    internal sealed class BodyPicker : VisualElement
    {
        public const float Width = 300f, Height = 274f;

        private readonly Dictionary<HumanBodyBones, Vector2> _spots = new Dictionary<HumanBodyBones, Vector2>();
        private readonly Vector2[] _locks = new Vector2[4];
        private PoseStage _stage;
        private HumanBodyBones _hovered = HumanBodyBones.LastBone;
        private int _hoveredLock = -1;

        public BodyPicker()
        {
            style.width = Width;
            style.height = Height;
            tooltip = " ";
            Place();
            generateVisualContent += Draw;
            RegisterCallback<PointerMoveEvent>(e => Hover(e.localPosition));
            RegisterCallback<PointerLeaveEvent>(_ => Hover(new Vector2(-100f, -100f)));
            RegisterCallback<PointerDownEvent>(Click);
            RegisterCallback<TooltipEvent>(Tip);
        }

        private PoseActor Actor => _stage?.Active;

        public PoseStage Stage
        {
            set
            {
                _stage = value;
                MarkDirtyRepaint();
            }
        }

        // ── Layout ──

        private void Place()
        {
            void Middle(HumanBodyBones bone, float y) => _spots[bone] = new Vector2(Width / 2f, y);
            Middle(HumanBodyBones.Head, 42f);
            Middle(HumanBodyBones.Jaw, 51f);
            Middle(HumanBodyBones.Neck, 63f);
            Middle(HumanBodyBones.UpperChest, 83f);
            Middle(HumanBodyBones.Chest, 103f);
            Middle(HumanBodyBones.Spine, 123f);
            Middle(HumanBodyBones.Hips, 147f);
            // The character's left is on the right, as you face it.
            Pair(HumanBodyBones.LeftEye, 159f, 29f);
            Pair(HumanBodyBones.LeftShoulder, 166f, 76f);
            Pair(HumanBodyBones.LeftUpperArm, 184f, 80f);
            Pair(HumanBodyBones.LeftLowerArm, 201f, 113f);
            Pair(HumanBodyBones.LeftHand, 217f, 144f);
            Pair(HumanBodyBones.LeftUpperLeg, 165f, 160f);
            Pair(HumanBodyBones.LeftLowerLeg, 169f, 204f);
            Pair(HumanBodyBones.LeftFoot, 172f, 247f);
            Pair(HumanBodyBones.LeftToes, 180f, 262f);
            var joints = new[]
            {
                new[] { new Vector2(233f, 190f), new Vector2(226f, 203f), new Vector2(221f, 216f) },
                new[] { new Vector2(241f, 206f), new Vector2(240f, 223f), new Vector2(239f, 238f) },
                new[] { new Vector2(252f, 208f), new Vector2(252f, 227f), new Vector2(252f, 244f) },
                new[] { new Vector2(263f, 206f), new Vector2(264f, 223f), new Vector2(265f, 238f) },
                new[] { new Vector2(273f, 201f), new Vector2(276f, 215f), new Vector2(278f, 228f) },
            };
            for (int finger = 0; finger < 5; finger++)
                for (int joint = 0; joint < 3; joint++) Pair(Humanoid.Finger(0, finger, joint), joints[finger][joint].x, joints[finger][joint].y);
            _locks[0] = new Vector2(236f, 142f);
            _locks[2] = new Vector2(194f, 245f);
            _locks[1] = Across(_locks[0]);
            _locks[3] = Across(_locks[2]);
        }

        private static Vector2 Across(Vector2 p) => new Vector2(Width - p.x, p.y);

        private void Pair(HumanBodyBones left, float x, float y)
        {
            _spots[left] = new Vector2(x, y);
            _spots[(HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), Humanoid.Swap(left.ToString()))] = Across(new Vector2(x, y));
        }

        private static readonly Vector2 kWrist = new Vector2(252f, 176f);

        // ── Pointer ──

        private bool Has(HumanBodyBones bone) => Actor == null ? bone != HumanBodyBones.Jaw : Actor.Rig[bone] != null;

        private void Find(Vector2 at, out HumanBodyBones bone, out int pin)
        {
            bone = HumanBodyBones.LastBone;
            pin = -1;
            float nearest = float.PositiveInfinity;
            foreach (var spot in _spots)
            {
                float far = (spot.Value - at).magnitude;
                if (!Has(spot.Key) || far >= nearest || far > (Humanoid.IsFinger(spot.Key) || Humanoid.IsEye(spot.Key) ? 8f : 11f)) continue;
                nearest = far;
                bone = spot.Key;
            }
            for (int i = 0; i < 4; i++)
            {
                float far = (_locks[i] - at).magnitude;
                if (far >= nearest || far > 10f) continue;
                nearest = far;
                pin = i;
                bone = HumanBodyBones.LastBone;
            }
        }

        private void Hover(Vector2 at)
        {
            Find(at, out var bone, out int pin);
            if (bone == _hovered && pin == _hoveredLock) return;
            _hovered = bone;
            _hoveredLock = pin;
            MarkDirtyRepaint();
        }

        private void Click(PointerDownEvent e)
        {
            var actor = Actor;
            if (e.button != 0 || actor == null) return;
            Find(e.localPosition, out var bone, out int pin);
            if (pin >= 0) actor.SetPin(pin, !actor.PinOf(pin).on);
            else if (bone == HumanBodyBones.LastBone) _stage.ClearSelection();
            else _stage.Select(actor, bone);
            MarkDirtyRepaint();
            e.StopPropagation();
        }

        private void Tip(TooltipEvent e)
        {
            string text = _hoveredLock >= 0 ? string.Format(PoseText.T("ypePinBone", "Pin {0}"), PoseText.Bone(Humanoid.Limbs[_hoveredLock].End))
                : _hovered != HumanBodyBones.LastBone ? PoseText.Bone(_hovered) : null;
            if (text != null)
            {
                Vector2 at = this.LocalToWorld(_hoveredLock >= 0 ? _locks[_hoveredLock] : _spots[_hovered]);
                e.rect = new Rect(at - Vector2.one * 8f, Vector2.one * 16f);
            }
            e.tooltip = text;
            e.StopImmediatePropagation();
        }

        // ── Drawing ──

        private static Color Faded(Color c, float alpha) => new Color(c.r, c.g, c.b, alpha);

        private void Draw(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            float dim = enabledInHierarchy ? 1f : 0.35f;
            var ink = resolvedStyle.color;

            painter.lineCap = LineCap.Round;
            painter.lineWidth = 1.5f;
            painter.strokeColor = Faded(ink, 0.3f * dim);
            painter.BeginPath();
            painter.Arc(new Vector2(Width / 2f, 32f), 22f, 0f, 360f);
            painter.Stroke();

            for (int side = 0; side < 2; side++)
            {
                Color color = Faded(PoseView.ColorOf(side), 0.45f * dim);
                HumanBodyBones B(HumanBodyBones left) => side == 0 ? left : (HumanBodyBones)((int)left + 1);
                Stroke(painter, color, 5f, HumanBodyBones.Neck, B(HumanBodyBones.LeftShoulder), B(HumanBodyBones.LeftUpperArm), B(HumanBodyBones.LeftLowerArm), B(HumanBodyBones.LeftHand));
                Stroke(painter, color, 5f, HumanBodyBones.Hips, B(HumanBodyBones.LeftUpperLeg), B(HumanBodyBones.LeftLowerLeg), B(HumanBodyBones.LeftFoot), B(HumanBodyBones.LeftToes));
                Vector2 wrist = side == 0 ? kWrist : Across(kWrist);
                Line(painter, Faded(color, 0.2f * dim), 1.5f, _spots[B(HumanBodyBones.LeftHand)], wrist);
                for (int finger = 0; finger < 5; finger++)
                {
                    if (!Has(Humanoid.Finger(side, finger, 0))) continue;
                    Line(painter, color, 2.5f, wrist, _spots[Humanoid.Finger(side, finger, 0)], _spots[Humanoid.Finger(side, finger, 1)], _spots[Humanoid.Finger(side, finger, 2)]);
                }
            }
            Stroke(painter, Faded(PoseView.ColorOf(-1), 0.45f * dim), 5f, HumanBodyBones.Neck, HumanBodyBones.UpperChest, HumanBodyBones.Chest, HumanBodyBones.Spine, HumanBodyBones.Hips);

            var selected = _stage?.PrimaryLink?.Bone ?? HumanBodyBones.LastBone;
            foreach (var spot in _spots)
            {
                if (!Has(spot.Key)) continue;
                bool small = Humanoid.IsFinger(spot.Key) || Humanoid.IsEye(spot.Key) || spot.Key == HumanBodyBones.Jaw, hot = spot.Key == _hovered;
                float radius = (small ? 3.2f : 5f) + (hot ? 1.2f : 0f);
                Color color = Faded(PoseView.ColorOf(Humanoid.SideOf(spot.Key)), dim);
                int limb = Humanoid.LimbOf(spot.Key);
                bool square = spot.Key == HumanBodyBones.Hips || limb >= 0 && Humanoid.Limbs[limb].End == spot.Key;
                if (spot.Key == selected)
                {
                    Shape(painter, spot.Value, radius + 3f, square, Faded(ink, 0.9f * dim));
                    Shape(painter, spot.Value, radius + 1.2f, square, new Color(0f, 0f, 0f, 0.8f * dim));
                }
                Shape(painter, spot.Value, radius, square, color);
            }
            for (int i = 0; i < 4; i++)
                if (Has(Humanoid.Limbs[i].End)) Lock(painter, _locks[i], Actor != null && Actor.PinOf(i).on, Faded(PoseView.ColorOf(i & 1), dim), Faded(ink, (_hoveredLock == i ? 0.9f : 0.4f) * dim));
        }

        private void Stroke(Painter2D painter, Color color, float width, params HumanBodyBones[] bones)
        {
            var points = new List<Vector2>();
            foreach (var bone in bones)
                if (Has(bone)) points.Add(_spots[bone]);
            Line(painter, color, width, points.ToArray());
        }

        private static void Line(Painter2D painter, Color color, float width, params Vector2[] points)
        {
            if (points.Length < 2) return;
            painter.strokeColor = color;
            painter.lineWidth = width;
            painter.lineJoin = LineJoin.Round;
            painter.BeginPath();
            painter.MoveTo(points[0]);
            for (int i = 1; i < points.Length; i++) painter.LineTo(points[i]);
            painter.Stroke();
        }

        private static void Shape(Painter2D painter, Vector2 at, float radius, bool square, Color color)
        {
            painter.fillColor = color;
            painter.BeginPath();
            if (square)
            {
                float r = radius * 0.95f;
                painter.MoveTo(at + new Vector2(-r, -r));
                painter.LineTo(at + new Vector2(r, -r));
                painter.LineTo(at + new Vector2(r, r));
                painter.LineTo(at + new Vector2(-r, r));
                painter.ClosePath();
            }
            else painter.Arc(at, radius, 0f, 360f);
            painter.Fill();
        }

        /// <summary>A padlock: shut and in the side's colour when pinned.</summary>
        private static void Lock(Painter2D painter, Vector2 at, bool shut, Color on, Color off)
        {
            Color color = shut ? on : off;
            painter.strokeColor = painter.fillColor = color;
            painter.lineWidth = 1.6f;
            painter.BeginPath();
            Vector2 arch = at + new Vector2(shut ? 0f : 2.6f, -1f);
            painter.MoveTo(arch + new Vector2(-2.8f, shut ? 0f : -1.5f));
            painter.Arc(arch + new Vector2(0f, -2.5f), 2.8f, 180f, 360f);
            painter.LineTo(arch + new Vector2(2.8f, 0f));
            painter.Stroke();
            painter.BeginPath();
            painter.MoveTo(at + new Vector2(-4.5f, -0.5f));
            painter.LineTo(at + new Vector2(4.5f, -0.5f));
            painter.LineTo(at + new Vector2(4.5f, 5.5f));
            painter.LineTo(at + new Vector2(-4.5f, 5.5f));
            painter.ClosePath();
            if (shut) painter.Fill();
            else
            {
                painter.lineWidth = 1.3f;
                painter.Stroke();
            }
        }
    }

    /// <summary>Where both eyes look, as you face the avatar. Double-click: straight ahead.</summary>
    internal sealed class GazePad : VisualElement
    {
        private Vector2 _value;
        public event Action<Vector2> Dragged;

        public GazePad()
        {
            AddToClassList("pe-pad");
            generateVisualContent += Draw;
            RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                if (e.clickCount == 2) Set(Vector2.zero);
                else
                {
                    this.CapturePointer(e.pointerId);
                    Drag(e.localPosition);
                }
                e.StopPropagation();
            });
            RegisterCallback<PointerMoveEvent>(e =>
            {
                if (this.HasPointerCapture(e.pointerId)) Drag(e.localPosition);
            });
            RegisterCallback<PointerUpEvent>(e => this.ReleasePointer(e.pointerId));
        }

        /// <summary>x to the avatar's right, y up, −1 … 1.</summary>
        public Vector2 Value
        {
            set
            {
                if (_value == value) return;
                _value = value;
                MarkDirtyRepaint();
            }
        }

        private void Set(Vector2 value)
        {
            Value = value;
            Dragged?.Invoke(value);
        }

        private Vector2 Half => new Vector2(contentRect.width / 2f - 6f, contentRect.height / 2f - 6f);

        private void Drag(Vector2 at)
        {
            Vector2 off = at - contentRect.center;
            Set(new Vector2(Mathf.Clamp(-off.x / Half.x, -1f, 1f), Mathf.Clamp(-off.y / Half.y, -1f, 1f)));
        }

        private void Draw(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            Vector2 middle = contentRect.center, half = Half;
            var ink = resolvedStyle.color;
            painter.lineWidth = 1f;
            painter.strokeColor = new Color(ink.r, ink.g, ink.b, 0.2f);
            painter.BeginPath();
            painter.MoveTo(middle - new Vector2(half.x, 0f));
            painter.LineTo(middle + new Vector2(half.x, 0f));
            painter.MoveTo(middle - new Vector2(0f, half.y));
            painter.LineTo(middle + new Vector2(0f, half.y));
            painter.Stroke();
            Vector2 at = middle + new Vector2(-Mathf.Clamp(_value.x, -1f, 1f) * half.x, -Mathf.Clamp(_value.y, -1f, 1f) * half.y);
            Color color = PoseView.ColorOf(-1);
            painter.fillColor = enabledInHierarchy ? color : new Color(color.r, color.g, color.b, 0.35f);
            painter.BeginPath();
            painter.Arc(at, 5f, 0f, 360f);
            painter.Fill();
        }
    }
}
