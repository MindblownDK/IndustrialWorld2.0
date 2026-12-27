// Assets/Scripts/VoxelEngine/Maritime/GridCustomEngine.cs
//
// Custom Engine Assembly item payload + live placed engine block (19.0.1).
// - Hides/disables any leftover placeholder prefab MeshRenderer/Collider so no
//   grey cube ever slices through the sculpted EngineWorksMeshBuilder geometry.
// - Grounds the procedural mesh flush on its support surface at all 4 scales.
// - Fits tight compound BoxColliders directly from the built sub-assembly mesh
//   bounds (no giant placeholder hitbox, no unclickable overhangs).
// - Restores internal Fuel & Coolant buffers auto-refilled from connected
//   GridLiquidNetwork / same-grid GridLiquidTank blocks on the 0.2 s FixedUpdate
//   accumulator (zero Update(), zero per-frame allocations).
// - Dual output contract: MechanicalNodeType.Engine torque/RPM + GridBlock.PowerOutput watts.

using System;
using System.Collections.Generic;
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
    [Serializable]
    public sealed class CustomEnginePayload
    {
        public string instanceId = "";
        public string displayName = "Custom Engine";
        public EngineWorksSpec spec = EngineWorksSpec.Default;
        public float ratedPowerKw;
        public float ratedTorqueNm;
        public float massKg;
    }

    public static class CustomEngineItems
    {
        public const string ItemId = "gitem_custom_engine";

        public static GridBlockItem ResolveItemDefinition()
        {
            var wsp = WorldStatePersistence.Instance;
            if (wsp == null) return null;
            return wsp.FindItemById(ItemId) as GridBlockItem;
        }

        public static ItemStack CreateStack(GridBlockItem itemDef, in EngineWorksSpec spec, in EngineBalanceSheet sheet)
        {
            var payload = new CustomEnginePayload
            {
                instanceId = Guid.NewGuid().ToString("N"),
                displayName = GridEngineWorks.BuildDisplayName(in spec, in sheet),
                spec = spec,
                ratedPowerKw = sheet.ratedPowerKw,
                ratedTorqueNm = sheet.ratedTorqueNm,
                massKg = sheet.massKg,
            };
            return new ItemStack
            {
                item = itemDef,
                count = 1,
                durability = 0,
                charge = 0,
                payload = payload,
            };
        }

        public static ItemStack CreateStackFromPayload(GridBlockItem itemDef, CustomEnginePayload payload)
        {
            if (itemDef == null || payload == null) return new ItemStack();
            return new ItemStack
            {
                item = itemDef,
                count = 1,
                durability = 0,
                charge = 0,
                payload = payload,
            };
        }

        public static string DescribeStack(ItemStack stack)
        {
            if (stack == null || stack.IsEmpty) return "";
            if (stack.payload is CustomEnginePayload cep && !string.IsNullOrEmpty(cep.displayName))
                return cep.displayName;
            return stack.item != null ? stack.item.displayName : "Item";
        }
    }

    [DisallowMultipleComponent]
    public class GridCustomEngine : MaritimeBlockBase, IGridDataProvider, IHeatSourceBlock
    {
        // Shared maritime thermal constants (previously hosted on GridMaritimeEngine).
        public const float AmbientTemperatureC = 25f;
        public const float KnockingTemperatureC = 90f;
        public const float CriticalTemperatureC = 100f;
        public const float RecoverTemperatureC = 80f;
        public const float MaxTemperatureC = 130f;
        public const float EfficiencyChipDryHeatRate = 5.2f;
        public const float RadiatorWaterDrawPerModule = 2f;

        public static readonly List<GridCustomEngine> Active = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry() => Active.Clear();

        private const float TickInterval = 0.2f;
        private const float AirRefreshInterval = 1.0f;
        private const string ColliderHolderName = "__CustomEngineColliders";

        public override MechanicalNodeType NodeType => MechanicalNodeType.Engine;

        [Header("Custom Engine Spec")]
        public EngineWorksSpec spec = EngineWorksSpec.Default;
        public string instanceId = "";

        [SerializeField] private bool _running = true;
        [SerializeField] private bool _outOfFuel;
        [SerializeField] private float _fuelBufferL;
        [SerializeField] private float _coolantBufferL;

        private EngineBalanceSheet _sheet;
        private CombustionAir _lastAir;
        private EngineWorksRig _rig;
        private GameObject _colliderHolder;
        private float _tickAccum;
        private float _airAccum;
        private float _gridFuelAvailL;
        private float _liveFuelLps;
        private float _lastWasteReported = -1f;
        private float _currentTorque;
        private float _currentRpm;
        private bool _returnedOnDismantle;
        private bool _statusDirty = true;
        private string _statusLine = "CUSTOM ENGINE";

        private static readonly List<GridLiquidTank> _tankScratch = new(8);

        public EngineWorksSpec Spec => spec;
        public EngineScale Scale => spec.scale;
        public EngineBalanceSheet LastSheet => _sheet;
        public CombustionAir LastAir => _lastAir;
        public bool OutOfFuel => _outOfFuel;
        public float FuelBufferL => _fuelBufferL;
        public float CoolantBufferL => _coolantBufferL;
        public float GridFuelAvailableL => _gridFuelAvailL;
        public float FuelAvailableL => _fuelBufferL + _gridFuelAvailL;
        public float LiveFuelBurnLps => _liveFuelLps;
        public float CurrentTorque => _currentTorque;
        public float CurrentRPM => _currentRpm;
        public bool HasCoolantTank => spec.cooling != EngineCooling.Air;
        public bool IsOverheating => _sheet.coolingCapKw > 1f && _sheet.heatRejectionKw > _sheet.coolingCapKw * 0.96f;
        public bool Running => _running && Enabled && _sheet.CanRun && !_outOfFuel;

        public float FuelBufferCapacityL => spec.scale switch
        {
            EngineScale.Small   => 120f,
            EngineScale.Medium  => 360f,
            EngineScale.Large   => 1000f,
            EngineScale.Massive => 2800f,
            _                   => 120f,
        };

        public float CoolantBufferCapacityL => !HasCoolantTank ? 0f : spec.scale switch
        {
            EngineScale.Small   => 80f,
            EngineScale.Medium  => 240f,
            EngineScale.Large   => 700f,
            EngineScale.Massive => 1800f,
            _                   => 80f,
        };

        public float FuelBufferFill01 => FuelBufferCapacityL > 0f ? Mathf.Clamp01(_fuelBufferL / FuelBufferCapacityL) : 0f;
        public float CoolantBufferFill01 => CoolantBufferCapacityL > 0f ? Mathf.Clamp01(_coolantBufferL / CoolantBufferCapacityL) : 0f;

        public float EstimatedFuelSecondsRemaining
        {
            get
            {
                float burn = Running ? _liveFuelLps : _sheet.fuelBurnLps;
                if (burn <= 0.0001f) return 0f;
                return FuelAvailableL / burn;
            }
        }

        public static string FormatDuration(float seconds)
        {
            if (seconds <= 0.5f || float.IsNaN(seconds) || float.IsInfinity(seconds)) return "--";
            int total = Mathf.RoundToInt(seconds);
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            if (h > 0) return $"{h}h {m:00}m";
            if (m > 0) return $"{m}m {s:00}s";
            return $"{s}s";
        }

        // Dual output contract: electrical watts + maritime mechanical torque/RPM
        public override float PowerOutput => Running ? _sheet.actualPowerKw * 1000f : 0f;
        public override float ContentMass => Mathf.Max(0f, _sheet.massKg - BlockMass)
            + _fuelBufferL * Mathf.Max(0.5f, spec.fuel.DensityKgPerL())
            + _coolantBufferL * 1.0f;

        public float SelfHeatC => Running ? Mathf.Clamp(_sheet.heatRejectionKw * 1.15f, 0f, 380f) : 0f;
        public float NeighbourHeatC => SelfHeatC * 0.42f;

        public string SourceName => !string.IsNullOrEmpty(blockName) ? blockName : "Custom Engine";
        public string DataCategory => "Custom Engines";

        public string StatusLine
        {
            get
            {
                if (_statusDirty) RebuildStatusLine();
                return _statusLine;
            }
        }

        public string GetDisplayData()
        {
            return $"{GridEngineWorks.GetScaleLabel(spec.scale)} {GridEngineWorks.GetLayoutNote(spec.config, spec.cylinders)}\n" +
                   $"Fuel: {spec.fuel.DisplayName()} ({GridEngineWorks.Fmt(FuelAvailableL, "0.#")} L)\n" +
                   $"Burn: {GridEngineWorks.Fmt(_liveFuelLps * 60f, "0.0")} L/m\n" +
                   $"Out: {GridEngineWorks.Fmt(Running ? _sheet.actualPowerKw : 0f, "0")} kW · {GridEngineWorks.Fmt(_currentTorque, "0")} N·m\n" +
                   $"State: {(Running ? "RUNNING" : _outOfFuel ? "OUT OF FUEL" : _sheet.airStarved ? "NO AIR" : "STANDBY")}";
        }

        public void ToggleAirFallback()
        {
            spec.allowAirFallback = !spec.allowAirFallback;
            RefreshAir();
            RecomputeSheet();
            _statusDirty = true;
        }

        public void ApplyPayload(CustomEnginePayload payload)
        {
            if (payload == null) return;
            spec = payload.spec;
            instanceId = string.IsNullOrEmpty(payload.instanceId) ? Guid.NewGuid().ToString("N") : payload.instanceId;
            _fuelBufferL = Mathf.Clamp(_fuelBufferL, 0f, FuelBufferCapacityL);
            _coolantBufferL = Mathf.Clamp(_coolantBufferL, 0f, CoolantBufferCapacityL);
            _outOfFuel = false;
            _returnedOnDismantle = false;
            RefreshAir();
            RecomputeSheet();
            blockName = GridEngineWorks.BuildDisplayName(in spec, in _sheet);
            BlockMass = Mathf.Max(100f, _sheet.massKg);
            RebuildVisualAndCollider();
            _statusDirty = true;
            Grid?.RecalculateMass();
        }

        public ItemStack TryTakeReturnStack(GridBlockItem fallbackItem = null)
        {
            if (_returnedOnDismantle) return new ItemStack();
            _returnedOnDismantle = true;

            var def = fallbackItem ?? (SourceItem as GridBlockItem) ?? CustomEngineItems.ResolveItemDefinition();
            if (def == null) return new ItemStack();

            var payload = new CustomEnginePayload
            {
                instanceId = string.IsNullOrEmpty(instanceId) ? Guid.NewGuid().ToString("N") : instanceId,
                displayName = GridEngineWorks.BuildDisplayName(in spec, in _sheet),
                spec = spec,
                ratedPowerKw = _sheet.ratedPowerKw,
                ratedTorqueNm = _sheet.ratedTorqueNm,
                massKg = _sheet.massKg,
            };
            return CustomEngineItems.CreateStackFromPayload(def, payload);
        }

        public bool DismantleToPlayer()
        {
            if (NetworkSession.Mode == SessionMode.Client) return false;
            var stack = TryTakeReturnStack();
            if (stack != null && !stack.IsEmpty)
            {
                var pInv = GameUIController.Instance != null ? GameUIController.Instance.inventory : null;
                if (pInv != null && pInv.container != null)
                {
                    var left = pInv.container.Insert(stack);
                    if (left != null && !left.IsEmpty)
                        DroppedItem.Spawn(left, transform.position + Vector3.up * 0.8f, Vector3.up);
                }
                else
                {
                    DroppedItem.Spawn(stack, transform.position + Vector3.up * 0.8f, Vector3.up);
                }
            }
            if (Grid != null) Grid.RemoveBlock(GridPos);
            else Destroy(gameObject);
            return true;
        }

        public void SetRunning(bool on)
        {
            if (!on)
            {
                _running = false;
                _liveFuelLps = 0f;
                _currentTorque = 0f;
                _currentRpm = 0f;
                _statusDirty = true;
                if (_lastWasteReported > 0f)
                {
                    ThermalService.ReportWasteHeat(this, 0f);
                    _lastWasteReported = 0f;
                }
                return;
            }
            RefreshAir();
            RecomputeSheet();
            if (!_sheet.CanRun) return;
            _gridFuelAvailL = SampleGridFuelL(spec.fuel);
            if (FuelAvailableL < 0.01f)
            {
                _outOfFuel = true;
                _running = false;
                _statusDirty = true;
                return;
            }
            _outOfFuel = false;
            _running = true;
            _statusDirty = true;
        }

        private void OnEnable()
        {
            if (!Active.Contains(this)) Active.Add(this);
            RefreshAir();
            RecomputeSheet();
            RebuildVisualAndCollider();
        }

        private void OnDisable()
        {
            Active.Remove(this);
            DestroyVisual();
            if (_lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
        }

        public override void OnPlaced()
        {
            base.OnPlaced();
            RefreshAir();
            RecomputeSheet();
            if (string.IsNullOrEmpty(instanceId)) instanceId = Guid.NewGuid().ToString("N");
            blockName = GridEngineWorks.BuildDisplayName(in spec, in _sheet);
            RebuildVisualAndCollider();
            _statusDirty = true;
        }

        public override void OnRemoved()
        {
            DestroyVisual();
            if (_lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
            base.OnRemoved();
        }

        private void DestroyVisual()
        {
            _rig?.Dispose();
            _rig = null;
            if (_colliderHolder != null)
            {
                if (Application.isPlaying) Destroy(_colliderHolder);
                else DestroyImmediate(_colliderHolder);
                _colliderHolder = null;
            }
        }

        /// <summary>Hides placeholder cube renderers/colliders, grounds the procedural engine
        /// flush on the support surface, and fits tight compound BoxColliders to the real
        /// built sub-assembly mesh bounds.</summary>
        private void RebuildVisualAndCollider()
        {
            DestroyVisual();

            // 1) Disable ALL pre-existing placeholder renderers & colliders from the base prefab.
            var existingRenderers = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < existingRenderers.Length; i++)
                existingRenderers[i].enabled = false;
            var existingColliders = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < existingColliders.Length; i++)
                existingColliders[i].enabled = false;

            float cs = EffectiveCellSize;
            float visScale = GridEngineWorks.GetVisualScale(spec.scale);

            // 2) Build exact sculpted EngineWorksMeshBuilder geometry at tier physical scale.
            _rig = EngineWorksMeshBuilder.Build(
                in spec, in _sheet, Running, 0f, transform, gameObject.layer,
                uniformScale: visScale,
                restRootY: 0f,
                deckClearanceY: -cs * 0.48f);

            if (_rig == null || _rig.Root == null) return;

            // 3) Measure true local bounds across all built MeshRenderers and ground flush on deck.
            float minLocalY = float.PositiveInfinity;
            var rigRenderers = _rig.Root.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < rigRenderers.Length; i++)
            {
                var mf = rigRenderers[i].GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                Vector3 c = mb.center;
                Vector3 e = mb.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 wp = rigRenderers[i].transform.TransformPoint(c + Vector3.Scale(e, new Vector3(sx, sy, sz)));
                    Vector3 lp = transform.InverseTransformPoint(wp);
                    if (lp.y < minLocalY) minLocalY = lp.y;
                }
            }

            if (float.IsFinite(minLocalY))
            {
                float targetFloorY = -cs * 0.50f;
                Vector3 p = _rig.Root.transform.localPosition;
                p.y += targetFloorY - minLocalY;
                _rig.Root.transform.localPosition = p;
            }

            // 4) Fit tight compound BoxColliders directly to the real procedural sub-assemblies.
            _colliderHolder = new GameObject(ColliderHolderName) { layer = gameObject.layer };
            _colliderHolder.transform.SetParent(transform, false);
            AddGroupCollider(_rig.Root.transform, excludeNestedGroups: true);
            AddGroupCollider(_rig.OilSumpGroup, false);
            AddGroupCollider(_rig.HeadGroup, false);
            AddGroupCollider(_rig.ShroudGroup, false);
            AddGroupCollider(_rig.IntakeGroup, false);
            AddGroupCollider(_rig.ExhaustGroup, false);
            AddGroupCollider(_rig.CoolingGroup, false);
            AddGroupCollider(_rig.CrankPivot, false);
            AddGroupCollider(_rig.FanPivot, false);

            // Guarantee at least one clickable collider even on unexpected degenerate meshes.
            if (_colliderHolder.GetComponent<Collider>() == null)
            {
                var fb = _colliderHolder.AddComponent<BoxCollider>();
                var fp = GridEngineWorks.GetFootprintSize(spec.scale);
                fb.size = new Vector3(fp.x * cs * 0.85f, fp.y * cs * 0.85f, fp.z * cs * 0.85f);
                fb.center = new Vector3(0f, (fp.y - 1) * cs * 0.5f, 0f);
            }
        }

        private void AddGroupCollider(Transform group, bool excludeNestedGroups)
        {
            if (group == null || _colliderHolder == null) return;
            bool hasAny = false;
            Vector3 mn = Vector3.zero, mx = Vector3.zero;
            var mfs = group.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < mfs.Length; i++)
            {
                var mf = mfs[i];
                if (mf == null || mf.sharedMesh == null) continue;
                if (excludeNestedGroups && IsUnderSubGroup(mf.transform)) continue;
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;

                Bounds mb = mf.sharedMesh.bounds;
                Vector3 c = mb.center;
                Vector3 e = mb.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 wp = mf.transform.TransformPoint(c + Vector3.Scale(e, new Vector3(sx, sy, sz)));
                    Vector3 lp = transform.InverseTransformPoint(wp);
                    if (!hasAny) { mn = mx = lp; hasAny = true; }
                    else { mn = Vector3.Min(mn, lp); mx = Vector3.Max(mx, lp); }
                }
            }
            if (!hasAny) return;
            Vector3 boxSize = mx - mn;
            if (boxSize.x < 0.04f && boxSize.y < 0.04f && boxSize.z < 0.04f) return;
            var col = _colliderHolder.AddComponent<BoxCollider>();
            col.center = (mn + mx) * 0.5f;
            col.size = new Vector3(Mathf.Max(0.08f, boxSize.x), Mathf.Max(0.08f, boxSize.y), Mathf.Max(0.08f, boxSize.z));
        }

        private bool IsUnderSubGroup(Transform t)
        {
            while (t != null && t != _rig.Root.transform)
            {
                if (t == _rig.OilSumpGroup || t == _rig.HeadGroup || t == _rig.ShroudGroup
                    || t == _rig.IntakeGroup || t == _rig.ExhaustGroup || t == _rig.CoolingGroup
                    || t == _rig.GuideGroup || t == _rig.CrankPivot || t == _rig.FanPivot)
                    return true;
                t = t.parent;
            }
            return false;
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
                _gridFuelAvailL = SampleGridFuelL(spec.fuel);
                _statusDirty = true;
                if (_rig != null)
                {
                    float heatRatio = _sheet.coolingCapKw > 1f ? _sheet.heatRejectionKw / _sheet.coolingCapKw : 1f;
                    _rig.ApplyStatusTints(_sheet.mechRefusals, _sheet.airStarved, heatRatio, Running, dt);
                }
            }

            // Host-authoritative internal tank refill from connected GridLiquidNetwork / same-grid tanks.
            if (NetworkSession.Mode != SessionMode.Client && Grid != null)
            {
                float fuelSpace = FuelBufferCapacityL - _fuelBufferL;
                if (fuelSpace > 0.05f)
                {
                    float wantRefill = Mathf.Min(fuelSpace, Mathf.Max(12f, _sheet.fuelBurnLps * 6f) * dt);
                    float got = DrawFuelFromGrid(spec.fuel, wantRefill);
                    if (got > 0f) _fuelBufferL += got;
                }
                if (HasCoolantTank)
                {
                    float coolSpace = CoolantBufferCapacityL - _coolantBufferL;
                    if (coolSpace > 0.05f)
                    {
                        float gotW = DrawFuelFromGrid(LiquidType.Water, Mathf.Min(coolSpace, 20f * dt));
                        if (gotW > 0f) _coolantBufferL += gotW;
                    }
                }
            }

            if (_running && Enabled && _sheet.CanRun)
            {
                float burnLps = _sheet.fuelBurnLps;
                if (NetworkSession.Mode != SessionMode.Client)
                {
                    float wantL = Mathf.Max(0.0005f, burnLps) * dt;
                    float take = Mathf.Min(_fuelBufferL, wantL);
                    _fuelBufferL -= take;
                    if (take < wantL)
                        take += DrawFuelFromGrid(spec.fuel, wantL - take);

                    if (take + 0.00001f < wantL)
                    {
                        _outOfFuel = true;
                        _running = false;
                        _liveFuelLps = 0f;
                        _currentTorque = 0f;
                        _currentRpm = 0f;
                        _gridFuelAvailL = SampleGridFuelL(spec.fuel);
                        _statusDirty = true;
                    }
                    else
                    {
                        _outOfFuel = false;
                        _liveFuelLps = burnLps;
                        _currentTorque = _sheet.actualTorqueNm;
                        _currentRpm = _sheet.peakRpm;
                    }
                }
                else
                {
                    _liveFuelLps = burnLps;
                    _currentTorque = _sheet.actualTorqueNm;
                    _currentRpm = _sheet.peakRpm;
                }
            }
            else
            {
                _liveFuelLps = 0f;
                _currentTorque = 0f;
                _currentRpm = 0f;
            }

            if (_rig != null && Running)
                _rig.StepAnimation(dt, _sheet.peakRpm, true);

            float waste = Running ? _sheet.heatRejectionKw : 0f;
            if (Mathf.Abs(waste - _lastWasteReported) > 0.25f)
            {
                ThermalService.ReportWasteHeat(this, waste);
                _lastWasteReported = waste;
            }
        }

        // ── Maritime propulsion contract ─────────────────────────────────────

        public override void PopulateMaritimeNode(ref MechanicalNode node)
        {
            node.MaxTorque = _sheet.actualTorqueNm;
            node.MaxRPM = _sheet.peakRpm;
            node.Mass = TotalMass;
            if (spec.scale >= EngineScale.Large)
                node.Flags |= MechanicalFlags.GiantDiesel;
        }

        public override void RefreshMaritimeNode(ref MechanicalNode node, float throttle)
        {
            float active01 = Running ? Mathf.Clamp01(Mathf.Abs(throttle) > 0.01f ? Mathf.Abs(throttle) : 1f) : 0f;
            node.MaxTorque = _sheet.actualTorqueNm;
            node.MaxRPM = _sheet.peakRpm;
            node.FuelAvailable01 = active01;
            node.PowerCommand01 = active01;
            node.Mass = TotalMass;
        }

        public override void ApplyResults(in MechanicalNode node)
        {
            if (Running)
            {
                _currentTorque = node.ShaftTorque > 0.1f ? node.ShaftTorque : _sheet.actualTorqueNm;
                _currentRpm = node.ShaftRpm > 0.1f ? node.ShaftRpm : _sheet.peakRpm;
            }
            else
            {
                _currentTorque = 0f;
                _currentRpm = 0f;
            }
        }

        // ── Liquid fuel network + same-grid tank helpers ─────────────────────

        public void CollectMatchingFuelTanks(List<GridLiquidTank> dst)
        {
            dst.Clear();
            if (Grid == null) return;
            foreach (var b in Grid.AllBlocks)
            {
                if (b is GridLiquidTank tank && tank.liquidType == spec.fuel)
                    dst.Add(tank);
            }
        }

        public float SampleGridFuelL(LiquidType fuel)
        {
            if (Grid == null) return 0f;
            float piped = 0f;
            if (GridLiquidNetwork.Instance != null && GridLiquidNetwork.Instance.HasPipes(Grid))
                piped = GridLiquidNetwork.Instance.AvailableLiquidFor(this, fuel);
            float sameGrid = 0f;
            foreach (var b in Grid.AllBlocks)
            {
                if (b is GridLiquidTank tank && tank.liquidType == fuel && tank.stored > 0.001f)
                    sameGrid += tank.stored;
            }
            return Mathf.Max(piped, sameGrid);
        }

        private float DrawFuelFromGrid(LiquidType fuel, float litres)
        {
            if (Grid == null || litres <= 0f) return 0f;
            float drawn = 0f;
            if (GridLiquidNetwork.Instance != null && GridLiquidNetwork.Instance.HasPipes(Grid))
                drawn = GridLiquidNetwork.Instance.DrawLiquidFor(this, fuel, litres);
            if (drawn < litres)
            {
                foreach (var b in Grid.AllBlocks)
                {
                    if (drawn >= litres) break;
                    if (b is GridLiquidTank tank && tank.liquidType == fuel && tank.stored > 0f)
                        drawn += tank.Remove(litres - drawn);
                }
            }
            return drawn;
        }

        public void RefreshAir()
        {
            if (Grid != null)
            {
                _lastAir = CombustionAirRules.Resolve(
                    this,
                    airIndependent: false,
                    pipeConnected: false,
                    pipeCanFeed: false,
                    bufferHasOxygen: false,
                    allowFallback: spec.allowAirFallback);
                return;
            }
            var siteAir = PressureRules.SampleAmbient(transform.position);
            if (siteAir.IsOxygenBearing && siteAir.PressureAtm > 0.05f)
                _lastAir = new CombustionAir(AirSource.Atmosphere, null, false, true, false, Mathf.Clamp01(siteAir.PressureAtm));
            else
                _lastAir = CombustionAir.Fail();
        }

        public void RecomputeSheet()
        {
            _sheet = GridEngineWorks.Evaluate(in spec, in _lastAir);
            _gridFuelAvailL = SampleGridFuelL(spec.fuel);
            if (FuelAvailableL > 0.05f) _outOfFuel = false;
        }

        private void RebuildStatusLine()
        {
            _statusDirty = false;
            string scaleLbl = GridEngineWorks.GetScaleLabel(spec.scale);
            string layout = GridEngineWorks.GetLayoutNote(spec.config, spec.cylinders);
            string state = !_sheet.IsMechanicallyValid ? "FAULT"
                : _outOfFuel ? "OUT OF FUEL"
                : _sheet.airStarved ? "NO AIR"
                : Running ? $"RUNNING · {GridEngineWorks.Fmt(_sheet.actualPowerKw, "0")} kW · {GridEngineWorks.Fmt(_liveFuelLps * 60f, "0.0")} L/m"
                : "STANDBY";
            _statusLine = $"{scaleLbl} {layout} · {spec.fuel.DisplayName()} · {GridEngineWorks.Fmt(_sheet.actualTorqueNm, "0")} N·m · {state}";
        }

        public void RestoreState(EngineWorksSpec savedSpec, string savedInstanceId, bool running, bool outOfFuel,
            float fuelBufferL = 0f, float coolantBufferL = 0f)
        {
            spec = savedSpec;
            instanceId = string.IsNullOrEmpty(savedInstanceId) ? Guid.NewGuid().ToString("N") : savedInstanceId;
            _fuelBufferL = Mathf.Clamp(fuelBufferL, 0f, FuelBufferCapacityL);
            _coolantBufferL = Mathf.Clamp(coolantBufferL, 0f, CoolantBufferCapacityL);
            _outOfFuel = outOfFuel;
            _running = running && !outOfFuel;
            RefreshAir();
            RecomputeSheet();
            blockName = GridEngineWorks.BuildDisplayName(in spec, in _sheet);
            BlockMass = Mathf.Max(100f, _sheet.massKg);
            RebuildVisualAndCollider();
            _statusDirty = true;
            Grid?.RecalculateMass();
        }
    }
}
