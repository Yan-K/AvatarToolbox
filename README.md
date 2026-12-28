# Yan-K Avatar Toolbox

English | [繁體中文](README.zh-TW.md) | [日本語](README.ja.md) | [한국어](README.ko.md)

Unity editor tools for VRChat avatars.

| Tool | What it does |
|---|---|
| [Pose Editor](#pose-editor) | Pose avatars and save the poses as clips (new in 2.0) |
| [Material Converter](#material-converter) | Convert materials between shaders |
| [Physics Converter](#physics-converter) | Convert bone physics and constraints between systems (new in 2.0) |
| [Blendshape Editor](#blendshape-editor) | Edit, import and export blendshapes |
| [Material Editor](#material-editor) | Manage the materials and textures of an object in bulk |
| [Scene Controller](#scene-controller) | Set up the avatar, camera and lights for previews |
| [Smart Package](#smart-package) | Export and import `.unitypackage` files |

> [!NOTE]
> NonToon Converter has become [Material Converter](#material-converter) in 2.0. It now converts between many shaders in any direction, not only from lilToon to NonToon.

## Install

Works with Unity 2022.3 or newer. The VRChat SDK is not required.

- VCC / ALCOM: add the [VPM listing from Explosive Theorem Lab.](https://xtlcdn.github.io/vpm/), then add Yan-K Avatar Toolbox to your project
- Booth: get it from the [Booth page](https://yan-k.booth.pm/items/8191277)
- GitHub: download the `.unitypackage` from [Releases](https://github.com/Yan-K/AvatarToolbox/releases) and import it into Unity
- Package Manager: open `Edit` > `Project Settings` > `Package Manager`, add a scoped registry with the values below, then install Yan-K Avatar Toolbox from `My Registries` in the Package Manager

  ```text
  Name: Yan-K
  URL: https://registry.npmjs.org
  Scope: com.yank
  ```

- Git: with [Git](https://git-scm.com/) installed, open Unity's Package Manager, choose `+` > `Install package from git URL…` (`Add package from git URL…` in Unity 2022.3) and paste:

  ```text
  https://github.com/Yan-K/AvatarToolbox.git?path=/Packages/com.yank.avatartoolbox
  ```

All tools are in the `Tools/Yan-K` menu. They are available in English, 简体中文, 繁體中文, 日本語 and 한국어.

## Pose Editor

Pose humanoid avatars in the Scene view and save each pose as a still animation clip. New in 2.0.

<img src="docs/images/pose-editor.png" width="640" alt="Pose Editor window">

- Pose one or more characters with IK, FK or both, and pin hands and feet in place or to another character
- Body, Hands and Face have their own pages, where you pick joints on a drawn figure and hands
- Pose hair, skirts and tails too; nearby chains can follow the one you move
- Mirror a pose, or mix in parts from clips, other characters or a copied pose
- Open a clip in the Animation window or Timeline and pose it frame by frame: Auto Key writes keys for the parts you change, Key for the whole pose
- Save all or part of a pose, put it on the avatar with Apply to Scene, or send it straight to Idle Master, a separate tool for idle animations

## Material Converter

Convert materials from one shader to another, in any direction. Replaces NonToon Converter.

<img src="docs/images/material-converter.png" width="640" alt="Material Converter window">

- Add materials, objects, prefabs, folders, scenes or the whole project, including materials whose shader is missing
- Copy makes new materials; Replace changes the originals, with a backup in History to restore them from (on by default)
- Accurate stays close to the original look; Map Only carries over just the textures
- Each material shows what is lost or approximate, and which animations no longer match
- All Shaders… lets you pick any other shader: properties are matched by name, and you choose where the textures go

| Type | Supported shaders |
|---|---|
| Toon | lilToon and its variants, Poiyomi, NonToon, NiloToon, PotaToon, MToon, VRChat Toon, UnityChanToonShader, Unity Toon Shader |
| General | Built-in Standard, URP Lit, HDRP Lit, Unlit, Graphlit, Filamented, Mochie |

## Physics Converter

Convert bone physics and constraints from one system to another, in any direction. New in 2.0.

<img src="docs/images/physics-converter.png" width="640" alt="Physics Converter window">

- Before converting, see what is lost, what is approximate and which animations stop working; a report follows
- Choose what happens to the originals: Keep Disabled (default), Duplicate or Delete
- Prefab files are always converted to a new file, so the original file stays as it is
- Colliders are converted too
- Exact Fit simulates the chains to find matching values, to and from Dynamic Bone and to MagicaCloth2 (on by default)
- For MagicaCloth2, Dynamic Bone and VRM 0.x, put several chains into one component: Merge Same Settings does it where they swing the same, or select rows in the list and press Merge

| Type | Supported systems |
|---|---|
| Physics | PhysBone, Dynamic Bone, SpringBone (VRM 1.0), SpringBone (VRM 0.x), MagicaCloth2, ImitatedPhysics, JigglePhysics, YASP |
| Constraints | Unity Constraints, VRChat Constraints, ImitatedPhysics Constraints, YASP Constraints |

## Blendshape Editor

Edit many blendshapes at once, and export or import them as animation clips.

<img src="docs/images/blendshape-editor.png" width="420" alt="Blendshape Editor window">

- Separator rows such as `===Eye===` become groups, and you can search by name
- One slider sets all ticked blendshapes; a whole drag is a single Undo step
- Export All, Non-Zero, Modified or Custom blendshapes to an `.anim` file
- Preview a clip before importing it; Remap matches names this avatar does not have, by hand or automatically
- While the Animation window or Timeline is recording, your changes become keys

## Material Editor

See and change all materials and textures used by an object.

<img src="docs/images/material-editor.png" width="420" alt="Material Editor window">

- Material Mode and Texture Mode list everything under a root object; a single material works too
- Search materials by name or shader, and textures by name or property
- Clone, Replace or Reset all ticked rows at once; it asks first and shows how many
- Inspect lists only the textures of the materials you choose
- Changed rows are marked, and closing with unsaved edits asks whether to save or revert them

## Scene Controller

Set up the avatar, camera, lights and post-processing for previews.

<img src="docs/images/scene-controller.png" width="420" alt="Scene Controller window">

- Orbit and Free Fly cameras, controlled with the mouse and WASD/QE in Play Mode
- Save your own cameras in the scene; they follow the avatar
- Change the skybox, fog and floor, and light the avatar with a directional light, five rotating point lights and a reflection probe
- Switch between post-processing profiles; if Unity's Post Processing package is missing, the window has a button to install it
- Move the avatar with sliders, or let Auto Move do it

## Smart Package

Export and import `.unitypackage` files, and see conflicts before anything is imported.

<img src="docs/images/smart-package.png" width="640" alt="Smart Package window">

- Export assets together with the files they depend on; missing ones are counted
- Export packages from the Packages folder too; they go into the Packages folder of the project that imports them
- Keep Structure, Auto Organize or Single Folder decides where the exported files go, and the tree shows the result
- Search, sort and filter by type, or exclude files by extension or name (regex)
- Import several packages at once and choose single files from them
- Every file is marked New, Identical, Update, GUID Conflict, Path Taken or Blocked; for conflicts, choose Overwrite, Skip or Ask

## Changelog, license and credits

- [Changelog](CHANGELOG.md)
- [MIT License](LICENSE)
- Made by [Yan-K](https://github.com/Yan-K)
- VPM listing by Vistanz ([@JLChnToZ](https://github.com/JLChnToZ))
