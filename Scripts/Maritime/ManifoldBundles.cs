// Assets/Scripts/VoxelEngine/Maritime/ManifoldBundles.cs
//
// Stage 4 - the hardware that dresses a joint the pipe system already accepts.
//
// A pipe that terminates on a custom engine, a tank or a multi-port machine is plumbed,
// but the last hand-span between the pipe's own flange and the machine's fitting was bare
// geometry: a flange floating a few centimetres off a boss, or nothing at all when the
// socket sits recessed behind the wall. This owner draws that span as real site hardware:
// a bolted mounting plate, a dark gasket ring and a machined collar on the block's own
// socket boss, a matching plate and gasket on the pipe's mating flange, and - when the two
// ends are not collinear - a constant-diameter bridge swept between them. Service-tinted,
// so a line reads which fluid it carries.
//
// 21.6.4 fixed the two reasons none of that was on screen. The trigger used to hang off
// PipeVisualBuilder, the retired arm builder that WaterPipe.PurgeLegacyVisuals destroys on
// every placed pipe, so a placed run never asked for a bundle at all; and the hardware was
// sized from the hose radius instead of the pipe's, so what did get drawn was a 42 mm wire
// beside a 230 mm main. Discovery is now owned here (ManifoldBundles.NotifyPipeChanged,
// called from WaterPipe/GasPipe.ApplyShape), the joint is found by aiming each open flange
// at a real socket on the block, and every radius comes off the pipe family's own barrel
// and flange.
//
// It never invents a connection. A line is built only for a pipe end that PipeSnap reports
// as open AND that lies in front of a named socket on this block, facing it. An unpiped
// engine stays bare, a mismatched service never gets a hose (21.5.0 fuel and coolant rules
// still decide what the engine does with the fluid; this file only draws what is already
// true), and a wireless same-grid tank is never bridged.
//
// Lifecycle: one host per block, rebuilt on a placement/rotation/removal/topology event,
// re-tinted in place on a fluid-type change, torn down per-line when its pipe goes, and
// disposed with the block. No Update(), no per-frame physics, no per-instance materials,
// no allocation on a frame.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VoxelEngine.Fluids;
using VoxelEngine.Gas;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;

namespace VoxelEngine.Maritime
{
    /// <summary>
    /// The bundle lines of one machine. Lives on the block's own GameObject, so a dismantled
    /// or destroyed block takes its hoses with it instead of leaving them in the world.
    /// </summary>
    public sealed class ManifoldBundleHost : MonoBehaviour
    {
        private const string RootName = "__ManifoldBundles";
        private const string LineName = "BundleLine";
        private const string CollarName = "Collar";
        private const string PlatesName = "Plates";
        private const string GasketsName = "Gaskets";
        private const string ClampName = "Clamp";
        private const string BandName = "ServiceBand";

        // Sizing: every radius is taken off the pipe family's own barrel and flange, so a
        // fitting on a main matches the main's bore and flange face-to-face with zero gaps.
        private const float PlateOuterOfFlange = 0.96f;    // x the pipe's own flange radius
        private const float PlateThicknessOfFlange = 0.92f; // x the pipe's own flange thickness
        private const float WallEmbedDepth = 0.020f;        // seats plate solidly into beveled/curved walls
        private const float PlateBoreOfBarrel = 1.00f;      // x the family barrel radius
        private const float GasketOuterOfPlate = 0.88f;     // x the plate radius
        private const float GasketThickness = 0.014f;
        private const float CollarOuterOfBarrel = 1.14f;
        private const float CollarBoreOfBarrel = 1.10f;     // solid continuous spool, never a skinny neck
        private const float ClampOuterOfBarrel = 1.24f;
        private const float ClampThickness = 0.030f;

        // A collar shorter than this is not a span, it is two plates already touching.
        private const float MinCollarLength = 0.004f;
        // Room a plate stack needs before a second one is bolted onto the pipe's own flange.
        private const float DoubleStackGuard = 0.012f;
        // Above this a straight collar would have to bend, so the run becomes a swept bridge.
        private const float StraightLateralTolerance = 1f; // x the barrel radius
        private const float ApproachLength = 0.42f;

        private const int SweepSteps = 20;
        private const int SweepSides = 24;
        private const int PlateSides = 28;
        private const int GasPlateSides = 20;
        private const int MaxEndsPerFamily = 6;

        private GridBlock _block;
        private Transform _root;
        private bool _dirty;
        private readonly List<GameObject> _lines = new List<GameObject>(4);
        private readonly List<Transform> _ports = new List<Transform>(8);
        private readonly List<PipeFamily> _portFamilies = new List<PipeFamily>(8);

        public GridBlock Block => _block;
        public int LineCount => _lines.Count;

        internal void Bind(GridBlock block)
        {
            _block = block;
        }

        /// <summary>A placement, rotation, removal or topology event asked for a redraw.</summary>
        internal void MarkDirty() => _dirty = true;

        /// <summary>Builds only if something actually changed since the last build.</summary>
        internal void FlushIfDirty()
        {
            if (!_dirty || ManifoldBundles.s_restoreSuspended) return;
            Rebuild();
        }

        internal void Rebuild()
        {
            if (ManifoldBundles.s_restoreSuspended) return;
            ClearLines();
            _dirty = false;
            if (_block == null || !isActiveAndEnabled) return;
            if (_block.Grid == null) return;

            CollectPorts();

            int liquidLines = 0;
            for (int i = 0; i < WaterPipe.All.Count && liquidLines < MaxEndsPerFamily; i++)
            {
                WaterPipe pipe = WaterPipe.All[i];
                if (pipe == null || !pipe.isActiveAndEnabled || !IsLinkedToBlock(pipe)) continue;
                // A named socket wins when the machine publishes one for this service. When it
                // publishes none - an engine whose fuel fitting is still a locator on a body it
                // does not own - the line is dressed onto the hull face the pipe really ends on,
                // but only for a pipe the plumbing already reaches this block with.
                if (!TryChoosePort(PipeFamily.Liquid, pipe, out Vector3 portPos, out Vector3 portOut,
                        out Vector3 flangePos, out Vector3 flangeOut)
                    && !TryChooseWallFitting(pipe, out portPos, out portOut, out flangePos, out flangeOut))
                    continue;
                Build(pipe, PipeFamily.Liquid, pipe.carriedFluid, null,
                    portPos, portOut, flangePos, flangeOut);
                liquidLines++;
            }

            int gasLines = 0;
            for (int i = 0; i < GasPipe.All.Count && gasLines < MaxEndsPerFamily; i++)
            {
                GasPipe pipe = GasPipe.All[i];
                if (pipe == null || !pipe.isActiveAndEnabled || !IsLinkedToBlock(pipe)) continue;
                if (!TryChoosePort(PipeFamily.Gas, pipe, out Vector3 portPos, out Vector3 portOut,
                        out Vector3 flangePos, out Vector3 flangeOut)
                    && !TryChooseWallFitting(pipe, out portPos, out portOut, out flangePos, out flangeOut)) continue;
                Build(pipe, PipeFamily.Gas, null, pipe.carriedGas,
                    portPos, portOut, flangePos, flangeOut);
                gasLines++;
            }
        }

