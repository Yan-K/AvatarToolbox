using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using static YanK.PoseEditor.PoseText;
using G = YanK.PoseEditor.PoseSettingGroup;

namespace YanK.PoseEditor
{
    internal enum GizmoStyle { Lines, Bones, Capsules, Rings, Minimal }

    /// <summary>When an elbow's or knee's direction handle shows: never, while a joint of its arm or leg is selected or the mouse is near it, always.</summary>
    internal enum PointerShow { Off, Active, Always }
    internal enum NameShow { Off, Hover, Always }

    /// <summary>What becomes of handles that lie behind something.</summary>
    internal enum CoveredShow { Show, Fade, Hide }

    /// <summary>The way arrows and rings stand. Unity: what the Scene view's Global / Local switch says.</summary>
    internal enum AxesChoice { Unity, World, Avatar, Bone }

    /// <summary>
    /// Everything the user can choose about the Scene view's handles, in one place and kept between sessions. A menu goes
    /// through <see cref="All"/>; the handles ask by name.
    /// </summary>
    internal static class PoseView
    {
        private static readonly List<PoseSetting> s_all = new List<PoseSetting>();

        /// <summary>Every option, in the order of the panel. The switches of the posing (<see cref="Limits"/> and the like) aren't among them.</summary>
        public static IReadOnlyList<PoseSetting> All => s_all;

        /// <summary>An option changed. The Scene view is redrawn already.</summary>
        public static event Action Changed;

        // ── View ──

        private static readonly PoseChoice s_style = Add(new PoseChoice(G.View, "Style", 0, 5, () => T("ypeStyle", "Style"), () => new[]
        {
            T("ypeStyleLines", "Lines"), T("ypeStyleBones", "Bones"), T("ypeStyleCapsules", "Capsules"), T("ypeStyleRings", "Rings"), T("ypeStyleMinimal", "Minimal"),
        }));
        private static readonly PoseSlider s_pointSize = Add(new PoseSlider(G.View, "PointSize", 1f, 0.4f, 3f, "×", () => T("ypePointSize", "Joint Size")));
        private static readonly PoseChoice s_names = Add(new PoseChoice(G.View, "Names", 1, 3, () => T("ypeShowNames", "Bone Names"), () => new[]
        {
            T("ypeOff", "Off"), T("ypeUnderMouse", "Under Mouse"), T("ypeAlways", "Always"),
        }));
        private static readonly PoseChoice s_covered = Add(new PoseChoice(G.View, "Covered", 1, 3, () => T("ypeCovered", "Behind Something"), () => new[]
        {
            T("ypeCoveredShow", "Show"), T("ypeCoveredFade", "Fade"), T("ypeCoveredHide", "Hide"),
        }));
        private static readonly PoseToggle s_bodyFingers = Add(new PoseToggle(G.View, "BodyFingers", false, () => T("ypeBodyFingers", "Fingers on Body Page")));

        // ── Look ──

        private static readonly PoseToggle s_skeleton = Add(new PoseToggle(G.Look, "Skeleton", true, () => T("ypeSkeletonLines", "Skeleton Lines")));
        private static readonly PoseSlider s_lineWidth = Add(new PoseSlider(G.Look, "LineWidth", 1f, 0.3f, 3f, "×", () => T("ypeLineWidth", "Line Width")));
        private static readonly PoseSlider s_handleSize = Add(new PoseSlider(G.Look, "HandleSize", 1f, 0.4f, 2f, "×", () => T("ypeHandleSize", "Arrow and Ring Size")));
        private static readonly PoseSlider s_opacity = Add(new PoseSlider(G.Look, "Opacity", 100f, 10f, 100f, "%", () => T("ypeOpacity", "Opacity")));
        private static readonly PoseSlider s_coveredOpacity = Add(new PoseSlider(G.Look, "CoveredOpacity", 35f, 0f, 100f, "%", () => T("ypeOpacityBehind", "Opacity When Behind")));
        private static readonly PoseSlider s_otherStrands = Add(new PoseSlider(G.Look, "OtherStrands", 25f, 0f, 100f, "%", () => T("ypeOtherStrands", "Other Chains Opacity")));
        private static readonly PoseSlider s_nearMouse = Add(new PoseSlider(G.Look, "NearMouse", 0f, 0f, 400f, "px", () => T("ypeNearMouse", "Show Near Mouse")));

