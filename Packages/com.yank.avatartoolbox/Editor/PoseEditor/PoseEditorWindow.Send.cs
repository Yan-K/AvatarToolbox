using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Handing the poses over to Idle Master: Edit off, then sent. Those that aren't saved go along in one file for all
    /// (<see cref="PoseSent"/>). Each goes to the same avatar there. Where it isn't clear whom a pose is for, the user is asked and
    /// nothing is guessed.
    /// </summary>
    public sealed partial class PoseEditorWindow
    {
        private const string kSaveFirstKey = "YanK.PoseEditor.SaveFirst";

        [NonSerialized] private Button _sendButton, _sendMore;
        [NonSerialized] private VisualElement _sendPanel;

        private VisualElement BuildSend()
        {
            _sendPanel = null;
            if (!IdleMasterLink.IsHere) return Box("pe-hidden");
            _sendButton = MakeButton("send", T("ypeSend", "Send to Idle Master"), Send);
            _sendMore = MakeButton("down", null, () => Drop(SendMenu(), _sendMore), T("ypeSendTo", "To which character"), 9f);
            _sendMore.AddToClassList("pe-segment__arrow");
            foreach (var button in new[] { _sendButton, _sendMore }) button.AddToClassList("pe-primary");
            var segment = Segment(_sendButton, _sendMore);
            segment.AddToClassList("pe-foot__send");
            // Whoever is in Idle Master can have changed since.
            segment.RegisterCallback<PointerEnterEvent>(_ => RefreshSend());
            return segment;
        }

        /// <summary>The user's choice: what isn't saved is saved to a clip of its own before it is sent, with a name.</summary>
        private static bool SaveFirst
        {
            get => EditorPrefs.GetBool(kSaveFirstKey, false);
            set => EditorPrefs.SetBool(kSaveFirstKey, value);
        }

        /// <summary>The user wants Idle Master's preview: it needs the avatars. Merely going to its window leaves Edit on.</summary>
        private void HandOver()
        {
            if (_stage != null) StopEditing(Taken);
        }

        /// <summary>The characters that have a pose to send.</summary>
        private PoseActorData[] Sendable => _doc.actors.Where(d => d.loaded && d.animator != null).ToArray();

        private void RefreshSend()
        {
            if (!IdleMasterLink.IsHere) return;
            _sendButton.parent.SetEnabled(HasPose);
            var there = IdleMasterLink.Avatars();
            _sendButton.tooltip = string.Join("\n", Sendable.Select(d => NameOf(d) + (Array.IndexOf(there, d.animator) >= 0 || !Filled(there) ? string.Empty : " → ?")));
        }

        private static bool Filled(Animator[] there) => Array.Exists(there, a => a != null);

        private void Send()
        {
            var ours = Sendable;
            var there = IdleMasterLink.Avatars();
            // All to their own, or into an empty window: nothing to ask.
            if (!Filled(there) || ours.All(d => Array.IndexOf(there, d.animator) >= 0)) Send(ours, ours.Select(_ => IdleMasterLink.Same).ToArray());
            else if (ours.Length > 1) ShowSendPanel(ours, there);
            else Drop(SendMenu(), _sendButton);
        }

        /// <summary>Its own clip can go as it is. Not one of the file for what is sent: another pose may be written there.</summary>
        private static bool SendsOwn(PoseActorData data) => data.CanSend && !PoseSent.Holds(data.clip);

        /// <summary>Sends, with <see cref="SaveFirst"/> once all is saved.</summary>
        private void Send(PoseActorData[] ours, int[] slots)
        {
            HideSendPanel();
            var ids = ours.Select(d => d.id).ToArray();
            var unsaved = SaveFirst ? ours.Where(d => !SendsOwn(d)).ToArray() : Array.Empty<PoseActorData>();
            if (unsaved.Length == 0)
            {
                SendNow(ids, slots);
                return;
            }
            bool apart = Array.Exists(unsaved, d => d.apart);
            var there = IdleMasterLink.Avatars();
            Save(unsaved, false, () => SendNow(ids, Still(there, slots)));
            // Why it asks for another name.
            if (apart && _named != null) Say(T("ypeSendApart", "Idle Master can't use a clip that includes the distance between characters. Save one without it."));
        }

        /// <summary>
        /// The places in Idle Master of the characters chosen from <paramref name="there"/>, where they are by now. It is another
        /// window: while one is asked here, they can move or go.
        /// </summary>
        private static int[] Still(Animator[] there, int[] slots)
        {
            var now = IdleMasterLink.Avatars();
            return slots.Select(slot =>
            {
                if (slot < 0 || slot >= there.Length) return slot;
                int at = there[slot] == null ? -1 : slot < now.Length && now[slot] == there[slot] ? slot : Array.IndexOf(now, there[slot]);
                // No place at all, which is what the user is told.
                return at < 0 ? int.MaxValue : at;
            }).ToArray();
        }

        /// <summary>Stops posing and sends. Nothing is written, nor sent, as long as something speaks against one of them.</summary>
        private void SendNow(int[] ids, int[] slots)
        {
            Say(null);
            if (Array.Exists(ids, id => _doc.Find(id) == null)) return;
            bool was = _editing, borrowed = _stage == null && Array.Exists(ids, id => !SendsOwn(_doc.Find(id)));
            // The bones are needed, which are only there while Edit is on.
            if (borrowed) StartStage();
            var ours = ids.Select(id => _doc.Find(id)).ToArray();
            var avatars = ours.Select(d => d.animator).ToArray();
            var made = ours.Select(d => !SendsOwn(d) && _stage?.Find(d.id) is PoseActor actor ? _stage.Make(actor) : null).ToArray();
            var clips = ours.Select((d, i) => SendsOwn(d) ? d.clip : made[i]).ToArray();
            var said = new List<string>();
            // No bones: starting has said why.
            if (Array.IndexOf(clips, null) >= 0) said.Add(_problem ?? T("ypeSendFailed", "Idle Master didn't take the poses"));
            else
            {
                var problems = IdleMasterLink.Check(avatars, clips, slots);
                for (int i = 0; i < ours.Length; i++)
                    if (problems != null && i < problems.Length && problems[i] != 0) said.Add(NameOf(ours[i]) + ": " + Reason(problems[i]));
            }
            if (said.Count == 0 && Array.Exists(made, clip => clip != null))
            {
                var there = IdleMasterLink.Avatars();
                // Kept by who takes it: one character's pose can go to several there.
                Animator For(int i) => slots[i] >= 0 && slots[i] < there.Length && there[slots[i]] != null ? there[slots[i]] : avatars[i];
                if (PoseSent.Open(out string path) is PoseSent sent)
                {
                    for (int i = 0; i < made.Length; i++)
                    {
                        if (made[i] == null) continue;
                        (clips[i], made[i]) = (sent.Keep(For(i), made[i]), null);
                        // A character can have been given a clip of that file.
                        _doc.Wrote(clips[i], ours[i].pose, false);
                    }
                    sent.Save();
                }
                else said.Add(string.Format(T("ypeSendNoFile", "Can't write \"{0}\""), path));
            }
            foreach (var clip in made)
                if (clip != null) DestroyImmediate(clip);
            if (said.Count == 0)
            {
                // First the avatars as they stand in the scene: that is what Idle Master takes up.
                StopEditing();
                if (IdleMasterLink.Send(avatars, clips, slots)) return;
                said.Add(T("ypeSendFailed", "Idle Master didn't take the poses"));
            }
            else if (borrowed)
            {
                EndStage();
                RefreshState();
            }
            else _stage?.Refresh();
            if (was && !_editing) SetEditing(true);
            Say(string.Join("\n", said));
        }

        private static string Reason(int problem)
        {
            switch (problem)
            {
                case 1: return T("ypeNotHumanoid", "The avatar has to be a Humanoid");
                case 2: return T("ypeSendClip", "Idle Master can't use this clip");
                case 3: return T("ypeSendGone", "That character isn't in Idle Master any more");
                case 4: return T("ypeSendTwice", "Two poses for the same character");
                default: return T("ypeSendFailed", "Idle Master didn't take the poses");
            }
        }

        /// <summary>A character in Idle Master, by its place there when several have the same name.</summary>
        private static string NameIn(Animator[] there, int slot)
        {
            int before = there.Take(slot).Count(a => a != null && a.name == there[slot].name);
            return before == 0 ? there[slot].name : there[slot].name + " (" + (before + 1) + ")";
        }

        private GenericMenu SendMenu()
        {
            var menu = new GenericMenu();
            var ours = Sendable;
            var there = IdleMasterLink.Avatars();
            if (ours.Length > 1)
            {
                bool clear = !Filled(there) || ours.All(d => Array.IndexOf(there, d.animator) >= 0);
                Add(menu, Item(T("ypeSendAll", "All Characters")), Send, true, clear);
                if (Filled(there)) Add(menu, Item(T("ypeSendChoose", "Choose for Each…")), () => ShowSendPanel(Sendable, IdleMasterLink.Avatars()));
                menu.AddSeparator(string.Empty);
            }
            if (Data != null && Data.loaded && Data.animator != null) SendItems(menu, ours, there);
            menu.AddSeparator(string.Empty);
            Add(menu, Item(T("ypeSendSaveFirst", "Save First")), () => SaveFirst = !SaveFirst, true, SaveFirst);
            return menu;
        }

        /// <summary>Only the one worked on: to each character there, or as a new one.</summary>
        private void SendItems(GenericMenu menu, PoseActorData[] ours, Animator[] there)
        {
            string under = ours.Length > 1 ? NameOf(Data).Replace('/', '∕') + "/" : string.Empty;
            var one = new[] { Data };
            int same = Array.IndexOf(there, Data.animator);
            for (int i = 0; i < there.Length; i++)
            {
                int slot = i;
                if (there[i] != null) Add(menu, Item(under, NameIn(there, i)), () => Send(one, new[] { slot }), true, i == same);
            }
            if (same < 0) Add(menu, Item(under, T("ypeSendAdd", "New Character")), () => Send(one, new[] { IdleMasterLink.Same }), true, !Filled(there));
        }

        // ── Whom for, one by one ──

        private void HideSendPanel()
        {
            _sendPanel?.RemoveFromHierarchy();
            _sendPanel = null;
        }

        /// <summary>
        /// A line for each character: whom in Idle Master its pose is for. The same avatar is chosen already; one that isn't there would be added. Each can go
        /// to anyone there: the line that had the one chosen gets what this one had.
        /// </summary>
        private void ShowSendPanel(PoseActorData[] ours, Animator[] there)
        {
            HideSendPanel();
            var ids = ours.Select(d => d.id).ToArray();
            var slots = ours.Select(d => Array.IndexOf(there, d.animator)).ToArray();
            var buttons = new Button[ours.Length];
            string Target(int i) => slots[i] < 0 ? T("ypeSendAdd", "New Character") : NameIn(there, slots[i]);
            bool CanAdd(int i) => Array.IndexOf(there, _doc.Find(ids[i])?.animator) < 0;
            void Give(int i, int slot)
            {
                slots[i] = slot;
                buttons[i].Q<Label>().text = Target(i);
            }
            // One can have been removed meanwhile.
            int[] Left() => Enumerable.Range(0, ids.Length).Where(i => _doc.Find(ids[i]) != null).ToArray();
            var said = Text(string.Empty, "pe-panel__problem");
            bool IsClear()
            {
                var left = Left();
                var twice = left.Where(i => slots[i] >= 0 && left.Count(k => slots[k] == slots[i]) > 1).ToArray();
                said.text = string.Join(", ", twice.Select(i => NameOf(_doc.Find(ids[i])))) + ": " + Reason(4);
                Show(said, twice.Length > 0);
                return twice.Length == 0;
            }
            var card = Box("pe-panel__card", Box("pe-title", Text(T("ypeSend", "Send to Idle Master"), "pe-title__text")));
            for (int i = 0; i < ours.Length; i++)
            {
                int each = i;
                var dot = Box("pe-dot");
                dot.style.backgroundColor = PoseView.ActorColor(ours[i].id);
                buttons[i] = MakeButton(null, Target(i), () =>
                {
                    var menu = new GenericMenu();
                    for (int s = 0; s < there.Length; s++)
                    {
                        int slot = s;
                        if (there[s] != null) Add(menu, Item(string.Empty, NameIn(there, s)), () => Choose(slot), true, slots[each] == s);
                    }
                    if (CanAdd(each))
                    {
                        menu.AddSeparator(string.Empty);
                        Add(menu, Item(T("ypeSendAdd", "New Character")), () => Choose(IdleMasterLink.Same), true, slots[each] < 0);
                    }
                    Drop(menu, buttons[each]);
                });
                void Choose(int slot)
                {
                    int had = slots[each], other = slot < 0 ? -1 : Array.IndexOf(slots, slot);
                    // Without a place to change to it stays, and the panel says that there are two poses for one.
                    if (other >= 0 && other != each && (had < 0 ? CanAdd(other) : there[had] != null)) Give(other, had);
                    Give(each, slot);
                    IsClear();
                }
                buttons[i].AddToClassList("pe-mix__source");
                buttons[i].Add(Space());
                buttons[i].Add(Arrow());
                card.Add(Box("pe-line", dot, Text(NameOf(ours[i]), "pe-name"), new PoseIcon("toRight", 12f), buttons[i]));
            }
            var send = MakeButton("send", T("ypeSendNow", "Send"), () =>
            {
                // Idle Master would take neither: the panel stays to choose others in.
                if (!IsClear()) return;
                var left = Left();
                Send(left.Select(i => _doc.Find(ids[i])).ToArray(), Still(there, left.Select(i => slots[i]).ToArray()));
            });
            send.AddToClassList("pe-primary");
            IsClear();
            card.Add(said);
            card.Add(Box("pe-line", Space(), MakeButton(null, T("ypeCancel", "Cancel"), HideSendPanel), send));
            _sendPanel = Box("pe-panel", card);
            _sendPanel.AddToClassList("pe-panel--bottom");
            _sendPanel.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.target == _sendPanel) HideSendPanel();
            });
            rootVisualElement.Add(_sendPanel);
        }
    }
}
