// Assets/Scripts/VoxelEngine/Fluids/PipeRupture.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║        PRESSURISED PIPE RUPTURE (21.3.0)                          ║
// ║                                                                  ║
// ║  Pull a live pipe out of a pressurised run and the run is now an   ║
// ║  open flange. This class owns what happens next:                   ║
// ║                                                                  ║
// ║   • a directional burst out of every severed, still-live flange,    ║
// ║     tinted to the real carried liquid or gas;                       ║
// ║   • an ongoing spray that genuinely drains the tank behind it at a   ║
// ║     readable clamped rate, ticked from the shared pipe driver;      ║
// ║   • a capped glossy spill pool on the deck below a leaking liquid;   ║
// ║   • a clean stop the moment the port is mated again, an EndCap is    ║
// ║     bolted on, the tank runs dry or the pipe is gone.                ║
// ║                                                                  ║
// ║  Nothing here runs per pipe and nothing allocates per frame: the    ║
// ║  visuals are two cached meshes and one cached material per fluid,    ║
// ║  and at most <see cref="MaxLeaks"/> leaks exist at once.             ║
// ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Gas;
using VoxelEngine.Items;
using VoxelEngine.Maritime;

namespace VoxelEngine.Fluids
{
    public static class PipeRupture
    {
        /// <summary>Hard cap on simultaneous live leaks. Beyond this the world is on fire anyway.</summary>
        public const int MaxLeaks = 16;

        private const float LiquidLeakLps = 6f;      // clamped draw while a liquid port is open
        private const float GasLeakLps = 12f;        // gas vents faster than liquid pours
        private const float BurstSeconds = 0.8f;     // the initial dramatic jet is longer than the rest
        private const float CloseSeconds = 1.2f;     // shrink-out once the leak is stopped
        private const float PoolMaxRadius = 1.35f;
        private const float PoolGrowPerSecond = 0.55f;

        private static readonly List<Leak> s_leaks = new List<Leak>(MaxLeaks);
        private static readonly Dictionary<int, Material> s_materials = new Dictionary<int, Material>(8);
        private static Mesh s_jetMesh;
        private static Mesh s_poolMesh;
        private static Transform s_root;

        private sealed class Leak
        {
            public Vector3 position;
            public Vector3 direction;
            public LiquidType? liquid;
            public GasType? gas;
            public WaterPipe water;
            public GasPipe gasPipe;
            public Transform jet;
            public Transform pool;
            public float age;
            public float reach;
            public float poolRadius;
            public float fade = 1f;
            public float seed;
            public bool closing;
        }

        /// <summary>Play Mode without domain reload must not keep leaks or their meshes alive.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            foreach (var leak in s_leaks) Dispose(leak);
            s_leaks.Clear();

            foreach (var kv in s_materials)
                if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
            s_materials.Clear();

            if (s_jetMesh != null) UnityEngine.Object.Destroy(s_jetMesh);
            s_jetMesh = null;
            if (s_poolMesh != null) UnityEngine.Object.Destroy(s_poolMesh);
            s_poolMesh = null;
            if (s_root != null) UnityEngine.Object.Destroy(s_root.gameObject);
            s_root = null;
        }

        // ── Severing ─────────────────────────────────────────────────────────

        /// <summary>
        /// Called from <see cref="WaterPipe"/>'s own OnDestroy. Every port of the removed
        /// segment that a neighbour was mated to is now an open flange, so each of those
        /// neighbours becomes an orifice if it still has something to push out.
        /// </summary>
        public static void NotifySevered(WaterPipe pipe)
        {
            if (pipe == null || !MayLeak(pipe.transform)) return;
            if (!pipe.HasLiveCargo()) return;

            var ports = LiquidPipeMeshBuilder.GetLocalEndpoints(pipe.variant, pipe.straightLength);
            var orientation = pipe.transform;
            for (int p = 0; p < ports.Count; p++)
            {
                Vector3 portWorld = orientation.TransformPoint(ports[p].Position);

                for (int i = 0; i < WaterPipe.All.Count; i++)
                {
                    var neighbour = WaterPipe.All[i];
                    if (neighbour == null || neighbour == pipe) continue;
                    if (!TryFindPort(neighbour, portWorld, out Vector3 orifice, out Vector3 outward)) continue;
                    AddLeak(orifice, outward, neighbour.carriedFluid, null, neighbour, null);
                    break;
                }
            }
        }

        /// <summary>
        /// True while this exact run is venting from a burned-through flange. A closing leak
        /// does not count: the pipe has stopped losing anything by then, and an instrument
        /// that kept reading RUPTURED through the shrink-out would be lying.
        /// </summary>
        public static bool IsLeaking(WaterPipe pipe)
        {
            if (pipe == null) return false;
            for (int i = 0; i < s_leaks.Count; i++)
            {
                Leak leak = s_leaks[i];
                if (leak != null && leak.water == pipe && !leak.closing) return true;
            }
            return false;
        }

