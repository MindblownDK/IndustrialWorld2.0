# IndustrialCrusaders — Active Systems Map

**Branch:** `Dev` · **Audit version:** `20.0.2` · **Scope audited:** the 20.0.0 connection rule (grid electricity rides the frame, all grid liquids and gases are pipe-only, non-grid structures need real pipes and wires), `BaseDock` → `GridDockingPort.RegisteredPorts`, `SubsystemRegistration` clears across all 14 static registries, `GridPortableReactor` buffer/burn-timer persistence (`GridGasTank` and `GridSteamEngine` confirmed persisted), and per-frame loop throttling/caching across `GridPortableReactor`, `GridGasTank`, `GridAutoTreeFarm`, `GridBattery`, `GridOreDetector`, `GridSteamEngine`, and `GridSingularityHarvester`.

This file is the one-page answer to "what owns what". Keep it current: one row per system, the script that owns the state, and what it must not start doing. If a system is not in this table, it is either editor-only or it has been deleted — there is no third case.

---

## 1. Who owns what

| System | Owning script(s) | Owns | Must not |
| :--- | :--- | :--- | :--- |
| **Boot / world build** | `Cosmos/CosmosBootstrap`, `Cosmos/CosmicRegistry`, `Menu/WorldSession` | scene graph, body spawning, registry of bodies | allocate per frame; it is a builder |
| **Session / authority** | `Networking/NetworkSession`, `Networking/NetworkBootstrap` | host vs client, all `*Broadcast` wire structs, replication | hold gameplay state that the host also holds |
| **Player body** | `Player/PlayerController`, `Player/PlayerStats` | movement, camera, vitals, `PlayerStats.Instance` | be the place where a *tool* decides what a click means |
| **Player tools** | `Player/PlayerInteractionTool` (LMB/RMB router and cached crosshair target), `Player/PickaxeTool`, `Building/RoadPaver`, `Items/RailLayerTool`, `GridSystem/GridBuilder` | crosshair actions, reusable non-alloc hit selection, and cached target shared with inspection | allocate/sort a ray-hit array each frame; re-resolve the same target more than once per aim change |
| **Legacy block building** | `Building/BuildSystem`, `Building/PlacementOptions` | voxel-block placement, shared rotation and pattern state | duplicate the shared placement state or leave a ghost active after tool changes |
| **Tiered building** | `Building/Tiered/BuildSystemV2`, `Building/Tiered/*`, `Building/PlacementOptions` | tiered pieces, upgrade path, shared rotation and pattern state | duplicate placement state or leave a ghost active after tool changes |
| **Grid (ship/vehicle) building** | `GridSystem/GridBuilder`, `GridSystem/GridGhostOrientation`, `Building/PlacementOptions`, `UI/GridBuildWheel`, `UI/GridShapeWheel` | grid cell placement, shared rotation and pattern state, LED stretch, precision attachments | scan the scene per frame; keep a private placement rotation |
| **Grid entity / physics** | `GridSystem/GridEntity` (`Active`), `GridSystem/UnifiedGridTopology`, `GridSystem/GridColliderMerger`, `GridSystem/GridCockpit` (`Active`), `GridSystem/GridPilotHud`, `GridSystem/BaseDock` | ship hull, mass, buoyancy input, colliders, active grid/cockpit registries | put simulation rules in `FixedUpdate`; scan the scene with `FindObjectsByType` for grids, cockpits, or docking ports |
| **Grid blocks** | `GridSystem/GridBlock` (base) + 60 block scripts, `Simulation/GridLightBlock`, `GridSystem/GridContainmentVault` | per-block behaviour and visuals | write native renderer/light state every frame |
| **Machine / transport simulation** | `Simulation/SimulationTickManager` + `Simulation/IMachine` (`Crusher`, `OreWasher`, `Assembler`, `MetallurgicalFoundry`, `BiomassPress`, `ReceivingChute`, `Farming/AutoTreeFarm`, `Crafting/OilRefinery`, `Crafting/DistillationPlant`, `Building/Biofarm`, `Industrial/StationaryChemicalPlant`, `Crafting/CatalyticCracker`, `Crafting/ElectricFurnace`, `Crafting/Furnace`, `Crafting/Pumpjack`) + `ITransportTickable` (`ConveyorBelt`, `ConveyorChute`, `Funnel`) | fixed ticks for processing and transport | bypass the tick manager with per-frame transport logic |
| **Recipes / processing** | `Simulation/MachineRecipe`, `Simulation/MachineDefinition`, `Crafting/ProcessingExecutor`, `Crafting/RecipeRegistry`, `Crafting/OilRefinery`, `Crafting/DistillationPlant`, `Crafting/CatalyticCracker`, `Industrial/StationaryChemicalPlant`, `GridSystem/ProcessingRecipeRunner`, `GridSystem/GridRefinery`, `GridSystem/GridChemicalPlant` | what a machine consumes and produces; cached recipe-container views, reused grid buffers, pause-on-full batch handling, and saved in-flight batches | allocate executor input/output arrays or fluid views while waiting for a recipe; discard completed batch progress when outputs are full |
| **Fractionation / engine fuel / flaring** | `Crafting/DistillationPlant`, `Crafting/OilRefinery`, `Simulation/OfflineProduction`, `Crafting/MachineProcessState`, `Gas/GasNetwork`, `Industrial/FlareStack`, `Maritime/GridCustomEngine` (fuel + cooling-loop draw), `UI/WorldInspectionHud` | *(18.25.0)* crude off-gas buffer/routing, tier-grade match, refinery catch-up (45% / 12 h / 512 batches), and aimed offline-yield readouts; `DistillationPlant` + `OilRefinery` tick via `SimulationTickManager`/`IMachine` (18.36.0); `Marine Engine Coolant` is now drawn by `ClosedLoop` custom engines (19.0.5), so the fraction has a consumer again | run batches while unloaded; exceed input/output/tank rules or catch-up cap; allocate recipe-container arrays/fluid views while waiting; change existing recipes, liquid enum identities, or tuned fuel grades |
| **Power** | `Power/PowerNetwork`, `Power/PowerNode`, `Power/PowerNetworkManager`, `Simulation/VoltageSystemConfig` + `VoltageStationBase` | watts, voltage tiers, bottlenecks | run on the render frame |
| **Solar generation** | `GridSystem/GridSolarPanel`, `UI/WorldInspectionHud` | interval-sampled sunlight/weather/air output and aimed state diagnostics | add a parallel power model; probe the world or rebuild HUD text every frame |
| **Liquids / gas / pressure / heat** | `Fluids/FluidNetworkManager`, `Gas/GasNetwork`, `Pressure/GridPressureSystem` + `RoomAtmosphereService`, `Thermal/ThermalService`, `Industrial/FlareStack`, `GridSystem/GridLiquidNetwork` (`AvailableLiquidFor` / `DrawLiquidFor` / `CollectConnectedTanks` — the one resolver of pipe reachability, footprint-aware since 19.0.6), `GridSystem/GridGasNetwork` (`AvailableGasFor` / `DrawGasFor` / `FillGasFrom` — the one resolver of gas reachability; the grid-wide `AvailableGas` / `DrawGas` / `FillGas` helpers were deleted in 20.0.0) | *(20.0.0 MAJOR — CONNECTION RULE)* liquids and gases never travel without a pipe, on a grid or off it: every consumer asks its own endpoint, never the grid, and `GridSteamEngine` now draws boiler feed through `GridLiquidNetwork.DrawLiquidFor` instead of siphoning any matching tank on the hull or reaching an unplumbed water tower fluid, gas, room and heat fields; bounded 0.5 s flare-neighbour refresh | each own a private tick clock; scan flare neighbours every frame; let a block reach a tank it is not plumbed to |
| **Voxel world** | `Cosmos/SphereWorld`, `GpuVoxel/GpuPlanetEngine`, `Core/Chunk`, `Meshing/*`, `Persistence/ChunkStorage` | chunk stream, meshing, colliders, save data | sweep every loaded chunk per frame |
| **Water** | `WaterSim/*` (`FluidManager`, `ConservativeFluidSolver`, `WaterMeshBuilder`) | liquid simulation and water meshes | rebuild a mesh per frame |
| **Farming** | `Farming/FarmPlot`, `PlantBox`, `CropPlanter`, `TreeFarmPlot`, `Sprinkler`, `GridFarmPlotBase`, `GridSystem/GridAutoTreeFarm`, `Farming/Harvester`, `Farming/AutoTreeFarm` | crop growth, water, irrigation, static `Active` registries for beds and sprinklers | bypass `Sprinkler.Irrigates` / `Sprinkler.Active`, scan the scene with `FindObjectsByType` for farm beds, or give bed types conflicting sprinkler radii and sampling intervals |
| **Static Biofarm / offline life support** | `Building/Biofarm`, `Simulation/OfflineProduction`, `Crafting/MachineProcessState`, `Persistence/WorldStatePersistence`, `UI/WorldInspectionHud` | *(18.24.0, 18.37.1)* saved biomass input, port routing, oxygen buffer/fuel plus capped wake-time catch-up using available biomass, piped water and buffer room; aimed inspection; `Biofarm` ticks via `SimulationTickManager`/`IMachine` (18.36.0) | tick while unloaded; award oxygen without inputs or capacity; add a second offline clock or save owner |
| **GridBiofarm / offline life support** | `GridSystem/GridBiofarm`, `Simulation/OfflineProduction`, `Persistence/WorldStatePersistence`, `UI/WorldInspectionHud` | *(18.26.0, 18.39.0)* saved biomass input, water/O₂ buffers and cosmic service time; capped wake-time catch-up from local stock; `0.2 s` throttled tick (never slept by player-radius cull) and zero-alloc biomass matching; aimed readout | tick while unloaded; consume network stock not held in saved buffers; replay catch-up on grid-state replication; allocate lowercase strings per item check |
| **Fauna / hostiles** | `Fauna/PassiveAnimalSpawner`, `Combat/EnemySpawner`, `Combat/HostileSleepManager`, `Combat/EnemyRigAnimator` | spawn, cull, sleep, pose | run a full ecology sample per frame per spawner |
| **Ecology / pollution** | `Environment/Pollution/PollutionService`, `PollutionEmitter`, `EcologyPressure` | the authoritative pollution field and its readings | be sampled by more than the systems that need it |
| **Weather** | `Weather/WeatherManager`, `WeatherParticles`, `WeatherLighting`, `WeatherClimateProfile` | state machine, particles, sky | allocate a profile per frame |
| **Item identity** | `Items/ItemDefinition`, `ItemContainer`, `Inventory`, `Persistence/WorldStatePersistence` (`FindItemById`, `AllItems`), `Items/ItemPersistenceCatalog`, `Items/ItemIdAliases` | item ids, stacks, **the one id → asset table** | be re-derived by `Resources.FindObjectsOfTypeAll` |
| **Storage / logistics** | `Storage/StorageNetwork`, `StorageUI`, `StorageDrawerController` (`Active`), `WirelessTransmitter` (`Active`), `StorageExporter`, `ExternalStorageBlock`, `Transport/LogisticsNetwork`, `Transport/ItemPortRouting`, `GridSystem/GridItemNetwork` | racks, disks, ports, active storage registries, drone dispatch, bounded cargo transfers at route stops | scan for peers or `ItemDefinition` assets via `FindObjectsByType` / `Resources.FindObjectsOfTypeAll` |
| **Freight handoff** | `Transport/CargoLaunchPad`, `CargoFlightRegistry`, `Transport/DronePort`, `Transport/DroneNetwork`, `Transport/DronePortUI`, `GridSystem/GridDockingPort`, `Navigation/GridRouteAutopilot`, `Transport/LogisticsNetwork`, `UI/CargoPadHud`, `UI/WorldInspectionHud`, `Persistence/WorldStatePersistence`, `Building/RailStation`, `RailNetwork` | mixed-item interplanetary and drone-flight manifests; docked Drone Port charging and saved flight reserves; saved Heavy Lift ×2 capacity / 0.8× speed / 1.5× energy mode; metered vehicle handoff through Grid Connectors and nearby Drone Ports using one saved OFF/LOAD/UNLOAD direction per route end (trimmed exact match for named stops; unrelated named stops return OFF; legacy dual toggles migrate to home-load/far-unload); loading completes on a full hold, unloading retries while Provider chests are full; restore skips only unknown manifest stacks; aimed cargo/charge/mode/handoff/schedule status | create a parallel cargo inventory/manager; run load then unload at one stop; trigger cargo transfer at an unrelated named connector; strand an airborne drone on brownout; discard cargo for a missing/full destination or reject legacy freight saves; run an unthrottled recharge/transfer loop |
| **Navigation / orbital map** | `Navigation/GridRoutePlanner`, `GridRouteRecorder`, `GridRoute`, `GridWaymark`, `GridRouteAutopilot`, `GridRouteUI`, `GridConnectorBlock`, `NavFlightAutopilot`, `RoadRoutePlanner`, `RoadWheelAutopilot`, `Cosmos/OrbitalTrackingService`, `GridSystem/GridSatellitePayload`, `GridSystem/UI/GridBlockUI`, `Persistence/WorldStatePersistence`, `UI/OrbitalMapScreen`, `UI/WorldInspectionHud` | priced routes, named-loop overlays (max 16, 0.25 s refresh), per-end cargo intent, bounded satellite relay mesh with saved 1×/1.5×/2× power-for-range upgrades, one map-plus-relay coverage test (`OrbitalTrackingService.IsCovered`) for contacts and routes; aimed route/payload status | raycast per frame per agent; scan the scene per map frame; allow two cargo directions at one stop; exceed three satellite links or the upgrade power trade-off; duplicate the coverage test in a reader; move ship storage/logistics ownership into navigation |
| **UI shell** | `UI/GameUIController` (mount owner), `UI/UIState` (the per-frame world-input ownership snapshot), `UI/UITheme`, `UI/RadialWheelController` + `RadialWheelBase` | which panel is up, **who owns the mouse** and shared radial-wheel prompt state | let two layers own the same key; rebuild an unchanged radial prompt |
| **Audio preferences** | `Settings/GameSettings`, `FX/AudioManager`, `UI/SettingsUI` | persisted mute/volume and startup application to mixer/listener; Audio tab control state | wait for a settings interaction before applying saved audio |
| **World save management** | `Menu/MainMenuController`, `Menu/WorldSession`, `Persistence/WorldStatePersistence` | saved-world listing, autosave slots, confirmed restore of a validated `.previous` snapshot with rollback copy | replace a current save without confirmation or validating its player record; delete a world directly from its row without confirmation |
| **HUD layers** | `UI/InteractionHud`, `UI/WorldInspectionHud`, `BuildCostHud`, `VitalsHud`, `PingMarkerHud`, `TeamLocatorHud`, `CockpitAlertHud`, … | contextual prompts, cached crosshair inspection, waymark/route/cargo-pad status, and markers | allocate a ray-hit array on each probe; rebuild a string when nothing changed |
| **Persistence** | `Persistence/WorldStatePersistence` (7,318 lines — the single save authority) | world, player, grid and machine saves (including `GridBiofarm`, `GridH2O2Generator`, `GridPortableReactor` buffers, defense `minStock`, and `GridEngineWorks` specs) | be a second place that resolves item ids |
| **Base defense turret network** | `Combat/DefenseStatus` (`Active`), `Combat/DefenseLogistics`, `Transport/LogisticsNetwork`, `UI/GameUIController` (defense panel + top-left alert chip), `Persistence/WorldStatePersistence` | *(18.46.0)* active registry of all 7 defense types (`SubsystemRegistration` clear), `IDefenseFirePolicy.MinStock` persistence, 1 s Provider-to-turret resupply reusing `AcceptFilter` within `DefaultRange`, `AmmoRequestState` readout, and dirty-checked 1 Hz top-left defense alert chip | scan for turrets with `FindObjectsByType`; add a separate turret logistics manager or tick loop; duplicate ammo validation outside `AcceptFilter` / `GetBulletCapacity` |
| **Engine works & custom engines** | `Maritime/GridEngineWorks` (`Active`, workbench + `partsBay` + `EngineWorksStationRig`, balance sheet + cooling rules), `Maritime/GridCustomEngine` (`Active`, `CustomEnginePayload`, `CustomEngineItems`, live loop + casing temperature), `Maritime/EngineWorksMeshBuilder`, `GridSystem/UI/EngineWorksStudioView`, `Thermal/IHeatSourceBlock` (`CombustionAirRules`), `Thermal/ThermalService`, `Pressure/PressureRules`, `GridSystem/GridLiquidNetwork` (`GridLiquidTank`), `GridSystem/GridEntity` (`CollectAdditionalFootprintOffsets`), `GridSystem/GridBuilder`, `Player/PlayerInteractionTool`, `Maritime/MaritimeBlockUI`, `GridSystem/UI/GridBlockUI`, `UI/GameUIController`, `UI/WorldInspectionHud`, `Persistence/WorldStatePersistence`, `Editor/Core/VoxelEngineSetupWindow` | *(19.0.6 PATCH)* sole combustion/propulsion engine factory (legacy `GridMaritimeEngine` removed; `GridHydrogenEngine`, `Gas/HydrogenEngine`, `GridSteamEngine`, and `EngineModuleItem` retained); authored `EngineWorks_Large` (`MItem_EngineWorks`, `gitem_engine_works`, `Icon_EngineWorks.png`, `Recipe_MEngineWorks`, Tier 2 `res_maritime_combustion` unlock) alongside `CustomEngine_Large` (`gitem_custom_engine`); `GridBuilder.ShowGhost` rebuilds `BuildStation` on `GridEngineWorks` ghosts (with `FRONT` marker) and payload-scaled `Build` on `GridCustomEngine` ghosts with clean rig disposal; placed `GridEngineWorks` builds a detailed procedural fabrication station (`BuildStation`: chamfered bolted plinth, brushed-steel T-slot dyno deck, rotating cradle, A-frame hoist gantry + winch/hook + warm work-lamp hood, 3-drawer Parts Bay cabinet + swept Bishop-frame copper/stainless manifold + gauge, angled `+Z` operator console with cached diagnostic screen texture, status beacon strip/dome, tight compound `BoxCollider`s, and spec-hashed miniature preview rebuilt only on spec change and animated only on the `0.2 s` `FixedUpdate()` tick while test-running); four first-class `EngineScale` tiers (`Small 1×1×1`, `Medium 1×1×2`, `Large 2×2×3`, `Massive 3×3×5`) on placed `GridCustomEngine` with placeholder renderers/colliders disabled, flush deck grounding (`-cs * 0.50f`), lifted outdoor PBR contrast, and tight compound `BoxCollider`s; free studio prototype `TEST RUN`; persisted 36-slot (`500 000 kg`) internal Parts Bay with deduplicated BOM using exact authored IDs (`item_steelplate`, `item_ironplate`, `item_irongear`, `item_copperwire`, `item_circuit`/`item_advcircuit`), high-contrast silver/slate Studio rail labels, and `30×30 px` framed icon wells; compact obsidian placed-engine dashboard (`InvariantCulture` `"0.0 L/m"`), persisted internal Fuel & Coolant buffers (`ceFuelBufferL`/`ceCoolantBufferL`), connected tank bars + ETA, `Allow Room Air Fallback` toggle, and dual propulsion + electrical output; one cooling authority (`GridEngineWorks.TryGetCoolantLiquid` / `GetCoolantLabel` / `CoolantConsumptionLps` / `ApplyCoolingState`) so `RawWater` needs `Water`, `ClosedLoop` needs `Marine Engine Coolant` and `Air` needs neither, a real `0.2 s` buffer drain with a sealed-charge boil-off, `coolingAvailKw` collapsing to `DryLoopCoolingKw` on a dry loop, a mass-inertia casing temperature that derates output above `KnockBandC` and hard-trips above `TripBandC` until `RecoverTemperatureC`, named `StartRefusalReason` refusals, and saved `ceCasingC` / `ceThermalTrip`; fuel and coolant are **pipe-only** (no grid-wide tank fallback: reachability is `GridLiquidNetwork.CollectConnectedTanks`, throttled to the existing 1 s sample, with `UnpipedFuelTankCount` / `UnpipedCoolantTankCount` for the panels), `CoolingModeLabel` separates `OPEN LOOP` from `SEALED`, and `LiveHeatKw` / `RatedPeakHeatKw` keep an idle engine off the alarm bar; *(20.0.0 MAJOR)* `EngineWorksMeshBuilder.StepAnimation` is cosmetic only and is driven from `GridCustomEngine.Update` at true shaft speed (`VisualRpm` / 60, capped at the 2.6 rev/s readable limit, wound up and coasted down with inertia), while every fuel, coolant, heat and torque number stays on the `0.2 s` accumulator; `MaritimePropulsionSystem.RebuildGraph` registers every occupied footprint cell of a multi-cell machine in the mechanical adjacency map, so a shaft clamped to any exterior face joins that machine instead of only one bolted to the anchor cell; *(20.0.1 PATCH)* `MaritimeMechanicalPorts.PublishEngineFacePorts` is the one owner of a custom engine's mechanical sockets (one output boss per exterior face except the deck, derived from the footprint) and engine pairs are validated with an axis-aligned tolerance so a shaft on a three-cell-tall hull still mates; `MaritimePortPlanner.PlanPipe` owns the variable-port lookup and creates `MaritimeVariablePorts` when an engine has never been plumbed, so the ghost and the placement path share one code path; `GridDriveShaft` spins a cosmetic coupling collar from the reported `CurrentRPM` on the render frame only; *(20.0.2 PATCH)* `RebuildGraph` books every cell from `GridEngineWorks.AppendFootprintOffsets` in the block's own rotation (the occupied-cell registry alone is not proof of a footprint), and engine mechanical face height is read from the rig's `CrankPivot` so sockets ride the hub centreline | reintroduce legacy standalone `GridMaritimeEngine`; invent or duplicate BOM item IDs; leave placeholder prefab cube renderers or colliders active; leave procedural blocks with invisible placement ghosts; add new Perlin loops or dynamic shadow-casting lights to the station; charge materials for studio `TEST RUN`; allow double-refund exploits; destroy persistent PBR/cubemap/turntable caches on panel close; run unthrottled `Update()` loops; give a fluid tier free cooling capacity or feed `ClosedLoop` from plain water; draw fuel, coolant, water or any gas from storage that is not plumbed to the block; add a second pipe-reachability scan or a parallel pipe manager; resurrect a grid-wide gas or liquid pool helper (deleted in 20.0.0); spin the flywheel, crank, fans, pulleys or a shaft coupling from the simulation tick instead of the render frame; synthesise a custom engine mechanical port anywhere other than an exterior face centre of its own footprint; assume `MaritimeVariablePorts` exists before `PlanPipe` has resolved it; size a coupling or flange from the cell size alone (a Unity cylinder primitive is one unit of diameter, not radius); book mechanical adjacency from `GridEntity.OccupiedCells` without also deriving the footprint |
| **Editor / authoring** | `Editor/Core/VoxelEngineSetupWindow` (17,585 lines), `Editor/**` | every prefab, item, recipe and research node | run at runtime; `#if UNITY_EDITOR` only |

