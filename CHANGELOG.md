# Changelog

## 2.2.0 - 2026-12-28
- Smart Package: with more than four sources, drag the bar below their list to show more of them at once; a double-click goes back to four
- Smart Package: the Remove buttons of sources and packages are now ✕
- Physics Converter: MagicaCloth2 components stay on the object of the original component; where they would swing differently there, they go on an object above it or the avatar root, and the list says why
- New: MagicaCloth2 Location in the settings of Physics Converter can put all of them on the avatar root
- New: Merge Same Settings in Physics Converter puts chains with the same settings into one MagicaCloth2, Dynamic Bone or VRM 0.x component when they swing the same in it (off by default)
- New: select rows in the list of Physics Converter and press Merge to put any chains into one component, with the settings of the row selected first; the list shows what changes, and Split takes them apart again
- Pose Editor: Edit no longer switches itself back on after Play Mode, an upload or a bake, when Unity starts, or when an avatar is selected; dragging a character in still switches it on
- Pose Editor: Edit goes off when another tool (Motion Master) takes the Scene view, and stays off until you press it
- Pose Editor: when several poses are sent to Idle Master, every character there can be chosen for each; choosing one that another pose goes to swaps the two
- Pose Editor: a clip of only some body parts or extra bones changes only those, and the clip field keeps its clip
- Pose Editor: Save asks first when it would replace another clip than the one the clip field shows
- Fixed: Physics Converter added a YPC End for every chain that ends at the same place on a bone, which made MagicaCloth2 swing differently; such chains now share one
- Fixed: Physics Converter stopped JigglePhysics chains that were converted earlier when a chain that ignores the bone above them was converted later
- Fixed: Physics Converter left JigglePhysics chains without their colliders when the chain above them was converted earlier
- Fixed: the Skeleton Display overlay drew the skeletons in the Scene view mirrored and in the wrong place, or not at all
- Fixed: Smart Package ticked every file again when a source was added or removed
- Fixed: Smart Package opened every closed folder again when a source was added or removed
- Fixed: Pose Editor made both frames of a two-frame animation the same when saving
- Fixed: Pose Editor lost the expression of a clip when a pose was keyed into it and then saved
- Fixed: Pose Editor wrote a whole pose into the expression clip of another character with Key
- Fixed: Pose Editor let the pose of one character replace another's with Key when both were at the same frame of the same clip
- Fixed: Pose Editor wrote the curves of an extra bone again after they were deleted
- Fixed: Pose Editor moved the avatar to the origin with clips that rotate the avatar's own object
- Fixed: Pose Editor listed the extra bones of the last character after an Undo that goes to another one, and could show errors
- Fixed: Pose Editor could show an error when an avatar was added while a bone was selected
- Fixed: Pose Editor closed without asking about unsaved changes that were left after a clip of only some body parts was loaded
- Fixed: Pose Editor could save a pose into the clip a character had before, when its clip was changed while a name was typed
- Fixed: Pose Editor could put two restored poses on the same avatar after a crash
- Fixed: Pose Editor backed up unsaved poses only after the next edit when Keep Unsaved Poses After a Crash was switched back on
- Fixed: Pose Editor could send a pose to the wrong character when the list in Idle Master changed while choosing
- Fixed: Pose Editor selected a whole closed group of extra bones when another one was added with Ctrl
- Fixed: Pose Editor showed the worn clothes with Show Only This on unworn ones of the same folder
- Fixed: Pose Editor's Paste Mirrored, Pin, Reset and Mirror shortcuts changed the last character while the empty page for a new one was open
- Fixed: Pose Editor deleted a Skeleton Display on a parent object when Show Skeleton in Game View was switched off; now it only disables it
- Fixed: Pose Editor did not tell characters with the same name apart in the menu for adding one; it now shows their parent object or scene as well
- Fixed: Pose Editor could not turn the spine by dragging on avatars without a Chest bone

## 2.1.4 - 2026-12-26
- Fixed: Physics Converter refused chains for JigglePhysics when their root is below a bone that another chain ignores, such as long hair tails; they now convert and move
- Fixed: the Update button showed up for the version that is already installed, after a local package had been updated in place

## 2.1.3 - 2026-12-26
- Fixed: 2.1.2 was missing on npm

## 2.1.2 - 2026-12-26
- New: can be installed and updated in Unity's Package Manager from npm, see Install in the README

## 2.1.1 - 2026-12-26
- Pose Editor: hides its handles while another tool (Motion Master) has the Scene view, pressing Edit brings them back
- Material Converter: an emission that is black or switched off keeps its texture and color, so animations and scripts can still light it
- Material Converter: cutout materials get Alpha to Coverage in Graphlit when the source shader has no setting for it
- Material Converter: in Graphlit the occlusion strength stays on its slider, and grayscale height maps stay without Create Textures
- Fixed: Material Converter changed an emission's Global Illumination from None to Baked in Graphlit
- Fixed: Material Converter made textures of at most 4096 with Max Size at 8192
- Fixed: Material Converter lit the switched-off emission of VRChat Standard Lite and Mochie Glass
- Fixed: Material Converter read every number and color as 0 when the source shader needs a pipeline that is not installed, such as MToon's URP shader without URP

