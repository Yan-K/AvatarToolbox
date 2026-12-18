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
    /// Handing the poses over to Idle Master: saved, Edit off, then sent. Each goes to the same avatar there. Where it isn't
    /// clear whom a pose is for, the user is asked and nothing is guessed.
    /// </summary>
    public sealed partial class PoseEditorWindow
    {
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

        /// <summary>Saves what has to be saved, asking for names; then stops posing and sends.</summary>
        private void Send(PoseActorData[] ours, int[] slots)
        {
            HideSendPanel();
            var ids = ours.Select(d => d.id).ToArray();
            var unsaved = ours.Where(d => !d.CanSend).ToArray();
            if (unsaved.Length == 0)
            {
                SendSaved(ids, slots);
                return;
            }
            bool apart = Array.Exists(unsaved, d => d.apart);
            Save(unsaved, false, () => SendSaved(ids, slots));
            // Why it asks for another name.
            if (apart && _named != null) Say(T("ypeSendApart", "Idle Master can't use a clip that includes the distance between characters. Save one without it."));
        }

        private void SendSaved(int[] ids, int[] slots)
        {
            var ours = ids.Select(id => _doc.Find(id)).ToArray();
            if (Array.Exists(ours, d => d == null)) return;
            var avatars = ours.Select(d => d.animator).ToArray();
            var clips = ours.Select(d => d.clip).ToArray();
            var problems = IdleMasterLink.Check(avatars, clips, slots);
            var said = new List<string>();
            for (int i = 0; i < ours.Length; i++)
                if (problems != null && i < problems.Length && problems[i] != 0) said.Add(NameOf(ours[i]) + ": " + Reason(problems[i]));
            bool was = _editing;
            if (said.Count == 0)
            {
                // First the avatars as they stand in the scene: that is what Idle Master takes up.
                StopEditing();
                if (IdleMasterLink.Send(avatars, clips, slots)) return;
                said.Add(T("ypeSendFailed", "Idle Master didn't take the poses."));
            }
            if (was && !_editing) SetEditing(true);
            Say(string.Join("  ", said));
        }

        private static string Reason(int problem)
        {
            switch (problem)
            {
                case 1: return T("ypeNotHumanoid", "The avatar has to be a Humanoid.");
                case 2: return T("ypeSendClip", "Idle Master can't use this clip.");
                case 3: return T("ypeSendGone", "That character isn't in Idle Master any more.");
                case 4: return T("ypeSendTwice", "Two poses for the same character.");
                default: return T("ypeSendFailed", "Idle Master didn't take the poses.");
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
            if (Data == null || !Data.loaded || Data.animator == null) return menu;
            // Only the one worked on.
            string under = ours.Length > 1 ? NameOf(Data).Replace('/', '∕') + "/" : string.Empty;
            var one = new[] { Data };
            int same = Array.IndexOf(there, Data.animator);
            for (int i = 0; i < there.Length; i++)
            {
                int slot = i;
                if (there[i] != null) Add(menu, Item(under, NameIn(there, i)), () => Send(one, new[] { slot }), true, i == same);
            }
            if (same < 0) Add(menu, Item(under, T("ypeSendAdd", "New Character")), () => Send(one, new[] { IdleMasterLink.Same }), true, !Filled(there));
            return menu;
        }

        // ── Whom for, one by one ──

        private void HideSendPanel()
        {
            _sendPanel?.RemoveFromHierarchy();
            _sendPanel = null;
        }

        /// <summary>A line for each character: whom in Idle Master its pose is for. The same avatar is chosen already; one that isn't there would be added.</summary>
        private void ShowSendPanel(PoseActorData[] ours, Animator[] there)
        {
            HideSendPanel();
            var ids = ours.Select(d => d.id).ToArray();
            var slots = ours.Select(d => Array.IndexOf(there, d.animator)).ToArray();
            var buttons = new Button[ours.Length];
            string Target(int i) => slots[i] < 0 ? T("ypeSendAdd", "New Character") : NameIn(there, slots[i]);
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
                        // Only one pose for each.
                        if (there[s] != null) Add(menu, Item(string.Empty, NameIn(there, s)), () => Choose(slot), slots[each] == s || Array.IndexOf(slots, s) < 0, slots[each] == s);
                    }
                    menu.AddSeparator(string.Empty);
                    Add(menu, Item(T("ypeSendAdd", "New Character")), () => Choose(IdleMasterLink.Same), Array.IndexOf(there, _doc.Find(ids[each])?.animator) < 0, slots[each] < 0);
                    Drop(menu, buttons[each]);
                });
                void Choose(int slot)
                {
                    slots[each] = slot;
                    buttons[each].Q<Label>().text = Target(each);
                }
                buttons[i].AddToClassList("pe-mix__source");
                buttons[i].Add(Space());
                buttons[i].Add(Arrow());
                card.Add(Box("pe-line", dot, Text(NameOf(ours[i]), "pe-name"), new PoseIcon("toRight", 12f), buttons[i]));
            }
            var send = MakeButton("send", T("ypeSendNow", "Send"), () => Send(ids.Select(id => _doc.Find(id)).Where(d => d != null).ToArray(), slots));
            send.AddToClassList("pe-primary");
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