**Rules the map exists to enforce**

1. One owner per piece of state. Above, the second column is that owner.
2. Anything that ticks is either `SimulationTickManager`, `FixedUpdate`, or a throttled timer — never a bare `Update` doing factory work.
3. There is exactly **one** item-id table (`WorldStatePersistence.FindItemById`) and **one** "is the mouse mine" gate (`UIState`).

---

## 2. Dead code — verified

**This section replaces the 18.17.2 first pass, which was wrong, and it has since had its own §2c corrected once.** That pass tested only whether *the first public type declared in a file* was named elsewhere, and it never checked scenes, prefabs or assets at all. Nine of its twenty-eight entries were live files, and following the list broke the build. Do not trust a code-only search in this project: most systems here are wired by a prefab, not by a call site.

**Method used now, per file.** A file is a deletion candidate only when both hold:

1. no other `.cs` in the tree names **any** type it declares (not just the first one), and
2. its `.cs.meta` GUID appears in **none** of the 1,644 prefabs, 42 scenes and 1,611 assets on `Dev`.

350 of the 1,004 scripts are referenced from a prefab or scene asset, so test 2 is not a formality — it is the test that matters. There are no `.uxml` files in the project, so UI Toolkit's bind-by-element-name cannot hide a component either.

### 2a. Wrong in 18.17.2 — keep these files

