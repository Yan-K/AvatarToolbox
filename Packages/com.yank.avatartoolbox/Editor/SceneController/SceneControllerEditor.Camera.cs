using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>The Camera part, and the one with the input of Play Mode.</summary>
	public partial class SceneControllerEditor
	{
		/// <summary>The camera whose name is being typed.</summary>
		private GameObject _naming;
		/// <summary>The camera "Add New" just made: it goes again when its name is cancelled, and the one before is active again.</summary>
		private GameObject _pendingNewCamera;
		private string _previousActiveCameraName;
		/// <summary>The active custom camera itself. Undo makes the controller read its list again, so a deleted one is no longer in that.</summary>
		private GameObject _activeCamera;
		/// <summary>The active camera that was deleted in the Hierarchy: active again when undo brings it back.</summary>
		private GameObject _lostCamera;

		private VisualElement[] BuildInput()
		{
			var invert = new Toggle();
			invert.RegisterValueChangedCallback(e => Change("Invert Mouse Y", () => sc.invertMouseY = e.newValue));
			Follow(() => sc.invertMouseY, invert.SetValueWithoutNotify);
			return new[]
			{
				YanKUI.Block(
					Note(L("scInputHelp", "Hold Right-Click to look around. WASD / QE move the camera (Free-Fly, RMB held) or move the avatar (no RMB / Orbit). Hold Shift in Free-Fly for 2× speed. Scroll wheel zooms distance in Orbit.")),
					Slide("Movement Input Settings", L("scMouseSens", "Mouse Sensitivity"), 0.1f, 10f, 2f, () => sc.mouseSensitivity, v => sc.mouseSensitivity = v),
					Slide("Movement Input Settings", L("scMoveSpeed", "Move Speed"), 0.1f, 10f, 1f, () => sc.moveSpeed, v => sc.moveSpeed = v),
					Slide("Movement Input Settings", L("scVertSpeed", "Vertical Speed"), 0.1f, 10f, 1f, () => sc.verticalSpeed, v => sc.verticalSpeed = v),
					YanKUI.Row(L("scInvertMouseY", "Invert Mouse Y"), invert)),
			};
		}

		private VisualElement[] BuildCamera()
		{
			// ── Mode ──
			var mode = new YanKChoice(L("scOrbit", "Orbit"), L("scFreeFly", "Free Fly"), L("scCamOff", "Off"));
			mode.Picked += picked => SetCameraMode((CameraControlMode)picked);
			Follow(() => (int)sc.cameraMode, mode.Set);
			var others = Choose("Change External Camera Control", () => (int)sc.externalCameraControl, i => sc.externalCameraControl = (ExternalCameraControlMode)i,
				L("scExtCamAllow", "Allow"), L("scExtCamBlock", "Block"));
			var off = Note(L("scCamOffHint", "Off: Scene Controller will not read input or modify the camera transform.\nUse this when another tool should have full control of the camera."));

			// ── What Orbit looks at ──
			const int firstRow = 5;
			void Aim(int bone)
			{
				sc.boneTarget = (BoneTarget)bone;
				sc.cameraPivotOffset = Vector3.zero;
			}
			var bones = YanKUI.Box("ysc-bones");
			bones.Add(YanKUI.Text(L("scBoneTarget", "Bone to Inspect")));
			bones.Add(YanKUI.Line(Choose("Change Bone Target", () => (int)sc.boneTarget < firstRow ? (int)sc.boneTarget : -1, Aim, SceneControllerConstants.BoneRow1Labels)));
			bones.Add(YanKUI.Line(Choose("Change Bone Target", () => (int)sc.boneTarget >= firstRow ? (int)sc.boneTarget - firstRow : -1, i => Aim(i + firstRow), SceneControllerConstants.BoneRow2Labels)));
			Follow(() => sc.boneTargetOverride == null && sc.avatarRoot != null, bones.SetEnabled);

			void AimAt(Transform target)
			{
				sc.boneTargetOverride = target;
				sc.cameraPivotOffset = Vector3.zero;
			}
			var clear = YanKUI.Flat("close", () => Change("Change Bone Override", () => AimAt(null)), null, 11f);
			Follow(() => sc.boneTargetOverride != null, clear.SetEnabled);
			var custom = YanKUI.Row(L("scBoneOverride", "Custom Target (override)"), Hold("Change Bone Override", true, () => sc.boneTargetOverride, AimAt), clear);
			custom.AddToClassList("ysc-spaced");
			var aim = YanKUI.Block(bones, custom);

			var orbit = new VisualElement();
			orbit.Add(Slide("Camera Orbit", L("scDistance", "Distance"), 0.2f, 20f, 1.5f, () => sc.cameraDistance, v => sc.cameraDistance = v));
			orbit.Add(Slide("Camera Orbit", L("scYaw", "Yaw"), -180f, 180f, 0f, () => sc.cameraYaw, v => sc.cameraYaw = v, 1, "°"));
			orbit.Add(Slide("Camera Orbit", L("scPitch", "Pitch"), -89f, 89f, 0f, () => sc.cameraPitch, v => sc.cameraPitch = v, 1, "°"));
			var view = YanKUI.Block(Slide("Camera FOV", L("scFov", "Field of View"), 20f, 100f, 60f, () => sc.cameraFov, v => sc.cameraFov = v, 1, "°"), orbit);

			VisualElement cameras = null;
			While(() => sc.GetEffectiveCameraMode() == CameraControlMode.FreeFly, () => cameras = BuildCustomCameras());
			Follow(() => sc.GetEffectiveCameraMode(), now =>
			{
				YanKUI.Show(off, now == CameraControlMode.Off);
				YanKUI.Show(aim, now == CameraControlMode.Orbit);
				YanKUI.Show(view, now != CameraControlMode.Off);
				YanKUI.Show(orbit, now == CameraControlMode.Orbit);
				YanKUI.Show(cameras, now == CameraControlMode.FreeFly);
			});
			return new[]
			{
				YanKUI.Block(ChoiceRow(L("scCamMode", "Control Mode"), mode), ChoiceRow(L("scExtCamMode", "External Controllers"), others), off),
				aim, view, cameras,
			};
		}

		private void SetCameraMode(CameraControlMode newMode)
		{
			if (sc == null || newMode == sc.cameraMode) return;
			Change("Change Camera Mode", () =>
			{
				sc.cameraMode = newMode;
				if (newMode == CameraControlMode.Orbit)
				{
					sc.activeCustomCameraName = "";
					ApplyActiveCamera();
				}
				else if (newMode == CameraControlMode.FreeFly && string.IsNullOrEmpty(sc.activeCustomCameraName))
				{
					sc.activeCustomCameraName = SceneController.FreeFlyCamera;
					SyncFovFromActiveCustomCamera(sc.activeCustomCameraName);
					ApplyActiveCamera();
				}
				// Off: leave activeCustomCameraName as-is so the user can return to it later.
			});
		}

		// ── The scene's own cameras ──

		private VisualElement BuildCustomCameras()
		{
			var ping = YanKUI.Button(null, L("scPing", "Ping"), () => EditorGUIUtility.PingObject(ActiveCamera()));
			var rename = YanKUI.Button(null, L("scRename", "Rename"), () =>
			{
				_naming = ActiveCamera();
				Refresh();
			});
			var line = new ScenePresetLine(L("scActiveCam", "Active"),
				under => YanKSearchableDropdown.Show(under, SceneCameras().ConvertAll(e => new YanKSearchableDropdown.Item { label = e.name, payload = e.name }), name => PickCamera((string)name)),
				AddCamera, RemovableCameras, null, RemoveCameras, ping, rename);
			line.Saved += SaveCameraName;
			line.Cancelled += CancelCameraName;
			Follow(() => _naming != null ? _naming : null, camera =>
			{
				if (camera != null)
				{
					line.OpenName(camera.name);
					return;
				}
				// Maybe undone or deleted while its name was typed.
				_naming = _pendingNewCamera = null;
				line.CloseName();
			});
			// The scene's list is made anew with every change of the hierarchy.
			Follow(() => (list: sc.sceneCustomCameras, active: sc.activeCustomCameraName, naming: _naming != null), now =>
			{
				var active = ActiveCamera();
				// Also the default one, left over in a scene where an older version removed the active camera.
				line.Set(string.IsNullOrEmpty(now.active) ? L("scDefaultCam", "(Default Camera)") : now.active);
				line.Open.SetEnabled(!now.naming);
				ping.SetEnabled(active != null);
				rename.SetEnabled(!now.naming && IsOwn(active));
			});
			_shows.Add(line.RefreshRemovable);
			return YanKUI.Block(YanKUI.Title(L("scCustomCameras", "Custom Cameras")), line);
		}

		private List<CustomCameraEntry> SceneCameras() => sc.sceneCustomCameras.FindAll(e => e != null && e.gameObject != null && !string.IsNullOrEmpty(e.name));

		private GameObject ActiveCamera() =>
			string.IsNullOrEmpty(sc.activeCustomCameraName) ? sc.defaultCameraGo : SceneCameras().Find(e => e.name == sc.activeCustomCameraName)?.gameObject;

		/// <summary>Not a built-in one: those are found by their names, and put back when they are missing.</summary>
		private bool IsOwn(GameObject camera) => camera != null && camera != sc.defaultCameraGo && camera.name != SceneController.FreeFlyCamera;

		private List<SceneRemovable> RemovableCameras() =>
			SceneCameras().FindAll(e => IsOwn(e.gameObject)).ConvertAll(e => new SceneRemovable(e.gameObject, e.name));

		private void PickCamera(string name) => Change("Switch Active Camera", () =>
		{
			sc.activeCustomCameraName = name;
			SyncFovFromActiveCustomCamera(name);
			ApplyActiveCamera();
		});

		private void AddCamera()
		{
			if (sc == null) return;
			string newName = NextSceneCameraName("Camera");
			_previousActiveCameraName = sc.activeCustomCameraName;
			_naming = _pendingNewCamera = CreateAndActivateNewCamera(newName);
			EditorGUIUtility.PingObject(_pendingNewCamera);
			Refresh();
		}

		private void RemoveCamera(GameObject camera) => RemoveCameras(new List<object> { camera });

		/// <summary>All of them in one undo step.</summary>
		private bool RemoveCameras(List<object> picked)
		{
			var cameras = picked.Cast<GameObject>().Where(c => c != null).ToList();
			if (cameras.Count == 0) return true;
			Change("Remove Custom Camera", () =>
			{
				// While it is still there: the view goes back to the built-in camera with that one's own field of view.
				if (cameras.Exists(c => c.name == sc.activeCustomCameraName)) ActivateBuiltInCamera();
				foreach (var camera in cameras) Undo.DestroyObjectImmediate(camera);
				sc.RefreshSceneCustomCameras();
				ApplyActiveCamera();
			});
			return true;
		}

		/// <summary>In place of an active camera that is gone: Free Fly's own one in that mode, else the default one.</summary>
		private void ActivateBuiltInCamera()
		{
			bool free = sc.cameraMode == CameraControlMode.FreeFly && sc.sceneCustomCameras.Exists(e => e.name == SceneController.FreeFlyCamera);
			sc.activeCustomCameraName = free ? SceneController.FreeFlyCamera : "";
			SyncFovFromActiveCustomCamera(sc.activeCustomCameraName);
		}

		/// <summary>
		/// Reads the scene's cameras again. The active one may be gone from them, deleted in the Hierarchy, or be back.
		/// No undo step of its own: undoing that alone would only find the camera missing again.
		/// </summary>
		private void FindActiveCamera()
		{
			string active = sc.activeCustomCameraName;
			sc.RefreshSceneCustomCameras();
			if (!string.IsNullOrEmpty(active) && !sc.sceneCustomCameras.Exists(e => e.name == active))
			{
				_lostCamera = _activeCamera;
				ActivateBuiltInCamera();
				EditorUtility.SetDirty(sc);
			}
			// Also one that only has another name now.
			var back = sc.sceneCustomCameras.Find(e => e.gameObject == _lostCamera);
			if (back == null) return;
			_lostCamera = null;
			sc.activeCustomCameraName = back.name;
			SyncFovFromActiveCustomCamera(back.name);
			EditorUtility.SetDirty(sc);
		}

		private void EndNaming()
		{
			_naming = _pendingNewCamera = null;
			_previousActiveCameraName = null;
		}

		private void SaveCameraName(string newName)
		{
			var camera = _naming;
			EndNaming();
			if (camera == null || camera.name == newName)
			{
				Refresh();
				return;
			}
			string oldName = camera.name, uniqueName = newName;
			// Ensure the typed name is unique among existing scene cameras.
			var taken = new HashSet<string>();
			foreach (var e in sc.sceneCustomCameras)
				if (e != null && e.name != oldName && !string.IsNullOrEmpty(e.name)) taken.Add(e.name);
			for (int i = 1; taken.Contains(uniqueName); i++) uniqueName = newName + i;
			Change("Rename Camera", () =>
			{
				Undo.RecordObject(camera, "Rename Camera");
				camera.name = uniqueName;
				if (sc.activeCustomCameraName == oldName) sc.activeCustomCameraName = uniqueName;
				sc.RefreshSceneCustomCameras();
				ApplyActiveCamera();
			});
		}

		private void CancelCameraName()
		{
			var pending = _pendingNewCamera;
			_naming = _pendingNewCamera = null;
			if (pending == null)
			{
				Refresh();
				return;
			}
			Change("Add Custom Camera", () =>
			{
				sc.activeCustomCameraName = _previousActiveCameraName ?? "";
				Undo.DestroyObjectImmediate(pending);
				sc.RefreshSceneCustomCameras();
				ApplyActiveCamera();
			});
			_previousActiveCameraName = null;
		}

		/// <summary>Reads the FOV from a named scene camera and writes it into <see cref="SceneController.cameraFov"/> so the slider reflects the camera's actual value.</summary>
		private void SyncFovFromActiveCustomCamera(string cameraName)
		{
			var entry = sc.sceneCustomCameras?.Find(e => e != null && e.name == cameraName);
			if (entry?.gameObject == null) return;
			var cam = entry.gameObject.GetComponentInChildren<Camera>(true);
			if (cam != null) sc.cameraFov = cam.fieldOfView;
		}

		private void ApplyActiveCamera()
		{
			if (sc.defaultCameraGo != null)
				sc.defaultCameraGo.SetActive(string.IsNullOrEmpty(sc.activeCustomCameraName));

			_activeCamera = null;
			foreach (var entry in sc.sceneCustomCameras)
			{
				if (entry?.gameObject == null) continue;
				bool on = entry.name == sc.activeCustomCameraName;
				entry.gameObject.SetActive(on);
				if (on) _activeCamera = entry.gameObject;
			}
		}

		private string NextSceneCameraName(string baseName)
		{
			var taken = new HashSet<string>();
			foreach (var e in sc.sceneCustomCameras)
				if (e != null && !string.IsNullOrEmpty(e.name)) taken.Add(e.name);
			if (!taken.Contains(baseName)) return baseName;
			int i = 1;
			while (taken.Contains(baseName + i)) i++;
			return baseName + i;
		}

		private GameObject CreateAndActivateNewCamera(string name)
		{
			SceneControllerRig.EnsureCameraRig(sc);
			var go = new GameObject(name);
			Undo.RegisterCreatedObjectUndo(go, "Add Custom Camera");
			go.transform.SetParent(sc.cameraPivot, false);
			// Start at the default camera position so the view is immediately useful.
			if (sc.defaultCameraGo != null)
				go.transform.SetPositionAndRotation(
					sc.defaultCameraGo.transform.position,
					sc.defaultCameraGo.transform.rotation);
			var cam = go.AddComponent<Camera>();
			cam.fieldOfView = sc.cameraFov;
			if (sc.defaultCameraGo != null)
			{
				var src = sc.defaultCameraGo.GetComponent<Camera>();
				if (src != null)
				{
					cam.clearFlags      = src.clearFlags;
					cam.backgroundColor = src.backgroundColor;
					cam.nearClipPlane   = src.nearClipPlane;
					cam.farClipPlane    = src.farClipPlane;
					cam.cullingMask     = src.cullingMask;
				}
			}
			if (PostProcessingReflection.IsAvailable)
				PostProcessingReflection.EnsureLayer(go, 0);
			sc.RefreshSceneCustomCameras();
			Undo.RecordObject(sc, "Add Custom Camera");
			sc.activeCustomCameraName = name;
			EditorUtility.SetDirty(sc);
			ApplyActiveCamera();
			return go;
		}
	}
}
