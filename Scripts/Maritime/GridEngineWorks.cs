// Assets/Scripts/VoxelEngine/Maritime/GridEngineWorks.cs
//
// Engine Works — the sole custom engine factory workbench (19.0.0).
// - First-class EngineScale tiers (Small / Medium / Large / Massive) scaling
//   physical size, placed multi-block grid footprint, displacement, kW, Nm,
//   fuel burn, air demand, cooling capacity, heat rejection, mass, and BOM cost.
// - Free Prototype / Test-Run Mode: spin, explode, test-fire, and preview Site /
//   1 atm / Vacuum air rules with ZERO materials required.
// - Persisted internal Parts Bay (36 slots, 500 000 kg) for multi-trip crafting
//   and crafted Custom Engine Assembly output overflow.
// - Atomic crafting pulls bay FIRST, then player inventory, using strictly real
//   existing repo items via WorldStatePersistence.FindItemById. Outputs a real
//   buildable/placeable gitem_custom_engine ItemStack carrying CustomEnginePayload.
// - Zero Update() loops; zero per-frame allocations.

using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Networking;
using VoxelEngine.Persistence;
using VoxelEngine.Pressure;
using VoxelEngine.Thermal;
using VoxelEngine.UI;

namespace VoxelEngine.Maritime
{
    public enum EngineScale : byte
    {
        Small   = 0,
        Medium  = 1,
        Large   = 2,
        Massive = 3,
    }

    public enum EngineConfiguration : byte
    {
        Inline  = 0,
        V       = 1,
        W       = 2,
        Radial  = 3,
        Boxer   = 4,
        Opposed = 5,
        Turbine = 6,
    }

    public enum EngineBoreStroke : byte
    {
        Square     = 0,
        Overbore   = 1,
        Oversquare = 2,
    }

    public enum EngineCooling : byte
    {
        Air        = 0,
        RawWater   = 1,
        ClosedLoop = 2,
    }

    public enum EnginePreviewEnv : byte
    {
        Site   = 0,
        OneAtm = 1,
        Vacuum = 2,
    }

    [Serializable]
    public struct EngineWorksSpec
    {
        public EngineScale scale;
        public EngineConfiguration config;
        public int cylinders;
        public EngineBoreStroke boreStroke;
        public float intakeLitres;
        public LiquidType fuel;
        public float compressionRatio;
        public EngineCooling cooling;
        public bool allowAirFallback;

        public static EngineWorksSpec Default => new()
        {
            scale = EngineScale.Small,
            config = EngineConfiguration.Inline,
            cylinders = 4,
            boreStroke = EngineBoreStroke.Square,
            intakeLitres = 3.0f,
            fuel = LiquidType.Diesel,
            compressionRatio = 16.0f,
            cooling = EngineCooling.RawWater,
            allowAirFallback = true,
        };

        public bool SameAs(in EngineWorksSpec other) =>
            scale == other.scale &&
            config == other.config &&
            cylinders == other.cylinders &&
            boreStroke == other.boreStroke &&
            Mathf.Abs(intakeLitres - other.intakeLitres) < 0.05f &&
            fuel == other.fuel &&
            Mathf.Abs(compressionRatio - other.compressionRatio) < 0.05f &&
            cooling == other.cooling;
    }

    public struct EngineCostLine
    {
        public string label;
        public string itemId;
        public ItemDefinition item;
        public int need;
        public int inBay;
        public int inPlayer;
        public int have; // inBay + inPlayer
    }

    [Flags]
    public enum EngineRefusalFlags : byte
    {
        None               = 0,
        IntakeOversized    = 1 << 0,
        KnockLimitExceeded = 1 << 1,
        CoolingUndersized  = 1 << 2,
    }

    public struct EngineBalanceSheet
    {
        public float displacementL;
        public float blockVolumeL;
        public float ratedPowerKw;
        public float ratedTorqueNm;
        public float actualPowerKw;
        public float actualTorqueNm;
        public float peakRpm;
        public float sfcKgPerKwh;
        public float fuelBurnLps;
        public float airDemandLps;
        public float heatRejectionKw;
        public float coolingCapKw;      // capability of the chosen cooling tier at this scale
        public float coolingAvailKw;    // 19.0.5: what the live loop actually delivers right now
        public float powerDerate01;     // 19.0.5: thermal power derate (1 = full, 0.35 = hot limit)
        public float knockLimitRatio;
        public float massKg;
        public float airQuality01;
        public bool airStarved;
        public EngineRefusalFlags mechRefusals;
        public string primaryMechRefusal;
        // 21.5.0 — what the cooling tier and the fuel grade do to OUTPUT, not just to a dial.
        public float heatPerKw;         // rejected heat per shaft kW for this spec and fuel
        public float thermalDerate01;   // sustained-power ceiling from heat vs cooling tier (1 = none)
        public float coolingHeadroom01; // 1 = the loop has margin, <1 = at or over its band
        public float sustainPowerKw;    // rated kW this loop can hold indefinitely
        public float fuelPowerMul;
        public float fuelRpmMul;
        public float fuelTorqueMul;
        public float fuelHeatMul;
        // 21.7.0 — what the bore buys back besides size: a large slow-turning block squeezes
        // more kW out of a litre and tolerates a coarser fuel against the same compression.
        public float sfcScaleMul;       // tier economy: <1 means fewer kg of fuel per kWh
        public float knockMargin;       // tier knock margin added to the fuel's own ceiling
        public float thermalInertiaMul; // casing heat capacity multiplier for this tier

        /// <summary>Combined live output fraction: heat-soak ceiling times casing temperature.</summary>
        public float OutputFactor01 => Mathf.Max(0f, powerDerate01) * Mathf.Max(0f, thermalDerate01);

        public bool IsMechanicallyValid => mechRefusals == EngineRefusalFlags.None;
        public bool CanRun => IsMechanicallyValid && !airStarved;
    }

    public class GridEngineWorks : GridBlock
    {
        public static readonly List<GridEngineWorks> Active = new();

        public static readonly LiquidType[] SupportedFuels =
        {
            LiquidType.Gasoline,
            LiquidType.Kerosene,
            LiquidType.Diesel,
            LiquidType.MarineGasOil,
            LiquidType.HeavyFuelOil,
            LiquidType.Lpg,
            LiquidType.Biofuel,
            LiquidType.LiquidFuel,
        };

        public const int BaySlots = 36;
        public const float BayMaxMassKg = 500_000f;

        // 5 canonical material slots — exact authored itemId (assetName.ToLower()) with fallbacks.
        public const int CostSlotCount = 5;
        private static readonly string[][] CostCandidates =
        {
            new[] { "item_steelplate", "steel_plate", "steel_ingot" },
            new[] { "item_ironplate",  "iron_plate",  "iron_ingot" },
            new[] { "item_irongear",   "iron_gear",   "iron_ingot" },
            new[] { "item_copperwire", "copper_wire", "item_copperplate", "copper_ingot" },
            new[] { "item_circuit",    "item_advcircuit" },
        };
        private static readonly string[] CostLabels =
        {
            "Steel Plate",
            "Iron Plate",
            "Iron Gear",
            "Copper Wire",
            "Circuit",
        };

        private const float TickInterval = 0.2f;
        private const float AirRefreshInterval = 1.0f;

        private static readonly int[] _needScratch = new int[CostSlotCount];
        private static readonly EngineCostLine[] _costScratch = new EngineCostLine[CostSlotCount];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            Active.Clear();
        }

        [Header("Engine Works Spec")]
        public EngineWorksSpec spec = EngineWorksSpec.Default;

        [Header("Internal Parts Bay (multi-trip buffer + output overflow)")]
        public ItemContainer partsBay;

        [SerializeField] private bool _testRunning;

        private EnginePreviewEnv _previewEnv = EnginePreviewEnv.Site;
        private EngineBalanceSheet _sheet;
        private CombustionAir _lastAir;
        private string _airDiag = "Ambient Planet Air";
        private float _tickAccum;
        private float _airAccum;
        private string _statusLine = "ENGINE WORKS · WORKBENCH";
        private string _lastCraftMessage = "";
        private bool _statusDirty = true;
        private EngineWorksMeshBuilder.EngineWorksStationRig _stationRig;
        private GameObject _stationColliderHolder;
        private const string StationColliderHolderName = "__EngineWorksColliders";

