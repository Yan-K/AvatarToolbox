using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>The Avatar part.</summary>
	public partial class SceneControllerEditor
	{
		private VisualElement[] BuildAvatar()
		{
			var offset = new VisualElement();
			offset.Add(Slide("Avatar Offset", L("scLeftRight", "Left / Right (X)"), -5f, 5f, 0f, () => sc.avatarOffset.x, v => sc.avatarOffset.x = v));
			offset.Add(Slide("Avatar Offset", L("scUpDown", "Up / Down (Y)"), -5f, 5f, 0f, () => sc.avatarOffset.y, v => sc.avatarOffset.y = v));
			offset.Add(Slide("Avatar Offset", L("scFrontBack", "Front / Back (Z)"), -5f, 5f, 0f, () => sc.avatarOffset.z, v => sc.avatarOffset.z = v));
			Follow(() => !sc.autoMoveEnabled, offset.SetEnabled);
			var reset = YanKUI.Button(null, L("scReset", "Reset Position"), () => Change("Reset Avatar Position", () => sc.ResetAvatarPosition()));
			reset.AddToClassList("ysc-spaced");
			Follow(IsMoved, reset.SetEnabled);

			var auto = TitleCheck("Toggle Auto Move", L("scAutoMove", "Auto Move"), () => sc.autoMoveEnabled, on =>
			{
				sc.autoMoveEnabled = on;
				if (!on) sc.avatarOffset = Vector3.zero;
			});
			// Not an EnumField: in 2022.3 it writes the names without spaces.
			var modes = Enum.GetNames(typeof(AutoMoveMode)).Select(ObjectNames.NicifyVariableName).ToList();
			var mode = new DropdownField(modes, 0);
			mode.AddToClassList("ysc-mode");
			mode.RegisterValueChangedCallback(e => Change("Change Auto Move Mode", () => sc.autoMoveMode = (AutoMoveMode)modes.IndexOf(e.newValue)));
			Follow(() => (int)sc.autoMoveMode, now => mode.SetValueWithoutNotify(modes[now]));

			var path = new VisualElement();
			path.Add(Slide("Auto Move Settings", L("scSpeed", "Speed"), 0f, 10f, 1f, () => sc.autoMoveSpeed, v => sc.autoMoveSpeed = v));
			path.Add(Slide("Auto Move Settings", L("scRadius", "Radius / Amplitude"), 0f, 5f, 0.5f, () => sc.autoMoveRadius, v => sc.autoMoveRadius = v));
			Follow(() => sc.autoMoveEnabled, path.SetEnabled);

			var position = YanKUI.Block(offset, reset);
			var move = YanKUI.Block(YanKUI.Box("yk-title", auto, YanKUI.Space(), mode), path);
			Follow(() => sc.avatarRoot != null, there =>
			{
				position.SetEnabled(there);
				move.SetEnabled(there);
			});
			return new[] { position, move };
		}

		/// <summary>Whether a reset would do anything: it also stops Auto Move and takes the camera's pan back.</summary>
		private bool IsMoved() =>
			sc.autoMoveEnabled || sc.avatarOffset != Vector3.zero || sc.cameraPivotOffset != Vector3.zero ||
			sc.avatarRoot != null && sc.avatarHomeCaptured && sc.avatarRoot.transform.position != sc.avatarHomePosition;
	}
}
