using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The characters: their tabs, adding and taking them off, what is dragged into the window, and the page without any.</summary>
    public sealed partial class PoseEditorWindow
    {
        /// <summary>One tab. The character worked on has an object field in it, to put another avatar in its place; so has the empty page, for its first.</summary>
        private sealed class CharacterTab : VisualElement
        {
            /// <summary>−1: the empty page.</summary>
            public int Id = -1;
            public PoseField Field;
            public Label Name;
            public VisualElement Edited, Dot, Close;
            /// <summary>What it was made for: with the field, and with which marks.</summary>
            public bool Open, Hidden, Locked;
        }

        [NonSerialized] private ScrollView _characters;
        [NonSerialized] private Button _addButton;
        [NonSerialized] private VisualElement _empty;
        private readonly List<CharacterTab> _characterTabs = new List<CharacterTab>();
        /// <summary>The user took the last character off: what they click in the Hierarchy next isn't meant for the window.</summary>
        [NonSerialized] private bool _emptied;

        /// <summary>The empty page is open beside the characters, for the next one. Only the window's: nothing is in the document for it.</summary>
        [NonSerialized] private bool _adding;

        private bool IsEmpty => _doc == null || _doc.actors.Count == 0;
        private bool ShowsEmpty => IsEmpty || _adding;

        // ── The tabs ──

        private VisualElement BuildCharacters()
        {
            // Those of a window built before (another language) are in its row.
            _characterTabs.Clear();
            _characters = new ScrollView(ScrollViewMode.Horizontal) { horizontalScrollerVisibility = ScrollerVisibility.Hidden, verticalScrollerVisibility = ScrollerVisibility.Hidden };
            _characters.AddToClassList("pe-characters");
            _characters.contentContainer.AddToClassList("pe-characters__row");
            // The one worked on stays in sight, whatever makes the row longer or shorter. The scroll view finds out first how far it goes.
            _characters.RegisterCallback<GeometryChangedEvent>(Follow);
            _characters.contentContainer.RegisterCallback<GeometryChangedEvent>(Follow);
            _addButton = Flat("plus", () => SetAdding(true), T("ypeAddCharacterTip", "Add Character. Right-click: those in the scene."));
            OnRight(_addButton, () => Drop(AddMenu(), _addButton));
            _viewButton = MakeButton(null, null, ToggleViewPanel, T("ypeViewTip", "What shows in the Scene view"));
            _viewButton.Add(Eye());
            _viewButton.Add(Arrow());
            return Box("pe-line", _characters, _addButton, _viewButton);
        }

        /// <summary>
        /// A tab for every character, and one for the empty page with an empty field as the way in. The elements stay while there are
        /// as many with the same one active: Unity's object picker goes on giving its choices to the field it was opened from.
        /// </summary>
        private void BuildTabsOfCharacters()
        {
            if (!TabsFit || _characterTabs[0].parent == null)
            {
                _characters.Clear();
                _characterTabs.Clear();
                if (!IsEmpty)
                    foreach (var data in _doc.actors) _characterTabs.Add(MakeTab(data, !_adding && _doc.actors.Count == 1));
                if (ShowsEmpty) _characterTabs.Add(MakeTab(null, IsEmpty));
                foreach (var tab in _characterTabs)
                {
                    tab.RegisterCallback<GeometryChangedEvent>(Follow);
                    _characters.Add(tab);
                }
            }
            _characters.schedule.Execute(ScrollToActive);
            for (int i = 0; i < _characterTabs.Count; i++)
            {
                var tab = _characterTabs[i];
                var data = IsEmpty || i >= _doc.actors.Count ? null : _doc.actors[i];
                tab.Id = data != null ? data.id : -1;
                string name = data != null ? NameOf(data) : null;
                tab.tooltip = name;
                // Without any character there is nothing to go back to.
                Show(tab.Close, !IsEmpty);
                tab.Close.tooltip = data != null ? T("ypeRemove", "Remove") : T("ypeCancel", "Cancel");
                if (tab.Field == null) tab.Name.text = name;
                else
                {
                    tab.Field.SetValueWithoutNotify(data?.animator);
                    if (data?.animator != null) tab.Field.Title = name;
                }
            }
            RefreshCharacters();
        }

        /// <summary>
        /// The tabs are made as they have to be now, whoever each one is for: that of the empty page also does for its first
        /// character. Asked with every change of a pose, so nothing is made for it.
        /// </summary>
        private bool TabsFit
        {
            get
            {
                int count = IsEmpty ? 0 : _doc.actors.Count;
                // There is always one: without characters that of the empty page.
                if (_characterTabs.Count != count + (ShowsEmpty ? 1 : 0)) return false;
                for (int i = 0; i < _characterTabs.Count; i++)
                {
                    var tab = _characterTabs[i];
                    var data = i < count ? _doc.actors[i] : null;
                    if (tab.Open != IsOpen(data) || tab.Hidden != (data != null && data.hidden) || tab.Locked != (data != null && data.locked)) return false;
                }
                return true;
            }
        }

        /// <summary>Its is the tab with the field: the character worked on, or null for the empty page.</summary>
        private bool IsOpen(PoseActorData data) => data == null || data == Data && !_adding;

        private void Follow(GeometryChangedEvent e) => _characters.schedule.Execute(ScrollToActive);

        private void ScrollToActive()
        {
            if (!(_characterTabs.Find(each => each.Field != null) is CharacterTab tab) || tab.parent == null) return;
            // Unity 2022.3 only finds out how far it goes when the row changes its size, which another tab doesn't do there.
            float most = _characterTabs[_characterTabs.Count - 1].layout.xMax - _characters.contentViewport.layout.width;
            if (most >= 0f) _characters.horizontalScroller.highValue = most;
            _characters.ScrollTo(tab);
        }

        private CharacterTab MakeTab(PoseActorData data, bool alone)
        {
            var tab = new CharacterTab { Edited = Box("pe-character__edited"), Dot = Box("pe-dot"), Open = IsOpen(data), Hidden = data != null && data.hidden, Locked = data != null && data.locked };
            tab.AddToClassList("pe-character");
            tab.EnableInClassList("pe-character--on", IsOpen(data));
            tab.EnableInClassList("pe-character--alone", alone);
            VisualElement inner = tab;
            if (IsOpen(data))
            {
                tab.Field = new PoseField(typeof(Animator), true, T("ypeNoAvatar", "No Avatar"));
                tab.Field.RegisterValueChangedCallback(e =>
                {
                    var avatar = e.newValue as Animator;
                    if (tab.Id >= 0) SetAvatar(avatar);
                    else if (avatar != null)
                    {
                        AddCharacters(new[] { avatar });
                        // One that can't be posed.
                        if (tab.Id < 0) tab.Field.SetValueWithoutNotify(null);
                    }
                });
                tab.Add(tab.Field);
                inner = tab.Field.Display;
                if (!alone) inner.Insert(0, tab.Dot);
            }
            else
            {
                tab.Add(tab.Dot);
                tab.Add(tab.Name = Text(null, "pe-name"));
                tab.RegisterCallback<ClickEvent>(_ => Activate(tab.Id));
            }
            if (data != null && data.hidden) inner.Add(Mark(Eye(false), () => ShowHandles(tab.Id)));
            if (data != null && data.locked) inner.Add(Mark(new Image { image = EditorGUIUtility.IconContent("InspectorLock").image, scaleMode = ScaleMode.ScaleToFit }, () => Unlock(tab.Id)));
            inner.Add(tab.Edited);
            var close = tab.Close = Flat("plus", () =>
            {
                if (tab.Id >= 0) Remove(tab.Id);
                else SetAdding(false);
            }, null, 10f);
            close.AddToClassList("pe-character__close");
            KeepClicks(close);
            inner.Add(close);
            tab.RegisterCallback<PointerUpEvent>(e =>
            {
                if (e.button != 1) return;
                e.StopPropagation();
                if (tab.Id < 0) return;
                var menu = new GenericMenu();
                CharacterItems(menu, tab.Id);
                Drop(menu, (Vector2)e.position);
            }, TrickleDown.TrickleDown);
            // Later versions of the object field have a menu of their own.
            tab.RegisterCallback<MouseDownEvent>(StopRight, TrickleDown.TrickleDown);
            tab.RegisterCallback<MouseUpEvent>(StopRight, TrickleDown.TrickleDown);
            return tab;
        }

        /// <summary>A click on it takes away what it stands for.</summary>
        private static Image Mark(Image image, Action clicked)
        {
            image.AddToClassList("pe-character__mark");
            image.pickingMode = PickingMode.Position;
            image.AddManipulator(new Clickable(clicked));
            KeepClicks(image);
            return image;
        }

        /// <summary>A click on it isn't one on the field or tab under it.</summary>
        private static void KeepClicks(VisualElement element)
        {
            element.RegisterCallback<PointerDownEvent>(e => e.StopPropagation());
            element.RegisterCallback<MouseDownEvent>(e => e.StopPropagation());
            element.RegisterCallback<ClickEvent>(e => e.StopPropagation());
        }

        private void ShowHandles(int id)
        {
            if (_stage?.Find(id) is PoseActor actor) actor.SetHidden(false);
            else ChangeWithoutStage(id, "Show Character", data => data.hidden = false);
        }

        private void Unlock(int id)
        {
            if (_stage?.Find(id) is PoseActor actor) actor.SetLocked(false);
            else ChangeWithoutStage(id, "Unlock Character", data => data.locked = false);
        }

        private void ChangeWithoutStage(int id, string undo, Action<PoseActorData> change)
        {
            if (!(_doc.Find(id) is PoseActorData data)) return;
            Undo.RegisterCompleteObjectUndo(_doc, undo);
            change(data);
            RefreshState();
        }

        private static void StopRight<TEvent>(TEvent e) where TEvent : MouseEventBase<TEvent>, new()
        {
            if (e.button == 1) e.StopPropagation();
        }

        /// <summary>What can be done with a whole character, for its tab and its handles in the Scene view.</summary>
        private void CharacterItems(GenericMenu menu, int id)
        {
            var data = _doc.Find(id);
            var actor = _stage?.Find(id);
            if (data == null) return;
            bool several = _doc.actors.Count > 1;
            Add(menu, Item(T("ypeHideHandles", "Hide Handles")), () => actor.SetHidden(!data.hidden), actor != null, data.hidden);
            Add(menu, Item(T("ypeLock", "Lock")), () => actor.SetLocked(!data.locked), actor != null, data.locked);
            if (several) Add(menu, Item(T("ypeOnlyThis", "Only This One")), () => _stage?.ShowOnly(actor), actor != null, !data.hidden && _doc.actors.TrueForAll(d => d == data || d.hidden));
            foreach (var each in _doc.actors)
            {
                int other = each.id;
                if (other == id) continue;
                Add(menu, Item(T("ypeSwapPoses", "Swap Poses With") + "/", NameOf(each)), () => _stage?.Swap(_stage.Find(id), _stage.Find(other)), actor != null && _stage.Find(other) != null && !Comparing);
            }
            menu.AddSeparator(string.Empty);
            Add(menu, Item(T("ypeApplyScene", "Apply Pose to Scene")), () => ApplyToScene(_stage?.Find(id)), actor != null && !Comparing);
            menu.AddSeparator(string.Empty);
            Add(menu, Item(T("ypeShowInHierarchy", "Show in Hierarchy")), () => EditorGUIUtility.PingObject(data.animator), data.animator != null);
            Add(menu, Item(T("ypeRemove", "Remove")), () => Remove(id));
        }

        /// <summary>The avatar's name; of several with the same one, "Name (2)".</summary>
        private string NameOf(PoseActorData data)
        {
            string name = data.animator != null ? data.animator.name : T("ypeMissingAvatar", "Missing Avatar");
            int before = 0;
            foreach (var other in _doc.actors)
            {
                if (other == data) break;
                if (other.animator != null && data.animator != null && other.animator.name == data.animator.name) before++;
            }
            return before == 0 ? name : name + " (" + (before + 1) + ")";
        }

        /// <summary>The colours and the marks of what isn't saved.</summary>
        private void RefreshCharacters()
        {
            if (_characterTabs.Count == 0 || _characterTabs.Count != (IsEmpty ? 0 : _doc.actors.Count) + (ShowsEmpty ? 1 : 0)) return;
            // Undo hides and locks too.
            if (!TabsFit)
            {
                BuildTabsOfCharacters();
                return;
            }
            foreach (var tab in _characterTabs)
            {
                var data = IsEmpty ? null : _doc.Find(tab.Id);
                Show(tab.Edited, data != null && data.edited);
                Show(tab.Dot, data != null);
                if (data == null)
                {
                    tab.style.borderBottomColor = StyleKeyword.Null;
                    continue;
                }
                var color = PoseView.ActorColor(tab.Id);
                tab.Dot.style.backgroundColor = color;
                if (tab.Field != null && _characterTabs.Count > 1) tab.style.borderBottomColor = color;
            }
        }

        // ── Coming and going ──

        private void Activate(int id)
        {
            bool added = _adding;
            _adding = false;
            if (added && Data?.id == id)
            {
                // Only the empty page goes: what was selected stays.
                RefreshState();
                return;
            }
            if (_stage != null)
            {
                if (_stage.Find(id) is PoseActor actor) _stage.Activate(actor);
                else
                {
                    if (added) RefreshState();
                    Say(T("ypeMissingAvatarTip", "Its avatar isn't in the scene"));
                }
                return;
            }
            _doc.active = id;
            RefreshState();
        }

        /// <summary>Another avatar in the same place, in one Undo step: a loaded or edited pose goes over to it with all that belongs to it, an untouched scene pose doesn't.</summary>
        private void SetAvatar(Animator avatar, bool edit = true)
        {
            if (avatar == Avatar) return;
            var last = Data;
            if (avatar == null)
            {
                if (last != null) Remove(last.id);
                return;
            }
            string problem = PoseRig.Problem(avatar);
            if (problem != null)
            {
                Say(avatar.name + ": " + problem);
                RefreshState();
                return;
            }
            Say(null);
            if (_doc.actors.Find(d => d.animator == avatar) is PoseActorData here)
            {
                Activate(here.id);
                RefreshState();
                return;
            }
            EndStage();
            _editing = edit;
            _emptied = false;
            if (last == null)
            {
                _doc.Add(avatar);
                if (edit) StartStage();
                else RefreshState();
                return;
            }
            // Its bones have other numbers, and it has another name.
            _wasSelected.Clear();
            _unsaved = null;
            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(_doc, "Change Avatar");
            Put(last, avatar);
            if (edit) StartStage();
            else RefreshState();
        }

        /// <summary>
        /// Has a character stand on another avatar. No bones are needed for that, so it also works in Play Mode; the pose is fitted
        /// to the avatar once there is a stage.
        /// </summary>
        private void Put(PoseActorData data, Animator avatar)
        {
            data.animator = avatar;
            // Only what the last one stood like in the scene.
            if (data.clip == null && !data.edited) data.loaded = false;
            _toFit.RemoveAll(f => f.id == data.id);
            _toFit.Add(new Fitting { id = data.id, animator = avatar });
        }

        /// <summary>Before anything else is done with the poses of characters that were given other avatars.</summary>
        private void FitAvatars()
        {
            bool placed = false;
            for (int i = _toFit.Count - 1; i >= 0; i--)
            {
                // Undo may have taken it back, and Redo may bring it again.
                if (!(_stage.Find(_toFit[i].id) is PoseActor actor) || actor.Rig.Animator != _toFit[i].animator) continue;
                _toFit.RemoveAt(i);
                // Hands and feet may hang on each other's bones.
                if (!placed)
                    foreach (var each in _stage.Actors) each.Rig.Set(each.Pose);
                placed = true;
                actor.Fit();
            }
        }

        /// <summary>Puts avatars beside those that are here already.</summary>
        private void AddCharacters(IReadOnlyList<Animator> avatars)
        {
            var next = avatars.Where(a => a != null && !_doc.actors.Exists(d => d.animator == a)).Distinct().ToList();
            if (next.Count == 0)
            {
                // One that is here: the user means that one.
                if (avatars.Count > 0 && _doc.actors.Find(d => d.animator == avatars[0]) is PoseActorData here) Activate(here.id);
                return;
            }
            string problem = null;
            next.RemoveAll(a =>
            {
                string why = PoseRig.Problem(a);
                if (why != null) problem = problem ?? a.name + ": " + why;
                return why != null;
            });
            Say(problem);
            if (next.Count == 0) return;
            _emptied = _adding = false;
            if (_stage != null)
            {
                _stage.Add(next, true);
                // One whose copy couldn't be made all the same.
                if (problem == null && _stage.Error != null) Say(_stage.Error);
                return;
            }
            foreach (var avatar in next) _doc.Add(avatar);
            SetEditing(true);
            if (problem != null) Say(problem);
        }

        private void Remove(int id)
        {
            _emptied = _doc.actors.Count == 1;
            if (_stage != null) _stage.Remove(id);
            else
            {
                Undo.RegisterCompleteObjectUndo(_doc, "Remove Character");
                _doc.actors.RemoveAll(d => d.id == id);
            }
            if (_stage == null || _stage.Actors.Count > 0)
            {
                RefreshState();
                return;
            }
            StopEditing();
        }

        // ── Adding ──

        private static IEnumerable<Animator> AvatarsOf(IEnumerable<Object> objects)
        {
            foreach (var each in objects)
            {
                var go = each as GameObject ?? (each as Component)?.gameObject;
                if (go == null || EditorUtility.IsPersistent(go)) continue;
                var animator = go.GetComponentInParent<Animator>(true);
                // What holds an avatar counts for it.
                if (animator == null) animator = go.GetComponentsInChildren<Animator>(true).FirstOrDefault(IsAvatar);
                if (animator != null) yield return animator;
            }
        }

        /// <summary>The humanoid avatars of the open scenes that aren't here yet.</summary>
        private List<Animator> SceneAvatars()
        {
            var found = new List<Animator>();
            foreach (var animator in Resources.FindObjectsOfTypeAll<Animator>())
                if (IsAvatar(animator) && (animator.gameObject.hideFlags & HideFlags.HideInHierarchy) == 0 && animator.gameObject.activeInHierarchy && animator.gameObject.scene.isLoaded
                    && !EditorSceneManager.IsPreviewSceneObject(animator) && !_doc.actors.Exists(d => d.animator == animator)) found.Add(animator);
            found.Sort((a, b) => EditorUtility.NaturalCompare(a.name, b.name));
            return found;
        }

        /// <summary>Opens or closes the empty page. What is worked on stays as it is in the Scene view.</summary>
        private void SetAdding(bool on)
        {
            on &= !IsEmpty;
            if (_adding == on) return;
            _adding = on;
            RefreshState();
        }

        /// <summary>Those in the scene.</summary>
        private GenericMenu AddMenu()
        {
            var menu = new GenericMenu();
            var there = SceneAvatars();
            var names = NamesOf(there);
            for (int i = 0; i < there.Count; i++)
            {
                var each = there[i];
                Add(menu, Item(string.Empty, names[i]), () => AddCharacters(new[] { each }));
            }
            if (there.Count == 0) menu.AddDisabledItem(Item(T("ypeNoOtherAvatar", "No Other Humanoid in the Scene")));
            return menu;
        }

        /// <summary>
        /// The avatars' names, each only once: a menu doesn't take two alike. Those with the same name have the object they are in
        /// behind it, or else the scene, "Hero (StageA)", and where that is the same too a number.
        /// </summary>
        private static string[] NamesOf(IReadOnlyList<Animator> avatars)
        {
            var names = avatars.Select(a => a.name).ToArray();
            var several = new HashSet<string>(names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key));
            var taken = new HashSet<string>();
            for (int i = 0; i < names.Length; i++)
            {
                if (several.Contains(names[i]))
                {
                    var parent = avatars[i].transform.parent;
                    string place = parent != null ? parent.name : avatars[i].gameObject.scene.name;
                    // A scene that was never saved has no name.
                    if (!string.IsNullOrEmpty(place)) names[i] += " (" + place + ")";
                }
                string name = names[i];
                for (int n = 2; !taken.Add(names[i]); n++) names[i] = name + " (" + n + ")";
            }
            return names;
        }

        private VisualElement BuildEmpty() => _empty = Box("pe-empty", new PoseIcon("avatar", 56f), Text(T("ypeDropAvatar", "Drop an avatar here"), "pe-empty__text"));

        // ── Dragged into the window ──

        private void RegisterDrops(VisualElement root)
        {
            root.RegisterCallback<DragUpdatedEvent>(e =>
            {
                if (IsField(e.target)) return;
                bool takes = TakesDrop(out _, out _);
                root.EnableInClassList("pe-drop", takes);
                DragAndDrop.visualMode = takes ? DragAndDropVisualMode.Link : DragAndDropVisualMode.Rejected;
                e.StopPropagation();
            }, TrickleDown.TrickleDown);
            root.RegisterCallback<DragPerformEvent>(e =>
            {
                root.RemoveFromClassList("pe-drop");
                if (IsField(e.target) || !TakesDrop(out var avatars, out var clip)) return;
                DragAndDrop.AcceptDrag();
                e.StopPropagation();
                if (avatars.Count > 0) AddCharacters(avatars);
                else
                {
                    if (_stage == null) SetEditing(true);
                    LoadClip(clip);
                }
            }, TrickleDown.TrickleDown);
            root.RegisterCallback<DragLeaveEvent>(_ => root.RemoveFromClassList("pe-drop"));
            root.RegisterCallback<DragExitedEvent>(_ => root.RemoveFromClassList("pe-drop"));
        }

        /// <summary>A field of a page takes what is dropped on it for itself.</summary>
        private static bool IsField(IEventHandler target)
        {
            for (var element = target as VisualElement; element != null; element = element.parent)
                if (element.ClassListContains("pe-takes-drops")) return true;
            return false;
        }

        /// <summary>Avatars are added; a clip becomes the pose of the character worked on.</summary>
        private bool TakesDrop(out List<Animator> avatars, out AnimationClip clip)
        {
            var dragged = DragAndDrop.objectReferences;
            avatars = Playing ? new List<Animator>() : AvatarsOf(dragged).Distinct().ToList();
            clip = avatars.Count == 0 && !Playing && !_adding && Avatar != null ? dragged.OfType<AnimationClip>().FirstOrDefault() : null;
            return avatars.Count > 0 || clip != null;
        }
    }
}
