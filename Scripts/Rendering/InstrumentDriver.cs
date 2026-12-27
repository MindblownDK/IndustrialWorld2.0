// Assets/Scripts/VoxelEngine/Rendering/InstrumentDriver.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║            THE ONE INSTRUMENT TICK (21.4.0)                      ║
// ║                                                                  ║
// ║  A gauge needle has to move every frame and its numbers only      ║
// ║  have to be true a few times a second. So the easing lives here   ║
// ║  and the sampling happens on the slow boundary the pipe ticker    ║
// ║  already owns. No pipe, no gauge and no meter owns an Update().   ║
// ║                                                                  ║
// ║  Pipelines:                                                       ║
// ║    Fluids/PipeFlowDriver  ->  Tick(dt, slow)  every frame         ║
// ║    slow == true           ->  every registered needle re-reads    ║
// ║                               its source and retargets            ║
// ║    slow == false          ->  needles ease toward their targets   ║
// ║                                                                  ║
// ║  Both lists are reference-counted and allocation-free: the fast    ║
// ║  path is a couple of quaternion writes per needle, and nothing is  ║
// ║  allocated anywhere. Cleared on SubsystemRegistration.             ║
// ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;

namespace VoxelEngine.Rendering
{
    /// <summary>What an instrument is really doing right now.</summary>
    public enum InstrumentState
    {
        Empty = 0,        // nothing in the line
        Static = 1,       // full but not moving
        Pressurized = 2,  // holding pressure, no flow
        Flowing = 3,      // cargo is moving
        Ruptured = 4,     // severed, venting from an open flange
        Live = 5,         // energy bus carrying power
        Idle = 6,         // bus present, nothing moving
        NoSource = 7,     // no bus / no source at all
        Overload = 8      // over the conduit's own rating
    }

    /// <summary>
    /// One instrument sample. <see cref="Primary"/> is pressure in bar for a fluid gauge
    /// and volts for a wattmeter; <see cref="Secondary"/> is litres per second and watts
    /// respectively. Every field is measured or derived from live state - nothing here is
    /// randomised or eased, so a still line reads as still.
    /// </summary>
    public struct InstrumentReadout
    {
        public float Primary;
        public float Secondary;
        public InstrumentState State;
    }

    /// <summary>Anything an instrument can be bolted to.</summary>
    public interface IInstrumentSource
    {
        /// <summary>
        /// Polls the owning pipe or conduit. Called on the slow tick only - never per frame -
        /// so an implementation may read networks and walk neighbours.
        /// </summary>
        InstrumentReadout ReadInstrument();
    }

    /// <summary>
    /// The one tick that moves instrument needles and re-samples their sources.
    /// Driven by <see cref="VoxelEngine.Fluids.PipeFlowDriver"/>.
    /// </summary>
    public static class InstrumentDriver
    {
        private static readonly List<InstrumentNeedle> s_needles = new List<InstrumentNeedle>(16);

        public static void Register(InstrumentNeedle needle)
        {
            if (needle == null || s_needles.Contains(needle)) return;
            s_needles.Add(needle);
        }

        public static void Unregister(InstrumentNeedle needle)
        {
            if (needle == null) return;
            s_needles.Remove(needle);
        }

        /// <summary>
        /// Fast pass eases every needle toward its target; the slow pass re-samples first.
        /// A destroyed instrument is dropped as it is found, so the registry self-heals even
        /// if something was torn down without a disable.
        /// </summary>
        public static void Tick(float dt, bool sampleSources)
        {
            if (sampleSources)
            {
                for (int i = s_needles.Count - 1; i >= 0; i--)
                {
                    InstrumentNeedle needle = s_needles[i];
                    if (needle == null) { s_needles.RemoveAt(i); continue; }
                    needle.SampleSource();
                }
            }

            for (int i = s_needles.Count - 1; i >= 0; i--)
            {
                InstrumentNeedle needle = s_needles[i];
                if (needle == null) { s_needles.RemoveAt(i); continue; }
                needle.Ease(dt);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset() => s_needles.Clear();
    }
}
