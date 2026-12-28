# 🏭 IndustrialCrusaders — Factory-Forward Development Roadmap

**Branch:** `Dev`  
**Current Version:** `21.7.1`
**Roadmap Version:** `21.7.1`
**Date:** 28-12-2026
**Status:** Working dev version.
**Release Notes:** [`Changelog.md`](Changelog.md)

### How this roadmap is written (rule for every future edit)

1. **No changelog prose in the roadmap.** A table cell or an item line carries a version tag and at
   most one clause about *what* shipped. The narrative, the reasoning and the numbers live in
   `Changelog.md` only — if a sentence here would read the same in the changelog, it does not belong
   here.
2. **One `Recently Done` block at the top of this file**, newest round first, three short lines per
   round, describing the state of the code rather than the story of reaching it. **Hard cap: five
   rounds.** When a sixth lands, the oldest entry is deleted here — its permanent home is the
   `Changelog.md` entry of the same version, so nothing is lost and this block never becomes the
   changelog by another name.
3. **Open scope stays in plain sight.** Anything deliberately deferred is written as its own open
   item with the version that deferred it named — never as a paragraph buried inside a completed row.
4. **Non-obvious balance rules are stated where they bind** (in the section they govern), so they
   survive a status row being summarised.
5. **A shipped feature is a struck-through item** with `*(version)*`, and its design section keeps a
   one-line status note pointing at the code and the setup step that authors it.
6. **Dates are DD-MM-YYYY and nothing else** (`02-11-2026` - never `2026-11-02`, never a month name).

---

## 0. Recently Done

### 21.7.1 - The Socket Had No Body: A Port You Can Aim At, a Wall Where It Looks Like, Fittings That Come Back

**Status:** Shipped (code + docs). **Type:** PATCH (save-compatible).

- **Done - a port is a body and a mouth.** `MaritimePortFacing` gives a port one `0.10 m` trigger `SphereCollider` (skipped by the placement overlap rule), `PipeSnap.SocketsOf` counts the root it was handed, `PipeSnap.InvalidateSocketCache` is called by both port hosts, and `MaritimePorts.SocketMouth` / `WallReach` / `ExteriorHalf` measure the hull the socket is bolted to; the snap, both network reachability tests and `GasPipe.IsPlumbedTo` all read that one answer.
- **Done - hardware sits on the surface it names.** `ManifoldBundles.WallStandOff` measures the rendered body instead of the grid cell, `TryChooseWallFitting` dresses the face a linked pipe ends on when no socket is published, `DetailBatch.AddClampOnCubic` threads every hose clamp onto its run's own centreline, `AddHoseClamp` puts the screw housing on a stable radial instead of the frame's `+Y`, and the sump drain plug sits under the pan on a boss.
- **Done - a reload comes back plumbed.** `WorldStatePersistence` captures and restores `MaritimeVariablePorts` records as well as tank ones, saves a pipe's carried liquid or gas behind `hasPipeCargo`, and runs one `ManifoldBundles.RebuildAll` pass at the end of `RestorePlacedBlocks`.
- **Still open - play confirmation.** That a pipe aimed at an engine fitting snaps to it and the harness appears on the hull face, that a reloaded hull keeps the joint and the cargo, and that the tank's plates sit on its wall rather than inside it.

### 21.7.0 - Eight Grades, One Ladder: A Fuel That Has To Be Warmed, and a Bore That Pays For Itself

**Status:** Shipped (code + docs). **Type:** MINOR (save-compatible).

- **Done — all eight fuels have a job and the numbers are in one table.** `GridEngineWorks.GetFuelProfile`: marine gas oil `1.12 / 1.02 / 1.12 / 1.00 / 0.93 / 21.5 / 1.00` (power, rpm, torque, heat, burn, knock, response), diesel `1.06 / 0.96 / 1.14 / 1.00 / 0.96 / 20.0 / 0.95`, heavy fuel oil `0.90 / 0.72 / 1.30 / 1.22 / 0.87 / 22.5 / 0.55`, biofuel `0.93 / 0.92 / 1.06 / 0.96 / 1.02 / 17.5 / 0.85`, kerosene `1.04 / 1.12 / 0.94 / 1.06 / 1.03 / 14.0 / 1.15`, gasoline `1.08 / 1.22 / 0.88 / 1.10 / 1.06 / 11.5 / 1.25`, liquid fuel and LPG unchanged. No fuel added, none removed, no enum touched.
- **Done — a residual fuel is warmed, not needed.** `LiquidTypeExt.RequiresHeating` / `Pumpable01` (0.30 at the 55 °C pour point, 1.00 from 64 °C, never 0) is the one rule; `GridLiquidTank` owns the fluid temperature, steps it on the existing `GridThermalSystem` 0.25 s resolve and the engine's 0.2 s accumulator, soaks heat from its own steel, and offers a 3 W/L element (400 W - 6 kW) that ramps at 0.60 K/s to a 68 °C thermostat behind a 90 °C ceiling, fed by `GridEntity.PowerAvailability01` so it ramps instead of chattering; `GridLiquidNetwork.DrawLiquidFor` multiplies every draw by the cap; `GridCustomEngine` applies it to burn, torque (`x0.30`), RPM (`x0.78`) and spool (`/0.72`), so a cold hull is slow, never stopped. Tank panel grows `HFO · 64.5 °C · HEATED (100% FLOW)` plus the switch only when that grade is in the tank, `MaritimeBlockUI` prints `COLD HFO - HEAT TANK`, `WorldInspectionHud` appends the temperature, and `WorldStatePersistence` writes the pair behind `hasLiquidTankHeatState`.
- **Done — size pays off.** `GetScaleSfcMul` `1.08 / 1.00 / 0.92 / 0.85`, `GetScaleKnockMargin` `+0.0 / +0.4 / +0.9 / +1.5`, `GetScaleThermalInertiaMul` `x1.00 / x1.05 / x1.15 / x1.30`, all on `EngineBalanceSheet` and folded into `Evaluate`'s `sfcKgPerKwh` and knock ceiling; the spec grid prints one `TIER ECONOMY` card and the studio chip ends with the same caption. Displacement, power, cooling, mass and cost multipliers untouched.
- **Still open — play confirmation.** That cold HFO pours a visible trickle and the engine is sluggish rather than dead; that the heater lights, lifts the tank to `HEATED (100% FLOW)` in about 80 s and holds there without flicker; that a hot engine bay warms a tank with no element switched on; that the switch only appears on a residual tank and drops when the tank is changed; that a reloaded ship keeps its tank temperature; and that a Massive block visibly burns less fuel than a Small one at the same power.

### 21.6.4 - The Span Was Never The Problem: Plated Bosses, a Signal That Fires, and a Bend That Stops Striping

**Status:** Shipped (code + docs). **Type:** PATCH (save-compatible).

- **Done — the hardware drew on nothing, because its signal lived on the component a placed pipe destroys.** `ManifoldBundles.NotifyPipeChanged` is now called from `WaterPipe.ApplyShape` / `GasPipe.ApplyShape` (placement, rotation, restore, replication), and `GridLiquidTank` / `GridGasTank` report their own `OnPlaced` and `Release` from `OnRemoved`; the owner still has no `Update()`, no collider and no physics query. The stale grey tube near the tank was the one line drawn in the frame before `PurgeLegacyVisuals` removed the only caller 21.6.0 had.
- **Done — the joint is decided by aim, not by a cell-face test.** `ManifoldBundles.Aims` links an open flange that lies in front of a named `Port_LiquidIO_*` / `Port_GasIO_*` socket (0-0.90 m along its axis, 0.24 m lateral) and faces it; hardware is sized from the family's own barrel and flange (`FlangeOuterFor` / `FlangeThicknessFor`), the block-side plate stack is anchored on the block's exterior wall (`WallStandOff`) so nothing is buried and no air gap survives, a straight collar bridges a collinear span and `MakeSweptCubic` sweeps an offset one, and a fluid-type change re-tints the shared materials without touching geometry.
- **Done — the glass bend stops striping, and the cargo column is concentric again.** The bend's sight glass is one swept wall instead of two in a `Cull Off` / `ZWrite`-off material, and `BuildCoreMesh` takes its arc from the family instead of guessing a tier from the cargo radius, which had run the column up to 34 mm off the shell centreline mid-bend. Winding, normals, ports, flanges and `GetLocalEndpoints` were not touched.
- **Still open — play confirmation.** That a run piped into a tank now shows a bolted plate and gasket on the wall with a collar reaching its own flange and no gap; that an engine, a biofarm or an exhaust port dresses the same way; that a bend in a glass run no longer bands; and that 21.6.3 pipe-to-pipe snap and overlap refusal are unchanged.

### 21.6.3 - A Joint Is A Property Of The Pair: Bends Seat, Tanks Stay Closed

**Status:** Shipped (code + docs). **Type:** PATCH (save-compatible).

- **Done — the 90 elbow and the 90 riser seat.** The contact rule asked its second question per touching *capsule pair* ("is this pair within 8 cm of the seam"), which is true of a straight and false of a bend, so the only two shapes that leave their own axis immediately were the only two refused at joints that measured `epDist 0,000 / dot -1,00 / axialOverlap 0,000`. It is now asked per neighbouring *run* (`PipeSnap.SeamJoin`): one port of each on one seam, facing each other, each body on its own side of the plane. `MatedSeal`, the per-contact reach test and `SeatContactReach` are gone; `IsButtJoint` remains for collinear flush barrels. Proven over 18 mate ports x 8 shapes x 2 directions = 144 seats, 0 refused, with the four negatives (0.5 m telescoped, 0.20 m side stab, T-penetration, flange brushing a barrel side) still refused (`tools/pipe_pair_check.py`).
- **Done — a refused joint names its blocker.** `PipeSnap.LastRefusal` records the neighbouring run, both capsule indices with their port numbers, the gap, the contact point and whether a seam existed (`joined` / `crossed` / `none`); the `[PipeSnap]` line prints it on a `PIPE OVERLAP`.
- **Done — a pipe can no longer be dropped inside a hollow tank.** `BuildSystem.PipeBodyInsideHost` judges a held run against the *bounds* of the block it is aimed at (colliders unioned, renderers when those are triggers, ground in 0.02 m), on the ghost, on the click of both seats, and on the ground path against the aimed pose. A hollow hull has nothing inside for the swept solid probe to hit, which is why this used to read green.
- **Still open — play confirmation.** That an elbow and a riser now seat on any open flange of any shape on flat ground and on a tilted hull; that a straight and a shaped run still refuse a genuine clash with a `blocker=` line naming the offending run; that no part of a run can be placed inside a tank's volume on a hull or on the ground; and that the wheel still cannot bury a socket-seated pipe in the block it is plugged into.

### 21.6.2 - The Seam Has A Third Case: Flush Mates Legal, Cells Judged By Clearance
- `Fluids/PipeSnap.OverlapsPipe` accepts a mated seal at ANY angle - `MatedSeal`: two ports on one seam (0.05 m) facing each other (dot below -0.90), the touching pair at that seam, and nothing more than 0.03 m behind the seam plane - so a straight chains onto a straight AND onto an elbow, tee or cross (`epDist 0.000`, `dot -1.00`, `axialOverlap 0.000`, all 18 mate ports), while a 0.5 m telescoped joint, a side stab and a T-penetration stay refused
- a seat is resolved from the aim point, not from what the ray hit: `BuildSystem.TryResolveGridPipeEndPoseFromAim` and `GridBuilder.TryResolvePlacedPipeSeat` fall back to a registry scan, and every lattice fallback asks `PipeSnap.ClearanceCached` before it may draw green or commit, so an empty Detail cell is no longer a clear one
- a placed pipe is never a wall to another pipe (its coarse placement box no longer blocks an elbow arm that seats legally - `IsBlocked` skips fluid-pipe colliders, leaving the capsule rule as the only judge), `BodyClearsSocketPlane` keeps every socket seat's whole body outboard of the socket face (a wheel rotation could bury a run inside the tank), and a refused seat now names its test (`PIPE OVERLAP` / `SOLID`), `WaterPipe` / `GasPipe` re-register from `Start` when the ghost window swallowed their `OnEnable`, the refusal card collapses to one per 1.5 s, and the editor-only `[PipeSnap]` line fires from the grid ghost, the ground ghost and `GridBuilder` with `mode=Ground|Grid epDist= dot= axialOverlap= mated= regCount= valid= reason=`

### Locked Decisions
- **Networking stack:** Fish-Net (free, MIT, actively maintained, better performance headroom than Mirror, cleaner API than NGO for this scale).
- **Topology:** client-server ONLY. First target is a **listen server** (one player hosts, 2-8 players total). **Dedicated headless servers** come after the listen-server milestone works. **True P2P is permanently out of scope.**

