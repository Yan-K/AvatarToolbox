using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    // While a key is held, a click on clothes shows only their extra bones, and another one on the same clothes all as before.
    internal sealed partial class PoseHandles
    {
        private bool _picksClothes;

        /// <summary>The next click is for clothes, whatever handles lie over them.</summary>
        public bool PicksClothes
        {
            get => _picksClothes;
            set
            {
                if (_picksClothes == value) return;
                _picksClothes = value;
                SceneView.RepaintAll();
            }
        }

        /// <summary>The press and what follows until the button comes up are ours, as beside the handles.</summary>
        private void PressClothes(Event e)
        {
            _held = new Held { Grip = Grip.Empty, Id = kDefaultId, Index = -1, Actor = -1, Link = -1, Pressed = e.mousePosition, Last = e.mousePosition, Front = true, Done = true };
            GUIUtility.hotControl = kDefaultId;
            var clothes = new List<GameObject>();
            foreach (var actor in _stage.Actors)
                if (FigureFor(actor) != null) actor.Rig.AddMeshes(clothes);
            // Only these count: what stands in front of them, or hangs around them without bones, is looked through.
            var picked = clothes.Count > 0 ? HandleUtility.PickGameObject(e.mousePosition, false, null, clothes.ToArray()) : null;
            e.Use();
            if (picked != null) ShowOnly(picked);
        }

        /// <summary>Clothes that move no extra bones change nothing.</summary>
        private void ShowOnly(GameObject clothes)
        {
            foreach (var actor in _stage.Actors)
            {
                if (!(actor.Rig.GroupOf(clothes) is ExtraGroup group)) continue;
                if (actor != _stage.Active) _stage.Activate(actor);
                actor.Rig.Groups.ShowOnly(group);
                return;
            }
        }
    }
}