## 2.1.0 - 2026-12-24
- Pose Editor: follows the Animation window and Timeline, writes keys there with Auto Key and Key
- Smart Package: exports from the Packages folder, imports over an installed package
- Fixed: using Timeline while Pose Editor was in Edit changed the scene for good
- Fixed: Pose Editor ignored Esc, copy and paste after a button in a message was pressed
- Fixed: errors on Undo after pressing Edit in Pose Editor while the Animation window previewed or recorded

## 2.0.1 - 2026-12-23
- New: Skeleton Display, shows an avatar's bones in the Game view and the Scene view
- Pose Editor: a setting shows the skeletons in the Game view
- Pose Editor: Frame Count and Anim Loop settings for new clips, now 1 frame without loop by default

## 2.0.0 - 2026-12-23
- New: Pose Editor, poses avatars in the Scene view, saves animation clips
- New: Physics Converter, converts bone physics and constraints between systems
- New: Material Converter, converts materials between shaders, replaces NonToon Converter
- All tools: new look, messages show in the window
- Material Editor: Shift-click ticks a range
- Blendshape Editor: one Undo per slider drag, Preview switch for imports
- Scene Controller: rename cameras, restore a removed lighting preset
- Smart Package: the export tree shows where each file ends up
- Fixed: Material Editor cloned the whole FBX for one material inside it
- Fixed: Blendshape Editor saved previewed values with the scene during an import
- Fixed: Scene Controller lost the scene's sky after a script reload

## 1.10.0 - 2026-11-24
- Smart Package: much faster import, smooth long lists
- Smart Package: clearer conflict types and error list
- Smart Package: Ask no longer asks about plain updates
- Fixed: Smart Package could not import files with very long paths
- Fixed: compile error on Unity 6.6

## 1.9.0 - 2026-11-16
- Blendshape Editor: finds the avatar root by itself
- Blendshape Editor, Material Editor: ask before closing with unsaved edits
- Fixed: Blendshape Editor sliders did not record keyframes
- Fixed: both editors lost the edited marks after Undo or script reloads

## 1.8.1 - 2026-11-03
- Fixed: Smart Package could not read some packages or showed them empty
- Fixed: Smart Package reported false errors when importing embedded packages

## 1.8.0 - 2026-07-18
- Smart Package: better GUID conflict detection and error handling
- Smart Package: removed the Destructive (Move) export mode
- NonToon Converter: closer MatCap tint and strength

## 1.7.2 to 1.7.5 - 2026-07-16
- NonToon Converter: bakes alpha masks, closer emission
- NonToon Converter: saves editable .scmask and .scgradients files
- NonToon Converter: clear messages for a wrong output folder

## 1.7.1 - 2026-07-14
- NonToon Converter: option to leave fur materials unconverted

## 1.7.0 - 2026-07-14
- All tools: a button shows when an update is available
- NonToon Converter: better detection of emission masks and MatCaps

## 1.6.1 - 2026-07-12
- Fixed: NonToon Converter mixed up Add and Multiply MatCaps

## 1.6.0 - 2026-07-12
- New: NonToon Converter, converts lilToon materials to NonToon

## 1.5.3 - 2026-06-28
- Fixed: Smart Package window showed errors after an import

## 1.5.2 - 2026-06-07
- Smart Package: option to export without dependencies
- Fixed: Smart Package import list showed wrong file icons

## 1.5.1 - 2026-06-07
- Fixed: Smart Package import list showed a wrong file count

## 1.5.0 - 2026-06-05
- Scene Controller: option to block other camera scripts
- Smart Package: faster import, clearer conflicts

## 1.4.1 - 2026-05-21
- Smart Package: better default name for exported packages

## 1.4.0 - 2026-05-21
- New: Smart Package, exports and imports .unitypackage files

## 1.3.1 - 2026-05-08
- Fixed: Scene Controller Free Fly camera had wrong default settings

## 1.3.0 - 2026-05-04
- Scene Controller: reflection probe, camera pan with the middle mouse button
- Scene Controller: post-processing profiles survive package updates
- Fixed: Material Editor also changed other rows with the same material

## 1.2.2 - 2026-04-26
- All tools: installing with VCC replaces the old Material Editor package

## 1.2.1 - 2026-04-26
- Scene Controller: custom cameras are saved in the scene
- Fixed: Scene Controller did not bring back missing built-in cameras

## 1.2.0 - 2026-04-25
- New: Scene Controller, sets up camera, lights and post-processing for previews

## 1.1.0 - 2026-04-22
- New: Blendshape Editor, edits, imports and exports blendshapes
- All tools: repository renamed from Yan-K Material Editor to Yan-K Avatar Toolbox

## 1.0.0 - 2026-04-11
- Material Editor: more consistent layout, tooltips and dialogs translated

## 0.4.2 - 2026-04-11
- Fixed: Material Editor showed changed rows in the wrong style

## 0.4.1 - 2026-04-10
- Fixed: Material Editor added a second suffix when cloning a clone

## 0.4.0 - 2026-04-10
- Material Editor: new layout with search, asks before batch changes

## 0.3.1 - 2026-04-10
- Material Editor: shows the total number of materials and textures

## 0.3.0 - 2026-04-07
- Material Editor: Texture Mode, lists and replaces textures

## 0.2.0 - 2026-04-06
- Material Editor: clone, reset and batch selection
- Material Editor: each material lists the renderers that use it

## 0.1.0 - 2024-11-27
- New: Material Editor, replaces the materials of an object in bulk
