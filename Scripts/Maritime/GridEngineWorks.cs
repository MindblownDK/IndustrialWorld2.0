// Assets/Scripts/VoxelEngine/Maritime/GridEngineWorks.cs
//
// Vertical slice 1 of Engine Works (Roadmap 4.8): a custom engine builder block
// whose configuration, displacement, intake volume, fuel, compression ratio, and
// cooling tie directly into CombustionAirRules, fractionation LiquidType fuels,
// GridBlock.ContentMass / GridEntity.RecalculateMass(), IHeatSourceBlock, and
// ThermalService.ReportWasteHeat. Zero per-frame allocations; 0.2 s FixedUpdate.

using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Thermal;

namespace VoxelEngine.Maritime
{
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

    [Serializable]
    public struct EngineWorksSpec
    {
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
            config = EngineConfiguration.Inline,
            cylinders = 4,
            boreStroke = EngineBoreStroke.Square,
            intakeLitres = 3.0f,
            fuel = LiquidType.Diesel,
            compressionRatio = 16.0f,
            cooling = EngineCooling.RawWater,
            allowAirFallback = true,
        };
    }

    [Flags]
    public enum EngineRefusalFlags : byte
    {
        None               = 0,
        IntakeOversized    = 1 << 0,
        KnockLimitExceeded = 1 << 1,
        CoolingUndersized  = 1 << 2,
        AirStarved         = 1 << 3,
    }

    public struct EngineBalanceSheet
    {
        public float displacementL;
        public float blockVolumeL;
        public float powerKw;
        public float torqueNm;
        public float peakRpm;
        public float sfcKgPerKwh;
        public float airDemandLps;
        public float heatRejectionKw;
        public float coolingCapKw;
        public float knockLimitRatio;
        public float massKg;
        public float airQuality01;
        public EngineRefusalFlags refusals;
        public string primaryRefusal;

        public bool IsValid => refusals == EngineRefusalFlags.None;
    }

    public class GridEngineWorks : GridBlock, IHeatSourceBlock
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

        private const float TickInterval = 0.2f;
        private const float AirRefreshInterval = 1.0f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            Active.Clear();
        }

        [Header("Engine Works Spec")]
        public EngineWorksSpec spec = EngineWorksSpec.Default;

        [SerializeField] private bool _built;
        [SerializeField] private bool _running;

        private EngineBalanceSheet _sheet;
        private CombustionAir _lastAir;
        private float _tickAccum;
        private float _airAccum;
        private string _statusLine = "ENGINE WORKS · DRAFT";
        private bool _statusDirty = true;
        private float _lastWasteReported = -1f;
        private EngineWorksRig _worldRig;

        public static string Fmt(float v, string format) => v.ToString(format, CultureInfo.InvariantCulture);

        public EngineWorksSpec Spec => spec;
        public bool Built => _built;
        public bool Running => _running && _built && Enabled && _sheet.IsValid;
        public EngineBalanceSheet LastSheet => _sheet;
        public CombustionAir LastAir => _lastAir;
        public string StatusLine
        {
            get
            {
                if (_statusDirty) RebuildStatusLine();
                return _statusLine;
            }
        }

        public override float ContentMass => _built ? Mathf.Max(0f, _sheet.massKg - BlockMass) : 0f;

        public float SelfHeatC => Running ? Mathf.Clamp(_sheet.heatRejectionKw * 1.15f, 0f, 380f) : 0f;
        public float NeighbourHeatC => SelfHeatC * 0.42f;

        private void OnEnable()
        {
            if (!Active.Contains(this)) Active.Add(this);
            ClampSpec();
            RefreshAir();
            RecomputeSheet();
            RebuildWorldVisual();
        }

        private void OnDisable()
        {
            Active.Remove(this);
            DestroyWorldVisual();
            if (_lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
        }

        public override void OnPlaced()
        {
            base.OnPlaced();
            if (string.IsNullOrEmpty(blockName)) blockName = "Engine Works";
            ClampSpec();
            RefreshAir();
            RecomputeSheet();
            RebuildWorldVisual();
        }

        public override void OnRemoved()
        {
            DestroyWorldVisual();
            if (_lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
            base.OnRemoved();
        }

        private void DestroyWorldVisual()
        {
            _worldRig?.Dispose();
            _worldRig = null;
        }

        private void RebuildWorldVisual()
        {
            DestroyWorldVisual();
            if (!_built) return;
            _worldRig = EngineWorksMeshBuilder.Build(
                in spec, in _sheet, Running, 0f, transform, gameObject.layer, 0.42f);
            if (_worldRig?.Root != null)
                _worldRig.Root.transform.localPosition = new Vector3(0f, 0.62f, 0f);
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
                if (_worldRig != null)
                {
                    float heatRatio = _sheet.coolingCapKw > 1f ? _sheet.heatRejectionKw / _sheet.coolingCapKw : 1f;
                    _worldRig.ApplyStatusTints(_sheet.refusals, heatRatio, Running);
                }
            }

            if (_worldRig != null && Running)
                _worldRig.StepAnimation(dt, _sheet.peakRpm, true);

            float waste = Running ? _sheet.heatRejectionKw : 0f;
            if (Mathf.Abs(waste - _lastWasteReported) > 0.25f)
            {
                ThermalService.ReportWasteHeat(this, waste);
                _lastWasteReported = waste;
            }
        }

        public void RefreshAir()
        {
            _lastAir = CombustionAirRules.Resolve(
                this,
                airIndependent: false,
                pipeConnected: false,
                pipeCanFeed: false,
                bufferHasOxygen: false,
                allowFallback: spec.allowAirFallback);
        }

        public void RecomputeSheet()
        {
            ClampSpec();
            var prevValid = _sheet.IsValid;
            var prevPower = _sheet.powerKw;
            var prevMass = _sheet.massKg;
            var prevRefusals = _sheet.refusals;

            _sheet = Evaluate(in spec, in _lastAir);

            if (!_sheet.IsValid && _running)
                _running = false;

            if (prevValid != _sheet.IsValid ||
                prevRefusals != _sheet.refusals ||
                Mathf.Abs(prevPower - _sheet.powerKw) > 0.5f ||
                Mathf.Abs(prevMass - _sheet.massKg) > 0.5f)
            {
                _statusDirty = true;
                if (_built && Mathf.Abs(prevMass - _sheet.massKg) > 0.5f)
                    Grid?.RecalculateMass();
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
            EngineConfiguration.V       => $"2×{Mathf.Max(1, cyl / 2)}",
            EngineConfiguration.W       => $"3×{Mathf.Max(1, cyl / 3)}",
            EngineConfiguration.Radial  => $"{cyl}-star",
            EngineConfiguration.Boxer   => $"flat-{cyl}",
            EngineConfiguration.Opposed => $"{Mathf.Max(1, cyl / 2)}×2",
            EngineConfiguration.Turbine => $"{Mathf.Max(1, cyl)}-stg",
            _                           => cyl.ToString(),
        };

        public static string GetAirExplanation(CombustionAir air, bool allowFallback)
        {
            if (air.Source != AirSource.None) return string.Empty;
            if (!allowFallback)
                return "Strict mode requires piped O2. Enable Room Air or connect an O2 line.";
            return "No ambient/room air reaching intake — place in open atmosphere or ventilate the room.";
        }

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

        public static float GetFuelKnockLimit(LiquidType fuel) => fuel switch
        {
            LiquidType.Gasoline     => 11.5f,
            LiquidType.Lpg          => 12.5f,
            LiquidType.Kerosene     => 14.0f,
            LiquidType.Biofuel      => 17.5f,
            LiquidType.LiquidFuel   => 18.0f,
            LiquidType.Diesel       => 20.0f,
            LiquidType.MarineGasOil => 21.0f,
            LiquidType.HeavyFuelOil => 22.0f,
            _                       => 14.0f,
        };

        private static float GetFuelEnergyFactor(LiquidType fuel) => fuel switch
        {
            LiquidType.Gasoline     => 1.08f,
            LiquidType.Lpg          => 0.96f,
            LiquidType.Kerosene     => 1.04f,
            LiquidType.Biofuel      => 0.90f,
            LiquidType.LiquidFuel   => 1.00f,
            LiquidType.Diesel       => 1.12f,
            LiquidType.MarineGasOil => 1.16f,
            LiquidType.HeavyFuelOil => 1.18f,
            _                       => 1.00f,
        };

        private static float GetFuelHeatFactor(LiquidType fuel) => fuel switch
        {
            LiquidType.Gasoline     => 1.12f,
            LiquidType.Lpg          => 0.92f,
            LiquidType.Kerosene     => 1.08f,
            LiquidType.Biofuel      => 0.96f,
            LiquidType.LiquidFuel   => 1.00f,
            LiquidType.Diesel       => 1.02f,
            LiquidType.MarineGasOil => 1.06f,
            LiquidType.HeavyFuelOil => 1.16f,
            _                       => 1.00f,
        };

        public static float GetCoolingCapacityKw(EngineCooling cooling) => cooling switch
        {
            EngineCooling.Air        => 65f,
            EngineCooling.RawWater   => 320f,
            EngineCooling.ClosedLoop => 650f,
            _                        => 65f,
        };

        public static EngineBalanceSheet Evaluate(in EngineWorksSpec s, in CombustionAir air)
        {
            var b = new EngineBalanceSheet();
            int cyl = Mathf.Clamp(s.cylinders, 1, 16);
            bool turbine = s.config == EngineConfiguration.Turbine;

            float configPowerMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.12f,
                EngineConfiguration.W       => 1.24f,
                EngineConfiguration.Radial  => 1.08f,
                EngineConfiguration.Boxer   => 0.98f,
                EngineConfiguration.Opposed => 1.05f,
                EngineConfiguration.Turbine => 1.45f,
                _                           => 1.00f,
            };

            float configHeatMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.10f,
                EngineConfiguration.W       => 1.22f,
                EngineConfiguration.Radial  => 0.94f,
                EngineConfiguration.Boxer   => 0.92f,
                EngineConfiguration.Opposed => 1.04f,
                EngineConfiguration.Turbine => 1.38f,
                _                           => 1.00f,
            };

            float configMassMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.14f,
                EngineConfiguration.W       => 1.28f,
                EngineConfiguration.Radial  => 1.18f,
                EngineConfiguration.Boxer   => 0.96f,
                EngineConfiguration.Opposed => 1.08f,
                EngineConfiguration.Turbine => 0.88f,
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

            float perCylL = turbine ? 0.85f : 0.65f * boreDispMul;
            b.displacementL = Mathf.Max(0.5f, (turbine ? Mathf.Max(2, cyl / 2) : cyl) * perCylL);
            b.blockVolumeL = Mathf.Max(2.5f, b.displacementL * (turbine ? 2.4f : 2.1f) * configMassMul);

            float intakeRatio = Mathf.Clamp(s.intakeLitres / Mathf.Max(0.5f, b.displacementL * 1.15f), 0.35f, 1.35f);
            float compMul = 0.72f + (Mathf.Clamp(s.compressionRatio, 6f, 22f) - 6f) * 0.035f;
            float airQ = air.Source == AirSource.None ? 0f : Mathf.Clamp01(air.Quality01);
            b.airQuality01 = airQ;

            float fuelE = GetFuelEnergyFactor(s.fuel);
            float fuelH = GetFuelHeatFactor(s.fuel);
            float rawKw = b.displacementL * 24f * configPowerMul * borePowerMul * fuelE * compMul * intakeRatio;
            b.powerKw = rawKw * Mathf.Max(0.15f, airQ);
            b.peakRpm = baseRpm;
            b.torqueNm = turbine ? rawKw * 1.6f : (b.powerKw * 9549f) / Mathf.Max(600f, b.peakRpm) * boreTorqueMul;
            b.airDemandLps = b.displacementL * (turbine ? 18f : 7.5f) * Mathf.Max(0.6f, intakeRatio);
            b.heatRejectionKw = rawKw * 0.62f * configHeatMul * fuelH * (0.85f + (s.compressionRatio - 6f) * 0.025f);
            b.sfcKgPerKwh = Mathf.Clamp((0.26f / (compMul * fuelE)) * (turbine ? 1.18f : 1.0f), 0.14f, 0.58f);
            b.coolingCapKw = GetCoolingCapacityKw(s.cooling);
            b.knockLimitRatio = GetFuelKnockLimit(s.fuel);
            b.massKg = 140f + b.displacementL * 68f * configMassMul + (s.cooling == EngineCooling.ClosedLoop ? 95f : s.cooling == EngineCooling.RawWater ? 45f : 0f);

            var flags = EngineRefusalFlags.None;
            string reason = null;

            if (s.intakeLitres > b.blockVolumeL)
            {
                flags |= EngineRefusalFlags.IntakeOversized;
                reason ??= $"Intake ({Fmt(s.intakeLitres, "0.#")} L) > block volume ({Fmt(b.blockVolumeL, "0.#")} L) - lower Intake L or raise Cylinders/Config";
            }
            if (s.compressionRatio > b.knockLimitRatio + 0.05f)
            {
                flags |= EngineRefusalFlags.KnockLimitExceeded;
                reason ??= $"Compression {Fmt(s.compressionRatio, "0.#")}:1 > {s.fuel.DisplayName()} knock limit ({Fmt(b.knockLimitRatio, "0.#")}:1) - lower Compression or switch fuel";
            }
            if (b.heatRejectionKw > b.coolingCapKw)
            {
                flags |= EngineRefusalFlags.CoolingUndersized;
                reason ??= $"Heat ({Fmt(b.heatRejectionKw, "0")} kW) > {s.cooling} cooling ({Fmt(b.coolingCapKw, "0")} kW) - upgrade Cooling or lower Compression/Cylinders";
            }
            if (air.Source == AirSource.None)
            {
                flags |= EngineRefusalFlags.AirStarved;
                reason ??= $"Air starved ({air.Label}) - open intake side, ventilate room, or plumb O2";
            }

            b.refusals = flags;
            b.primaryRefusal = reason ?? string.Empty;
            return b;
        }

        public bool TryCommitBuild(out string reason)
        {
            RefreshAir();
            RecomputeSheet();
            if (!_sheet.IsValid)
            {
                reason = _sheet.primaryRefusal;
                return false;
            }
            _built = true;
            _statusDirty = true;
            Grid?.RecalculateMass();
            RebuildWorldVisual();
            reason = string.Empty;
            return true;
        }

        public void SetRunning(bool on)
        {
            if (on && !_built)
            {
                if (!TryCommitBuild(out _)) return;
            }
            RefreshAir();
            RecomputeSheet();
            _running = on && _built && _sheet.IsValid;
            _statusDirty = true;
            if (_worldRig != null)
            {
                float heatRatio = _sheet.coolingCapKw > 1f ? _sheet.heatRejectionKw / _sheet.coolingCapKw : 1f;
                _worldRig.ApplyStatusTints(_sheet.refusals, heatRatio, _running);
            }
            if (!_running && _lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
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
            _statusDirty = true;
        }

        private void MarkSpecChanged()
        {
            _built = false;
            _running = false;
            DestroyWorldVisual();
            RecomputeSheet();
            _statusDirty = true;
            Grid?.RecalculateMass();
        }

        private void RebuildStatusLine()
        {
            _statusDirty = false;
            string tag = !_sheet.IsValid
                ? "REFUSED"
                : Running ? "RUNNING"
                : _built ? "BUILT · IDLE"
                : "DRAFT";
            _statusLine = $"{spec.config} {spec.cylinders} · {Fmt(_sheet.displacementL, "0.#")} L {spec.fuel.DisplayName()} · {Fmt(_sheet.powerKw, "0")} kW · {_lastAir.Label} · {Fmt(_sheet.massKg, "0")} kg · {tag}";
        }

        public void RestoreState(EngineWorksSpec savedSpec, bool built, bool running)
        {
            spec = savedSpec;
            _built = built;
            _running = running;
            ClampSpec();
            RefreshAir();
            RecomputeSheet();
            RebuildWorldVisual();
            _statusDirty = true;
            Grid?.RecalculateMass();
        }
    }
}