        /// <summary>Gas twin of <see cref="IsLeaking(WaterPipe)"/>.</summary>
        public static bool IsLeaking(GasPipe pipe)
        {
            if (pipe == null) return false;
            for (int i = 0; i < s_leaks.Count; i++)
            {
                Leak leak = s_leaks[i];
                if (leak != null && leak.gasPipe == pipe && !leak.closing) return true;
            }
            return false;
        }

        /// <summary>Gas twin of <see cref="NotifySevered(WaterPipe)"/>.</summary>
        public static void NotifySevered(GasPipe pipe)
        {
            if (pipe == null || !MayLeak(pipe.transform)) return;
            if (!pipe.HasLiveCargo()) return;

            var ports = LiquidPipeMeshBuilder.GetLocalEndpoints(pipe.variant, pipe.straightLength);
            var orientation = pipe.transform;
            for (int p = 0; p < ports.Count; p++)
            {
                Vector3 portWorld = orientation.TransformPoint(ports[p].Position);

                for (int i = 0; i < GasPipe.All.Count; i++)
                {
                    var neighbour = GasPipe.All[i];
                    if (neighbour == null || neighbour == pipe) continue;
                    if (!TryFindPort(neighbour, portWorld, out Vector3 orifice, out Vector3 outward)) continue;
                    AddLeak(orifice, outward, null, neighbour.carriedGas, null, neighbour);
                    break;
                }
            }
        }

        private static bool TryFindPort(WaterPipe pipe, Vector3 worldPoint, out Vector3 position, out Vector3 outward)
        {
            position = default; outward = default;
            float tolerance = PipeSnap.MateTolerance * PipeSnap.MateTolerance;

            for (int i = 0; i < 8; i++)
            {
                if (!PipeSnap.TryGetPortPose(pipe, i, out Vector3 position2, out Vector3 normal2, out _)) break;
                if ((position2 - worldPoint).sqrMagnitude > tolerance) continue;
                position = position2;
                outward = normal2;
                return true;
            }
            return false;
        }

        private static bool TryFindPort(GasPipe pipe, Vector3 worldPoint, out Vector3 position, out Vector3 outward)
        {
            position = default; outward = default;
            float tolerance = PipeSnap.MateTolerance * PipeSnap.MateTolerance;

            for (int i = 0; i < 8; i++)
            {
                if (!PipeSnap.TryGetPortPose(pipe, i, out Vector3 position2, out Vector3 normal2, out _)) break;
                if ((position2 - worldPoint).sqrMagnitude > tolerance) continue;
                position = position2;
                outward = normal2;
                return true;
            }
            return false;
        }

        private static bool MayLeak(Transform source)
        {
            if (source == null || !Application.isPlaying) return false;
            // A ghost is a preview, not a pipe, and tearing the scene down is not a burst.
            if (VoxelEngine.Building.BuildSystem.IsCreatingGhost) return false;
            var scene = source.gameObject.scene;
            if (!scene.IsValid() || !scene.isLoaded) return false;
            if (s_leaks.Count >= MaxLeaks) return false;
            return true;
        }

        private static void AddLeak(Vector3 position, Vector3 direction, LiquidType? liquid, GasType? gas,
            WaterPipe water, GasPipe gasPipe)
        {
            if (s_leaks.Count >= MaxLeaks) return;
            // Two pipes share a port once they are mated; a single orifice gets a single leak.
            for (int i = 0; i < s_leaks.Count; i++)
                if ((s_leaks[i].position - position).sqrMagnitude < 0.02f) return;

            var leak = new Leak
            {
                position = position,
                direction = direction.sqrMagnitude > 1e-5f ? direction.normalized : Vector3.up,
                liquid = liquid,
                gas = gas,
                water = water,
                gasPipe = gasPipe,
                reach = gas.HasValue ? 1.15f : 0.95f,
                poolRadius = 0.12f,
                seed = Random.value * 10f
            };

            BuildVisuals(leak);
            s_leaks.Add(leak);

            // One burst sound per severed flange - a positioned one-shot, so nothing is held.
            var clip = VoxelEngine.FX.SfxLibrary.Get(VoxelEngine.FX.Sfx.SteamHiss);
            if (clip != null)
                VoxelEngine.FX.AudioManager.PlayAt(clip, position, gas.HasValue ? 0.75f : 0.6f,
                    gas.HasValue ? 1.05f : 0.85f);
        }

        // ── Frame work (driven by PipeFlowDriver) ────────────────────────────