        public static string Fmt(float v, string format) => v.ToString(format, CultureInfo.InvariantCulture);

        // ── First-class EngineScale tier contract ────────────────────────────

        public static Vector3Int GetFootprintSize(EngineScale scale) => scale switch
        {
            EngineScale.Small   => new Vector3Int(1, 1, 1),
            EngineScale.Medium  => new Vector3Int(1, 1, 2),
            EngineScale.Large   => new Vector3Int(2, 2, 3),
            EngineScale.Massive => new Vector3Int(3, 3, 5),
            _                   => new Vector3Int(1, 1, 1),
        };

        public static string GetScaleDimsLabel(EngineScale scale)
        {
            var sz = GetFootprintSize(scale);
            return $"{sz.x}×{sz.y}×{sz.z}";
        }

        public static string GetScaleLabel(EngineScale scale) => scale switch
        {
            EngineScale.Small   => "SMALL",
            EngineScale.Medium  => "MEDIUM",
            EngineScale.Large   => "LARGE",
            EngineScale.Massive => "MASSIVE",
            _                   => "SMALL",
        };

        /// <summary>Uniform world visual scale multiplier applied on placed Custom Engines.</summary>
        public static float GetVisualScale(EngineScale scale) => scale switch
        {
            EngineScale.Small   => 1.15f,
            EngineScale.Medium  => 1.85f,
            EngineScale.Large   => 3.10f,
            EngineScale.Massive => 5.00f,
            _                   => 1.15f,
        };

        public static float GetScaleDisplacementMul(EngineScale scale) => scale switch
        {
            EngineScale.Small   => 0.85f,
            EngineScale.Medium  => 1.85f,
            EngineScale.Large   => 4.20f,
            EngineScale.Massive => 9.50f,
            _                   => 0.85f,
        };

        public static float GetScalePowerMul(EngineScale scale) => scale switch
        {
            EngineScale.Small   => 0.80f,
            EngineScale.Medium  => 1.95f,
            EngineScale.Large   => 4.80f,
            EngineScale.Massive => 12.00f,
            _                   => 0.80f,
        };

        public static float GetScaleCoolingMul(EngineScale scale) => scale switch
        {
            EngineScale.Small   => 1.00f,
            EngineScale.Medium  => 2.35f,
            EngineScale.Large   => 5.80f,
            EngineScale.Massive => 15.00f,
            _                   => 1.00f,
        };

        public static float GetScaleMassMul(EngineScale scale) => scale switch
        {
            EngineScale.Small   => 0.75f,
            EngineScale.Medium  => 1.85f,
            EngineScale.Large   => 4.60f,
            EngineScale.Massive => 11.50f,
            _                   => 0.75f,
        };

        public static float GetScaleCostMul(EngineScale scale) => scale switch
        {
            EngineScale.Small   => 1.00f,
            EngineScale.Medium  => 2.60f,
            EngineScale.Large   => 6.50f,
            EngineScale.Massive => 16.00f,
            _                   => 1.00f,
        };

        // ── 21.7.0 tier payoff ───────────────────────────────────────────────
        // Size is not only more of the same. A long-stroke, slow-turning block has a lower
        // surface-to-volume ratio, less pumping loss per litre and a far heavier casing, so
        // the same fuel buys more shaft work and a coarser grade can be burned against the
        // same compression. These three numbers are the whole reward; nothing else about a
        // tier changed.

        /// <summary>Specific-consumption multiplier for a tier. Below 1 is economy won by size.</summary>
        public static float GetScaleSfcMul(EngineScale scale) => scale switch
        {
            EngineScale.Small   => 1.08f,
            EngineScale.Medium  => 1.00f,
            EngineScale.Large   => 0.92f,
            EngineScale.Massive => 0.85f,
            _                   => 1.00f,
        };

        /// <summary>Extra compression ceiling a tier's thermal inertia and bore allow.</summary>
        public static float GetScaleKnockMargin(EngineScale scale) => scale switch
        {
            EngineScale.Small   => 0.0f,
            EngineScale.Medium  => 0.4f,
            EngineScale.Large   => 0.9f,
            EngineScale.Massive => 1.5f,
            _                   => 0.0f,
        };

        /// <summary>Casing heat-capacity multiplier: the bigger the block, the slower it moves.</summary>
        public static float GetScaleThermalInertiaMul(EngineScale scale) => scale switch
        {
            EngineScale.Small   => 1.00f,
            EngineScale.Medium  => 1.05f,
            EngineScale.Large   => 1.15f,
            EngineScale.Massive => 1.30f,
            _                   => 1.00f,
        };

        /// <summary>Short economy caption for a tier, e.g. "SFC -15%".</summary>
        public static string GetScaleEconomyTag(EngineScale scale)
        {
            float mul = GetScaleSfcMul(scale);
            int pct = Mathf.RoundToInt((mul - 1f) * 100f);
            if (pct == 0) return "SFC BASE";
            return pct < 0 ? "SFC -" + (-pct).ToString(CultureInfo.InvariantCulture) + "%"
                           : "SFC +" + pct.ToString(CultureInfo.InvariantCulture) + "%";
        }

        /// <summary>The one studio line that states a tier's payoff, and nothing else.</summary>
        public static string GetScalePayoffTag(EngineScale scale)
        {
            string tag = GetScaleEconomyTag(scale);
            float knock = GetScaleKnockMargin(scale);
            if (knock > 0f) tag += " · KNOCK +" + Fmt(knock, "0.#") + ":1";
            float inertia = GetScaleThermalInertiaMul(scale);
            if (inertia > 1.001f) tag += " · INERTIA ×" + Fmt(inertia, "0.00");
            return tag;
        }

