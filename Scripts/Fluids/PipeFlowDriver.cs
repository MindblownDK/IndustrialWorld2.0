// Assets/Scripts/VoxelEngine/Fluids/PipeFlowDriver.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║        THE ONE PIPE TICKER (21.3.0)                               ║
// ║                                                                  ║
// ║  No pipe owns an Update(). This hidden driver is the only thing    ║
// ║  in the pipe system that runs on a frame, and it does three jobs:  ║
// ║                                                                  ║
// ║   1. FAST  - scroll the shared cargo maps so flowing glass moves.  ║
// ║   2. SLOW  - every 0.4 s re-read the cargo on every glass pipe, so  ║
// ║              a tank filling or emptying shows up without any        ║
// ║              network event to hang it on.                          ║
// ║   3. LEAKS - hand the frame delta to PipeRupture for its spray.     ║
// ║                                                                  ║
// ║  Everything here is reference-counted and allocation-free: the     ║
// ║  fast loop visits only the handful of materials that are actually   ║
// ║  flowing, and the slow loop visits the placed glass pipes that      ║
// ║  registered themselves. Cleared on SubsystemRegistration.          ║
// ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Rendering;

namespace VoxelEngine.Fluids
{
    internal static class PipeFlowDriver
    {
        /// <summary>How often the slow tick runs, also the leak draw period.</summary>
        public const float SlowSeconds = 0.4f;
        private const float ScrollPerSecond = 0.55f;

        private static readonly Dictionary<Material, int> s_flowing = new Dictionary<Material, int>(8);
        private static Runner s_runner;
        private static float s_slowAt;

#if UNITY_EDITOR
        // Play Mode guardrail. Steady state has to stay silent: it only speaks up when a tick
        // both costs real time and hits the physics scene, which is the exact shape of the
        // regression that made the pipe ticker the most expensive Update in the frame.
        private const int ProbeBudget = 50;
        private const float TickBudgetMs = 4f;
        private const float ReportSeconds = 2f;
        private static int s_probes;
        private static float s_nextReport;
        private static string s_lastReport;

        /// <summary>Counts one physics query on the fluid path. Editor builds only.</summary>
        public static void NoteProbe() => s_probes++;
#endif

        /// <summary>
        /// Adds or removes one user of a flowing cargo material. A material is only scrolled
        /// while at least one pipe is actually moving cargo through it, so an idle factory
        /// costs nothing at all.
        /// </summary>
        public static void SetFlowing(Material material, bool flowing)
        {
            if (material == null) return;
            s_flowing.TryGetValue(material, out int count);
            if (flowing)
            {
                s_flowing[material] = count + 1;
                EnsureRunner();
            }
            else if (count <= 1) s_flowing.Remove(material);
            else s_flowing[material] = count - 1;
        }

        /// <summary>Play Mode without domain reload must not keep the driver or its counts alive.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            s_flowing.Clear();
            s_slowAt = 0f;
#if UNITY_EDITOR
            s_probes = 0;
            s_nextReport = 0f;
            s_lastReport = null;
#endif
            InstrumentDriver.Reset();
            if (s_runner != null)
            {
                UnityEngine.Object.Destroy(s_runner.gameObject);
                s_runner = null;
            }
        }

        /// <summary>
        /// Starts the shared ticker without any cargo to scroll. A gauge fitted to a dry line
        /// still has pointers to move, and it must not get a driver of its own to do it.
        /// </summary>
        public static void EnsureRunning() => EnsureRunner();

        private static void EnsureRunner()
        {
            if (s_runner != null) return;
            var go = new GameObject("PipeFlowDriver")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            UnityEngine.Object.DontDestroyOnLoad(go);
            s_runner = go.AddComponent<Runner>();
            s_slowAt = Time.unscaledTime;
        }

        private sealed class Runner : MonoBehaviour
        {
            private void Update()
            {
#if UNITY_EDITOR
                s_probes = 0;
                float startedAt = Time.realtimeSinceStartup;
#endif
                float now = Time.unscaledTime;
                bool slow = false;
                if (now - s_slowAt >= SlowSeconds)
                {
                    s_slowAt = now;
                    SlowTick();
                    slow = true;
                }

                // Needle easing every frame, instrument sampling on the slow boundary. Both
                // live in Rendering/InstrumentDriver, which owns no timer of its own so there
                // is exactly one clock in the whole pipe and meter system.
                InstrumentDriver.Tick(Time.unscaledDeltaTime, slow);

                // Leaks animate whether or not anything is scrolling: a solid pipe
                // has no glass core, so it registers no flow material at all.
                if (Application.isPlaying) PipeRupture.Tick(Time.deltaTime);

                if (s_flowing.Count > 0) Scroll(Time.unscaledDeltaTime);

#if UNITY_EDITOR
                float spentMs = (Time.realtimeSinceStartup - startedAt) * 1000f;
                if ((s_probes > ProbeBudget || spentMs > TickBudgetMs)
                    && now >= s_nextReport)
                {
                    s_nextReport = now + ReportSeconds;
                    string report = "PipeFlowDriver slow tick: " + s_probes + " physics queries, "
                        + spentMs.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms";
                    // Once per report window, and only when the string actually changed shape.
                    if (report != s_lastReport)
                    {
                        s_lastReport = report;
                        Debug.LogWarning("[21.4.2] " + report + " - plumbing work is running on a frame.");
                    }
                }
#endif
            }
        }

        /// <summary>
        /// Scrolls the cargo map along the run. Both stock property names are written because
        /// a URP Lit material carries <c>_BaseMap</c> and a Standard fallback carries
        /// <c>_MainTex</c>; writing only the URP name silently froze every pipe on the
        /// fallback shader.
        /// </summary>
        private static void Scroll(float dt)
        {
            float step = dt * ScrollPerSecond;
            if (step <= 0f) return;

            foreach (var kv in s_flowing)
            {
                Material m = kv.Key;
                if (m == null) continue;

                if (m.HasProperty("_BaseMap"))
                {
                    Vector2 offset = m.GetTextureOffset("_BaseMap");
                    offset.y = Wrap(offset.y - step);
                    m.SetTextureOffset("_BaseMap", offset);
                }
                if (m.HasProperty("_MainTex"))
                {
                    Vector2 offset = m.GetTextureOffset("_MainTex");
                    offset.y = Wrap(offset.y - step);
                    m.SetTextureOffset("_MainTex", offset);
                }
            }
        }

        private static float Wrap(float value)
        {
            if (value < -1f) return value + 2f;
            if (value > 1f) return value - 2f;
            return value;
        }

        private static void SlowTick()
        {
            // One snapshot per run, opened once and shared by the cargo scan and by every
            // gauge that samples on this tick - the reason a hull full of gauges costs one
            // tank walk instead of one per instrument.
            PipeTelemetry.BeginTick();
            WaterPipe.RefreshCarriedCargo();
            VoxelEngine.Gas.GasPipe.RefreshCarriedCargo();
            PipeRupture.SlowTick();
        }
    }
}