        /// <summary>Pulse, growth and wind-down. Cheap: at most MaxLeaks entries, no allocation.</summary>
        public static void Tick(float dt)
        {
            if (s_leaks.Count == 0 || dt <= 0f) return;

            for (int i = s_leaks.Count - 1; i >= 0; i--)
            {
                var leak = s_leaks[i];
                leak.age += dt;

                if (leak.closing)
                {
                    leak.fade -= dt / CloseSeconds;
                    if (leak.fade <= 0f)
                    {
                        Dispose(leak);
                        s_leaks.RemoveAt(i);
                        continue;
                    }
                }
                else if (leak.poolRadius < PoolMaxRadius)
                {
                    leak.poolRadius = Mathf.Min(PoolMaxRadius, leak.poolRadius + PoolGrowPerSecond * dt);
                }

                float strength = leak.closing ? Mathf.Clamp01(leak.fade) : 1f;
                // The first moment of a rupture is a hard burst, then it settles into a spray.
                float burst = leak.age < BurstSeconds ? 1.35f - 0.35f * (leak.age / BurstSeconds) : 1f;
                float pulse = 0.86f + 0.14f * Mathf.Sin(leak.age * 24f + leak.seed);

                if (leak.jet != null)
                {
                    float length = leak.reach * strength * burst * pulse;
                    leak.jet.localScale = new Vector3(strength * pulse, strength * pulse, Mathf.Max(0.02f, length));
                }
                if (leak.pool != null)
                {
                    float radius = leak.poolRadius * strength;
                    leak.pool.localScale = new Vector3(radius, 0.02f, radius);
                }
            }
        }

        /// <summary>
        /// Drains the tank behind every open flange and notices the moment it stops being a leak.
        /// Runs on the shared driver's slow tick, never per frame.
        /// </summary>
        public static void SlowTick()
        {
            for (int i = 0; i < s_leaks.Count; i++)
            {
                var leak = s_leaks[i];
                if (leak.closing) continue;

                // Mated again, capped off, or the source itself was taken out.
                if (leak.water == null && leak.gasPipe == null) { leak.closing = true; continue; }
                if (PipeSnap.IsPortMated(leak.position, leak.water != null ? (Object)leak.water : leak.gasPipe))
                {
                    leak.closing = true;
                    continue;
                }

                float drawn = 0f;
                if (leak.water != null) drawn = leak.water.TryDrawLeak(LiquidLeakLps * PipeFlowDriver.SlowSeconds);
                else if (leak.gasPipe != null) drawn = leak.gasPipe.TryDrawLeak(GasLeakLps * PipeFlowDriver.SlowSeconds);

                if (drawn <= 0.0001f)
                {
                    leak.closing = true;
                    continue;
                }

                // A liquid really reaches the deck: the existing voxel fluid sim is the one
                // flood owner, so a leak only hands it a voxel now and then.
                if (leak.liquid.HasValue && Time.frameCount % 3 == 0)
                    SpillVoxel(leak);
            }
        }