| File | Why it is alive |
| :--- | :--- |
| `Networks/PowerNetwork.cs` | declares `PowerNetworkNew` (**badly named, not dead**); used by `Networks/SimulationManager.cs:93` and `NetworkVisualController` |
| `Power/PowerNetwork.cs` | `PowerNetwork` is used by `PowerNetworkManager`, `PowerNode`, `HighVoltagePole`, `StepUpTransformer`, `StepDownTransformer` |
| `Simulation/CompactVoltageStations.cs` | declares `CompactVoltageStation`; used by four station scripts plus `PowerNode` and `PowerNetworkManager` |
| `Combat/DefenseLogistics.cs` | also declares `IDefenseFirePolicy` + `IDefenseEngagement`, used by eleven turret/defence files. Only the two ammo-sink types inside it are unused (§2c) |
| `Environment/SurfaceSampler.cs` | used by `GridWheel.cs:458` and the setup window |
| `Items/LiquidType.cs` | `LiquidType` is used by 69 files — it is the most-referenced enum in the project |
| `Maritime/MaritimeMeshBuilder.cs` | used by the setup window and by `MaritimePortFacing` / `MaritimeVariablePorts` |
| `Farming/FarmAutomation.cs` | `FarmHarvestYield` is used by `FarmPlot`, `CropPlanter`, `PlantBox` and `TreeFarmPlot` |
| `Simulation/ITransportTickable.cs` | referenced by `SimulationTickManager` (and it is the contract conveyors should adopt — §5) |