        /// <summary>Tears down the line fed by one pipe, leaving every other line running.</summary>
        internal void ReleaseLineFor(Object pipe)
        {
            if (pipe == null || _lines.Count == 0) return;
            for (int i = _lines.Count - 1; i >= 0; i--)
            {
                GameObject line = _lines[i];
                if (line == null) { _lines.RemoveAt(i); continue; }
                var tag = line.GetComponent<ManifoldLineTag>();
                if (tag == null || !ReferenceEquals(tag.Owner, pipe)) continue;
                _lines.RemoveAt(i);
                DestroyLine(line);
            }
        }

        /// <summary>
        /// Re-points an existing line at a new service without touching its mesh: the shared
        /// material cache answers, so a fuel main turning over to coolant costs three
        /// reference assignments. Returns true when the line was carrying a stale service.
        /// </summary>
        internal bool Retint(Object pipe, PipeFamily family, LiquidType? liquid, GasType? gas)
        {
            if (pipe == null || _lines.Count == 0) return false;
            int key = ManifoldBundles.ServiceKey(family, liquid, gas);
            bool changed = false;
            for (int i = 0; i < _lines.Count; i++)
            {
                GameObject line = _lines[i];
                if (line == null) continue;
                var tag = line.GetComponent<ManifoldLineTag>();
                if (tag == null || !ReferenceEquals(tag.Owner, pipe)) continue;
                if (tag.ServiceKey == key) continue;
                tag.ServiceKey = key;
                tag.Service = ServiceLabel(family, liquid, gas);

                ManifoldBundleHost.ServiceTint(family, liquid, gas, out Color shellColor, out Color bandColor);
                Material[] shared = LiquidPipeMeshBuilder.GetSharedMaterials(shellColor, bandColor, false, family);
                if (shared == null || shared.Length <= LiquidPipeMeshBuilder.BandSubmesh) continue;

                Renderer[] renderers = line.GetComponentsInChildren<Renderer>(true);
                for (int r = 0; r < renderers.Length; r++)
                {
                    Renderer renderer = renderers[r];
                    if (renderer == null) continue;
                    string partName = renderer.gameObject.name;
                    if (partName == CollarName) renderer.sharedMaterial = shared[LiquidPipeMeshBuilder.ShellSubmesh];
                    else if (partName == PlatesName) renderer.sharedMaterial = shared[LiquidPipeMeshBuilder.TrimSubmesh];
                    else if (partName == GasketsName) renderer.sharedMaterial = shared[LiquidPipeMeshBuilder.GasketSubmesh];
                    else if (partName == ClampName) renderer.sharedMaterial = shared[LiquidPipeMeshBuilder.TrimSubmesh];
                    else if (partName == BandName) renderer.sharedMaterial = shared[LiquidPipeMeshBuilder.BandSubmesh];
                }
                changed = true;
            }
            return changed;
        }

        internal void Dispose()
        {
            ClearLines();
            if (_root != null)
            {
                DestroyImmediateSafe(_root.gameObject);
                _root = null;
            }
        }

        private void OnDisable() => Dispose();

        private void OnDestroy() => Dispose();

        // ── Discovery ────────────────────────────────────────────────────────

        private bool IsLinkedToBlock(WaterPipe pipe)
        {
            if (pipe == null || _block == null) return false;
            GridBlock owner = pipe.GetGridBlock();
            if (owner == _block) return true;
            if (owner == null || _block.Grid == null || owner.Grid != _block.Grid) return false;
            return GridLiquidNetwork.BlocksAreLiquidLinked(_block, owner,
                _block.Grid.gridSize.CellSize());
        }

        private bool IsLinkedToBlock(GasPipe pipe)
        {
            if (pipe == null || _block == null) return false;
            GridBlock owner = pipe.GetGridBlock();
            if (owner == _block) return true;
            if (owner == null || _block.Grid == null || owner.Grid != _block.Grid) return false;
            return GridGasNetwork.BlocksAreGasLinked(_block, owner,
                _block.Grid.gridSize.CellSize());
        }

        private void CollectPorts()
        {
            _ports.Clear();
            _portFamilies.Clear();
            string[] liquid = MaritimePorts.LiquidPrefixes;
            string[] gas = MaritimePorts.GasPrefixes;
            // A rebuild event, not a frame: one walk of the block's own hierarchy is cheaper
            // than keeping a port list in sync with an authored prefab.
            Transform[] all = _block.transform.GetComponentsInChildren<Transform>(true);
            for (int c = 0; c < all.Length; c++)
            {
                Transform child = all[c];
                if (child == null || child == _block.transform || !child.gameObject.activeInHierarchy) continue;
                // A bundle is hardware for a joint, never another socket locator.
                if (child.name == RootName || (_root != null && child.IsChildOf(_root))) continue;
                string name = child.name;
                if (HasPrefix(name, liquid)) { _ports.Add(child); _portFamilies.Add(PipeFamily.Liquid); }
                else if (HasPrefix(name, gas)) { _ports.Add(child); _portFamilies.Add(PipeFamily.Gas); }
            }
        }

        // ── Joint selection ──────────────────────────────────────────────────

