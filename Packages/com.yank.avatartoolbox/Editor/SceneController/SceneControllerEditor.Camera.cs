using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>The Camera page, with the input of Play Mode.</summary>
	public partial class SceneControllerEditor
	{
		private sealed class CameraRow
		{
			public GameObject Camera;
			public string Name;
			public Button Pick;
		}

		/// <summary>The camera whose name is being typed.</summary>
		private GameObject _naming;
		/// <summary>The camera "plus" just made: it goes again when its name is cancelled, and the one before is active again.</summary>
		private GameObject _pendingNewCamera;
		private string _previousActiveCameraName;
		/// <summary>The active custom camera itself. Undo makes the controller read its list again, so a deleted one is no longer in that.</summary>
		private GameObject _activeCamera;
		/// <summary>The active camera that was deleted in the Hierarchy: active again when undo brings it back.</summary>
		private GameObject _lostCamera;

		[NonSerialized] private VisualElement _cameraList;
		[NonSerialized] private List<CameraRow> _cameraRows;
		[NonSerialized] private GameObject _namingShown;
		[NonSerialized] private SceneNameLine _nameLine;

		private VisualElement BuildCamera()
		{
			// ── Mode ──
			var mode = new YanKChoice(L("scOrbit", "Orbit"), L("scFreeFly", "Free Fly"), L("scCamOff", "Off"));
			mode.At((int)CameraControlMode.Off).tooltip = L("scCamOffHint", "Off: Scene Controller will not read input or modify the camera transform.\nUse this when another tool should have full control of the camera.");
			mode.Picked += picked => SetCameraMode((CameraControlMode)picked);
			Follow(() => (int)sc.cameraMode, mode.Set);
			var others = Choose("Change External Camera Control", () => (int)sc.externalCameraControl, i => sc.externalCameraControl = (ExternalCameraControlMode)i,
				L("scExtCamAllow", "Allow"), L("scExtCamBlock", "Block"));

			// ── What Orbit looks at ──
			const int firstRow = 5;
			void Aim(int bone)
			{
				sc.boneTarget = (BoneTarget)bone;
				sc.cameraPivotOffset = Vector3.zero;
			}
			var bones = new VisualElement();
			bones.Add(YanKUI.Line(Choose("Change Bone Target", () => (int)sc.boneTarget < firstRow ? (int)sc.boneTarget : -1, Aim, SceneControllerConstants.BoneRow1Labels)));
			bones.Add(YanKUI.Line(Choose("Change Bone Target", () => (int)sc.boneTarget >= firstRow ? (int)sc.boneTarget - firstRow : -1, i => Aim(i + firstRow), SceneControllerConstants.BoneRow2Labels)));
			Follow(() => sc.boneTargetOverride == null && sc.avatarRoot != null, bones.SetEnabled);

			void AimAt(Transform target)
			{
				sc.boneTargetOverride = target;
				sc.cameraPivotOffset = Vector3.zero;
			}
			var custom = Hold("Change Bone Override", L("scBoneOverride", "Custom Target"), true, () => sc.boneTargetOverride, AimAt);
			var clear = YanKUI.Flat("close", () => Change("Change Bone Override", () => AimAt(null)), L("scRemove", "Remove"), 11f);
			Follow(() => sc.boneTargetOverride != null, clear.SetEnabled);

			var aim = new VisualElement();
			aim.Add(bones);
			aim.Add(YanKUI.Line(custom, clear));
			aim.AddToClassList("ysc-above");
			var orbit = new VisualElement();
			orbit.Add(Slide("Camera Orbit", L("scDistance", "Distance"), 0.2f, 20f, 1.5f, () => sc.cameraDistance, v => sc.cameraDistance = v));
			orbit.Add(Slide("Camera Orbit", L("scYaw", "Yaw"), -180f, 180f, 0f, () => sc.cameraYaw, v => sc.cameraYaw = v, 1, "°"));
			orbit.Add(Slide("Camera Orbit", L("scPitch", "Pitch"), -89f, 89f, 0f, () => sc.cameraPitch, v => sc.cameraPitch = v, 1, "°"));
			var fov = Slide("Camera FOV", L("scFov", "Field of View"), 20f, 100f, 60f, () => sc.cameraFov, v => sc.cameraFov = v, 1, "°");

			// ── Free Fly's cameras ──
			var add = YanKUI.Flat("plus", AddCamera, L("scAddNewPreset", "Add New"));
			Follow(() => _naming == null, add.SetEnabled);
			_cameraRows = new List<CameraRow>();
			_namingShown = null;
			_nameLine = null;
			_cameraList = new VisualElement();
			// No row stands for it: it can't be picked, only left over in a scene where an older version removed the active camera.
			var standard = YanKUI.Button("camera", L("scDefaultCam", "(Default Camera)"), null);
			standard.AddToClassList("ysc-wide");
			standard.pickingMode = PickingMode.Ignore;
			standard.focusable = false;
			YanKUI.SetOn(standard, true);
			var standardLine = YanKUI.Line(standard, YanKUI.Flat("target", () => EditorGUIUtility.PingObject(sc.defaultCameraGo), L("scPing", "Ping")));
			Follow(() => string.IsNullOrEmpty(sc.activeCustomCameraName), on => YanKUI.Show(standardLine, on));
			Follow(() => (sc.sceneCustomCameras, sc.activeCustomCameraName, _naming != null ? _naming : null), _ => ShowCameras());

			var view = YanKUI.Block(aim, fov, orbit);
			var cameras = YanKUI.Block(YanKUI.Title(L("scCustomCameras", "Custom Cameras"), add), standardLine, _cameraList);
			Follow(() => sc.GetEffectiveCameraMode(), now =>
			{
				YanKUI.Show(view, now != CameraControlMode.Off);
				YanKUI.Show(aim, now == CameraControlMode.Orbit);
				YanKUI.Show(orbit, now == CameraControlMode.Orbit);
				YanKUI.Show(cameras, now == CameraControlMode.FreeFly);
			});
			return Scroll(YanKUI.Block(YanKUI.Line(mode), ChoiceRow(L("scExtCamMode", "External Controllers"), others)), view, cameras, BuildInput());
		}

		private VisualElement BuildInput()
		{
			var title = YanKUI.Title(L("scInputSection", "Play Mode Input"), new YanKIcon("info"));
			title.tooltip = L("scInputHelp", "Hold Right-Click to look around. WASD / QE move the camera (Free-Fly, RMB held) or move the avatar (no RMB / Orbit). Hold Shift in Free-Fly for 2× speed. Scroll wheel zooms distance in Orbit.");
			var invert = new Toggle();
			invert.RegisterValueChangedCallback(e => Change("Invert Mouse Y", () => sc.invertMouseY = e.newValue));
			Follow(() => sc.invertMouseY, invert.SetValueWithoutNotify);
			return YanKUI.Block(title,
				Slide("Movement Input Settings", L("scMouseSens", "Mouse Sensitivity"), 0.1f, 10f, 2f, () => sc.mouseSensitivity, v => sc.mouseSensitivity = v),
				Slide("Movement Input Settings", L("scMoveSpeed", "Move Speed"), 0.1f, 10f, 1f, () => sc.moveSpeed, v => sc.moveSpeed = v),
				Slide("Movement Input Settings", L("scVertSpeed", "Vertical Speed"), 0.1f, 10f, 1f, () => sc.verticalSpeed, v => sc.verticalSpeed = v),
				YanKUI.Row(L("scInvertMouseY", "Invert Mouse Y"), invert));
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

		// ── The list of cameras ──

		/// <summary>The scene's list is made anew with every change of the hierarchy; the rows only when it is another one.</summary>
		private void ShowCameras()
		{
			var cameras = sc.sceneCustomCameras.FindAll(e => e != null && e.gameObject != null && !string.IsNullOrEmpty(e.name));
			// Undone or deleted while its name was typed.
			if (_naming == null) _naming = _pendingNewCamera = null;

			bool same = ReferenceEquals(_naming, _namingShown) && cameras.Count == _cameraRows.Count;
			for (int i = 0; same && i < cameras.Count; i++)
				same = _cameraRows[i].Camera == cameras[i].gameObject && _cameraRows[i].Name == cameras[i].name;
			if (!same)
			{
				// Half typed, if it is still for the same camera.
				string typed = _nameLine != null && ReferenceEquals(_naming, _namingShown) ? _nameLine.Text : null;
				_namingShown = _naming;
				_nameLine = null;
				_cameraRows.Clear();
				_cameraList.Clear();
				foreach (var entry in cameras) AddCameraRow(entry, typed);
			}
			foreach (var row in _cameraRows)
				if (row.Pick != null) YanKUI.SetOn(row.Pick, row.Name == sc.activeCustomCameraName);
		}

		private void AddCameraRow(CustomCameraEntry entry, string typed)
		{
			var camera = entry.gameObject;
			string name = entry.name;
			var row = new CameraRow { Camera = camera, Name = name };
			_cameraRows.Add(row);
			if (_naming != null && camera == _naming)
			{
				_nameLine = new SceneNameLine();
				_nameLine.Saved += SaveCameraName;
				_nameLine.Cancelled += CancelCameraName;
				_cameraList.Add(_nameLine);
				_nameLine.Open(typed ?? name);
				return;
			}
			row.Pick = YanKUI.Button("camera", name, () => PickCamera(name), name);
			row.Pick.AddToClassList("ysc-wide");
			var rename = YanKUI.Flat(null, () =>
			{
				_naming = camera;
				Refresh();
			}, L("scRename", "Rename"));
			rename.Add(new ScenePencil());
			var remove = YanKUI.Flat("trash", () => RemoveCamera(camera), L("scRemove", "Remove"));
			// Built in: it is found by its name, and put back when it is missing.
			bool own = name != SceneController.FreeFlyCamera;
			rename.SetEnabled(own);
			remove.SetEnabled(own);
			var line = YanKUI.Line(row.Pick, YanKUI.Flat("target", () => EditorGUIUtility.PingObject(camera), L("scPing", "Ping")), rename, remove);
			line.SetEnabled(_naming == null);
			_cameraList.Add(line);
		}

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

		private void RemoveCamera(GameObject camera)
		{
			if (camera == null) return;
			Change("Remove Custom Camera", () =>
			{
				if (sc.activeCustomCameraName == camera.name) ActivateBuiltInCamera();
				Undo.DestroyObjectImmediate(camera);
				sc.RefreshSceneCustomCameras();
				ApplyActiveCamera();
			});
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