        // ── What shows ──

        private static readonly PoseToggle s_joints = Add(new PoseToggle(G.Show, "Joints", true, () => T("ypeShowJoints", "Body Joints")));
        private static readonly PoseToggle s_arrows = Add(new PoseToggle(G.Show, "Arrows", true, () => T("ypeShowArrows", "Move Arrows")));
        private static readonly PoseToggle s_rings = Add(new PoseToggle(G.Show, "Rings", true, () => T("ypeShowRings", "Rotation Rings")));
        private static readonly PoseChoice s_pointers = Add(new PoseChoice(G.Show, "Pointers", 1, 3, () => T("ypeShowPointers", "Elbow / Knee Direction"), () => new[]
        {
            T("ypeOff", "Off"), T("ypeActiveLimb", "Active Limb"), T("ypeAlways", "Always"),
        }));
        private static readonly PoseToggle s_body = Add(new PoseToggle(G.Show, "Body", true, () => T("ypeShowBody", "Whole Body Handle")));
        private static readonly PoseToggle s_pins = Add(new PoseToggle(G.Show, "Pins", true, () => T("ypeShowPins", "Pins")));
        private static readonly PoseToggle s_pinLines = Add(new PoseToggle(G.Show, "PinLines", true, () => T("ypeShowPinLines", "Pin Lines")));
        private static readonly PoseToggle s_reach = Add(new PoseToggle(G.Show, "Reach", true, () => T("ypeShowReach", "Out of Reach Line")));
        private static readonly PoseToggle s_eyeTarget = Add(new PoseToggle(G.Show, "EyeTarget", true, () => T("ypeShowEyeTarget", "Eye Target")));
        private static readonly PoseToggle s_startSkeleton = Add(new PoseToggle(G.Show, "StartSkeleton", false, () => T("ypeLoadedPoseGhost", "Loaded Pose Ghost")));
        private static readonly PoseToggle s_extras = Add(new PoseToggle(G.Show, "Extras", true, () => T("ypeShowExtraBones", "Extra Bones")));
        private static readonly PoseToggle s_extraAll = Add(new PoseToggle(G.Show, "ExtraAll", false, () => T("ypeAllJoints", "All Joints")));
        private static readonly PoseToggle s_extrasWorn = Add(new PoseToggle(G.Show, "ExtrasWorn", true, () => T("ypeWornBones", "Only Bones of Worn Clothes")));
        private static readonly PoseToggle s_onlyPage = Add(new PoseToggle(G.Show, "OnlyPage", true, () => T("ypeOnlyPage", "Only the Open Page's Parts")));
        private static readonly PoseToggle s_hideSmall = Add(new PoseToggle(G.Show, "FingersAuto", true, () => T("ypeHideSmall", "Hide When Too Small")));

        // ── Several characters ──

        private static readonly PoseToggle s_everyone = Add(new PoseToggle(G.Several, "Everyone", true, () => T("ypeMoveTogether", "Move All Characters")));
        private static readonly PoseToggle s_others = Add(new PoseToggle(G.Several, "Others", true, () => T("ypeShowOthers", "Other Characters")));
        private static readonly PoseToggle s_marker = Add(new PoseToggle(G.Several, "Marker", true, () => T("ypeShowMarker", "Character Markers")));

        // ── Dragging ──

        private static readonly PoseChoice s_axes = Add(new PoseChoice(G.Dragging, "Axes", 0, 4, () => T("ypeAxes", "Axes"), () => new[]
        {
            T("ypeAxesUnity", "As Global / Local"), T("ypeAxesWorld", "World"), T("ypeAxesAvatar", "Avatar"), T("ypeAxesBone", "Bone"),
        }));
        private static readonly PoseSlider s_slow = Add(new PoseSlider(G.Dragging, "Slow", 20f, 5f, 100f, "%", () => T("ypeSlow", "Shift Drag Speed")));
        private static readonly PoseSlider s_moveStep = Add(new PoseSlider(G.Dragging, "MoveStep", 1f, 0f, 10f, "cm", () => T("ypeMoveStep", "Ctrl Move Step")));