        /// <summary>
        /// The one joint rule, from the machine side: the pipe end with the tightest, straightest
        /// aim at a socket of this family. A socket that the flange does not actually face, or
        /// one further away than a hand-span, is not a joint and draws nothing.
        /// </summary>
        private bool TryChoosePort(PipeFamily family, WaterPipe pipe,
            out Vector3 portPos, out Vector3 portOut, out Vector3 flangePos, out Vector3 flangeOut)
        {
            portPos = Vector3.zero;
            portOut = Vector3.zero;
            flangePos = Vector3.zero;
            flangeOut = Vector3.zero;
            float best = float.MaxValue;
            bool found = false;

            for (int i = 0; i < _ports.Count; i++)
            {
                if (_portFamilies[i] != family) continue;
                Transform port = _ports[i];
                if (port == null) continue;
                Vector3 fallback = (port.position - transform.position).normalized;
                Vector3 outward = MaritimePorts.PortOutwardWorld(port, fallback);
                if (outward.sqrMagnitude < 1e-6f) continue;
                // 21.7.1 — the mouth, so the plate lands on the wall the snap seated onto.
                Vector3 mouth = MaritimePorts.SocketMouth(_block, port, outward);

                for (int p = 0; p < PipeSnap.MaxPorts; p++)
                {
                    if (!PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                    if (!ManifoldBundles.Aims(pos, normal, mouth, outward, out float score)) continue;
                    if (PipeSnap.IsPortMated(pos, pipe)) continue;
                    if (score >= best) continue;
                    best = score;
                    found = true;
                    portPos = mouth;
                    portOut = outward;
                    flangePos = pos;
                    flangeOut = normal;
                }
            }
            return found;
        }

        /// <inheritdoc cref="TryChoosePort(PipeFamily,WaterPipe,out Vector3,out Vector3,out Vector3,out Vector3)"/>
        private bool TryChoosePort(PipeFamily family, GasPipe pipe,
            out Vector3 portPos, out Vector3 portOut, out Vector3 flangePos, out Vector3 flangeOut)
        {
            portPos = Vector3.zero;
            portOut = Vector3.zero;
            flangePos = Vector3.zero;
            flangeOut = Vector3.zero;
            float best = float.MaxValue;
            bool found = false;

            for (int i = 0; i < _ports.Count; i++)
            {
                if (_portFamilies[i] != family) continue;
                Transform port = _ports[i];
                if (port == null) continue;
                Vector3 fallback = (port.position - transform.position).normalized;
                Vector3 outward = MaritimePorts.PortOutwardWorld(port, fallback);
                if (outward.sqrMagnitude < 1e-6f) continue;
                // 21.7.1 — the mouth, so the plate lands on the wall the snap seated onto.
                Vector3 mouth = MaritimePorts.SocketMouth(_block, port, outward);

                for (int p = 0; p < PipeSnap.MaxPorts; p++)
                {
                    if (!PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                    if (!ManifoldBundles.Aims(pos, normal, mouth, outward, out float score)) continue;
                    if (PipeSnap.IsPortMated(pos, pipe)) continue;
                    if (score >= best) continue;
                    best = score;
                    found = true;
                    portPos = mouth;
                    portOut = outward;
                    flangePos = pos;
                    flangeOut = normal;
                }
            }
            return found;
        }

        /// <summary>
        /// The joint for a service the block publishes no socket for: the wall face the pipe's
        /// own open flange really ends on. Gated on the plumbing network's own answer, so a pipe
        /// that merely lies near a hull never sprouts hardware it is not connected through.
        /// </summary>
        private bool TryChooseWallFitting(WaterPipe pipe,
            out Vector3 portPos, out Vector3 portOut, out Vector3 flangePos, out Vector3 flangeOut)
            => TryWallFitting(_block, PipeFamily.Liquid, pipe,
                out portPos, out portOut, out flangePos, out flangeOut);

        private bool TryChooseWallFitting(GasPipe pipe,
            out Vector3 portPos, out Vector3 portOut, out Vector3 flangePos, out Vector3 flangeOut)
            => TryWallFitting(_block, PipeFamily.Gas, pipe,
                out portPos, out portOut, out flangePos, out flangeOut);

        /// <summary>One network-gated wall test shared by discovery and drawing.</summary>
        internal static bool TryWallFitting(GridBlock block, PipeFamily family, Object pipe,
            out Vector3 portPos, out Vector3 portOut, out Vector3 flangePos, out Vector3 flangeOut)
        {
            portPos = Vector3.zero;
            portOut = Vector3.zero;
            flangePos = Vector3.zero;
            flangeOut = Vector3.zero;
            WaterPipe water = pipe as WaterPipe;
            GasPipe gas = pipe as GasPipe;
            if (block == null || (family == PipeFamily.Liquid ? water == null : gas == null)) return false;
            var grid = block.Grid;
            if (grid == null) return false;

            GridBlock pipeBlock = family == PipeFamily.Liquid ? water.GetGridBlock() : gas.GetGridBlock();
            if (pipeBlock == null || pipeBlock == block) return false;
            float cs = grid.gridSize.CellSize();
            bool linked = family == PipeFamily.Liquid
                ? GridLiquidNetwork.BlocksAreLiquidLinked(block, pipeBlock, cs)
                : GridGasNetwork.BlocksAreGasLinked(block, pipeBlock, cs);
            if (!linked) return false;

            float best = float.MaxValue;
            bool found = false;
            for (int p = 0; p < PipeSnap.MaxPorts; p++)
            {
                Vector3 pos = Vector3.zero;
                Vector3 normal = Vector3.zero;
                bool hasPose;
                if (family == PipeFamily.Gas)
                    hasPose = PipeSnap.TryGetPortPose(gas, p, out pos, out normal, out _);
                else
                    hasPose = PipeSnap.TryGetPortPose(water, p, out pos, out normal, out _);
                if (!hasPose) continue;
                if (PipeSnap.IsPortMated(pos, pipe)) continue;
                Vector3 outward = -normal;                       // away from the block it faces
                if (outward.sqrMagnitude < 1e-6f) continue;

                float reach = MaritimePorts.WallReach(block, pos, outward);
                if (reach > 0.02f) continue;                     // flange inside the hull
                float gap = -reach;
                if (gap > ManifoldBundles.BridgeLimit) continue;  // too far to be this block's face
                if (gap >= best) continue;

                best = gap;
                found = true;
                portPos = pos + outward * reach;                  // the point on the wall
                portOut = outward;
                flangePos = pos;
                flangeOut = normal;
            }
            return found;
        }

        // ── Geometry ─────────────────────────────────────────────────────────

        private void Build(Object owner, PipeFamily family, LiquidType? liquid, GasType? gas,
            Vector3 portPos, Vector3 portOut, Vector3 flangePos, Vector3 flangeOut)
        {
            // 21.7.5 - the plunger stack is deleted. The old build seated the wall
            // plate at WallStandOff(portPos) and only drew the spool when the flange
            // span happened to survive the double-stack guard, so a normally seated
            // pipe got two floating plate rings, a black gasket slit and the bare
            // marker nipple between them (the tank playtest shot). The joint is now
            // ONE heavy standard assembly, identical on tanks and engines:
            //   bolted wall plate (sunk 0.020 m into the wall) + gasket + a
            //   constant-diameter spool at 1.10x the family barrel radius +
            //   stainless ferrule clamps + muted service band, closing face-to-face
            //   on the pipe's own flange (with its own bolted plate + gasket when
            //   the span has room for a second stack).
            // The variable-port boss (MaritimeVariablePorts / GridTankVariablePorts)
            // is the mating half of the same standard: its 1.12x weld-neck sleeves
            // the spool start, so boss and bundle read as one fitting, never two
            // mechanisms colliding. The seat is clamped so the spool ALWAYS has
            // room whenever the flange stands clear of the plate stack - a drawn
            // joint can never degrade to floating rings again.
            if (_block == null) return;
            Transform host = _block.transform;
            if (host == null) return;

            Vector3 d = portOut.sqrMagnitude > 1e-6f ? portOut.normalized : Vector3.up;
            Vector3 pipeAxis = flangeOut.sqrMagnitude > 1e-6f ? flangeOut.normalized : -d;

            float along = Vector3.Dot(flangePos - portPos, d);
            if (along > ManifoldBundles.BridgeLimit) return;

            float wall = WallStandOff(portPos, d);

            // Everything below is authored in the block's own space, so a rotated or tilted
            // hull carries its hoses with it instead of double-transforming them.
            Vector3 localPort = host.InverseTransformPoint(portPos);
            Vector3 localFlange = host.InverseTransformPoint(flangePos);
            Vector3 localD = host.InverseTransformDirection(d).normalized;
            Vector3 localPipeAxis = host.InverseTransformDirection(pipeAxis).normalized;

            float localAlong = Vector3.Dot(localFlange - localPort, localD);

            float barrel = LiquidPipeMeshBuilder.BarrelRadiusFor(family);
            float plateOuter = LiquidPipeMeshBuilder.FlangeOuterFor(family) * PlateOuterOfFlange;
            float plateBore = barrel * PlateBoreOfBarrel;
            float plateThick = LiquidPipeMeshBuilder.FlangeThicknessFor(family) * PlateThicknessOfFlange;
            float gasketOuter = plateOuter * GasketOuterOfPlate;

            float stackLength = GasketThickness + plateThick;
            // The plate hugs the block it bolts to: it sits on the exterior wall, or on the
            // socket boss when that boss stands proud of it, and never inside the hull -
            // clamped so the plate stack can never push the spool out of existence.
            float localSeatDist = Mathf.Max(wall, ManifoldBundles.WallClearance);
            float maxSeat = localAlong - stackLength - MinCollarLength;
            if (maxSeat > ManifoldBundles.WallClearance)
                localSeatDist = Mathf.Min(localSeatDist, maxSeat);

            Vector3 seat = localPort + localD * localSeatDist;
            float collarStart = localSeatDist + stackLength;
            float collarEnd = localAlong;
            // A second plate stack only goes on the pipe's own flange when there is room for it
            // AND for a collar beyond it; otherwise the spool runs straight to the flange and
            // the joint closes face-to-face with no air gap.
            if (collarEnd - collarStart - stackLength >= MinCollarLength + DoubleStackGuard)
                collarEnd -= stackLength;
            bool drawCollar = collarEnd - collarStart >= MinCollarLength;

            ServiceTint(family, liquid, gas, out Color shellColor, out Color bandColor);
            Material[] shared = LiquidPipeMeshBuilder.GetSharedMaterials(shellColor, bandColor, false, family);
            if (shared == null || shared.Length <= LiquidPipeMeshBuilder.BandSubmesh) return;
            Material shellMat = shared[LiquidPipeMeshBuilder.ShellSubmesh];
            Material trimMat = shared[LiquidPipeMeshBuilder.TrimSubmesh];
            Material gasketMat = shared[LiquidPipeMeshBuilder.GasketSubmesh];
            Material bandMat = shared[LiquidPipeMeshBuilder.BandSubmesh];

            EnsureRoot();
            if (_root == null) return;

            var line = new GameObject(LineName);
            line.transform.SetParent(_root, false);
            var tag = line.AddComponent<ManifoldLineTag>();
            tag.Owner = owner;
            tag.ServiceKey = ManifoldBundles.ServiceKey(family, liquid, gas);
            tag.Service = ServiceLabel(family, liquid, gas);
            _lines.Add(line);

            // Block end: heavy bolted bulkhead mounting plate seated solidly into the wall face
            // (extended WallEmbedDepth into the hull so beveled/curved/tilted faces never show
            // daylight gaps), with evenly spaced perimeter hex bolts.
            int plateSides = family == PipeFamily.Gas ? GasPlateSides : PlateSides;
            int boltCount = family == PipeFamily.Gas ? 6 : 8;
            float wallPlateThick = plateThick + WallEmbedDepth;
            Vector3 wallPlateCentre = seat + localD * (wallPlateThick * 0.5f - WallEmbedDepth);
            Mesh plates = MakeRing(plateOuter, plateBore * 0.92f, wallPlateThick, plateSides,
                wallPlateCentre, localD);
            plates = Combine(plates, MakeBoltRing(plateOuter, plateBore, boltCount,
                seat + localD * (plateThick + 0.004f), localD));

            Mesh gaskets = MakeRing(gasketOuter, plateBore * 0.96f, GasketThickness, plateSides,
                seat + localD * (plateThick + GasketThickness * 0.5f), localD);

            // Pipe end: matching circular flange & tight rubber gasket seated face-to-face
            // against the pipe's own rear flange when span allows.
            if (collarEnd < localAlong - 1e-4f)
            {
                plates = Combine(plates,
                    MakeRing(plateOuter, plateBore * 0.92f, plateThick, plateSides,
                        localFlange + localPipeAxis * (GasketThickness + plateThick * 0.5f), localPipeAxis));
                plates = Combine(plates, MakeBoltRing(plateOuter, plateBore, boltCount,
                    localFlange + localPipeAxis * (GasketThickness + plateThick + 0.004f), localPipeAxis));
                gaskets = Combine(gaskets,
                    MakeRing(gasketOuter, plateBore * 0.96f, GasketThickness, plateSides,
                        localFlange + localPipeAxis * (GasketThickness * 0.5f), localPipeAxis));
            }

            Mesh collar = null;
            Mesh clamp = null;
            Mesh serviceBand = null;
            if (drawCollar)
            {
                Vector3 from = localPort + localD * collarStart;
                Vector3 straightTo = localPort + localD * collarEnd;
                Vector3 offset = localFlange - straightTo;
                bool straightRun = offset.sqrMagnitude <= barrel * barrel * StraightLateralTolerance;
                Vector3 to = straightRun
                    ? straightTo
                    : localFlange + localPipeAxis * (collarEnd < localAlong - 1e-4f ? stackLength : 0f);
                float straight = collarEnd - collarStart;
                float span = Vector3.Distance(from, to);
                Vector3 c1;
                Vector3 c2;
                Vector3 midPoint;
                Vector3 midTangent;
                if (straightRun)
                {
                    c1 = from + localD * (straight / 3f);
                    c2 = to - localD * (straight / 3f);
                    midPoint = from + localD * (straight * 0.5f);
                    midTangent = localD;
                }
                else
                {
                    float approach = Mathf.Min(ApproachLength, span * 0.40f);
                    c1 = from + localD * approach;
                    c2 = to + localPipeAxis * approach;
                    CubicPointTangent(from, c1, c2, to, 0.5f, out midPoint, out midTangent);
                }

                // Both straight spools and bent harnesses use a constant-diameter sweep matched
                // to the pipe family's own barrel radius (zero skinny straw neck).
                int sweepSides = family == PipeFamily.Gas ? GasPlateSides : SweepSides;
                collar = EngineWorksMeshBuilder.MakeSweptCubic(from, c1, c2, to,
                    barrel * CollarBoreOfBarrel, SweepSteps, sweepSides, false);
                if (midTangent.sqrMagnitude < 1e-8f) midTangent = localD;
                midTangent.Normalize();

                // Stainless ferrules / compression collars seated tightly at both ends.
                clamp = MakeRing(barrel * ClampOuterOfBarrel, barrel * CollarBoreOfBarrel * 0.98f,
                    ClampThickness, plateSides, from + localD * (ClampThickness * 0.5f), localD);
                Vector3 endDir = straightRun ? localD : -localPipeAxis;
                clamp = Combine(clamp, MakeRing(barrel * ClampOuterOfBarrel, barrel * CollarBoreOfBarrel * 0.98f,
                    ClampThickness, plateSides, to - endDir * (ClampThickness * 0.5f), endDir));
                if (span > barrel * 5f)
                {
                    clamp = Combine(clamp, MakeRing(barrel * ClampOuterOfBarrel,
                        barrel * CollarBoreOfBarrel * 0.98f, ClampThickness, plateSides,
                        midPoint, midTangent));
                }

                // Flush painted service collar band wrapped tightly around the spool center.
                Vector3 bandPoint = straightRun
                    ? from + localD * (straight * 0.50f)
                    : CubicPoint(from, c1, c2, to, 0.50f);
                serviceBand = MakeRing(barrel * 1.17f, barrel * CollarBoreOfBarrel * 0.99f,
                    Mathf.Clamp(span * 0.28f, 0.024f, 0.085f), plateSides, bandPoint, midTangent);
            }

            if (collar != null) Attach(line.transform, CollarName, collar, shellMat, false);
            Attach(line.transform, PlatesName, plates, trimMat, true);
            Attach(line.transform, GasketsName, gaskets, gasketMat, true);
            if (clamp != null) Attach(line.transform, ClampName, clamp, trimMat, true);
            if (serviceBand != null) Attach(line.transform, BandName, serviceBand, bandMat, true);
        }

        /// <summary>
        /// How far the block's own exterior wall sits in front of a socket mouth, along the
        /// socket axis. A socket authored flush returns zero; a socket recessed inside the
        /// hull returns its depth, so the mounting plate is pushed out to the wall it bolts to.
        /// </summary>
        private float WallStandOff(Vector3 portPos, Vector3 outward)
        {
            if (_block == null) return ManifoldBundles.WallClearance;

            // 21.7.1 — measured from the block's own rendered body, never from its grid cell
            // face. A 2.45 m tank in a 2.5 m cell has 25 mm of cell past its wall; a 1 m machine
            // in that same cell has 0.75 m, which is how a bundle plate used to float in space
            // beside the hull it was bolted to.
            float reach = MaritimePorts.WallReach(_block, portPos, outward);
            return Mathf.Max(reach, 0f) + ManifoldBundles.WallClearance;
        }



        private static Vector3 CubicPoint(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float u = 1f - t;
            return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
        }

        private static void CubicPointTangent(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
            float t, out Vector3 point, out Vector3 tangent)
        {
            float u = 1f - t;
            point = u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
            tangent = 3f * u * u * (p1 - p0) + 6f * u * t * (p2 - p1) + 3f * t * t * (p3 - p2);
        }

        private void EnsureRoot()
        {
            if (_root != null) return;
            var go = new GameObject(RootName);
            go.transform.SetParent(transform, false);
            _root = go.transform;
        }

        private static void Attach(Transform parent, string name, Mesh mesh, Material material, bool smallPart)
        {
            if (mesh == null || material == null) return;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            // A plate, a gasket or a clamp is small hardware: it neither casts nor receives,
            // so a finished hull is not carrying forty extra shadow casters.
            renderer.shadowCastingMode = smallPart ? ShadowCastingMode.Off : ShadowCastingMode.On;
            renderer.receiveShadows = !smallPart;
        }

        private void ClearLines()
        {
            for (int i = 0; i < _lines.Count; i++)
                if (_lines[i] != null) DestroyLine(_lines[i]);
            _lines.Clear();
        }

        private static void DestroyLine(GameObject line)
        {
            var filters = line.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                if (filters[i] == null) continue;
                Mesh mesh = filters[i].sharedMesh;
                filters[i].sharedMesh = null;
                if (mesh != null) DestroyImmediateSafe(mesh);
            }
            DestroyImmediateSafe(line);
        }

        private static void DestroyImmediateSafe(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        // ── Service colour ───────────────────────────────────────────────────
        // The bundle's own collar palette. The pipe body keeps its family colours; a hose
        // reads which fluid is actually in it, which is the whole point of dressing a line.

        private static string ServiceLabel(PipeFamily family, LiquidType? liquid, GasType? gas)
        {
            if (liquid.HasValue) return liquid.Value.DisplayName();
            if (gas.HasValue) return gas.Value.ToString();
            return family.ToString();
        }

        private static void ServiceTint(PipeFamily family, LiquidType? liquid, GasType? gas,
            out Color shell, out Color band)
        {
            if (!liquid.HasValue)
            {
                shell = new Color(0.20f, 0.24f, 0.28f);
                band = new Color(0.44f, 0.56f, 0.62f);
                return;
            }

            switch (liquid.Value)
            {
                case LiquidType.Water:
                    shell = new Color(0.16f, 0.24f, 0.34f);
                    band = new Color(0.32f, 0.48f, 0.62f);
                    return;
                case LiquidType.MarineEngineCoolant:
                    shell = new Color(0.16f, 0.27f, 0.27f);
                    band = new Color(0.30f, 0.50f, 0.46f);
                    return;
                case LiquidType.Gasoline:
                case LiquidType.Kerosene:
                case LiquidType.Diesel:
                case LiquidType.MarineGasOil:
                case LiquidType.HeavyFuelOil:
                case LiquidType.Lpg:
                case LiquidType.Biofuel:
                case LiquidType.LiquidFuel:
                    shell = new Color(0.22f, 0.18f, 0.13f);
                    band = new Color(0.64f, 0.46f, 0.18f);
                    return;
                default:
                    shell = family == PipeFamily.Gas ? new Color(0.20f, 0.24f, 0.28f) : new Color(0.19f, 0.21f, 0.23f);
                    band = family == PipeFamily.Gas ? new Color(0.44f, 0.56f, 0.62f) : new Color(0.46f, 0.48f, 0.50f);
                    return;
            }
        }

        // ── Small mesh helpers ───────────────────────────────────────────────
        // A plate and a gasket ring are hardware, not pipe: they are built here, from the
        // same positive radii, and never from an authored constant.

        private static Mesh MakeRing(float outer, float inner, float thickness, int sides,
            Vector3 centre, Vector3 axis)
        {
            axis = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.up;
            Vector3 up = Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            Vector3 u = Vector3.Cross(axis, up).normalized * outer;
            Vector3 w = Vector3.Cross(axis, u).normalized * outer;
            Vector3 ui = Vector3.Cross(axis, up).normalized * inner;
            Vector3 wi = Vector3.Cross(axis, u).normalized * inner;
            Vector3 half = axis * (thickness * 0.5f);

            int rings = 5;
            var verts = new Vector3[sides * rings];
            var tris = new int[sides * (rings - 1) * 6];
            int v = 0;
            for (int r = 0; r < rings; r++)
            {
                bool innerRing = r == 1 || r == 2;
                float dir = (r == 0 || r == 4 || r == 1) ? -1f : 1f;
                for (int s = 0; s < sides; s++)
                {
                    float t = (s / (float)sides) * Mathf.PI * 2f;
                    float ct = Mathf.Cos(t);
                    float st = Mathf.Sin(t);
                    Vector3 radial = innerRing ? ui * ct + wi * st : u * ct + w * st;
                    verts[v++] = centre + radial + half * dir;
                }
            }

            int ti = 0;
            for (int r = 0; r < rings - 1; r++)
            {
                int a0 = r * sides;
                int b0 = (r + 1) * sides;
                for (int s = 0; s < sides; s++)
                {
                    int s1 = (s + 1) % sides;
                    tris[ti++] = a0 + s; tris[ti++] = b0 + s; tris[ti++] = b0 + s1;
                    tris[ti++] = a0 + s; tris[ti++] = b0 + s1; tris[ti++] = a0 + s1;
                }
            }

            var mesh = new Mesh { name = "ManifoldRing" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh MakeBoltRing(float plateOuter, float plateBore, int count,
            Vector3 centre, Vector3 axis)
        {
            if (count <= 0) return null;
            axis = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.up;
            Vector3 up = Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            Vector3 u = Vector3.Cross(axis, up).normalized;
            Vector3 w = Vector3.Cross(axis, u).normalized;
            float ringRadius = Mathf.Lerp(plateBore, plateOuter, 0.58f);
            float boltOuter = Mathf.Clamp((plateOuter - plateBore) * 0.24f, 0.008f, 0.022f);
            float boltThick = boltOuter * 0.85f;

            Mesh combined = null;
            for (int i = 0; i < count; i++)
            {
                float a = (i / (float)count) * Mathf.PI * 2f;
                Vector3 pos = centre + (u * Mathf.Cos(a) + w * Mathf.Sin(a)) * ringRadius;
                combined = Combine(combined, MakeRing(boltOuter, 0.001f, boltThick, 6, pos, axis));
            }
            return combined;
        }

        private static Mesh Combine(Mesh first, Mesh second)
        {
            if (first == null) return second;
            if (second == null) return first;
            var combine = new CombineInstance[2];
            combine[0].mesh = first;
            combine[0].transform = Matrix4x4.identity;
            combine[1].mesh = second;
            combine[1].transform = Matrix4x4.identity;
            var merged = new Mesh { name = "ManifoldParts" };
            merged.CombineMeshes(combine, true, false);
            merged.RecalculateNormals();
            merged.RecalculateBounds();
            DestroyImmediateSafe(first);
            DestroyImmediateSafe(second);
            return merged;
        }

        private static bool HasPrefix(string name, string[] prefixes)
        {
            if (string.IsNullOrEmpty(name) || prefixes == null) return false;
            for (int i = 0; i < prefixes.Length; i++)
                if (name.StartsWith(prefixes[i], System.StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>Which pipe owns a drawn line, so a sever tears down exactly that hose.</summary>
    public sealed class ManifoldLineTag : MonoBehaviour
    {
        public Object Owner;
        public string Service;
        /// <summary>Packed service identity, so a redraw compares two ints, not two strings.</summary>
        public int ServiceKey;
    }

    /// <summary>
    /// The one owner of every bundle in the world. Blocks are discovered from the pipe side,
    /// so a hose only ever exists where an open flange is genuinely aimed at a block's own
    /// socket, and this class also owns what counts as a joint at all.
    /// </summary>
    public static class ManifoldBundles
    {
        /// <summary>Every plate stands at least this far proud of the block's exterior wall.</summary>
        internal const float WallClearance = 0.004f;

        /// <summary>
        /// How much further than the joint itself a socket locator may be found. A locator on a
        /// large hull can sit well inside the body it names, so the search must be wider than the
        /// joint; only the mouth measurement decides whether the joint is real.
        /// </summary>
        private const float LocatorScanAllowance = 1.40f;
        /// <summary>The furthest hand-span this owner will dress between flange and socket.</summary>
        internal const float BridgeLimit = 0.90f;
        /// <summary>Lateral slack allowed between a flange and the socket axis it aims at.</summary>
        internal const float LayoutTolerance = 0.24f;
        /// <summary>A flange must face its socket at least this squarely (dot, opposing).</summary>
        internal const float FacingDot = -0.35f;

        private static readonly Dictionary<GridBlock, ManifoldBundleHost> s_hosts =
            new Dictionary<GridBlock, ManifoldBundleHost>(32);
        private static int s_restoreDepth;
        internal static bool s_restoreSuspended => s_restoreDepth > 0;

        internal static void BeginRestore() => s_restoreDepth++;
        internal static void EndRestore()
        {
            if (s_restoreDepth > 0) s_restoreDepth--;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_restoreDepth = 0;
            s_hosts.Clear();
            s_cells.Clear();
            s_rebuild.Clear();
            s_rebuildSet.Clear();
        }

        /// <summary>
        /// The one joint test: is a pipe flange in front of a socket, close enough, and facing
        /// it? Shared by the draw path and by block discovery so both answer identically.
        /// </summary>
        internal static bool Aims(Vector3 flangePos, Vector3 flangeOut,
            Vector3 portPos, Vector3 portOut, out float score)
        {
            score = float.MaxValue;
            if (flangeOut.sqrMagnitude < 1e-6f || portOut.sqrMagnitude < 1e-6f) return false;

            Vector3 d = portOut.normalized;
            Vector3 to = flangePos - portPos;
            float along = Vector3.Dot(to, d);
            if (along < -0.02f || along > BridgeLimit) return false;

            Vector3 lateral = to - d * along;
            float lateralSqr = lateral.sqrMagnitude;
            if (lateralSqr > LayoutTolerance * LayoutTolerance) return false;

            if (Vector3.Dot(flangeOut.normalized, d) > FacingDot) return false;

            score = along * along + lateralSqr;
            return true;
        }

        /// <summary>Packed service identity for a redraw comparison.</summary>
        internal static int ServiceKey(PipeFamily family, LiquidType? liquid, GasType? gas)
        {
            int key = (int)family << 24;
            if (liquid.HasValue) key ^= ((int)liquid.Value + 1);
            if (gas.HasValue) key ^= ((int)gas.Value + 1) << 12;
            return key;
        }

        /// <summary>
        /// A topology change happened here. Every pipe in range re-states which block it is
        /// seated on, and that block's bundle is rebuilt from the answer.
        /// </summary>
        public static void NotifyTopologyChanged(Vector3 position, float radius)
        {
            if (radius <= 0f) return;
            float sqrRadius = radius * radius;

            s_rebuild.Clear();
            s_rebuildSet.Clear();
            RebuildNear(WaterPipe.All, position, sqrRadius);
            RebuildNear(GasPipe.All, position, sqrRadius);
            for (int i = 0; i < s_rebuild.Count; i++)
            {
                var host = HostFor(s_rebuild[i]);
                if (host == null) continue;
                host.MarkDirty();
                host.FlushIfDirty();
            }
            s_rebuild.Clear();
            s_rebuildSet.Clear();
        }

        /// <summary>Restate one block after its procedural fittings or footprint changed.</summary>
        public static void NotifyBlockChanged(GridBlock block)
        {
            if (block == null) return;
            // A rebuild only invalidates a bundle that already exists; it must not create
            // empty hosts for engines which have never been plumbed.
            var host = Find(block);
            if (host == null) return;
            host.MarkDirty();
            host.FlushIfDirty();
        }

        /// <summary>
        /// One pipe was placed, re-shaped or rotated. This is the seam that used to be missing:
        /// the bundle used to be redrawn only from the retired PipeVisualBuilder that a placed
        /// pipe destroys, so a shaped run never asked for its hardware at all.
        /// </summary>
        public static void NotifyPipeChanged(WaterPipe pipe)
        {
            if (pipe == null) return;
            if (!WaterPipe.All.Contains(pipe)) return; // a placement ghost is a preview, not a run
            GridBlock block = SeatedBlock(pipe);
            if (block == null) return;
            var host = HostFor(block);
            if (host == null) return;
            host.MarkDirty();
            host.FlushIfDirty();
        }

        /// <summary>
        /// Every host re-states its lines against the world as it stands now. Used once after a
        /// restore, where hulls, fittings and pipes each arrive in their own order: a host built
        /// while its engine's fuel fitting had not been re-materialised yet has no line to draw,
        /// and nothing would ever ask it again.
        /// </summary>
        public static void RebuildAll()
        {
            if (s_restoreSuspended) return;
            s_rebuild.Clear();
            s_rebuildSet.Clear();
            foreach (var pair in s_hosts)
            {
                if (pair.Value == null || pair.Key == null || !s_rebuildSet.Add(pair.Key)) continue;
                s_rebuild.Add(pair.Key);
            }
            // A grid pipe can restore before its engine. Those early pipes had no host to
            // revisit, so rediscover their seated block from the live pipe registries too.
            for (int i = 0; i < WaterPipe.All.Count; i++)
            {
                WaterPipe pipe = WaterPipe.All[i];
                if (pipe == null) continue;
                GridBlock block = SeatedBlock(pipe);
                if (block == null || !s_rebuildSet.Add(block)) continue;
                s_rebuild.Add(block);
            }
            for (int i = 0; i < GasPipe.All.Count; i++)
            {
                GasPipe pipe = GasPipe.All[i];
                if (pipe == null) continue;
                GridBlock block = SeatedBlock(pipe);
                if (block == null || !s_rebuildSet.Add(block)) continue;
                s_rebuild.Add(block);
            }
            for (int i = 0; i < s_rebuild.Count; i++)
            {
                var host = HostFor(s_rebuild[i]);
                if (host == null) continue;
                host.MarkDirty();
                host.FlushIfDirty();
            }
            s_rebuild.Clear();
            s_rebuildSet.Clear();
        }

        /// <inheritdoc cref="NotifyPipeChanged(WaterPipe)"/>
        public static void NotifyPipeChanged(GasPipe pipe)
        {
            if (pipe == null) return;
            if (!GasPipe.All.Contains(pipe)) return;
            GridBlock block = SeatedBlock(pipe);
            if (block == null) return;
            var host = HostFor(block);
            if (host == null) return;
            host.MarkDirty();
            host.FlushIfDirty();
        }

        /// <summary>
        /// The fluid in one run changed type. The line keeps its mesh and takes the new shared
        /// materials, so a service change costs no geometry.
        /// </summary>
        public static void NotifyServiceChanged(WaterPipe pipe)
        {
            if (pipe == null) return;
            foreach (var pair in s_hosts)
            {
                var host = pair.Value;
                if (host == null) continue;
                host.Retint(pipe, PipeFamily.Liquid, pipe.carriedFluid, null);
            }
        }

        /// <inheritdoc cref="NotifyServiceChanged(WaterPipe)"/>
        public static void NotifyServiceChanged(GasPipe pipe)
        {
            if (pipe == null) return;
            foreach (var pair in s_hosts)
            {
                var host = pair.Value;
                if (host == null) continue;
                host.Retint(pipe, PipeFamily.Gas, null, pipe.carriedGas);
            }
        }

        /// <summary>A severed or removed pipe tears down its own hose, and nothing else.</summary>
        public static void NotifySevered(Object pipe)
        {
            if (pipe == null) return;
            // ReleaseLineFor destroys only the line owned by this pipe. Rebuilding the
            // whole host here used to dispose and recreate every neighbouring line too.
            foreach (var pair in s_hosts)
                if (pair.Value != null) pair.Value.ReleaseLineFor(pipe);
        }

        /// <summary>Disposes a block's bundle; called when the block leaves the world.</summary>
        public static void Release(GridBlock block)
        {
            if (block == null) return;
            ManifoldBundleHost host = Find(block);
            if (host == null) return;
            host.Dispose();
            s_hosts.Remove(block);
        }

        private static void RebuildNear(List<WaterPipe> pipes, Vector3 position, float sqrRadius)
        {
            for (int i = 0; i < pipes.Count; i++)
            {
                WaterPipe pipe = pipes[i];
                if (pipe == null) continue;
                if ((pipe.transform.position - position).sqrMagnitude > sqrRadius) continue;
                GridBlock block = SeatedBlock(pipe);
                if (block == null) continue;
                if (!s_rebuildSet.Add(block)) continue;
                s_rebuild.Add(block);
            }
        }

        private static void RebuildNear(List<GasPipe> pipes, Vector3 position, float sqrRadius)
        {
            for (int i = 0; i < pipes.Count; i++)
            {
                GasPipe pipe = pipes[i];
                if (pipe == null) continue;
                if ((pipe.transform.position - position).sqrMagnitude > sqrRadius) continue;
                GridBlock block = SeatedBlock(pipe);
                if (block == null) continue;
                if (!s_rebuildSet.Add(block)) continue;
                s_rebuild.Add(block);
            }
        }

        /// <summary>
        /// The block this pipe is actually plumbed to, or null. A pipe mounted on the machine
        /// itself answers directly; otherwise the nearest fluid block whose own socket the run
        /// is aimed at wins. Nothing is inferred from proximity alone.
        /// </summary>
        private static GridBlock SeatedBlock(WaterPipe pipe)
        {
            GridBlock owner = pipe.GetGridBlock();
            if (owner != null && IsFluidBlock(owner)) return owner;
            var grid = owner != null ? owner.Grid : null;
            if (grid == null) return null;
            return NearestAimedBlock(grid, pipe);
        }

        private static GridBlock SeatedBlock(GasPipe pipe)
        {
            GridBlock owner = pipe.GetGridBlock();
            if (owner != null && IsFluidBlock(owner)) return owner;
            var grid = owner != null ? owner.Grid : null;
            if (grid == null) return null;
            return NearestAimedBlock(grid, pipe);
        }

        private static GridBlock NearestAimedBlock(GridEntity grid, WaterPipe pipe)
        {
            float cellSize = grid.gridSize.CellSize();
            float reach = BridgeLimit + cellSize * 1.5f;
            float sqrReach = reach * reach;
            Vector3 from = pipe.transform.position;
            GridBlock best = null;
            float bestScore = float.MaxValue;

            s_cells.Clear();
            // AllBlocks includes precision attachments as well as structural blocks. Do not
            // feed detail-lattice coordinates into OccupiedCells: that registry is the
            // structural lattice and its keys have different units and rotation rules.
            foreach (var block in grid.AllBlocks) s_cells.Add(block);
            for (int i = 0; i < s_cells.Count; i++)
            {
                GridBlock block = s_cells[i];
                if (block == null || !IsFluidBlock(block)) continue;
                // An engine can present a fitting on any occupied footprint cell, not just
                // its anchor. Tanks retain the original anchor-distance candidate filter.
                if (block is not GridCustomEngine
                    && (block.transform.position - from).sqrMagnitude > sqrReach) continue;
                if (!AimedAt(block, pipe, out float score)) continue;
                if (score >= bestScore) continue;
                bestScore = score;
                best = block;
            }
            s_cells.Clear();
            return best;
        }

        private static GridBlock NearestAimedBlock(GridEntity grid, GasPipe pipe)
        {
            float cellSize = grid.gridSize.CellSize();
            float reach = BridgeLimit + cellSize * 1.5f;
            float sqrReach = reach * reach;
            Vector3 from = pipe.transform.position;
            GridBlock best = null;
            float bestScore = float.MaxValue;

            s_cells.Clear();
            // Use the same unified block enumeration as the liquid path so a precision-
            // attached gas fitting is discoverable without aliasing detail cells into the
            // structural occupancy registry.
            foreach (var block in grid.AllBlocks) s_cells.Add(block);
            for (int i = 0; i < s_cells.Count; i++)
            {
                GridBlock block = s_cells[i];
                if (block == null || !IsFluidBlock(block)) continue;
                // An engine can present a fitting on any occupied footprint cell, not just
                // its anchor. Tanks retain the original anchor-distance candidate filter.
                if (block is not GridCustomEngine
                    && (block.transform.position - from).sqrMagnitude > sqrReach) continue;
                if (!AimedAt(block, pipe, out float score)) continue;
                if (score >= bestScore) continue;
                bestScore = score;
                best = block;
            }
            s_cells.Clear();
            return best;
        }

        private static bool IsLinkedToBlock(GridBlock block, WaterPipe pipe)
        {
            if (block == null || pipe == null) return false;
            GridBlock owner = pipe.GetGridBlock();
            if (owner == block) return true;
            if (owner == null || block.Grid == null || owner.Grid != block.Grid) return false;
            return GridLiquidNetwork.BlocksAreLiquidLinked(block, owner, block.Grid.gridSize.CellSize());
        }

        private static bool IsLinkedToBlock(GridBlock block, GasPipe pipe)
        {
            if (block == null || pipe == null) return false;
            GridBlock owner = pipe.GetGridBlock();
            if (owner == block) return true;
            if (owner == null || block.Grid == null || owner.Grid != block.Grid) return false;
            return GridGasNetwork.BlocksAreGasLinked(block, owner, block.Grid.gridSize.CellSize());
        }

        private static bool AimedAt(GridBlock block, WaterPipe pipe, out float score)
        {
            score = float.MaxValue;
            if (!IsLinkedToBlock(block, pipe)) return false;
            for (int p = 0; p < PipeSnap.MaxPorts; p++)
            {
                if (!PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                // The locator scan is generous because a locator can sit deep inside a large
                // body; the geometry test below is what decides, and it measures the mouth.
                Transform port = MaritimePorts.FindNearest(block.transform,
                    MaritimePorts.LiquidPrefixes, pos, BridgeLimit + LocatorScanAllowance);
                if (port == null) continue;
                Vector3 fallback = (port.position - block.transform.position).normalized;
                Vector3 outward = MaritimePorts.PortOutwardWorld(port, fallback);
                Vector3 mouth = MaritimePorts.SocketMouth(block, port, outward);
                if (!Aims(pos, normal, mouth, outward, out float candidate)) continue;
                if (PipeSnap.IsPortMated(pos, pipe)) continue;
                if (candidate < score) score = candidate;
            }
            // A custom engine may be plumbed through a bare exterior face when it has no
            // named socket on that face. Discovery must reach TryChooseWallFitting instead
            // of requiring a named port before the host is even created.
            if (score >= float.MaxValue && block is GridCustomEngine
                && ManifoldBundleHost.TryWallFitting(block, PipeFamily.Liquid, pipe,
                    out _, out _, out _, out _)) score = 0f;
            return score < float.MaxValue;
        }

        private static bool AimedAt(GridBlock block, GasPipe pipe, out float score)
        {
            score = float.MaxValue;
            if (!IsLinkedToBlock(block, pipe)) return false;
            for (int p = 0; p < PipeSnap.MaxPorts; p++)
            {
                if (!PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                // The locator scan is generous because a locator can sit deep inside a large
                // body; the geometry test below is what decides, and it measures the mouth.
                Transform port = MaritimePorts.FindNearest(block.transform,
                    MaritimePorts.GasPrefixes, pos, BridgeLimit + LocatorScanAllowance);
                if (port == null) continue;
                Vector3 fallback = (port.position - block.transform.position).normalized;
                Vector3 outward = MaritimePorts.PortOutwardWorld(port, fallback);
                Vector3 mouth = MaritimePorts.SocketMouth(block, port, outward);
                if (!Aims(pos, normal, mouth, outward, out float candidate)) continue;
                if (PipeSnap.IsPortMated(pos, pipe)) continue;
                if (candidate < score) score = candidate;
            }
            if (score >= float.MaxValue && block is GridCustomEngine
                && ManifoldBundleHost.TryWallFitting(block, PipeFamily.Gas, pipe,
                    out _, out _, out _, out _)) score = 0f;
            return score < float.MaxValue;
        }

        private static bool IsFluidBlock(GridBlock block)
        {
            if (block is GridCustomEngine) return true;
            if (block is GridLiquidTank) return true;
            if (block is GridGasTank) return true;
            if (block is GridBiofarm) return true;
            if (block is GridH2O2Generator) return true;
            if (block is GridCryobed) return true;
            if (block is VoxelEngine.Maritime.GridExhaustPipe) return true;
            return false;
        }

        private static ManifoldBundleHost HostFor(GridBlock block)
        {
            if (block == null) return null;
            if (s_hosts.TryGetValue(block, out ManifoldBundleHost existing) && existing != null)
                return existing;

            var host = block.gameObject.GetComponent<ManifoldBundleHost>();
            if (host == null) host = block.gameObject.AddComponent<ManifoldBundleHost>();
            host.Bind(block);
            s_hosts[block] = host;
            return host;
        }

        private static ManifoldBundleHost Find(GridBlock block)
        {
            if (block == null) return null;
            return s_hosts.TryGetValue(block, out ManifoldBundleHost host) ? host : null;
        }

        private static readonly List<GridBlock> s_cells = new List<GridBlock>(32);
        private static readonly List<GridBlock> s_rebuild = new List<GridBlock>(16);
        private static readonly HashSet<GridBlock> s_rebuildSet = new HashSet<GridBlock>();
    }
}