### 2b. Deleted — 18.17.4-dev (32 scripts)

`git rm`'d by Thomas on 21-11-2026 and kept here as the record of what went and why. Every one passed both tests: no other `.cs` names **any** type it declares, its `.cs.meta` GUID was in none of the 1,644 prefabs / 42 scenes / 1,611 assets, and — checked before the deletion — none of them declared an extension method that could be called without naming the type. Editor windows and `[InitializeOnLoad]` tools were **excluded on purpose**: Unity invokes those through `[MenuItem]`, so a zero reference count means nothing for them.

| File | Declares | Note |
| :--- | :--- | :--- |
| `GridSystem/GridManager.cs` | `GridManager` | legacy grid singleton; grids are created by `GridEntity.Create` |
| `GridSystem/GridUIManager.cs` | `GridUIManager` | three openers that only `Debug.Log` |
| `GridSystem/GridCockpitUI.cs` | `GridCockpitUI` | `GridCockpit` + `GridPilotHud` own the cockpit UI |
| `GridSystem/GridColliderMerger.cs` | `GridColliderMerger` | superseded by `UnifiedGridTopology` |
| `GridSystem/GridItemDragDrop.cs` | `GridItemDragDrop` | |
| `GridSystem/GridBlockInfoPanel.cs` | `GridBlockInfoPanel` | `[UxmlElement]` with no `.uxml` in the project to bind it |
| `Industrial/StationaryRefinery.cs` | `StationaryRefinery` | the grid refinery path replaced it |
| `Networks/ConnectionRenderer.cs` | `ConnectionRenderer` | |
| `Networks/DataNetworkParticipant.cs` | `DataNetworkParticipant` | |
| `Networks/NetworkVisualController.cs` | `NetworkVisualController`, `VisualMode` | only mentions `PowerNetworkNew`, is itself mentioned nowhere |
| `Performance/PerformanceThrottle.cs` | `PerformanceThrottle` | **nobody reads it.** Its header claims "all subsystems check PerformanceThrottle"; none do, so its budgets are decorative |
| `Player/WaterLensEffect.cs` | `WaterLensEffect` | |
| `Power/FluidGenerator.cs` | `FluidGenerator` | |
| `Power/Wireless/PowerTransmitter.cs` | `PowerTransmitter` | wireless power ships as the receiver only |
| `WaterSim/WaterSurfaceLodController.cs` | `WaterSurfaceLodController` | |
| `Weather/RainFogEffect.cs` | `RainFogEffect` | |
| `Simulation/ConveyorSnapSystem.cs` | `ConveyorSnapSystem` | confirmed by Thomas: adding and removing it changed no conveyor behaviour |
| `Simulation/SharedMachinePanel.cs` | `SharedMachinePanel` | superseded by `UI/MachineUIs` |
| `Simulation/RecipeSelectionPanel.cs` | `RecipeSelectionPanel` | same |
| `Simulation/HighVoltageWireItem.cs` | `HighVoltageWireItem` | |
| `Simulation/MachineVisualAnimators.cs` | `MachineVisualAnimators` | the per-machine animators it wraps are used directly |
| `Simulation/VoltageItemDescriptions.cs` | `VoltageItemDescriptions` | |
| `Simulation/IPowerProducer.cs` | `IPowerProducer` | contract with no implementers |
| `UI/CustomThemeEditorUI.cs` | `CustomThemeEditorUI` | |
| `UI/LightingControlUI.cs` | `LightingControlUI` | `LightingManager` owns the lights |
| `UI/JoinProgressHud.cs` | `JoinProgressHud` | self-instantiating, but nothing ever calls its `Instance`/`Ensure` |
| `FX/MusicManager.cs` | `MusicManager` | `AudioManager` owns music |
| `Cosmos/CosmosDensityPreview.cs` | `CosmosDensityPreview` | `[ExecuteAlways]`, on nothing |
| `Items/ContainmentCanister.cs` | `ContainmentCanister`, `CanisterTickHost` | |
| `Settings/SettingsBootstrap.cs` | `SettingsBootstrap` | |
| `Rendering/VolumetricWaterRenderFeature.cs` | `VolumetricWaterRenderFeature` | a `ScriptableRendererFeature` that is not in any URP renderer asset |
| `Research/GridSystemResearchNode.cs` | `GridSystemResearchNode` | `[CreateAssetMenu]` with no asset of that type in the project |