        // ── Colours: those of one line stand together ──

        private static string Sides() => T("ypeColorSides", "Left / Right / Middle");
        private static string Modes() => T("ypeColorModes", "IK / FK");
        private static string Characters() => T("ypeColorCharacters", "Characters");

        private static readonly PoseSwatch s_left = Add(new PoseSwatch(G.Colors, "ColorLeft", 0x4C9BE8, () => T("ypeColorLeft", "Left"), Sides));
        private static readonly PoseSwatch s_right = Add(new PoseSwatch(G.Colors, "ColorRight", 0xEC7A6E, () => T("ypeColorRight", "Right"), Sides));
        private static readonly PoseSwatch s_middle = Add(new PoseSwatch(G.Colors, "ColorMiddle", 0xF0C45A, () => T("ypeColorMiddle", "Middle"), Sides));
        private static readonly PoseToggle s_modeColors = Add(new PoseToggle(G.Colors, "ModeColors", true, () => T("ypeModeColors", "Color by IK / FK")));
        private static readonly PoseSwatch s_ik = Add(new PoseSwatch(G.Colors, "ColorIk", 0x000000, () => T("ypeIk", "IK"), Modes));
        private static readonly PoseSwatch s_fk = Add(new PoseSwatch(G.Colors, "ColorFk", 0xFFFFFF, () => T("ypeFk", "FK"), Modes));
        private static readonly PoseSwatch s_selected = Add(new PoseSwatch(G.Colors, "ColorSelected", 0xFFFFFF, () => T("ypeColorSelected", "Selected")));
        private static readonly PoseSwatch s_extra = Add(new PoseSwatch(G.Colors, "ColorExtra", 0x8CE094, () => T("ypeColorExtra", "Extra Bones")));
        private static readonly PoseSwatch[] s_actors =
        {
            Add(new PoseSwatch(G.Colors, "ColorActor1", 0x5CC8B0, () => T("ypeColorActor1", "Character 1"), Characters)),
            Add(new PoseSwatch(G.Colors, "ColorActor2", 0xB690F0, () => T("ypeColorActor2", "Character 2"), Characters)),
            Add(new PoseSwatch(G.Colors, "ColorActor3", 0xE8A15C, () => T("ypeColorActor3", "Character 3"), Characters)),
            Add(new PoseSwatch(G.Colors, "ColorActor4", 0xE58BB4, () => T("ypeColorActor4", "Character 4"), Characters)),
        };

        // ── By name ──

        public static GizmoStyle Style { get => (GizmoStyle)s_style.Value; set => s_style.Value = (int)value; }
        public static float PointSize => s_pointSize.Value;
        public static float LineWidth => s_lineWidth.Value;
        /// <summary>0 … 1.</summary>
        public static float Opacity => s_opacity.Value / 100f;

        public static bool Joints { get => s_joints.Value; set => s_joints.Value = value; }
        /// <summary>The fingers have handles on the Body page too.</summary>
        public static bool BodyFingers { get => s_bodyFingers.Value; set => s_bodyFingers.Value = value; }
        /// <summary>What has no room on the screen doesn't show: the fingers of a hand far away, strands a few pixels long, joints that would lie on each other.</summary>
        public static bool HideSmall { get => s_hideSmall.Value; set => s_hideSmall.Value = value; }
        /// <summary>The extra bones show at all.</summary>
        public static bool Extras { get => s_extras.Value; set => s_extras.Value = value; }
        /// <summary>With <see cref="Extras"/>: all their joints, not just one of each chain.</summary>
        public static bool ExtraAll { get => s_extraAll.Value; set => s_extraAll.Value = value; }
        /// <summary>The two above as one.</summary>
        public static ExtraShow ExtraShow
        {
            get => !Extras ? ExtraShow.Off : ExtraAll ? ExtraShow.All : ExtraShow.First;
            set => Together(() =>
            {
                Extras = value != ExtraShow.Off;
                if (Extras) ExtraAll = value == ExtraShow.All;
            });
        }
        /// <summary>How much the other chains show while one has something selected, 0 … 1.</summary>
        public static float OtherStrands => s_otherStrands.Value / 100f;
        /// <summary>Extra bones of clothes that can't be seen only show when the user switches them on one by one.</summary>
        public static bool ExtrasWorn { get => s_extrasWorn.Value; set => s_extrasWorn.Value = value; }
        public static bool Skeleton { get => s_skeleton.Value; set => s_skeleton.Value = value; }
        /// <summary>The pose as it was loaded, faintly beside the edited one.</summary>
        public static bool StartSkeleton { get => s_startSkeleton.Value; set => s_startSkeleton.Value = value; }
        public static bool Arrows => s_arrows.Value;
        public static bool Rings => s_rings.Value;
        public static PointerShow Pointers { get => (PointerShow)s_pointers.Value; set => s_pointers.Value = (int)value; }

