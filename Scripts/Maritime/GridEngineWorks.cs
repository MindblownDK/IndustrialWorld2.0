// Assets/Scripts/VoxelEngine/Maritime/GridEngineWorks.cs
//
// Engine Works custom engine builder block (18.48.2).
// - Fixes standalone/unmounted block air check (falls back to PressureRules.SampleAmbient
//   when block.Grid == null) and adds a Studio Preview Environment switch (Site / 1 atm / Vacuum).
// - Decouples BUILD SPEC (mechanical validity only) from RUN ENGINE (requires live air).
// - Always computes RATED kW/Nm separately from air-starved ACTUAL kW/Nm.
// - Zero Update() loops; zero per-frame allocations; clean Dispose() on teardown.

using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Pressure;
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

    public enum EnginePreviewEnv : byte
    {
        Site   = 0,
        OneAtm = 1,
        Vacuum = 2,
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
        public float airDemandLps;
        public float heatRejectionKw;
        public float coolingCapKw;
        public float knockLimitRatio;
        public float massKg;
        public float airQuality01;
        public bool airStarved;
        public EngineRefusalFlags mechRefusals;
        public string primaryMechRefusal;

        public bool IsMechanicallyValid => mechRefusals == EngineRefusalFlags.None;
        public bool CanRun => IsMechanicallyValid && !airStarved;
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

        private EnginePreviewEnv _previewEnv = EnginePreviewEnv.Site;
        private EngineBalanceSheet _sheet;
        private CombustionAir _lastAir;
        private string _airDiag = "Ambient Planet Air";
        private float _tickAccum;
        private float _airAccum;
        private string _statusLine = "ENGINE WORKS · DRAFT";
        private bool _statusDirty = true;
        private float _lastWasteReported = -1f;
        private EngineWorksRig _worldRig;

        public static string Fmt(float v, string format) => v.ToString(format, CultureInfo.InvariantCulture);

        public EngineWorksSpec Spec => spec;
        public EnginePreviewEnv PreviewEnv => _previewEnv;
        public bool Built => _built;
        public bool Running => _running && _built && Enabled && _sheet.CanRun;
        public EngineBalanceSheet LastSheet => _sheet;
        public CombustionAir LastAir => _lastAir;
        public string AirDiagnostics => _airDiag;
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
            // Apply same base-clearance check as studio so nothing ever clips into the block floor
            _worldRig = EngineWorksMeshBuilder.Build(
                in spec, in _sheet, Running, 0f, transform, gameObject.layer, 0.42f, 0.62f, 0.50f);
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
                    _worldRig.ApplyStatusTints(_sheet.mechRefusals, _sheet.airStarved, heatRatio, Running, dt);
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

        public void CyclePreviewEnv(int delta = 1)
        {
            int count = 3;
            _previewEnv = (EnginePreviewEnv)(((int)_previewEnv + delta % count + count) % count);
            RefreshAir();
            RecomputeSheet();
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

            // On a mounted grid block, use the single shared CombustionAirRules contract.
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
                {
                    _airDiag = $"Ambient Planet Air ({Fmt(_lastAir.Quality01 * 100f, "0")}%)";
                }
                else if (_lastAir.Source == AirSource.RoomAir)
                {
                    _airDiag = $"Room O2 ({Fmt(_lastAir.Quality01 * 100f, "0")}%)";
                }
                else if (_lastAir.Source == AirSource.PipedOxygen)
                {
                    _airDiag = "Piped O2 (100%)";
                }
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

            // Unmounted/standalone test block: sample planet ambient air directly so outdoor blocks work!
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
                // Fallback safety when placed on a raw test scene without planetary pressure volume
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
            var prevMass = _sheet.massKg;

            _sheet = Evaluate(in spec, in _lastAir);

            if (!_sheet.CanRun && _running)
                _running = false;

            if (prevMech != _sheet.mechRefusals ||
                prevAir != _sheet.airStarved ||
                Mathf.Abs(prevRated - _sheet.ratedPowerKw) > 0.5f ||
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
            EngineCooling.Air        => 85f,
            EngineCooling.RawWater   => 380f,
            EngineCooling.ClosedLoop => 800f,
            _                        => 85f,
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

            float perCylL = turbine ? 0.85f : 0.65f * boreDispMul;
            b.displacementL = Mathf.Max(0.5f, (turbine ? Mathf.Max(2, cyl / 2) : cyl) * perCylL);
            b.blockVolumeL = Mathf.Max(3.5f, b.displacementL * (turbine ? 2.4f : 2.1f) * configMassMul);

            float intakeRatio = Mathf.Clamp(s.intakeLitres / Mathf.Max(0.5f, b.displacementL * 1.15f), 0.40f, 1.35f);
            float compMul = 0.72f + (Mathf.Clamp(s.compressionRatio, 6f, 22f) - 6f) * 0.035f;
            float airQ = air.Source == AirSource.None ? 0f : Mathf.Clamp01(air.Quality01);
            b.airQuality01 = airQ;
            b.airStarved = air.Source == AirSource.None;

            float fuelE = GetFuelEnergyFactor(s.fuel);
            float fuelH = GetFuelHeatFactor(s.fuel);
            b.ratedPowerKw = b.displacementL * 28f * configPowerMul * borePowerMul * fuelE * compMul * intakeRatio;
            b.peakRpm = baseRpm;
            b.ratedTorqueNm = turbine ? b.ratedPowerKw * 1.6f : (b.ratedPowerKw * 9549f) / Mathf.Max(600f, b.peakRpm) * boreTorqueMul;

            // Actual live output scales by available combustion air quality (0 when starved)
            b.actualPowerKw = b.ratedPowerKw * airQ;
            b.actualTorqueNm = b.ratedTorqueNm * airQ;

            b.airDemandLps = b.displacementL * (turbine ? 18f : 7.5f) * Mathf.Max(0.6f, intakeRatio);
            b.heatRejectionKw = b.ratedPowerKw * 0.54f * configHeatMul * fuelH * (0.85f + (s.compressionRatio - 6f) * 0.024f);
            b.sfcKgPerKwh = Mathf.Clamp((0.26f / (compMul * fuelE)) * (turbine ? 1.18f : 1.0f), 0.14f, 0.58f);
            b.coolingCapKw = GetCoolingCapacityKw(s.cooling);
            b.knockLimitRatio = GetFuelKnockLimit(s.fuel);
            b.massKg = 140f + b.displacementL * 62f * configMassMul + (s.cooling == EngineCooling.ClosedLoop ? 90f : s.cooling == EngineCooling.RawWater ? 42f : 0f);

            // Mechanical refusals ONLY (air supply is a runtime readiness check, never blocks BUILD SPEC)
            var flags = EngineRefusalFlags.None;
            string reason = null;
            if (s.intakeLitres > b.blockVolumeL)
            {
                flags |= EngineRefusalFlags.IntakeOversized;
                reason ??= $"Intake ({Fmt(s.intakeLitres, "0.#")} L) > block volume ({Fmt(b.blockVolumeL, "0.#")} L) — lower Intake L";
            }
            if (s.compressionRatio > b.knockLimitRatio + 0.05f)
            {
                flags |= EngineRefusalFlags.KnockLimitExceeded;
                reason ??= $"Compression {Fmt(s.compressionRatio, "0.#")}:1 > {s.fuel.DisplayName()} knock limit ({Fmt(b.knockLimitRatio, "0.#")}:1)";
            }
            if (b.heatRejectionKw > b.coolingCapKw)
            {
                flags |= EngineRefusalFlags.CoolingUndersized;
                reason ??= $"Heat ({Fmt(b.heatRejectionKw, "0")} kW) > {s.cooling} cooling ({Fmt(b.coolingCapKw, "0")} kW) — upgrade Cooling";
            }

            b.mechRefusals = flags;
            b.primaryMechRefusal = reason ?? string.Empty;
            return b;
        }

        public bool TryCommitBuild(out string reason)
        {
            RefreshAir();
            RecomputeSheet();
            if (!_sheet.IsMechanicallyValid)
            {
                reason = _sheet.primaryMechRefusal;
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
            _running = on && _built && _sheet.CanRun;
            _statusDirty = true;
            if (_worldRig != null)
            {
                float heatRatio = _sheet.coolingCapKw > 1f ? _sheet.heatRejectionKw / _sheet.coolingCapKw : 1f;
                _worldRig.ApplyStatusTints(_sheet.mechRefusals, _sheet.airStarved, heatRatio, _running, 0f);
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
            string tag = !_sheet.IsMechanicallyValid
                ? "FAULT"
                : Running ? "RUNNING"
                : _built ? (_sheet.airStarved ? "BUILT · NO AIR" : "BUILT · READY")
                : (_sheet.airStarved ? "DRAFT · NO AIR" : "DRAFT");
            _statusLine = $"{GetLayoutNote(spec.config, spec.cylinders)} · {Fmt(_sheet.displacementL, "0.#")} L {spec.fuel.DisplayName()} · {Fmt(_sheet.ratedPowerKw, "0")} kW · {_lastAir.Label} · {Fmt(_sheet.massKg, "0")} kg · {tag}";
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
