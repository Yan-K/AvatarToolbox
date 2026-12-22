using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.ShortcutManagement;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The right-click menus, the same in the Scene view and on the pictures; the commands of the keyboard, and where the camera looks from.</summary>
    public sealed partial class PoseEditorWindow
    {
        // ── On a joint, a pin, the eyes' target, the body ──

        /// <summary>A right click on one of the pictures: a bone or LastBone, a pin or −1, and the place in the window.</summary>
        private void JointMenu(HumanBodyBones bone, int pin, Vector2 at)
        {
            if (Actor == null || Dragging) return;
            var link = Actor.Rig.LinkOf(pin >= 0 ? Humanoid.Limbs[pin].End : bone);
            var menu = new GenericMenu();
            // While parts are picked for mixing, the selection stays as it was.
            if (link != null) SelectForMenu(Actor, link.Index);
            FillMenu(menu, link);
            Drop(menu, at);
        }

        private void OnSceneMenu(PoseHit hit)
        {
            var menu = new GenericMenu();
            switch (hit.Part)
            {
                case PosePart.Body:
                    if (hit.Actor != Actor) _stage.Activate(hit.Actor);
                    Add(menu, Item(T("ypeGround", "Ground")), () => Actor?.Ground());
                    Add(menu, Item(T("ypeMirror", "Mirror")), () => Actor?.Mirror());
                    menu.AddSeparator(string.Empty);
                    CharacterItems(menu, hit.Actor.Id);
                    break;
                case PosePart.EyeTarget:
                    _stage.Select(hit.Actor, PoseStage.EyeTarget);
                    Add(menu, Item(T("ypeGazeFree", "Free")), () => Actor?.SetAim(false));
                    Add(menu, Item(T("ypeGazeCamera", "Camera")), () => Actor?.AimAtCamera());
                    foreach (var other in _stage.Actors)
                    {
                        var each = other;
                        if (other != hit.Actor) Add(menu, Item(string.Empty, NameOf(other.Data)), () => Actor?.AimAt(each));
                    }
                    break;
                default:
                    // A pin and the direction of an elbow or knee belong to a joint too.
                    var limb = hit.Part == PosePart.Joint ? null : Humanoid.Limbs[hit.Index];
                    var link = limb == null ? hit.Actor.Rig.Links[hit.Index] : hit.Actor.Rig.LinkOf(hit.Part == PosePart.Pin ? limb.End : limb.Lower);
                    if (link == null) return;
                    SelectForMenu(hit.Actor, link.Index);
                    FillMenu(menu, link);
                    break;
            }
            Drop(menu, hit.Position);
        }

        /// <summary>A joint clicked is selected, unless it is among the selected ones: then the menu is for all of them.</summary>
        private void SelectForMenu(PoseActor actor, int index)
        {
            if (!_stage.IsSelected(actor, index)) _stage.Select(actor, index);
        }

        /// <summary>For the selected joints, of which <paramref name="link"/> was clicked; null: for the whole pose.</summary>
        private void FillMenu(GenericMenu menu, Link link)
        {
            int limb = link != null && link.IsHuman ? Humanoid.LimbOf(link.Bone) : -1;
            if (limb >= 0)
            {
                bool leg = limb >= 2, on = Data.pins[limb].on;
                Add(menu, Item(leg ? T("ypePinFoot", "Pin Foot") : T("ypePinHand", "Pin Hand")), () => TogglePin(limb), true, on);
                HoldItems(menu, limb, T("ypePinTo", "Pin To") + "/");
                if (Actor.PointerOf(limb, out _))
                {
                    string way = (leg ? T("ypeKneeWay", "Knee Direction") : T("ypeElbowWay", "Elbow Direction")) + "/";
                    Add(menu, Item(way, T("ypeLoadedPose", "Loaded Pose")), () => Actor?.PointTo(limb, PointWay.Start));
                    if (leg) Add(menu, Item(way, T("ypeWayToes", "Toward the Toes")), () => Actor?.PointTo(limb, PointWay.Toes));
                    Add(menu, Item(way, T("ypeDown", "Down")), () => Actor?.PointTo(limb, PointWay.Down));
                    Add(menu, Item(way, T("ypeBack", "Back")), () => Actor?.PointTo(limb, PointWay.Back));
                }
                if (leg) Add(menu, Item(T("ypeFlatFoot", "Foot Flat on the Ground")), () => Actor?.FlattenFoot(limb));
                menu.AddSeparator(string.Empty);
            }
            Add(menu, Item(T("ypeCopy", "Copy")), () => _stage?.Copy());
            Add(menu, Item(T("ypePaste", "Paste")), () => Paste(false), PoseClipboard.HasPose);
            Add(menu, Item(T("ypePasteMirrored", "Paste Mirrored")), () => Paste(true), PoseClipboard.HasPose);
            foreach (var other in _stage.Actors)
            {
                if (other == Actor) continue;
                var each = other;
                string name = NameOf(other.Data);
                Add(menu, Item(T("ypeGiveTo", "Give To") + "/", name), () => _stage?.GiveTo(each, _stage.SelectedParts));
                Add(menu, Item(T("ypeGiveMirrored", "Give Mirrored To") + "/", name), () => _stage?.GiveTo(each, _stage.SelectedParts, true));
            }
            menu.AddSeparator(string.Empty);
            ResetItems(menu, T("ypeReset", "Reset") + "/", () => _stage.SelectedParts);
            int side = link != null ? Actor.Rig.SideOf(link) : -1;
            if (side >= 0) Add(menu, Item(T("ypeToOtherSide", "Copy to the Other Side")), () => CopySide(side));
            if (link == null) return;
            menu.AddSeparator(string.Empty);
            Add(menu, Item(T("ypeSelectChain", "Select Chain")), () => _stage?.SelectChain(Actor, link.Index));
            Add(menu, Item(T("ypeFocus", "Focus")), () => Focus(link));
            if (link.Chain?.Group is ExtraGroup group)
            {
                menu.AddSeparator(string.Empty);
                ExtraItems(menu, group, link.Chain);
            }
        }

        /// <summary>The nearest bones a hand or foot can be held on, then all bones of every character. <paramref name="path"/>: the menu they are in, with a slash; empty: in this one.</summary>
        private void HoldItems(GenericMenu menu, int limb, string path)
        {
            bool held = Actor.HeldOn(limb, out var on, out var bone);
            void Place(string under, PoseActor actor, Link link, string name) => Add(menu, Item(under, name), () =>
            {
                if (Actor != null && _stage.Find(actor.Id) == actor) Actor.HoldOn(limb, actor, link);
            }, true, held && on == actor && bone == link);
            string Who(PoseActor actor) => _stage.Actors.Count > 1 ? NameOf(actor.Data).Replace('/', '∕') + " · " : string.Empty;
            foreach (var place in Actor.PlacesFor(limb)) Place(path, place.Actor, place.Link, Who(place.Actor) + place.Link.Label);
            menu.AddSeparator(path);
            foreach (var actor in _stage.Actors)
                foreach (var link in actor.Rig.Links)
                    if (link.IsHuman && !Humanoid.IsFinger(link.Bone) && !Humanoid.IsEye(link.Bone) && Actor.CanHold(limb, actor, link)) Place(path + NameOf(actor.Data).Replace('/', '∕') + "/", actor, link, link.Label);
        }

        private void Paste(bool mirrored)
        {
            if (_stage != null && !Comparing && !Dragging && !_stage.Paste(mirrored)) Say(T("ypeNothingCopied", "No pose was copied"));
        }

        private void Focus(Link link)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null || Actor == null) return;
            bool fine = Humanoid.IsFinger(link.Bone) || Humanoid.IsEye(link.Bone) || !link.IsHuman;
            view.Frame(new Bounds(Actor.ToWorld(link.Copy.position), Vector3.one * (fine ? 0.12f : 0.5f) * Actor.Rig.Scale), false);
        }

        // ── Reset, left and right ──

        private void ResetItems(GenericMenu menu, string path, Func<PoseMask> parts)
        {
            void To(string name, PoseOrigin origin) => Add(menu, Item(path, name), () =>
            {
                if (Actor != null) Actor.Reset(parts(), origin);
            });
            To(T("ypeLoadedPose", "Loaded Pose"), PoseOrigin.Start);
            To(T("ypeTPose", "T-Pose"), PoseOrigin.TPose);
            To(T("ypeBindPose", "Bind Pose"), PoseOrigin.BindPose);
            To(T("ypeScenePose", "Scene Pose"), PoseOrigin.Scene);
        }

        private static (string name, BodyPart parts)[] Parts => new[]
        {
            (T("ypePartsHead", "Head and Neck"), BodyPart.WholeHead), (T("ypePartsTorso", "Torso"), BodyPart.Torso), (T("ypePartsHips", "Hips"), BodyPart.Hips),
            (T("ypePartsArms", "Arms"), BodyPart.WholeLeftArm | BodyPart.WholeRightArm), (T("ypePartsFingers", "Fingers"), BodyPart.LeftFingers | BodyPart.RightFingers),
            (T("ypePartsLegs", "Legs"), BodyPart.WholeLeftLeg | BodyPart.WholeRightLeg), (T("ypeShowExtraBones", "Extra Bones"), BodyPart.Extras),
        };

        /// <summary>The whole pose to one of those it can start in; or first which part, then to which pose.</summary>
        private GenericMenu ResetMenu()
        {
            var menu = new GenericMenu();
            if (_stage == null) return menu;
            ResetItems(menu, string.Empty, () => PoseMask.All);
            menu.AddSeparator(string.Empty);
            if (_stage.Primary != PoseStage.Nothing) ResetItems(menu, T("ypeSelectedBones", "Selected") + "/", () => _stage.SelectedParts);
            foreach (var (name, parts) in Parts)
            {
                var each = parts;
                ResetItems(menu, name + "/", () => PoseMask.Of(each));
            }
            return menu;
        }

        /// <summary>For the buttons of it, here and on the Scene view's toolbar.</summary>
        internal void DropResetMenu(VisualElement under) => Drop(ResetMenu(), under);

        /// <summary>There is a pose to reset, and it shows.</summary>
        internal bool CanReset => Actor != null && !Comparing;

        /// <summary>What is selected goes to the other side from this one (0 left, 1 right), with IK all that moves with it; everything when nothing is.</summary>
        private void CopySide(int from)
        {
            if (Actor != null) Actor.CopySide(from, _stage.SideParts(PoseHandles.Moves));
        }

        /// <summary>The same as the button, for a part whatever is selected.</summary>
        private GenericMenu SideMenu(int from)
        {
            var menu = new GenericMenu();
            if (_stage == null) return menu;
            void Side(string name, Func<PoseMask> parts) => Add(menu, Item(string.Empty, name), () => Actor?.CopySide(from, parts()));
            Side(T("ypeEverything", "Everything"), () => PoseMask.All);
            if (_stage.Primary != PoseStage.Nothing && _stage.HasSides) Side(T("ypeSelectedBones", "Selected"), () => _stage.SideParts(PoseHandles.Moves));
            menu.AddSeparator(string.Empty);
            foreach (var (name, parts) in Parts)
            {
                var each = parts;
                if ((parts & (BodyPart.WholeHead | BodyPart.Torso | BodyPart.Hips)) == 0) Side(name, () => PoseMask.Of(each));
            }
            return menu;
        }

        // ── Extra bones ──

        private void ExtraMenu(ExtraGroup group, ExtraChain chain, Vector2 at)
        {
            if (Actor == null) return;
            var chains = chain != null ? new[] { chain } : (IReadOnlyList<ExtraChain>)group.Chains;
            var menu = new GenericMenu();
            Add(menu, Item(T("ypeSelect", "Select")), () => _stage?.Select(Actor, ExtraGroups.Joints(chains)));
            ResetItems(menu, T("ypeReset", "Reset") + "/", () => PoseMask.Of(Actor, ExtraGroups.Joints(chains)));
            menu.AddSeparator(string.Empty);
            ExtraItems(menu, group, chain);
            Drop(menu, at);
        }

        private void ExtraItems(GenericMenu menu, ExtraGroup group, ExtraChain chain)
        {
            Add(menu, Item(T("ypeExtraOnlyGroup", "Show Only") + ": ", group.Label), () => _groups?.ShowOnly(group), true, _groups?.Solo == group);
            if (chain != null) Add(menu, Item(T("ypeExtraShowChain", "Show") + ": ", chain.Name), () => _groups?.SetShown(new[] { chain }, !chain.Shown), true, chain.Shown);
        }

        // ── The camera ──

        private GenericMenu CameraMenu()
        {
            var menu = new GenericMenu();
            void Look(string name, PoseLook look) => Add(menu, Item(name), () => PoseCamera.Look(Actor, look), Actor != null);
            Look(T("ypeLookFront", "Front"), PoseLook.Front);
            Look(T("ypeLookBack", "Back"), PoseLook.Back);
            Look(T("ypeLookLeft", "Left Side"), PoseLook.Left);
            Look(T("ypeLookRight", "Right Side"), PoseLook.Right);
            Look(T("ypeLookTop", "Above"), PoseLook.Top);
            menu.AddSeparator(string.Empty);
            Look(T("ypeLookFace", "Face"), PoseLook.Face);
            Look(T("ypeLookLeftHand", "Left Hand"), PoseLook.LeftHand);
            Look(T("ypeLookRightHand", "Right Hand"), PoseLook.RightHand);
            menu.AddSeparator(string.Empty);
            Add(menu, Item(T("ypeLookSelected", "Selected Bone")), () => Focus(_stage.PrimaryLink), _stage?.PrimaryLink != null);
            Add(menu, Item(T("ypeSendAll", "All Characters")), () => PoseCamera.Frame(_stage.Actors), _stage != null && _stage.Actors.Count > 1);
            return menu;
        }

        // ── Copy and paste ──

        /// <summary>In the Scene view they are ours while a joint is selected, or nothing but a character is; otherwise the scene's objects are meant.</summary>
        private void SceneCommands(Event e)
        {
            if (e.type != EventType.ValidateCommand && e.type != EventType.ExecuteCommand || e.commandName != "Copy" && e.commandName != "Paste") return;
            var selected = UnityEditor.Selection.activeTransform;
            if (_stage.Primary == PoseStage.Nothing && selected != null && _stage.Owner(selected) == null) return;
            if (e.commandName == "Paste" && !PoseClipboard.HasPose) return;
            if (e.type == EventType.ExecuteCommand)
            {
                if (e.commandName == "Copy") _stage.Copy();
                else Paste(false);
            }
            e.Use();
        }

        private void RegisterCommands(VisualElement root)
        {
            bool Ours(string command, IEventHandler target) => _stage != null && !_adding && !IsText(target) && (command == "Copy" || command == "Paste" && PoseClipboard.HasPose);
            root.RegisterCallback<ValidateCommandEvent>(e =>
            {
                if (Ours(e.commandName, e.target)) e.StopPropagation();
            });
            root.RegisterCallback<ExecuteCommandEvent>(e =>
            {
                if (!Ours(e.commandName, e.target)) return;
                if (e.commandName == "Copy") _stage.Copy();
                else Paste(false);
                e.StopPropagation();
            });
            root.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode != KeyCode.Escape || IsText(e.target)) return;
                if (_viewPanel != null) ToggleViewPanel();
                else if (_sendPanel != null) HideSendPanel();
                else if (_adding) SetAdding(false);
                else if (Comparing) Compare(false);
                else if (_stage != null && _stage.Primary != PoseStage.Nothing) _stage.ClearSelection();
                else return;
                e.StopPropagation();
            });
        }

        /// <summary>Something is typed there: its keys and commands are the text's.</summary>
        private static bool IsText(IEventHandler target)
        {
            for (var element = target as VisualElement; element != null; element = element.parent)
                if (element.ClassListContains(TextField.ussClassName) || element.ClassListContains(TextInputBaseField<string>.ussClassName)) return true;
            return false;
        }

        // ── Shortcuts ──

        /// <summary>The window being worked in; commands without one do nothing. Nor in the middle of a drag, which takes the pose as it found it.</summary>
        private static void Do(Action<PoseEditorWindow> act)
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<PoseEditorWindow>())
                if (window.IsBuilt && !IsEmptyOf(window))
                {
                    if (!window.Dragging) act(window);
                    return;
                }
        }

        /// <summary>A handle in the Scene view, a slider or a picture is being dragged.</summary>
        private bool Dragging => _stage != null && _stage.IsDragging;

        private static bool IsEmptyOf(PoseEditorWindow window) => window.IsEmpty;

        // Without keys of their own: every key belongs to someone already, and Unity's Shortcuts window is where to choose one.
        [Shortcut("Pose Editor/Edit On or Off")] private static void EditKey() => Do(w => w.SetEditing(w._stage == null));
        [Shortcut("Pose Editor/Symmetry")] private static void SymmetryKey() => PoseView.Symmetry = !PoseView.Symmetry;
        [Shortcut("Pose Editor/Pin Selected")] private static void PinKey() => Change(w => w.TogglePin(w.SelectedLimb));
        [Shortcut("Pose Editor/Reset Selected")] private static void ResetKey() => Change(w => w.Actor?.Reset(w._stage.SelectedParts));
        [Shortcut("Pose Editor/Mirror Pose")] private static void MirrorKey() => Change(w => w.Actor?.Mirror());
        [Shortcut("Pose Editor/Save")] private static void SaveKey() => Do(w =>
        {
            if (w.HasPose) w.Save(w.Data);
        });
        [Shortcut("Pose Editor/Apply Pose to Scene")] private static void ApplyKey() => Change(w =>
        {
            if (w.HasPose && w.Actor != null) w.ApplyToScene(w.Actor);
        });
        [Shortcut("Pose Editor/Next Character")] private static void NextKey() => Do(w => w.Activate(w._doc.actors[(w._doc.actors.IndexOf(w.Data) + 1) % w._doc.actors.Count].id));
        [Shortcut("Pose Editor/Page Body")] private static void BodyKey() => Do(w => w.ShowPage(PosePage.Body));
        [Shortcut("Pose Editor/Page Hands")] private static void HandsKey() => Do(w => w.ShowPage(PosePage.Hands));
        [Shortcut("Pose Editor/Page Face")] private static void FaceKey() => Do(w => w.ShowPage(PosePage.Face));
        [Shortcut("Pose Editor/Camera Front")] private static void FrontKey() => Do(w => PoseCamera.Look(w.Actor, PoseLook.Front));
        [Shortcut("Pose Editor/Camera Back")] private static void BackKey() => Do(w => PoseCamera.Look(w.Actor, PoseLook.Back));
        [Shortcut("Pose Editor/Camera Left")] private static void LeftKey() => Do(w => PoseCamera.Look(w.Actor, PoseLook.Left));
        [Shortcut("Pose Editor/Camera Right")] private static void RightKey() => Do(w => PoseCamera.Look(w.Actor, PoseLook.Right));
        [Shortcut("Pose Editor/Camera Face")] private static void FaceCameraKey() => Do(w => PoseCamera.Look(w.Actor, PoseLook.Face));
        [Shortcut("Pose Editor/Camera Left Hand")] private static void LeftHandKey() => Do(w => PoseCamera.Look(w.Actor, PoseLook.LeftHand));
        [Shortcut("Pose Editor/Camera Right Hand")] private static void RightHandKey() => Do(w => PoseCamera.Look(w.Actor, PoseLook.RightHand));

        /// <summary>Only with this window in front, where the key is free.</summary>
        [Shortcut("Pose Editor/Paste Mirrored", typeof(PoseEditorWindow), KeyCode.V, ShortcutModifiers.Action | ShortcutModifiers.Shift)]
        private static void PasteMirroredKey() => Do(w => w.Paste(true));
    }
}
