using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;

namespace FNPlugin.Propulsion
{
    /// <summary>
    /// Э4 (todo/eng-tz.md; rule ДП9 r4, the hole «engines eternal on warp»): an engine that thrusts while its vessel
    /// is on rails wears its Kerbalism failure node as it does in flight. Kerbalism's EngineFailures (KerbalismEngineFailures)
    /// counts burn time only where it is not on a rails warp above 1× (KEF RunningCheck): there it resets its last check and
    /// adds nothing, so a KSPI engine thrusting through a long warp never aged. The three places where KSPI thrusts on rails
    /// (ModuleEnginesWarp, ElectricEngineControllerFX, InterstellarEngineController) call <see cref="Add"/> after a step of
    /// thrust; it counts exactly where KEF does not — a rails warp above 1× — so the two never count the same seconds (a vessel
    /// packed at 1×, near the active one or in the first frames after a load, is KEF's).
    /// Found by name (no reference to the KEF assembly): without it, or without a member, nothing is done and one line goes to
    /// KSP.log. Counted only with engine failures on in the difficulty settings and a rated burn time above 1 s (as KEF).
    /// A failure point not drawn yet (≤ 0: KEF draws it only at its second check of a running engine off rails — so not when
    /// the warp began within half a second of ignition or of a load, nor after a maintenance) is drawn here by KEF's own
    /// formula, so no rails burn goes without a limit. When the time passes the failure point, the warp stops and the node
    /// breaks (enforced, like KEF's material fatigue); KEF's 20 % explosion is not rolled on rails — a leniency of the rule.
    /// Ignitions are not counted on rails. Kerbalism's reliability panel of the vessel is refreshed as KEF does, at most twice
    /// a real second.
    /// An engine that keeps a scoop's orbit (Refinery/ScoopOrbitKeeping) works while it is shut down: <see cref="AddKeeping"/> counts its hours at
    /// any warp — KEF never counts a shut engine —, <see cref="AddToSnapshot"/> those of an unloaded vessel (Background/ScoopConsumer).
    /// </summary>
    public static class RailsWear
    {
        const string ModuleName = "EngineFailures";
        /// <summary>KEF's failure point: rated × (0.4 + (1 − r^8)) / chance, × QualityScale for a quality engine (KEF.cs RunningCheck).</summary>
        const double FloorShare = 0.4;
        const int Exponent = 8;
        const float PanelRefreshSeconds = 0.5f;

        static bool looked, ready;
        static Type kefType;
        static FieldInfo operationDuration, failDuration, enforceBreakdown, broken, ratedDuration, explode, quality;
        static MethodInfo breakMethod;
        static PropertyInfo prefInstance;
        static FieldInfo prefEnabled, prefChance, qualityScale;
        static MethodInfo kerbalismData, resetStatus;
        static float panelResetAt = -100;
        static readonly System.Random random = new System.Random();
        static readonly HashSet<string> warned = new HashSet<string>();

        static Type FindType(string name)
        {
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                var t = a.assembly.GetType(name, false);
                if (t != null) return t;
            }
            return null;
        }

