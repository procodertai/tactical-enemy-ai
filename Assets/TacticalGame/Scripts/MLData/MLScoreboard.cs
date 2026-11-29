using System.Collections.Generic;
using UnityEngine;

namespace TacticalGame
{
    // SquadTacticsDemo only: damage the scripted intruder took (dealt), damage the guards took (taken), guard deaths and the swing,
    // measured from Health.Damaged/Died since the last scenario started. F8 toggles it; the comparison runner forces it on.
    public sealed class MLScoreboard : MonoBehaviour
    {
        public static bool ForceShow;
        public static readonly List<KeyValuePair<string, float>> Results = new List<KeyValuePair<string, float>>(); // (mode label, swing) of finished runs

        public float Dealt { get; private set; }
        public float Taken { get; private set; }
        public int Deaths { get; private set; }
        public float GuardMax { get; private set; }
        public float Swing => Dealt - Taken - Deaths * GuardMax;

        SquadDemoDirector director;
        IntruderScenario last = IntruderScenario.Idle;
        bool visible, hooked;
        GUIStyle style;

        void Awake() { director = GetComponent<SquadDemoDirector>(); }

        void Start()
        {
            var game = GameSession.Instance;
            if (director == null || game == null || game.player == null) { enabled = false; return; }
            game.player.health.Damaged += OnDealt; // scripted intruder is invulnerable but Damaged still fires
            foreach (var g in director.Guards)
            {
                var h = g.GetComponent<TargetDummy>().health;
                GuardMax = h.maximum;
                h.Damaged += OnTaken;
                h.Died += OnDied;
            }
            hooked = true;
        }

        void OnDestroy()
        {
            if (!hooked) return;
            var game = GameSession.Instance;
            if (game != null && game.player != null) game.player.health.Damaged -= OnDealt;
            foreach (var g in director.Guards)
            {
                if (g == null) continue;
                var h = g.GetComponent<TargetDummy>().health;
                h.Damaged -= OnTaken; h.Died -= OnDied;
            }
        }

        void OnDealt(float a) { Dealt += a; }
        void OnTaken(float a) { Taken += a; }
        void OnDied() { Deaths++; }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.F8)) visible = !visible;
            if (director.Intruder == null) return;
            var s = director.Intruder.Scenario;
            if (s != last) { last = s; if (s != IntruderScenario.Idle) { Dealt = Taken = 0f; Deaths = 0; } }
        }

        static string Mean(string mode)
        {
            double s = 0; int n = 0;
            foreach (var r in Results) if (r.Key == mode) { s += r.Value; n++; }
            return n == 0 ? "-" : (s / n).ToString("0.0") + " (n=" + n + ")";
        }

        void OnGUI()
        {
            var game = GameSession.Instance;
            if (!(visible || ForceShow) || Event.current.type != EventType.Repaint || game == null || game.State != RoundState.Playing) return;
            float k = Mathf.Max(.35f, Mathf.Min(Screen.width / 1440f, Screen.height / 900f));
            if (style == null) style = new GUIStyle(GUI.skin.label) { wordWrap = false, clipping = TextClipping.Clip };
            style.fontSize = Mathf.Max(1, Mathf.RoundToInt(14 * k));
            style.normal.textColor = Color.white;
            var box = new Rect(16 * k, 90 * k, 280 * k, 150 * k);
            GUI.color = new Color(.05f, .06f, .08f, .85f);
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = Color.white;
            string text = "AI SCOREBOARD (F8)\nMode: " + MLDataLogger.Mode + "   Scenario: " + last
                + "\nDealt " + Dealt.ToString("0") + "   Taken " + Taken.ToString("0") + "   Deaths " + Deaths
                + "\nSwing " + Swing.ToString("0")
                + "\nMean swing  Utility " + Mean("UtilityAI") + "\nExplore " + Mean("Explore") + "   ML " + Mean("ML") + "\nML(no action) " + Mean("ML(missing action)") + "  ML(no strat) " + Mean("ML(missing strategy)");
            GUI.Label(new Rect(box.x + 8 * k, box.y + 4 * k, box.width - 16 * k, box.height - 8 * k), text, style);
        }
    }
}