        public static bool Body => s_body.Value;
        /// <summary>With several characters: the handle that moves them all.</summary>
        public static bool Everyone { get => s_everyone.Value; set => s_everyone.Value = value; }
        public static bool Pins => s_pins.Value;
        public static bool PinLines => s_pinLines.Value;
        public static bool Reach => s_reach.Value;
        public static bool EyeTarget => s_eyeTarget.Value;
        public static NameShow Names { get => (NameShow)s_names.Value; set => s_names.Value = (int)value; }
        public static bool Others => s_others.Value;
        public static bool Marker => s_marker.Value;
        public static bool OnlyPage => s_onlyPage.Value;

        /// <summary>Pixels from the mouse; 0 = wherever it is.</summary>
        public static float NearMouse => s_nearMouse.Value;
        public static CoveredShow Covered { get => (CoveredShow)s_covered.Value; set => s_covered.Value = (int)value; }
        public static float CoveredOpacity => s_coveredOpacity.Value / 100f;

        public static float HandleSize => s_handleSize.Value;
        public static AxesChoice Axes { get => (AxesChoice)s_axes.Value; set => s_axes.Value = (int)value; }
        /// <summary>The speed of a drag with Shift, 0 … 1.</summary>
        public static float Slow => s_slow.Value / 100f;
        /// <summary>Metres a drag with Ctrl moves at a time; 0 = it doesn't snap. Turns go by Unity's own rotation step.</summary>
        public static float MoveStep => s_moveStep.Value / 100f;

        /// <summary>The character's left, right and middle, the same in the Scene view and the window.</summary>
        public static Color ColorOf(int side) => side == 0 ? s_left.Value : side == 1 ? s_right.Value : s_middle.Value;
        public static Color Selected => s_selected.Value;
        public static Color Extra => s_extra.Value;
        /// <summary>The handles say by their colour what dragging them does.</summary>
        public static bool ModeColors { get => s_modeColors.Value; set => s_modeColors.Value = value; }
        public static Color ColorIk => s_ik.Value;
        public static Color ColorFk => s_fk.Value;

        private static readonly Color32[] s_groups =
        {
            new Color32(0xC7, 0x9B, 0xF2, 255), new Color32(0xF2, 0xA6, 0x5A, 255), new Color32(0x62, 0xC6, 0xA8, 255), new Color32(0xE5, 0x7F, 0xA6, 255),
            new Color32(0xB9, 0xC4, 0x6A, 255), new Color32(0x8F, 0x9B, 0xF0, 255), new Color32(0x7C, 0xCF, 0xE0, 255), new Color32(0xC9, 0xA0, 0x7C, 255),
        };

        /// <summary>The colour of a group of extra bones (<see cref="ExtraGroup.Color"/>): its own, or the user's for all of them once there is one.</summary>
        public static Color ExtraColor(int group) => s_extra.IsDefault ? (Color)s_groups[group % s_groups.Length] : s_extra.Value;

        /// <summary>A whole character's colour: its tab, and its handles while another one is worked on.</summary>
        public static Color ActorColor(int id) => s_actors[id % s_actors.Length].Value;