### 2c. Trimmed — 18.17.4-dev (one file; four entries retracted)

**Only one of the five §2c entries was real.** The other four were the same mistake in a new place, so they are recorded here with the proof that kills them.

| File | Removed | Proof it was dead |
| :--- | :--- | :--- |
| `Combat/DefenseLogistics.cs` | `IDefenseAmmoSink`, `DefenseAmmoSinkUtil` (30 lines) | no implementer anywhere; `DefenseAmmoSinkUtil` has no call site; `DefenseMagazine` appears in no other file. The file stays for `IDefenseFirePolicy` / `IDefenseEngagement` (11 turrets) |

**Retracted — all four are alive:**

| §2c claim | Reality |
| :--- | :--- |
| `Items/LiquidType.cs` → `LiquidTypeExt` unused | **extension class.** 32 call sites of `.DisplayName()`, `.Color()`, `.DensityKgPerL()`, `.BurnEnergyMJPerL()`, `.FreezingPointC()`, `.IsCombustible()` across 12 files. Deleting it breaks every liquid gauge, tooltip and tank panel |
| `Maritime/MaritimeMeshBuilder.cs` → `StringExt` unused | **extension class.** Used at `MaritimeMeshBuilder.cs:170` as `n.ContainsAny(...)` |
| `Simulation/VoltageStationBase.cs` → `OverheatedManualWire` unused | an `internal` component, `AddComponent`'d at `VoltageStationBase.cs:142` by `BeginManualWireOverload` |
| `Farming/FarmAutomation.cs` → `FarmBedAccess`, `FarmWorkOutcome` unused | `FarmHarvestService.WorkBed` returns `FarmWorkOutcome` and is called from `Harvester.cs:168, 175, 182` |

