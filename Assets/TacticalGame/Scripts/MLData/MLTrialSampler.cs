using System;
using System.IO;
using UnityEngine;

namespace TacticalGame
{
    /// <summary>One sampled start situation. -1 / -1.0 means missing (e.g. contact_distance with no contact).</summary>
    [Serializable]
    public class TrialSituation
    {
        public float health01;
        public int ammo, reserve;
        public float contact_distance;
        public bool sees_player, has_contact;
        public int alive_teammates;
        public string bot_skill, bot_goal, stratum, current_play, role;
        public float weight;
    }

    [Serializable]
    public class TrialSituationFile
    {
        public int version;
        public string[] missing_strata;
        public TrialSituation[] situations;
    }

    public static class MLTrialSampler
    {
        public static readonly string[] Difficulties = { "Easy", "Medium", "Hard" };

        public static TrialSituationFile Load(string path, out string error)
        {
            error = null;
            if (!File.Exists(path)) { error = "missing file: " + path; return null; }
            TrialSituationFile f;
            try { f = JsonUtility.FromJson<TrialSituationFile>(File.ReadAllText(path)); }
            catch (Exception e) { error = "bad json: " + e.Message; return null; }
            if (f == null || f.situations == null || f.situations.Length == 0) { error = "no situations in " + path; return null; }
            return f;
        }

        // Uniform on purpose: the list is already oversampled to the quotas; weight is only logged as sample_weight.
        public static TrialSituation Pick(TrialSituationFile f, int groupIndex, int baseSeed)
        {
            return f.situations[new System.Random(baseSeed + groupIndex).Next(f.situations.Length)];
        }

        public static string Difficulty(int groupIndex) { return Difficulties[groupIndex % Difficulties.Length]; }

        public static bool SameAvailability(bool[] a, bool[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