        /// <summary>Collects rotated non-anchor grid cell offsets for a placed custom engine.</summary>
        /// <summary>Anchor-relative centre of the canonical footprint in BLOCK-LOCAL grid cells.
        /// This centre is intentionally unrotated: callers convert it with the block transform,
        /// while grid registration rotates <c>AppendFootprintOffsets</c> separately.
        /// Even-sized tiers deliberately use the same offset list as grid registration; do
        /// not replace this with a separate half-size formula (their anchor is a corner cell).</summary>
        public static Vector3 GetFootprintCenterOffset(EngineScale scale)
        {
            var offsets = new List<Vector3Int>(15);
            AppendFootprintOffsets(scale, Quaternion.identity, offsets);
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < offsets.Count; i++) sum += (Vector3)offsets[i];
            return sum / (offsets.Count + 1); // the anchor itself is the remaining cell
        }

        public static void AppendFootprintOffsets(EngineScale scale, Quaternion localRotation, List<Vector3Int> offsets)
        {
            if (offsets == null) return;
            var sz = GetFootprintSize(scale);
            int halfX = sz.x / 2;
            int minX = -halfX;
            int maxX = minX + sz.x - 1;
            int minY = 0;
            int maxY = sz.y - 1;
            int halfZ = sz.z / 2;
            int minZ = -halfZ;
            int maxZ = minZ + sz.z - 1;

            for (int x = minX; x <= maxX; x++)
            for (int y = minY; y <= maxY; y++)
            for (int z = minZ; z <= maxZ; z++)
            {
                if (x == 0 && y == 0 && z == 0) continue;
                Vector3 rot = localRotation * new Vector3(x, y, z);
                var cell = new Vector3Int(Mathf.RoundToInt(rot.x), Mathf.RoundToInt(rot.y), Mathf.RoundToInt(rot.z));
                if (cell != Vector3Int.zero && !offsets.Contains(cell))
                    offsets.Add(cell);
            }
        }

        public static string BuildDisplayName(in EngineWorksSpec s, in EngineBalanceSheet b)
        {
            return $"{GetScaleLabel(s.scale)} {GetLayoutNote(s.config, s.cylinders)} · {Fmt(b.displacementL, "0.#")} L {s.fuel.DisplayName()}";
        }

        // ── Properties ───────────────────────────────────────────────────────

        public EngineWorksSpec Spec => spec;
        public EnginePreviewEnv PreviewEnv => _previewEnv;
        public bool Running => _testRunning && Enabled && _sheet.CanRun;
        public bool TestRunning => Running;
        public EngineBalanceSheet LastSheet => _sheet;
        public CombustionAir LastAir => _lastAir;
        public string AirDiagnostics => _airDiag;
        public string LastCraftMessage => _lastCraftMessage;

        public string StatusLine
        {
            get
            {
                if (_statusDirty) RebuildStatusLine();
                return _statusLine;
            }
        }

        // Factory workbench itself produces zero free grid power.
        public override float PowerOutput => 0f;
        public override float ContentMass => partsBay != null ? MassUtil.ContainerMass(partsBay) : 0f;

        public void EnsurePartsBay()
        {
            if (partsBay == null) partsBay = new ItemContainer("Engine Parts Bay", BaySlots);
            else partsBay.Resize(BaySlots);
            partsBay.OverrideMaxWeightKg = BayMaxMassKg;
            partsBay.allowContainment = false;
        }

        private void OnEnable()
        {
            if (!Active.Contains(this)) Active.Add(this);
            EnsurePartsBay();
            ClampSpec();
            RefreshAir();
            RecomputeSheet();
            RebuildStationVisual();
        }

        private void OnDisable()
        {
            Active.Remove(this);
            DestroyStationVisual();
        }

        public override void OnPlaced()
        {
            base.OnPlaced();
            if (string.IsNullOrEmpty(blockName)) blockName = "Engine Works";
            EnsurePartsBay();
            _testRunning = false;
            ClampSpec();
            RefreshAir();
            RecomputeSheet();
            RebuildStationVisual();
            _statusDirty = true;
        }

        public override void OnRemoved()
        {
            DestroyStationVisual();
            // Drop any stored parts or waiting crafted engines so nothing is lost.
            if (partsBay != null && NetworkSession.Mode != SessionMode.Client)
            {
                for (int i = 0; i < partsBay.Size; i++)
                {
                    var st = partsBay.GetSlot(i);
                    if (st != null && !st.IsEmpty)
                    {
                        DroppedItem.Spawn(st.Clone(), transform.position + Vector3.up * 0.85f, Vector3.up);
                        partsBay.SetSlot(i, new ItemStack());
                    }
                }
            }
            base.OnRemoved();
        }

        private void DestroyStationVisual()
        {
            _stationRig?.Dispose();
            _stationRig = null;
            if (_stationColliderHolder != null)
            {
                if (Application.isPlaying) Destroy(_stationColliderHolder);
                else DestroyImmediate(_stationColliderHolder);
                _stationColliderHolder = null;
            }
        }

        /// <summary>Hides leftover placeholder prefab renderers/colliders, mounts the procedural
        /// EngineWorksStationRig flush on the block deck, and fits tight compound BoxColliders.</summary>
        private void RebuildStationVisual()
        {
            DestroyStationVisual();

            // Disable ALL pre-existing placeholder renderers & colliders from the base prefab.
            var existingRenderers = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < existingRenderers.Length; i++)
                existingRenderers[i].enabled = false;
            var existingColliders = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < existingColliders.Length; i++)
                existingColliders[i].enabled = false;

            float cs = EffectiveCellSize;
            _stationRig = EngineWorksMeshBuilder.BuildStation(transform, gameObject.layer, cs);
            SyncStationVisual();

            // Tight compound BoxColliders hugging the base deck, gantry, cabinet & console pedestal.
            _stationColliderHolder = new GameObject(StationColliderHolderName) { layer = gameObject.layer };
            _stationColliderHolder.transform.SetParent(transform, false);

            void AddBox(Vector3 center, Vector3 size)
            {
                var col = _stationColliderHolder.AddComponent<BoxCollider>();
                col.center = center * cs;
                col.size = size * cs;
            }

            // Base plinth + brushed-steel dyno deck (flush at y = -0.50)
            AddBox(new Vector3(0.00f, -0.435f,  0.00f), new Vector3(0.92f, 0.13f, 0.92f));
            // Left Parts Bay cabinet
            AddBox(new Vector3(-0.31f, -0.190f, -0.18f), new Vector3(0.22f, 0.37f, 0.40f));
            // Twin gantry columns + rear A-frame footprint
            AddBox(new Vector3(-0.39f,  0.015f, -0.12f), new Vector3(0.11f, 0.78f, 0.22f));
            AddBox(new Vector3( 0.39f,  0.015f, -0.12f), new Vector3(0.11f, 0.78f, 0.22f));
            // Overhead hoist beam
            AddBox(new Vector3( 0.00f,  0.405f, -0.08f), new Vector3(0.90f, 0.12f, 0.13f));
            // Front-right operator console pedestal (+Z operator face)
            AddBox(new Vector3( 0.28f, -0.180f,  0.27f), new Vector3(0.24f, 0.38f, 0.19f));
            // Central engine stand cradle envelope
            AddBox(new Vector3( 0.04f, -0.250f,  0.01f), new Vector3(0.38f, 0.24f, 0.38f));
        }

        private void SyncStationVisual()
        {
            if (_stationRig == null) return;
            _stationRig.UpdatePreview(in spec, in _sheet, Running, gameObject.layer);
            bool faultOrStarved = !_sheet.IsMechanicallyValid || _sheet.airStarved;
            _stationRig.ApplyStatus(Running, faultOrStarved);
        }

        private void FixedUpdate()
        {
            _tickAccum += Time.fixedDeltaTime;
            if (_tickAccum < TickInterval) return;
            float dt = _tickAccum;
            _tickAccum = 0f;

            _airAccum += dt;
            if (_airAccum >= AirRefreshInterval)
            {
                _airAccum = 0f;
                RefreshAir();
                RecomputeSheet();
                SyncStationVisual();
                _statusDirty = true;
            }

            if (_stationRig != null)
            {
                float heatRatio = _sheet.coolingCapKw > 1f ? _sheet.heatRejectionKw / _sheet.coolingCapKw : 1f;
                _stationRig.StepTestRun(dt, _sheet.peakRpm, Running, heatRatio, _sheet.mechRefusals, _sheet.airStarved);
            }
        }

        // ── Pure Bill of Materials ───────────────────────────────────────────

        /// <summary>Pure deterministic material cost scaling sharply with EngineScale and spec.</summary>
        public static void ComputeBuildCost(in EngineWorksSpec s, int[] outCounts)
        {
            int cyl = Mathf.Clamp(s.cylinders, 1, 16);
            bool turbine = s.config == EngineConfiguration.Turbine;
            float scaleTier = GetScaleCostMul(s.scale);

            float cfgMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.18f,
                EngineConfiguration.W       => 1.38f,
                EngineConfiguration.Radial  => 1.24f,
                EngineConfiguration.Boxer   => 1.15f,
                EngineConfiguration.Opposed => 1.20f,
                EngineConfiguration.Turbine => 1.65f,
                _                           => 1.00f,
            };
            float boreMul = s.boreStroke switch
            {
                EngineBoreStroke.Overbore   => 1.08f,
                EngineBoreStroke.Oversquare => 1.14f,
                _                           => 1.00f,
            };
            float intakeAdd = Mathf.Clamp(s.intakeLitres, 0.5f, 30f) * 0.22f;
            float coolSteel = s.cooling == EngineCooling.ClosedLoop ? 4f : s.cooling == EngineCooling.RawWater ? 1.5f : 0f;
            float coolCopper = s.cooling == EngineCooling.ClosedLoop ? 6f : s.cooling == EngineCooling.RawWater ? 2f : 0f;
            float subScale = (0.55f + cyl * 0.12f) * cfgMul * boreMul * scaleTier;

            outCounts[0] = Mathf.Max(5, Mathf.RoundToInt(4.2f * subScale + intakeAdd * 0.5f + coolSteel * scaleTier));
            outCounts[1] = Mathf.Max(4, Mathf.RoundToInt(3.0f * subScale + intakeAdd * 0.9f));
            outCounts[2] = Mathf.Max(3, Mathf.RoundToInt((turbine ? 4.8f : 3.2f) * subScale));
            outCounts[3] = Mathf.Max(2, Mathf.RoundToInt(1.8f * subScale + coolCopper * scaleTier));
            outCounts[4] = Mathf.Max(1, Mathf.RoundToInt((turbine ? 3.0f : 1.0f) * (0.6f + cyl * 0.10f) * Mathf.Sqrt(scaleTier) * (s.cooling == EngineCooling.ClosedLoop ? 1.25f : 1f)));
        }

        public static ItemDefinition ResolveCostItem(int slot, bool preferAdvCircuit)
        {
            var wsp = WorldStatePersistence.Instance;
            if (wsp == null) return null;
            if (slot == 4 && preferAdvCircuit)
            {
                var adv = wsp.FindItemById("item_advcircuit");
                if (adv != null) return adv;
            }
            var cands = CostCandidates[slot];
            for (int i = 0; i < cands.Length; i++)
            {
                var def = wsp.FindItemById(cands[i]);
                if (def != null) return def;
            }
            return null;
        }

        private static Inventory FindPlayerInventory()
        {
            return GameUIController.Instance != null ? GameUIController.Instance.inventory : null;
        }

        /// <summary>Builds deduplicated BOM lines (merging identical resolved items so no item
        /// ever appears twice). Returns active row count via <paramref name="lineCount"/>.</summary>
        public bool BuildCostLines(EngineCostLine[] dst, out bool allResolved, out bool canAfford, out int lineCount)
        {
            EnsurePartsBay();
            allResolved = true;
            canAfford = true;
            lineCount = 0;
            ComputeBuildCost(in spec, _needScratch);

            var pInv = FindPlayerInventory();
            var pCon = pInv != null ? pInv.container : null;
            bool preferAdv = spec.config == EngineConfiguration.Turbine || spec.scale >= EngineScale.Large;

            for (int i = 0; i < CostSlotCount; i++)
            {
                var def = ResolveCostItem(i, preferAdv);
                int need = _needScratch[i];
                if (def == null) allResolved = false;

                // Merge into existing row if two roles resolved to the exact same ItemDefinition.
                int mergeIdx = -1;
                if (def != null)
                {
                    for (int k = 0; k < lineCount; k++)
                    {
                        if (dst[k].item == def) { mergeIdx = k; break; }
                    }
                }
                if (mergeIdx >= 0)
                {
                    var merged = dst[mergeIdx];
                    merged.need += need;
                    dst[mergeIdx] = merged;
                    continue;
                }

                int inBay = def != null ? partsBay.CountOf(def) : 0;
                int inPlayer = (def != null && pCon != null) ? pCon.CountOf(def) : 0;
                dst[lineCount++] = new EngineCostLine
                {
                    label = def != null && !string.IsNullOrEmpty(def.displayName) ? def.displayName : CostLabels[i],
                    itemId = def != null ? def.itemId : CostCandidates[i][0],
                    item = def,
                    need = need,
                    inBay = inBay,
                    inPlayer = inPlayer,
                    have = inBay + inPlayer,
                };
            }

            for (int k = 0; k < lineCount; k++)
            {
                if (dst[k].item != null && dst[k].have < dst[k].need)
                    canAfford = false;
            }
            return allResolved && canAfford;
        }

        public bool BuildCostLines(EngineCostLine[] dst, out bool allResolved, out bool canAfford)
            => BuildCostLines(dst, out allResolved, out canAfford, out _);

        /// <summary>Moves still-needed ingredients for the current spec from player inventory into the Parts Bay.</summary>
        public int DepositNeededMaterials()
        {
            EnsurePartsBay();
            var pInv = FindPlayerInventory();
            if (pInv == null || pInv.container == null) return 0;
            BuildCostLines(_costScratch, out _, out _, out int lineCount);

            int movedTotal = 0;
            for (int i = 0; i < lineCount; i++)
            {
                var line = _costScratch[i];
                if (line.item == null) continue;
                int shortageInBay = line.need - line.inBay;
                if (shortageInBay <= 0) continue;
                int canMove = Mathf.Min(shortageInBay, pInv.container.CountOf(line.item));
                if (canMove <= 0) continue;

                int removed = pInv.container.Remove(line.item, canMove);
                if (removed <= 0) continue;
                var left = partsBay.Insert(new ItemStack(line.item, removed));
                if (left != null && !left.IsEmpty)
                {
                    pInv.container.Insert(left);
                    movedTotal += (removed - left.count);
                }
                else
                {
                    movedTotal += removed;
                }
            }
            _lastCraftMessage = movedTotal > 0 ? $"Deposited {movedTotal} parts into bay" : "No needed parts to deposit";
            _statusDirty = true;
            Grid?.RecalculateMass();
            return movedTotal;
        }

        /// <summary>Moves one bay slot (or crafted custom engine) into the player's inventory.</summary>
        public bool WithdrawBaySlot(int slotIndex)
        {
            EnsurePartsBay();
            var pInv = FindPlayerInventory();
            if (pInv == null || pInv.container == null) return false;
            if (slotIndex < 0 || slotIndex >= partsBay.Size) return false;
            var stack = partsBay.GetSlot(slotIndex);
            if (stack == null || stack.IsEmpty) return false;

            var left = pInv.container.Insert(stack.Clone());
            if (left == null || left.IsEmpty)
            {
                partsBay.SetSlot(slotIndex, new ItemStack());
                _lastCraftMessage = $"Collected {CustomEngineItems.DescribeStack(stack)}";
            }
            else if (left.count < stack.count)
            {
                partsBay.SetSlot(slotIndex, left);
                _lastCraftMessage = $"Collected partial stack ({stack.count - left.count})";
            }
            else
            {
                _lastCraftMessage = "Inventory full — free a slot first";
                return false;
            }
            Grid?.RecalculateMass();
            return true;
        }

        public bool HasPendingCraftedEngine()
        {
            if (partsBay == null) return false;
            for (int i = 0; i < partsBay.Size; i++)
            {
                var st = partsBay.GetSlot(i);
                if (st != null && !st.IsEmpty && st.payload is CustomEnginePayload) return true;
            }
            return false;
        }

        /// <summary>Crafts the designed spec into a placeable Custom Engine Assembly item.
        /// Consumes Parts Bay FIRST, then player inventory. Outputs to player inventory if it
        /// fits, otherwise stores safely in the Parts Bay.</summary>
        public bool TryCraftEngine(out string reason)
        {
            EnsurePartsBay();
            RefreshAir();
            RecomputeSheet();
            if (!_sheet.IsMechanicallyValid)
            {
                reason = _sheet.primaryMechRefusal;
                _lastCraftMessage = reason;
                return false;
            }
            if (NetworkSession.Mode == SessionMode.Client)
            {
                reason = "Host validates crafting";
                _lastCraftMessage = reason;
                return false;
            }

            var engineItem = CustomEngineItems.ResolveItemDefinition();
            if (engineItem == null)
            {
                reason = $"Missing item '{CustomEngineItems.ItemId}' in persistence catalog";
                _lastCraftMessage = reason;
                return false;
            }

            if (!BuildCostLines(_costScratch, out bool resolved, out bool afford, out int lineCount))
            {
                reason = !resolved ? "Missing material item definitions in registry" : "Missing required materials";
                _lastCraftMessage = reason;
                return false;
            }

            var pInv = FindPlayerInventory();
            var pCon = pInv != null ? pInv.container : null;
            bool playerHasSlot = pCon != null && pCon.HasSpace(engineItem, 1);
            bool bayHasSlot = partsBay.HasSpace(engineItem, 1);
            if (!playerHasSlot && !bayHasSlot)
            {
                reason = "Both player inventory and Parts Bay are full";
                _lastCraftMessage = reason;
                return false;
            }

            // Consume atomically: Parts Bay FIRST, then player inventory.
            for (int i = 0; i < lineCount; i++)
            {
                int needPull = _costScratch[i].need;
                var def = _costScratch[i].item;
                if (needPull <= 0 || def == null) continue;
                int fromBay = partsBay.Remove(def, needPull);
                needPull -= fromBay;
                if (needPull > 0 && pCon != null)
                    pCon.Remove(def, needPull);
            }

            var crafted = CustomEngineItems.CreateStack(engineItem, in spec, in _sheet);
            var payload = crafted.payload as CustomEnginePayload;

            if (pCon != null)
            {
                var left = pCon.Insert(crafted);
                if (left == null || left.IsEmpty)
                {
                    _lastCraftMessage = $"Crafted: {payload.displayName} (in inventory)";
                    Grid?.RecalculateMass();
                    _statusDirty = true;
                    reason = string.Empty;
                    return true;
                }
                crafted = left;
            }

            var bayLeft = partsBay.Insert(crafted);
            if (bayLeft != null && !bayLeft.IsEmpty)
                DroppedItem.Spawn(bayLeft, transform.position + Vector3.up * 0.85f, Vector3.up);

            _lastCraftMessage = $"Crafted: {payload.displayName} (in Parts Bay)";
            Grid?.RecalculateMass();
            _statusDirty = true;
            reason = string.Empty;
            return true;
        }

        // ── Free Prototype / Test-Run Mode ───────────────────────────────────

        public void SetRunning(bool on)
        {
            if (!on)
            {
                _testRunning = false;
                SyncStationVisual();
                _statusDirty = true;
                return;
            }
            RefreshAir();
            RecomputeSheet();
            if (!_sheet.CanRun)
            {
                SyncStationVisual();
                return;
            }
            // Free prototype dyno run: ZERO materials or fuel needed inside Engine Works!
            _testRunning = true;
            SyncStationVisual();
            _statusDirty = true;
        }

        public void CyclePreviewEnv(int delta = 1)
        {
            int count = 3;
            _previewEnv = (EnginePreviewEnv)(((int)_previewEnv + delta % count + count) % count);
            RefreshAir();
            RecomputeSheet();
            SyncStationVisual();
            _statusDirty = true;
        }

        public void RefreshAir()
        {
            if (_previewEnv == EnginePreviewEnv.OneAtm)
            {
                _lastAir = new CombustionAir(AirSource.Atmosphere, null, false, true, false, 1f);
                _airDiag = "Studio Sim: 1.0 atm breathable air";
                return;
            }
            if (_previewEnv == EnginePreviewEnv.Vacuum)
            {
                _lastAir = CombustionAir.Fail();
                _airDiag = "Studio Sim: Vacuum (0 atm) — needs piped O2";
                return;
            }

            if (Grid != null)
            {
                _lastAir = CombustionAirRules.Resolve(
                    this,
                    airIndependent: false,
                    pipeConnected: false,
                    pipeCanFeed: false,
                    bufferHasOxygen: false,
                    allowFallback: spec.allowAirFallback);

                if (_lastAir.Source == AirSource.Atmosphere)
                    _airDiag = $"Ambient Planet Air ({Fmt(_lastAir.Quality01 * 100f, "0")}%)";
                else if (_lastAir.Source == AirSource.RoomAir)
                    _airDiag = $"Room O2 ({Fmt(_lastAir.Quality01 * 100f, "0")}%)";
                else if (_lastAir.Source == AirSource.PipedOxygen)
                    _airDiag = "Piped O2 (100%)";
                else
                {
                    var cell = GridPos + CombustionAirRules.IntakeCellOf(transform);
                    bool blocked = Grid.GetBlock(cell) != null;
                    var ambient = PressureRules.SampleAmbient(transform.position);
                    _airDiag = blocked
                        ? "Intake cell blocked by adjacent block"
                        : (!ambient.IsOxygenBearing || ambient.PressureAtm <= 0.05f)
                        ? $"Non-breathable/vacuum ({Fmt(ambient.PressureAtm, "0.00")} atm)"
                        : "Sealed room depleted — ventilate or plumb O2";
                }
                return;
            }

            if (!spec.allowAirFallback)
            {
                _lastAir = new CombustionAir(AirSource.None, null, false, false, true, 0f, starvedOnLine: true);
                _airDiag = "Strict mode: piped O2 required (standalone block has no pipe)";
                return;
            }

            var siteAir = PressureRules.SampleAmbient(transform.position);
            if (siteAir.IsOxygenBearing && siteAir.PressureAtm > 0.05f)
            {
                float q = Mathf.Lerp(CombustionAirRules.AtmosphereQualityFloor01, 1f, Mathf.Clamp01(siteAir.PressureAtm));
                _lastAir = new CombustionAir(AirSource.Atmosphere, null, false, true, false, q);
                _airDiag = $"Ambient Planet Air ({Fmt(siteAir.PressureAtm, "0.00")} atm)";
            }
            else if (siteAir.PressureAtm <= 0.001f && !siteAir.IsOxygenBearing)
            {
                _lastAir = new CombustionAir(AirSource.Atmosphere, null, false, true, false, 1f);
                _airDiag = "Unmapped test site (assumed 1.0 atm breathable)";
            }
            else
            {
                _lastAir = CombustionAir.Fail();
                _airDiag = $"Vacuum / non-oxygen atmosphere ({Fmt(siteAir.PressureAtm, "0.00")} atm)";
            }
        }

        public void RecomputeSheet()
        {
            ClampSpec();
            var prevMech = _sheet.mechRefusals;
            var prevAir = _sheet.airStarved;
            var prevRated = _sheet.ratedPowerKw;

            _sheet = Evaluate(in spec, in _lastAir);
            if (!_sheet.CanRun && _testRunning) _testRunning = false;

            if (prevMech != _sheet.mechRefusals ||
                prevAir != _sheet.airStarved ||
                Mathf.Abs(prevRated - _sheet.ratedPowerKw) > 0.5f)
            {
                _statusDirty = true;
            }
        }

        private void ClampSpec()
        {
            spec.cylinders = SnapCylinders(spec.config, spec.cylinders);
            spec.intakeLitres = Mathf.Clamp(spec.intakeLitres, 0.5f, 30f);
            spec.compressionRatio = Mathf.Clamp(spec.compressionRatio, 6f, 22f);
            if (!IsSupportedFuel(spec.fuel)) spec.fuel = LiquidType.Diesel;
        }

        public static int GetCylinderStep(EngineConfiguration config) => config switch
        {
            EngineConfiguration.V       => 2,
            EngineConfiguration.Boxer   => 2,
            EngineConfiguration.Opposed => 2,
            EngineConfiguration.W       => 3,
            EngineConfiguration.Radial  => 2,
            _                           => 1,
        };

        public static string GetLayoutNote(EngineConfiguration config, int cyl) => config switch
        {
            EngineConfiguration.Inline  => $"I{cyl}",
            EngineConfiguration.V       => $"V{cyl}",
            EngineConfiguration.W       => $"W{cyl}",
            EngineConfiguration.Radial  => $"R{cyl}",
            EngineConfiguration.Boxer   => $"B{cyl}",
            EngineConfiguration.Opposed => $"OP{cyl}",
            EngineConfiguration.Turbine => $"T{cyl}",
            _                           => cyl.ToString(),
        };

        public static int SnapCylinders(EngineConfiguration config, int raw) => config switch
        {
            EngineConfiguration.V       => Mathf.Clamp(Mathf.RoundToInt(raw / 2f) * 2, 2, 16),
            EngineConfiguration.Boxer   => Mathf.Clamp(Mathf.RoundToInt(raw / 2f) * 2, 2, 16),
            EngineConfiguration.Opposed => Mathf.Clamp(Mathf.RoundToInt(raw / 2f) * 2, 2, 16),
            EngineConfiguration.W       => Mathf.Clamp(Mathf.RoundToInt(raw / 3f) * 3, 6, 15),
            EngineConfiguration.Radial  => Mathf.Clamp(Mathf.RoundToInt((raw - 1) / 2f) * 2 + 1, 3, 15),
            _                           => Mathf.Clamp(raw, 1, 16),
        };

        public static bool IsSupportedFuel(LiquidType fuel)
        {
            for (int i = 0; i < SupportedFuels.Length; i++)
                if (SupportedFuels[i] == fuel) return true;
            return false;
        }

        /// <summary>
        /// One fuel's mechanical character, and the only place a fuel grade is described.
        /// <c>powerMul</c> is shaft output against the refined baseline, <c>rpmMul</c> the
        /// peak-RPM ceiling, <c>torqueMul</c> the low-end pull, <c>heatMul</c> how much of the
        /// output leaves as heat instead of work, <c>burnMul</c> the specific consumption
        /// trim, <c>knockLimit</c> the compression ceiling, and <c>responseMul</c> how fast the
        /// engine comes up on load. Every panel, refusal and balance figure reads this.
        /// </summary>
        public struct EngineFuelProfile
        {
            public float powerMul;
            public float rpmMul;
            public float torqueMul;
            public float heatMul;
            public float burnMul;
            public float knockLimit;
            public float responseMul;
            public string tag;
        }

        /// <summary>
        /// The fuel ladder, ordered by what it does rather than by name. 21.7.0 gave every
        /// grade a job that no other grade does better:
        /// <list type="bullet">
        /// <item>Marine gas oil is the premier marine distillate - the most clean sustained
        /// power, the fastest response for a heavy fuel, and the best burn efficiency per kW,
        /// so refining all the way up to it is the expensive way to stop thinking about fuel.</item>
        /// <item>Diesel is the dependable workhorse one step behind it: nearly the output, a
        /// little more low-end pull, a little more consumption.</item>
        /// <item>Heavy fuel oil is the bulk residual: the hardest low-end torque in the game,
        /// the best specific consumption, the highest compression tolerance - and the only
        /// grade that has to be warmed before it pumps at full flow (see
        /// <see cref="LiquidTypeExt.RequiresHeating"/>). Cheap, and it asks to be plumbed
        /// into a big slow engine with a heated tank.</item>
        /// <item>The light fractions - gasoline, LPG, kerosene - are the small, fast, hot
        /// grades: the highest RPM and the sharpest response, and a knock ceiling low enough
        /// that no giant high-compression block will take them.</item>
        /// <item>Liquid fuel stays the refined baseline every other grade is described
        /// against, and biofuel is the lean, cool-burning renewable.</item>
        /// </list>
        /// The strings are literals on purpose - a studio row never formats one into existence.
        /// </summary>
        public static EngineFuelProfile GetFuelProfile(LiquidType fuel) => fuel switch
        {
            // Bulk residual. Slow, torquey, thirsty for warm-up and stingy everywhere else.
            LiquidType.HeavyFuelOil => new EngineFuelProfile
            {
                powerMul = 0.90f, rpmMul = 0.72f, torqueMul = 1.30f, heatMul = 1.22f,
                burnMul = 0.87f, knockLimit = 22.5f, responseMul = 0.55f,
                tag = "-10% PWR · Bulk Torque · Needs Heat",
            },
            // Lean, cool renewable for mid-size work.
            LiquidType.Biofuel => new EngineFuelProfile
            {
                powerMul = 0.93f, rpmMul = 0.92f, torqueMul = 1.06f, heatMul = 0.96f,
                burnMul = 1.02f, knockLimit = 17.5f, responseMul = 0.85f,
                tag = "-7% PWR · Lean Burn",
            },
            // Small-engine gas: quick, light on torque, hot.
            LiquidType.Lpg => new EngineFuelProfile
            {
                powerMul = 0.94f, rpmMul = 1.14f, torqueMul = 0.90f, heatMul = 0.94f,
                burnMul = 1.10f, knockLimit = 12.5f, responseMul = 1.20f,
                tag = "-6% PWR · Sharp Response",
            },
            LiquidType.LiquidFuel => new EngineFuelProfile
            {
                powerMul = 1.00f, rpmMul = 1.06f, torqueMul = 1.00f, heatMul = 1.00f,
                burnMul = 1.00f, knockLimit = 18.0f, responseMul = 1.10f,
                tag = "Refined Baseline",
            },
            LiquidType.Kerosene => new EngineFuelProfile
            {
                powerMul = 1.04f, rpmMul = 1.12f, torqueMul = 0.94f, heatMul = 1.06f,
                burnMul = 1.03f, knockLimit = 14.0f, responseMul = 1.15f,
                tag = "+4% PWR · High RPM · Hot",
            },
            // The dependable mid-tier: nearly MGO's output, more low-end pull, cheaper.
            LiquidType.Diesel => new EngineFuelProfile
            {
                powerMul = 1.06f, rpmMul = 0.96f, torqueMul = 1.14f, heatMul = 1.00f,
                burnMul = 0.96f, knockLimit = 20.0f, responseMul = 0.95f,
                tag = "+6% PWR · Torque Grade",
            },
            // Premier marine distillate: most power, best economy, no warm-up, ever.
            LiquidType.MarineGasOil => new EngineFuelProfile
            {
                powerMul = 1.12f, rpmMul = 1.02f, torqueMul = 1.12f, heatMul = 1.00f,
                burnMul = 0.93f, knockLimit = 21.5f, responseMul = 1.00f,
                tag = "+12% PWR · Clean Marine · Flows Cold",
            },
            // Spark-ignition grade: fastest of all, weakest low-end, hottest, lowest ceiling.
            LiquidType.Gasoline => new EngineFuelProfile
            {
                powerMul = 1.08f, rpmMul = 1.22f, torqueMul = 0.88f, heatMul = 1.10f,
                burnMul = 1.06f, knockLimit = 11.5f, responseMul = 1.25f,
                tag = "+8% PWR · High RPM · Hot",
            },
            _ => new EngineFuelProfile
            {
                powerMul = 1.00f, rpmMul = 1.00f, torqueMul = 1.00f, heatMul = 1.00f,
                burnMul = 1.00f, knockLimit = 14.0f, responseMul = 1.00f,
                tag = "Standard Grade",
            },
        };

        public static float GetFuelKnockLimit(LiquidType fuel) => GetFuelProfile(fuel).knockLimit;
        public static float GetFuelRpmFactor(LiquidType fuel) => GetFuelProfile(fuel).rpmMul;
        public static float GetFuelTorqueFactor(LiquidType fuel) => GetFuelProfile(fuel).torqueMul;
        public static float GetFuelResponseFactor(LiquidType fuel) => GetFuelProfile(fuel).responseMul;
        /// <summary>The one studio caption for a fuel grade, e.g. "-12% PWR · Heavy Torque".</summary>
        public static string GetFuelProfileTag(LiquidType fuel) => GetFuelProfile(fuel).tag;
        private static float GetFuelEnergyFactor(LiquidType fuel) => GetFuelProfile(fuel).powerMul;
        private static float GetFuelHeatFactor(LiquidType fuel) => GetFuelProfile(fuel).heatMul;

        /// <summary>
        /// Sustainable heat rejection per kW of shaft power, and the reason a coolant choice
        /// changes what an engine can HOLD rather than what it can spike to. Air is a thin
        /// medium with a low ceiling, open-loop water is a solid marine baseline that a hot
        /// build can still outrun, and a sealed loop carries enough margin to sit at rated
        /// power indefinitely. Compared against the sheet's own heatPerKw.
        /// </summary>
        public static float GetCoolingSustainRatio(EngineCooling cooling) => cooling switch
        {
            EngineCooling.Air        => 0.55f,
            EngineCooling.RawWater   => 0.95f,
            EngineCooling.ClosedLoop => 1.45f,
            _                        => 0.55f,
        };

        public static float GetCoolingCapacityKw(EngineCooling cooling, EngineScale scale = EngineScale.Small)
        {
            float baseCap = cooling switch
            {
                EngineCooling.Air        => 110f,
                EngineCooling.RawWater   => 480f,
                EngineCooling.ClosedLoop => 1050f,
                _                        => 110f,
            };
            return baseCap * GetScaleCoolingMul(scale);
        }

        // ── Cooling loop (19.0.5) ────────────────────────────────────────────
        // One source of truth for the thermal band: the placed engine's own
        // constants alias these, so a gauge and a refusal can never disagree.

        /// <summary>Above this casing temperature output starts to derate.</summary>
        public const float KnockBandC = 90f;
        /// <summary>At or above this casing temperature a sustained overheat trips the engine.</summary>
        public const float TripBandC = 100f;

        /// <summary>Open-loop make-up throughput, litres per second per kW rejected.</summary>
        public const float RawWaterLpsPerKw = 0.008f;
        /// <summary>Sealed-charge loss at full hot, litres per second per kW rejected.</summary>
        public const float ClosedLoopBoilOffLpsPerKw = 0.0006f;

        /// <summary>
        /// Cooling left when the loop is dry: what the bare metal sheds with nothing moving.
        /// An absolute figure on purpose - a percentage of a large loop's capability would
        /// still out-run a small engine's heat and the dry loop would never bite.
        /// </summary>
        public const float DryLoopCoolingKw = 12f;

        /// <summary>
        /// Buffer fill at which a fluid loop delivers its full rated cooling. Deliberately a
        /// small band: cooling follows FLOW, not volume. A 1800 L Massive buffer sitting at a
        /// few percent is a loop that is still moving water, not a loop that is dry, so it must
        /// not be scored as if it had no coolant at all.
        /// </summary>
        public const float CoolantFullFill01 = 0.08f;

        /// <summary>The one liquid a cooling tier actually needs. Air needs none.</summary>
        public static bool TryGetCoolantLiquid(EngineCooling cooling, out LiquidType liquid)
        {
            switch (cooling)
            {
                case EngineCooling.RawWater:   liquid = LiquidType.Water;              return true;
                case EngineCooling.ClosedLoop: liquid = LiquidType.MarineEngineCoolant; return true;
                default:                       liquid = LiquidType.Water;              return false;
            }
        }

        /// <summary>Plain-language name of the fluid a tier needs, for every panel.</summary>
        public static string GetCoolantLabel(EngineCooling cooling) =>
            TryGetCoolantLiquid(cooling, out var liquid) ? liquid.DisplayName() : "None (air)";

        /// <summary>Litres per second the running loop consumes at the given heat load.</summary>
        public static float CoolantConsumptionLps(in EngineWorksSpec s, in EngineBalanceSheet b, float hot01)
        {
            if (s.cooling == EngineCooling.Air) return 0f;
            float load = Mathf.Max(0f, b.heatRejectionKw);
            if (s.cooling == EngineCooling.RawWater) return load * RawWaterLpsPerKw;
            float hot = Mathf.Clamp01(hot01);
            return load * ClosedLoopBoilOffLpsPerKw * (0.25f + 3f * hot * hot);
        }

        /// <summary>
        /// Folds the loop's real state into the sheet: available cooling drops when the
        /// loop is dry, and output derates as the casing climbs into the thermal band.
        /// Recomputed from <see cref="EngineBalanceSheet.ratedPowerKw"/>, so calling it
        /// twice is safe. The free studio prototype never calls it — it stays spec-only.
        /// </summary>
        public static void ApplyCoolingState(ref EngineBalanceSheet b, in EngineWorksSpec s, float coolantFill01, float casingTempC)
        {
            b.coolingAvailKw = s.cooling == EngineCooling.Air
                ? b.coolingCapKw
                : Mathf.Lerp(DryLoopCoolingKw, b.coolingCapKw, Mathf.Clamp01(coolantFill01 / CoolantFullFill01));

            b.powerDerate01 = casingTempC <= KnockBandC
                ? 1f
                : Mathf.Lerp(1f, 0.35f, Mathf.InverseLerp(KnockBandC, TripBandC, casingTempC));

            // Two independent limits, both real: what the loop can hold when it is hot (the
            // tier's band against this fuel's heat) and what the casing is doing right now.
            b.actualPowerKw = b.ratedPowerKw * b.airQuality01 * b.powerDerate01 * b.thermalDerate01;
            b.actualTorqueNm = b.ratedTorqueNm * b.airQuality01 * b.powerDerate01 * b.thermalDerate01;
            b.sustainPowerKw = b.ratedPowerKw * b.thermalDerate01;
            b.fuelBurnLps = (b.actualPowerKw * b.sfcKgPerKwh) / 3600f / Mathf.Max(0.5f, s.fuel.DensityKgPerL());
        }

        public static EngineBalanceSheet Evaluate(in EngineWorksSpec s, in CombustionAir air)
        {
            var b = new EngineBalanceSheet();
            int cyl = Mathf.Clamp(s.cylinders, 1, 16);
            bool turbine = s.config == EngineConfiguration.Turbine;

            float scaleDisp = GetScaleDisplacementMul(s.scale);
            float scalePower = GetScalePowerMul(s.scale);
            float scaleMass = GetScaleMassMul(s.scale);

            float configPowerMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.12f,
                EngineConfiguration.W       => 1.24f,
                EngineConfiguration.Radial  => 1.08f,
                EngineConfiguration.Boxer   => 1.02f,
                EngineConfiguration.Opposed => 1.06f,
                EngineConfiguration.Turbine => 1.48f,
                _                           => 1.00f,
            };

            float configHeatMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.08f,
                EngineConfiguration.W       => 1.20f,
                EngineConfiguration.Radial  => 0.94f,
                EngineConfiguration.Boxer   => 0.92f,
                EngineConfiguration.Opposed => 1.02f,
                EngineConfiguration.Turbine => 1.34f,
                _                           => 1.00f,
            };

            float configMassMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.12f,
                EngineConfiguration.W       => 1.24f,
                EngineConfiguration.Radial  => 1.16f,
                EngineConfiguration.Boxer   => 0.96f,
                EngineConfiguration.Opposed => 1.06f,
                EngineConfiguration.Turbine => 0.86f,
                _                           => 1.00f,
            };

            float boreDispMul = s.boreStroke switch
            {
                EngineBoreStroke.Square     => 1.00f,
                EngineBoreStroke.Overbore   => 0.92f,
                EngineBoreStroke.Oversquare => 1.12f,
                _                           => 1.00f,
            };

            float borePowerMul = s.boreStroke == EngineBoreStroke.Overbore ? 1.10f : 1.00f;
            float boreTorqueMul = s.boreStroke == EngineBoreStroke.Oversquare ? 1.18f : (s.boreStroke == EngineBoreStroke.Overbore ? 0.92f : 1.00f);
            float baseRpm = turbine ? 14000f : s.boreStroke switch
            {
                EngineBoreStroke.Overbore   => 5400f,
                EngineBoreStroke.Oversquare => 2600f,
                _                           => 3800f,
            };
            // Bigger industrial engines turn slower with massive torque.
            float rpmScale = s.scale switch
            {
                EngineScale.Small   => 1.00f,
                EngineScale.Medium  => 0.78f,
                EngineScale.Large   => 0.56f,
                EngineScale.Massive => 0.38f,
                _                   => 1.00f,
            };

            float perCylL = (turbine ? 0.85f : 0.65f * boreDispMul) * scaleDisp;
            b.displacementL = Mathf.Max(0.5f, (turbine ? Mathf.Max(2, cyl / 2) : cyl) * perCylL);
            // User intake dial stays 0.5..30 L normalized against Small base, scaled up inside blockVolumeL
            float refDisp = Mathf.Max(0.5f, (turbine ? Mathf.Max(2, cyl / 2) : cyl) * (turbine ? 0.85f : 0.65f * boreDispMul));
            b.blockVolumeL = Mathf.Max(3.5f, refDisp * (turbine ? 2.4f : 2.1f) * configMassMul);

            float intakeRatio = Mathf.Clamp(s.intakeLitres / Mathf.Max(0.5f, refDisp * 1.15f), 0.40f, 1.35f);
            float compMul = 0.72f + (Mathf.Clamp(s.compressionRatio, 6f, 22f) - 6f) * 0.035f;
            float airQ = air.Source == AirSource.None ? 0f : Mathf.Clamp01(air.Quality01);
            b.airQuality01 = airQ;
            b.airStarved = air.Source == AirSource.None;

            EngineFuelProfile fuelProfile = GetFuelProfile(s.fuel);
            float fuelE = GetFuelEnergyFactor(s.fuel);
            float fuelH = GetFuelHeatFactor(s.fuel);
            b.fuelPowerMul = fuelE;
            b.fuelRpmMul = fuelProfile.rpmMul;
            b.fuelTorqueMul = fuelProfile.torqueMul;
            b.fuelHeatMul = fuelH;

            b.ratedPowerKw = refDisp * 28f * scalePower * configPowerMul * borePowerMul * fuelE * compMul * intakeRatio;
            // 21.5.0 — the fuel sets the ceiling as well as the area under it: a residual fuel
            // will not turn, a light fraction will, and the torque figure carries the grade's
            // own low-end bias so the two never trade places.
            b.peakRpm = Mathf.Max(450f, baseRpm * rpmScale * fuelProfile.rpmMul);
            b.ratedTorqueNm = turbine
                ? b.ratedPowerKw * 1.8f * fuelProfile.torqueMul
                : (b.ratedPowerKw * 9549f) / Mathf.Max(450f, b.peakRpm) * boreTorqueMul * fuelProfile.torqueMul;

            b.airDemandLps = b.displacementL * (turbine ? 18f : 7.5f) * Mathf.Max(0.6f, intakeRatio);
            b.heatRejectionKw = b.ratedPowerKw * 0.54f * configHeatMul * fuelH * (0.85f + (s.compressionRatio - 6f) * 0.024f);
            // 21.7.0 — the bore pays for itself twice: a big slow-turning block burns less of
            // the same fuel per kWh, and its heavier casing tolerates a coarser grade against
            // the same compression. Both are tier terms, so a fuel's own character is intact.
            b.sfcScaleMul = GetScaleSfcMul(s.scale);
            b.knockMargin = GetScaleKnockMargin(s.scale);
            b.thermalInertiaMul = GetScaleThermalInertiaMul(s.scale);
            b.sfcKgPerKwh = Mathf.Clamp((0.26f / (compMul * fuelE)) * fuelProfile.burnMul
                * b.sfcScaleMul * (turbine ? 1.18f : 1.0f), 0.14f, 0.58f);

            // The sustained ceiling: a loop holds rated power only while the engine's own
            // heat per kW stays inside the tier's band. Cold-start headroom cannot buy this
            // back - it is the soak figure, not the transient one.
            b.heatPerKw = b.ratedPowerKw > 0.5f ? b.heatRejectionKw / b.ratedPowerKw : 0f;
            float sustainAbility = GetCoolingSustainRatio(s.cooling);
            float heatDemand = Mathf.Max(0.05f, b.heatPerKw);
            b.coolingHeadroom01 = Mathf.Clamp01(sustainAbility / heatDemand);
            b.thermalDerate01 = heatDemand <= sustainAbility
                ? 1f
                : Mathf.Clamp(sustainAbility / heatDemand, 0.55f, 1f);
            b.sustainPowerKw = b.ratedPowerKw * b.thermalDerate01;

            b.actualPowerKw = b.ratedPowerKw * airQ * b.thermalDerate01;
            b.actualTorqueNm = b.ratedTorqueNm * airQ * b.thermalDerate01;

            float densityKgL = Mathf.Max(0.5f, s.fuel.DensityKgPerL());
            b.fuelBurnLps = (b.actualPowerKw * b.sfcKgPerKwh) / 3600f / densityKgL;

            // 19.0.5 — air cooling breathes, so thin or exhausted air drops its capacity.
            // Fluid tiers keep their full capability here; their live loss comes from
            // ApplyCoolingState, because a dry loop is a fluid state, not a spec fault.
            b.coolingCapKw = GetCoolingCapacityKw(s.cooling, s.scale);
            if (s.cooling == EngineCooling.Air) b.coolingCapKw *= Mathf.Lerp(0.55f, 1f, airQ);
            b.coolingAvailKw = b.coolingCapKw;
            b.powerDerate01 = 1f;
            b.knockLimitRatio = GetFuelKnockLimit(s.fuel) + b.knockMargin;
            b.massKg = (160f + refDisp * 64f * configMassMul + (s.cooling == EngineCooling.ClosedLoop ? 90f : s.cooling == EngineCooling.RawWater ? 42f : 0f)) * scaleMass;

            var flags = EngineRefusalFlags.None;
            string reason = null;
            if (s.intakeLitres > b.blockVolumeL)
            {
                flags |= EngineRefusalFlags.IntakeOversized;
                reason ??= $"Intake ({Fmt(s.intakeLitres, "0.#")} L) > manifold limit ({Fmt(b.blockVolumeL, "0.#")} L)";
            }
            if (s.compressionRatio > b.knockLimitRatio + 0.05f)
            {
                flags |= EngineRefusalFlags.KnockLimitExceeded;
                reason ??= $"Compression {Fmt(s.compressionRatio, "0.#")}:1 > {s.fuel.DisplayName()} knock limit ({Fmt(b.knockLimitRatio, "0.#")}:1)";
            }
            if (b.heatRejectionKw > b.coolingCapKw)
            {
                flags |= EngineRefusalFlags.CoolingUndersized;
                reason ??= $"Heat ({Fmt(b.heatRejectionKw, "0")} kW) > {s.cooling} cooling ({Fmt(b.coolingCapKw, "0")} kW)";
            }

            b.mechRefusals = flags;
            b.primaryMechRefusal = reason ?? string.Empty;
            return b;
        }

        // ── Spec dials ───────────────────────────────────────────────────────

        public void SetScale(EngineScale newScale)
        {
            spec.scale = newScale;
            MarkSpecChanged();
        }

        public void CycleScale(int delta)
        {
            int count = 4;
            spec.scale = (EngineScale)(((int)spec.scale + delta % count + count) % count);
            MarkSpecChanged();
        }

        public void CycleConfig(int delta)
        {
            int count = 7;
            spec.config = (EngineConfiguration)(((int)spec.config + delta % count + count) % count);
            spec.cylinders = SnapCylinders(spec.config, spec.cylinders);
            MarkSpecChanged();
        }

        public void AdjustCylinders(int delta)
        {
            int step = GetCylinderStep(spec.config);
            int dir = delta >= 0 ? 1 : -1;
            spec.cylinders = SnapCylinders(spec.config, spec.cylinders + dir * step);
            MarkSpecChanged();
        }

        public void CycleBoreStroke(int delta)
        {
            int count = 3;
            spec.boreStroke = (EngineBoreStroke)(((int)spec.boreStroke + delta % count + count) % count);
            MarkSpecChanged();
        }

        public void AdjustIntake(float delta)
        {
            spec.intakeLitres = Mathf.Round(Mathf.Clamp(spec.intakeLitres + delta, 0.5f, 30f) * 2f) * 0.5f;
            MarkSpecChanged();
        }

        public void CycleFuel(int delta)
        {
            int idx = Array.IndexOf(SupportedFuels, spec.fuel);
            if (idx < 0) idx = 0;
            int count = SupportedFuels.Length;
            spec.fuel = SupportedFuels[(idx + delta % count + count) % count];
            MarkSpecChanged();
        }

        public void AdjustCompression(float delta)
        {
            spec.compressionRatio = Mathf.Round(Mathf.Clamp(spec.compressionRatio + delta, 6f, 22f) * 2f) * 0.5f;
            MarkSpecChanged();
        }

        public void CycleCooling(int delta)
        {
            int count = 3;
            spec.cooling = (EngineCooling)(((int)spec.cooling + delta % count + count) % count);
            MarkSpecChanged();
        }

        public void ToggleAirFallback()
        {
            spec.allowAirFallback = !spec.allowAirFallback;
            RefreshAir();
            RecomputeSheet();
            SyncStationVisual();
            _statusDirty = true;
        }

        private void MarkSpecChanged()
        {
            RecomputeSheet();
            SyncStationVisual();
            _statusDirty = true;
        }

        private void RebuildStatusLine()
        {
            _statusDirty = false;
            string tag = !_sheet.IsMechanicallyValid ? "FAULT"
                : Running ? "TEST RUNNING (FREE)"
                : HasPendingCraftedEngine() ? "ENGINE READY IN BAY"
                : "WORKBENCH READY";
            _statusLine = $"ENGINE WORKS · {GetScaleLabel(spec.scale)} {GetLayoutNote(spec.config, spec.cylinders)} · {Fmt(_sheet.ratedPowerKw, "0")} kW · {tag}";
        }

        public void RestoreState(EngineWorksSpec savedSpec, bool testRunning)
        {
            spec = savedSpec;
            _testRunning = testRunning;
            EnsurePartsBay();
            ClampSpec();
            RefreshAir();
            RecomputeSheet();
            SyncStationVisual();
            _statusDirty = true;
        }
    }
}
