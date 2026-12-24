using System;
using UnityEditor;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Whose controls are in the Scene view. When several tools have some, only one of them draws and hears the mouse and the keys: the one that was opened
    /// last, or whose switch was pressed last. The others hide theirs and keep all they have; their switch shows off, and pressing it is the way back.
    /// </summary>
    /// <remarks>
    /// <para>An agreement between tools that know nothing of each other, so none has to be installed for another, and any tool can join. All there is to it are
    /// two values in <see cref="SessionState"/>, which lives through a reload of the scripts and ends with the Editor:</para>
    /// <para><c>SceneView.Controls</c>, a string: the names of the tools that have controls to show, one per line. The last one has the Scene view.</para>
    /// <para><c>SceneView.Controls.Drawn</c>, an int: that one adds 1 each time it has drawn.</para>
    /// <para>1. Your controls come: add your name at the end, unless it is there already, as after a reload. 2. The user presses your switch: move it to the
    /// end. 3. In <c>SceneView.duringSceneGui</c>, draw and use events only while the last name is yours. 4. Your controls go: take your name out. 5. The last
    /// one is another, but the number stayed the same in <see cref="Patience"/> of your repaints in a row: that tool is gone. Take its name out.</para>
    /// <para>Motion Master has the same class.</para>
    /// </remarks>
    internal sealed class SceneTurn
    {
        private const string Tools = "SceneView.Controls", Drawn = "SceneView.Controls.Drawn";
        private const int Patience = 3;

        public static readonly SceneTurn PoseEditor = new SceneTurn("Pose Editor");

        private readonly string _name;
        private bool _isIn;

        /// <summary>What <see cref="Watch"/> saw last, and how often it has been the same since.</summary>
        private (string Tools, int Drawn) _seen;
        private int _missed;

        /// <param name="name">As the user knows the tool. On one line.</param>
        public SceneTurn(string name) => _name = name;

        /// <summary>There are controls to show, but another tool has the Scene view.</summary>
        public bool Yields { get; private set; }

        /// <summary><see cref="Yields"/> is different.</summary>
        public event Action Changed;

        /// <summary>The controls are there now. That takes the Scene view, but after a reload everyone is where they were.</summary>
        public void Join()
        {
            _isIn = true;
            if (Array.IndexOf(Read().Split('\n'), _name) < 0) Take();
            else Look();
        }

        /// <summary>The user wants these controls.</summary>
        public void Take()
        {
            _isIn = true;
            string others = Without(_name);
            Write(others.Length == 0 ? _name : others + "\n" + _name);
        }

        /// <summary>The controls are gone: whoever had the Scene view before has it again.</summary>
        public void Leave()
        {
            if (!_isIn) return;
            _isIn = false;
            Write(Without(_name));
        }

        /// <summary>Asks whose it is. In each Layout of a Scene view: between that and the Repaint it stays the same.</summary>
        public void Look()
        {
            string tools = Read();
            if (_isIn && tools.Length == 0)
            {
                // Everyone else has gone, and one of them took this for gone too.
                Take();
                return;
            }
            bool yields = _isIn && !IsLast(tools);
            if (yields == Yields) return;
            Yields = yields;
            Changed?.Invoke();
        }

        /// <summary>After each Repaint in which the controls were drawn.</summary>
        public void Drew()
        {
            if (_isIn && !Yields) SessionState.SetInt(Drawn, SessionState.GetInt(Drawn, 0) + 1);
        }

        /// <summary>In each Repaint in which they weren't, because of another tool: one that no longer draws doesn't keep the Scene view.</summary>
        public void Watch()
        {
            var now = (Read(), SessionState.GetInt(Drawn, 0));
            if (now != _seen)
            {
                _seen = now;
                _missed = 0;
                return;
            }
            if (++_missed < Patience)
            {
                // It may be that nobody else has it drawn again.
                SceneView.RepaintAll();
                return;
            }
            _missed = 0;
            string tools = now.Item1;
            Write(tools.Substring(0, Math.Max(0, tools.LastIndexOf('\n'))));
        }

        private static string Read() => SessionState.GetString(Tools, string.Empty);

        private void Write(string tools)
        {
            SessionState.SetString(Tools, tools);
            Look();
            SceneView.RepaintAll();
        }

        private static string Without(string name) => string.Join("\n", Array.FindAll(Read().Split('\n'), one => one.Length > 0 && one != name));

        private bool IsLast(string tools) =>
            tools.EndsWith(_name, StringComparison.Ordinal) && (tools.Length == _name.Length || tools[tools.Length - _name.Length - 1] == '\n');
    }
}