### Milestone Plan (14.0.0 - after the current construction arc stabilizes)
1. **Foundation:** Fish-Net package in, NetworkManager boot flow, host/join UI, player identity (stable per-player id), player spawn + transform/animation sync. *(DONE 14.0.0-dev + 14.1.0-dev - identity, bridge, host/join UI, avatar spawn + transform sync; animation sync waits for a real character rig.)*
2. **Player state:** per-player Inventory, PlayerStats, hotbar and equipment sync; interaction raycasts validated server-side. *(DONE - 14.2.0-dev held item + stance replication on avatars; 14.24.0 host-owned per-player records; 14.34.0 PvP damage as server-validated hit intents applied by the victim's own machine, gated by the world friendly-fire rule; 14.35.0 universal melee through the same pipeline; 14.36.0 death animation plus the persistent, slot-exact loot bag with the owner-only recovery beacon; 14.38.0 per-player bed spawns; 18.10.0-dev server-validated drop-pickup claims; 18.11.0-dev host-validated machine-runtime edits; 18.12.0-dev host gates on tiered-piece use-actions. Runtime acceptance of the three 18.1x validation rounds stays visible in Open Scope; every future use-action stays on the MP-readiness checklist.)*
3. **Building sync:** all placement/upgrade/removal flows route through server RPCs in `BuildSystemV2` / `PlacedTieredBlock`; structural audits (`StructuralLoadState`) run server-side only; results replicate. *(DONE 14.4.0-14.6.0 - shipped as relayed broadcasts with positional piece identity instead of server-only audits: remote pieces stay unarmed and the origin machine announces its audit to the peers that act on it.)*

> **Repair note (12-11-2026):** this list was truncated in the repository history after milestone 3 - milestones 4-11 and the heading below were merged into that sentence, and have NOT been re-invented here. Their shipped evidence is still recorded per round in `Changelog.md`; section 9.6 keeps pointing at the live multiplayer plan.

### Open Scope (named with the version that deferred it)

- ~~**Universal shape-based liquid pipe system - stages 1-4.**~~ *(21.6.0 - stage 4 landed as `Maritime/ManifoldBundles`: automatic in-range bundles from a genuinely linked pipe end into a `GridCustomEngine` fuel rail, heat-exchanger coolant boss and intake plenum, a bolted plate and gasket ring at both ends, lanes shared between lines converging on one block, and per-line teardown when a pipe is severed; the same round fixed the collinear clearance hole that let a run sit inside another run. Topology stays split by design and is NOT duplicated: `GridLiquidNetwork` owns pipe reachability on a `GridEntity`, `FluidNetworkManager` owns world-placed runs, `GasNetwork` and `GridGasNetwork` own gas, and `WaterPipe` / `GasPipe` are the two blocks those authorities accept.)*
- **Runtime acceptance of the 21.6.0/21.6.1/21.6.2 pipe seat and clearance rule (deferred to 21.8.0).** Code, cache and diagnostics landed; play confirmation is still open - that a collinear ghost on a tank face turns red and refuses with `BLOCKED - PIPE OVERLAP`, that a second segment aimed anywhere at a placed run seats flush on that run's OPEN flange (never half a cell inside it) and that its rear flange no longer overlaps a joint, that a ground run chains flange to flange in both directions and that a blocked attempt leaves ONE card instead of six, that a tilted hull seats the same joint through the same rule, that a run mated at both ends refuses a third segment, that `[PipeSnap]` prints on both `mode=Ground` and `mode=Grid` with `regCount` counting the placed runs, that a mated socket reports `This socket already carries a pipe`, that a fuel line draws an amber-ochre bundle into the engine's rail while a coolant line draws teal into its heat-exchanger boss, that two lines on one block take separate lanes without clipping, and that pulling one pipe removes only its own hose.
- ~~**Fuel progression and engine size scaling.**~~ *(21.7.0 - `Items/LiquidTypeExt` is the one "needs warming" rule (residual fuel only, 0.30 cold flow rising to 1.00 at 64 °C, never zero), `GridSystem/GridLiquidTank` owns the tank's fluid temperature, its passive soak and its 3 W/L immersion heater (400 W - 6 kW, 0.60 K/s toward a 68 °C thermostat, 90 °C ceiling, fed by `GridEntity.PowerAvailability01`), `GridSystem/GridLiquidNetwork.DrawLiquidFor` applies that cap to every draw, `GridCustomEngine` applies it to burn, torque, RPM and spool, and `GetScaleSfcMul` / `GetScaleKnockMargin` / `GetScaleThermalInertiaMul` are the one Small-to-Massive payoff contract folded into `Evaluate`. No new fuel, no new prefab, no new step; the tank heat state is additive and flag-guarded in `WorldStatePersistence`.)*
- **Giant grey drum on the shaft (reported in 20.0.2).** Traced to the rear `BellhousingCollar` lathe (0.258 radius against a 0.228 flywheel) and reduced in 20.0.3 - kept open for playtest confirmation that the drum is gone in-game.
- **Shaft hub alignment and spin (reported in 20.0.2).** The `OutputBridge` drop collar and the self-spinning spline mesh landed in 20.0.3 - kept open until a placed shaft is confirmed turning at 1444 RPM.
- **Console overlap, tach clipping and phantom third tank (reported in 20.0.2).** Responsive width, power moved below the tach well and `CollectConnectedTanks` service filtering landed in 20.0.3 - kept open for a 4:3 viewport confirmation.
- **Sideways lower copper clamp and open exhaust collector tip (reported in 20.0.2).** Housing roll plus the cap and flush collar landed in 20.0.3 - kept open for a visual confirmation across all seven layouts.
- **Orphaned tank connector stub (found in 20.0.2) - arm half resolved in 21.2.0.** The translucent round connector left on a tank face was the retired `WaterPipe` / `GasPipe` arm visual, which grew a decorative arm toward any neighbour it could smell and left the stub behind when the pipe went. Arms are gone, so that stub is gone with them. What remains is the port marker itself - see the entry below - which is a real port and must not be pruned.
- **Translucent tank port orb (owner confirmed in 21.2.0).** It is not left over from a removed pipe and never was: it is a per-face port marker primitive named after its port (`Port_LiquidIO_N/S/E/W/Top`, `Port_GasIO_*`), carrying a `MaritimePortFacing` component, authored onto the tank, farm and biofarm prefabs by `EnsureGridTankPorts` in `Editor/Core/VoxelEngineSetupWindow`. `MaritimePorts.FindNearest` resolves pipe attachments through those very transforms, so the orb IS the port and pruning it would delete the socket that port snapping and the stage 4 manifold bundles read. Hiding only its renderer on an unpiped face is the correct narrowing, and it is deliberately not done blind.
- ~~**Pipe visuals (still open after 20.0.1):** connection geometry for liquid and gas runs - bolted mating flanges with dark gasket rings, machined end-caps on open ends, smooth constant-diameter elbows/T/crosses/union sleeves, type-strict ports, matte brushed-steel and gunmetal PBR with thin painted band collars (amber-ochre fuel, steel-blue water, desaturated teal coolant, slate gas).~~ *(21.2.0 - shipped as the seven fitted shapes of `Fluids/LiquidPipeMeshBuilder`, drawn by both pipe components and placed by shape. The one part still open is the bolted flange boss on the procedural engine mesh itself, whose sockets `MaritimeMechanicalPorts` already publishes; it lands with the stage 4 manifold bundles.)*
- **Speed-unit display setting (18.41.0):** add a setting to toggle movement speed display between `m/s` and `km/s` (unimplemented; not started yet).
- **Team locator runtime acceptance (18.17.0-dev):** confirm in Unity that in a two-player team each player sees the other's marker with their name and live distance, that the marker turns into a screen-edge arrow when the teammate leaves the frame, that it dims when they stand behind terrain or a base wall, that it disappears inside four metres and returns past it, that the health bar appears only once health drops below full and reads DOWN at zero, that a player in no team sees no markers at all, that a third player outside the team never sees one, and that Settings - Interface - World HUD - Team Locator switches the whole layer off and on without a reload.
- **Team ping runtime acceptance (18.16.0-dev):** CONFIRMED by Thomas on 12-11-2026 ("it works perfectly") - verified in Unity: the ping key (middle mouse by default, rebindable as **Ping Location** in Settings - Keybinds) plants a marker on the point under the crosshair and 60 m out when the crosshair meets nothing, that the pinger's own marker reads cyan with a "You" tag while a teammate's reads amber with their name and live distance, that turning away from a ping turns it into a screen-edge arrow pointing at it, that a second press inside 1.5 s is ignored, that a marker fades out after 8 s, that a player in no team pings alone, that in a two-player session a non-teammate never sees the ping, that a ping claiming a position beyond 300 m of the sender's own avatar is refused in the host log, and that single-player pings apply instantly with no network traffic.
- **Machine module runtime acceptance (18.15.0-dev):** CONFIRMED by Thomas on 12-11-2026 ("it works") - verified in Unity: setup step 127 reports the three modules and repairs the role field, that a Speed / Efficiency / Yield module fits the Crusher, Assembler, Electric Furnace, Foundry, Ore Washer, Refinery, Chemical Plant, Distillation Plant and Catalytic Cracker, that a Yield module is refused by the Automatic Tree Farm, Biomass Press and Drone Port with a named toast rather than a silent no-op, that a Quarry upgrade is refused by a machine slot and vice versa, that a fitted module survives a save and reload on the Chemical Plant, Distillation Plant and Catalytic Cracker (whose containers are appended last), that an older save of those three machines still restores its inputs and outputs, and that x-speed / x-power / bonus-yield readouts match the panel.
- **Drop-claim runtime acceptance (18.10.0-dev):** in a two-player session, confirm one player can pick up a drop while the other's same-instant claim is denied, that a claim from beyond reach is refused in the host log, that the granted stack lands in the claimant's inventory exactly once, and that single-player and host pickups still apply instantly with no network traffic.
- **Machine-edit validation runtime acceptance (18.11.0-dev):** in a two-player session, confirm a teammate can still edit a TEAM block's panel with the host log quiet, that a guest edit to a PRIVATE block is refused with a "Machine locked" toast and the host state untouched, that an edit sent from beyond reach is refused, and that host/offline machine play is unchanged.
- **Tiered-piece gate runtime acceptance (18.12.0-dev):** in a two-player session, confirm a teammate can toggle a TEAM door and keypad a coded lock, that a guest toggle on a PRIVATE uncoded door is refused and the door swings back via the re-announce, that a keypad attempt on a far-away piece is denied with a verdict, and that host/offline door and lock play is unchanged.
- **Display and module unlock acceptance (18.2.1-dev):** confirm in Unity that `DisplayAndModuleUnlockSetup` creates `res_grid_displays` once, that all eight orphaned recipes appear under a node, that no other branch loses a recipe, that nothing in the report reads "still orphaned", and that the Camera Block and every screen are craftable after the node is researched and not before.
- **Planter automation and bed-telemetry runtime acceptance (18.2.0-dev):** Unity compilation, Setup Wizard run of `PlanterAutomationSetup`, port geometry on the existing Seed Planter prefab, tray-to-belt dumping, self-replanting across a full row, Harvester coverage of all three bed families with a full belt and with no belt at all, dead-bed clearing, `Water01` fall across a drought, `DEAD`/`PORT` rendering on both farm pages, and tray save/load round-trips (including a crop whose asset was renamed) remain pending in Unity.
- **18.0.0-dev progression overhaul runtime acceptance (18.0.0-dev):** Unity compilation, Setup overhaul execution, 6-pack lab bar/icons, Crafting Bench bootstrap crafting, Exoskeletal Load Harness carry-weight scaling, jetpack-only flight enforcement, and zero-duplicate asset validation remain pending on a fresh save.
- **Grid-block pattern runtime acceptance (17.52.2-dev):** Unity compilation and play-mode checks of all five patterns, long-range grid acquisition and drag continuity, wall height aiming, freeze/nudge/commit, armour eligibility on matching native grids, Ctrl+scroll selection without ghost rotation, valid/blocked cell previews, carried plus authorized wireless stock, release-time revalidation/refunds, right-click prompts, and unchanged SINGLE paths for custom and precision families remain pending.
- **Placement-wheel favourites and per-item pattern memory (17.44.0-dev):** the pattern and the lattice step are one player-wide choice today. Remembering a pattern per item family - belts run, walls stack, machines single - is a presentation-level preference and stays deferred. (18.14.0-dev ships the narrower per-item DEFAULT: `BlockItem.defaultPlacementPattern` applies only until the player touches the wheel - true per-family memory of the last choice is still deferred.)
- ~~**Soft-clearance authoring pass (17.44.0-dev, picked up 18.12.1-dev):** `BlockItem.softClearance` defaults off so nothing existing changed.~~ *(18.13.0-dev - `SoftClearanceSetup.RunStep126`, Setup Wizard step 126, marks the six decorative lamp/signage BlockItems; soft-vs-soft allowed, soft-vs-hard still refused. Status: code + editor step authored, Unity run pending.)*
- **Soft-clearance acceptance (18.13.0-dev):** step 126 run confirmed by Thomas on 02-11-2026 (report: 6 marked / 0 already soft / 0 missing, grid items skipped by design); still pending: rerun reads 0 marked, and in play a lamp beside a departure board places without refusal while a lamp against a machine is still refused.
- **Floodlight setup gate acceptance (18.13.1-dev):** CONFIRMED by Thomas on 02-11-2026 - during the 18.14.0-dev verification the "Build stationary and grid floodlights" step ran with no dependency dialog and authored the stationary floodlight prefab, item and recipe under `Power/Floodlights` (grid floodlight, LED strips and RGB light live in their own steps since 18.14.0-dev).
- **Lighting rework acceptance (18.14.0-dev):** CONFIRMED by Thomas on 02-11-2026 ("good it works") - fresh-project run of the grid content step and the floodlight step, all checks pass: `GItem_GridFloodlight` renders with persisted materials after a domain reload (no pink) and its four head beams switch with grid power, the stationary floodlight shows a 2x2 lamp head and throws a wide flood beam, `block_light` shows a lamp can + lens and throws a real spot only when powered, `Block_Floodlight_Grid` / `Block_LEDStrip` / `Block_RGB_Light` and their prefabs and recipes are gone from `Power/Floodlights`, exactly two LED strip kinds exist (stationary `Block_LEDStripFactory`, grid `GItem_LEDStrip` / `GItem_LargeGridLEDStrip`), and holding the stationary strip and dragging places a whole run without opening the pattern wheel while using the wheel still overrides for the session.
- ~~**Grid farm blocks - stage 2 of the screen remaster (17.42.0-dev):** flat and vertical Farm Plots, Automatic Tree Farm, and Seed Planter as grid blocks, all gated on water plus enclosed breathable air, with `GridBiofarm` kept as the ordinary farm.~~ *(18.4.0-dev & 18.8.0-dev - `GridVerticalFarm`, `GridFarmBox`, `GridSeedPlanter`, and `GridAutoTreeFarm` all ship as grid blocks with piped water tanks, `FarmEnvironment.HasBreathableAir`, cargo auto-push, and 10 Hz live panels; `GridBiofarm` stays the oxygen garden.)*
- **Grid farming parity and Stage 2 grid farm blocks acceptance (18.8.0-dev):** confirm in Unity that all 16 grid farm assets (4 prefabs, 4 items, 4 recipes, 4 icons) are verified on disk, that all four grid farm blocks start at 0 L and accept both piped grid water and hand canister watering, that `GridFarmBox` locks its other eight cells and grows a 3D tree when a sapling is planted, that `GridSeedPlanter` and `GridAutoTreeFarm` push harvests to connected grid cargo, and that ship screens on `FARMS` and `PLOT STATUS` list grid farm beds alongside world beds.
- **Farm overhaul runtime acceptance (18.3.0-dev):** Unity compilation, a Setup Wizard run of `WorldFarmOverhaulSetup.RunStep124`, planting and harvesting in all three boxes, hand watering from a canister, a sprinkler filled by hand and by pipe, the sprinkler's spray stopping on power loss and on an empty tank, drought loss and clearing, trees refused by the Small and Big boxes, self re-seed on and off, belt pickup from a box chute and from the Auto Farm Plot port, and a save/load round trip of a mixed box (crop, tree, dead cell, tank level) remain pending.
- **Grid farm plot runtime acceptance (18.4.0-dev / 18.5.0-dev):** Unity compilation, a Setup Wizard run of the grid content step and `RunStep125`, both plots mounting to a grid and opening their panel on right-click, the tank filling from a liquid pipe, growth pausing in an unbreathable room and resuming in a sealed one, crops pausing on a breathable world without an enclosure, seeds dropped in the seed bin filling empty beds, harvests landing in connected cargo and in the plot's bin when there is no cargo, `Clear lost crops`, and both blocks surviving save/load with their bins remain pending.
- **Farm authoring acceptance (18.5.0-dev):** confirm in Unity that `RunStep124` reports "all 15 new blocks, prefabs and recipes are present", that the Sprinkler exists on a project that never ran the farming content step, that the Auto Farm Plot in hand looks like a bordered tray rather than a dirt cube, and that Tilled Soil is unchanged.
- **Auto Farm Plot family and growth pace acceptance (18.6.0-dev):** Unity compilation, a Setup Wizard run of `RunStep124` reporting "all 17 new blocks, prefabs and recipes are present", all three plot sizes crafting and placing with the right cell count, a plot pausing when its power is cut, crop pods climbing visibly on both grid plots and on the three plot sizes, the Slower 0.5 growth pace feeling right in play, and tree saplings refused by every Auto Farm Plot but accepted by the Large Plant Bed and the Large Farm Plot Box remain pending.
- **Farm icon acceptance (18.6.1-dev):** confirm in Unity that `RunIconRepair` reports six authored icons on a project that never made them, that all six planting-box and plot slots draw their PNG rather than a tint, that the two grid plot icons land under `ItemIcons/Grid Blocks`, and that running it twice reports "0 authored" and does not duplicate or overwrite art.
- **Per-cell planting and crop visual acceptance (18.7.3-dev):** confirm in Unity that a seed dropped into one cell's slot plants only that cell, that a locked cell refuses the drag while a tree stands, that a tree planted beside growing crops harvests them into the bin and unlocks on felling, that a freshly crafted bed reads 0 L, and that a maturing crop reads as a leafy plant that gains fruit on its last quarter.
- **Conduit continuation acceptance (18.7.2-dev):** confirm in Unity that a straight energy pipe butts onto the end of another without "Cell already built", that a plate of pipes laid end to end stays one line at one height, that a second pipe cannot be laid on top of an existing one, and that an elbow placed against a run still meets it at the corner.
- **Live farm page and conduit joint acceptance (18.7.1-dev):** confirm in Unity that an open plant-bed page climbs its growth percentage and falls its water level without being reopened, that its body scrolls while the header stays put, that continuing an energy pipe or a data pipe from a free end places flush instead of reporting "Cell already built", and that a run built by clicking the ground next to the previous segment stays at one height.
- **Farm panel, footprint and tree bed acceptance (18.7.0-dev):** confirm in Unity that all six planting blocks open `PlantBoxPanel` on a right-click with an empty hand, that the seed bin fills the bed and the harvest bin collects from it, that a Small, a Big and a Large bed stand 1 m, 2 m and 3 m across beside each other, that the Large bed has no floating geometry, that a sapling is accepted only on the Large bed and then hides the nine crop cells until it is felled, and that a tree bed survives save/load with its growth intact.
- ~~**Cockpit shells and MFD polish - stage 3 of the screen remaster (17.42.0-dev):** the wrap-around harvester glass (floor, sides, front) and the slimmer control console on both shells; the three cabin MFDs (% breathable air, speed, planet globe with name) are drawn from the same page remaster and need their in-seat layout pass.~~ *(17.43.0-dev)*
- **Screen engine runtime acceptance (17.42.0-dev):** the page remaster is code-complete and statically checked but untested in Unity - fit resolution on every screen size, per-page palettes, the 12 graph series against live grids, icon placement on glass, split-pane outlines, and the typing/Escape input fixes all need in-game verification.
- **Restored-grid clearance acceptance (17.40.0-dev):** the low-hull probe and bounded correction are implemented, but flat-ground, slope, small-grid and large-grid save/load checks have not run in Unity.
- **Per-pane sources (17.36.0-dev):** a split screen links one source list, and its panes share it. A pane that could be pointed at its own container is a genuinely different feature - it changes the saved shape from a list to a list per pane - and no page currently needs it: the canvas pages read the construct themselves.
- ~~**Planter automation (17.36.0-dev):** `CropPlanter` is manual on purpose - plant, harvest, fertilize by hand. A harvester that empties a row of trays, and a conveyor port on the tray itself, are the next step for a farm that runs while the player is away.~~ *(18.2.0-dev - the tray's own output port empties it into a belt, chute, pipe or funnel and keeps one seed back to replant; `Harvester` covers trays, soil and sapling beds through `FarmHarvestService`; planting, fertilizing and clearing a lost crop stay manual by design.)*
- **Cockpit shell switching in place (17.37.0-dev, authoring done in 17.39.0-dev):** one cockpit item, both shells inside one prefab, the shell chosen on the build wheel, written to `shellStyle` on placement and saved with the block, so a cockpit's hull is now a property of the block rather than of the item. What is still open is changing it on a cockpit that already exists - a wrench or terminal action from the seat or from outside - which needs a decision on whether a re-skinned cockpit keeps its integrity, name and description.
- **Placement-wheel favorites and ordering (17.40.0-dev, expanded 17.41.0-dev):** cockpit shells and Grid Window shape/pane selectors are contextual; pinning or reordering their options remains deferred as a presentation-only player preference.
- **Cockpit and Grid Window runtime acceptance (17.41.0-dev):** Unity setup execution, cockpit sightlines/MFDs/thrust direction/cab durability, window shape and pane appearance, rotated two-cell placement/removal, detached-grid splits, and save/network round-trips remain unverified.
- **Threat tiers, waves, elites and the siege brute acceptance (17.18.0-dev):** confirm in Unity that a dirty district draws an announced organized wave (elite leader, flankers, logistics targets) once spawner heat and residual load qualify, that the siege brute walks past the player to dismantle machines with its double-damage bite, that elite/brute health bars and loot scale, that stopping industry bleeds the response back to ordinary scouts, and that guest replicas show the tier visuals and scaled health. The 17.30.0-dev district pressure card reports the same two readings this row has to be judged against (open an emitting machine while a wave is due), so the rung on the card and the answer that arrives can be compared directly. Tier thresholds and cooldowns await live-play tuning.
- **Tree persistence, open-container crafting and ghoul-curve acceptance (17.17.2-dev):** confirm in Unity that felled or otherwise destroyed trees stay absent across save-load and chunk streaming, that recipes count and consume chest/drawer/bag/pen/pad contents only while their panel is open, and that a running furnace no longer accelerates spawns or recruits packs within minutes while a heavily polluted area still escalates toward the 2.15x ceiling.
- **RecipeRegistry recovery and research audit (17.16.0-dev):** append-only Setup results and the follow-up Recipe Graph Validator report remain unverified; confirm skipped invalid/ambiguous assets and recipes gated without a ResearchNode reference, with recipe/research tuning unchanged.
- **Boss prefab serialization and QuasarJet shader warning (17.15.1-dev):** confirm Unity reimports the former `BossEncounter` GUID onto the correctly named script, all four boss prefabs retain their serialized relic settings without missing-script warnings, and the D3D11 `pow` warning is gone.
- **Science-pack access, Smelting unlock, ore generation, and impact tuning (17.15.0-dev):** confirm placed/opened Research Labs expose all science-pack recipes through ordinary inventory crafting; completed Smelting unlocks the canonical Furnace recipe immediately and after reload; Earth generates its configured non-Iron minerals; wall impacts below 30 m/s do no damage while downward fall damage stays separate. The focused Setup repair's asset-link correctness and preservation of research costs/duration remain unverified in Unity.
- **Replacement station source art (17.9.0-dev):** runtime placement anchors enabled renderers and reports missing geometry; a replacement prefab with no enabled Renderer still needs its intended model assigned and play-mode verified.
- **Static deck/wall placement (17.13.0-dev):** ordinary stationary BlockItems use the visible shared 1 m construction-frame lattice and collider-footprint placement validation; foundation-edge, corner, wall-contact, Crafting Bench/Assembler preview, and station-floor acceptance is pending. BuildHammer snapping remains untouched.
- **Station and transfer runtime acceptance (17.13.0-dev):** Bench/Assembler inventory-only panel ownership, clicked-tier recipe filtering, clicked-station queue retention, five-second inventory crafting, multi-panel Shift-drag, and release/cancel behavior remain unverified in Unity.
- **Research, survival, and respawn runtime acceptance (17.13.0-dev):** saved-rank reload, inventory Smelting and Furnace unlock, 16/40 m/s fall damage, 20 HP Steak healing, ordinary-bed initial/death respawn, and cryobed preservation remain unverified in Unity.
- **Voxel mining drops (17.13.1-dev):** confirm dirt, stone, and each generated ore award the intended items, including the runtime fallback and full-inventory spill cases.
- **Tree, hammer repair, HUD, crafting, and Setup acceptance (17.14.0-dev):** confirm felled trees stay absent after reopening; wheel-centre left/right modes and proportional repair costs; target-label recovery; single-queue/per-recipe crafting and smooth progress; and that Setup leaves CargoLaunchPad unchanged while reporting a targeted player-prefab scan.
- **17.9 runtime acceptance (17.10.0-dev):** melee reliability, distant-hostile sleep, refresh-rate FPS cap, live settings updates, admin scroll retention, and release-player Infinite Health exclusion still need Unity build/play validation.
- ~~**Full-project missing-icon audit (17.13.0-dev):** Crafting Card and Welder PNGs and exact-ID repair targets are present; the Unity audit has not run, and non-target tuned references must remain unchanged.~~ *(18.1.1-dev)*
- ~~**Setup 79 duplicate IDs (17.13.0-dev):** Thomas will remove the identified duplicate items manually; do not edit, rename, or consolidate them unless asked.~~ *(18.0.0-dev)*
- **Water Pump recipe report (17.10.0-dev):** source setup authors separate Water Pump and Marine Water Pump outputs/recipes; neither was removed. Confirm whether the reported repeated UI row persists after Setup before treating it as an accidental duplicate.
- **Boat-wake visual acceptance** (implemented 17.1.8-dev): runtime shape, crest interaction, performance, and near-shore response still need in-game verification. The 17.1.7 flow fixtures pass, but do not validate shader appearance; 17.1.5 camera verification also remains open.
- **Pollution history and higher threat tiers** (deferred 17.3.0; slices 14.70.0 / 14.73.0 / 17.2.0 / 17.17.2 / 17.18.0): live bearings, capped packs, approach ambushes, exposed logistics raids, recruitment heat and the deadzoned hostile curve shipped earlier; 17.18.0-dev closed the deferred core - residual-load history is now read from the sidecar's slow climate channel, and organized waves, elite ghouls and a siege brute answer dirty districts on their own cooldowns. Player-facing residual-load readouts shipped in 17.30.0-dev (the district pressure card and the map's `INDUSTRIAL PRESSURE` section; `IndustrialPressureReadout` + `PollutionService.ClimateBurdenAt`). Remaining open: a dedicated siege-creature species with its own art (the brute is the ghoul rig promoted), residual effects on flora/ecology curves, and live-play tuning of tier thresholds.
- **Auto-craft queue EDITS are host-echo, not intent-RPC** (accepted 14.43.0, narrowed 14.58.0): the simulation itself is host-only since 14.58.0, but a guest's queue/bank edit still applies locally and replicates through the seam - an edit landing in the same instant as a host convergence pass can be overwritten and needs re-doing. Cosmetic-rare; full intent conversion only if live play ever surfaces it.
- **Storage security enforcement: host-validated since 14.57.0.** Guest container overwrites into guarded networks are checked against the Security Block rules on the host and denied writes are converged away; the per-machine UI gates remain as UX. The machine sims themselves are host-only since 14.58.0 (SimulationIsRemote gate).
- **Guest upload cadence** (accepted 14.24.0): a guest reports its state every ten seconds and once on the way out, so a client killed outright can lose that much of its own progress. Host-side world state is unaffected.
- **Per-cell structure deltas and build prediction** (accepted 14.25.0 / 14.29.0): a changed hull is resent whole, and a guest's build is confirmed by the host's echo rather than predicted locally.
- **Loot-bag race** (accepted 14.36.0): two players looting the SAME bag in the same instant - the whole-payload announces cross on the wire and one side's grab can be overwritten; same vanishingly small window the drops accepted in 14.11.0.
- **Armor stays equipped through death** (decided 14.36.0): the loot bag carries th### MP-Readiness Checklist (apply to EVERY new system from now on)
- **One authority entry point** per gameplay action (a single method that will become the server RPC). No gameplay mutations from UI code - UI raises intents.
- **Per-player state is keyed by player id**, never stored as a single bool/field for THE player (DONE 14.0.0-dev: `CodeLock.authorizedIds`).
- **Stable ids over object references** for anything that crosses save/network boundaries (items already use `itemId`; placed pieces will need network ids).
- **No client-side truth:** damage numbers, costs, unlock checks and randomness must be computable server-side.
- **Statics are single-player debt:** static gameplay state (not pure helpers) will need a per-instance or server-owned home; avoid adding new static gameplay state.
- **Physics queries used for gameplay** (base probes, eave contact, overlap audits) must be runnable on the server - keep them in plain simulation code, never inside camera/UI/input paths.
- **Separate input from simulation:** read input in player code, apply results through the authority entry point.

### On-Foot Movement & Slide (17.7.0-dev)

~~Momentum-driven ground and air steering, buffered bunny-hops, and a separate rebindable Slide action.~~ *(17.7.0-dev)*

**Rules that bind:** C remains Crouch, Left Shift remains Sprint, and Slide is a separate held action (Left Alt by default). Movement operates on the local radial-up tangent plane; ice, road bonuses, and moving-deck/magnetic-boot carry remain in the existing controller path.

**Status:** implemented in `Scripts/Player/PlayerController.cs` and `Scripts/Settings/GameSettings.cs`; `Scripts/UI/SettingsUI.cs` enumerates the new action automatically, and no Voxel Engine Setup content action is needed.

### Advanced Traversal - Mantle, Wall Jump & Wallrun (17.28.0-dev / 17.29.0-dev)

~~A blocked body pulls itself up a 0.45 - 1.35 m ledge, a fresh mid-air jump against a steep surface pushes off it, and the same wall carries the body's speed along it while it sinks slowly.~~ *(17.28.0-dev, 17.29.0-dev)*

**Rules that bind:** a wall is the exact complement of walkable ground (a surface whose normal leaves the 0.45 walkable cone), and a mantle may only end on a top the same walkable-ground probe the ground check uses accepts, with a free capsule at the arriving pose. A pull-up is never faster than a jump (0.38 s against the standing jump's instant launch), a wall jump is never stronger than a ground jump (1.15 m against 1.65 m), and the wall-jump budget (`maxWallJumps` 2) refills only on landing. A wallrun starts only from the same recorded side collision, needs `wallRunMinSpeed` (5.5 m/s) ALONG the wall and an input pointing at least 78 degrees along it, ends when the wall is gone, the input stops, the speed drops or the ground is back, and its descent branch is one-sided so it can only ever slow a fall - never add height. Nothing in the pass adds speed to walking, sliding, water or the jetpack, and all three moves are off while flying, mounted, or on a hull whose boots are engaged (and the run also ends in water and in weightlessness).

**Status:** implemented in `Scripts/Player/PlayerController.cs`; three prefab switches (`mantleEnabled`, `wallJumpEnabled`, `wallRunEnabled`) with their tuning, migrated on in two steps (`_traversalMigration` 1 then 2) so an older player prefab is never left switched off and never has a number it was given overwritten. No Voxel Engine Setup content action is needed.

### Held Viewmodel Sizing (17.8.0-dev)

~~Assigned handheld prefabs auto-fit to a rendered-bounds limit with a per-item opt-out.~~ *(17.8.0-dev)*

**Rule:** auto-size uniformly shrinks an assigned prefab only when its visible rendered bounds exceed the item’s target size; auto-size defaults on, and larger or specially framed assets can opt out or raise the target.

**Status:** implemented in `Scripts/Items/ItemDefinition.cs` and `Scripts/Player/HeldToolView.cs`; no Voxel Engine Setup content action is needed.

### Placement Feel - Patterns, Alignment, Freeze & Nudge (17.44.0-dev)

~~Run placement (SPAN / PILLAR / DECK) on the second face of the build wheel, frame-based static alignment, a freezable and nudgable hologram, and a live placement assist card.~~ *(17.44.0-dev)*

**Rules that bind:**
- A run is always axis-aligned inside the aimed frame: the dominant axis wins, so a diagonal drag builds a straight run rather than a staircase. SPAN and PILLAR cap at 10 cells, DECK at 4 x 4, and any single commit caps at 16.
- The preview and the commit share one cell list (`PlacementPatternPlanner.Build`), so a run can never draw more cells than it builds.
- Patterns never touch items whose placement IS their snap: rails, road cells, item/gas/water pipes, energy and data cables, portal pieces, mounted surface attachments, interior-lattice stations and pivot-anchored prefabs keep their own pose paths untouched.
- Ctrl means LINE UP, never "snap harder": it snaps the heading to the aimed structure's cardinals and quantises inside that structure's frame. A pose that has been pitched or rolled by hand is left alone.
- A manually turned ghost keeps its heading (`_rotationManual`); an untouched one inherits an identical neighbour's rotation. Ctrl + R is the way back to the surface default.
- Clearing clearance is two-tier: `BlockItem.softClearance` is off by default and only permits soft-versus-soft overlap - soft versus hard and hard versus hard stay exactly as strict as they were.
- A frozen hologram (`BuildLock`, V by default) owns its pose: it commits where it stands and needs nothing under the crosshair. Nudging is one lattice step, Shift + arrow is five, Ctrl + arrow is 0.05 m along the surface normal - and nudges are measured along the camera's forward flattened onto the gravity plane, never along a tangent rebuilt at the ghost's own position, because on a round planet that basis rotates step by step and walks the block away in a curve (17.44.1-dev).
- A run's pitch is the block's own projected footprint, never tighter than the lattice, plus 2 cm of air: the lattice says where a cell starts, the footprint says how much room the block standing on it needs (17.44.1-dev).
- Line-up resolves the aimed structure first, then the nearest placed block or deck within 8 m of the ghost, and works with the optional `G` lattice off: `G` means "quantise always", Ctrl means "quantise onto the thing I am lining up with" (17.44.1-dev).
- The assist card belongs to the hologram, not to whatever inventory happens to hold a block: an empty hand puts it away the same frame, and its body is drawn in the placement frame so a yaw turn is visible (17.44.1-dev, tightened 17.44.2-dev).
- A run's footprint is measured with the prefab projection helper, never with `Collider.bounds`: a prefab asset is not in the physics world, so those bounds read empty and the footprint silently collapses to the lattice (17.44.2-dev).
- Line-up reaches six metres around the ghost and twelve while Ctrl is held, applies to ground placement by taking the neighbour's lattice across the ground while keeping the surface-flush height, and covers interior-lattice machines whose own lattice still owns the position (17.44.2-dev).
- An untouched heading always agrees with the frame it is landing in; only a heading the player turned by hand is exempt, and a freeze captures the transform that is on screen rather than the published statics from the frame before (17.44.2-dev). Line-up is a YAW and never a tilt: the block keeps its own vertical, and a neighbour lends its up only when it stands square to the surface (17.44.2-dev).
- Nudging a frozen hologram walks: plain arrows repeat at 0.14 s after a 0.32 s delay, Shift and Ctrl nudge exactly once per press (17.44.2-dev). The basis is screen right projected onto the ground plane, one arrow axis per press, because flattening the camera's forward degenerates the moment a player looks down at a machine (17.44.3-dev).
- That basis is captured ONCE per lock and rebuilt only on a real view turn (more than ~20 degrees) or after 4 m of travel, and the hold-repeat is measured on the ARROW being held rather than on the resulting direction vector - a per-frame basis plus a vector comparison nudges sixty times a second and crawls the block away (17.44.5-dev).
- A run's preview pool belongs to one item and is destroyed when the held block changes, the hologram itself stands at the run's tip while dragging, and each preview cell is tinted by its own validity (17.44.3-dev).
- A HUD may never refresh the timestamp its own grace period is measured against: that is how the assist card latched on with an empty hand, and why the fix had to be structural rather than another guard (17.44.3-dev).
- A click claim must be exactly as wide as the path that answers it: `PatternOwnsClick` suppresses all other placement, so it may never be true in a state the pattern refuses to act in - frozen hologram, or an open wheel (17.44.4-dev).
- A refusal is never reported as a generic one. The first real per-cell reason travels with the toast, and a press that cannot arm a run leaves one console line (17.44.4-dev).
- A build press always leaves one line naming every gate that could have refused it, and a nudge press one line naming the basis it used. Four independent gates can make placement look broken, and "nothing happened" is not a bug report (17.44.6-dev).
- A dial that can pin must be one whose pin serves the player. A pinned dial blocks the world, so the build dial closes on a tap instead (17.44.6-dev).
- A nudge moves along the FROZEN POSE'S OWN AXES, chosen from the view: screen-right and screen-away each pick whichever of the block's own two ground axes they point most nearly along, so every press is one straight grid step and the path can never zigzag (17.45.0-dev). The pair comes from the BLOCK's rotation, never the placement frame: frame axes on open ground are the planet's tangent, so a machine turned the other way stepped along axes unrelated to its own front and the arrows read as sideways-only (17.46.0-dev).
- Shift + arrow on a frozen hologram steps one whole cell of that block's own row (its measured pitch along the axis being moved on), which is how a machine is dropped exactly where the next one in a run would sit (17.45.0-dev).
- A nudge is ONE LATTICE STEP along four directions that are RIGID WITHIN A BURST and re-pin only on a fresh press from a view that has really changed. Freezing for the whole lock made every press diagonal once the player orbited the block; re-deriving every press made left and right stop being opposites once the player turned between them. Both were reported as the same zigzag, and the camera trace - ninety degrees of movement inside one lock - is what explains both (17.44.15-dev). Never scale a nudge by a prefab measurement - the measurement is a footprint, not a step (17.44.11-dev). Ctrl is lift and drop only; a horizontal arrow with Ctrl held does nothing (17.44.7-dev).
- Space run cells by the WIDER of the model and its collider set, plus a small clearance: a cell is judged by a probe at its own centre, so a collider reaching past the mesh puts the next centre inside the previous machine and the run silently builds half of what it drew (17.44.15-dev).
- A gesture never refuses itself: every block a single run has just placed is passable to the rest of that run (`_runPlaced`), because a collider wider than its model made every second cell of a run land inside its own neighbour - "place one, the next is gone, the third is there" (17.45.0-dev). The same block is an obstacle again to the next click.
- A DECK is a rectangle or nothing: a plan that does not fit the cell budget shrinks its longer side until it does, instead of drawing three full rows and half a fourth (17.45.0-dev).
- A PILLAR is counted in BLOCKS, not in metres: the aim travels tens of metres for a small upward tilt, so one cell per block height of aim above the anchor is the only count that matches the gesture. Looking up at open sky publishes the aim along the view ray while a pillar run is armed, so the gesture exists at all (17.45.0-dev).
- An explosive is never pattern-eligible: a run of ten armed charges is not a structure, and the build key belongs to its fuse wheel while one is in hand (17.45.0-dev).
- A placement preview is not a placement: `StripGhost` disables every `Damageable`, every light and every simulation behaviour it instantiates, so a fuse never starts on a hologram (17.45.0-dev).
- A charge is set off by the FIRST point of damage, never attired in block hit points. `IExplosiveCharge` exists for exactly this: a bomb's health lives on `PlacedBlock`, so a shot or a pickaxe used to chip at a wall's worth of health and the charge finally vanished without going off (17.46.0-dev).
- A hologram is a PROMISE. It exists only on the face of the dial that builds; the upgrade and repair faces raise no piece ghost at all, and a click there can only mean the piece under the crosshair. Anything that would otherwise keep last turn's ghost alive is cleared when a tier is named (17.47.0-dev).
- The hammer MARKS. What the crosshair is on is outlined from that object's own renderer bounds - gold for "a click changes this", teal for repair, grey for already-settled - and the mark never damages, upgrades or places (17.47.0-dev).
- An explosion has an opinion about CONSTRUCTION. Tiered hammer pieces and grid hulls take blast damage with a distance falloff, and a blast is never refused by a piece's mining tier - a charge is not a pickaxe (17.46.0-dev).
- A local declared inside a nested block must never re-use the name of an enclosing method parameter or an earlier local in the same block (CS0136). A C# grammar parses both versions identically, so every patched file gets a name-collision sweep as well as a parse check, and a hit is a build failure (17.44.15-dev).
- A run or a deck counts its cells in the BLOCK'S OWN PITCH, and fills out to where the crosshair points: one machine further on is one cell longer. Counted in lattice metres a large machine saturated the cap the instant the player moved the aim, which read as "span goes to maximum distance" (17.45.0-dev, corrected 17.46.0-dev). Foundations, whose pitch is the lattice, are unchanged.
- A plane is read from BUILT GEOMETRY before it is read from terrain: the piece under the crosshair, then the nearest piece in reach, then the remembered face, then the surface itself. Terrain is the last answer, never the first, because terrain's answer is always "floor" (17.48.1-dev).
- A PITCH IS PER AXIS. Any measure taken as "the larger of two frame axes" is a measure of the frame, not of the gesture: a wall one metre wide and four metres deep was pitched four metres sideways, so it could only rise (17.49.1-dev).
- Counting and spacing a run must use the SAME number, or the plan is right on paper and lands nowhere near the crosshair (17.49.1-dev).
- A behaviour that needs a toggle to be reachable is a MISSING PATTERN. WALL is a pattern beside SINGLE, SPAN, PILLAR and DECK, decided by arithmetic from the camera heading, not a mode that makes DECK act like something else (17.49.0-dev).
- What the player wants is STATED where it can be, and DETECTED only as a convenience. A deck's plane is the worked example: AUTO guesses from the aim, WALL is the player's own answer and never consults a guess (17.48.0-dev).
- An empty aim is common and must not break a gesture: aiming up a wall puts the crosshair over the wall's top edge. The aim assist therefore never hunts distant ground for a deck - it projects onto the remembered face - and elsewhere the ghost keeps the last buildable aim within reach rather than being thrown at a surface out of range (17.47.5-dev).
- A deck's plane is decided ONCE, at the press, and held for the gesture; the drag is then measured by intersecting the view ray with that plane. Deciding it per frame from the surface under the crosshair made a wall plan collapse into a floor plan the moment the aim slid onto an edge or off the wall (17.47.4-dev).
- A deck's plane is NAMED by whoever knows it, never inferred from the placement frame. A frame taken from a wall has the wall's normal as its up, so frame-local Y there is distance from the wall, not height - reading a vertical plan out of it produces a floor every time (17.47.2-dev).
- A deck fills a PLANE, and the plane may stand up. On a vertical face the plan is measured from the point under the crosshair - every snap drops a wall aim to the foot of the wall - and takes its neighbour on the axis the aim did not travel, so a wall is a band rather than a stripe. Such a plan is never re-seated onto the floor (17.47.1-dev).
- A plan that does not fit its cell budget shrinks in PROPORTION, never by subtracting from the longer side: an equal-sided aim has no "longer" side, and picking one to shorten first turns every diagonal deck into a single row (17.47.0-dev). A deck emits its cells by rings too, so a draw that stops early is a centred patch rather than the anchor's own row.
- A vertical pattern uses a different count from a horizontal one: a PILLAR is counted in BLOCK HEIGHTS of aim above its anchor, everything else in the pitch across the ground, and never both in metres.
- Seating is a PLAYER CHOICE, not a code path: LEVEL moves the whole plan together so a deck stays square, FOLLOW GROUND drops every cell onto its own patch of surface for foundations and rail beds on a slope. Both were applied at different times before the dial existed (17.46.0-dev).
- Measure a prefab's footprint from its RENDERER bounds, never from its collider set: a collider set is not a footprint, and one machine reported 4.9 m, 5.6 m and 24.5 m on three axes of the same prefab (17.44.11-dev). Read those bounds WITHOUT the `activeInHierarchy` test - it is false for every renderer of a prefab asset, and the silent fallback is a one-metre block (17.44.12-dev).
- A level lattice must still be SEATED, and a floor plan is seated as ONE RIGID MOVE: the cells drop together by the highest seat under the plan, so a deck stays square on a dune instead of becoming a ragged scatter, and the plan can only ever float, never sink into a refusal. A PILLAR is never seated - dropping a vertical stack onto the floor beneath it is what "pillar does nothing" looked like (17.45.0-dev).
- A gesture needs an input that can express it: a vertical pattern cannot rely on the crosshair climbing, because a sky aim has no surface - it takes whichever of the aim or the planar drag the player moved further (17.44.12-dev).
- A vertical pattern is vertical: PILLAR rises along gravity from its anchor and never borrows a neighbouring frame's up, which can be rolled (17.44.11-dev).
- Never run a placement probe per preview cell per frame. Probe once per plan and let the pool share the result (17.44.11-dev).
- A lattice is LEVEL. Its up is gravity whenever the surface is floor-like; the hit normal only decides how a block is seated, and only a wall or a ceiling keeps its own up. A tilted lattice builds a staircase and calls it a straight line (17.44.10-dev).
- A gesture must be implementable with the input it has. A crosshair on the ground has no vertical travel, so a vertical pattern has to be driven by the planar drag with a sign; count a pattern per lattice step and space it per footprint, or the footprint makes the gesture unreachable (17.44.9-dev).
- Anything that is drawn at a derived pose hands its INPUT pose on separately. A run that reads its target back from the hologram it just moved reads its own tip and oscillates; the aim is published as `GhostAimPosition` before the pattern touches the ghost (17.44.8-dev).
- Never gate an action on a presentation flag. `GhostValid` is the ghost's material, not the probe's answer - anything that must be true for a placement to happen asks `IsPlacementValid` directly (17.44.7-dev).

**Status:** implemented in `Scripts/Building/PlacementOptions.cs`, `PlacementPatternPlanner.cs`, `PlacementAlign.cs`, `PlacementLock.cs`, `PlacementLattice.cs`, `PlacementFeedback.cs`, `Scripts/UI/PlacementModeRing.cs`, `Scripts/UI/PlacementWheel.cs` and `Scripts/GridSystem/UI/BlockRotationHud.cs`, with the integration in `BuildSystem.cs`; no Voxel Engine Setup content action is needed and no item, prefab or recipe was authored.

### Farm Beds, Irrigation & Planter Automation (18.2.0-dev)

~~A watered row of Seed Planter trays feeds a belt on its own, every bed reports the moisture it actually holds and whether its crop is already lost, and a planted tray survives a reload.~~ *(18.2.0-dev)*

**Rules that bind:**
- The belt against a tray IS the switch: there is no per-tray toggle and no panel. `autoDumpWhenRipe` is the prefab's policy, and the route is the player's choice of where the tray points.
- Nothing leaves a bed until the route can accept the whole payload - a full belt is a wait, never a lost harvest - and an automated pass that finds no room hands the yield to the machine's own buffer instead.
- `replantAfterPortHarvest` keeps exactly one seed of each port harvest as the next planting. A tray therefore cycles on its own harvest, never on thin air; a crop with a zero seed return clears after its dump and has to be replanted.
- A lost crop is kept, not deleted: it cannot be harvested, cannot be planted over, and must be cleared by a player right-click or a Harvester with `clearDeadBeds`. `Water01` is a reading (full while watered, falling across the crop's own drought tolerance), never a dry/full guess.
- Automation is host-only (`NetworkSession.SimulationIsRemote`); growth stays local per bed, so a guest renders the host's harvests without taking a second one.
- Planting, fertilizing and clearing stay player actions by design; the Harvester is the only thing that replants in bulk, and only the crop that was already there.

**Status:** implemented in `Scripts/Farming/CropPlanter.cs`, `FarmAutomation.cs`, `Harvester.cs`, `FarmPlot.cs`, `IFarmBed.cs`, `Scripts/GridSystem/GridScreenBlock.Pages.cs` and `Scripts/Player/PlayerInteractionTool.cs`; authored by the Setup Wizard step "Author planter output ports and Harvester bed coverage (18.2.0-dev)" (`Scripts/Editor/Farming/PlanterAutomationSetup.cs`), which adds the port geometry to the existing prefab and changes no recipe, tier or power value.

### Planting Boxes, Sprinkler Mast & Auto Farm Plot (18.3.0-dev)

~~Small, big and large planting boxes a player plants seeds into by hand, a sprinkler that carries its own water and sprays when powered, and a farm plot that empties itself into a belt.~~ *(18.3.0-dev)*

**Rules that bind:**
- **The three boxes are three blocks, not one item at three prices.** Small Plant Box = 1 cell, Big Plant Box = 4 cells, Large Plant Bed = 9 cells; footprints are 1x1, 2x2 and 3x3, and each has its own tank (40 / 60 / 90 L) and recipe (Crafting Bench, Crafting Bench, Assembler).
- **Water has two layers, in this order:** the box's own tank, then a sprinkler override. `IsIrrigated` is true when a sprinkler feeds the box or when its own tank holds more than 0.01 L, so an unplumbed farm works from day one and a sprinkler is an upgrade, never a requirement.
- **A crop that needs oxygen pauses; it does not die.** Oxygen comes from `FarmEnvironment.HasBreathableAir` - a sealed breathable room first, then a breathable world - so the same box behaves correctly on Earth and on an airless moon without two code paths.
- **Water starvation kills, and the body stays.** A thirsty crop that goes twice its `droughtToleranceSec` without water is lost, is kept brown and visible, and cannot be planted over until a player clears it or a Harvester with `clearDeadBeds` does.
- **Self re-seeding is a per-block toggle, on by default** (`replantAfterPortHarvest`). Turning it off lets a box stop after its last harvest instead of replanting from its own seed return.
- **A crop is meant to be watched.** Automated beds grow at `growthSpeedMultiplier = 0.5` on `PlantBox`, `FarmPlot` and `GridFarmPlotBase`, so a 90-second crop takes three minutes watered. Crops are drawn on the block - one pod per cell, interpolated inside the stage - because a slow cycle nobody can see is indistinguishable from a broken one.
- **The Auto Farm Plot is a family of three sizes** (18.6.0-dev): 1, 4 and 9 cells at 8, 10 and 14 W, all on `PlantBox` with `powerDraw`/`requiresPower`. `allowTrees` is false on all three - trees belong to the Large Plant Bed and the Large Farm Plot Box.
- **Trees are a Large Plant Bed privilege.** `AllowsTrees` is false on the 1x1 and 2x2 boxes, and the interaction answers with the reason rather than swallowing the sapling. A tree cell grows on `treeGrowthSeconds` (110 s, 2x when irrigated) and yields logs, saplings and biomass in one harvest.
- **A tree on the Large bed is the bed, not a cell** (18.7.0-dev): `treeBed` / `treeGrowth` put a sapling in charge of the whole plot, hide the nine crop cells while it grows, and report `TIMBER` off the same readouts the crop beds use. Self re-seeding keeps a sapling back and starts the next tree.
- **The tree is planted into a cell and locks the rest** (18.7.3-dev): `treeCell` names the square it stands in, the other cells are locked by `IsCellLocked`, anything already growing there is harvested into the bin first, and felling unlocks them. A bed never shares a crop and a tree.
- **A cell takes one item from one slot** (18.7.3-dev): each cell has its own one-slot bin (`cellInput`), filtered by `CanPlantInCell`, so a seed is planted into the square it was dropped in. The seed bin remains the fill-the-bed shortcut, not the only way in.
- **A new bed starts dry** (18.7.3-dev): `waterStored = 0` at authoring. A plot that spawns full hides the entire water system behind a free-looking loop.
- **A planting block is a machine and opens a machine page** (18.7.0-dev): `PlantBoxPanel` is the one surface for all six blocks, with a 4-slot seed bin in, a 9-slot harvest bin out, a row per cell, water, power and the re-seed switch. A block a player cannot open is a defect, the same standard the grid plots met in 18.5.0.
- **A farm page is a live page** (18.7.1-dev): `PlantBoxPanel.Tick` writes growth, water, per-cell percentages and state into stored element handles every frame. A page rebuilt on a timer resets its scroll and eats clicks; a page built once and never written reads as broken.
- **Geometry follows the footprint** (18.7.0-dev): every measurement in `PlantBox.BuildVisuals` comes from `cellsPerSide`, so a 2 m or 3 m block is 2 m or 3 m of bed. A tray sized for the smallest box inside a large block reads as one block with more cells - the 18.7.0 playtest report.
- **The sprinkler is 20 W and 0.4 L/s while spraying, and it stops when either runs out.** `IsActive` remains the single flag every bed reads, so sprinkler-fed beds and canister-fed beds agree on what "irrigated" means. It refills at 2 L/s from any `FluidNode` within 3.5 m, and by hand at one canister click (0.5 L) at a time.
- **Tilled Soil is untouched.** The powered plot is a separate block: `automatic` and `autoDumpWhenRipe` default off in `FarmPlot`, and only the Auto Farm Plot prefab switches them on with a 40 L tank and an 8 W draw.
- **The Automatic Tree Farm shows its own plumbing.** The intake hopper and output bin stand outside the frame; a prefab that predates this round rebuilds its body the first time it loads.

**Status:** implemented in `Scripts/Farming/PlantBox.cs`, `Sprinkler.cs`, `FarmPlot.cs`, `IFarmBed.cs`, `FarmAutomation.cs`, `Harvester.cs`, `AutoTreeFarm.cs`, `Scripts/UI/Farming/PlantBoxPanel.cs`, `Scripts/GridSystem/GridScreenBlock.Pages.cs` and `Scripts/Player/PlayerInteractionTool.cs`; authored by the Setup Wizard step "Author planting boxes, Auto Farm Plot, sprinkler mast and tree-farm body (18.3.0-dev)" (`Scripts/Editor/Farming/WorldFarmOverhaulSetup.cs`), which creates the four new blocks with icons and recipes and rebuilds the two existing prefabs without overwriting authored tuning. 18.5.0-dev completes that step: it builds a missing sprinkler from nothing, draws the Auto Farm Plot as a machine body rather than the template cube, and verifies all fifteen claimed assets by path before it reports. 18.7.0-dev adds the panel and footprint geometry and pins `treeBed = false` and `allowTrees = size == Large` on the prefabs it rebuilds.

### Grid Farm Plots (18.4.0-dev)

~~A Vertical Farm Plot and a Large Farm Plot Box that grow crops on a ship, fed by pumped water and by air the room or the planet already provides.~~ *(18.4.0-dev)*

**Rules that bind:**
- **Nine cells each, one shared implementation.** `GridFarmPlotBase` owns cells, water, oxygen, power, harvest and persistence; the subclasses only say how many cells and whether a tree fits, so the two blocks cannot drift apart.
- **Oxygen: sealed breathable room, or breathable planet.** `FarmEnvironment.HasBreathableAir` decides, and a crop that needs oxygen pauses rather than dying. The grid plots do not invent a second atmosphere rule.
- **Water arrives through the grid liquid network** at 2.5 L/s into the plot's own tank, drawn with `GridLiquidNetwork.DrawLiquidFor`. A dry tank slows growth; it does not kill.
- **Power is only for growth.** 60 W (vertical) and 75 W (floor) while something grows, 6-7 W idle, nothing at all when the block is switched off.
- **A harvest waits for room.** Each cell is checked against connected `GridCargoContainer`s before it is emptied, so a full hold parks the crop on the bed and reports `READY`.
- **Trees only in the floor box.** `allowsTrees` is false on the vertical plot and true on the Large Farm Plot Box, enforced inside `TryPlant`.

**Status:** implemented in `Scripts/GridSystem/GridFarmPlotBase.cs`, `GridVerticalFarm.cs`, `GridFarmBox.cs` and the two appended `GridBlockMeshBuilder.Style` ids; authored by the grid content step in `VoxelEngineSetupWindow` (prefab, item, recipe, liquid port) and the step "Author icons and save entries for the two grid farm plots (18.4.0-dev)" for icons and catalog entries. 18.5.0-dev adds the machine panel (`GridFarmPlotPanel`), the seed and harvest bins with automatic planting, and the click gate in `GridBlockHasUI`.

### Building Hammer Patterns (17.51.0-dev)

~~Press-drag-release multi-placement from the hammer wheel's Ctrl + scroll pattern face, with a family-aware module preview and an affordability-capped release commit.~~ *(17.51.0-dev)*

**Rules that bind:**
- Unsupported family-pattern pairs stay SINGLE and name the mismatch; never auto-map to a different pattern. Foundations, Floors, FloorHatches and flat Roofs use SPAN / DECK; Wall, HalfWall, Doorway, Window and WallFrame use SPAN / PILLAR / WALL; TriangularWall variants and CompoundWall use SPAN only; Pillar uses PILLAR. Stairs and sloped roof families chain along their authored run and rise; other shaped roof panels use their authored edges. Fittings, Railing, GateFrames and Station families stay SINGLE.
- Cell positions follow authored module sockets (7.5 m; 5.625 m storey; 2.8 m HalfWall), with overlap and structural support validated per cell. The plan is capped by carried plus authorized storage-network materials, and the clear cells in the refreshed release preview are the cells charged and built.
- The cost card states plan size, plane, clear-cell count and total cost. The shared hammer wheel does not add a keybind or change static placement settings.

**Status:** implemented in `Scripts/Building/Tiered/HammerPlacementPlanner.cs`, `BuildSystemV2.cs`, `HammerBuildWheel.cs`, `BuildSocket.cs` and `Scripts/UI/BuildCostHud.cs`; no Voxel Engine Setup content action is needed. Unity build / play-mode acceptance remains open.

### Real Crusaders - Player Model & Readable Loadout (milestone 6 design)

**Reference:** the dark crusader concept Thomas provided - blackened full plate over chainmail, closed helm, torn black cape, and a black tabard with red cross accents. That silhouette is the target feel. The sword in the reference is NOT part of the model: held items stay driven by the existing `HeldToolView` replication from 14.2.0.

**Goal:** in multiplayer, another player should be readable in under a second: what armor they wear, what they hold, whether they can fly, whether they are building. The avatar is information, not decoration.

**1. The base model.** A humanoid crusader body replaces the capsule: head, torso, arms, legs, cape. UNARMORED, the player shows a padded gambeson-style underlayer - armor is never painted on by default. Build approach decided when the milestone starts: procedural primitive rig first (same technique as `HeldToolView` viewmodels - ships immediately, animates by code) versus an imported rigged mesh with an Animator (better looks, needs art). The procedural pass is acceptable as v1; the attachment architecture below must survive either choice.

**2. Armor shows ONLY when worn.** Each equipment slot maps to an attachment point on the model (Head, Chest, Legs, Back at minimum). Equipping a piece attaches its exterior visual to that point; unequipping removes it. Armor TIER and TYPE must be visually distinct at a distance (material/color/shape per tier - e.g. the reference's blackened plate reads as high tier). Replication reuses the exact 14.2.0 pattern: owner watches its equipment, one ServerRpc on change, SyncVars fan out, late joiners get current values in the spawn payload.

**3. Back slot equipment is visible.** A worn jetpack renders on the back; an oxygen tank renders beside or below it. If both are worn, both show. This is also a survival readability feature: you can tell from afar whether a player can fly or dive.

**4. Building is a visible act.** Two parts:
   - **Building pose:** while a player is in build mode / placing, their avatar raises an arm toward the placement point (hammer out). Replicated as a stance flag exactly like crouch (14.2.0).
   - **Ghost replication:** the placement ghost (piece + position + rotation) is replicated so nearby players see WHERE and WHAT a teammate is about to place, rendered in the same ghost material locally. Low-rate updates (a few per second) while build mode is active; disappears the moment build mode ends. This lands cleanly AFTER milestone 3 (building sync) since it rides the same piece-identity plumbing.

**5. Rules that hold regardless of art:** nameplate stays above the model; the owner never sees their own avatar; crouch squash is replaced by a real crouch pose when the humanoid lands; all state flows owner -> ServerRpc -> SyncVar - no client-to-client trust; every visual keys off stable item ids so unknown items degrade to "nothing shown", never errors.

### Proximity Voice - Rules That Bind (milestone 7)

- **The server owns the radius.** A frame is only sent to listeners inside 60 m of the speaker; range is never a client-side volume curve, so it cannot be modded off.
- **Positional or nothing.** Voice always plays from the speaker's head bone with `spatialBlend 1` and linear falloff. A voice with no body (speaker not yet spawned) plays at the listener instead of being dropped.
- **Identity is stamped by the server.** Clients send audio only; the speaker's id and name are attached server-side, exactly as text chat does.
- **Unreliable, self-contained frames.** 40 ms per packet, each one decodable alone. Loss costs one frame and never corrupts the stream.
- **Mute is local, by player id, and permanent** until the player undoes it.
- **One control, four states.** Off / Push To Talk / Toggle / Open Mic is a single row in Settings - Audio. An open microphone is never a surprise: the talk pill stays lit on the HUD for as long as the mic is open, in every mode.
- **Desktop only, on purpose.** WebGL is closed scope, so there is no browser microphone-permission path and no `UNITY_WEBGL` branch to maintain.

### Teams, Beacons & Shared Ownership - Rules That Bind (milestones 10-11)

- **Teams are the grouping everything else hangs off.** Friendly fire, team beacons, map markers, storage security and base permissions all resolve through team membership rather than each inventing their own list of players. *(Friendly fire shipped 14.34.0; Storage security shipped 14.39.0; Grid, static block, Code Lock, Cryobed, and automated turret permissions shipped 18.9.0-dev via SharedOwnership + SameTeam.)*
- **Keyed by stable player id**, never by name or connection - a team survives a rename, a reconnect and a reload (MP-readiness checklist).
- **Invite and accept, never auto-join.** A player is only ever added to a team by their own confirmation.
- **The limits are host settings, not constants.** Max members per team and max teams per session live in the multiplayer / server settings, editable by the host.
- **Teams are saved with the session**, so resuming a world resumes its teams.
- **Beacon sharing is a PER-BEACON setting, not one global rule (DECIDED).** Three values, chosen on the beacon itself: **share global** (everyone in the session sees it), **share team** (only the owner's team sees it), and **do not share** (owner only). The default for a newly placed beacon is do-not-share, so nothing a player builds leaks to the session until they say so.
- **The team value is stored from day one and honoured as soon as teams exist.** Beacons ship before teams, so until milestone 11 lands a beacon set to share-team behaves as do-not-share for everyone except its owner. The setting is never silently rewritten - a player who chose share-team gets exactly that the moment they have a team, with no revisiting of old beacons.
- **Sharing is enforced where the beacon is SENT, not where it is drawn.** A client is never told about a beacon it has no right to see, so hiding a marker is not what keeps it secret.
- **A ping is a shout, not a waypoint.** Beacons are persistent owner-made markers on a 2.5 s sweep; a ping is a transient call-out (8 s, one per 1.5 s per player, at most eight live) that travels the moment it is made and expires on a local timer, so it costs no sweep and needs no removal message.
- **The pinger always sees their own ping**, added locally on the key press; everyone else hears it only through the host, which stamps the sender from its connection table and refuses a position further than 300 m from that sender's own avatar.
- **Ping sharing uses the same send-side rule as beacon sharing**: the host forwards a ping only to connections standing on the pinger's team, never to the session at large, and a player in no team pings alone.
- **A ping carries no authority.** It moves nothing, unlocks nothing and edits nothing, so a modified client can at worst point its own team at the wrong piece of sky.
- **Teammate positions are readable, not broadcast.** The locator (18.17.0-dev) draws from the avatars every machine already replicates, so it needs no channel, no host sweep and no permission check of its own - the only rule it applies is `SameTeam`, and a player in no team sees no markers. It is a HUD preference, not a world rule: turning it off changes nothing for anyone else.



### Era Transition Feel

| Era | Player Says | New Verbs |
|-----|-------------|-----------|
| 0 | *“I need iron, and that storm is getting close.”* | Mine, chop, hand-craft, build shelter, scout ruins |
| 1 | *“Smelting by hand is slow.”* | Furnaces, wind power, water pumps, repair turbine |
| 2 | *“I want this to run while I explore.”* | Conveyors, chutes, assemblers, storage, turrets |
| 3 | *“My base is spaghetti — and raiders are coming.”* | Trains, drone ports, logistics networks, grid weapons, shape variants |
| 4 | *“I need resources I can’t find here.”* | Rockets, orbital stations, asteroid mining |
| 5 | *“My factory spans multiple worlds.”* | Interplanetary cargo, planetary bases, rare alloys |
| 6 | *“Can I automate everything?”* | Fusion, matter printers, mega-projects |
| 7 | *“Can I build my own world?”* | Planetary forge, custom resource worlds, warp gates |

---

## 4.5 Multi-Planet Resource Philosophy

Space is **not the finish line** — it is the factory’s next frontier. The player should reach orbit not because the tech tree says so, but because the home planet no longer supplies a required resource.

### Core Rule

> **No single planet contains everything.**

Every body in the star system has a unique industrial identity.

### Planet / Body Archetypes

| Body Type | Identity | Sky / Atmosphere | Typical Resources | Factory Purpose |
|-----------|----------|------------------|-------------------|-----------------|
| **Temperate Home World** | Starting planet | Blue sky, white clouds, orange sunsets | Iron, copper, coal, water, biomass | Early base, basic components |
| **Barren Moon** | Low gravity, no atmosphere | Black sky, sharp shadows, star-filled | Titanium, silicon, helium-3 traces | Lightweight alloys, solar cells |
| **Ice Moon** | Extreme cold, sub-surface ocean | Pale auroras, thin haze, bright rings | Water ice, rare gases, cryo fluids | Coolants, hydrogen, life support |
| **Volcanic Planet** | High heat, toxic atmosphere | Ash-orange sky, lightning, glowing horizon | Sulfur, nickel, tungsten, uranium | High-temp alloys, nuclear fuel |
| **Gas Giant Atmosphere** | Cannot land, orbit only | Banded giant planet sky, storms above | Hydrogen, deuterium, helium-3 | Fuel, fusion research |
| **Asteroid Belt** | Zero gravity, scattered rocks | Pitch black, distant sun, dusty haze | Platinum, rare earths, ice chunks | High-end electronics, propellant |
| **Dead Core / Anomaly** | Late-game only | Unsettling chromatic sky, no sun | Exotic matter, ancient alloys | Megastructures, fusion, endgame |

### Why This Works

1. **Natural motivation** — the player wants titanium; the game says *“build a rocket.”*
2. **Specialized outposts** — each world becomes a themed factory district.
3. **Logistics problems** — moving ore between worlds is a fun engineering challenge.
4. **No artificial gates** — progression is driven by geography, not arbitrary locks.
5. **Replayability** — starting planet traits can vary per save.

### Resource Distribution Tiers

| Tier | Availability | Examples |
|------|--------------|----------|
| **Common** | Home planet + most bodies | Iron, stone, coal, water |
| **Planetary** | Biome-locked on home world | Uranium in wastelands, lithium in salt flats |
| **Interplanetary** | Only on specific planets/moons | Titanium on barren moon, tungsten on volcanic world |
| **Asteroidal** | Only in asteroid belts | Platinum, rare earths, exotic isotopes |
| **Exotic** | Late-game anomalies / crafted | Antimatter, ancient alloys, stabilized void matter |

---

## 4.6 Crusader Order, Living Fauna & Mythical Threats

### Player Identity — The Crusader Order

The player characters are **Crusaders**: armored members of an industrial Order tasked with restoring civilization, reclaiming lost worlds, defending settlements, and constructing humanity’s largest machines.

- Character silhouettes progress from rugged field armor to sealed stellar plate.
- Helmets, shields, tabards, banners, armor finishes, and heraldic colors communicate Order identity.
- Engineering remains the primary power fantasy; Crusader equipment combines forged armor, advanced machinery, relic technology, and optional holy abilities.
- Order ranks provide narrative milestones without replacing the research tree.
- Co-operative players may use different heraldry while remaining members of the same Crusader Order.

### Passive Livestock

Temperate worlds support peaceful, breedable livestock:

| Animal | Core Products | Husbandry Role |
|--------|---------------|----------------|
| **Cow** | Meat, hide, optional milk | High food yield, leather/armor material, slower breeding |
| **Sheep** | Meat, wool | Textile production, insulation, banners, moderate breeding |
| **Pig** | Meat | Efficient food production, fast breeding, high feed consumption |

Livestock rules:

- Animals require food, water, shelter, and enough enclosure space.
- Compatible adults can breed after their needs remain satisfied for a configurable period.
- Population limits prevent uncontrolled simulation growth.
- Humane harvesting and automated husbandry become optional mid-game factory systems.
- Weather, temperature, radiation, predators, and starvation can affect health and reproduction.

### Mythical Enemy Roster

#### Aerial Harassers & Skirmishers

1. **Griffin / Gryphon**
   - Heraldic lion-eagle predator.
   - Dive-bombs Crusaders, disrupts shield formations, grabs isolated targets, and attempts dangerous drop attacks.
   - Drops feathers, talons, hide, and a rare Griffin Heart used in aerial equipment.

2. **Roc / Ruc**
   - Colossal bird of prey from Middle Eastern folklore.
   - Mini-boss and environmental threat capable of carrying massive prey.
   - Wing attacks create localized dust or sandstorms, reduce visibility, and push Crusaders toward cliffs or hazards.
   - Drops Giant Pinions and a Roc Storm Core used by advanced flight and weather-control research.

#### Frontline Brutes & Heavy Hitters

3. **Manticore**
   - Persian lion-bodied predator with a humanoid face and venomous scorpion tail.
   - Fires mid-range tail spikes, attacks aggressively, and applies poison that bypasses part of heavy armor protection.
   - Drops venom glands, tail spikes, and armored hide for toxin-resistant equipment.

4. **Karkadann**
   - Massive armored horned beast from Arabic and Persian tradition.
   - Performs committed straight-line charges that trample or skewer targets.
   - Heavy frontal armor forces flanking, terrain traps, shield timing, or coordinated attacks.
   - Drops horn fragments and plated hide for high-impact armor and heavy machinery.

#### Ambushers & Spellcasters

5. **Ghouls / Ghul**
   - Fast desert and ruin-dwelling shape-shifters associated with cemeteries and the dead.
   - Burrow from sand, rubble, or ruined floors; attack from behind and swarm separated Crusaders.
   - Can feed on fallen creatures to regenerate unless interrupted.
   - Drops grave ash, corrupted bone, and rare restoration reagents.

6. **Ifrit Djinn**
   - High-tier spirit formed from smokeless fire.
   - Teleports between tactical positions, throws fireballs, and summons fire walls that separate a Crusader formation.
   - Heats heavy steel armor, creating escalating burn damage unless players cool, disengage, or use heat protection.
   - Drops an Ifrit Ember required for advanced thermal, fusion, and stellar research.

#### Epic Bosses

7. **Leviathan**
   - Biblical sea serpent and coastal/orbital-ocean boss.
   - Attacks ships and maritime platforms with crushing coils, body strikes, and boiling-water breath.
   - Encounter requires vessel repair, turret management, movement, and protection of critical ship systems.
   - Drops Leviathan Scales, a Leviathan Heart, and a unique Oceanic Relic Core.

8. **Cockatrice / Basilisk**
   - Heraldic serpent-tailed terror with petrifying gaze and corrosive attacks.
   - Players must look away, raise a shield, break line of sight, or interrupt the gaze during telegraphed phases.
   - Leaves persistent toxic and corrosive trails that reshape safe movement zones.
   - Drops a Petrified Eye, corrosive gland, and a unique Gaze Relic Core.

### Tiered Loot & Required Boss Progression

- Normal mythical enemies drop common creature materials and a small chance of specialized components.
- Elite variants drop refined organs, plated hides, magical cores, and blueprint fragments.
- Mini-bosses drop guaranteed named relic components.
- Epic bosses drop unique **Boss Relic Cores** plus the highest-tier creature materials.
- Higher-tier enemies always provide access to higher-tier loot tables; low-tier farming cannot replace boss progression.
- Selected late-game research requires proof of victory rather than research packs alone.
- The **Star Builder / Stellar Forge** and **Dyson Sphere** require multiple unique Boss Relic Cores before their final research nodes and construction stages can be completed.
- Boss relic requirements are deterministic and clearly previewed in the research UI so progression never depends on an undisclosed random drop.

### Dyson Sphere Megastructure

The player can eventually construct a **Dyson Sphere around the system’s sun**, producing an immense amount of energy for interplanetary factories and stellar engineering.

- Constructed in many orbital stages rather than as one instant recipe.
- Requires autonomous solar collectors, structural frames, heat-resistant materials, orbital logistics, and sustained construction power.
- Early stages operate as a partial solar swarm; later stages form a complete stellar power network.
- Output scales with completed coverage and the star’s luminosity.
- Energy is distributed through beam relays, orbital substations, or late-game transmission infrastructure.
- Damage, alignment failure, and interrupted logistics can reduce output without deleting completed progress.
- Final activation requires boss relic research, multi-world resources, and Architect-era technology.

### Star Builder / Stellar Forge

- A late Architect-era megastructure capable of creating or stabilizing a custom star.
- Requires relic knowledge from multiple epic bosses, immense power, exotic matter, and a completed stellar safety research chain.
- New stars must obey strict mass, luminosity, system-spacing, and resource-balance limits.
- The system is additive and cannot erase an existing inhabited star system.

### Orbital Station Building Family

The Building Hammer gains a research-locked **Orbital Station** family with a clean, modular, futuristic habitat aesthetic:

- Pressurized wall, floor, ceiling, and foundation panels.
- Curved corridor and junction modules.
- Reinforced windows and observation domes.
- Airlocks, pressure doors, maintenance hatches, and docking frames.
- Exterior armor, radiator, solar, cable, and utility attachment surfaces.
- Pieces are airtight where appropriate and integrate with life support.
- The family appears in the Hammer wheel only after **Orbital Construction** research is completed.
- The Hammer wheel shows one family group per ring with the wedge count following the family count; Tab or the mouse wheel swaps between the structural and orbital-station sets *(13.2.0-dev)*.
- Locked pages preview their research requirement without exposing unusable pieces as selectable blocks.
- All blocks, recipes, research nodes, and prefab links are authored non-destructively through the Voxel Engine Setup workflow.

---

## 4.7 Pollution, Planetary Ecology & Territorial Threats

### Pollution Simulation

Industrial activity creates pollution that spreads outward from its source and changes local threat levels.

*(Phase 1 shipped 14.66.0-dev and Phase 2 runoff foundations shipped 14.68.0-dev. Map inspection landed in 14.69.0-dev; 14.70.0-dev added live attribution and cleanup guidance; 14.71.0-dev added reversible ecology pressure; 14.73.0-dev begins exact-source threat attraction with Ghoul scouts; 17.2.0-dev adds pressure-scaled scent range, capped Ghoul packs and source bearings; **17.3.0-dev adds approach ambushes and exposed static logistics raids.** 17.18.0-dev closes the deferred core with residual-load history off the sidecar's slow climate channel plus organized waves, elite ghouls and a siege brute; 17.30.0-dev puts those readings on screen. Historical attribution, orbital debris, bespoke creature ecology, flying attackers and a bespoke siege species remain later phases.)*

#### Pollution Sources

- Solid-fuel generators, combustion engines, furnaces, refineries, chemical plants, mining machines, waste overflow, damaged reactors, rockets, and heavy vehicles emit different pollution types.
- Emission is measured per simulation tick and accumulated into local world cells or chunks.
- Each source exposes current output, lifetime output, filtration, and operating-state contributions.
- Existing machine balance values remain independent; pollution is an additional data-driven stat.

#### Spread, Persistence & Cleanup

- Wind carries airborne pollution downwind and storms can spread or temporarily dilute it.
- ~~Water and soil retain sparse runoff contamination longer than open air.~~ *(14.68.0-dev)*
- Forests, filters, scrubbers, sealed processing, cleaner fuel, and advanced Crusader technology reduce pollution.
- Dormant regions simulate pollution at a reduced tick rate.
- ~~Pollution map hover inspection reports local air, soil and water intensity with SI cell mass.~~ *(14.69.0-dev)*
- ~~Live nearby-source rankings, warning cards and next-band forecasts.~~ *(14.70.0-dev)* ~~Source direction on the logistics map.~~ *(17.2.0-dev)* Historical attribution remains open.

#### Enemy Attraction

- Pollution creates an industrial scent/energy signature that hostile creatures can track back to the exact source area.
- Low pollution attracts scouts such as isolated Ghouls, scavengers, or curious predators. ~~Isolated Ghoul scouts.~~ *(14.73.0-dev)* Scavengers and other curious predators remain open.
- Moderate pollution creates packs, ambushes, and repeated attacks on exposed logistics. ~~Capped Ghoul packs.~~ *(17.2.0-dev)* ~~Approach ambushes and exposed static belt/pipe raids.~~ *(17.3.0-dev)*
- High pollution creates organized waves, elite mutations, flying attackers, and planet-specific siege creatures. ~~Organized waves and elite mutations.~~ *(17.18.0-dev; `PollutionThreat.ResolveTier` gates them on recruitment heat, outlet pressure and residual climate history, with a siege brute that walks past the player to dismantle machines.)* Flying attackers and a bespoke siege species remain open.
- Extreme pollution can awaken regional bosses or provoke territorial factions.
- ~~Active static emitters attract host-authoritative Ghoul scouts that attack the source until it stops emitting.~~ *(14.73.0-dev)*
- ~~More pollution increases capped hostile count and spawn frequency; cleanup reverses both pressure multipliers.~~ *(14.71.0-dev)* ~~Detection distance escalates with source-cell pressure, up to twice the authored attraction radius.~~ *(17.2.0-dev)* ~~Enemy tiers, organized waves and siege tracking.~~ *(17.18.0-dev)* Tier thresholds and cooldowns still await live-play tuning.
- ~~Both readings the tiers are built from are visible in play.~~ *(17.30.0-dev)* A `DISTRICT PRESSURE` card inside every emitting machine's emissions foldout shows the outlet's pressure and residual history over two segmented bars, the rung those have earned, and what the next rung still needs; the logistics map shows the same reading as an `INDUSTRIAL PRESSURE` section and raises one `ENVIRONMENT ALERTS` entry at the organized-wave and siege rungs. `IndustrialPressureReadout` (`Scripts/Environment/Pollution/IndustrialPressureReadout.cs`) is the single translation both surfaces use, sampled through the same `PollutionThreat.ResolveTier` the spawner calls - no setup step, no authored asset.
- ~~Destroying or filtering the source gradually lowers future pressure without deleting enemies already alive.~~ *(14.71.0-dev)*

### Planet-Specific Hostile & Passive Ecology

The first shared body-theme ecology catalogue shipped in 14.71.0-dev: conventional livestock now obeys atmosphere, oxygen, temperature and pollution suitability, while living flora and hostile pressure use the same local reading. ~~Theme-resolved `EcologyProfile` assets configure native abundance, pollution response, livestock suitability and Ghoul habitat.~~ *(14.74.0-dev; `EcologyProfile` and `EcologyPressure`, authored by centralized planet ecology setup.)* Bespoke creatures, predators, elites, bosses, resistances, loot and species-specific spawn rules remain open.

| Planet Theme | Passive Life | Standard Threats | Elites / Bosses |
|--------------|--------------|------------------|-----------------|
| **Temperate Home World** | Cows, sheep, pigs, deer-like grazers, small heraldic birds | Ghouls formed from fallen Crusaders, Griffins, Manticores | Griffin Matriarch, Elder Manticore |
| **Barren Moon** | Vacuum-adapted crystal mites, timid regolith burrowers | Dust Wraiths, Lunar Ghouls, armored alien stalkers | Pale Roc, Crater Devourer |
| **Ice Moon** | Aurora wisps, woolly ice grazers, shell-backed snow crawlers | Frost Wyverns, Ice Burrowers, frozen dead Crusaders | Frost Basilisk, Aurora Queen |
| **Volcanic World** | Heat-feeding ember beetles, basalt shellbacks | Ifrit Djinn, Magma Manticores, ash ghouls | Ifrit Sultan, Obsidian Karkadann |
| **Acid-Rain World** | Acid-shelled grazers, glass-wing insects, corrosion-resistant marsh walkers | Corrosive Drakes, Mire Ghouls, Acid Spitters, plated alien hunters | Corrosion Sovereign, Caustic Hydra |
| **Ocean / Coastal World** | Reef grazers, luminous shoals, gentle shell leviathans | Drowned Crusaders, siren predators, armored reef hunters | Leviathan, Abyssal Broodmother |
| **Gas-Giant Atmosphere** | Storm rays, balloon grazers, luminous cloud shoals | Ion Djinn, lightning hunters, aerial parasites | Tempest Roc, Sky Leviathan |
| **Asteroid Belt** | Ore-eating crystal mites, harmless void floaters | Void Ghouls, mining parasites, Rogue Space Crusader patrols | Rogue Crusader Grandmaster, Asteroid Maw |
| **Dead Core / Anomaly** | Rare anomaly wisps and non-hostile echo creatures | Dead Priests, fallen stellar Crusaders, reality-warped aliens | Hollow Pontiff, Relic Warden |

### Fallen Crusaders, Dead Priests & Ghouls

- Crusaders who die in heavily corrupted, polluted, irradiated, or relic-saturated regions may return as armored Ghouls.
- Dead Priests retain fragments of ritual knowledge and use corrupted support abilities, fear effects, false healing zones, and relic curses.
- Fallen Crusaders retain recognizable armor silhouettes, broken heraldry, shields, and damaged weapons.
- Higher-ranking fallen enemies drop Order insignia, corrupted relics, journals, and restoration research materials.
- Their presence connects the Crusader Order’s history directly to ruins and late-game corruption.

### Rogue Space Crusaders

- Rogue Crusader Orders control marked orbital territories, abandoned stations, asteroid claims, and forbidden relic sites.
- Patrol ships issue a warning when the player approaches a territorial boundary.
- Remaining too close, entering with weapons active, mining claimed resources, or ignoring warnings escalates hostility.
- Rogue ships pursue, flank, disable engines, board vessels, demand cargo, and retreat for reinforcements when damaged.
- Reputation, heraldry, treaties, tribute, and recovered Order records can create alternatives to combat.
- Pollution, reactor signatures, weapon discharge, and high-energy cargo increase the range at which rogue patrols detect a player ship.
- Named rogue commanders function as space bosses and award navigation keys, station blueprints, Crusader relics, and high-tier ship components.

### Planetary Boss Rules

- Every major planet theme receives at least one signature boss adapted to its gravity, weather, atmosphere, terrain, and dominant hazard.
- Harsh worlds produce stronger baseline creatures because local life has evolved or mutated to survive acid rain, vacuum, extreme cold, radiation, pressure, or volcanic heat.
- Planetary hazards remain active during boss encounters and are part of the mechanics rather than background decoration.
- Boss loot tier scales with planet danger and progression era.
- Boss Relic Cores remain guaranteed on first kill and feed the late-game research gates documented in Section 4.6.

---

## 4.8 Automated Defense, Route Planning & Jump Travel

### Base Defense Turret Network

Crusader factories require automated defenses that integrate with production and logistics rather than relying on manually spawned ammunition.

| Defense | Battlefield Role | Ammunition / Supply |
|---------|------------------|---------------------|
| **Light Gun Turret** | Fast tracking against Ghouls, wildlife, and light infantry | Box magazines and standard cartridges |
| **Heavy Ballistic Turret** | Armored creatures, vehicles, and medium flyers | Armor-piercing belts and high-caliber magazines |
| **Flamethrower Turret** | Close-range swarms, burrowers, and area denial | Pumped liquid fuel or pressurized flame canisters |
| **Mortar Turret** | Indirect fire over walls and terrain | Explosive, smoke, illumination, and specialized mortar shells |
| **Giant Shell Turret** | Bosses, siege creatures, capital targets, and fortified positions | Factory-built heavy shells delivered individually |
| **Anti-Air Turret** | Griffins, Rocs, drones, missiles, and atmospheric attackers | Proximity, fragmentation, guided, or planet-specific anti-air rounds |
| **Energy / Relic Turret** | Hazard-resistant elites and late-game threats | Charged cells, exotic capacitors, or researched relic ammunition |

#### Automated Ammunition Production

- Ammunition chains include casings, propellant, projectile cores, primers, magazines, shells, fuel, guidance components, and optional special payloads.
- Assemblers, chemical plants, foundries, and explosives facilities produce ammunition continuously.
- Provider chests, requester chests, belts, chutes, item pipes, drones, and vehicle docks replenish turret buffers automatically (Provider chest auto-resupply for `MinStock` shipped *(18.46.0)*; drone/vehicle turret supply remains open).
- Turrets expose minimum stock *(18.46.0)*, reserve stock, accepted ammo, priority, target class, firing arc, and conserve-ammo settings.
- ~~Empty turrets publish logistics requests and clear warnings on the top-left HUD *(18.46.0)*~~ (production statistics UI integration remains open).
- Damaged or disconnected supply lines create visible defensive weak points.

#### Planet-Specific Ammunition

- Cryogenic rounds slow heat-adapted volcanic creatures.
- Corrosion-sealed ammunition survives acid-rain worlds.
- Vacuum-rated propellant operates reliably on moons and asteroids.
- Incendiary and radiant rounds are effective against Ghouls and corrupted Crusaders.
- High-pressure naval shells are designed for Leviathan and deep-ocean encounters.
- Petrification-resistant mirror or flash ammunition can interrupt Basilisk-class gaze mechanics.
- Specialized ammunition requires research and local resources but never invalidates standard ammunition entirely.

### Engine Works — Custom Engine Builder Block

*Status:* Vertical slice 1 *(18.47.0)* and interactive 3D studio / procedural engine bay *(18.48.0)* shipped in `GridEngineWorks`, `EngineWorksMeshBuilder`, and `EngineWorksStudioView` (two-column workbench, 7 procedural engine layouts, animation, exploded view, thermal/refusal tinting, matching placed visuals, layout-snapped cylinders, `InvariantCulture` formatting, `CombustionAirRules`, `LiquidType` fuels, `ContentMass`, `IHeatSourceBlock`/`ThermalService`, and save/load). Itemised build costs *(18.49.0)*, fuel pipe consumption *(18.49.0)* and the cooling loop *(19.0.5: `TryGetCoolantLiquid` / `CoolantConsumptionLps` / `ApplyCoolingState`, `Water` vs `Marine Engine Coolant`, derate and thermal trip)* are shipped. Artefact tiers, reduction-gearing / output-direction dials and shaft-drivetrain outputs into wheels, belts and generators remain open.

A machine that builds the engine the player specified instead of the engine a recipe offers. The
interesting part is not the UI: it is that every choice the player makes has to survive contact with
the same heat, air, fuel and mass rules the rest of the game already enforces.

1. **The parameters, and what each one really changes**
   - **Configuration** — inline, V, W, radial, boxer, opposed, turbine. Configuration is a geometry
     choice with consequences: V and W banks give more cylinders in a shorter block (more power per
     metre, wider, harder to cool on one side); radial is compact and heavy at the front; boxer is
     low and flat, which is what a hull ring actually wants; turbine is a different law entirely —
     continuous heat, no idling, and it eats air.
   - **Cylinder count** — the boring-looking dial that is the main power control, with diminishing
     returns past the point where the block can breathe.
   - **Bore and stroke** — square, overbore, oversquare. Overbore revs and makes power up high and
     drinks air; oversquare makes torque at low revs, which is what a loaded hauler wants and what a
     planing hull does not care about.
   - **Displacement** — the product of the above, shown as a number the player can see and compare,
     and the thing the intake has to feed.
   - **Intake volume (L)** — how much air the engine can drink per cycle. This is the knob that ties
     the engine to the atmosphere work: an engine built to breathe hard needs either a big pipe run
     or a lot of room, and `CombustionAirRules` then decides what it actually gets.
   - **Fuel** — gasoline, kerosene, diesel, marine gas oil, heavy fuel oil, LPG, hydrogen. The fuel
     list is deliberately the fractionation output list, so the column and the engine shop are one
     decision, not two.
   - **Compression ratio** — the risk dial: more output, more heat, and a hard ceiling set by the
     fuel's octane. Diesel at a gasoline ratio is fine; gasoline at a diesel ratio is a hole in the
     piston crown.
   - **Cooling** — air, raw water loop, or closed loop with coolant. Air is free and cannot cope with
     a big engine; water cools superbly and needs a line and an outlet; closed loop needs
     `MarineEngineCoolant` and a radiator that can dump the heat it collects.
   - **Reduction gearing and output direction** — where the power goes and how fast the shaft turns;
     also what lets a built engine drive a thruster, a wheel, a belt or a generator.
   - **Governor and idle target** — the player's answer to "how much does it burn doing nothing",
     which is the same number the route book bills as standing load.
   - **Tune intent** — economy / balanced / performance / continuous-duty, which biases the balance
     sheet and the wear rate without overriding the physical choices.

2. **The balance sheet (this is the machine's actual output)**
   - Before anything is built, the block shows what the specification means: power and torque across
     the rev band, specific fuel consumption, air demand at full throttle, heat rejection at full
     throttle, mass, size in cells, wear rate, and the tolerance it will be held to.
   - A spec that cannot work is refused with the reason named — starved of air, overheating at this
     compression with this fuel, no coolant path, intake bigger than the block's own volume, more
     power than the chosen gearing can carry — and every refusal points at the dial to turn.
   - A built engine is a real `GridBlock` afterwards: it heats itself and its neighbours, it reports
     waste heat into the room, it can be piped, gutted and rebuilt. Nothing about it is a stat sheet
     pretending to be a machine.

3. **Progression by parts, and by artefacts at the top**
   - Craft cost is a function of the specification, not a flat recipe: block, crank, camshafts or
     turbine discs, heads, liners, bearings, injection, the cooling loop and the control parts, each
     counted by how much of it this engine needs. Bigger and better means more items, and the item
     list is what makes a home-built engine feel like an engine.
   - Past the large end, the design requires **artefacts**: recovered exotic bearings, a relic
     turbine disc, a crucible part from a ruin or a boss. Not a gate for its own sake — it is the
     game's way of saying the very best crankshaft is a thing you find, then learn to copy.
   - Research gates the *dials*, not the machine: an early shop lets a player build a small inline
     four on gasoline with air cooling, and V banks, turbine geometry, high compression and closed
     loops unlock as the tech tree opens. A player who finds the parts before the theory can still
     build a crude version of it.
   - Reuse beats rebuild: an existing engine can be stripped for parts, and a stripped engine's
     blocks are worth most of what they cost. A player editing their own design should never feel
     taxed for thinking.

4. **Settled for the first round**
   - First round is the **reciprocating family plus a design template library**: inline, V, W, radial
     and boxer with cylinders, bore and stroke, intake, compression, cooling, gearing and governor, and
     a library that saves, names and hands over a design. The turbine branch waits for its own round —
     it wants its own air and heat behaviour, not a borrowed one.
   - A design is **both an item and save data**: the item is how a colony or a trader gives you one,
     the save data is how your shop remembers the seven versions you tried. A design that only lives in
     the shop would not survive being interesting.

5. **Still open**
   - Whether a built engine can be reverse-engineered back into a design (recommended: yes, slowly —
     that is the reason to go looking at wrecks).
   - Whether the turbine branch shares the heat and fuel plumbing with reciprocating engines or gets
     its own rules — it must share the *heat* rules at minimum, or it becomes a free cheat on cooling.
   - How loud this is in the world: an engine shop is a place a base is built around, and the
     artefact ceiling may need a second source to keep it from being a single-ruin dependency.

### Grid Inspector Overlay (Heat · Damage · Centre of Mass)

*(shipped in 9.37.0-dev — `Scripts/UI/GridInspectorHud.cs`: the tint pass, the hotkey ring, the
worst-block marker and the centre-of-mass ball/thrust-line markers; `GameSettings.GridInspector`
action; Setup Step 68 authors the three research nodes. Unity validation of the pass budget on
dense hulls and of the 24-block degrade readout on very large ships is still open.)*

A single togglable world overlay that lets the player read the three things they currently have to
open a panel for, right on the blocks they are looking at. It is a viewing mode, not a new HUD: it
changes what the existing block visuals mean, never what the ship does.

1. **Three modes, one hotkey cycle**
   - `HEAT`: every block tinted by how far it sits through its own heat tolerance, using the existing
     per-family tolerance data rather than a second scale. The worst plate on screen gets a marker so
     the eye lands on the problem, not on the pretty part.
   - `DAMAGE`: block integrity as a ramp from intact to lost, with the fraction of the block's own
     `maxHP` as the only input. Reads correctly on a shielded hull plate and on a glass panel.
   - `CENTRE OF MASS`: a ball at the grid's mass centre, sized by total mass and coloured by how far
     the centre sits from the thrust line. This is the view that makes ship design teachable: the
     player sees why the stern swings out when the drive is off-axis.
   - The hotkey cycles off → heat → damage → centre of mass, and is **rebindable in Settings**
     alongside the existing bindings. Each mode is also selectable from the overlay itself.

2. **Rendering rules (zero bloat)**
   - One shared overlay pass per mode, driven by per-block material property data; no per-block
     GameObjects, no per-frame allocation, no new scene objects while the overlay is off.
   - Blocks keep their own damage decals underneath: the overlay tints, it does not replace
     `BlockDamageVisual` — the two are meant to read as one picture.
   - Cost of a frame in overlay mode must be within the existing block-render budget; if it is not,
     the mode degrades to the 24 nearest blocks rather than dropping frames.

3. **Progression gate**
   - The overlay is a research unlock, not a settings toggle. The three modes are unlocked in
     sequence by their own nodes so the reader tier follows the machinery tier: damage first
     (structural awareness), heat second (engine-room awareness), centre of mass last (ship design).
   - An attempt to use the hotkey with nothing researched says why, in one line, and does nothing else.

4. **Settled**
   - One feature per round, each with its own version, changelog and setup step. Order, as decided
     with the shuttle design: **waymarks + connector + auto-run first** (the next round after
     9.34.0-dev), then the inspector overlay, then the petroleum chain, then asphalt, then the
     Engine Works. The shuttle round goes first on purpose: it makes the route book *used* rather than
     merely readable, and the petroleum fractions land into a fuel system that already has somewhere
     to be spent.
   - The overlay draws on **any** grid, on wreckage and on base blocks — the interesting use is
     inspecting something the player is not standing in.
   - Three research nodes, one per mode, in the order damage, then heat, then centre of mass.

5. **Still open**
   - ~~Whether the centre-of-mass ball is drawn for an unboarded grid, and whether the thrust line is
     drawn beside it. It should be: the gap between the two is the whole point of the mode.~~ *(Settled
     in 9.37.0-dev: both are drawn — the ball rides the grid's solved mass centre for any grid, and
     the weighted thrust line is drawn beside it, because the gap between the two is the whole point
     of the mode.)*

### Grid Route Recorder & Energy Calculator

Grid ships can record, calculate, validate, and automate repeatable routes.

*(Route recording and pricing shipped in 9.34.0-dev; the first route loop shipped in 9.35.0-dev.
**18.20.0 completes the automation loop:** throttled non-alloc obstacle probes, port-aligned braking
approaches, and bounded load/unload at docked stops through the registered logistics and grid-item
stores. No new setup step or save schema is required.)*

### Grid Waymarks, Named Connectors & the Auto-Run Shuttle Loop

*(Waymarks, connectors and the base loop shipped in 9.35.0-dev. **Ship-route automation completed in
18.20.0** in `GridRouteAutopilot`, `GridRouteUI`, `GridConnectorBlock` and `LogisticsNetwork`; no
scene, prefab or setup changes are required.)*

A ship should be able to be *told a job* rather than flown: mark the two ends, name the place it
refuels, tell it how full to come back, and let it run the trip until the numbers say stop. This is
the round that turns the route book from a readout into a schedule — and it is the round that finally
spends the thing the route book was built to hold.

1. **A destination is a waymark, not only a celestial body**
   - The book's points are today either a cosmic position or a pin to a body. A shuttle needs a third
     kind: a **named waymark** — a connector, a base block, a beacon, or a point the player pinned and
     called "the smelter". A waymark is a label, a position, and (when the thing it names sits on a
     world) the body it rides, so a waymark over a moon is still over that moon at 21:00.
   - A waymark on a *moving grid* (a shuttle's own connector, a tanker) is not frozen: it tracks the
     source block while that source exists, and freezes to its last position with a stated reason when
     the source is destroyed. Frozen is correct; a crashed lookup is not.
   - Waymarks are nameable, searchable and distance-sorted. The destination picker reads the same list
     the player maintains, so "fly to the connector" and "fly to Europa" are one interaction.

2. **The connector block: what a ship and a place swap while the ship is there**
   - A new block in the grid family, Large and Small, built on what already exists rather than beside
     it: the item flow of `GridDockingPort` (buffer container, `IItemPortHost`), the typed dynamic port
     model of the variable ports, and the `PortService` vocabulary already carried by engines — so a
     connector's flanges read as the same plumbing a player learned on a maritime engine.
   - Transfers: electric (charge toward the ship's target state of charge), hydrogen, liquid fuels
     including the petroleum fractions, water/coolant, and items.
   - **Honest engineering flag:** the grid has *no* cross-grid transfer today for power, liquid or gas
     — a docked pair is a `FixedJoint` plus item buffers only. This round must introduce that one
     shared bridge, deliberately, and every other service hangs off it. Anything else is a special case
     invented inside the shuttle.
   - A large connector offers the magnetic lock of a docking port: a locked shuttle transfers fast and
     cannot drift. A small connector is a soft capture inside a marked radius: slower, forgiving, and
     enough for a deckhouse. A loop is allowed to require the lock for high rates, and must say so on
     the panel rather than transfer at half speed and let the player guess why.
   - Rate is a function of the *supplying side* — production, buffer state, and how many things are
     drawing at once — never a hard ceiling invented in a config file: the presence-not-throughput rule
     already established for ventilation applies here too. A base that can only just feed itself makes a
     slow shuttle, and that is a scheduling problem worth having.
   - **Targets are per service and live on the ship's side of the transaction** (the ship owns the tank
     being filled): state of charge, fuel litres, hydrogen, cargo fill. That is what makes the loop
     leave: the ship departs because *its* number was met, not because the station got around to it.
   - The connector has a name the player types, and that name is what the waymark is. Two players'
     "SMELTER FEED" and "SMELTER RETURN" are two waymarks; the naming is the feature, not decoration.

3. **The loop, and what "until it runs out" means**
   - A loop is: outbound waymark, optional service stop at a named connector, return waymark, optional
     service stop, repeat. Modes: continuous round trip, one way and park, or a fixed number of runs.
   - Stop conditions the player can arm, any one of them enough: reserve low, cargo full or empty, hull
     or block damage past a threshold, a leg that has become unsafe, or someone boarding the ship.
   - `UNTIL IT RUNS OUT` is offered as an explicit, armed, confirm-once mode. It means exactly what it
     says: no reserve, the ship flies until the arithmetic refuses, and then it stops where it is and
     says why. Nobody should discover this mode by accident, and nobody should be denied it either.
   - The reservation rule is what keeps the ordinary mode from being a rescue mission: every planned leg
     reserves enough to finish the leg **and** reach a safe state afterwards (the reserve margin already
     defined in `RouteRules`). When a trip is no longer possible at current mass and stored energy, the
     shuttle completes the leg it is on, returns to the last safe waymark, and reports the reason — it
     does not strand itself in the middle of a system to prove a schedule.

4. **Autonomy, honestly scoped**
   - `GridEntity` already writes an autonomous channel: `UpdateThrust()` returns early when nobody is
     at the controls and runs `ApplyAutonomousDampenerThrust()` instead. That is the shape to extend —
     a real command channel (steer, throttle limited to the route's planned speed, brake, hold, stop at
     the waymark) — **not** a fake pilot seated in the cockpit. Faking a pilot would give an unmanned
     shuttle the pilot's camera, seat and input privileges for free, and it would be the wrong seam.
   - The autopilot holds its planned speed profile, brakes against live thrust and mass, stops at waymarks,
     yields to manual thrust, probes ahead with a throttled non-alloc sphere cast, and aligns a fitted
     docking port during the final approach. These route-loop capabilities shipped in 18.20.0.
   - Route-stop cargo uses one player-configured OFF/LOAD/UNLOAD intent per loop end and registered ship
     stores plus nearby Provider/Buffer chests through `LogisticsNetwork`; transfers stay bounded by the
     serving Grid Connector or Drone Port rate and require a docked ship. *(18.37.0)*
   - Remaining autonomy exclusions are atmospheric flight and dynamic rerouting around strategic hazards.
     The current obstacle response is local deflection, not a route replanner.
   - Autonomy is granted by the recorder block: a grid flies a loop only if it can cost one. That keeps
     the cost function and the flight controller arguing with the same numbers, which is the entire
     point of having built the book first.

5. **Persistence & the panel**
   - **Shipped as something smaller than the design asked for:** there is no `waymarks` list and no new
     registry key. A waymark's label lives on the block that answers to it (`blockName`, already
     persisted), and the live list is built by scanning sources — so a destroyed pad loses its waymark
     by ceasing to exist rather than leaving a record nobody cleans up. Additive keys that did ship:
     `SavedGrid.loops` (ends, mode, targets, armed stops, plus 18.37.0 per-end cargo intent)
     and `SavedWaypoint.waymarkName`. A loop that was flying resumes **paused** at the same leg, never
     teleported and never restarted mid-leg.
   - Right-clicking a connector opens it as a waymark: name, per-service flow, targets, which ships are
     scheduled to visit, and what is currently preventing a transfer.
   - Setup authors connector prefabs, items and recipes (Large and Small) linked to the Grid Utilities
     node; the *loop* is gated behind its own research node after Grid Utilities — a shuttle is a
     machine, and a machine should be earned. Naming is not gated: a label is not a technology.

6. **Settled for the first round**
   - Route automation's first playable loop shipped in 18.20.0; map visibility for named loop endpoints and live legs shipped in 18.21.0.
   - **Arrival is by block size, and the difference is real:** the large connector is a magnetic lock
     (the docking port's capture and `FixedJoint`) with the full rate, and a shuttle that misses the
     approach cone holds off and tries again rather than transferring at half speed. The small connector
     is a soft capture inside a marked radius — forgiving, slower, and enough for a deckhouse. A loop
     that needs the rate needs the lock, and the panel states that requirement in one line instead of
     leaving it to be inferred from a trickle.
   - **One transfer at a time, and the queue is visible.** The connector serialises visitors: each
     scheduled ship sees its place, the connector shows the line, and the head of the queue is the only
     one drawing. A player who wants a hauler to wait for a passenger run gets that by watching the
     queue and moving it, not by a priority field nobody reads.
   - Because the queue is the throughput limit, the queue is also the honest place to put the
     reservation check: a ship entering the queue re-prices its remaining legs, and if the wait has made
     the trip unaffordable it leaves the queue and says so rather than sitting at the connector
     indefinitely.

7. **Shipped in 18.21.0**
   - ~~Star-map waymark and active-loop visibility, with a bounded marker budget.~~ *(`OrbitalMapScreen`: live named endpoints and shuttle legs, capped at 16 loops and filtered by map-device and satellite-relay coverage (18.35.1).)*

8. **Settled after the first round — the pad that is not on a grid** *(shipped in 9.36.0-dev, Step 67)*
   - 9.35.0-dev could only refuel between two grids, which left the ordinary case unserved: a base on the
     ground is `PowerNetwork` + `FluidNetwork` + `GasNetwork` and no `GridEntity` anywhere near them. So
     the **static refuel pad** exists: a world-placed block in the quarry's family (BlockItem +
     placedPrefab + `PlacedBlock`), deliberately *not* a `TieredBlockDefinition`, because a pad is a
     machine you place and not a deck you upgrade tier by tier.
   - **A pad is a consumer, not a conduit.** It registers as a `PowerConsumer` whose `wattsPerSecond` is
     the demand it is actually serving — 0 W idle, rated while pumping — and the base network's own
     all-or-nothing `IsPowered` answer gates the flow. A base that cannot sustain the load refuses and
     logs it; it does not trickle-charge a ship on watts that do not exist.
   - **Supply is graph membership, never proximity:** the pad carries a `WaterTank` node so the base's
     pumps fill it through the fluid run, a `GasTank` with the collider that makes it a gas endpoint, and a
     drum behind `PortConfig` faces for item pipes plus the `IItemConsumer`/`IItemProvider` pair for belts,
     chutes and funnels. A block standing next to a pipe is not connected to it, and a pad that behaved that
     way would be a pad that ignores the cable the player just ran to it.
   - **One seam, two bodies:** `IRefuelPad` is what the loop drives, so a schedule can point at a station
     connector or at a strip of concrete. The queue, the waymark face and the visitor rules are shared;
     the pumping is not, because the two supplies are genuinely different problems.
   - **Ground rigs are free:** a car or lorry here is a grid with wheels, so it takes the same service —
     and a rig with no fuel tank asks for no fuel rather than hanging at the hose forever.
   - **Still intentionally open on the static pad:** it never pumps back into a world run (the base drives
     its graphs, the pad only empties what it was given) and has no direct ship-cargo broker. Ship route
     load/unload is instead handled at named grid-connector stops in 18.20.0; static-pad visits are refused
     when cargo operations are armed.

1. **Manual Route Calculation**
   - Select `Calculate Route To` and choose a discovered planet, moon, station, base, asteroid field, or waypoint.
   - The system reports total distance, estimated travel time, gravity wells, atmosphere segments, required thrust, expected power/fuel use, and reserve margin.
   - Calculation uses current ship mass, cargo contents, batteries, fuel, hydrogen, reactor output, engine efficiency, damage state, and selected speed profile.
   - Clear warnings explain whether the current ship can complete the route and what resource is missing.

2. **Recorded Routes**
   - A piloted journey can be recorded as waypoints, approach vectors, safe altitudes, docking actions, and speed limits.
   - Recorded paths can connect planets, stations, mining sites, and cargo docks.
   - Routes are editable, reversible, nameable, and visible on the star map. *(editable, reversible and
     nameable shipped in 9.34.0-dev; active loop and waymark visibility shipped in 18.21.0)*

3. **Grid Autopilot** *(initial waymark loop shipped 9.35.0-dev; terrain avoidance, final-port alignment,
   and bounded docked cargo load/unload completed in 18.20.0. Atmospheric flight and strategic hazard
   rerouting remain open.)*
   - ~~Per-stop cargo direction for Grid Connector and Drone Port vehicle handoff.~~ *(18.37.0 - each loop end has one OFF/LOAD/UNLOAD intent.)*
   - Enabling Autopilot lets a grid follow a validated route, manage cruise thrust, reserve braking power, avoid terrain, and perform configured docking approaches.
   - Autopilot pauses and alerts the player if mass, damage, power, fuel, territory, weather, or route obstruction makes the plan unsafe.
   - Cargo schedules can trigger loading, unloading, charging, refueling, and return journeys.
   - Rogue Crusader territory and hostile encounters can cause avoidance, retreat, escort requests, or player intervention.

### Crude Fractionation, Product Use & Flare Disposal

*(shipped in 9.38.0-dev, first part — `Scripts/Crafting/DistillationPlant.cs`: the dedicated plant
machine, one feed tank + six typed product tanks + `PlantFluidStore`; `Scripts/Crafting/OilRefinery.cs`
walked back to its legacy machine and both refineries lost the retired fuel chain (refined oil / heavy
fuel oil / marine gas oil); `Scripts/Items/LiquidType.cs`: LPG/Naphtha/Kerosene/Diesel/Gasoline
appended with densities and gauge colours; Setup Step 69 (`PetroleumColumnSetup.cs`) authors the
plant-hall model with an analog dial above every outlet and inlet, the Atmospheric Cut, the Refined Oil
re-run and the naphtha plastic recipe, the block item and the Atmospheric Distillation research gate.
Still open within this design: freezing points, per-world crude assay recipes, and where Refined Oil is
produced from now on. Tier-matched engine fuel preferences, routed off-gas, and stationary flare
consumption/readouts shipped in 18.19.0-dev.)*

Crude oil stops being one number and becomes a column of products. The point is not realism for its
own sake: it is that a player who wants the light end must also carry the heavy end, and the heavy
end is worth something too.

1. **The distillation plant (a dedicated new machine — decided by the 9.38 playtest)**
   - The **Distillation Plant** is a new wide plant-hall block, deliberately NOT the Oil Refinery: the
     refineries keep their plastics work (and no longer make refined oil, HFO or MGO) and crude
     conversion happens only here. The plant carries one feed tank plus **one tank per product**
     (six output tanks, each typed, each readable by a pipe run) and reads like a real plant — the six
     outlets run in a row along the deck front, the crude and refined inlets stand on the left end,
     and every outlet and inlet has an **analog dial above it**, rimmed and hub-capped in that
     liquid's colour, its needle sweeping with the tank it reads. The recipe shape already supports
     multiple `fluidOutputs`.
   - One batch of crude yields the realistic ladder, per 100 L of crude, and the fractions add up to
     the input with a small gas loss to the flare line:

     | Fraction | Per 100 L crude | LiquidType | What it is for |
     |---|---|---|---|
     | LPG | 2 L | `LPG` | cooking and heating, canister fill, chemical plant feedstock |
     | Naphtha | 8 L | `Naphtha` | plastics and solvents — the chemical plant's preferred feed |
     | Kerosene | 12 L | `Kerosene` | jet and turbine fuel, lamps, the small-engine band |
     | Diesel | 26 L | `Diesel` | land vehicles, gensets, pumps, mid maritime engines |
     | Gasoline | 18 L | `Gasoline` | fast, light, dangerous: small craft and personal engines |
     | Heavy fuel oil | 32 L | `HeavyFuelOil` (exists) | big maritime engines, boilers, the flare stack's best feed |
     | Off-gas | 2 units | `ExhaustGas` | Routed to a gas tank, buffered at the column, or burned by a flare |

   - Each fraction gets its own `LiquidType`, its own density, its own burn value and its own freezing
     point, so the number on the tank gauge means something. Density and burn value drive mass,
     pipe flow and engine output; a cold planet makes waxing a real problem.
   - The column is not "one recipe": fractions shift with the recipe the player picks (a light-sweet
     crude behaves differently from a heavy one), so oil sites are worth surveying. `OilSiteSampler`
     is where the assay comes from — a world that produces mostly heavies is a refining world, not a
     junk world.

2. **Products have to be spent, or the column is a pipe with extra steps**
   - Every fraction is a crafting ingredient somewhere it is genuinely better than anything else:
     kerosene in lamps and turbines, naphtha in plastics and solvents, gasoline in fast light
     engines, LPG in canisters and heating, diesel in land logistics, heavy oil in bunkers and
     boilers. Asphalt (below) is the sink for what nobody wants.
   - *(18.19.0-dev)* Maritime engines keep their existing per-engine `liquidFuel` field and apply a
     tier-matched grade profile: off-grade liquid fuel remains usable with reduced torque, increased
     fuel use, and increased heat. The live grade match is shown in the engine panel and inspection HUD.
   - Recipes that consumed `RefinedOil` keep working through a conversion step, so an old base does
     not wake up broken; the new fractions are simply better, and progression gets a little slower on
     purpose — that is the point of the change.

3. **Flare stack (disposal, with a reward for piping it properly)**
   - *(18.19.0-dev)* Crude-derived off-gas (2 units per 100 L crude) routes as `ExhaustGas` to
     compatible gas tanks through `GasNetwork`, or accumulates in the plant's saved buffer until a
     connected line or nearby stationary flare can consume it. A full buffer pauses further batches.
   - A flare is *not* free disposal: it consumes oxygen from the room it stands in and it dumps its
     heat into the compartment it is mounted through, exactly like every other `IHeatSourceBlock`.
     A flare inside a sealed base is a mistake, and the panels say so.
   - A **waste-heat recovery** attachment converts the burn into power at a poor-but-honest efficiency,
     which is the whole reason a player builds a flare next to a boiler house instead of on a cliff.
   - Sizing: a small vent-flare for a deckhouse and a full tower for a refinery. A flare that is fed
     more than it can burn back-pressures the line, and the line then refuses the feed — the same
     discipline the ventilation ladder already teaches.
   - Balance rule of record, settled in the 9.32.0-dev / 9.33.0-dev ventilation rounds — do not
     re-open it here: **per-service port caps are Oxygen 1, Exhaust 2 on Medium/Giant.** A flare is
     an Exhaust-port service, so two flares (or a flare and the ship's other exhaust service) still
     share that cap like every other vent service.
   - Burning it is one choice of three for the light end: flare it, burn it in a genset, or sell it.
     Only the flare destroys it outright, so it is the last resort and reads like one.
   - **A flare fouls its neighbourhood**: it lifts the local pollution signature as well as the room
     heat, so a stack beside a farm, a colony wall or a hunting ground has a consequence the world
     reacts to and not only a thermodynamic one. The waste-heat recovery attachment burns cleaner and
     hotter — it trades pollution for power, and both prices are shown on the panel.

4. **Open**
   - Whether fractions are stored in dedicated tank blocks per type or in one selectable tank that
     reports its contents. Default: one tank, typed at placement, like the gas tanks.
   - Whether gasoline is worth its power despite a real explosion risk. Default: yes, and a hot
     spill of it becomes a hazard the fire system can already handle.

### Asphalt Roads

> **Status (9.43.0-dev):** surface in two cell sizes (1 m patch + 4 m carriageway) **plus a cobble
> Stone Pathway**, a **point-to-point planner** with width control, a live ghost, whole-line refusal
> and section removal, per-run area-weighted wear with visible cracking, movement/traction bonuses,
> slope-based grade pricing and area-priced repair are shipped — `Scripts/Building/AsphaltRoad.cs`,
> `RoadRun.cs`, `AsphaltRoadMesh.cs`, `RoadPaver.cs`, `Scripts/Environment/RoadSurfaceUtility.cs`,
> `Scripts/Items/RoadPaverTool.cs`, `Scripts/Simulation/RoadSurfaceWheel.cs`, authored by
> **Setup Step 72** under `res_asphalt_roads` (the pathway recipe is ungated on purpose).
> **9.43.0-dev** replaced the leg-stitching planner with a carriageway solver
> (`Scripts/Building/RoadCorridor.cs`) that fillets corners to a real radius and cuts the route into
> shared cross-sections, so every lane tiles exactly; no new assets, so no new setup step.
> **9.43.1-dev** fixed the first Unity pass: preview refusals no longer reach the HUD, a one-click
> plan lays what its ghost shows, junction pockets against existing pavement are filled again, and
> width goes to 10 cells. **9.44.0-dev** added water crossings (culverts and bridges on piers,
> `BridgeSpan`, Step 73), **9.44.1-dev** made drawbridges reachable, and **9.44.2-dev** automated
> them — auto-open for hulls in the channel via `WaterProbeSystem`, a 450 W swing billed through an
> abutment `PowerConsumer`, horn and beacons, the interact key without the paver, and the multi-lane
> leaf geometry fixed around one `SpanFrame` projection (all runtime behaviour: no new assets, no
> new step, no new saved fields). **9.44.3-dev** rebuilt the surface wheel as the conveyor-style
> triangle ring — the drawbridge card's hover defect (rendered, but unreachable by the mouse) is
> gone, and the wheel now shares the conveyor ring contract. **9.45.0-dev** stood the deck over
> the water (freeboard 3.6 m fixed / 2.4 m drawbridge over the waterline, ramped at 15% from both
> shores, with the waterline read from voxel water AND the sphere world's ocean shell — the shell
> was invisible to the voxel probe and the demand never fired; shallow beds classify as water too),
> gave fixed crossings a real substructure — edge girders, capped piers on a 40 m bed
> probe, **stone 2/cell** for it wired by Step 73 — and replaced the "level the strip first"
> refusal with commit-time grading (3 m cut / fill; buildings and >6 m steps still refuse; all
> terrain work precedes the first slab, so graded stations ramp into their neighbours instead of
> stepping). **9.47.0-dev** added manual road guidance; **9.48.0-dev** adds named loaded-network
> snapshots (`RoadNetworkSnapshot` / `RoadNetworkUI`, existing recorder Step 65).
> **9.50.0-dev:** first unattended wheel run in `RoadWheelAutopilot`.
> **9.51.0-dev:** dedicated `AutoRunPilot` blocks and controls, Setup Step 74; Unity validation pending.
> Traffic scheduling, global membership and lamps remain open.

A cheap surface the player lays on terrain to make the world move faster and cleaner. The idea is
one sentence: **a road is the difference between walking a route and being able to run a schedule on it.**

1. **Material and craft**
   - ~~Made from the heavy end of the column plus aggregate: bitumen from residue, plus sand and
     gravel. A road is therefore literally how a refinery spends what it does not want.~~ *(9.41.0-dev —
     `Proc_BlownBitumen` HFO 40 L → 4 bitumen; `MachineRecipe_MixAsphalt` bitumen 1 + sand 2 + gravel 3 → 8 hot mix)*
   - ~~Placed like a `PlacedBlock` on terrain, snapped to the voxel surface, with a small set of shapes
     (straight, bend, junction, crossing, ramp for slopes) so a road follows the ground instead of
     fighting it. A hand-laid strip must feel as good as a paved straight.~~ *(9.41.0-dev — shipped
     better than specified: there is **no shape set and no ramp shape**. The cell drapes the ground
     through five samples, so the drape IS the ramp, and a `RoadEdgeMask` neighbour mask only decides
     whether an edge gets a raised kerb. Shapes are read out (`ShapeLabel`), never chosen.)*
   - ~~Repair is a can of the same material, so a bombed-out colony road is a chore and not a loss.~~
     *(9.41.0-dev — dragging the paver along a worn run repairs the **whole run** in one gesture, priced
     at `wear × cells × repairMaterialPerCell`; there is no separate repair item)*

2. **What a road is actually worth**
   - ~~Player and creatures move faster and cost less stamina on it; carried weight stops mattering as
     much, so a portage across a range becomes a walk.~~ *(9.41.0-dev — player walk speed scales by the
     run's `WalkSpeedMultiplier`, 1.30 at GOOD down to 0.88 broken. **Creature speed and the
     carried-weight/stamina side are still open.**)*
   - ~~Vehicles get their own bonus: better traction on slopes, no bogging in rain or mud, and the
     terrain speed penalties that already exist should stop applying on asphalt.~~ *(9.41.0-dev —
     `GridWheel` takes traction 1.25→0.85 and grip 1.40→0.92 from the run, a road under a wheel counts
     as firm ground so it stops bogging, and the road's multipliers override the terrain term. **Less
     rolling resistance is NOT shipped as a separate term, and weather (rain/mud/ice) does not modify
     a road's grip — both stay open.**)*
   - Wheels, conveyor lines and drone routes follow it: the road is a *routing* surface, and it is
     the natural place to hang the pathfinding that autopilot and delivery drones still do not have.
     A player who paved their logistics corridor should get the smarter traffic for it.
     *(**PARTLY OPEN.** Driver guidance: 9.47.0-dev; network snapshots: 9.48.0-dev;
     first unattended wheel run: 9.50.0-dev. Traffic scheduling and drones remain open.)*
   - Lighting along it: a road is where a player wants lamps, and lamp spacing along a road should be
     a thing the game notices (safety at night, no spawns on lit ground).
     *(**OPEN — deferred by 9.41.0-dev.** No roadside furniture shipped at all.)*

3. **Rules that keep it from being free**
   - ~~Roads wear: they need a maintenance material at a rate that is annoying, not punishing, and a
     road under heavy traffic wears faster.~~ *(9.41.0-dev — `WEAR_METRES_PER_CELL = 22000` per run cell,
     footstep load 1, wheel load 14 scaled by grid mass, so a heavy vehicle wears a strip far faster
     than a walker. That is the upkeep economy.)*
   - ~~Grading matters. Laying asphalt on rough ground either costs more material or is refused until
     the player levels the strip — the ground truth of the voxel terrain must not be bypassed.~~
     *(9.41.0-dev — `EvaluateSite` returns six bands; ≤ 0.22 rise per cell paves at 1 asphalt,
     ≤ 0.50 at 2, and `TooRough` / `NoGround` / `Underwater` / `Buried` are refused by both the drag
     and `BuildSystem.IsPlacementValid`, with `DescribeSite` putting the reason on screen. The terrain
     is never modified by paving.)*
   - A road does not run through a wall, a body, or water without a culvert or a bridge: the same
     volume discipline pipes already use. *(**PARTLY OPEN.** Water is refused outright (`Underwater`)
     and buried/obstructed ground is refused (`Buried`), so nothing is paved through a body or a wall —
     but there is **no culvert or bridge block**, so a road currently stops at water rather than
     crossing it.)*

4. ~~**Settled for the first round**~~ *(all three shipped as settled in 9.41.0-dev)*
   - ~~First round is **surface plus the drag-to-pave tool**: lay a run by dragging, repair it with the
     same material, keep the movement, traction and wear rules. Block-by-block placement stays as the
     fallback for one culvert or a patched bend.~~ *(done — `RoadPaver` for the drag, and a held
     `Block_AsphaltRoad` routes through the same snap and the same grade verdict via `BuildSystem`)*
   - ~~The road **network** object (a name, a connected-run trace, a traffic readout) is deliberately held
     back: it is the hook autopilot and drone scheduling want, and it should arrive with the routing it
     feeds rather than as an empty register.~~ *(9.48.0-dev — named loaded-network snapshots now
     accompany 9.47.0-dev's driver routing; global membership remains open.)*
   - ~~The pave tool ships with the surface, not with the network: a player holding the material should be
     able to pave without having earned a traffic system.~~ *(done — `Tool_RoadPaver` is gated by the same
     `res_asphalt_roads` node as the block, and by nothing else)*

5. ~~**Still open** — whether wear is tracked per block or per run.~~ **SETTLED 9.41.0-dev: per run.**
   Per-run won on both counts the question named: it is cheaper to simulate (one float per connected
   strip rather than one per cell) *and* it reads better on a half-repaired road, because a repair is
   one gesture over the whole strip at a price the player can reason about, instead of a cell-by-cell
   patch job. The cost is `RoadRun.ResplitAround` — lifting a middle cell has to re-flood the run from
   what remains and split it into however many runs the gap created, each inheriting the wear it was
   part of. Merging takes the worst of the two, so a worn strip joined to a new one is a worn strip.

6. **Still open after 9.53.0-dev**
   - ~~**Named loaded road networks** with cross-run condition/traffic readouts~~ *(9.48.0-dev)* —
     `RoadNetworkSnapshot` / `RoadNetworkUI`, existing Route Recorder (Setup Step 65); Thomas confirmed working in Unity.
   - **Network extensions remain open (deferred 9.48.0-dev):** unloaded/global membership,
     automatic label inheritance for new cells, persistent network IDs and lifetime traffic counters.
     Readouts cover loaded cells only; traffic is an area-attributed estimate from current run ledgers.
   - ~~**Driver road guidance**~~ *(9.47.0-dev)* — `RoadRoutePlanner` and `RoadDriverGuidance`,
     exposed by the existing Route Recorder panel (Setup Step 65); Thomas confirmed working in Unity.
   - ~~**First unattended wheel run: steering, speed control and brakes**~~ *(9.50.0-dev)* —
     `RoadWheelAutopilot`, existing Route Recorder (Setup Step 65); Unity validation pending.
   - ~~**Dedicated Large/Small Auto-Run Pilot blocks**~~ *(9.51.0-dev)* — `AutoRunPilot`,
     `AutoRunPilotUI`, `AutoRunPilotSetup` (Setup Step 74); Unity authoring and runtime validation pending.
   - ~~**Recorded/world-point local route start workflow**~~ *(9.52.0-dev)* — `LocalRouteUI`,
     `RouteDestinationPicker`, `LocalRoutePilot`; existing pilot/recorder, Unity validation pending.
   - ~~**Planner/pilot separation and visible route paths**~~ *(9.53.0-dev)* — `LocalRouteUI`,
     `AutoRunPilotUI`, `RouteRunSession`, `RoutePathOverlay`, Routes inspector; no new authoring assets.
   - ~~**Simple loaded-road end-to-end operation**~~ *(9.54.0-dev)* — Planner-saved network runs; Pilot executes two braked phases.
   - **Network branching, loops and irregular corridors remain open (9.54.0-dev):** explicit destinations required until traversal policy is agreed.
   - **Unity acceptance (9.54.0-dev):** real draped-road capture, URP path visibility, curved-road reversing and save/load.
   - ~~**Pilot execution budgets and arrival battery telemetry**~~ *(9.55.0-dev)* — read-only selected-route estimates and session arrival snapshots.
   - **Forecast calibration remains open (9.55.0-dev):** real chassis, terrain, marine shaft-fuel range, variable generation and travel/holding times.
   - **Map-based destination and route selection remains open (deferred 9.52.0-dev, Thomas's choice):**
     map interaction, waypoint editing, route preview and mode-appropriate map planning.
   - **Local ship navigation extensions remain open (deferred 9.52.0-dev):** powered marine braking,
     mooring/docking, obstacle detours, long-distance/unloaded execution and safe saved in-flight continuation.
   - **Automation extensions remain open (deferred 9.50.0-dev):** reverse/three-point recovery,
     traffic priority, docking/service schedules, automatic rerouting/restart, delivery drones,
     unloaded-road travel and persistent driving sessions. Loaded-road runs restore braked, not driving.
   - **Creatures** do not take the walk-speed bonus; only the player and grid wheels do. Stamina and
     carried-weight relief on pavement are not modelled at all.
   - **Rolling resistance** is not a separate wheel term — the road only scales traction and grip.
     Weather (rain, mud, ice) does not modify a road's grip.
   - ~~**Culverts and bridges**~~ *(9.44.0-dev)* — the paver now inserts a culvert or a bridge on
     piers where the line reaches water, at a deck level taken from its own approaches and billed
     from a separate iron-and-stone pot.
   - ~~**Drawbridges**~~ *(9.44.1-dev)* — reachable now: a third surface-wheel card lays a road whose
     crossings open, the interact key swings a deck you are aiming at, and the structure and its
     swing survive a save. *(9.44.3-dev closed the gap 9.44.1 left: the card rendered but its hover
     test could never reach it — the wheel is now the conveyor-style triangle ring.)*
   - ~~**Drawbridge automation**~~ *(9.44.2-dev)* — shipped, all four items: **auto-open on ship
     approach** (an overlap volume under the deck classified along the channel, with the maritime
     verdict from `WaterProbeSystem.GetSubmergence` at the grid's centre of mass), **power draw**
     (450 W while swinging through an abutment `PowerConsumer` — an unwired deck no longer swings),
     a **warning light and horn** (beacons dark/flashing/steady at both approaches, a procedural
     two-tone horn on every swing), and **operating without the paver in hand** (the standard
     interact prompt on any aimed deck cell). Still open within the same design: a moored hull
     inside the hold volume holds the channel open until it moves.
   - ~~**Approach barrier arms**~~ *(9.46.0-dev)* — `BridgeSpan`, runtime-generated; no setup step.
   - ~~**Per-span automation switch**~~ *(9.49.0-dev)* — `BridgeSpan` / `BridgeControlTarget`,
     runtime-generated; no setup step. Thomas confirmed working in Unity.
   - ~~Water is refused rather than crossed~~ — `GradeBand.Underwater` and the `DescribeSite` string
     "needs a culvert" are now reached only when the paver has no bridge material configured, which
     is the correct remaining case: a tool that cannot afford a crossing should say so.
   - No road-side furniture either — no lamps, kerbstones, signage, barriers, manholes or drains
     (the kerb is part of the road mesh).
   - ~~**One tier, one curve.** Asphalt is the only paved surface~~ *(9.42.0-dev — a cobble **Stone
     Pathway** is the second surface, with its own walk curve, no vehicle handling and immunity to
     wheel wear)*; there is still no concrete, gravel or dirt road and no second wear curve. No
     asphalt temperature, laying window, roller or compaction pass — hot mix cures instantly.
   - ~~**Corners and crossings are still square.**~~ *(9.42.0-dev — bent cells now carry a curve
     frame: mitred entry/exit cross-sections, so straights keep straight kerb lines and a chain of
     bent cells tiles into one continuous arc, while junction boxes stay square like real
     intersections; per-cell corner rounding was tried first and rejected for beading every curve)*
     What remains open: ~~per-lane mitres on 3-wide curves~~ *(9.43.0-dev — superseded rather than
     fixed: lanes no longer fan off a centreline mitre at all. `RoadCorridor` cuts the carriageway
     into shared cross-sections and each lane takes its own quad between two of them, so the inside
     and outside of a bend are correct by construction instead of by stretch factor)*, and
     decorative junction furniture — crossings, stop lines, signage.
   - **No auto-routing.** A corridor whose ground cannot be paved is refused whole, with a reason —
     the planner never moves the road somewhere the player did not choose. If that ever changes it
     changes here, not silently in the gesture.
   - **Bitumen comes from Heavy Fuel Oil only.** No natural bitumen deposit, tar sands ore or
     alternative binder.

### Coordinate Jump Drive

A late-game **Jump Drive** provides charged, coordinate-based faster-than-light travel without replacing normal engines or route planning.

*(drive, charge, pool, hop, planet lock, fly-to, jump legs, FX, partial jumps shipped through 12.27.0-dev — `GridWarpDrive`, `NavFlightAutopilot`, `WarpFx`; Setup Step 50 authors the block. 12.28.0-dev adds the mass penalty. 12.32.0-dev adds the drive-panel destination picker and fixes the warp arrival no-op. 12.33.0-dev adds the safety gates. 12.34.0-dev adds route-book destinations and the spin-up assist. 12.35.0-dev adds the researched charge-time bonus, which 12.36.0-dev turns into crafted resonator items installed on the drive. 12.37.0-dev adds auto-run warp legs.)*

**Mass penalty (12.28.0-dev, cap 12.28.1-dev):** `factor = min(maxMassFactor, sqrt(TotalMass / ratedMassKg))` at or above rated mass, else 1. Defaults: rated 100 t, cap 12. Price multiplies, hop divides. One full drive still equals one hop. Cargo is `ContentMass` inside `TotalMass` — do not add a second cargo scale.

- ~~The player chooses a known destination, beacon, or safe coordinate and sees range, charge cost, mass penalty, cooldown, and arrival error before committing.~~ *(12.32.0-dev — drive-panel picker: charted bodies and powered beacons with live distance, live price and affordability colour; lock-and-jump through the confirm wheel; partial jumps fly the target line. Free-coordinate entries in the picker remain open; route-book destinations shipped in 12.34.0-dev.)*
- ~~Maximum range decreases as ship mass and cargo increase.~~ *(12.28.0-dev — `GridWarpDrive.MassFactor` / `EffectiveHopKm` / `EffectiveRateWhPerKm`; Setup Step 50 fills `ratedMassKg` and `maxMassFactor` only when zero.)*
- ~~The drive requires a large stored-energy charge and cannot operate while critically damaged, obstructed, inside prohibited gravity depths, or without a safe arrival volume.~~ *(12.33.0-dev — health gate with DAMAGED state, vacuum gate, arrival clamp 25 km over every body plus refusal veto; Setup Step 50 untouched.)*
- ~~Multiple drives can combine range or reduce charge time according to research and grid configuration.~~ *(range and bank pooling 12.24.0-dev; spin-up assist — sqrt(enabled count) — 12.34.0-dev; item-driven charge time 12.36.0-dev — crafted Warp Coil Resonators installed on the drive (recipe unlocked by the Coil Resonance research, Setup Step 97), -15% spin-up each.)*
- ~~Blind jumps carry larger arrival error and are blocked when collision safety cannot find a valid destination.~~ *(12.33.0-dev — lateral scatter up to 0.5% of the hop; mapped locks stay exact.)*
- Jump calculations include territorial warnings, stellar hazards, atmosphere restrictions, and minimum reserve power after arrival. *(stellar standoff, vacuum gate and the 10% arrival reserve shipped through 12.33.0-dev; territorial warnings deferred until a territory system exists to warn about.)*
- ~~Autopilot can use approved jump legs inside recorded interplanetary routes.~~ *(12.37.0-dev — the auto-run loop engages the ship's own warp drive for legs past one hop: aims, banks price plus reserve, fires unconfirmed, chains hops; WARP LEGS toggle on the auto-run panel.)*

---

## 5. Master Roadmap

| Version | Theme | Execution Status | Scope | Manual Unity Work |
|---------|-------|------------------|-------|-------------------|
| **4.5.0** | Factory Foundations | 🛠️ **WORKING ON** | Conveyor belts, chutes, basic machines, grid lights, machine UI | Medium — prefab generation, animation clips |
| **4.6.0** | Production Lines & UI Revolution | 🛠️ **WORKING ON** | Assemblers, recipe chains, UI theme system, research UI overhaul | Medium — recipes, themes, panels |
| **4.7.0** | Power, Vehicles & Combat | 🛠️ **WORKING ON** (Combat + base defense in progress) | Engines, batteries, damage framework, Iron Sword/Pistol, Training Dummy, Ghoul enemy, 6-tier Crusader armor + equipment panel, passive livestock (Cow/Sheep/Pig), 6 mythical enemies + Roc boss, grenade + rifle, Auto Turret, Heavy Cannon/Minigun/Gustav, Flamethrower Turret (6.62.0), Mortar Turret (6.63.0), Giant Shell Turret (6.64.0), Anti-Air Turret (6.65.0), Energy / Relic Turret (6.66.0), automated ammo logistics (6.67.0), defense status UX (6.68.0), conserve-ammo/reserve (6.69.0), engagement range/arc (6.70.0), painting system (6.71.0), jetpack fuel (6.72.0), H₂ canister (6.73.0), portable H₂ tank ml + H₂ vitals (6.74.0), Armor Station + timed Armor Upgrade Station (6.80.0–6.80.4-dev; Unity-validated) | High — combat prefabs, physics |
| **4.8.0** | Logistics 2.0, Screens & Trajectory | 🛠️ **WORKING ON** | Trains, drones, configurable screens, trajectory camera, orbit map (`M`) | High — train track, camera rigs, panels |
| **4.9.0** | Living Worlds | 🟡 **PARTIALLY COMPLETE** | Ruins, weather, water flow, enemies, planet skies, gravity/orbit fixes | Very High — worldgen, AI, fluids, rendering |
| **5.0.0** | Orbital Expansion | 🟡 **PARTIALLY COMPLETE** | Rockets, space stations, asteroid mining, orbital cargo, space ambiance | Very High — new scene/zone system |
| **5.1.0** | Interplanetary Age | 🟡 **PARTIALLY COMPLETE** | Planetary bases, exo-resources, nuclear fission, nuclear warheads | Very High — empire dashboard |
| **5.2.0** | Architect Era | 🟡 **PARTIALLY COMPLETE** | World forge, megastructures, fusion, save schema v2 | Very High — new save format |
| **5.3.0+** | Live Ops | 🟡 **PARTIALLY COMPLETE** | Modding API, multiplayer foundations, seasonal content | TBD |

> **Audit basis (6.17.0-dev):** Active sections have current production work recorded in their detailed status tables. Later sections are marked **PARTIALLY COMPLETE** only because reusable foundations already exist (cosmos, planetary bodies, water/weather, nuclear, research, persistence, and grid systems); their named headline features and completion gates remain open. No section is promoted to **COMPLETED** without setup generation and the Unity validation. Roadmap maintenance passes do not remove planned scope; they only update status markers, evidence notes, dates, versions, and immediate-next-step labels.

### 5.1 Execution Status Convention

| Marker | Meaning |
|--------|---------|
| 🛠️ **WORKING ON** | Active implementation is the current team focus. |
| 🟡 **PARTIALLY COMPLETE** | Some production code or content exists, but one or more roadmap requirements or validation gates remain open. |
| ✅ **COMPLETED** | The complete scoped section is implemented, generated through the required setup step, validated in Unity, and documented. |

Statuses are evidence-based and move forward only after code/content review and Unity validation. A section may remain **PARTIALLY COMPLETE** even when its core script exists if variants, persistence, setup automation, UX, or verification are still outstanding.

### 5.2 Roadmap Maintenance Rules

- **Never remove planned roadmap content** during status passes. Preserve feature scope, historical requirements, and future ideas unless the team explicitly asks to delete them.
- Status passes may update only status markers, evidence notes, dates, version pointers, and immediate-next-step labels/order.
- Mark a task **🛠️ WORKING ON** when it is the current implementation or validation focus.
- Keep a task **🟡 PARTIALLY COMPLETE** when code/content exists but setup generation, persistence, UI/UX, variants, balance, or Unity validation remains open.
- Mark a task **✅ COMPLETED** only when production code/content exists, required `Tools > Voxel Engine > Voxel Engine Setup` steps connect it non-destructively, Unity validation confirms it in Unity, and the changelog/manual steps are documented.
- If a completed feature later needs a fix, keep the parent scope **✅ COMPLETED** and track the specific fix as **🛠️ WORKING ON** until validated.

---

## 6. Detailed Feature Breakdown

### 6.1 Version 4.5.0 — Factory Foundations — 🛠️ WORKING ON

**Goal:** Make the player feel the factory fantasy within the first hour.

#### Execution Status

| Area | Status | Repository Audit |
|------|--------|------------------|
| Conveyor belts | ✅ COMPLETED | Straight, corner, ramp, and vertical conveyor flows are implemented with consistent belt-surface height, precise transitions, item visuals, shape workflow, I/O arrows, and validated persistence. |
| Conveyor chutes | ✅ COMPLETED | Straight vertical transport, snapping, moving-item visuals, inventory endpoints, and save-compatible placement are validated. Chutes intentionally remain a single authored transport form; no corner, spiral, or other chute variants are planned. |
| Basic machines | 🟡 PARTIALLY COMPLETE | Electric Furnace, Crusher, and three Assembler tiers exist. Crusher/Assembler have recipe-selection UIs, visual animation, centralized simulation ticks, additive buffers/progress/enabled persistence, and Unity smoke Unity validation. **18.15.0-dev closes the module-system item:** one shared `MachineModules` resolver drives every machine's slots (speed, power draw, bonus yield), each machine declares the roles it honours and refuses the rest, and the Chemical Plant, Distillation Plant and Catalytic Cracker gain the slots the Refinery already had. Remaining: production statistics unification and theme overrides. |
| Storage blocks | 🟡 PARTIALLY COMPLETE | A basic chest and the wider storage system exist. 11.1.0-dev ships the Wooden Crate → Iron Chest → Steel Chest tiers (setup step 77); **11.2.0-dev** adds the port-locked Provider and Requester chests (setup step 78); **11.4.0-dev** adds `LogisticsNetwork`, the wireless request/fulfilment pass; **11.5.0-dev** inverts the port roles to mirror the wireless ones (Provider ports IN, Requester ports OUT) and gives the request list its own saved field and picker. **11.5.1-dev** fixes the duplicate item rows in the request picker (setup step 81) and makes the panel refresh live when a request is removed. Pending Unity validation. **11.6.0-dev** adds the Buffer Chest (both roles, free faces, per-item stock target), closing the Logistic Chests line. **11.7.0-dev** adds powered Drone Ports; **18.32.0** adds capacity-bounded mixed-item flight manifests; **18.35.0** adds metered cargo handoff for docked grid vehicles. |
| Power pole, wire, and substation | 🟡 PARTIALLY COMPLETE | Manual wiring, poles, substations, transformers, compact LV/HV one-link connectors, and 8-link wall/foundation relays exist. Setup reruns preserve balance while adding missing links. |
| Grid/static lighting and LED strips | ✅ COMPLETED | Detail/Structural single and dual spotlights, Structural LED strip, premium segmented/clean LED visuals, screen data providers, configuration UI, visible chase animation, motion activation, and saved lighting config persistence are implemented and validated. |
| Shared Machine UI | 🟡 PARTIALLY COMPLETE | Crusher and Assembler panels now expose recipe selection, progress, power, toggles, inventory slots, scrolling, and item-port integration. Remaining work: complete unification across every machine, production statistics, and theme overrides. |
| Item entity system | 🛠️ WORKING ON | Unity validation covered the **5.70.0-dev** pooled physical world-item lifecycle. **5.71.0-dev** adds a shared cross-belt conveyor-carried visual pool; Unity factory load validation remains pending. The runtime path stays on the previously validated per-frame rendering while the centralized transport interface is kept as groundwork for a later, safer migration. |
| Factory persistence | ✅ COMPLETED | Conveyor/Chute item packets, Conveyor Splitter buffer+round-robin cursor+routing mode+per-output filters, Crusher/Assembler recipe+progress+enabled, Funnel buffer+mode, and all machine containers save and restore. Legacy saves compatible. **9.57.0-dev** extends the same additive record to the petroleum chain through one shared `IMachineProcessState` payload: batch + locked recipe + fluid tanks for the Distillation Plant, Catalytic Cracker, Oil Refinery, Chemical Plant, stationary Flare Stack and both ship machines, plus the item slots of the four world machines. **9.58.0-dev** extends the same record to the player: `hasAnchor` / `anchorBody` / `anchorLocalX/Y/Z` place a rejoin relative to the body it was saved on, and `cosmicSimulationSeconds` restores the orbital phase, while a save-side guard now refuses any scene position inside a body whatever the active frame is. **10.2.0-dev** closes the round's own deferred item: `Furnace`, `ElectricFurnace` and `Pumpjack` implement the same `IMachineProcessState`, so batch progress, burning fuel, the pump cycle and the electric furnace's `userEnabled` / `autoPull` switches all save and restore. **9.59.0-dev** anchors placed blocks to the body they stand on (`hasBodyAnchor` / `anchorBody` / `anchorLocalX/Y/Z`, additive) so a block survives a moved body, a rebase and a frame switch, and adds the per-body chunk-store identity file that refuses to load chunks generated from another field. **10.0.0-dev** fixes the stored payload itself — three bytes per voxel instead of two, so a stored chunk is no longer missing its last third — and retires the old files with `RegionFile` V4 and identity format 2. **10.1.0-dev** anchors movable grids the same way (`SavedGrid.hasBodyAnchor` / `anchorBody` / `anchorLocalX/Y/Z` plus a body-local rotation), so a hull survives a moved body, a rebase and a frame switch; a grid with no anchor keeps restoring from its scene coordinate. **Corrected in 11.0.0-dev:** that round also stored the linear velocity relative to the scene frame, which handed a parked hull its planet's orbital speed and sank it further on every rejoin; the three velocity fields are removed and the saved scene velocity is restored as before, while the position and heading anchor is kept. **11.0.0-dev** makes the Jack Pump a tank-only crude producer — its item slots and barrel items are gone, and its crude and part-batch travel in the same machine-process record; setup step 76 converts an existing prefab. **Open, and corrected here:** physical dropped items were recorded as holding scene coordinates — they are not saved at all. `DroppedItem` has a 300 s lifetime and no save record, so a drop on the ground is gone after a reload by design. Persisting them is its own item, not part of this family. ~~**Open, from 11.0.0-dev:** `Item_CrudeOilBarrel` and `Item_EmptyBarrel` are now orphaned — the Jack Pump no longer produces or consumes them and `OilRefinery` has always taken liquid crude through `fluidIn`, so no recipe in the project reads either item. Retiring the two items, their recipes and their icons is its own small piece of work, deferred rather than folded into a bug-fix round.~~ *(13.10.0-dev: both items, `Recipe_EmptyBarrel` and their icons are retired; saved stacks alias to Steel Plate via `ItemIdAliases`.)* |
| Step 5 tiered setup workflow | 🛠️ WORKING ON | Generated Size-V4 prefabs migrate to Size-V5 seamless Foundation decks and Stair anchors. Missing resources are repaired safely while custom prefabs, materials, recipes, and balance values remain preserved. Unity two-run validation is pending. |
| Step 17 setup workflow | ✅ COMPLETED | Step 17 remains non-destructive, refreshes generated visuals/colliders safely, preserves balance values, and connects upgraded Funnel/Crusher/Assembler prefabs plus contextual conveyor shape workflow. |

> **Completion gate:** This section becomes **✅ COMPLETED** only after Step 17 is non-destructive, all listed variants are authored through the setup wizard, factory runtime state persists, and the Unity validation checklist passes.
>
> **Factory scope guard:** Only conveyor belts receive factory placement/shape variants. Funnels and conveyor chutes remain single-variant unless the roadmap is deliberately revised later.

#### New Content — 🟡 PARTIALLY COMPLETE

1. **Conveyor Belt Block**
   - Straight, corner, ramp, vertical variants.
   - Items visually travel on the belt.
   - Speed tiers: Basic → Fast → Express.
   - Snap to existing grid and to static building sockets.

2. **Conveyor Chute**
   - Drops items from one elevation to another.
   - Single straight transport form only; no chute variants are planned.
   - Items slide visually and audibly.
   - Snap to conveyors and machine outputs.

3. **Basic Machine Blocks**
   - Electric Furnace (smelts ore → ingots).
   - Crusher (stone → gravel, ore → dust for bonus yield).
   - Assembler Mk.1 (crafts components from ingots).

4. **Storage Blocks**
   - Wooden Crate → Iron Chest → Steel Chest → Provider/Requester chests.
   - Visual inventory display (items stacked inside).

5. **Power Pole & Wire System**
   - Player crafts **Wire** and runs it from power poles to machine **Cable Inputs**.
   - Generators have **Cable Outputs** that feed into the wire network.
   - Each standard power pole supports up to **6 connections** (machines, other poles, or generator outputs).
   - Subtle physical wire rendering between connected points.

6. **Electrical Substation**
   - Connects distant wire networks over **100+ meters**.
   - Acts as a relay and voltage step-up/step-down hub.
   - Required for large bases and long-range power transmission.

7. **Grid Light Block**
   - Small spotlight / floodlight for grid vehicles and bases.
   - Configurable color, intensity, range.
   - Toggle on/off via grid power state.

8. **Static Flood Light**
   - Non-grid placeable light for bases and outposts.
   - Wall-mounted and tripod variants.

9. **LED Strip**
   - Thin, flexible light strip for accent lighting.
   - Configurable color, brightness, and blink/pulse patterns.
   - Snap to grid edges and static building surfaces.

10. **Player-Scale Hammer Construction**
   - Standard construction module is 3.75 meters wide/tall, an exact 25% increase over Size-V3 so Crusaders fit comfortably through rooms and openings.
   - Foundation, Wall, Doorway, Window, Floor, Stairs, Roof, Pillar, Half Wall, and Door families each retain four material tiers.
   - Foundation neighbor sockets target a full 3.75 m center-to-center offset; wall-like top sockets remain on the true perimeter edge and all lateral roots stay level.
   - Foundation deck planks overlap subtly and extend across the full perimeter structure so no seams expose or undersized top surface remains.
   - Stairs anchor at Foundation/Floor perimeter edges and Doorway thresholds: side-face aiming descends from the selected level, while top-face aiming rises outward.
   - Doorway is an empty structural opening; Door is a separate placeable family that snaps into the Doorway center socket.
   - Each Door evaluates the interacting player's side every time it opens and swings away from that player.
   - Hammer wheel uses paginated donut pages with labels inset from the ring edge.
   - Upgrades are charged at TWICE the authored single step (`HammerTierSelection.UpgradeCostMultiplier`) because a named destination skips the stopovers; the wheel shows the doubled figure and the build system takes it *(17.46.0-dev)*.
   - The hammer names an UPGRADE TIER on its own dial (`HammerTier`, U by default, rebindable in Settings - Keybinds), and a click takes a placed piece straight to that tier for that tier's SINGLE material step - the stopovers the player skipped are not charged *(17.45.0-dev)*.

#### Improved Features — 🟡 PARTIALLY COMPLETE

6. **Machine UI**
   - Shared `MachinePanel` using UI Toolkit.
   - Shows recipe, progress bar, input/output slots, power status.
   - Animated status LEDs.

7. **Item Entity System**
   - Physical items can sit on belts, in chests, or be dropped in world.
   - Object pooling for performance.

8. **Recipe Registry Refactor**
   - ScriptableObject-driven recipes.
   - Support for shaped, shapeless, smelting, and machine recipes.

#### Code Improvements — 🟡 PARTIALLY COMPLETE

9. **IndustrialWorld.Simulation namespace**
   - Move machine, conveyor, chute, and power logic here.
   - Define `IMachine`, `IItemConsumer`, `IItemProvider`, `IPowerConsumer`, `IPowerProducer` interfaces.

10. **Tick Manager**
    - Centralized simulation tick (fixed interval) for machines, belts, fluids.
    - Avoids `Update()` spam per block.

11. **Save/Load for Item Entities**
    - Extend save schema to store belt contents and machine buffers.

---

### 6.2 Version 4.6.0 — Production Lines & UI Revolution — 🛠️ WORKING ON

**Goal:** Reward the player for designing clean production lines, and make every UI feel premium and personalizable.

#### Execution Status

| Area | Status | Repository Audit |
|------|--------|------------------|
| Assembler Mk.2 / Mk.3 | ✅ COMPLETED | Mk.2 and Mk.3 exist with larger buffers, faster tier multipliers, upgraded visuals, and machine UI binding. |
| Recipe graph validation | ✅ COMPLETED | 17.1.9-dev wires `RecipeGraphRepairUtility` into `Tools > Voxel Engine > Voxel Engine Setup`; Thomas's Unity scan confirms 0 errors/warnings for 239 registered crafting, 4 smelting, and 8 machine recipes, with 211 unregistered assets accepted outside the active graph. |
| Production-line UI | ✅ COMPLETED | Final polish pass: themed-panel tokens everywhere, entrance pop animation (0.18s scale+opacity), hover scale 1.02x + BgHover, responsive minWidth 300/280, flex wrap at 1280×720 to ultrawide, styled scrollers with production accent, micro-interactions on recipe cards and bottleneck hints, theme-aware text colors via UIThemeManager. Crusher/Assembler UIs, live Production Statistics with bottleneck/surplus hints, hideable hints, Recipe Browser dependency view, recursive chain cards, persistent graph depth/raw/method controls, method filters, method comparison, theme override, pinned recipes with copy/clear, inventory-aware material summary, missing-only filter, CSV export, batch planning, machine-count estimates, copyable plans, shopping lists, method summaries, dependency chains — all polished. |
| Advanced processing | ✅ COMPLETED | Chemical processing, oil refining, the 17.22.0-dev Ore Washing, Enrichment & Tailings Loop (`OreWasher`, `WashedIronOre`, `WashedCopperOre`, `MineralTailings`), and the 17.23.0-dev Two-Stage Metallurgical Coking, Steel & Brass Alloying Chain (`MetallurgicalFoundry` — `CokeKiln` & `ArcFoundry`, `MetallurgicalCoke`, `ZincCalamine`, `FoundrySlag`) are complete. |
| UI theme system | ✅ COMPLETED | `UIThemeDefinition` full spec, 10 enriched assets + `UIThemeDatabase`, USS variables reactive via `OnThemeChanged`, `ThemedPanel`/`ThemedDocument`, `UIThemeApplier`, Interface tab with description, preview, RGB chips, opacity/radius/glow/animation sliders, copy/import/reset — scroll-preserving rebuilds. Premium editor explanatory text removed as requested. |
| Research UI overhaul | 🛠️ WORKING ON | Spatial pan/zoom canvas with era labels, zoom controls, breathing glow on ready nodes, pulsing connector lines, bottom details panel with unlock previews, search, and Space-to-research shortcut (5.41.0-dev) |

#### New Content

1. **Assembler Mk.2 / Mk.3**
   - More inputs, faster crafting, module slots.

2. **Chemical Plant**
   - Combines fluid + item recipes.
   - Example: water + coal → oil processing early line.

3. **Ore Washing / Enrichment & Two-Stage Metallurgical Alloying — ✅ COMPLETED (17.22.0-dev / 17.23.0-dev)**
   - Byproduct system: crushed ore + water → washed ore + mineral tailings (`OreWasher`, `WashedIronOre`, `WashedCopperOre`, `MineralTailings`).
   - Washed ore smelts for bonus yield (2 ingots per washed ore); crushed ore smelts 1:1 (2 ingots per raw ore).
   - Tailings can be stored, reprocessed in the Ore Washer (`Sand` + 50% `Crushed Iron Ore`), leached for `Zinc Calamine`, crushed (`Gravel` + 65% `Sand`), compacted, or vitrified in a furnace into `Stone`, and integrate with `PollutionEmitter` / `PollutionService` soil and water runoff (`Retain Tailings` vs. `Sluice Discharge` modes).
   - Two-stage Steel & Brass metallurgy (`MetallurgicalFoundry`): starts with the solid-fuel Beehive `Coke & Alloy Kiln` (`2x2x2`, auto-draws `Coal`/`Metallurgical Coke` fuel for single-belt automation) and upgrades to the 3-Phase `Electric Arc Foundry` (`3x2x3`, `1.75x` speed, 3 upgrade slots, plunging graphite electrodes), producing `Metallurgical Coke`, `Steel Ingot`, and `Brass Ingot` with `Foundry Slag` and `Zinc Calamine` byproducts.

4. **Advanced Finite-Depth Quarry**
   - Late Tier-5 production research rather than an early mining shortcut.
   - Expensive Assembler recipe using large quantities of steel, gears, circuits, advanced circuits, and wire.
   - Configurable finite mining depth with a default limit of 64 voxel layers.
   - Completes cleanly when the configured depth is reached; no unbreakable bedrock material is required.
   - Range, Speed, and Efficiency upgrades improve operation without removing the depth limit.
   - Quarry UI reports current depth, maximum depth, output capacity, power demand, and completion state.

5. **Component Items**
   - Gears, circuits, steel beams, pipes, motors, batteries.
   - Each has a distinct visual icon.

5. **Research Tiers Expansion**
   - Logistics (unlocks belts/chutes).
   - Automation (unlocks assemblers).
   - Advanced Material Processing.

6. **UI Theme System**
   - 10 built-in themes shipped with the game:
     1. Industrial Steel (default)
     2. Midnight Operator
     3. Hazard Amber
     4. Arctic Frost
     5. Bio-Luminescent
     6. Military Olive
     7. Neon Cyber
     8. Corporate Clean
     9. Rust Belt
     10. Void Black
   - Each theme defines colors, fonts, border radius, panel opacity, accent glow, and animation curves.
   - Themes are stored as `ThemeDefinition` ScriptableObjects.
   - Players switch themes in Settings → Interface.

7. **Per-Block UI Overrides**
   - Any machine, container, or grid block can override its UI theme.
   - Useful for distinguishing production zones or faction-owned blocks.
   - Override fields on the block definition: `ThemeOverride`, `AccentColorOverride`, `IconStyleOverride`.

8. **Custom Theme Editor (Runtime + Editor)**
   - Players can duplicate a built-in theme and edit every value.
   - Live preview in a dedicated UI panel.
   - Export/import theme files for sharing.

#### Improved Features

9. **Research UI Overhaul**
   - Tech tree as a spatial canvas (pan/zoom).
   - Animated unlock lines and glowing locked/unlocked nodes.
   - Show resource cost, dependencies, and unlock preview.
   - Filter by era or category.

10. **Recipe Browser**
    - In-game recipe tree showing dependencies.
    - Click a recipe → highlight required machines.

11. **Production Statistics Panel**
    - Items produced/consumed per minute.
    - Bottleneck highlighting.

#### Code Improvements

12. **Recipe Graph Validation**
    - Editor tool to detect unreachable or circular recipes.

13. **Machine Module System**
    - Modules: Speed, Efficiency, Productivity.
    - Modules are items inserted into machines.

14. **UI Theme Pipeline**
    - `UIThemeManager` loads theme ScriptableObjects and applies USS variables at runtime.
    - `ThemedPanel` base class for all panels to inherit theme changes.
    - Theme changes are reactive — no scene reload required.

---

### 6.3 Version 4.7.0 — Power, Vehicles & Combat — 🛠️ WORKING ON

**Goal:** Make vehicles and power feel like part of the factory, establish the player as an armored Crusader of the industrial Order, and provide the tools needed to survive a dangerous world.

#### Execution Status

| Area | Status | Repository Audit |
|------|--------|------------------|
| Grid shape variants | ✅ COMPLETED | Unity validation covered all six structural meshes, textures, collision, placement ghosts, selection behavior, and corrected wheel alignment. Step 18 provides the non-destructive setup connection. |
| Unified grid placement | 🟡 PARTIALLY COMPLETE | Unity validation covered Detail-on-Structural lattice placement and size-labelled content. Gas/liquid topology and screen data-source addressing now resolve both block scales on one Grid; **5.69.0-dev** persistence was Unity-validated. Remaining positional-indexing work is open. |
| Unified grid screen sources | ✅ COMPLETED | Unity validation covered the unified screen/data-source work. Detail providers use precision-safe encoded addresses while legacy Structural addresses remain compatible. |
| Unified pipe placement and networks | 🛠️ WORKING ON | Unity validation covered existing Item/Gas/Liquid pipe Detail placement, rotation-independent alignment, correct visual direction, midpoint arms, live ghost previews, stable topology, resource-safe ghosts, and wrench disconnect behavior. **7.8.1-dev** budgets visual rebuilds; **7.9.0-dev** restores up-to-five-small-cell same-plane runs, rejects off-plane links, and blocks structural conduit engulfing. Unity validation is pending. No duplicate pipe content was introduced. **18.7.1-dev** joins only to a free conduit end and continues a run from a ground click past a free end, so a segment is never laid over its neighbour and a run no longer steps up and down between segments; **18.7.2-dev** judges a duplicate by footprint and heading rather than root distance, so a pipe rooted on the socket it plugs into is a joint rather than a refusal. |
| Vehicle power foundations | 🛠️ WORKING ON | **6.9.0-dev** centralizes battery transfer so Recharge/Discharge modes work together, keeps Auto batteries deterministic, routes maritime fuel/coolant through the unified liquid-pipe network, adds a dedicated crude-engine solid-fuel hopper, and refreshes Step 13 ship-engine/turbo/chain-drive/generator visuals at large premium scale. **6.9.1-dev** further densifies the engine meshes so they read as solid industrial ship machinery with heavier superstructure, railings, housings, and larger flywheels inspired by the supplied reference. **6.9.2-dev** refines the three ship engines again to look less synthetic, relocates visual fuel/coolant/exhaust/rotation oduced. |
| Vehicle power foundations | 🛠️ WORKING ON | **6.9.0-dev** centralizes battery transfer so Recharge/Discharge modes work together, keeps Auto batteries deterministic, routes maritime fuel/coolant through the unified liquid-pipe network, adds a dedicated crude-engine solid-fuel hopper, and refreshes Step 13 ship-engine/turbo/chain-drive/generator visuals at large premium scale. **6.9.1-dev** further densifies the engine meshes so they read as solid industrial ship machinery with heavier superstructure, railings, housings, and larger flywheels inspired by the supplied reference. **6.9.2-dev** refines the three ship engines again to look less synthetic, relocates visual fuel/coolant/exhaust/rotation ports to more believable service points, centers the major flywheel/output faces, and moves turbo attachment markers onto sensible engine locations. **6.9.3-dev** adds idle engine shaft output for visible running behavior, animates chain-drive/rotation-transfer/generator coupling visuals, and snaps exhaust/shaft-driven maritime parts to the nearest believable matching engine or drivetrain port during placement. **6.17.1-dev** adds [DefaultExecutionOrder(-20)] to MaritimePropulsionSystem (runs before GridEntity), [DefaultExecutionOrder(0)] to GridEntity, maritime power sync in GridEntity.UpdatePower() so generator output and electrical-propeller demand flow into the grid battery pool, and fixes coolant consumption timing (use current-frame conditions instead of last-frame IsRunning). **6.18.0-dev** adds color-coded VARIABLE service ports on the HFO V8 / MGO V12 (aim any engine face → a fuel/coolant/oxygen port appears on the surface, always outside the hull; 1 fuel / 1 coolant / 1 oxygen / 2 exhaust caps, over-cap placement refused with a red ghost + message), rewrites the liquid+gas tank corridor probe onto the detail lattice with overlapping spheres so tanks a few cells off a pipe run connect and fuel/oxygen/coolant actually pump in, auto-orients the exhaust pipe's intake flange onto the engine's exhaust collector, and rebuilds the maritime propellers as true lofted screw blades. **6.19.0-dev** makes the propeller blades scale with the cell and render double-sided (they were invisible before), mounts the color-coded port collars flush on the hull (no more floating), slims the port so it no longer swallows a gas pipe, snaps the pipe hub to the fine Detail lattice, extends variable ports to the Crude Inline-4 (oxygen + item intake, new Item service, per-tier gating), removes the static fuel/coolant/oxygen/item engine ports (exhaust + shaft kept), widens the tank corridor/proximity reach so a tank ~0.5 m off a run connects (incl. diagonal), makes pipe-visual rebuilds event-driven (TopologyVersion bumped on block add/remove) to kill the close-pipe lag, and infers the carried liquid type so a second fuel run is refused with "Fuel input already connected (max 1)". **6.80.5-dev** fixes maritime generator/electrical-propeller double billing, stabilizes partial-power electrical propeller thrust with a resolved grid service fraction, and exposes command/delivered-power diagnostics in the propeller UI/terminal. **6.80.6-dev** adds exact mechanical-port snapping/directed topology, stable landing-pad/gear locks, restored grid Rigidbody pose, grid tank type/amount/mode persistence, and explicit void-or-cancel tank type prompts; Unity validation confirmed the full maritime fuel→engine→shaft→propeller chain. **6.81.0-dev** adds persistent gearbox settings, a two-click Mechanical Belt bus that powers aligned shaft take-offs, and the sealed Watertight Shaft Housing. **7.0.0-dev** intentionally removes the Encased Chain Drive class, prefab, item, recipe, and generated materials; old ships may lose that block by approved design. Step 13 explicitly repairs the Mechanical Belt recipe and its Tier 1 Hydro-Mechanics research unlock. **7.1.0-dev** adds aim-at-belt shaft take-off placement, exact engine output-port snaps, finite generator/propeller drivetrain loads with engine/gearbox stress and RPM bogging, a Resources item-persistence catalog for portable batteries/H₂ tanks, Research-search Y-key protection, and restored-grid ground-clearance recovery. **7.3.2-dev** adds curved belt wraps around open pulley rims, snapped-block shaft-axis rotation, focus-safe numeric gear editing plus wheel adjustment, a held-item name card above the hotbar, true low-throttle stress heating, recoverable 100% engine trips, and a multi-tick terrain hold for unanchored restored grids; Unity validation confirmed that drivetrain checklist. **7.4.1-dev** adds powered/hydrogen autonomous dampers, restored Grid Battery charge/mode persistence, and stale-space-velocity cancellation pending Unity validation. **7.5.0-dev** corrects ordinary grid-cell placement against landing gear and begins pressure-aware atmosphere-to-space flight behavior; Unity validation confirmed it. **7.6.0-dev** adds cockpit gravity-pull telemetry; **7.6.1-dev** restyles it as a fitted LCD field display with a discrete surface-reference meter; **7.7.0-dev** compacts the matching on-foot monitor and adds vacuum-starfield ambiance, Unity-validated. **7.8.0-dev** adds cockpit coast-path orbital diagnostics, Unity-validated. **7.8.1-dev** fixes Grid Battery panel/terminal flashing and dense pipe topology performance. **7.9.0-dev** restores strict same-plane five-cell pipe runs and blocks conduit engulfing by structural grid blocks, pending Unity validation. |
| Damage, armor, weapons, and life support | 🟡 PARTIALLY COMPLETE | Basic block HP/damage and one grid weapon foundation exist. **6.80.4-dev:** Unity validation confirmed the dedicated Armor Station, timed anvil-style Armor Upgrade Station, five module branches (five tiers each), Hazmat sealing, per-piece persistence, and the slim environmental heat/radiation hook. Step 48 authors/repairs the content non-destructively. Full typed damage, pooled ballistics, airtight support, and the rest of the radiation/heat combat content remain open. |

**Crusader identity requirements:**
- Crusader armor silhouette, sealed helmet, tabard/heraldry slots, Order banners, and rank presentation.
- Heavy armor must feel protective without removing the need to dodge mythical brute attacks, poison, heat, petrification, or magic.
- Armor Station upgrades visually and mechanically advance the Crusader from field knight to stellar knight.

#### New Content

1. **Combustion Engine Block**
   - Burns fuel (coal, biofuel) for power.
   - Produces exhaust particles and heat.

2. **Electric Motor / Battery Blocks**
   - Store power for vehicles and machines.
   - Charge/discharge visual feedback.

3. ~~**Biofuel Chain & Automatic Tree Farm**~~ *(17.25.0-dev — `BiomassPress`, `TreeFarmPlot`, `AutoTreeFarm`, `LiquidType.Biofuel`, `Biofuel Briquette`, `Wood Chips`, `Tree Sapling`; authored via `BiofuelAndTreeFarmSetup` in `VoxelEngineSetupWindow`)*
   - Farm crops / Tree Farm timber → `Biomass` / `Wood Chips` → `Biomass Press` → `LiquidType.Biofuel` + `Biofuel Briquette`.
   - Links farming and sustainable forestry directly into industrial power and fuel networks.

4. **Vehicle Bay / Dock**
   - Recharges rover batteries and refuels engines.
   - Transfers items between vehicle cargo and base.

5. **Solar Panel Tiers**
   - Small → Large → Tracking array.

6. **Damage System Framework**
   - Every grid block and static block has health, armor, and damage type modifiers.
   - Damage sources: ballistic, explosive, impact, fire, electrical.
   - Grid blocks deform visually and emit sparks/smoke before breaking.
   - Static terrain caves in on heavy impacts (voxel deformation).

7. **Gas Tank Explosions**
   - Damaged gas tanks explode.
   - Explosion strength scales with stored gas amount and flammability.
   - Chain reaction risk for nearby tanks.

8. **Personal Weapons**
   - Melee: wrench, sword, pickaxe upgrades.
   - Ranged: pistol, rifle, shotgun, grenade launcher.
   - Configurable fire modes, reload animations, recoil.

9. **Player Armor Slots**
   - Helmet, chestplate, leggings, boots, backpack.
   - Armor provides damage resistance, hazard protection, inventory space.
   - Visible on player model.

10. **Bombs & Explosives**
    - Timed bomb (place and run).
    - Fuse chosen on the build key's wheel (`BombHud`): 1 to 30 s, plus MANUAL, which arms the charge with no countdown until it takes a hit *(17.45.0-dev)*.
    - Remote-detonated charge.
    - Demolition pack for terrain/grid mining.

11. **Armor Station + Armor Upgrade Station**
    - **Armor Station:** exclusive armory workbench for armor, module, and station crafting.
    - **Armor Upgrade Station:** separate premium anvil that installs one module onto one armor piece at a time.
    - Both stations, their recipes, items, research links, and generated visuals are authored non-destructively through `Tools > Voxel Engine > Voxel Engine Setup` Step 48.

12. **Jetpack**
    - Separate inventory slot.
    - Unlocks the existing flight system.
    - Consumes fuel or hydrogen.
    - Upgradable thrust and fuel capacity at the armor station.

13. **Player Armor Upgrades**
    - Heat tolerance, radiation shielding, oxygen efficiency, impact padding, and mobility servo tiers 1–5.
    - Installation time starts at 30 seconds for T1 and scales to 150 seconds at T5; Hazmat sealing also takes 150 seconds.
    - Progress, station inputs/output, and installed state persist additively through save/load.

14. **Hazmat Suit & Hazmat Armor Upgrade**
    - Full hazmat suit for heavy radiation zones.
    - Hazmat upgrade module can be applied to any armor piece.

15. **Space Helmet & Oxygen Tank**
    - Helmet seals against vacuum; player can toggle visor open/closed.
    - Visor open: no oxygen use, but no pressure protection.
    - Visor closed: uses oxygen from chest tank.
    - Without helmet/tank in vacuum/underwater: rapid suffocation damage.

16. **Geiger Counter**
    - Handheld or suit-integrated tool.
    - Clicks and displays radiation level in sieverts.
    - Warns when entering dangerous zones.

17. **Painting System**
    - Painting tool item.
    - Paint any static block or grid block.
    - 15 material finishes: futuristic, metallic, rusty, industrial, carbon, chrome, matte, glossy, etc.
    - Finish is cosmetic only and preserved on save.

18. **Grid Weapons & Automated Turret Defense**
    - Light gun, heavy ballistic, flamethrower, mortar, giant-shell, anti-air, missile, and late-tier energy/relic turret blocks.
    - Small and large grid variants where mass, recoil, ammunition, and power requirements allow.
    - Target-class priorities for mythical creatures, flyers, Ghouls, corrupted Crusaders, vehicles, missiles, and bosses.
    - Factory ammunition chains for cartridges, magazines, propellant, explosive shells, flame fuel, guidance parts, and special planetary ammunition.
    - Provider/requester logistics, belts, item pipes, drones, and docks automate turret replenishment.
    - Turret UI exposes reserve stock, accepted ammunition, firing arc, engagement range, priority, and conserve-ammo rules.
    - Missile launcher and railgun remain high-tier grid weapon options.

19. **Grid Building Improvements**
    - **Sloped blocks** for aerodynamic ships and rovers.
    - **Heavy armor blocks** with high health and mass.
    - **Heavy armor sloped blocks**.
    - **Half blocks**, **half slopes**, **corner pieces**, **inverted slopes**.
    - **Shape Variant Wheel**: when holding a light or heavy armor block, press a key to open the same round build wheel used by the build hammer and pick the desired shape variant.
    - Variants share the same recipe/material cost scaled by volume.
    - **Unified Grid placement:** there is one player-facing Grid, not separate small-grid and large-grid constructs. Blocks retain **Detail** (0.5 m) and **Structural** (2.5 m) physical scales. Detail blocks use a 5×5 precision lattice on Structural faces, while Structural placement on Detail construction is accepted only when support and clearance rules pass.
    - Better snap behavior for small grids.
    - Maritime grid improvements: buoyancy, hull blocks, propellers.
    - All new blocks are authored via `Tools > Voxel Engine > Voxel Engine Setup`.

#### Improved Features

20. **Grid Power Integration**
    - Vehicles with generators contribute power when docked.
    - Power pole auto-connection visualizer.

21. **Wind Turbine Upgrades**
    - Module slots for lubricant and blade upgrades.

22. **Crash & Collision Damage**
    - Grids take damage proportional to impact force.
    - Heavy grids damage terrain; terrain damages grids at high speed.
    - Optional invulnerability timer after spawning to prevent spawn-killing.

23. **Fall Damage** — ✅ COMPLETED
   - Player takes damage from high falls.
   - Armor upgrades reduce impact damage.
   - **6.25.0-dev:** Base fall damage is implemented for flat and radial-gravity worlds using local-gravity impact speed. Armor-upgrade mitigation remains future armor-station work.

24. **Oxygen Underwater**
    - Player drowns without oxygen tank.
    - Underwater exploration requires sealed helmet and tank.

#### Code Improvements

25. **Unified Power Network**
    - Merge grid power, machine power, and vehicle power into one `PowerNetwork`.
    - Support AC/DC separation if desired.

26. **Damage Service**
    - Central `DamageSystem` handles all damage events.
    - `IDamageable` interface for blocks, grids, entities, terrain.
    - Damage events are deterministic and network-ready for future multiplayer.

27. **Ballistics & Projectile Pooling**
    - Object-pooled bullets, missiles, railgun slugs.
    - Raycast + projectile hybrid: bullets use raycast, missiles use physics bodies.

28. **Grid Block Shape Registry**
    - Support cube, slope, and heavy variants from a single block definition.
    - Non-destructive setup via Voxel Engine Setup.

29. **Life Support Service**
    - Tracks oxygen, pressure, radiation exposure, and heat for the player.
    - Modular upgrade system for armor and helmets.

30. **Painting Service**
    - Stores cosmetic finish data per block.
    - Separates visual material from block type.

---

### 6.4 Version 4.8.0 — Logistics 2.0, Screens & Trajectory — 🛠️ WORKING ON

**Goal:** Solve base spaghetti with satisfying long-distance logistics, and give the player powerful camera tools for grids and space.

#### Execution Status

| Area | Status | Repository Audit |
|------|--------|------------------|
| Configurable grid screens / displays | ✅ COMPLETED | All sizes, live text/power/data modes, right-click and terminal config, custom text/colors/border/font, visual bar charts, multi-source selection, live camera feeds, power gain/loss/net mode, persistence, and camera block integration are implemented and validated. **17.35.0-dev** added `ScreenPageCatalog` (18 pages, categorised, searchable) and nine construct- and world-reading pages in `GridScreenBlock.Pages.cs`; the picker is catalogue-driven. **17.42.0-dev** remade every page as a multi-ink instrument on `ScreenCanvas` v2 with per-page palettes, per-panel Power Graph series pickers and a split power ledger. |
| Camera block live feed | ✅ COMPLETED | `GridCameraBlock` exposes a live RenderTexture through `IGridCameraFeedProvider`; `GridScreenBlock` Camera mode applies it directly to the screen surface with correct online/idle/offline LED states and validated screen-source behavior. |
| Trajectory camera / orbit tools | ✅ COMPLETED (trajectory) | `TrajectoryPredictor` + `TrajectoryOverlay` (11.12.0-dev) give the predicted path, terrain impact marker and time/speed-to-impact in the wide exterior view. The separate Star Map / orbit overlay (item 7) is complete (12.19.0-dev). |

#### New Content

1. **Train System** - ~~rail blocks~~ ~~locomotive~~ ~~stations with loading/unloading~~ ~~schedule UI~~ *(11.15.0-dev)* - **COMPLETE**
   - `RailTrack` (straight / switch / buffer), `RailNetwork` (registry + A*), `RailStation` (named stop, cargo hold, LOAD/UNLOAD/PASSING), `RailTrain` (scheduled hauler), `RailConfigHud` (one console for all three).
   - **Core design rule:** a train is a scheduled agent that WALKS A GRAPH, not a vehicle that drives on a surface. That is what lets it keep running through unloaded chunks, and it is the whole reason bulk haul belongs on rail rather than on rovers.
   - **Balance rule:** rail refuses a gradient a road would drape over. A railway that climbs anything is just an expensive road; the refusal is what forces cut, fill and routing decisions.
   - **Design rule:** the cargo hold lives on the STATION, not the train, so factories fill and drain on their own schedule and the train only has to show up. Stations are matched by name, so a schedule survives its station being rebuilt.
   - **Implementation note:** switch settings must be re-applied a frame after load - a switch clamps its selection against a link list that is still filling while neighbouring track restores.
   - **SUPERSEDED - do not extend this implementation.** See item 1b. The 11.15.0 rail system stays in place and playable, but no further work goes into it; cargo wagons, signalling and laying asould have to be written twice - once for grids, once for rails. Unifying is cheaper than maintaining that split forever.
   - **Target:** a locomotive and its wagons are ordinary player-built GRIDS that are constrained to a rail, rather than a separate entity type. This mirrors the decision already proven by the Orbital Programme, where a satellite is an ordinary grid the player DECLARES a satellite rather than a bespoke object.
   - **Consequences to design for:**
     - Consists become real: couple grids into a train the way docking ports already join grids.
     - A wagon is just a grid, so any grid block works on it - containers, tanks, refineries, turrets.
     - Grid damage, paint, power, pressurisation and the inspection overlay all apply for free.
     - The rail console folds into the existing grid terminal instead of being a separate UI.
   - ~~**Open question:** how a grid-based train keeps running while its chunks are unloaded~~ - **SETTLED 11.31.0-dev: the premise was wrong.** Grids are not chunk-streamed (persistent scene objects, saved by body anchor, never distance-culled), and `PlacedBlock` track is not either. A grid on rails keeps ticking regardless of where the player is, so no dormant analytic mode is required.
   - ~~A locomotive and its wagons are ordinary player-built grids constrained to a rail~~ *(11.31.0-dev)* - `GridRailTruck` (the block) + `GridRailBogie` (the constraint). Setup step 92.
   - ~~The rail console folds into the existing grid terminal~~ *(11.31.0-dev)*.
   - ~~**Wider rail tracks.** Multi-cell track widths (2-wide and 3-wide gauge)~~ *(11.33.0-dev)* - delivered via `RailCorridor`, which does follow `RoadCorridor` rather than inventing a second approach.
   - ~~**Draggable rail placing with smart routing.** Click a start, drag to an end~~ *(11.33.0-dev)* - auto-straights, auto-curves and a gradient-aware refusal that names the reason. Auto-junctions were deliberately left out (see phase 3).
   - ~~**Phase 2:** multi-car consists~~ *(11.32.0-dev)* - **COMPLETE.** Coupling uses PATH HISTORY, not the docking port's `FixedJoint`: a railed grid is kinematic so a joint is inert, and a joint trails like a rope so wagons cut corners. The leader records its route and wagons sample it at an accumulated chain distance.
   - ~~**Phase 3:** wider gauges and draggable smart placement~~ *(11.33.0-dev)* - **COMPLETE.** `RailCorridor` reuses `RoadCorridor` for centreline, fillets and multi-lane footprints; rail adds the gradient check and treats lanes as parallel tracks. Setup step 93.
   - ~~Open from phase 3: automatic junctions where runs cross~~ *(11.41.0-dev)* - crossings splice a shared junction node; no guessing needed because a fresh junction routes straight through until a player sets the points.
   - ~~**Phase 4:** signalling and block occupancy~~ *(11.34.0-dev)* - **COMPLETE.** `RailSignalling` derives sections from the graph (track between junctions); trains brake for occupied line. `RailSignal` (step 94) is the visible readout and is deliberately not load-bearing.
   - ~~**Smooth bends** *(11.41.0-dev)* - mitred yaw plus per-cell curve deformation (fanned sleepers, arc-length rails) derived from the link graph; rail fillet radius floor raised to 2.75 m.
   - ~~**Live material readout while dragging** *(11.41.0-dev)* - `RailCostHud`, driven from the same plan the ghost and commit use.
   - ~~**Triple-width formation** *(11.41.0-dev)* - sleeper 4.5 m / gauge 3.15 m / rail heads 0.33 m / bed 6.3 m, bogie re-gauged in step 92; idempotent re-gauge passes in steps 85/92/93.
  - **Rework brief is now fully delivered, retirement included (12.0.0-dev).** The rail family has no open architecture left; future rail work is content and balance, not rework.
   - ~~**Retirement:** the 11.15.0 `RailTrain` entity~~ *(12.0.0-dev)* - **COMPLETE, MAJOR.** Entity, enum, console, map markers and interaction branch removed; setup 85 scrubs dead scripts off locomotive prefabs. Saves holding a v1 locomotive do not carry it across - the bump they were waiting out.

2. **Drone Ports** — ~~flying logistics drones between ports~~ *(11.7.0-dev)*
   - `DronePort` pairs with another port over 400 m and serves the logistic chests within 48 m of each end; `DroneNetwork` owns pairing, dispatch and delivery.
   - **Battery rule (18.33.0):** each drone stores 4 Wh; a docked port draws 20 W idle plus 140 W while charging. Dispatch reserves the priced round-trip energy, so an airborne drone completes through a grid outage; the powered destination remains required.
   - **Balance rule:** a drone only carries what the local wireless network cannot. Anything a provider within 48 m of the requester can supply never takes a flight, so drones never compete with local logistics.
   - ~~A visible drone mesh flying the route~~ *(11.8.0-dev)* — `TransportDrone`, presentation-only, per-port toggle.
   - **Streaming limit:** a port outside the loaded radius (~192-256 m) keeps its route but cannot trade until its chunk loads. Reported as dormant in the panel.
   - ~~Persistence for `showDrone` / `portName` / in-flight state~~ *(11.9.0-dev)* — saved by position, flight resumes on load.
   - ~~Upgradable drones~~ *(11.9.0-dev)* — universal Speed / Efficiency modules as speed / capacity, two slots per port.
   - ~~Open: mixed-item flight manifests within the existing payload capacity.~~ *(18.32.0: bounded mixed-item loads, persistence, and per-stack retry.)* ~~Open: drone recharge mechanics.~~ *(18.33.0: `DronePort` charges/reserves; `DroneNetwork` ticks on 2 s; `WorldStatePersistence` saves.)* ~~Open: higher-capacity carrier hardware beyond the current per-flight item limit.~~ *(18.34.0: selectable `DronePort` Heavy Lift doubles item capacity for 1.5× energy and 0.8× speed; mode persists.)* ~~Open: physical vehicle cargo handoff to/from a Drone Port.~~ *(18.35.0: docked grid vehicles transfer through nearby Provider chests on the metered network pass.)*

3. **Logistic Chests** — ~~Provider Chest~~ ~~Requester Chest~~ *(11.2.0-dev)*, ~~wireless request/fulfilment routing between them~~ *(11.4.0-dev, roles corrected 11.5.0-dev)*, ~~Buffer Chest~~ *(11.6.0-dev)* — **COMPLETE**
   - Provider Chest: pipes and belts FILL it (ports pinned to Input); `LogisticsNetwork` hands its stock to in-range requesters.
   - Requester Chest: the network fills it wirelessly; its ports (pinned to Output) FEED the pipes downstream. Its request list is a dedicated field, separate from the port filters.
   - **Weight limits (11.10.0-dev):** Provider 1200 kg, Buffer 900 kg, Requester 600 kg, enforced by the container weight system and shown as a Load bar.
   - **Weight limits (17.27.8-dev) - the ordinary chest family carries its own numbers too:** Wooden Crate 2 000 kg, Chest (30-slot) 5 000 kg, Iron Chest 10 000 kg, Steel Chest 20 000 kg, written by setup step 77 only where the field is still unset. The 5 000 kg of the base chest is the same figure the world container rule produced at 100 percent, so it is now a written number rather than an inherited one; machines and network containers keep following the world setting (`containerWeightPercent`). Any container's panel shows `CONTAINER LOAD` and a drop refused by weight says so.
   - Buffer Chest: both roles at once, faces NOT pinned. Tops itself up to a per-item `bufferStockTarget` from providers and supplies other requesters; buffer-to-buffer stocking is refused. Authored by setup step 78.
   - **Balance rule:** a buffer requests only up to its stock target. Without that cap a buffer drains every provider it can reach, which is the standard failure mode of this block.

4. **Long-Distance Power Poles** — ~~high-voltage transmission towers~~ *(11.11.0-dev)* — **COMPLETE**
   - `TransmissionTower`: 128 m span, 20 kW, max 3 spans, 4 m local tap. Authored by setup step 83.
   - Spans are registered as manual links, so they cross terrain that ordinary cables may not, while cables keep their strict one-grid-step rule.
   - **Balance rule:** the span is capacity-rated and obeys the network bottleneck, so a thin cable feeding a tower is still the limit.

4b. **Orbital Programme** - ~~grid naming/classification~~ ~~orbital map device~~ ~~station and satellite orbits~~ ~~orbital research gate~~ *(11.13.0-dev)* - **PHASE 1 COMPLETE**
   - `GridIdentity` (name + VESSEL/SATELLITE/STATION), `OrbitalRails` (analytic Kepler orbits that cannot decay), `OrbitalTrackingService` (the data layer), `OrbitalMapScreen` (`M`), `GridSatelliteLab` (orbital research gate).
   - **Design rule:** a satellite is a player-built grid the player DECLARES a satellite. Never a separate entity type.
   - **Design rule:** an orbit is saved as Keplerian elements, never as a pose, so a station reloads at the correct phase for the reload time.
   - **Balance rule:** the map is a researched, expensive device in a Life Support instrument slot. Its stats gate tracking range and telemetry detail, so the tier ladder has somewhere to go.
   - ~~Phase 2: satellite sensor payloads - season tracking, weather tracking, weather influence~~ *(11.14.0-dev)* - **COMPLETE**
   - `GridSatellitePayload`: Sensor Array / Weather Radar / Climate Control Array, all gated on SATELLITE class + committed orbit.
   - **Balance rule:** influence shifts the odds at `PickNextState`, never sets the sky. Combined with `1 - e^-total`, so a constellation steers a climate but can never lock it and every outcome stays reachable.
   - **Honesty rule:** live weather only resolves for the body the player is at. The radar says so rather than fabricating a remote sky; season telemetry is the genuinely planet-wide readout. *(17.31.0-dev: within the body the player is at, live weather now resolves PER PLACE - `WeatherFronts`' drifting bands, readable anywhere through `WeatherManager.PrecipitationAt` / `CoverageAt`, with the map's `WEATHER` layer drawing them. Remote BODIES are still honestly refused.)*
   - `Climate Engineering` is flagged `requiresOrbitalLab` - the first shipped node to use the gate.
   - ~~Open: payload upgrades.~~ *(18.30.0: selectable relay range multipliers trade additional power for coverage.)* ~~Use powered satellite payloads as orbital map relays.~~ *(18.28.0: each reachable relay adds one native-range envelope.)* ~~Multi-hop sensor networks.~~ *(18.29.0: breadth-first propagation, capped at three map-to-satellite links.)*

5. **Configurable Grid Screens / Displays**
   - Multiple sizes: 1×1, 2×2, 4×4, wide banner.
   - Display text, values, bar charts, or live camera feeds.
   - User-friendly setup: click screen → choose data source (power, inventory, speed, trajectory, camera).
   - Customizable font, color, background, border.
   - Can show information from any block on the same grid or connected network.

6. **Trajectory Camera Mode** — ~~predicted path, gravity arc, impact marker~~ *(11.12.0-dev)* — **COMPLETE**
   - `TrajectoryPredictor`: semi-implicit Euler, 0.25 s steps, 45 s horizon, integrating the same scaled radial gravity and block-count drag model the physics step uses. Cached against velocity change.
   - `TrajectoryOverlay`: one shared `LineRenderer` plus a collider-free, distance-scaled impact marker. Colour-coded impact / orbit / escape / clear.
   - Third gate is the WIDE exterior view (second zoom-out), so first-person and the tight chase view stay clean.
   - **Implementation note:** the path raycast must ignore its own grid and the pilot, or every prediction impacts the ship it belongs to.
   - Bound to `J`, rebindable (the roadmap's suggested `T` was already Tool Cycle).
   - Only active when the player is piloting or editing a grid vehicle.
   - First zoom-out from first-person switches to third-person.
   - Second zoom-out with trajectory enabled draws a predicted path:
     - Velocity vector line.
     - Gravity arc.
     - Impact marker on terrain or predicted orbit.
   - Toggled in Settings → Controls → `Trajectory Camera`.

7. **Star Map / Orbit Overlay (`M`)** - ~~system map with all orbits, craft and bodies~~ *(11.13.0-dev)* - **COMPLETE**
   - `OrbitalMapScreen` on `M`: all bodies, all named constructs, live orbital telemetry, true focus-offset ellipses, pan/zoom/focus.
   - Gated on an equipped `OrbitalMapItem` - the map is a researched device, not a free menu.
   - **Implementation note:** name labels are pooled Labels, NOT `MeshGenerationContext.DrawText`, which needs a paint-time font and is not dependable across Unity versions.
   - ~~Open: click-to-set-navigation-target, asteroid fields on the map, and trajectory trails for orbiting bodies.~~ *(12.19.0-dev: persistent click-to-set navigation target with live resolution, the asteroid shell drawn as a ring-plus-rocks region, and analytic trajectory trails on every drawn ellipse)*
   - Legacy design, still accurate:
   - Pressing `M` opens the system map.
   - Shows:
     - All planet and moon orbits.
     - Grid ships currently in orbit or in flight.
     - ~~Asteroid fields.~~ *(12.19.0-dev)*
     - Player bases and landing pads.
   - ~~Click a body to set navigation target.~~ *(12.19.0-dev)*
   - ~~Optional trajectory trails for all orbiting bodies.~~ *(12.19.0-dev)*
   - *(12.19.2-dev: map projects the true XY orbital plane instead of edge-on XZ; every planet draws its solar ellipse; body rings and trails are sampled from the live elements; belt shell draws its inner edge)*
   - *(12.20.0-dev: trajectory visibility toggles per class, zoom-adaptive body markers, moon-label and belt-label declutter)*
   - *(12.21.0-dev: authored per-body hues, pollution readout, larger text, Realistic/Arcade orbit pace at world creation)*

8. **Grid Route Recorder, Calculator & Autopilot**
   - Manually calculate distance, travel time, required thrust, power/fuel cost, and reserve margin to a selected body or waypoint.
   - Uses live ship mass, cargo, batteries, fuel, hydrogen, generation, efficiency, and damage state.
   - Record piloted paths between planets, stations, bases, mines, and docks.
   - Autopilot follows validated routes, avoids local terrain, manages braking reserves, aligns docking ports, and performs configured cargo/charging/refueling stops. *(12.22.0-dev ships the first nav-target leg; 12.23.0-dev adds warp legs; 18.20.0 completes route-loop terrain deflection, docking approach, and docked cargo load/unload. Atmospheric legs and strategic hazard rerouting remain open.)*
   - Route safety reacts to weather, gravity, territory, pollution signatures, hostile encounters, and changed ship contents.

#### Improved Features

8. **Grid-based Vehicle Autopilot**
   - Set waypoints for rovers.
   - Auto-mine / auto-deliver loops.

9. **Map / Radar UI** - ~~shows train lines, drone routes, base zones~~ *(11.16.0-dev)* - **COMPLETE**
   - `LogisticsMapScreen` on `L` + `LogisticsMapData`: rail lines/stations/trains, drone routes/ports, inferred base zones, road underlay, per-layer toggles, click-to-centre.
   - **Purpose rule:** the map's job is finding MISSING joins, not decoration. Alerts (station with no track, port with no power, blocked train) are collected at the top of the sidebar.
   - **Design rule:** base zones are INFERRED from logistic chest clusters at the drone port's own 48 m radius. There is no authored base object, and a circle must mean a zone the game genuinely serves.
   - **Implementation note:** gathering is split from painting and runs on a slow tick; symmetric edges (rail links, drone pairings) must emit from one end only or every line draws twice.
   - Open: integration with the star map for seamless zoom from local to cosmic - still deliberately separate, as the two maps use different scales and projections.

#### Code Improvements

10. **Pathfinding Service**
    - A* for trains on rail graph.
    - 3D pathfinding for drones.

11. **Trajectory Predictor**
    - Physics simulation step for grid vehicles.
    - Handles gravity wells and aerodynamic drag.
    - Caches trajectory for performance; updates on velocity change.

12. **Grid Screen Data Binding**
    - `ScreenBlock` queries any `IDataProvider` block on the grid.
    - Camera block feeds a render texture to the screen.
    - Config saved per screen.

---

### 6.5 Version 4.9.0 — Living Worlds — 🟡 PARTIALLY COMPLETE (Ruins 6.29.0)

**Goal:** Make every planet feel alive, dangerous, and worth exploring — with ruins to loot, weather to survive, and enemies to fight.

#### New Content — Ruins Implemented in 6.29.0-dev + Premium 6.31.0-dev

1. **Ruins of a Dead Civilization — ✅ COMPLETED (6.29.0) + PREMIUM 6.30.0**
   - Rare broken warehouses, collapsed factories, and derelict bases scattered across biomes. Initially 0.001 density (user reported no spawns), now **PREMIUM density 0.006-0.0085** in Wasteland/Plains/Steppes/Desert/Forest/Beach with scale 1.2-2.0 → ~5-15 ruins per 10 chunks, large and visible.
   - **6.29.0 MVP:** 4-cube collapsed frame with rusted materials + `RuinChest` loot point (root + child chest colliders).
   - **6.30.0 Premium:** Real crusader bases using **actual building blocks** from game (`Wall_Steel/Iron`, `Foundation_Steel/Iron` from `TieredBlockRegistry`) — mineable for resources (wall tokens → steel plates). Foundations 3x3 grid (9 foundations, 15% missing for rubble), perimeter walls with 18% missing/collapsed, 20% half-height ruined, random lean ±3-5° for decayed feel, interior dividing wall + doorway gap, 8 rubble debris piles (0.3-0.9 scale, rustDark/moss mats, `PlacedBlock` Hp 120 for resource drop), large root `BoxCollider` (size.x*1.1, y*1.2) + `PlacedBlock` marker for scatter overlap prevention, warm point light (1.0,0.72,0.32, 1.4 intensity, 12 m range) for distance visibility — premium exploration cue.
   - Loot containers hold components (steelPlate, ironPlate, copperWire, circuit), fuel (coal), and — most importantly — **damaged blueprint data cores**.

2. **Blueprint / Recipe Unlock System — ✅ COMPLETED (6.29.0)**
   - Some recipes are **not available at game start** (gated via `BlueprintUnlockManager`).
   - Finding a rusted wind turbine nacelle in a ruin unlocks the real nacelle recipe (`Recipe_t90_Nacelle`), gearbox (`Recipe_t90_Gearbox`), blade, tower.
   - Only a small, curated set of recipes are gated this way — enough to slow progress without frustration.
   - Damaged blueprints are consumed on RMB in hotbar → `TryUnlock()` → `BuildFeedbackHud` toast + `blueprint_unlocks.json` persistence. `ResearchManager.IsRecipeUnlocked` now checks blueprint manager first. (Note: original design said research station restoration, we simplify to direct RMB consumption for MVP — can be moved to lab later.)

3. **Planet Resource Registry**
   - Each planet/moon has a fixed resource signature.
   - ScriptableObject-driven: `PlanetDefinition` with gravity, atmosphere, hazards, ores.

4. **New Ore Tiers**
   - Copper, aluminum, nickel, sulfur, uranium, titanium, tungsten, rare earths.
   - Biome-locked deposits on the home world.
   - Planet-locked deposits beyond the home world.

5. **Biome Hazards** - ~~radiation zones~~ ~~toxic atmosphere~~ ~~extreme temperatures~~ *(11.17.0-dev)* - **COMPLETE**
   - `HazardField` samples localised radiation / heat / toxic zones; `HazardWarningHud` is the Geiger warning. Mitigated by Radiation Shielding and hazmat, Heat Tolerance, and a sealed breathing kit respectively.
   - **Core rule:** zones are DERIVED from body-seeded Worley noise, never stored - no save data, no streaming, and existing worlds gain them for free.
   - **Compatibility rule:** the authored planet constant is the floor; zones only ever add.
   - **Design rule:** Worley not fractal noise, at 34% coverage, because a zone must be AVOIDABLE. Fractal noise makes a smear the player can never be sure they have left.
   - Open: hazard-aware route planning, and ore deposits that correlate with radiation zones.

6. **Caves & Resource Nodes** - ~~large, finite ore nodes~~ ~~encourage outpost building~~ *(11.18.0-dev)* - **COMPLETE**
   - Cave carving already shipped in `PlanetField.CaveCarve` (crust-sealed, never below sea). 11.18.0 added the resource-node half: `DeepOreField`, `DeepCoreExtractor`, `DeepSurveyHud`, setup step 86.
   - **Design rule:** a deep node cannot be hand-mined at all. Hand mining / ship drill / extractor stay three distinct verbs, so the new machine does not obsolete the old ones.
   - **Derivation rule:** placement derived from the world seed; only depletion is stored. Legacy saves gain deposits for free.
   - **Balance rule:** finite by design - an outpost has a lifespan, which is what keeps the player surveying and relocating.
   - Open: cave-specific deposits that require descending rather than surface placement, and extractor upgrade tiers.

7. **Fauna / Flora & Livestock** - ~~passive creatures~~ ~~breedable cows/sheep/pigs with food, water, shelter, health, reproduction, population limits~~ ~~hide, wool, milk chains~~ *(11.19.0-dev)* - **LARGELY COMPLETE**
   - Passive fauna (`PassiveAnimal`, `PassiveAnimalSpawner`) already shipped with wander/flee AI and Raw Meat / Hide / Wool drops. 11.19.0 added the husbandry layer: `LivestockHusbandry`, `LivestockPen`, `LivestockPenHud`, setup step 87.
   - **Reuse rule:** husbandry is an additive component on the EXISTING animal, never a second animal class - so wild and farmed herds stay one object and the AI has one implementation.
   - **Design rule:** needs form a chain (hunger/thirst -> health -> production -> breeding), so a neglected pen stops earning well before anything dies. A flat "feed or die" timer gives the player no warning and no reason to care.
   - **Balance rule:** milk and wool come without killing, so keeping animals alive is the profitable choice without a rule enforcing it. Population caps are per-pen.
   - **Implementation note:** attrition damage must bypass `TakeDamage`, which triggers flee. See `PassiveAnimal.ApplyAttritionDamage`.
   - Open: hostile mythical creatures in deep biomes/ruins/volcanic zones (tracked as item 11), flora/crop expansion, and horse breeding on top of the existing `RideableAnimal`.

8. **Environmental Radiation Zones** - ~~low-level radiation areas~~ ~~hazmat/upgrades reduce exposure~~ ~~Geiger counter~~ *(11.17.0-dev)* - **COMPLETE** (see item 5)
   - Open: ruins specifically emitting radiation, on top of the terrain zones.

9. **Environmental Heat Zones** - ~~volcanic areas deal heat damage~~ ~~heat tolerance allows longer exposure~~ *(11.17.0-dev)* - **COMPLETE** (see item 5)
   - Heat zones only form where the surface is already above -10 C, so a frozen moon does not grow lava fields.

10. **Airtight Doors and Vents** — ✅ COMPLETED (9.27.0-dev)
    - Sliding futuristic doors for grid bases.
    - Airtight variants seal rooms for pressurization (doors seal only while fully closed).
    - Vents pump oxygen in or out of sealed spaces (PRESSURISE / DEPRESSURISE / IDLE).

11. **Mythical Enemies & Bosses** - ~~enemy tier determines loot tier~~ ~~named bosses guarantee unique Boss Relic Cores~~ ~~boss relics required for late-game research including Star Builder and Dyson Sphere~~ *(11.20.0-dev)* - **PROGRESSION COMPLETE, BESTIARY ONGOING**
    - Creatures already shipped: Basilisk, Ghoul, Griffin, Ifrit, Karkadann, Manticore, Roc. 11.20.0 added the progression layer: `BossRelicKind`, `BossRelicLedger`, `BossEncounter`, relic-gated research, setup step 88.
    - **Balance rule:** relics are guaranteed and unique per boss, never a rare roll. This is the mechanism enforcing "low-tier farming cannot replace boss progression".
    - **Design rule:** relics are NEVER consumed - a permanent ledger records the encounter, so one relic gates several nodes and a unique boss is never killed twice.
    - **Implementation note:** grant relics in `OnDestroy`; `Damageable.Die` destroys the object the same frame health hits zero.
    - Open: the Leviathan and Cockatrice encounters (Abyss Core is authored but has no boss yet), automated ruin drones, raider vehicles, and richer boss mechanics (formation disruption, telegraphed phases, biome-specific navigation).
    - **Aerial:** Griffins and Rocs disrupt formations, carry targets, and create wind hazards.
    - **Brutes:** Manticores combine venomous ranged pressure with aggression; Karkadanns use armored charges and frontal defense.
    - **Ambushers:** Ghouls burrow from terrain and regenerate from fallen creatures.
    - **Spellcasters:** Ifrit Djinn teleport, create fire walls, and heat Crusader armor.
    - **Epic bosses:** Leviathan maritime encounters and Cockatrice/Basilisk petrification encounters.
    - **Automated Drones:** remnants of the dead civilization continue patrolling selected ruins.
    - **Raider Vehicles:** occasional roaming grid vehicles attack established bases in the mid/late game.
    - Enemy AI uses sight, sound, damage events, formation disruption, telegraphed boss mechanics, and biome-specific navigation.
    - Enemy tier determines loot tier; named bosses guarantee unique Boss Relic Cores.
    - Boss relics are required for selected late-game items and research, including the Star Builder and Dyson Sphere.

12. **Weather System**
   - Each planet type has its own climate profile:
     - Temperate: light rain, overcast, occasional storms.
     - Barren: dust devils, meteor showers.
     - Ice: blizzards, auroras.
     - Volcanic: ash clouds, acid rain, heat waves.
     - Gas giant moons: ion storms.
   - Weather affects:
     - Wind speed → turbine output and degradation.
     - Solar panel efficiency (per panel, from the sky above it — 17.31.0-dev); aimed panel inspection now reports sampled output and limiting condition (18.31.0).
     - Pollution washout: rain scrubs only the cells its band is over (17.32.0-dev).
     - Terrain: rising ground wets its windward face and shadows its lee (17.33.0-dev).
     - Climate: humid biomes keep their rain, arid ones dry it before it lands (17.34.0-dev).
     - Player exposure/hazard levels.
     - Visibility and flight handling.

13. **Wind Turbine Degradation**
    - Generator and gearbox lose condition very slowly over time.
    - Storms increase degradation rate slightly.
    - Higher-tier parts degrade slower.
    - Broken parts can be repaired with steel plates and lubricant.

14. **Static Anti-Air / Base Defense**
    - Missile turret block for base defense.
    - Flak cannon block.
    - Requires power and ammunition.

15. **Prospecting Tools & Geological Scanning**
   - **Handheld Geological Prospecting Scanner (`ProspectingScanner`):** Field acoustic radar probe tool. Right-clicking the ground sends an acoustic wave up to 24 meters into subterranean voxels along the active planetary radial down vector, reporting nearest mineral vein depth and volume via color-coded HUD feedback. (Implemented 9.26.0-dev)
   - **Spherical-Safe Radial Ore Detector (`GridOreDetector`):** Large grid scanning array projecting subterranean cones coreward on spherical planets and curved celestial bodies via `GravityProvider.ActiveBody.UpAt()`. (Implemented 9.26.0-dev)
   - **Screen Telemetry Integration (`IGridDataProvider`):** Grid Ore Detectors broadcast live geological scan telemetry directly to connected `GridScreenBlock` LCD monitors. (Implemented 9.26.0-dev)
   - **Step 59 Setup Wizard:** Non-destructive generation of scanner tool items, craft bench recipes, and registration. (Implemented 9.26.0-dev)
   - Terrain core drill and acoustic seismic survey rig. (Upcoming)

16. **Pollution & Industrial Threat Director** - **PHASE 3 ECOLOGY FOUNDATION SHIPPED (14.71.0-dev)**
   - ~~Sparse body-local airborne pollution, transport, cleanup, optional map telemetry and body burden~~ *(14.66.0-dev; Setup Step 114)*.
   - ~~Persistent runoff/soil-water transport, recovery, mapping and water-pump response~~ *(14.68.0-dev; Setup Step 114)*.
   - Live nearby-source attribution and warning thresholds shipped 14.70.0-dev; ~~source bearings shipped 17.2.0-dev~~. Historical attribution, dormant-region transport and production-statistics integration remain open.
   - ~~Reversible local flora density/vitality, compatible-livestock activity and capped hostile cadence/cap pressure~~ *(14.71.0-dev)*.
   - ~~Canonical body biomes receive deterministic identity scenery while intentionally barren worlds remain sparse~~ *(14.71.0-dev; centralized celestial-world Setup Wizard action)*.
   - ~~Active static pollution sources attract host-authoritative Ghoul scouts to attack the emitting block~~ *(14.73.0-dev)*. ~~Pressure-scaled range and capped packs~~ *(17.2.0-dev)*. ~~Approach ambushes and exposed static logistics raids~~ *(17.3.0-dev)*.
   - Escalating source-seeking attacks: ~~scouts~~ *(14.73.0-dev)* → ~~packs~~ *(17.2.0-dev)* → elites → siege creatures → awakened regional bosses. Ambushes are a placement of the existing pack, not a new tier.
   - Dedicated Planet Ecology Profiles remain open for bespoke passive life, pollution responders, enemy tiers, loot and bosses.

17. **Planetary Ecology & Territorial Space Factions**
   - Different hostile and passive populations on every planet theme.
   - Fallen Crusaders, Dead Priests, and corruption-created Ghouls in suitable ruins and hazard zones.
   - Rogue Space Crusader territories, warnings, pursuit, boarding, reputation, tribute, and named commander bosses.
   - Acid-rain and other extreme worlds use stronger hazard-adapted creatures and unique loot.

#### Improved Features

16. **Realistic Water Simulation**
    - Water has volume and seeks its own level.
    - Flows downhill, fills cavities, exerts pressure.
    - Pumps can move water; dams can hold it back.
    - Visual: caustics, foam, translucency, reflections.
    - Interacts with voxel terrain (erosion optional, performance-dependent).

17. **Planet-Specific Skies & Atmospheres**
    - Each planet type gets a unique skybox / atmosphere shader.
    - Temperate worlds: blue sky, white clouds, realistic sunset gradients.
    - Barren moons: black starry sky, crisp shadows.
    - Volcanic worlds: ash-orange sky, lightning, glowing horizon.
    - Ice moons: auroras, thin haze, ring shadows.
    - Transition from sky to space is seamless and cinematic.
    - From orbit, planets render as colored spheres matching their atmosphere.

18. **Gravity & Orbit Fixes** — 🛠️ WORKING ON
    - Grids are currently not affected by gravity and do not align with the planet surface on placement. This is the primary blocker.
    - All grids, dropped items, and players must experience consistent planetary gravity.
    - No more falling through the world or zero-gravity bugs on surfaces.
    - Realistic orbital mechanics: velocity + altitude = orbit.
    - Atmospheric drag slows low orbits; escape velocity possible.
    - Stable physics for landed grids and docked ships.

19. **Space Ambiance Overhaul** — 🛠️ WORKING ON
    - Space is black, silent, and filled with distant stars and nebulae. Sparse starfield and palette-tinted nebulae are implemented.
    - Nearby planets and moons are visible as proper real-surface spheres.
    - **7.19.0-dev:** eclipse-aware sun glare, restrained lens ghosts, and bounded world-anchored dust particles are implemented; Unity validation is pending.
    - ~~Audio ducking: exterior sounds muted in vacuum while suit, cockpit, UI, and internal-grid feedback remain readable~~ *(12.18.0-dev)* - `VacuumAudio` scales all exterior emitters by listener air pressure; sealed rooms count as air.

20. **World Generation Refactor**
    - Planet-aware, biome-aware ore placement.
    - Larger, more distinct biomes.
    - Ruin placement influenced by biome and planet history.

21. **Environmental Suit System**
    - Suit modules tied to research.
    - Weather, radiation, and heat resistance are module stats.

#### Code Improvements

22. **Biome Registry**
    - ScriptableObject biome definitions with hazards, ores, flora, weather profile.

23. **Planet Generation Service**
    - Procedural planet parameters: size, gravity, atmosphere, resource density, climate.
    - Seed-based star system generation.

24. **Weather Service**
    - Deterministic weather based on planet seed and time.
    - Local weather cells that move across the planet.
    - Event-driven weather transitions.

25. **Water Simulation System**
    - Cellular-automata or shallow-water-equation based flow.
    - Chunk-based updates with LOD for distant water.
    - Save/load water state.

26. **Enemy AI Framework**
    - Behavior trees for wildlife, drones, raiders.
    - Faction system (player, wild, remnant, raiders).
    - Spawn controller tied to player progression and biome threat level.

27. **Atmosphere & Gravity Service**
    - Unified gravity field for players, grids, items, and projectiles.
    - Atmospheric density curves per planet.
    - Sky shader parameters driven by `PlanetDefinition`.

28. **Pressure & Airtight Service** — ✅ COMPLETED (9.27.0-dev)
    - Detects sealed rooms using grid blocks and airtight doors (bounded flood fill, breach-aware, event-driven re-solve).
    - Tracks oxygen level and pressure per room; charge is carried across hull edits and saves.
    - Vents add or remove oxygen against the grid gas network.

29. **Pollution Service** - **PHASE 2 FOUNDATIONS SHIPPED (14.68.0-dev)**
    - Sparse body-local air/runoff simulation, persistence and host snapshots plus live nearby-source attribution are active; historical attribution and reduced-rate distant-region simulation remain open.

30. **Ecology Registry**
    - ScriptableObject planet profiles containing passive species, hostile species, resistances, pollution responses, elites, bosses, loot tables, and spawn budgets.

31. **Threat Director**
    - Converts pollution, progression, biome danger, territory, recent attacks, and cooldowns into fair source-seeking enemy pressure. ~~Ghoul scent range, capped packs, approach ambushes and exposed logistics raids~~ *(17.2.0-dev, 17.3.0-dev)*. Elites, waves and siege creatures remain open.

32. **Territorial Space AI**
    - Rogue Crusader borders, warnings, reputation, patrol routes, pursuit, retreat, reinforcements, boarding, and commander encounters.

---

### 6.6 Version 5.0.0 — Orbital Expansion (MAJOR)

**Goal:** Make space the natural next step in the factory chain.

#### New Content

1. **Rocket Platform & Rocket Parts** - **RESCOPED, see note**
   - ~~Cargo capsule for item transport~~ *(11.24.0-dev)* - delivered as the Cargo Launch Pad (item 5).
   - **Scope decision:** a buildable multi-stage rocket VEHICLE is deliberately not planned. The game already reaches orbit by building a grid with thrusters and flying it, and a separate rocket entity would be a second large flying thing that is not a player-built grid - the same split the Train System v2 rework (6.4 item 1b) exists to remove.
   - Crew capsule / player travel is therefore already served by piloted grids plus `OrbitalRails`.
   - Open: if rocket PARTS are still wanted, they should be ordinary grid blocks (staged engines, drop tanks) rather than a new entity type.

2. **Space Stations & Orbital Station Hammer Family** - ~~dedicated Hammer family~~ ~~Orbital Construction adds it to the wheel~~ ~~hull, decks, corridors, junctions, reinforced windows, domes, airlocks, docking frames~~ ~~habitat visual language~~ *(11.22.0-dev)* - **PARTIALLY COMPLETE**
   - 8 families via `BuildFamily` (appended, save-safe), `StationPiece`, station-only socket rules, `orbital_construction` node. Authored by setup step 89.
   - **UI rule:** the wheel has GROUPS, not more pages. `TAB` swaps between STRUCTURAL and ORBITAL STATION while the wheel is open; it opens on structural because that is the common case.
   - **Design rule:** station pieces snap only to station pieces - a wooden wall must not be able to close a pressure hull. Between station pieces the rules are permissive so a ring corridor can close on itself.
   - ~~Airtight pieces integrate with room pressure and oxygen simulation~~ *(11.23.0-dev)* - `StationRoomSolver` flood-fills sealed compartments from the placed pieces; `StationLifeSupport` (setup step 90) produces the air. Plugged into `RoomAtmosphereService` so player survival and HUDs work unchanged.
   - **Design rule:** a sealed volume starts EMPTY and air must be produced and maintained - pressurisation is an ongoing power cost, not a property of geometry. A DOCK collar deliberately does not seal.
   - Open: functional docking ports for ships and cargo capsules, solar arrays/radiators/gravity ring modules, and exterior armour.

3. **Asteroid Mining** - ~~asteroid fields accessible from orbit~~ ~~mining ship grids with drills and cargo~~ ~~platinum, rare earths, ice chunks~~ *(fixed and verified 11.26.0-dev)* - **COMPLETE**
   - `SpaceAsteroidField` spawns and culls fields in open space with cluster families; `SpaceAsteroid` is a `Damageable` with a real ore payload, so any drill or weapon mines it. Ore pool covers Iron, Nickel, Silicon, Cobalt, Gold, Platinum and Ice.
   - Mining ships need no special type - a grid with a `GridDrill` and cargo is one, the same "no bespoke entity" rule the rail rework applies.
   - **Bug that hid this:** the keep-out margin (`radiusKm * 2`) exceeded the spawn ring, so nothing ever spawned inside a planet's frame. Keep-out is now a flat surface clearance, which is what the rule actually meant.
   - **Implementation note:** asteroid colliders MUST be convex - they move, and non-convex mesh colliders are ignored by sweeps and by other non-convex colliders.
   - **Scale rule:** planets are only 6-8 km in radius, so rocks are 3-11 m. Anything larger reads as a moon rather than as minable, and remesh cost grows with the cube of the radius.
   - ~~Rocks are voxel bodies you tunnel into, not props you break~~ *(11.27.0-dev)* - `AsteroidVoxelBody`, stone with interior ore veins, carved by the normal mining tools.
   - ~~Smooth iso-surface rocks with varied shapes and planet materials~~ *(11.28.0-dev)* - meshed by the planets' own `SurfaceNetsJob`; ellipsoid stretch, noise and gouges so they are not all spheres.
   - Open: dedicated asteroid-only ores, and richer rocks further from the sun.

4. **Satellite Network** - ~~scan planets for resource deposits~~ *(11.21.0-dev)* - **PARTIALLY COMPLETE**
   - `SatellitePayloadKind.ResourceScanner` maps deep ore deposits within 6 km of the satellite's ground track; results feed the payload console and the `L` logistics map. Research: `Orbital Prospecting`. Authored by setup step 84.
   - **Design rule:** surveys from the SATELLITE's position, not the player's - surveying under the player would make the satellite a middleman for the hand scanner.
   - **Disclosure rule:** the map reveals only surveyed deposits, never the whole field.
   - **Design rule:** the scanner is a survey instrument with no weather hardware, so it is not a strict upgrade of the other payloads and does not retire them.
   - Open: relay power or data between worlds - needs the interplanetary power/data layer that does not exist yet.

5. **Interplanetary Cargo Rocket** - ~~schedule launches between planets~~ ~~carry bulk resources~~ *(11.24.0-dev)* - **COMPLETE**
   - `CargoLaunchPad` (named SEND/RECEIVE mixed-manifest launches and bounded network handoff), `CargoFlightRegistry` (central flights), `CargoPadHud` (console + flight board), and `WorldStatePersistence` (item-ID manifests and saved handoff mode). Setup step 91; manifests shipped in 18.22.0 and handoff in 18.23.0.
   - **Scope rule:** implemented as PADS, not a rocket vehicle. Grids already fly to orbit; a second non-grid flying entity is the split the rail rework is removing. See item 1.
   - **Simulation rule:** flights live centrally, not on pads, because a flight outlives its endpoints' loaded state.
   - **Safety rule:** missing pad, full hold and partial delivery all hold or retry - cargo is never silently destroyed.
   - ~~Open: multi-item manifests.~~ *(18.22.0: flights carry mixed item stacks and preserve them through save/load.)* ~~Open: route receiving-pad cargo onward into train or drone logistics.~~ *(18.23.0: opt-in bounded handoff to a nearby LOAD station or Provider/Buffer chest.)*

#### Improved Features

6. **Star Map UI**
   - Visual map of the solar system.
   - Shows known resources per body.
   - Plan routes for rockets and drones.

7. **Atmospheric Entry / Landing**
   - Rockets descend to planetary surfaces.
   - Landing pads required for safe touchdown.

#### Code Improvements

8. **Scene/Zone Streaming** - ~~load planets, orbits and asteroid fields as separate zones~~ ~~persistent base state across zone transitions~~ *(11.29.0-dev)* - **COMPLETE**
   - Chunk streaming, `ChunkStorage` terrain persistence and body-anchored placed blocks already existed; 11.29.0 added the missing half - production that survives the player leaving, via `OfflineClock` catch-up.
   - **Cost rule:** catch-up on wake, never background ticking. Cost is zero while away and does not scale with how much the player has built.
   - **Clock rule:** the saved cosmic clock is the only valid time source across a session boundary.
   - **Balance rule:** offline is 45% of live, capped at 12 h, so presence always beats absence.
   - ~~Open: static Biofarm oxygen catch-up.~~ *(18.24.0: saved process state settles capped oxygen production on wake, consuming available biomass and piped water.)* ~~Open: stationary refinery catch-up.~~ *(18.25.0: Oil Refinery and Distillation Plant settle saved batches with existing recipe/tank rules.)* ~~Open: GridBiofarm catch-up.~~ *(18.26.0: grid-block oxygen, water, biomass and service clock save and settle on wake.)*

9. **Interplanetary Save Data** - ~~save orbital stations~~ ~~asteroid positions~~ ~~rocket schedules~~ ~~save schema v2~~ *(11.30.0-dev)* - **COMPLETE**
   - Orbital stations already saved as Keplerian elements (11.13.0), cargo schedules in 11.24.0, and asteroid positions are DERIVED from the world seed so saving them would be wrong, not missing.
   - Schema v2 adds `SaveData.schemaVersion` plus a migration hook; legacy saves read as v1 and migrate in place.
   - **Safety rule:** a failed load must never be written back. Autosave previously overwrote unreadable-but-recoverable worlds with an empty one.
   - **Recovery rule:** the `.previous` sidecar the atomic save already maintains is now actually read on a failed primary load.
   - ~~Open: a player-facing restore of the previous atomic snapshot from the menu.~~ *(18.27.0: validate and confirm before replacing the current save; retain it as rollback.)*

---

### 6.7 Version 5.1.0 — Interplanetary Age (MAJOR)

**Goal:** Turn the player into a multi-world industrial empire.

#### New Content

1. **Planetary Base Kits**
   - Deployable starter base modules for new worlds.
   - Includes power, life support, storage, and landing pad.

2. **Nuclear Fission — Uranium Reactor**
   - Uranium processing, fuel rods, reactors, waste.
   - High risk / high reward.
   - Unlocked by rare isotopes from volcanic worlds / asteroid belts.
   - Reactor is a large container-style block inspired by compact molten salt designs.
   - Reactor itself is shielded; radiation only leaks if radioactive waste storage overflows.

3. **Thorium Reactor & Thorium Material**
   - New late-game reactor fuel: thorium.
   - Thorium is more abundant than uranium and more efficient per rod.
   - Recipe unlocks after advanced nuclear research.
   - Produces far less radioactive waste than uranium.

4. **Radioactive Waste System**
   - Uranium reactors produce radioactive waste.
   - Thorium reactors produce a much smaller amount of lower-radioactivity waste.
   - Waste must be stored in radiation-sealed containers.
   - Overflowing waste causes radiation leakage around the reactor.

5. **Radiation-Sealed Container**
   - Block for safely storing radioactive waste.
   - Has limited capacity.
   - Must be kept near the reactor or transported to storage.

6. **Radiation Sealing Block**
   - Special grid block used to build shielded reactor rooms.
   - Reduces radiation passing through walls.
   - Required for safe large-scale nuclear power.

7. **Radiation Damage**
   - Players exposed to high radiation take damage over time.
   - Hazmat suit and radiation armor upgrades reduce exposure.
   - Geiger counter shows current exposure level.

8. **Heat System for Grids** *(shipped 9.29.0-dev to 9.31.0-dev: block temperature, thruster self-heat and plume heating, thermal damage, and in 9.31.0 every machine is an `IHeatSourceBlock` (hydrogen engines, portable reactors, furnaces, maritime engines and generators, exhaust stacks with a real gas plume) and every block family has its own heat tolerance shown in tooltips and panels)*
   - Every grid block has a heat tolerance value shown in its description.
   - Engines, thrusters, reactors, and exhaust pipes generate heat.
   - Thruster nozzles and side surfaces heat nearby blocks.
   - Maritime engines produce significant heat.
   - Blocks take damage or fail when heat tolerance is exceeded.

9. **Heatshield Block**
   - Special block with extremely high heat tolerance.
   - Used to protect grids during atmospheric entry and near reactors/thrusters.

10. **Atmospheric Entry Heat**
    - Ships entering atmosphere at high speed heat up based on velocity and atmospheric density.
    - Cockpit UI shows heat warning: green, yellow, red.
    - Ship blocks take damage if heat exceeds tolerance.
    - Heatshield blocks and shallow entry angles reduce risk.

11. **Cockpit Heat Indicator** *(9.30.0-dev: the cockpit environment line shows hull band and peak plate temperature in degrees, green/amber/red, once the hull is warm)*
    - Shows current external heat in degrees.
    - Green = safe, yellow = approaching limit, red = taking damage.
    - Linked to ship thermal state and armor heat tolerance.

12. **Player Heat UI** *(9.30.0-dev: shipped as the suit TMP strip driven by `PlayerSuitThermal`; damage threshold marker moves with installed Heat Tolerance tiers)*
    - Shows player temperature in degrees.
    - Green/yellow/red indicator.
    - Excessive heat causes damage over time.
    - Heat tolerance armor upgrades raise the safe threshold.

14. **Concealed-Space Atmosphere & Exhaust Simulation** *(shipped 9.32.0-dev on the 6.12.0 foundation: `GridRoom` tracks trapped waste heat and exhaust as its own atmosphere, `ThermalService.ReportWasteHeat` feeds it from every running machine, a blocked-in exhaust stack dumps its stream into the volume instead of the sky, an engine resolves its combustion air through one shared `CombustionAirRules` contract — piped O₂, compartment air, or an open intake side on a breathable world — and the new `GridExhaustScrubber` pumps heat and foul gas overboard while the new `GasVent` destroys the gas at the end of a run — with the follow-up round's hookups and readouts shipped too, and the deferred ventilation balance closed by 9.33.0-dev)*
    - Enclosed/concealed volumes (engine rooms, tanks, caves sealed by blocks) track their own gas composition. *(done: `GridRoom.HeatLoadC` / `ExhaustHeatC` / `TemperatureC`, solved energy-first against the volume's own heat capacity and hull)*
    - Exhaust gas pumped into a concealed space **heats the space up**; beyond a threshold it damages and destroys surrounding blocks (engine rooms need ventilation, not just a pipe). *(done: the compartment's air is what the blocks inside it slew toward, and `ThermalRules.RoomDamageHeatC` at 260 °C above the outside air is where the volume starts consuming its own contents; plumes are suppressed and stacks superheat when blocked in)*
    - Burning engines **deplete the room's oxygen**; below the critical O₂ fraction engines stall (no combustion air) and the player **cannot breathe** inside the space (links into the player oxygen/breathing system). *(done for engines: `GridRoom.DrawCombustionOxygen`, `PressureRules.SupportsCombustion`, stall below `CombustionAirMinAtm`; the suffocation path stays on the existing 9.27.0 breathable-room rule, which the engine can never push under)*
    - An engine picks **one** intake: a plumbed oxygen line owns the intake exclusively, a sealed compartment burns its own air at 10 percent down, and an unenclosed engine on a breathable planet breathes through the open cell on its facing side at up to 25 percent down. What a **dry piped line** costs is the player's call — the panel's FALLBACK ON / STRICT switch either lets the engine drop back to room or planet air at that source's price, or holds it to the line and stalls with `O2 LINE EMPTY`; the setting is per-engine and saved with the block. *(done: `CombustionAirRules.Resolve(block, airIndependent, pipeConnected, pipeCanFeed, bufferHasOxygen, allowFallback)`, `GridMaritimeEngine.TickOxygen`, quality multiplied into `node.MaxTorque`)*
    - Exhaust is a **product, not a tax**: a run can be terminated in a `GasVent` that destroys whatever arrives (draft when unpowered, extractor when powered) so a sealed engine room can pump its foul gas out without owning a vessel big enough to hold it. *(done: `Scripts/Gas/GasVent.cs`, `GridGasNetwork.FillGasFrom` storage-then-vent, `GridExhaustPipe` tap fills tanks first and spills the rest to the vent)*
    - Synergies: Closed-Cycle AIP modules ignore room air entirely (closed-loop subs), radiators dump room heat, quality-of-life goals: vents/fans/bulkhead doors that exchange gas between concealed spaces and atmosphere. *(done: AIP skips the room model completely, Super-Cooler Radiator Jackets dump into the compartment, bulkhead vents already swap oxygen, an open hatch vents heat for free, and a vent set into a compartment moves gas from the pipes into that room's air; dedicated fan throughput tuning remains optional)*

13. **Nuclear Warheads & Heavy Ordinance**
    - Craftable nuclear warheads for grid-mounted missiles.
    - Massive blast radius and radiation zone.
    - Anti-installation weapon for late-game threats.
    - Requires secure storage and launch authorization.

15. **Exo-Alloys & Advanced Components**
    - Alloys requiring resources from multiple worlds.
    - Example: titanium + nickel + rare earths → aerospace alloy.

16. **Mass Driver / Orbital Cannon**
    - Launch cargo containers between worlds without rockets.
    - Late-game high-throughput logistics.

17. **Warp Gate Prototype**
    - Experimental travel to distant star systems.
    - Endgame expansion hook.
    - *(12.38.0-dev ships the interplanetary prototype: `GridWarpGate`, paired by code, aperture transit to the partner's rendezvous; authored by Setup Step 98. 12.39.0-dev starts the successor: player-built portals, authored by Setup Step 99. 12.40.0-dev adds explicit multi-endpoint portal routing. Interstellar pairing remains open.)*

18. **Coordinate Jump Drive**
    - Charged faster-than-light grid block for known beacons, destinations, and validated safe coordinates.
    - Range and energy cost scale with grid mass, cargo, installed drives, damage, gravity depth, and desired accuracy.
    - Destination preview reports charge, cooldown, arrival error, obstruction, territorial risk, and reserve power.
    - Can be included as approved legs in recorded Autopilot routes.
    - Safety prevents jumps into occupied volumes, prohibited gravity depths, or destinations without a valid arrival corridor.

19. **Planetary Forge / World Builder**
    - Late-megastructure that lets the player **craft a new planet or moon**.
    - Costs an immense amount of resources and sustained gigawatts of power.
    - The player chooses the new body’s type (barren, ice, volcanic, etc.) and a **limited, non-overpowered resource signature**.
    - Resource signature rules prevent cheating:
      - Maximum one rare resource type per forged body.
      - Rare resource yield is lower than natural bodies.
      - Body size is smaller than natural equivalents.
    - Creates a permanent new zone in the star system.
    - Purely additive — does not replace exploration or trivialize scarcity.

#### Improved Features

19. **Empire Dashboard UI**
    - Overview of all bases, production rates, and cargo routes.
    - Alerts for low stock or bottlenecks on any world.

20. **Save Schema v2 Final**
    - Full persistence for planet-aligned rotation, multi-world grids, orbital cargo, empire state.

#### Code Improvements

21. **Save Migration Pipeline**
    - Automatic v1 → v2 migration.
    - Versioned save serializers.

22. **Distributed Simulation**
    - Dormant worlds simulate at reduced tick rate.
    - Active world runs full simulation.

23. **Nuclear & Radiation Service**
    - Tracks fallout zones from warheads and reactor meltdowns.
    - Radiation affects player, enemies, and crops over time.

24. **Thermal Simulation Service**
    - Tracks heat generation, dissipation, and damage for grid blocks.
    - Heat maps for thrusters, engines, reactors, exhaust pipes.
    - Atmospheric reentry heat curves.

---

### 6.8 Version 5.2.0 — Architect Era (MAJOR)

**Goal:** Let fully established Crusader Orders reshape stellar systems without trivializing exploration, bosses, or logistics.

#### New Content

1. **Dyson Sphere / Solar Swarm Construction**
   - Multi-stage megastructure constructed around the system sun.
   - Partial stages operate as a solar swarm before complete enclosure.
   - Produces immense scalable energy based on stellar luminosity and completed coverage.
   - Requires orbital factories, automated launches, heat-resistant materials, beam relays, and multi-world logistics.
   - Final stages require unique Boss Relic Cores and Architect-era research.

2. **Star Builder / Stellar Forge**
   - Creates or stabilizes a custom star under strict mass, luminosity, spacing, and safety limits.
   - Requires exotic matter, massive sustained power, and relic knowledge from multiple epic bosses.
   - Cannot replace or erase inhabited stellar systems.

3. **Megastructure Control UI**
   - Star-map construction overlay showing orbital lanes, coverage, delivery status, projected output, structural risk, and missing relic requirements.
   - Every stage exposes clear material and energy bottlenecks.

4. **Architect Relic Research**
   - Dedicated research chain consuming guaranteed Griffin/Roc, Ifrit, Leviathan, and Basilisk-class relics where appropriate.
   - Research UI previews which boss unlocks each requirement.
   - Relics are progression keys and are not consumed by unrelated routine crafting.

#### Code Improvements

5. **Stellar Megastructure Service**
   - Distributed stage simulation, construction scheduling, output calculation, damage state, and orbital save data.

6. **Boss Progression Registry**
   - Tracks first kills, repeat kills, guaranteed relic rewards, unlocked research gates, and multiplayer participation credit.

7. **Save Schema v2**
   - Persists custom stars, Dyson construction stages, orbital station families, boss progression, and relic-gated research.

---

## 7. Code & Architecture Improvements (Cross-Cutting)

These improvements run parallel to feature work and raise the quality floor of every release.

### 7.1 Performance

> **Audit:** the live system map, the dead-code list and the ranked cost table live in [`SYSTEMS.md`](SYSTEMS.md) *(18.17.2-dev, corrected 18.17.3-dev, dead code retired 18.17.4-dev)*. Read it before adding a script: it names the owner of every system and the six open items the audit left.

1. **Object Pooling Everywhere**
   - Items on belts, projectiles, particles, drones.

2. **Chunk Simulation Culling**
   - Machines outside player range sleep.
   - Configurable simulation radius.

3. **Burst/Job System**
   - Use Unity Jobs for belt updates, fluid networks, pathfinding.

### 7.2 Modularity

4. **Plugin Architecture**
   - Define clear interfaces: `IPowerNode`, `IItemTransport`, `IMachine`.
   - New machines should be addable without touching core code.

5. **Event Bus**
   - Replace scattered `Action` wiring with a typed event bus.
   - Reduces coupling.

### 7.3 Tooling

6. **Editor Windows**
   - Recipe validator.
   - Machine balance simulator.
   - Tech tree visualizer.

7. **Automated Build Checks**
   - Compile tests for editor scripts.
   - Scene reference validator.

### 7.4 Voxel Engine Setup Workflow (Non-Destructive)

Every prefab, recipe, item, and research node added by this roadmap must be generated through `Tools > Voxel Engine > Voxel Engine Setup`.

1. **Create if missing** — if a prefab/recipe/item/research node does not exist, the wizard creates it.
2. **Preserve user edits** — if it already exists, the wizard updates links and connections only.
3. **Never overwrite balance values** — power output, crafting cost, health, and other numeric fields are never reset.
4. **Idempotent runs** — running the setup step multiple times produces the same result.
5. **Versioned steps** — each major feature gets its own step number in the wizard.
6. **Clear console logging** — every change is reported so the team can verify nothing was lost.

This rule applies to:
- Factory blocks (conveyors, chutes, machines, lights).
- Grid blocks (screens, armor, sloped blocks, weapons).
- Vehicles and grid weapon prefabs.
- Ruined structure prefabs.
- Recipes, items, and research nodes.

### 7.5 Quality of Life

8. **Universal Undo/Redo**
   - For building, mining, recipe changes.

9. **Tutorial System**
   - Contextual hints, not walls of text.
   - Tracks player progress.

10. **Accessibility**
    - Colorblind-friendly indicators.
    - ~~Adjustable UI scale.~~ *(17.17.0-dev)* — one height-anchored law in `UiScaleSystem`, exposed as Auto / Small / Normal / Large / Custom in Settings - Interface.
    - Subtitle support for audio cues.

11. **Theme-Agnostic UI Components**
    - All new UI panels must derive from `ThemedPanel`.
    - Hard-coded colors are forbidden; use theme tokens only.
    - Per-block overrides are optional and documented.

12. ~~Top-Left World Inspection Overlay~~ *(18.18.0-dev)*
    > Completed by extending `UI/WorldInspectionHud` with `PlayerInteractionTool`'s cached target and compact machine, power, storage, and tank summaries; no setup step was required.
    - Shows the name and type of the block, machine, item, creature, vehicle part, voxel material, or world object under the crosshair.
    - Terrain inspection reads the active voxel world and displays the actual material, hardness, and required mining tier instead of the world bootstrap object name.
    - Hovering inventory items displays name, category, stack size, total mass, and tool durability.
    - Displays relevant integrity, power, operating state, inventory throughput, conveyor/chute occupancy, distance, faction, hazard, or creature disposition.
    - Uses animated fade/slide transitions and never captures pointer input.
    - Future definition interfaces can provide richer custom rows without coupling the overlay to every system.

---

## 8. Player Experience Loop (The “Feel” Target)

To make players love the game, every session should hit this loop:

```
Discover need → Design solution → Build it → Power it → Watch it run →
Discover bottleneck → Optimize → Unlock next tier → Repeat
```

### Emotional Beats

| Phase | Emotion | How We Deliver |
|-------|---------|----------------|
| Boot | Wonder | Beautiful planet, slick menu |
| First sky | Awe | Blue atmosphere fading to starfield |
| First craft | Competence | Clear hand-crafting, tactile UI |
| First machine | Power | Animation, sound, lights |
| First belt line | Satisfaction | Items flowing, no friction |
| First automation | Pride | Base runs while exploring |
| First storm survived | Relief | Turbines spinning faster, base intact |
| First ruin found | Intrigue | Rusted blueprint core inside |
| First enemy repelled | Adrenaline | Turret fire, sparks, debris |
| First train | Scale | Long-distance connection |
| First orbit | Awe | Silent black space, curved planet below |
| First rocket | Triumph | Cinematic launch |
| First custom planet | Godlike | World forge activation |

---

## 9. Added Roadmap Requirements — Save Safety, Mobility & Multiplayer

### 9.1 Player Save Safety — ✅ COMPLETED
- Player position is captured only while the player object, Inventory, and a valid planetary/space position still exist.
- A missing player record is ignored safely and is never interpreted as a static block position.
- Invalid player coordinates now fall back to a safe bed/world/body spawn without overwriting the last known-good save.
- **10.0.0-dev:** the stored chunk payload is the whole chunk. `Voxel` is a three-byte struct (`density`, `material`, `waterLevel`) and the store wrote and read two bytes per voxel — a leftover from before 9.16.0 — so a third of every stored chunk (z-major slices 23-33) was never on disk, with the CRC covering the truncation so nothing ever complained; on load that third kept whatever the recycled chunk held, which is the speckled terrain above and the hole the player fell through. The payload is now sized from `UnsafeUtility.SizeOf<Voxel>()`, `RestoreInto` refuses a short payload, and `RegionFile` V4 plus identity format 2 quarantine every pre-fix store instead of reading it.
- **9.59.0-dev:** a placed block is saved the same way its owner is — a body anchor (`hasBodyAnchor` / `anchorBody` / `anchorLocalX/Y/Z`, additive) resolved through the body on load, with the scene coordinate kept as the fallback and the diagnostic; the per-body chunk store writes a `store.json` identity (seed, radius, base height, sea, continent/mountain scale, body name) and quarantines stored chunks that belong to another field instead of loading them into this one.
- **9.58.0-dev:** the saved pose is written as a body anchor (`hasAnchor` / `anchorBody` / `anchorLocalX/Y/Z`) instead of a raw scene coordinate, so it survives a rebase, a frame switch and a warp; a scene position inside a celestial body is refused whatever the active frame is; the cosmic clock is saved and restored before any cosmic coordinate is resolved; and the floating origin is re-anchored only for a position that is clear of every body, with the frame and the voxel streamer re-pointed at the ground the player lands on.
- **6.14.7-dev:** `WorldStatePersistence.RestorePlayer` validates saved player position and rotation before touching the live player transform, restores inventory at the safe fallback when needed, and logs the recovery as non-destructive.
- **6.80.3-dev:** `PlayerSpawner` now validates the complete player volume for water on fresh, bed, saved, and respawn targets; wet candidates stream/search for dry terrain while control is disabled. PlayerController also gains capped uphill terrain assistance and post-move footing recovery to prevent mountain-mesh penetration. Unity testing confirmed this behavior works in Unity.

### 9.2 Ice Friction — ✅ COMPLETED
- Ice surfaces use low-friction physics for players, static loose blocks, and movable Grids.
- **6.21.0-dev:** Player movement detects solid Ice voxels underfoot and applies low-friction, reduced-steering movement on ice.
- **6.21.1-dev:** Physical dropped items use low Rigidbody damping and delayed settling on ice, and movable Grids reduce dampener/angular braking while touching Ice.
- **6.21.2-dev:** Movable Grids keep gravity active for a short grace period after ice contact, dampen only tangent drift during that recovery, and fall back toward the planet instead of hanging upward after tilting off ice. Current ice-friction scope is complete after Unity Unity validation.

### 9.3 Jetpack Families — 🛠️ WORKING ON
- Add two dedicated jetpack equipment slots.
- Hydrogen boost pack: Shift activates a boost; hydrogen-only flight remains possible with no power draw.
- Atmospheric jetpack: atmospheric propulsion role.
- Hybrid jetpack: atmospheric plus ion operation using power only.
- **6.22.0-dev:** Added `PlayerEquipment` with two jetpack slots, `JetpackItem` data assets for Hydrogen Boost / Atmospheric / Hybrid families, quick-equip from the active hotbar stack, Step 12 item/recipe generation, and PlayerController flight gating/speed modifiers from equipped jetpacks.
- **6.22.1-dev:** Jetpack slots now appear in the Inventory UI and persist through save/load via an additive player save field.
- **6.22.2-dev:** Jetpack slot UX polish: shift-click from hotbar/backpack equips into the first free slot, shift-click from equipment returns to inventory, the Sort button is removed from equipment slots, the Jetpack Bay panel has an ONLINE/EMPTY visual state, and flight mode shuts off immediately when the last usable jetpack is removed.
- **6.22.3-dev:** Jetpack Bay no longer uses a heavy boxed frame, the ONLINE/EMPTY pill sits beside the title on the left, drag/drop slot changes refresh immediately, and Hydrogen Boost Pack sprint boost has a short subtle spool-up. **6.72.0–6.73.0-dev:** Fuel/power accounting shipped. **6.73.0:** refillable Hydrogen Canisters (fill from world H₂ Gas Tanks); H₂/Hybrid packs auto-recharge from inventory canisters at ≤10% fuel; Charged Cells for power packs; Jetpack Bay fuel bar; empty-pack flight cut. **6.80.0-dev** adds the dedicated Armor Station plus a separate timed Armor Upgrade Station: Mobility Servos (jetpack speed +6%/tier, fuel drain −6%/tier), Heat Tolerance / Radiation Shielding / Oxygen Efficiency / Impact Padding (5 tiers each), and Hazmat sealing. Installation runs from 30 seconds at T1 to 150 seconds at T5/Hazmat; Unity validation confirmed the complete armor-station flow in 6.80.4-dev.

### 9.4 Cryobeds, Offline Survival & Oxygen — ✅ COMPLETED (6.28.0-dev)
- Add static and Grid cryobed items/blocks.
- An offline player requires an active cryobed or oxygen-rich environment.
- If oxygen depletes or no valid offline-survival condition exists, the player dies.
- **6.23.0-dev:** Added static `Cryobed` and grid `GridCryobed` blocks, setup-generated items/recipes in Steps 11 and 12, right-click spawn/offline-survival anchor claiming, and basic grid screen data text.
- **6.26.1-dev:** Cryobeds now expose availability state; static cryobeds get setup-generated power draw, grid cryobeds report power/oxygen availability, and the death screen lists only currently available cryobed choices.
- **6.26.2-dev:** Added a right-click Cryobed Control UI with status, power/oxygen estimates, rename, claim, remove ownership, and transfer placeholder controls. Death-screen entries now use cryobed names and component availability text.
- **6.26.4-dev:** Fixed claim behavior so cryobeds can be owned before power/oxygen is available, preserved ownership on multiple cryobeds, persisted cryobed names/ownership/oxygen, prevented numeric name input from triggering hotbar actions, and made Grid Cryobed availability require oxygen piped into its internal buffer via variable gas ports.
- **6.24.0-dev:** Added Space Helmet and Oxygen Tank equipment items/recipes, Life Support equipment slots in Inventory, save/load for helmet/tank slots, and underwater oxygen reserve/drain reduction when helmet+tank are equipped.
- **6.24.1-dev:** Equipment UI now places Jetpack Bay and Life Support side-by-side to preserve backpack room, removes extra hint text, and activates underwater oxygen drain using head-underwater/deep-swim checks.
- **6.26.6-dev:** Made cryobed UI live-ticking with oxygen tank visual (fill %, color cues), fixed linked spawn name resolving to actual cryobed name, and fixed world spawn fallback 0,250,0 bug by persisting final grounded spawn.
- **17.4.0-dev:** Offline death is a world rule, default on. *(See Changelog.)*
- **6.28.0-dev:** Completed offline survival: new `OfflineSurvivalService` saves UTC logout time/pos/cryobed to `offline_state.json` on every save/quit, on next login computes offline hours (clamped 0-720h, <2 min ignored), consumes `offlineOxygenPerHour * hours` from claimed `GridCryobed.oxygenStored` (or checks `Cryobed.IsPowered + HasOxygenEnvironment` for static), checks oxygen-rich environment (powered biofarm producing within 10 m, O₂ tank >5-10 L within 6-7 m, powered cryobed with O₂ within 6 m) when no claimed cryobed, and kills player offline (clears bed spawn, triggers `Die()` with feedback HUD showing reason) if O₂ depleted / no power / no O₂-rich env / cryobed destroyed. Room O₂ for static cryobed now checks nearby biofarm/tank/cryobed via `Cryobed.IsOxygenRichAt()` instead of always true.

### 9.5 Passive Oxygen Generation — ✅ COMPLETED (6.27.0-dev) + PATCHES 6.27.1 & 6.27.2
- Add an expensive Biofarm / oxygen garden system that passively generates oxygen over time.
- The Biofarm should require power, water, biomass or plant inputs, and enough physical space to prevent cheap oxygen spam.
- Static and Grid variants should connect to gas pipes and feed oxygen tanks, cryobeds, life support rooms, and future airtight spaces.
- Output should be slower than industrial H2/O2 generation but reliable, renewable, and useful for offline survival infrastructure.
- **6.27.0-dev:** Added static `Biofarm` (`Building/Biofarm.cs`) and grid `GridBiofarm` (`GridSystem/GridBiofarm.cs`) blocks: 65-70 W, 0.18-0.20 L/s water, 0.55 O₂ L/s, 45s per biomass, 260 L O₂ buffer + 180 L water buffer, biomass auto-pull from cargo/item pipes, water from liquid pipes/tanks, O₂ push via gas pipes into tanks/cryobeds. Added `Biomass` compressed crop item + recipes, premium UI panels (`MachineUIs.BiofarmPanel` / `GridBlockUI BiofarmPanel`), interaction via `PlayerInteractionTool`, non-destructive setup in Steps 11+12 (`Item_Biomass`, `Block_Biofarm`, `GItem_Biofarm` + port markers), research wiring into `res_farming` + `res_gas_processing`, and anti-spam via large prefab scale + triple input + slow rate.
- **6.27.1-dev:** Fixed grid biofarm UI not opening (missing from `GridBlockHasUI`), added variable ports on all biofarms like grid tanks (`GridTankVariablePorts` for liquid+gas on `GridBiofarm` + `GridH2O2Generator`, port markers for gas+liquid, visual arms in `WaterPipe`/`GasPipe` for both static `Building.Biofarm` and grid `GridBiofarm`), and fixed vertical pipe connection on land (`PipeAdjacency` vertical tolerance 0.65m, `IsPlacementValid` allows thin stacking blocks to ignore terrain for vertical shafts).
- **6.27.2-dev:** Enforced pipe-only water for biofarm (removed adjacent-tank cheat + voxel water fallback, now requires nearby `WaterPipe` whose network has a `WaterTank`), fixed diagonal pipe connections on grid and land by switching `PipeAdjacency` to Euclidean `sqrt(other1²+other2²)` checks for all axes (prevents diagonal with both offsets 0.5), and fixed grid ghost port not committing (added `GridBiofarm` to `TryGetGridTankVariablePortSnap` / `IsMatchingTankBlockForPipe` in both `BuildSystem` and `GridBuilder`, ensured `EnsureGridTankPorts` creates gas+liquid fixed ports and variable `Port_*_V` ports persist via `WorldStatePersistence`).

### 9.6 Multiplayer — SUPERSEDED BY SECTION 1 — 🚧 IN PROGRESS
- Live plan, status and open scope: **section 1, Multiplayer Strategy**. Milestones 1-11 are shipped; milestone 12 (dedicated server) is open.
- This is the final roadmap milestone after all single-player systems are complete.
- Support self-hosted server creation on Windows and Linux.
- Support LAN discovery/connection and direct connection to self-hosted servers.
- ~~Add player teams with invitations and team-only interaction permissions for Grid blocks and static blocks.~~ *(14.33.0-dev & 18.9.0-dev - `TeamRegistry` + `TeamsPanel` + `SharedOwnership` across grids, static blocks, tiered base pieces, Code Locks, Cryobeds, and turrets)*
- Add pirate and merchant NPC roles.

### 9.7 World Management, Autosaves & Item Limits — ✅ COMPLETED
- Add three visible autosave slots in the Saves panel, with safe load/restore flow.
- Add Edit World for non-generation settings only: world name and dropped-item limit.
- Default maximum active physical dropped items is 1000 and must be configurable in both Create World and Edit World.
- Conveyor packets are separate from physical dropped items, are protected from dropped-item despawn/limits, and must be optimized independently for dense factories.
- Main-menu world cards: primary Play button; Edit and Saves controls together; Clone and a smaller Delete control stacked beside them.
- **6.15.0-dev:** Background autosaves now rotate into three visible slot files, the Saves page exposes restore controls with current-save backup, Edit World safely renames the folder and updates dropped-item limits only, and save cards use the requested management layout.
- **6.15.1-dev:** Unity compile cleanup fixed the `WorldStatePersistence` local-name collision and replaced the remaining deprecated runtime `GetInstanceID()` calls with `GetEntityId()`.
- **6.16.0-dev:** World settings now also include inventory/container weight multipliers, the default physical drop limit is 1000, and drop-limit warning toasts protect players from silent physical-drop culling.
- **6.16.1-dev:** Ship Control search compile fix, autosave slots now fully hide when collapsed, and the default autosave cadence is 5 minutes.
- **6.17.0-dev:** Manual drops above the physical item limit now show a per-world confirm/deny void warning with a remembered show-warning checkbox; confirmed over-limit drops void only the excess instead of blocking the action.

---

## Landscape and water validation still open
- [ ] 17.1.5-dev verify the camera effect is off above water and returns below the fractional surface
- [ ] 17.1.7-dev verify localized fill-front crest appearance/fade; fixture PASS does not validate shader appearance. Boat-wake acceptance is tracked under Open Scope (17.1.8-dev).
- [ ] 17.1.1-dev fresh-seed temperate biome coverage
- [x] User Unity conservation fixture pass *(16.0.0-dev)*
- [ ] Unity/Burst/HLSL compilation and conservation regression *(16.0.1-dev)*
- [ ] Fresh-seed biome coverage and mountain-region review *(16.0.0-dev)*
- [ ] Shoreline, thin-stream, pump/boat and save/reload acceptance *(16.0.0-dev)*
- [ ] Grass/streaming/fluid frame-time and texture-memory profiling *(16.0.0-dev)*

- [ ] 16.0.1-dev Editor profiling, shoreline acceptance and existing floating-scenery repair