### The three traps that broke both passes

Any future dead-code sweep on this project must survive these, because all three defeat name-based search:

1. **Extension methods are called without naming their class.** `liquid.DisplayName()` never mentions `LiquidTypeExt`. Search for `.<method>(` on the *parameter* type, not for the class name.
2. **`internal` runtime components are added from inside their own file.** `AddComponent<OverheatedManualWire>()` in the same file that declares it leaves zero external references by construction.
3. **A file is not a type.** One file can hold a live contract and a dead helper (`DefenseLogistics.cs` held both). Decide at type level, deliver at file level, and never delete a file because one of its types is unused.

Only test 2 (§2b's GUID test against scenes, prefabs and assets) can prove a *file* is unused. Tests 1 and 3 need the file read line by line plus a grep of each member.

**Deletion order that cannot break the build:** delete the §2c types first (one file at a time, compile), then §2b files (one at a time, compile, and let Unity remove the `.meta` with the script — never touch another script's `.meta`). If a `[MenuItem]`-less component turns out to be on a scene object by hand, the compiler will tell you before the editor does.

## 3. Top lag causes found, ranked

Ranked by (cost per frame) × (how often it is replicated).

| # | Cause | Where | State |
| :--- | :--- | :--- | :--- |
| 1 | One 1,925-line `Update` per player, with ~150 `GetComponentInParent` walks and 40 string builds a frame | `Player/PlayerInteractionTool.cs:168` | **fixed 18.17.5-dev** — target components cached per collider; prompts dirty-checked |
| 2 | Per-frame scene searches: `FindObjectsByType` / `Resources.FindObjectsOfTypeAll` on timers that are far shorter than the data changes | `Storage/*`, `Farming/*`, `Simulation/GridLightBlock`, `Simulation/LEDStrip` | **fixed 18.17.2 / 18.40.0 / 18.41.0** — motion sensors use `PlayerController.Active`, `StorageNetwork` uses explicit device/cable registries (zero `FindObjectsByType`), storage lookups/searches use active registries and `WorldStatePersistence` (`FindItemById`/`AllItems`); only `AutoCrafter`'s one-time 2 s-cooled `RecipeRegistry` fallback remains |
| 3 | Every farm bed scanning the whole scene for `Sprinkler` on its own 2 s timer | `FarmPlot:463`, `CropPlanter:386`, `PlantBox:689`, `TreeFarmPlot:269` | **fixed 18.17.6-dev** — beds iterate `Sprinkler.Active` |
| 4 | Per-frame heap allocation in `Update` (`new List` + `ToArray`, interpolated status strings) | `GridContainmentVault:97`, `DiskManipulator`, `WeatherParticles` | **fixed** |
| 5 | Native renderer/light state rewritten every frame on every placed block | `GridLightBlock.ApplyLightSettings`, `GridContainmentVault` (`renderer.material`) | **fixed** |
| 6 | The tick manager itself searching the scene and repaying hitches as tick bursts | `Simulation/SimulationTickManager` | **fixed** |
| 7 | Weather profile allocated per frame when a body has none authored | `Weather/WeatherClimateProfile.Default()` | **fixed** |
| 8 | Conveyors, chutes and funnels still run their own `Update`, not `ITransportTickable` | `Simulation/ConveyorBelt`, `ConveyorChute`, `Funnel` | **fixed 18.17.7-dev** — simulation logic is ticked centrally; item visuals interpolate between ticks |
| 9 | `Camera.main` polled in `Update` (a tagged-object search) in 12 scripts | `Cosmos/*`, `Weather/WeatherManager`, `Power/Wind/WindSystem`, `Combat/CreatureHealthBar` | **fixed 18.17.6-dev** — shared once-per-frame camera/transform cache |
| 10 | Seven near-identical radial-wheel scripts each building a prompt string per frame | `UI/GridShapeWheel`, `PlacementWheel`, `EnergyPipeShapeWheel`, `DataPipeShapeWheel`, `GridBuildWheel`, `Simulation/ConveyorShapeWheel`, `RoadSurfaceWheel` | **fixed 18.17.7-dev** — all derive from `RadialWheelBase`; prompts rebuild only when state or bindings change |
| 11 | Stationary process machines produce in a bare `Update` instead of on the tick manager | `Crafting/OilRefinery`, `Crafting/DistillationPlant`, `Building/Biofarm`, `Industrial/StationaryChemicalPlant`, `Crafting/CatalyticCracker`, `Crafting/ElectricFurnace`, `Crafting/Furnace`, `Crafting/Pumpjack` | **fixed 18.36.0 / 18.37.1 / 18.38.0** — all eight stationary process machines register with `SimulationTickManager` and tick via `IMachine`; only cosmetic dial/glow easing remains in `Update` on `DistillationPlant` and `CatalyticCracker` |
| 12 | Inspection HUD rebuilds its status string on every probe, then signature-compares | `UI/WorldInspectionHud` (six resolver branches added 18.21.0-18.35.0) | **accepted** — bounded at the 0.1 s probe with cached-target lookups; revisit only if probing shows in a profile |

---

## 4. Clunky mechanics found (the feel, not the frame time)

| # | Symptom | Cause |
| :--- | :--- | :--- |
| 1 | A click sometimes does nothing, or two things happen | **fixed 18.17.5-dev** — `UIState.WorldInputBlocked` snapshots the UI, pilot-seat and artillery gates once per frame; world tools use that single state |
| 2 | The same key means six things depending on what you look at | `InteractionHud` resolves cockpit → horse → damageable → drawbridge → turret in one nested `if/else` inside `PlayerInteractionTool.Update` |
| 3 | Build ghosts can disagree with each other | **fixed 18.17.8-dev** — all builders read `PlacementOptions` rotation/pattern state; each hides its previews when its item/tool is no longer active, and disable paths clear ghost state |
| 4 | Item ids resolve three ways | `Resources.LoadAll`, `Resources.FindObjectsOfTypeAll`, `ItemPersistenceCatalog` — one authority exists (`FindItemById`) and is now the one used by the fixed paths |
| 5 | Farm irrigation answers disagree between beds | **fixed 18.17.8-dev** — all four bed types sample the active sprinkler registry through `Sprinkler.Irrigates`, using each sprinkler's authored radius and the shared two-second interval |
| 6 | Conveyor ghosts show solid/default geometry on placement start or after a shape switch | **Fixed 18.17.9-dev** — `BuildSystem` initializes the selected shape, re-strips rebuilt meshes and invalidates the material cache for same-update validity tinting; run-preview signatures and pooled conveyor ghosts follow `ResolveRunBeltShape` too. The multi-cell rule remains: RAMP / VERTICAL are honoured only for PILLAR runs (fixed prompt in 18.17.3-dev). |

---

## 5. Backlog this audit produced

1. ~~`PlayerInteractionTool`: resolve the crosshair target once per **collider change**, not per frame; rebuild a prompt only when the target or the key changes.~~ **Done 18.17.5-dev** — hierarchy components are cached on collider changes, and HUD labels/prompts update only on target, prompt state or key changes.
2. ~~`Sprinkler.Active` static registry (`OnEnable`/`OnDisable`), then the four bed types iterate it instead of `FindObjectsByType<Sprinkler>`.~~ **Done 18.17.6-dev** — all four bed types iterate the active registry.
3. ~~Cache one `Camera.main` transform in `GameUIController`/`PlayerStats` and have the 12 `Camera.main` pollers read it.~~ **Done 18.17.6-dev** — `PlayerStats` resolves and caches the main camera and transform once per frame; camera-dependent update paths use it.
4. ~~Migrate `ConveyorBelt`, `ConveyorChute`, `Funnel` to `ITransportTickable`; only then does the transport half of the tick manager stop being speculative.~~ **Done 18.17.7-dev** — transport logic uses the fixed tick, with sub-tick visual interpolation retained for smooth item motion.
5. ~~Collapse the seven radial wheels onto one base class (they already share `RadialWheelController`).~~ **Done 18.17.7-dev** — the seven wheel adapters share `RadialWheelBase` and the controller; prompt composition is state-dirty-checked.
6. ~~One `InputOwnership` static (resolved once per frame in `PlayerController`) replacing the three gates every tool re-checks.~~ **Done 18.17.5-dev** — `UIState.WorldInputBlocked` is the per-frame snapshot used by world-input tools.
7. ~~Delete the dead-code list in §2 once each file is confirmed unused in the editor.~~ **Done 18.17.4-dev** — 32 scripts removed, one type pair trimmed.
