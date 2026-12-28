using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PhysicsConverter
{
    public sealed partial class PhysicsConverterWindow
    {
        /// <summary>The name of the field in <see cref="ConvertOptions"/> comes after it, and the texts are named the same way.</summary>
        private const string kPrefix = "YPC_";
        private const float kMinStepRate = 30f, kMaxStepRate = 240f;
        private const string kOldVrmInstance = "AddVrmInstance";

        private static OriginalMode Originals
        {
            get => (OriginalMode)Mathf.Clamp(EditorPrefs.GetInt(kPrefix + "Originals", (int)OriginalMode.KeepDisabled), 0, 2);
            set => EditorPrefs.SetInt(kPrefix + "Originals", (int)value);
        }

        /// <summary>As the user left them, always a new object.</summary>
        private static ConvertOptions ReadOptions()
        {
            var options = new ConvertOptions();
            bool Read(string name, bool usual) => EditorPrefs.GetBool(kPrefix + name, usual);
            options.IncludeInactive = Read(nameof(options.IncludeInactive), options.IncludeInactive);
            options.ConvertColliders = Read(nameof(options.ConvertColliders), options.ConvertColliders);
            options.FitLongChains = Read(nameof(options.FitLongChains), options.FitLongChains);
            options.ExactFit = Read(nameof(options.ExactFit), options.ExactFit);
            options.AddEndBones = Read(nameof(options.AddEndBones), options.AddEndBones);
            options.ApproximateImmobile = Read(nameof(options.ApproximateImmobile), options.ApproximateImmobile);
            options.PhysBoneInteraction = Read(nameof(options.PhysBoneInteraction), options.PhysBoneInteraction);
            options.AnimatorParameters = Read(nameof(options.AnimatorParameters), options.AnimatorParameters);
            // It took the place of the VRM Instance option, so whoever had chosen that keeps their choice until they change this one.
            options.AddWhatItNeeds = Read(nameof(options.AddWhatItNeeds), Read(kOldVrmInstance, options.AddWhatItNeeds));
            options.MagicaBoneSpring = Read(nameof(options.MagicaBoneSpring), options.MagicaBoneSpring);
            options.DynamicBoneSteps = (DynamicBoneSteps)Mathf.Clamp(EditorPrefs.GetInt(kPrefix + nameof(options.DynamicBoneSteps), (int)options.DynamicBoneSteps), 0, 1);
            options.DynamicBoneFps = EditorPrefs.GetFloat(kPrefix + nameof(options.DynamicBoneFps), options.DynamicBoneFps);
            options.JiggleStepRate = Mathf.Clamp(EditorPrefs.GetFloat(kPrefix + nameof(options.JiggleStepRate), options.JiggleStepRate), kMinStepRate, kMaxStepRate);
            options.MergeSameSettings = Read(nameof(options.MergeSameSettings), options.MergeSameSettings);
            options.MergedCurves = (MergedCurves)Mathf.Clamp(EditorPrefs.GetInt(kPrefix + nameof(options.MergedCurves), (int)options.MergedCurves), 0, 1);
            options.MagicaLocation = (MagicaLocation)Mathf.Clamp(EditorPrefs.GetInt(kPrefix + nameof(options.MagicaLocation), (int)options.MagicaLocation), 0, 1);
            return options;
        }

        private VisualElement BuildSettings()
        {
            var options = ReadOptions();
            var usual = new ConvertOptions();
            var page = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            page.AddToClassList("yk-page");

            page.Add(YanKUI.Block(YanKUI.Box("ypc-checks",
                Option(nameof(options.IncludeInactive), "Inactive Objects",
                    "Also list disabled objects and components. They stay disabled after converting",
                    options.IncludeInactive, Rescan),
                Option(nameof(options.ConvertColliders), "Colliders",
                    "Off: only the bones are converted, without collision",
                    options.ConvertColliders, Replan))));

            page.Add(YanKUI.Block(YanKUI.Box("ypc-checks",
                Option(nameof(options.FitLongChains), "Long Chain Correction",
                    "Changes the values along a chain so that it hangs and swings like before. Off: every bone gets the same conversion",
                    options.FitLongChains, Replan),
                Option(nameof(options.ExactFit), "Exact Fit",
                    "To and from Dynamic Bone, and to MagicaCloth2: simulates the chains to find values that swing closer to the original. Slower: up to about 20 seconds more for an avatar",
                    options.ExactFit, null),
                Option(nameof(options.AddEndBones), "End Bones",
                    "Adds an object at the end of a chain when the target needs one. Off: the last bone does not move",
                    options.AddEndBones, Replan),
                Option(nameof(options.ApproximateImmobile), "Movement Damping",
                    "Imitates Immobile and Stiffness with other settings when the target does not have them",
                    options.ApproximateImmobile, Replan),
                Option(nameof(options.MergeSameSettings), "Merge Same Settings",
                    "Puts chains with the same settings into one component when they swing the same in it. MagicaCloth2, Dynamic Bone and VRM 0.x. To merge others, select their rows in the list",
                    options.MergeSameSettings, Replan))));

            page.Add(YanKUI.Block(YanKUI.Box("ypc-checks",
                Option(nameof(options.PhysBoneInteraction), "Grabbing and Posing",
                    "PhysBone and YASP: turns on grabbing, posing and player collision when the original had none. JigglePhysics in Basis: grabbing only",
                    options.PhysBoneInteraction, Replan),
                Option(nameof(options.AnimatorParameters), "Animator Parameters",
                    "PhysBone and YASP: carries over the parameters a chain writes into the Animator (Parameter of PhysBone, Animator Output of YASP)",
                    options.AnimatorParameters, Replan),
                Option(nameof(options.AddWhatItNeeds), "Add What It Needs to Run",
                    "Adds what is missing: the JigglePhysics updater and MagicaCloth2 settings to the scene, a VRM instance to a VRM 1.0 avatar. The VRM instance also runs expressions and look-at",
                    options.AddWhatItNeeds, Replan),
                Option(nameof(options.MagicaBoneSpring), "BoneSpring",
                    "Uses BoneSpring for chains of up to two bones. The root bounces too",
                    options.MagicaBoneSpring, Replan))));

            page.Add(YanKUI.Block(
                StepsChoice(options.DynamicBoneSteps),
                Number(nameof(options.DynamicBoneFps), "Dynamic Bone FPS",
                    "The frame rate the Dynamic Bone values are made for",
                    options.DynamicBoneFps, usual.DynamicBoneFps),
                Number(nameof(options.JiggleStepRate), "JigglePhysics Rate",
                    "Physics steps per second in the project that will use the result (1 / Fixed Timestep)",
                    options.JiggleStepRate, usual.JiggleStepRate),
                LocationChoice(options.MagicaLocation),
                CurvesChoice(options.MergedCurves)));
            return page;
        }

        private static Toggle Option(string name, string text, string tip, bool value, Action changed) =>
            YanKUI.Check(L("ypc" + name, text), value, on =>
            {
                EditorPrefs.SetBool(kPrefix + name, on);
                changed?.Invoke();
            }, L("ypc" + name + "Tooltip", tip));

        /// <summary>The update mode of the Dynamic Bone components that are written, in the order of <see cref="DynamicBoneSteps"/>.</summary>
        private VisualElement StepsChoice(DynamicBoneSteps value)
        {
            const string name = nameof(ConvertOptions.DynamicBoneSteps);
            return Choice(name, "Dynamic Bone Update Mode",
                "How often Dynamic Bone steps. Default: every frame, smooth; at frame rates other than Dynamic Bone FPS it swings a little differently. Normal: Dynamic Bone FPS times a second; when the game runs at another frame rate it swings differently, and at higher ones clearly less",
                (int)value, (int)DynamicBoneSteps.EveryFrame, L("ypc" + name + "EveryFrame", "Default (every frame)"), L("ypc" + name + "FixedRate", "Normal (fixed rate)"));
        }

        /// <summary>Where the MagicaCloth2 components that are written go, in the order of <see cref="MagicaLocation"/>.</summary>
        private VisualElement LocationChoice(MagicaLocation value)
        {
            const string name = nameof(ConvertOptions.MagicaLocation);
            return Choice(name, "MagicaCloth2 Location",
                "The object that MagicaCloth2 is added to. Original Object: where the original component is. When it would swing differently there, it goes on an object above it, and the list says why. Avatar Root: all on the root. Some chains swing differently there, and the list says which",
                (int)value, (int)MagicaLocation.OriginalObject, L("ypc" + name + "OriginalObject", "Original Object"), L("ypc" + name + "AvatarRoot", "Avatar Root"));
        }

        /// <summary>The curves of a component that several sources go into, in the order of <see cref="MergedCurves"/>.</summary>
        private VisualElement CurvesChoice(MergedCurves value)
        {
            const string name = nameof(ConvertOptions.MergedCurves);
            return Choice(name, "Merged Curves",
                "The curves of a MagicaCloth2 component for several chains. Stepped: every chain keeps its own values. Smooth: easier to edit, but shorter chains get the values of the longest one and visibly swing differently",
                (int)value, (int)MergedCurves.Stepped, L("ypc" + name + "Stepped", "Stepped (same swing)"), L("ypc" + name + "Smooth", "Smooth (easier to edit)"));
        }

        private VisualElement Choice(string name, string text, string tip, int value, int usual, params string[] choices)
        {
            tip = L("ypc" + name + "Tooltip", tip);
            var field = new DropdownField(new List<string>(choices), value) { tooltip = tip };
            field.RegisterValueChangedCallback(_ =>
            {
                if (field.index == EditorPrefs.GetInt(kPrefix + name, usual)) return;
                EditorPrefs.SetInt(kPrefix + name, field.index);
                Replan();
            });
            var row = YanKUI.Row(L("ypc" + name, text), field);
            // Lined up with the numbers next to it.
            row.AddToClassList("ypc-number");
            row.Q<Label>(className: "yk-row__label").tooltip = tip;
            return row;
        }

        private YanKSlider Number(string name, string text, string tip, float value, float usual)
        {
            var slider = new YanKSlider(L("ypc" + name, text), kMinStepRate, kMaxStepRate, usual, 0);
            slider.AddToClassList("ypc-number");
            slider.Q<Label>(className: "yk-row__label").tooltip = L("ypc" + name + "Tooltip", tip);
            slider.Set(value);
            // The numbers are whole, and a drag is one change: planning at every step of it would hold it up.
            slider.Ended += () =>
            {
                float whole = Mathf.Round(slider.Value);
                slider.Set(whole);
                if (whole == EditorPrefs.GetFloat(kPrefix + name, usual)) return;
                EditorPrefs.SetFloat(kPrefix + name, whole);
                Replan();
            };
            slider.Cancelled += _ => slider.Set(EditorPrefs.GetFloat(kPrefix + name, usual));
            return slider;
        }
    }
}