        static void Look()
        {
            if (looked) return;
            looked = true;
            try
            {
                kefType = FindType("KERBALISM.EngineFailures.EngineFailures");
                if (kefType == null)
                {
                    Debug.Log("[KSPI]: Э4 rails wear: Kerbalism EngineFailures not found — engines do not wear on rails");
                    return;
                }
                const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                operationDuration = kefType.GetField("operation_duration", all);
                failDuration = kefType.GetField("fail_duration", all);
                enforceBreakdown = kefType.GetField("enforce_breakdown", all);
                broken = kefType.GetField("broken", all);
                ratedDuration = kefType.GetField("rated_operation_duration", all);
                explode = kefType.GetField("explode", all);
                quality = kefType.GetField("quality", all);
                breakMethod = kefType.GetMethod("Break", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                var prefType = kefType.Assembly.GetType("KERBALISM.EngineFailures.PreferencesEngineFailures", false);
                prefInstance = prefType?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public);
                prefEnabled = prefType?.GetField("engineFailures", BindingFlags.Instance | BindingFlags.Public);
                prefChance = prefType?.GetField("engineOperationFailureChance", BindingFlags.Instance | BindingFlags.Public);
                qualityScale = FindType("KERBALISM.Settings")?.GetField("QualityScale", BindingFlags.Static | BindingFlags.Public);
                kerbalismData = FindType("KERBALISM.DB")?.GetMethod("KerbalismData", BindingFlags.Static | BindingFlags.Public, null,
                    new[] { typeof(Vessel) }, null);
                resetStatus = kerbalismData?.ReturnType.GetMethod("ResetReliabilityStatus", BindingFlags.Instance | BindingFlags.Public,
                    null, Type.EmptyTypes, null);
                var missing = new List<string>();
                if (operationDuration == null) missing.Add("operation_duration");
                if (failDuration == null) missing.Add("fail_duration");
                if (enforceBreakdown == null) missing.Add("enforce_breakdown");
                if (broken == null) missing.Add("broken");
                if (ratedDuration == null) missing.Add("rated_operation_duration");
                if (breakMethod == null) missing.Add("Break()");
                if (prefInstance == null || prefEnabled == null) missing.Add("PreferencesEngineFailures.Instance.engineFailures");
                if (missing.Count > 0)
                {
                    Debug.LogWarning("[KSPI]: Э4 rails wear: Kerbalism EngineFailures without " + string.Join(", ", missing.ToArray()) +
                                     " — engines do not wear on rails");
                    return;
                }
                if (explode == null)
                    Debug.LogWarning("[KSPI]: Э4 rails wear: EngineFailures.explode not found — a breakdown on rails may explode as in KEF");
                if (quality == null || prefChance == null || qualityScale == null)
                    Debug.LogWarning("[KSPI]: Э4 rails wear: no quality, failure chance or QualityScale — a failure point not drawn " +
                                     "yet is left for KEF to draw off rails");
                if (resetStatus == null)
                    Debug.LogWarning("[KSPI]: Э4 rails wear: no Kerbalism DB.KerbalismData / ResetReliabilityStatus — the vessel's " +
                                     "reliability panel shows the wear only after the warp");
                ready = true;
            }
            catch (Exception e)
            {
                Debug.LogError("[KSPI]: Э4 rails wear: looking for Kerbalism EngineFailures failed — engines do not wear on rails: " + e);
            }
        }

        /// <summary>The engine of <paramref name="part"/> thrust for <paramref name="seconds"/> of game time on rails.</summary>
        public static void Add(Part part, double seconds)
        {
            if (part == null || !(seconds > 0)) return;
            // KEF counts everywhere but a rails warp above 1× (KEF.cs RunningCheck): count only there, never both.
            if (TimeWarp.WarpMode != TimeWarp.Modes.HIGH || TimeWarp.CurrentRate <= 1f) return;
            AddKeeping(part, seconds);
        }

        /// <summary>Whether engine failures are counted in this game (null — no, else KEF's settings).</summary>
        static object Counting()
        {
            Look();
            if (!ready) return null;
            var pref = prefInstance.GetValue(null, null);
            return pref != null && prefEnabled.GetValue(pref) is bool on && on ? pref : null;
        }