        private static void SpillVoxel(Leak leak)
        {
            var sim = FluidSimManager.Instance;
            if (sim == null) return;

            Vector3 origin = leak.position + leak.direction * 0.25f;
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 4f, ~0, QueryTriggerInteraction.Ignore))
                return;
            Vector3Int voxel = new Vector3Int(
                Mathf.FloorToInt(hit.point.x),
                Mathf.FloorToInt(hit.point.y),
                Mathf.FloorToInt(hit.point.z));
            sim.PlaceLiquidAt(voxel, leak.liquid.Value, 90);
        }

        // ── Visuals ──────────────────────────────────────────────────────────

        private static void BuildVisuals(Leak leak)
        {
            EnsureRoot();

            Color tint = leak.liquid.HasValue
                ? LiquidPipeMeshBuilder.FluidColorFor(leak.liquid.Value)
                : LiquidPipeMeshBuilder.GasColorFor(leak.gas.HasValue ? leak.gas.Value : GasType.Steam);
            Material mat = MaterialFor(tint);

            var jetGo = new GameObject("PipeLeakJet");
            jetGo.transform.SetParent(s_root, false);
            jetGo.transform.SetPositionAndRotation(leak.position, Quaternion.LookRotation(leak.direction, Vector3.up));
            var jetFilter = jetGo.AddComponent<MeshFilter>();
            jetFilter.sharedMesh = JetMesh();
            var jetRenderer = jetGo.AddComponent<MeshRenderer>();
            jetRenderer.sharedMaterial = mat;
            jetRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            jetRenderer.receiveShadows = false;
            leak.jet = jetGo.transform;

            // Gas vents and dissipates, so it gets no pool; liquid lands and spreads.
            if (!leak.liquid.HasValue) return;

            Vector3 down = leak.position + leak.direction * 0.25f;
            if (!Physics.Raycast(down, Vector3.down, out RaycastHit ground, 4f, ~0, QueryTriggerInteraction.Ignore))
                return;

            var poolGo = new GameObject("PipeLeakPool");
            poolGo.transform.SetParent(s_root, false);
            poolGo.transform.SetPositionAndRotation(ground.point + ground.normal * 0.012f,
                Quaternion.FromToRotation(Vector3.up, ground.normal));
            var poolFilter = poolGo.AddComponent<MeshFilter>();
            poolFilter.sharedMesh = PoolMesh();
            var poolRenderer = poolGo.AddComponent<MeshRenderer>();
            poolRenderer.sharedMaterial = mat;
            poolRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            poolRenderer.receiveShadows = false;
            leak.pool = poolGo.transform;
        }

        private static void EnsureRoot()
        {
            if (s_root != null) return;
            var go = new GameObject("PipeRuptures") { hideFlags = HideFlags.DontSave };
            s_root = go.transform;
        }

        private static void Dispose(Leak leak)
        {
            if (leak == null) return;
            if (leak.jet != null) UnityEngine.Object.Destroy(leak.jet.gameObject);
            if (leak.pool != null) UnityEngine.Object.Destroy(leak.pool.gameObject);
            leak.jet = null;
            leak.pool = null;
        }

        private static Material MaterialFor(Color tint)
        {
            int key = (Mathf.RoundToInt(Mathf.Clamp01(tint.r) * 255f) << 16)
                      | (Mathf.RoundToInt(Mathf.Clamp01(tint.g) * 255f) << 8)
                      | Mathf.RoundToInt(Mathf.Clamp01(tint.b) * 255f);
            if (s_materials.TryGetValue(key, out Material cached) && cached != null) return cached;

            var mat = VoxelEngine.Rendering.RuntimeMaterials.MakeTranslucentLit(
                new Color(tint.r, tint.g, tint.b, 0.62f));
            if (mat != null)
            {
                mat.name = "PipeLeak";
                mat.hideFlags = HideFlags.HideAndDontSave;
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.86f);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.86f);
            }
            s_materials[key] = mat;
            return mat;
        }

        /// <summary>A spray cone along +Z, one metre long, built once.</summary>
        private static Mesh JetMesh()
        {
            if (s_jetMesh != null) return s_jetMesh;

            const int sides = 12;
            const int rings = 4;
            var verts = new List<Vector3>(sides * rings + 2);
            var normals = new List<Vector3>(sides * rings + 2);
            var uvs = new List<Vector2>(sides * rings + 2);
            var indices = new List<int>(sides * rings * 6);

            for (int r = 0; r < rings; r++)
            {
                float t = r / (float)(rings - 1);
                float radius = Mathf.Lerp(0.08f, 0.30f, t * t);
                float z = t;
                for (int s = 0; s <= sides; s++)
                {
                    float ang = (s / (float)sides) * Mathf.PI * 2f;
                    float cos = Mathf.Cos(ang);
                    float sin = Mathf.Sin(ang);
                    verts.Add(new Vector3(cos * radius, sin * radius, z));
                    normals.Add(new Vector3(cos, sin, 0.25f).normalized);
                    uvs.Add(new Vector2(s / (float)sides, t));
                }
            }

            int stride = sides + 1;
            for (int r = 0; r < rings - 1; r++)
            {
                for (int s = 0; s < sides; s++)
                {
                    int i0 = r * stride + s;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    indices.Add(i0); indices.Add(i2); indices.Add(i1);
                    indices.Add(i1); indices.Add(i2); indices.Add(i3);
                }
            }

            var mesh = new Mesh { name = "PipeLeakJet", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            s_jetMesh = mesh;
            return mesh;
        }

        /// <summary>A shallow glossy disc, one metre radius, built once.</summary>
        private static Mesh PoolMesh()
        {
            if (s_poolMesh != null) return s_poolMesh;

            const int sides = 20;
            var verts = new List<Vector3>(sides + 2) { Vector3.zero };
            var normals = new List<Vector3>(sides + 2) { Vector3.up };
            var uvs = new List<Vector2>(sides + 2) { new Vector2(0.5f, 0.5f) };
            var indices = new List<int>(sides * 3);

            for (int s = 0; s <= sides; s++)
            {
                float ang = (s / (float)sides) * Mathf.PI * 2f;
                float cos = Mathf.Cos(ang);
                float sin = Mathf.Sin(ang);
                verts.Add(new Vector3(cos, 0f, sin));
                normals.Add(Vector3.up);
                uvs.Add(new Vector2(0.5f + cos * 0.5f, 0.5f + sin * 0.5f));
            }
            for (int s = 0; s < sides; s++)
            {
                indices.Add(0);
                indices.Add(s + 1);
                indices.Add(s + 2);
            }

            var mesh = new Mesh { name = "PipeLeakPool", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            s_poolMesh = mesh;
            return mesh;
        }
    }
}
