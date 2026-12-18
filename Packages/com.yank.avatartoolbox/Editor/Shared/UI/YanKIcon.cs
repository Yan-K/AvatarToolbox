using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using YanK.PoseEditor;

namespace YanK
{
	/// <summary>
	/// A drawn icon in the colour of the text around it: one of the toolbox's own below, or one of Pose Editor's. Names that
	/// neither has draw nothing.
	/// </summary>
	public sealed class YanKIcon : VisualElement
	{
		private static readonly PosePath[] s_none = Array.Empty<PosePath>();

		/// <summary>Areas and lines, in a box of 1 with y down.</summary>
		private static readonly Dictionary<string, (PosePath[] areas, PosePath[] lines)> s_icons = new Dictionary<string, (PosePath[], PosePath[])>(StringComparer.Ordinal)
		{
			["close"] = (s_none, Paths("M.25 .25L.75 .75", "M.75 .25L.25 .75")),
			["minus"] = (s_none, Paths("M.1875 .5L.8125 .5")),
			["refresh"] = (s_none, Paths("A.5 .525 .3125 50 330", "M.8 .1625L.7875 .3875L.5625 .3625")),
			["folder"] = (s_none, Paths("M.1125 .7875L.1125 .2125L.4 .2125L.4875 .325L.8875 .325L.8875 .7875Z")),
			["trash"] = (s_none, Paths("M.175 .275L.825 .275", "M.3875 .275L.3875 .1375L.6125 .1375L.6125 .275", "M.25 .275L.3 .8625L.7 .8625L.75 .275")),
			["copy"] = (s_none, Paths("M.3625 .3625L.8625 .3625L.8625 .8625L.3625 .8625Z", "M.6375 .3625L.6375 .1375L.1375 .1375L.1375 .6375L.3625 .6375")),
			["swap"] = (s_none, Paths("M.15 .325L.825 .325", "M.65 .15L.825 .325L.65 .5", "M.85 .675L.175 .675", "M.35 .5L.175 .675L.35 .85")),
			["export"] = (s_none, Paths("M.125 .5875L.125 .8625L.875 .8625L.875 .5875", "M.5 .65L.5 .125", "M.2875 .3375L.5 .125L.7125 .3375")),
			["import"] = (s_none, Paths("M.125 .5875L.125 .8625L.875 .8625L.875 .5875", "M.5 .1125L.5 .6375", "M.2875 .425L.5 .6375L.7125 .425")),
			["options"] = (Paths("A.35 .25 .1 0 360", "A.65 .5 .1 0 360", "A.4 .75 .1 0 360"), Paths("M.125 .25L.875 .25", "M.125 .5L.875 .5", "M.125 .75L.875 .75")),
			["warning"] = (Paths("A.5 .7125 .05 0 360"), Paths("M.5 .15L.9 .8375L.1 .8375Z", "M.5 .4L.5 .575")),
			["info"] = (Paths("A.5 .3125 .0563 0 360"), Paths("A.5 .5 .375 0 360", "M.5 .475L.5 .7")),
			["material"] = (s_none, Paths("A.5 .5 .3625 0 360", "A.5 .5 .1875 180 270")),
			["texture"] = (Paths("A.675 .3625 .0688 0 360"), Paths("M.125 .1875L.875 .1875L.875 .8125L.125 .8125Z", "M.125 .7L.375 .45L.5625 .6375L.6875 .5125L.875 .7")),
			["package"] = (s_none, Paths("M.5 .1L.8625 .3L.8625 .7L.5 .9L.1375 .7L.1375 .3Z", "M.1375 .3L.5 .5L.8625 .3", "M.5 .5L.5 .9")),
			["layers"] = (s_none, Paths("M.5 .1375L.9 .3625L.5 .5875L.1 .3625Z", "M.1 .6L.5 .825L.9 .6")),
			["sun"] = (s_none, Paths("A.5 .5 .175 0 360", "M.5 .0875L.5 .175", "M.5 .825L.5 .9125", "M.0875 .5L.175 .5", "M.825 .5L.9125 .5", "M.2075 .2075L.27 .27", "M.73 .73L.7925 .7925", "M.2075 .7925L.27 .73", "M.73 .27L.7925 .2075")),
			["bulb"] = (s_none, Paths("A.5 .4 .2625 125 415", "M.35 .615L.35 .7L.65 .7L.65 .615", "M.4 .8625L.6 .8625")),
		};

		private readonly string _name;

		public YanKIcon(string name, float size = 13f)
		{
			_name = name;
			pickingMode = PickingMode.Ignore;
			AddToClassList("yk-icon");
			style.width = size;
			style.height = size;
			generateVisualContent += Draw;
		}

		private static PosePath[] Paths(params string[] data) => Array.ConvertAll(data, d => new PosePath(d));

		private void Draw(MeshGenerationContext context)
		{
			float size = Mathf.Min(contentRect.width, contentRect.height);
			if (!(size > 1f)) return;
			var painter = context.painter2D;
			Color color = resolvedStyle.color;
			if (s_icons.TryGetValue(_name, out var icon))
			{
				var frame = new PoseFrame(contentRect.center - Vector2.one * (size / 2f), size);
				foreach (var path in icon.areas) painter.FillPath(path, frame, color);
				foreach (var path in icon.lines) painter.StrokePath(path, frame, color, size * 0.088f);
			}
			else if (PoseShapes.Icons.ContainsKey(_name)) painter.Icon(_name, contentRect.center, size, color);
		}
	}
}