        /// <summary>The hours of an engine at any warp: it thrusts on rails (<see cref="Add"/>) or keeps an orbit shut down.</summary>
        public static void AddKeeping(Part part, double seconds)
        {
            if (part == null || !(seconds > 0)) return;
            try
            {
                var pref = Counting();
                if (pref == null) return;
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    var m = part.Modules[i];
                    if (m == null || m.moduleName != ModuleName || !kefType.IsInstanceOfType(m)) continue;
                    if ((bool)broken.GetValue(m) || (bool)enforceBreakdown.GetValue(m)) continue;
                    double rated = (double)ratedDuration.GetValue(m);
                    if (!(rated > 1)) continue;
                    double burnt = (double)operationDuration.GetValue(m) + seconds;
                    operationDuration.SetValue(m, burnt);
                    double fail = (double)failDuration.GetValue(m);
                    if (fail <= 0)
                    {
                        fail = DrawFailurePoint(m, rated, pref);
                        if (fail > 0) failDuration.SetValue(m, fail);
                    }
                    RefreshPanel(part.vessel);
                    if (fail > 0 && fail < burnt)
                    {
                        TimeWarp.SetRate(0, true);
                        enforceBreakdown.SetValue(m, true);
                        explode?.SetValue(m, false);
                        Debug.Log("[KSPI]: Э4 rails wear: " + part.partInfo?.name + " of " + part.vessel?.vesselName + ": burn time " +
                                  burnt.ToString("F0") + " s (with the warp and the keeping of an orbit) past its failure point " + fail.ToString("F0") + " s — broken");
                        breakMethod.Invoke(m, null);
                    }
                }
            }
            catch (Exception e)
            {
                Warn(part.partInfo?.name, e);
            }
        }

        /// <summary>What is left of an engine: the hours it has worked, its failure point (0 — not drawn yet) and its rated hours, s; broken or not.</summary>
        public struct Life
        {
            public double Worked, FailsAt, Rated;
            public bool Broken;
        }

        /// <summary>Null — the engine has no failures here (no KEF, switched off in the difficulty settings, no limit).</summary>
        public static Life? LifeOf(Part part)
        {
            if (part == null) return null;
            try
            {
                if (Counting() == null) return null;
                foreach (var m in part.Modules)
                {
                    if (m == null || m.moduleName != ModuleName || !kefType.IsInstanceOfType(m)) continue;
                    double rated = (double)ratedDuration.GetValue(m);
                    if (!(rated > 1)) continue;
                    return new Life
                    {
                        Worked = (double)operationDuration.GetValue(m), FailsAt = (double)failDuration.GetValue(m), Rated = rated,
                        Broken = (bool)broken.GetValue(m) || (bool)enforceBreakdown.GetValue(m)
                    };
                }
            }
            catch (Exception e)
            {
                Warn(part.partInfo?.name, e);
            }
            return null;
        }

        /// <summary>
        /// The same hours for an engine of an unloaded vessel: into the EngineFailures node of its snapshot. Past the failure point the node is broken as KEF breaks it
        /// (broken, enforce_breakdown: its OnStart shuts the engine). Null — no failures here; else the engine's life after it.
        /// </summary>
        public static Life? AddToSnapshot(ProtoPartSnapshot part, double seconds)
        {
            var name = part?.partInfo?.name;
            try
            {
                var pref = Counting();
                if (pref == null || part.partInfo?.partPrefab == null) return null;
                PartModule prefab = null;
                foreach (var m in part.partInfo.partPrefab.Modules)
                    if (m != null && m.moduleName == ModuleName && kefType.IsInstanceOfType(m)) { prefab = m; break; }
                var node = part.modules.Find(m => m.moduleName == ModuleName)?.moduleValues;
                if (prefab == null || node == null) return null;
                double rated = (double)ratedDuration.GetValue(prefab);
                if (!(rated > 1)) return null;
                var life = new Life { Rated = rated };
                double Hours(string key) => node.HasValue(key) ? double.Parse(node.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture) : 0;
                life.Worked = Hours("operation_duration");
                life.FailsAt = Hours("fail_duration");
                life.Broken = node.GetValue("broken") == "True" || node.GetValue("enforce_breakdown") == "True";
                if (life.Broken || !(seconds > 0)) return life;
                life.Worked += seconds;
                node.SetValue("operation_duration", life.Worked.ToString("R", CultureInfo.InvariantCulture), true);
                if (life.FailsAt <= 0)
                {
                    life.FailsAt = DrawFailurePoint(node.GetValue("quality") == "True", rated, pref);
                    if (life.FailsAt > 0) node.SetValue("fail_duration", life.FailsAt.ToString("R", CultureInfo.InvariantCulture), true);
                }
                if (life.FailsAt > 0 && life.FailsAt < life.Worked)
                {
                    life.Broken = true;
                    node.SetValue("broken", "True", true);
                    node.SetValue("enforce_breakdown", "True", true);
                    Debug.Log("[KSPI]: Э4 rails wear: " + name + " (unloaded): burn time " + life.Worked.ToString("F0") + " s past its failure point " +
                              life.FailsAt.ToString("F0") + " s — broken");
                }
                return life;
            }
            catch (Exception e)
            {
                Warn(name, e);
                return null;
            }
        }

        static void Warn(string part, Exception e)
        {
            if (warned.Add(part ?? ""))
                Debug.LogError("[KSPI]: Э4 rails wear: " + part + " — burn time on rails not counted: " + e);
        }

        static double DrawFailurePoint(PartModule m, double rated, object pref) =>
            quality == null ? 0 : DrawFailurePoint(quality.GetValue(m) is bool q && q, rated, pref);

        /// <summary>KEF's own formula (KEF.cs RunningCheck); 0 — a member is missing, KEF draws it off rails.</summary>
        static double DrawFailurePoint(bool isQuality, double rated, object pref)
        {
            if (prefChance == null || qualityScale == null) return 0;
            double scaled = rated;
            if (isQuality && qualityScale.GetValue(null) is double s && s > 0) scaled *= s;
            double chance = prefChance.GetValue(pref) is float c ? c : 1;
            if (!(chance > 0)) return 0;   // failures off by chance 0: KEF would divide by zero too — left to it
            scaled /= chance;
            double r = 1 - Math.Pow(random.NextDouble(), Exponent);
            return scaled * FloorShare + scaled * r;
        }

        static void RefreshPanel(Vessel vessel)
        {
            if (resetStatus == null || vessel == null || Time.realtimeSinceStartup - panelResetAt < PanelRefreshSeconds) return;
            panelResetAt = Time.realtimeSinceStartup;
            var data = kerbalismData.Invoke(null, new object[] { vessel });
            if (data != null) resetStatus.Invoke(data, null);
        }
    }
}
