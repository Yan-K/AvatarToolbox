using System.Linq;
using UnityEngine;

namespace YanK
{
	public partial class BlendshapeEditorTool
	{
		/// <summary>
		/// Opens the window for an avatar, on its visible mesh with the most blendshapes. The target stays when it is a mesh of that
		/// avatar already, or has edits that aren't saved: while an animation preview runs nobody would be asked about those.
		/// </summary>
		public static void ShowWindow(GameObject avatar)
		{
			ShowWindow();
			var window = GetWindow<BlendshapeEditorTool>();
			var target = window.targetRenderer;
			if (avatar == null || target != null && (target.transform.IsChildOf(avatar.transform)
				|| window.slots.Any(s => !s.isSeparator && IsModified(s, window.CommittedWeight(s))))) return;
			var renderer = avatar.GetComponentsInChildren<SkinnedMeshRenderer>()
				.Where(r => r.enabled && r.sharedMesh != null && r.sharedMesh.blendShapeCount > 0)
				.OrderByDescending(r => r.sharedMesh.blendShapeCount).FirstOrDefault();
			if (renderer == null) return;
			window.avatarRoot = window.autoAssignRoot ? FindAvatarRoot(renderer.transform) : avatar;
			window.SetTargetRenderer(renderer);
			window.Repaint();
		}
	}
}