        // ── Switches of the posing, not of the view ──

        private static readonly PoseToggle s_limits = new PoseToggle(G.Posing, "Limits", false, () => T("ypeLimits", "Keep Within Muscle Limits"));
        private static readonly PoseToggle s_symmetry = new PoseToggle(G.Posing, "Symmetry", false, () => T("ypeSymmetry", "Symmetry"));
        private static readonly PoseToggle s_symmetryExtras = new PoseToggle(G.Posing, "SymmetryExtras", true, () => T("ypeSymmetryExtras", "Symmetry for Extra Bones"));
        private static readonly PoseToggle s_hipsFollow = new PoseToggle(G.Posing, "HipsFollow", true, () => T("ypeHipsFollow", "Hips Follow Knees"));
        private static readonly PoseSlider s_shouldersFollow = new PoseSlider(G.Posing, "ShouldersFollow", 100f, 0f, 100f, "%", () => T("ypeShouldersFollow", "Shoulders Follow Hands"));
        private static readonly PoseSlider s_softness = new PoseSlider(G.Posing, "Softness", 50f, 0f, 100f, "%", () => T("ypeSoftness", "Softness"));
        private static readonly PoseToggle s_chainsFollow = new PoseToggle(G.Posing, "ChainsFollow", false, () => T("ypeChainsFollow", "Nearby Chains Follow"));
        private static readonly PoseSlider s_chainsFollowBy = new PoseSlider(G.Posing, "ChainsFollowBy", 50f, 0f, 100f, "%", () => T("ypeChainsFollowBy", "Follow Range"));
        private static readonly PoseToggle s_headFollows = new PoseToggle(G.Posing, "HeadFollows", false, () => T("ypeHeadFollows", "Head Follows Eyes"));
        private static readonly PoseSlider s_headFollowsBy = new PoseSlider(G.Posing, "HeadFollowsBy", 50f, 0f, 100f, "%", () => T("ypeHeadFollows", "Head Follows Eyes"));

        /// <summary>They change poses, not the view: <see cref="ResetAll"/> leaves them alone. The window hands them to the stage.</summary>
        public static readonly IReadOnlyList<PoseSetting> Posing = new PoseSetting[] { s_shouldersFollow, s_hipsFollow, s_limits, s_symmetry, s_symmetryExtras, s_softness, s_chainsFollow, s_chainsFollowBy, s_headFollows, s_headFollowsBy };
        /// <summary>Those with a control in the window itself: the panel leaves them out.</summary>
        public static bool HasControl(PoseSetting setting) => setting == s_symmetry || setting == s_headFollows || setting == s_headFollowsBy || setting == s_extras || setting == s_extraAll;

        /// <summary>It has nothing to say for now: the panel hides it.</summary>
        public static bool IsIdle(PoseSetting setting) => setting == s_chainsFollowBy && !s_chainsFollow.Value;

        /// <summary>What a slider says in place of 0 where that is no amount but no limit; null: the number.</summary>
        public static string WordForZero(PoseSetting setting) => setting == s_nearMouse ? T("ypeAlways", "Always") : null;

        public static bool Limits { get => s_limits.Value; set => s_limits.Value = value; }
        /// <summary>Dragging the knee of a pinned foot takes the hips along.</summary>
        public static bool HipsFollow { get => s_hipsFollow.Value; set => s_hipsFollow.Value = value; }
        /// <summary>How far the collarbones go along with their hands, 0 … 1.</summary>
        public static float ShouldersFollow { get => s_shouldersFollow.Value / 100f; set => s_shouldersFollow.Value = value * 100f; }
        public static void ResetShouldersFollow() => s_shouldersFollow.Reset();
        /// <summary>How softly extra bones bend when they are pulled: 0 as even as they can, 1 stiff at the root and loose at the tip.</summary>
        public static float Softness => s_softness.Value / 100f;
        public static PoseSlider SoftnessBy => s_softness;
        /// <summary>How far around the chains beside a pulled one go along: 0 none … 1 all of them, the farther ones always less.</summary>
        public static float ChainsFollow => s_chainsFollow.Value ? s_chainsFollowBy.Value / 100f : 0f;
        /// <summary>Whether they do at all.</summary>
        public static PoseToggle ChainsFollowing => s_chainsFollow;
        /// <summary>The head turns along with eyes that look at something. How far: <see cref="HeadFollowsBy"/>.</summary>
        public static bool HeadFollows { get => s_headFollows.Value; set => s_headFollows.Value = value; }
        public static PoseSlider HeadFollowsBy => s_headFollowsBy;
        public static bool Symmetry { get => s_symmetry.Value; set => s_symmetry.Value = value; }
        /// <summary>With <see cref="Symmetry"/> an extra bone's partner on the other side turns too.</summary>
        public static bool SymmetryExtras { get => s_symmetryExtras.Value; set => s_symmetryExtras.Value = value; }

        // ── The window's own ──

        private static readonly PoseChoice s_muscleNumbers = new PoseChoice(G.Posing, "MuscleNumbers", 0, 2, () => T("ypeMuscleNumbers", "Muscle Sliders"), () => new[]
        {
            T("ypeNumbersDegrees", "Degrees"), T("ypeNumbersPercent", "Percent"),
        });

        /// <summary>Neither of the view nor of the posing.</summary>
        public static PoseSetting MuscleNumbers => s_muscleNumbers;
        /// <summary>The numbers beside the sliders of the muscles are angles, not parts of the muscle's range.</summary>
        public static bool Degrees { get => s_muscleNumbers.Value == 0; set => s_muscleNumbers.Value = value ? 0 : 1; }

        private static readonly PoseToggle s_autoKey = new PoseToggle(G.Posing, "AutoKey", false, () => T("ypeAutoKey", "Auto Key"));

        /// <summary>What is changed is keyed in the clip that the Animation window or the Timeline is at (<see cref="PoseStage.AutoKey"/>). Only the window's button switches it.</summary>
        public static bool AutoKey { get => s_autoKey.Value; set => s_autoKey.Value = value; }

        // ── New clips ──

        private static readonly PoseChoice s_frameCount = new PoseChoice(G.Files, "FrameCount", 0, 2, () => T("ypeFrameCount", "Frame Count"), () => new[] { "1", "2" });
        private static readonly PoseToggle s_animLoop = new PoseToggle(G.Files, "AnimLoop", false, () => T("ypeAnimLoop", "Anim Loop"));

        /// <summary>They change what is saved, not the view: <see cref="ResetAll"/> leaves them alone too.</summary>
        public static readonly IReadOnlyList<PoseSetting> Files = new PoseSetting[] { s_frameCount, s_animLoop };
        /// <summary>How a clip is made that isn't there yet. One that is saved over stays as it was (<see cref="PoseClip.FormatAt"/>).</summary>
        public static PoseFormat NewClips => new PoseFormat(s_frameCount.Value + 1, s_animLoop.Value);

        // ── All at once ──

        /// <summary>Every option as it came.</summary>
        public static void ResetAll() => Together(() =>
        {
            foreach (var setting in s_all) setting.Reset();
        });

        private static bool s_together, s_changed;

        /// <summary>Several changes, told and drawn once.</summary>
        public static void Together(Action change)
        {
            bool outer = s_together;
            s_together = true;
            try
            {
                change();
            }
            finally
            {
                s_together = outer;
                if (!outer && s_changed) Notify();
            }
        }

        internal static void Notify()
        {
            s_changed = s_together;
            if (s_together) return;
            TellColors();
            SceneView.RepaintAll();
            Changed?.Invoke();
        }

        static PoseView() => TellColors();

        /// <summary>The window's pictures have the same colours; the ones not chosen stay those of the editor's theme.</summary>
        private static void TellColors() => PoseColors.Set(Chosen(s_left), Chosen(s_right), Chosen(s_middle), Chosen(s_selected));

        private static Color? Chosen(PoseSwatch swatch) => swatch.IsDefault ? (Color?)null : swatch.Value;

        private static TSetting Add<TSetting>(TSetting setting) where TSetting : PoseSetting
        {
            s_all.Add(setting);
            return setting;
        }

    }
}
