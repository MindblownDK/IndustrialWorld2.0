// Assets/Scripts/VoxelEngine/Persistence/WorldStatePersistence.cs
//
// Saves dynamic world state (player, placed blocks, containers, transport packets,
// and active factory processing) to a JSON sidecar next to the world's region files.
//
// Strategy:
//   - Placed blocks are identified at spawn time by their BlockItem (so we can reconstruct
//     by Instantiating the same prefab and re-applying tier/HP/contents).
//   - All ItemContainers are serialized as parallel lists of (itemAssetPath, count, durability).
//   - Player position + inventory live in their own SavedPlayer block.
//   - Save fires on quit/sceneUnload + when explicitly requested.
//
// Asset-path serialization: we use the item's AssetDatabase path in editor; in builds we
// fall back to ItemDefinition.itemId — for that to work, you must store every craftable
// item asset in Resources/ (or accept that builds lose items not in the registry).
// For now we use AssetDatabase + a Resources scan to remap on load.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Unity.Mathematics;
using VoxelEngine.Building;
using VoxelEngine.Building.Tiered;
using VoxelEngine.Crafting;
using VoxelEngine.Items;
using VoxelEngine.GridSystem;
using VoxelEngine.Networking;
using VoxelEngine.Research;

namespace VoxelEngine.Persistence
{
    public class WorldStatePersistence : MonoBehaviour
    {
        public static WorldStatePersistence Instance { get; private set; }

        /// <summary>17.26.1-dev - THE WORLD IS BEING TORN DOWN.
        ///
        /// A scene change away from the world (SAVE &amp; QUIT, a failed join, a dropped
        /// session) destroys scene objects in an arbitrary order. Grids take their
        /// blocks down with them, so a save that runs after the unload has begun
        /// scans a half-empty world and writes those counts over the real file -
        /// which is exactly how a base that survived the player's own SAVE &amp; QUIT
        /// came back as "0 grids + 0 blocks" the next session. The paths that decide
        /// to leave the world raise this flag after they have written their own full
        /// save, so the teardown that follows can never write a hollow one.
        ///
        /// An application quit does NOT raise it: there the scene is still standing
        /// when the last save runs, and that save is the one the player needs.</summary>
        public static bool WorldTearingDown { get; private set; }

        /// <summary>Stop accepting saves: the world is on its way out of memory.</summary>
        public static void MarkWorldTearingDown(string reason)
        {
            if (WorldTearingDown) return;
            WorldTearingDown = true;
            Debug.Log("[WorldState] World teardown started (" + reason +
                      "); the last full save stands and no teardown snapshot will overwrite it.");
        }

        /// <summary>A world session is loading - saves are welcome again.</summary>
        public static void ClearWorldTearingDown()
        {
            WorldTearingDown = false;
        }

        // Item lookup cache for restore.
        private Dictionary<string, ItemDefinition>            _itemById   = new();
        private Dictionary<string, BlockItem>                 _blockById  = new();
        private Dictionary<string, TieredBlockDefinition>     _tieredById = new();
        private Dictionary<string, GridBlockItem>             _gridBlockById = new();
        private readonly HashSet<string> _missingSavedItemWarnings = new();

        private bool _loaded;
        private List<ResearchRankEntry> _researchRankCache = new List<ResearchRankEntry>();

        /// <summary>True once this world's additive research-rank field has been
        /// loaded (or the world is new/remote and has no local ranks to apply).</summary>
        public bool ResearchRanksReady { get; private set; }

        /// <summary>14.65.2 - true once the saved orbital clock has been applied (or
        /// there was nothing to apply). PlayerSpawner and the grid pose correction
        /// wait on this before trusting any body-relative coordinate.</summary>
        public bool CosmicClockSettled { get; private set; }

        /// <summary>14.65.2 - true once LoadAll has finished (success, failure or
        /// no-file). Load-order consumers poll this instead of racing Start().</summary>
        public bool LoadCompleted => _loaded;

        // 14.65.2 - grids whose anchored pose resolved before the cosmos was ready,
        // queued for a second-chance placement, plus the restored-grid death watch
        // (no-data-loss law, part two).
        private readonly List<KeyValuePair<GridEntity, SavedGrid>> _poseCorrectionQueue
            = new List<KeyValuePair<GridEntity, SavedGrid>>();
        private readonly List<KeyValuePair<GridEntity, SavedGrid>> _restoreDeathWatch
            = new List<KeyValuePair<GridEntity, SavedGrid>>();
        private float _restoreDeathWatchUntil = -1f;
        private float _saveTimer;

        // 17.26.0-dev - the same second-chance pose mechanism, for the two structure
        // kinds that never had one: static placed blocks and tiered construction
        // pieces. A missing base is almost always a POSE problem, not a missing
        // record - a body-anchored pose resolved against a cosmos that was still
        // building lands "far away off planet", and a piece that lands inside
        // geometry can die before anyone sees it.
        private readonly List<KeyValuePair<PlacedBlock, SavedPlacedBlock>> _placedPoseCorrectionQueue
            = new List<KeyValuePair<PlacedBlock, SavedPlacedBlock>>();
        private readonly List<KeyValuePair<PlacedTieredBlock, SavedPlacedTiered>> _tieredPoseCorrectionQueue
            = new List<KeyValuePair<PlacedTieredBlock, SavedPlacedTiered>>();

        /// <summary>The save object the ordinary restore sequence just applied. The pose
        /// correction pass needs it because a quarry matches its machine by POSITION -
        /// a block that only just moved onto its true pose must have its saved depth,
        /// phase, upgrades and output applied again, against the settled world.</summary>
        private SaveData _lastRestoredSave;

        /// <summary>
        /// Current save schema version. Bump this when the format changes in a way a
        /// loader must react to, and add a migration step in <see cref="MigrateSave"/>.
        /// </summary>
        private const int CurrentSchemaVersion = 2;

        /// <summary>
        /// Saves written before 11.30.0 carry no version and deserialize as 0.
        /// </summary>
        private const int LegacySchemaVersion = 1;

        /// <summary>
        /// Set when a load FAILED rather than finding no file. While true the autosave is
        /// suppressed, because writing a fresh empty save over a world we simply could not
        /// read is how a player permanently loses a base.
        /// </summary>
        private bool _loadFailed;

        /// <summary>14.45.0: the local-player block exactly as LoadAll read
        /// it. On a dedicated server (no live player to capture) SaveAll
        /// writes this back verbatim so the block never degrades.</summary>
        private SavedPlayer _carriedPlayerBlock;

        // Background autosave cadence now comes from GameSettings.AutosaveSeconds
        // (0 = disabled). Players change it live from the Settings → Saving tab.

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
            // 17.26.1-dev: a live persistence component means a live world, so any
            // teardown interlock left over from the session that just ended is stale.
            ClearWorldTearingDown();
        }

        private void Start()
        {
            BuildItemCache();

            // 14.23.0 - a world joined from the main menu has no local save to
            // restore; its machines, containers and dropped items all arrive
            // from the host. Reading the (empty, freshly wiped) join cache here
            // would only race the handshake. Single player is untouched: the
            // session is only a remote join when the player typed an address.
            var session = VoxelEngine.Menu.WorldSession.Instance;
            if (session != null && session.IsRemoteJoin)
            {
                CacheLoadedResearchRanks(null);
                _loaded = true;
                CosmicClockSettled = true;
                Debug.Log("[WorldStatePersistence] Remote join - world state comes from the host, skipping LoadAll.");
                return;
            }

            // Restore IMMEDIATELY so that PlayerSpawner sees the saved position when it polls.
            LoadAll();
        }

        private void Update()
        {
            int interval = VoxelEngine.Settings.GameSettings.AutosaveSeconds;
            if (interval <= 0) { _saveTimer = 0f; return; } // autosave disabled
            _saveTimer += Time.deltaTime;
            if (_saveTimer >= interval) { _saveTimer = 0f; SaveAll(writeAutosaveSlot: true); }
        }

        private void OnApplicationQuit()
        {
            // This is the last save of a real session - the scene is still standing
            // when quit handlers run.
            SaveAll();

            // 17.26.1-dev - and it is the LAST one. Everything Unity does after this
            // point destroys the scene piece by piece, and a save raised from one of
            // those objects would scan the ruins and write them over the world that
            // was just written in full. The interlock is what makes "the last save
            // wins" true for an application quit exactly as it is for SAVE & QUIT.
            MarkWorldTearingDown("application quit");
        }
        private void OnDestroy()
        {
            // Do not write during scene teardown: Unity may already have destroyed
            // the player Inventory, which previously replaced a valid save with a
            // player-less sidecar whose first block position was read as the spawn.
            if (Instance == this) Instance = null;
        }

        // ============================================================
        //                       ITEM CACHE
        // ============================================================
        private void BuildItemCache()
        {
            _itemById.Clear(); _blockById.Clear(); _tieredById.Clear(); _gridBlockById.Clear();
            // Runtime-safe asset cache: rely on Resources-visible assets only.
            // This avoids hard dependencies on editor-only assemblies from the runtime asmdef.
            void CacheItem(ItemDefinition item)
            {
                if (item == null || string.IsNullOrEmpty(item.itemId)) return;
                _itemById[item.itemId] = item;
                if (item is BlockItem block) _blockById[item.itemId] = block;
                if (item is GridBlockItem gridBlock) _gridBlockById[item.itemId] = gridBlock;
            }

            foreach (var item in Resources.LoadAll<ItemDefinition>("")) CacheItem(item);

            // The setup-authored catalog is the runtime-safe bridge for item assets
            // stored outside Resources. Without it, a portable battery/H₂ tank that
            // exists only inside a save can fail lookup at login and deserialize as an
            // empty stack even though its itemId and charge were saved correctly.
            foreach (var catalog in Resources.LoadAll<ItemPersistenceCatalog>(""))
            {
                if (catalog == null || catalog.items == null) continue;
                foreach (var item in catalog.items) CacheItem(item);
            }

            // Setup-generated content is frequently referenced by scene registries
            // without living under a Resources folder. Include every loaded asset so
            // editor and player builds resolve the same stable item IDs.
            foreach (var item in Resources.FindObjectsOfTypeAll<ItemDefinition>()) CacheItem(item);
            foreach (var catalog in Resources.FindObjectsOfTypeAll<ItemPersistenceCatalog>())
            {
                if (catalog == null || catalog.items == null) continue;
                foreach (var item in catalog.items) CacheItem(item);
            }

            // Retired item ids: a save written before an item was consolidated still names
            // the old id, and the asset behind it no longer exists. Alias the retired id to
            // its replacement so those stacks come back as the surviving item instead of
            // vanishing. An alias never overwrites a live id — if something still owns the
            // old id, that asset wins.
            foreach (var pair in ItemIdAliases.Retired)
            {
                if (_itemById.ContainsKey(pair.Key)) continue;
                if (!_itemById.TryGetValue(pair.Value, out var replacement) || replacement == null) continue;
                _itemById[pair.Key] = replacement;
                if (replacement is BlockItem aliasBlock) _blockById[pair.Key] = aliasBlock;
                if (replacement is GridBlockItem aliasGrid) _gridBlockById[pair.Key] = aliasGrid;
            }

            foreach (var def in Resources.LoadAll<TieredBlockDefinition>(""))
                _tieredById[def.family.ToString()] = def;
            foreach (var def in Resources.FindObjectsOfTypeAll<TieredBlockDefinition>())
                if (def != null) _tieredById[def.family.ToString()] = def;
        }

        /// <summary>Runtime item lookup by stable id (avatars, networking).
        /// Lazily builds the cache so it works before any save is loaded.</summary>
        public ItemDefinition FindItemById(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            if (_itemById.Count == 0) BuildItemCache();
            return _itemById.TryGetValue(itemId, out var item) ? item : null;
        }

        /// <summary>Cached catalog view backed by the single persistence id table
        /// (may include alias keys pointing at existing definitions; callers deduplicate
        /// by itemId when enumerating).</summary>
        public IReadOnlyCollection<ItemDefinition> AllItems
        {
            get
            {
                if (_itemById.Count == 0) BuildItemCache();
                return _itemById.Values;
            }
        }

        /// <summary>Copies the currently loaded research ranks into the manager's
        /// runtime dictionary. False means the world save has not settled yet.</summary>
        public bool TryCopyResearchRanks(Dictionary<string, int> destination)
        {
            if (destination == null || !ResearchRanksReady) return false;
            destination.Clear();
            if (_researchRankCache != null)
            {
                foreach (var entry in _researchRankCache)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.nodeId) || entry.rank <= 0) continue;
                    if (!destination.TryGetValue(entry.nodeId, out int current) || entry.rank > current)
                        destination[entry.nodeId] = entry.rank;
                }
            }
            return true;
        }

        /// <summary>Stores research changes in the additive world-save field and
        /// writes the world immediately when its load has completed.</summary>
        public void SaveResearchRanks(Dictionary<string, int> ranks)
        {
            if (ranks == null || Networking.NetworkSession.Mode == Networking.SessionMode.Client) return;
            var copy = new List<ResearchRankEntry>(ranks.Count);
            foreach (var pair in ranks)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value <= 0) continue;
                copy.Add(new ResearchRankEntry(pair.Key, pair.Value));
            }
            _researchRankCache = copy;
            ResearchRanksReady = true;
            if (_loaded && !_loadFailed) SaveAll();
        }

        private void CacheLoadedResearchRanks(List<ResearchRankEntry> ranks)
        {
            _researchRankCache = ranks != null
                ? new List<ResearchRankEntry>(ranks)
                : new List<ResearchRankEntry>();
            ResearchRanksReady = true;
            ResearchManager.Instance?.LoadSavedRanksFromPersistence();
        }

        /// <summary>Runtime block-item lookup by stable id (block sync, 14.9.0).
        /// Lazily builds the cache so it works before any save is loaded.</summary>
        public BlockItem FindBlockById(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            if (_blockById.Count == 0) BuildItemCache();
            return _blockById.TryGetValue(itemId, out var block) ? block : null;
        }

        /// <summary>Runtime tiered-piece lookup by family name (building sync).
        /// Lazily builds the cache so it works before any save is loaded.</summary>
        public TieredBlockDefinition FindTieredByFamily(string family)
        {
            if (string.IsNullOrEmpty(family)) return null;
            if (_tieredById.Count == 0) BuildItemCache();
            return _tieredById.TryGetValue(family, out var def) ? def : null;
        }

        /// <summary>Container contents of a placed block as opaque JSON, produced by
        /// the exact save-format capture path (container sync, 14.10.0). Returns null
        /// when the block carries no known container. One entry per slot - empties
        /// included - and deterministic for equal state, so the network layer can use
        /// plain string equality as its change check.</summary>
        public string CaptureContainerJson(GameObject blockRoot)
        {
            if (blockRoot == null) return null;
            var sc = TryFindContainer(blockRoot);
            return sc != null ? JsonUtility.ToJson(sc) : null;
        }

        /// <summary>Inverse of CaptureContainerJson: whole-container overwrite of a
        /// live block from wire JSON along the save-format restore path (14.10.0).</summary>
        public void RestoreContainerJson(GameObject blockRoot, string json)
        {
            if (blockRoot == null || string.IsNullOrEmpty(json)) return;
            var sc = JsonUtility.FromJson<SavedContainer>(json);
            if (sc != null) RestoreContainer(blockRoot, sc);
        }

        /// <summary>True when any slot of the block's container(s) holds items - the
        /// join-merge filter: a joiner's upload only fills EMPTY host containers.</summary>
        public bool ContainerHasItems(GameObject blockRoot)
        {
            if (blockRoot == null) return false;
            var sc = TryFindContainer(blockRoot);
            if (sc == null || sc.entries == null) return false;
            foreach (var e in sc.entries)
                if (e != null && !string.IsNullOrEmpty(e.itemId) && e.count > 0) return true;
            return false;
        }

        // Cached JSON of a runtime-empty block record, so the machine-sync capture
        // can cheaply recognize "this block carries no factory runtime at all".
        private static string _emptyRuntimeTemplateJson;

        /// <summary>Live factory runtime of a placed block as opaque JSON, produced
        /// by the exact save-format capture path (machine sync, 14.12.0): active
        /// batch + locked recipe + tank contents + machine-specific numbers
        /// (IMachineProcessState), crusher/assembler progress, fluid tank/pump
        /// levels, funnel and splitter state, defense runtime, armor station
        /// progress, lighting and maritime port config. Returns null when the
        /// block carries no runtime state at all. Belt/chute item lists ride along
        /// only when <paramref name="includeTransport"/> is true - they churn every
        /// frame, so live sync strips them and only the join snapshot carries them.</summary>
        public string CaptureMachineRuntimeJson(GameObject blockRoot, bool includeTransport)
        {
            if (blockRoot == null) return null;
            var entry = new SavedPlacedBlock();
            CaptureFactoryRuntime(blockRoot, entry);
            if (!includeTransport)
            {
                entry.conveyorItems.Clear();
                entry.chuteItems.Clear();
            }
            var json = JsonUtility.ToJson(entry);
            if (_emptyRuntimeTemplateJson == null)
                _emptyRuntimeTemplateJson = JsonUtility.ToJson(new SavedPlacedBlock());
            return json == _emptyRuntimeTemplateJson ? null : json;
        }

        /// <summary>Inverse of CaptureMachineRuntimeJson: overwrite a live block's
        /// factory runtime from wire JSON along the save-format restore path. Every
        /// branch inside is guarded by component existence, so a payload only ever
        /// touches the state its block actually owns (14.12.0).</summary>
        public void RestoreMachineRuntimeJson(GameObject blockRoot, string json)
        {
            if (blockRoot == null || string.IsNullOrEmpty(json)) return;
            var entry = JsonUtility.FromJson<SavedPlacedBlock>(json);
            if (entry != null) RestoreFactoryRuntime(blockRoot, entry);
        }

        /// <summary>Join-merge filter (14.12.0): true when this block's machine
        /// runtime carries anything a joiner's upload must not overwrite - an active
        /// or recipe-locked batch, tank or pump contents, buffered transport items.</summary>
        public bool MachineRuntimeBusy(GameObject blockRoot)
        {
            if (blockRoot == null) return false;
            var entry = new SavedPlacedBlock();
            CaptureFactoryRuntime(blockRoot, entry);
            if (entry.machineProcess != null && !entry.machineProcess.IsEmpty) return true;
            if (entry.machine != null && (entry.machine.progressSeconds > 0f
                || !string.IsNullOrEmpty(entry.machine.recipeId))) return true;
            if (entry.hasFluidTankState && entry.fluidTankLitres > 0f) return true;
            if (entry.hasFluidPumpState && entry.fluidPumpLitres > 0f) return true;
            if (entry.conveyorItems.Count > 0 || entry.chuteItems.Count > 0) return true;
            if (entry.funnelState != null || entry.splitterState != null) return true;
            return false;
        }

        /// <summary>One item stack as opaque save-format JSON (drop sync, 14.11.0).
        /// Full fidelity: durability, charge, liquid payloads, packed drawers.</summary>
        public string CaptureStackJson(ItemStack stack)
        {
            if (stack == null || stack.IsEmpty) return null;
            return JsonUtility.ToJson(SerializeStack(stack));
        }

        /// <summary>Inverse of CaptureStackJson. Lazily builds the item cache so it
        /// works before any save is loaded. Returns null when the stack cannot be
        /// restored (unknown item on this machine).</summary>
        public ItemStack RestoreStackJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            if (_itemById.Count == 0) BuildItemCache();
            var e = JsonUtility.FromJson<SavedStack>(json);
            var stack = e != null ? DeserializeStack(e) : null;
            return stack != null && !stack.IsEmpty ? stack : null;
        }

        // ============================================================
        //                          SAVE
        // ============================================================
        public void SaveAll(bool writeAutosaveSlot = false)
        {
            if (Menu.WorldSession.Instance == null) return;

            // 17.26.1-dev - a teardown save is never a valid save.
            if (WorldTearingDown)
            {
                Debug.Log("[WorldState] Save skipped: the world is being torn down; " +
                          "the last full save stands.");
                return;
            }

            // 14.21.1 - THE HOST OWNS THE WORLD.
            //
            // A connected client is running a local copy of a world that the
            // host is authoritative over. Writing that copy to disk saved the
            // client's convergence snapshot over their OWN world file - which
            // is why a client who quit and came back found the host's base and
            // their own stale inventory in their own save. A client has nothing
            // to persist: it did not author this world, and the host is already
            // saving the real one.
            if (Networking.NetworkSession.Mode == Networking.SessionMode.Client)
            {
                Debug.Log("[WorldState] Save skipped: connected as a client. " +
                          "The host owns this world's save file.");
                return;
            }

            // THE IMPORTANT GUARD.
            //
            // If the save could not be READ, the in-memory world is empty or partial - not
            // because the player demolished anything, but because we failed to load it.
            // Writing that back is how a corrupt-but-recoverable file becomes a permanently
            // lost base, and it happens silently on the very next autosave tick.
            //
            // The existing file is left exactly as it is, including its .previous sidecar,
            // so the player still has something to recover from.
            if (_loadFailed)
            {
                Debug.LogWarning("[WorldState] Save suppressed: this session started from a " +
                                 "failed load, so writing would overwrite a world we could not read.");
                return;
            }

            string path = WorldStatePath();
            GridCockpit seatedSeat = GridCockpit.ActivePilotSeat;
            Player.PlayerController seatedPilot = seatedSeat != null ? seatedSeat.Pilot : null;
            Vector3 seatedWorld = seatedSeat != null ? seatedSeat.transform.position : default;
            if (seatedPilot != null)
            {
                // Player is parented to the cockpit while seated. Leaving them nested
                // during save made GetComponentInChildren on the hull pick up the pawn
                // and, on quit, destroyed the grid with the player — so a seated logout
                // came back with no ship. Unparent for the snapshot, then put them back.
                seatedPilot.transform.SetParent(null, true);
                seatedPilot.transform.position = seatedWorld;
            }
            try
            {
                var save = new SaveData();
                save.schemaVersion = CurrentSchemaVersion;
                save.researchRanks = _researchRankCache != null
                    ? new List<ResearchRankEntry>(_researchRankCache)
                    : new List<ResearchRankEntry>();
                if (!SavePlayer(save))
                {
                    // 14.45.0 (milestone 12): a dedicated server HAS no local
                    // player, and aborting here would mean a headless world
                    // never saves at all. Carry the block forward as loaded
                    // (or flag it absent on a world born dedicated) and keep
                    // going - guests live in PlayerRecords either way.
                    if (VoxelEngine.Networking.NetworkSession.IsDedicated)
                    {
                        save.player = _carriedPlayerBlock;
                        save.localPlayerAbsent = _carriedPlayerBlock == null;
                        var clock = VoxelEngine.Cosmos.CosmicRegistry.Instance;
                        // 17.17.1-dev: if the registry is already gone at quit time the
                        // session still knows its clock from the restore baseline - a
                        // save must never park the solar system at t = 0.
                        save.cosmicSimulationSeconds = clock != null
                            ? clock.SimulationSeconds
                            : ComputeExpectedCosmicSeconds();
                    }
                    else
                    {
                        Debug.LogWarning("[WorldState] Skipped save because the player inventory is unavailable; existing save was preserved.");
                        return;
                    }
                }
                SavePlacedBlocks(save);
                SavePlacedTiered(save);
                SaveGrids(save);
                SaveQuarries(save);
                SaveRefuelPads(save);
                SaveDronePorts(save);
                SaveLootBags(save);
                SaveDeepOre(save);
                save.bossRelics = VoxelEngine.Combat.BossRelicLedger.SaveTo();
                SaveStationRooms(save);
                SaveCargoFlights(save);

                // 14.24.0 - guests are part of this world now. Their records
                // live in their own sidecar, so an existing save's schema is
                // untouched and a world that was never hosted never grows one.
                PlayerRecords.Save();

                // 14.33.0 - teams ride the same rule: their own sidecar,
                // the same cadence, the same non-touching of the save schema.
                // (An empty roster IS a real state - the last team dissolving
                // is saved as zero teams, not skipped.)
                TeamRegistry.Save();
                VoxelEngine.Networking.TeamBannerRegistry.Save();
                string json = JsonUtility.ToJson(save, prettyPrint: true);
                string temporaryPath = path + ".tmp";
                string backupPath = path + ".previous";
                File.WriteAllText(temporaryPath, json);
                if (File.Exists(path))
                {
                    // Windows atomic replacement preserves the last known-good sidecar.
                    File.Replace(temporaryPath, path, backupPath, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temporaryPath, path);
                }
                if (writeAutosaveSlot)
                    WriteAutosaveSnapshot(path);
                // Pollution is additive and keeps its own body-local sidecar, but follows
                // the same explicit/autosave cadence as the rest of the authoritative world.
                VoxelEngine.Environment.PollutionService.Instance?.SaveNow();
                // 17.26.0-dev: the save says out loud what it contains. A base that
                // "vanishes on reload" is diagnosed in one line from this: if the counts
                // are the same on both sides of a reload, the records are fine and the
                // problem is a pose; if they drop, something in this session deleted the
                // objects and the carried counts name it.
                int carried = _unrestoredPlaced.Count + _unrestoredTiered.Count + _unrestoredGrids.Count;
                Debug.Log($"[WorldState] Saved -> {path} (previous snapshot: {backupPath}) - " +
                          $"{save.placedTiered.Count} tiered + {save.placedBlocks.Count} blocks + {save.grids.Count} grids" +
                          (carried > 0 ? $" + {carried} carried record(s) this build could not rebuild" : ""));

                // 11.4 Offline survival — record logout time/pos/cryobed for O₂ consumption on next login
                try
                {
                    VoxelEngine.Player.OfflineSurvivalService.EnsureInstance();
                    var inv = FindPlayerInventory();
                    if (inv != null && VoxelEngine.Player.OfflineSurvivalService.Instance != null)
                        VoxelEngine.Player.OfflineSurvivalService.Instance.SaveOfflineState(inv.transform.position);
                }
                catch (Exception ex2) { Debug.LogWarning("[WorldState] Offline save: " + ex2.Message); }
            }
            catch (Exception ex) { Debug.LogError("[WorldState] Save failed: " + ex.Message); }
            finally
            {
                if (seatedPilot != null && seatedSeat != null && seatedSeat.Pilot == seatedPilot)
                {
                    try
                    {
                        seatedPilot.transform.SetParent(seatedSeat.transform, true);
                        seatedPilot.transform.position = seatedSeat.transform.position;
                        seatedPilot.transform.localRotation = Quaternion.identity;
                    }
                    catch { /* application is quitting */ }
                }
            }
        }

        private static void WriteAutosaveSnapshot(string worldStatePath)
        {
            if (string.IsNullOrEmpty(worldStatePath) || !File.Exists(worldStatePath)) return;
            try
            {
                string folder = Path.GetDirectoryName(worldStatePath);
                if (string.IsNullOrEmpty(folder)) return;

                for (int slot = Menu.WorldSession.AutosaveSlotCount; slot >= 2; slot--)
                {
                    string previous = Path.Combine(folder, $"world_state.autosave{slot - 1}.json");
                    string current = Path.Combine(folder, $"world_state.autosave{slot}.json");
                    if (File.Exists(previous)) AtomicCopyFile(previous, current, current + ".previous");
                }

                AtomicCopyFile(worldStatePath, Path.Combine(folder, "world_state.autosave1.json"),
                    Path.Combine(folder, "world_state.autosave1.json.previous"));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[WorldState] Autosave slot snapshot failed: " + ex.Message);
            }
        }

        private static void AtomicCopyFile(string source, string destination, string backupPath)
        {
            string folder = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            string tmp = destination + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            File.Copy(source, tmp, overwrite: true);

            try
            {
                if (File.Exists(destination))
                {
                    if (!string.IsNullOrEmpty(backupPath) && File.Exists(backupPath)) File.Delete(backupPath);
                    File.Replace(tmp, destination, backupPath, ignoreMetadataErrors: true);
                }
                else
                    File.Move(tmp, destination);
            }
            catch
            {
                if (File.Exists(tmp))
                {
                    if (File.Exists(destination))
                    {
                        if (!string.IsNullOrEmpty(backupPath)) File.Copy(destination, backupPath, overwrite: true);
                        File.Delete(destination);
                    }
                    File.Move(tmp, destination);
                }
            }
        }

        private string WorldStatePath()
        {
            var session = Menu.WorldSession.Instance;
            string worldName = !string.IsNullOrEmpty(session != null ? session.worldName : null)
                ? session.worldName : "DefaultWorld";
            if (session != null)
            {
                string path = session.WorldStatePathFor(worldName);
                string stateFolder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(stateFolder)) Directory.CreateDirectory(stateFolder);
                return path;
            }

            string fallbackFolder = Path.Combine(Application.persistentDataPath, "VoxelWorlds",
                Menu.WorldSession.SanitizeWorldFolderName(worldName));
            Directory.CreateDirectory(fallbackFolder);
            return Path.Combine(fallbackFolder, "world_state.json");
        }

        private bool SavePlayer(SaveData save)
        {
            if (!TryBuildSavedPlayer(out var captured)) return false;
            save.player = captured;

            // 9.57.1-dev: the cosmic clock, so the solar system is where the save left it
            // (orbits, seasons and lighting all read this). Legacy saves have 0 and load at t=0.
            var clock = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            // 17.17.1-dev: a null registry at quit time must not store 0 - the restore
            // baseline still knows the true reading (see ComputeExpectedCosmicSeconds).
            save.cosmicSimulationSeconds = clock != null
                ? clock.SimulationSeconds
                : ComputeExpectedCosmicSeconds();
            return true;
        }

        /// <summary>Everything that belongs to ONE player: where they are, what
        /// they carry, what they wear. Extracted in 14.24.0 because this record
        /// is no longer only a save block - on a multiplayer session it is also
        /// what a guest's state looks like in the host's keeping.</summary>
        private bool TryBuildSavedPlayer(out SavedPlayer result)
        {
            result = null;
            var inv = FindPlayerInventory();
            if (inv == null || !IsSafePlayerSavePosition(inv.transform.position)) return false;
            var origin = VoxelEngine.Cosmos.SpaceOrigin.Instance;
            var equipment = inv.GetComponent<VoxelEngine.Player.PlayerEquipment>();
            result = new SavedPlayer
            {
                pos = inv.transform.position,
                rotY = inv.transform.eulerAngles.y,
                cosmicPosX = origin != null ? origin.GetCosmicKm(inv.transform.position).x : 0d,
                cosmicPosY = origin != null ? origin.GetCosmicKm(inv.transform.position).y : 0d,
                cosmicPosZ = origin != null ? origin.GetCosmicKm(inv.transform.position).z : 0d,
                frameBody = origin != null && origin.FrameBody != null ? origin.FrameBody.DisplayName : null,
                container = SerializeContainer(inv.container),
                jetpackSlots = equipment != null ? SerializeContainer(equipment.JetpackSlots) : null,
                helmetSlots = equipment != null ? SerializeContainer(equipment.HelmetSlots) : null,
                oxygenTankSlots = equipment != null ? SerializeContainer(equipment.OxygenTankSlots) : null,
                // Additive armor slot save: ItemStack.durability contains installed
                // module tiers, so this preserves the exact upgraded armor piece.
                armorSlots = equipment != null ? SerializeContainer(equipment.ArmorSlots) : null,
                instrumentSlots = equipment != null ? SerializeContainer(equipment.InstrumentSlots) : null,
                activeHotbarIndex = inv.activeHotbarIndex,
                researchRanks = ResearchManager.Instance != null ? ResearchManager.Instance.ExportRankEntries() : null
            };

            // The claimed bed/linked spawn is per-player state (14.38.0): it
            // travels in this record so the HOST keeps it per player id and a
            // returning guest wakes up owning the same bed. The local session
            // mirror is the live truth every claim already writes.
            var spawnSession = VoxelEngine.Menu.WorldSession.Instance;
            if (spawnSession != null && spawnSession.hasBedSpawn)
            {
                result.hasBedSpawn = true;
                result.bedSpawnPos = spawnSession.bedSpawnPoint;
                result.bedSpawnIsOrdinaryBed = spawnSession.bedSpawnIsOrdinaryBed;
            }

            // 9.57.1-dev: the scene origin is re-anchored as the world runs (orbits, rebases,
            // frame switches), so a raw scene coordinate is only meaningful in the frame it
            // was captured in. For a player standing on or flying near a body, the position
            // that survives a reload is the one taken RELATIVE to that body — the same
            // construction the world spawn already uses. That anchor is the position the
            // loader prefers; the scene coordinate and the cosmic coordinate stay in the
            // file as the fallback and the diagnostic.
            var frameBody = origin != null ? origin.FrameBody : null;
            if (frameBody != null && frameBody.settings != null)
            {
                Vector3 bodyLocal = frameBody.transform.InverseTransformPoint(inv.transform.position);
                result.hasAnchor = true;
                result.anchorBody = frameBody.settings.bodyName;
                result.anchorLocalX = bodyLocal.x;
                result.anchorLocalY = bodyLocal.y;
                result.anchorLocalZ = bodyLocal.z;
            }
            return true;
        }

        // ───────────── per-player records over the wire (14.24.0) ─────────────
        //
        // A guest's inventory used to be their own local business, which meant
        // two people could mine the same ore and both keep it, and a guest who
        // came back found whatever they happened to have on their own machine.
        // The record below is the same block the save file has always used, so
        // nothing new had to be invented to describe a player - it simply
        // travels and is kept by the HOST instead of by whoever is carrying it.

        /// <summary>This machine's player as JSON, for upload to the host.
        /// Empty string when the player is not in a saveable state (mid-load,
        /// mid-teleport, no inventory yet) - never a half-filled record.</summary>
        public string CaptureLocalPlayerJson()
        {
            try
            {
                if (!TryBuildSavedPlayer(out var record)) return "";
                return JsonUtility.ToJson(record);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[WorldState] CaptureLocalPlayerJson: " + ex.Message);
                return "";
            }
        }

        /// <summary>Apply a record handed down by the host. Reports the pose it
        /// resolved so the spawner can place the player there instead of at the
        /// world spawn - a returning guest reappears where they logged off.</summary>
        public bool ApplyNetworkPlayerRecord(string json, out Vector3 restoredPosition)
        {
            restoredPosition = default;
            if (string.IsNullOrEmpty(json)) return false;
            try
            {
                var record = JsonUtility.FromJson<SavedPlayer>(json);
                if (record == null) return false;
                RestorePlayer(record, 0d);   // 0: never touch the host's cosmic clock

                // The claimed bed travels IN the record (14.38.0): what the
                // host kept for this player becomes the local linked spawn,
                // exactly as if the claim had just been made on this machine.
                // GUEST PATH ONLY - the host and single player keep reading
                // their own spawn.json sidecar, so a legacy record (no bed
                // fields) can never wipe a host's existing bed.
                var session = VoxelEngine.Menu.WorldSession.Instance;
                if (session != null)
                {
                    session.hasBedSpawn = record.hasBedSpawn;
                    session.bedSpawnPoint = record.hasBedSpawn ? record.bedSpawnPos : Vector3.zero;
                    session.bedSpawnIsOrdinaryBed = record.hasBedSpawn && record.bedSpawnIsOrdinaryBed;
                }

                if (record.researchRanks != null && record.researchRanks.Count > 0)
                    ResearchManager.Instance?.MergeRankEntries(record.researchRanks, replaceExisting: true);

                return TryResolveSavedPlayerPosition(record, out restoredPosition, out _);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[WorldState] ApplyNetworkPlayerRecord: " + ex.Message);
                return false;
            }
        }

        public static List<ResearchRankEntry> ExtractPlayerResearchRanks(string playerRecordJson)
        {
            if (string.IsNullOrEmpty(playerRecordJson)) return new List<ResearchRankEntry>();
            try
            {
                var record = JsonUtility.FromJson<SavedPlayer>(playerRecordJson);
                return record?.researchRanks ?? new List<ResearchRankEntry>();
            }
            catch
            {
                return new List<ResearchRankEntry>();
            }
        }

        public static string MergeResearchIntoPlayerRecordJson(string playerRecordJson, IEnumerable<ResearchRankEntry> incoming)
        {
            if (string.IsNullOrEmpty(playerRecordJson) || incoming == null) return playerRecordJson;
            try
            {
                var record = JsonUtility.FromJson<SavedPlayer>(playerRecordJson);
                if (record == null) return playerRecordJson;
                var map = new Dictionary<string, int>(StringComparer.Ordinal);
                if (record.researchRanks != null)
                {
                    foreach (var r in record.researchRanks)
                    {
                        if (r != null && !string.IsNullOrWhiteSpace(r.nodeId) && r.rank > 0)
                            map[r.nodeId] = r.rank;
                    }
                }
                bool changed = false;
                foreach (var r in incoming)
                {
                    if (r == null || string.IsNullOrWhiteSpace(r.nodeId) || r.rank <= 0) continue;
                    if (!map.TryGetValue(r.nodeId, out int cur) || r.rank > cur)
                    {
                        map[r.nodeId] = r.rank;
                        changed = true;
                    }
                }
                if (!changed) return playerRecordJson;
                record.researchRanks = new List<ResearchRankEntry>(map.Count);
                foreach (var kv in map)
                    record.researchRanks.Add(new ResearchRankEntry(kv.Key, kv.Value));
                return JsonUtility.ToJson(record);
            }
            catch
            {
                return playerRecordJson;
            }
        }

        // ── grid records on the wire (14.25.0) ──────────────────────────
        //
        // Same trick as the per-player record in 14.24.0, for the same reason: the
        // wire format IS the save format. A grid crosses the network as the exact
        // SavedGrid JSON the host would have written to disk, and the client rebuilds
        // it through the exact code path that loads one from disk. There is no second
        // serializer to drift out of step, so "the ship is the same on both machines"
        // is structural rather than something to keep re-testing.

        /// <summary>One grid as save-shaped JSON, or null when it has nothing to say.</summary>
        public string CaptureGridJson(VoxelEngine.GridSystem.GridEntity grid)
        {
            try
            {
                var record = BuildSavedGrid(grid);
                return record == null ? null : JsonUtility.ToJson(record);
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[WorldState] CaptureGridJson: " + ex.Message);
                return null;
            }
        }

        /// <summary>Rebuild a grid from wire JSON. Returns the new entity, or null when
        /// the payload is unusable - a bad record must never take the join down.</summary>
        public VoxelEngine.GridSystem.GridEntity ApplyGridRecord(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            VoxelEngine.GridSystem.GridEntity restored = null;
            VoxelEngine.Maritime.ManifoldBundles.BeginRestore();
            VoxelEngine.Maritime.GridCustomEngine.BeginRestore();
            try
            {
                var record = JsonUtility.FromJson<SavedGrid>(json);
                restored = record == null ? null : RestoreOneGrid(record, out _, fromNetwork: true);
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[WorldState] ApplyGridRecord: " + ex.Message);
            }
            finally
            {
                VoxelEngine.Maritime.ManifoldBundles.EndRestore();
                VoxelEngine.Maritime.GridCustomEngine.EndRestore();
            }

            // Like RestoreWorldObjects, this barrier runs only after both scopes are closed.
            // A nested caller's outer restore therefore keeps all rebuilds suspended.
            VoxelEngine.Maritime.GridCustomEngine.RefreshRestoredPlumbing();
            VoxelEngine.Maritime.ManifoldBundles.RebuildAll();
            return restored;
        }

        private static Inventory FindPlayerInventory()
        {
            var player = GameObject.FindGameObjectWithTag("Player");
            return player != null ? player.GetComponentInChildren<Inventory>() : FindAnyObjectByType<Inventory>();
        }

        private static bool IsSafePlayerSavePosition(Vector3 pos)
        {
            if (!IsFiniteVector(pos)) return false;
            var body = VoxelEngine.Cosmos.GravityProvider.ActiveBody;
            if (body == null)
            {
                // Deep space is a valid disconnect. Check that BEFORE the "inside a body"
                // scene test: after a warp the star mesh can overlap scene origin even
                // when the player is nowhere near the star in cosmic km, and refusing
                // the save dropped the ship.
                if (VoxelEngine.Cosmos.GravityProvider.IsDeepSpace) return true;
                if (IsInsideAnyBody(pos)) return false;
                return Mathf.Abs(pos.x) < 100000f && Mathf.Abs(pos.y) < 100000f && Mathf.Abs(pos.z) < 100000f;
            }
            // Space and high-atmosphere locations are valid disconnect positions.
            // Reject only locations buried deep inside the active planetary body.
            return Vector3.Distance(pos, body.transform.position) >= body.SurfaceRadius * 0.70f;
        }

        /// <summary>
        /// True when a scene position lands inside any celestial body's crust (5% margin
        /// below its surface). Evaluated against the bodies' CURRENT scene positions using
        /// the live origin, so it must be called BEFORE any re-anchoring moves them.
        /// </summary>
        private static bool IsInsideAnyBody(Vector3 scenePos)
        {
            if (!IsFiniteVector(scenePos)) return true;
            var origin = VoxelEngine.Cosmos.SpaceOrigin.Instance;
            var registry = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            if (origin == null || registry == null || !registry.IsReady) return false;

            var toCheck = new List<Vector3>();
            var radii = new List<float>();
            foreach (var kv in registry.SceneBodies)
            {
                if (kv.Key == null || kv.Key.settings == null || kv.Value == null) continue;
                toCheck.Add(kv.Value.transform.position);
                radii.Add(kv.Value.SurfaceRadius);
            }
            for (int i = 0; i < toCheck.Count; i++)
                if (Vector3.Distance(scenePos, toCheck[i]) < radii[i] * 0.95f) return true;
            return false;
        }

        private void SavePlacedBlocks(SaveData save)
        {
            var placed = FindObjectsByType<PlacedBlock>(FindObjectsInactive.Exclude);
            foreach (var pb in placed)
            {
                if (pb == null || pb.Item == null) continue;
                // Grid-attached legacy blocks (such as unified pipes) belong to the
                // movable-grid payload and must never also restore as static world blocks.
                if (pb.GetComponent<GridBlock>()?.Grid != null) continue;
                var entry = new SavedPlacedBlock
                {
                    itemId = pb.Item.itemId,
                    pos = pb.transform.position,
                    rot = pb.transform.rotation,
                    rotY = pb.transform.eulerAngles.y,
                    hp = pb.Hp,
                    ownerId = pb.ownerId ?? "",
                    accessMode = pb.accessMode,
                    hasAccessMode = true,
                    container = TryFindContainer(pb.gameObject)
                };
                var cryobed = pb.GetComponentInChildren<VoxelEngine.Building.Cryobed>(true);
                if (cryobed != null)
                {
                    entry.customName = cryobed.displayName;
                    entry.cryobedClaimed = cryobed.claimedByLocalPlayer;
                }

                var windPart = pb.GetComponent<VoxelEngine.Power.Wind.WindTurbinePart>();
                if (windPart != null) entry.windCondition = Mathf.Max(0.01f, windPart.condition);
                var conveyor = pb.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true);
                if (conveyor != null && !conveyor.autoShape)
                {
                    entry.hasExplicitConveyorShape = true;
                    entry.conveyorShape = (int)conveyor.shape;
                }
                var paint = pb.GetComponent<VoxelEngine.Building.BlockPaint>();
                if (paint != null) entry.paintFinish = (int)paint.Finish;
                var road = pb.GetComponentInChildren<VoxelEngine.Building.AsphaltRoad>(true);
                if (road != null)
                {
                    entry.hasRoadWear = true;
                    entry.roadWear = Mathf.Clamp01(road.SavedWear);
                    entry.roadNetworkName = road.NetworkName;
                    // A culvert and a fixed bridge need nothing here: both reclassify from the
                    // ground on load. Only a drawbridge carries state the world cannot rederive —
                    // that the player asked for it to be able to open, and where the swing was.
                    var span = road.Span;
                    if (span != null && road.surfaceKind == VoxelEngine.Building.RoadSurfaceKind.Bridge)
                    {
                        entry.hasBridgeSpan = true;
                        entry.bridgeStructure = (int)span.Structure;
                        entry.bridgeOpen = Mathf.Clamp01(span.Open01);
                        entry.bridgeManualControl = !span.AutomationEnabled;
                        entry.hasBridgeCommand = true;
                        entry.bridgeWantsOpen = span.WantsOpen;
                        entry.bridgeAutoOwned = span.OpenedAutomatically;
                    }
                }
                // Gas tank contents and battery charge moved into
                // CaptureFactoryRuntime (14.34.0) - the same entry receives
                // them below, and MachineSync now carries them to clients.

                // Power cable shape (14.34.0): never saved before, so every
                // bend reloaded as the prefab's straight piece.
                var placedCable = pb.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true);
                if (placedCable != null)
                {
                    entry.hasCableShape = true;
                    entry.cableVariant = (int)placedCable.variant;
                    entry.cableLength = placedCable.straightLength;
                }
                // Data pipe shape (14.41.0): same seam - a block carries either
                // a PowerCable or a DataCable, never both.
                var placedDataPipe = pb.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true);
                if (placedDataPipe != null)
                {
                    entry.hasCableShape = true;
                    entry.cableVariant = (int)placedDataPipe.variant;
                    entry.cableLength = placedDataPipe.straightLength;
                }
                // Liquid / gas pipe shape (21.2.0): the fitting, its length and the service
                // it carries. Its own flag, because Straight / 1 m / Liquid are all legal
                // values and a legacy entry would otherwise appear to claim them. A block
                // carries either a liquid pipe or a gas pipe, never both.
                var placedWaterPipe = pb.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
                if (placedWaterPipe != null)
                {
                    entry.hasPipeShape = true;
                    entry.pipeVariant = (int)placedWaterPipe.variant;
                    entry.pipeLength = placedWaterPipe.straightLength;
                    entry.pipeFamily = (int)placedWaterPipe.family;
                }
                else
                {
                    var placedGasPipe = pb.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true);
                    if (placedGasPipe != null)
                    {
                        entry.hasPipeShape = true;
                        entry.pipeVariant = (int)placedGasPipe.variant;
                        entry.pipeLength = placedGasPipe.straightLength;
                        entry.pipeFamily = (int)placedGasPipe.family;
                    }
                }
                // Team banner (14.37.0): which team's colours this pole flies.
                var placedBanner = pb.GetComponentInChildren<VoxelEngine.Combat.BannerDisplay>(true);
                if (placedBanner != null)
                {
                    entry.hasBannerState = true;
                    entry.bannerTeamId = placedBanner.bannerTeamId ?? "";
                }
                // Bed ownership (14.38.0): whose bed this is.
                var placedBed = pb.GetComponentInChildren<VoxelEngine.Building.Bed>(true);
                if (placedBed != null)
                {
                    entry.hasBedState = true;
                    entry.bedOwnerId = placedBed.ownerId ?? "";
                }
                var anchor = FindAnchoringBody(pb.transform.position);
                if (anchor != null)
                {
                    Vector3 local = anchor.transform.InverseTransformPoint(pb.transform.position);
                    if (IsFiniteVector(local))
                    {
                        entry.hasBodyAnchor = true;
                        entry.anchorBody     = anchor.settings.bodyName;
                        entry.anchorLocalX   = local.x;
                        entry.anchorLocalY   = local.y;
                        entry.anchorLocalZ   = local.z;
                    }
                }
                // Cargo pad (11.24.0). Name, role, destination and the recorded body are all
                // player decisions or placement facts that cannot be rederived.
                var cargoPad = pb.GetComponentInChildren<VoxelEngine.Transport.CargoLaunchPad>();
                if (cargoPad != null)
                {
                    entry.hasCargoPad = true;
                    entry.cargoPadName = cargoPad.HasCustomName ? cargoPad.PadName : "";
                    entry.cargoPadRole = (int)cargoPad.role;
                    entry.cargoPadHandoff = (int)cargoPad.handoffMode;
                    entry.cargoPadDestination = cargoPad.destinationPad ?? "";
                    entry.cargoPadBody = cargoPad.BodyName;
                }

                // Rail (11.15.0). A station's name is what schedules refer to, and a switch's
                // setting is a routing decision the player made, so both must survive a reload.
                var railStation = pb.GetComponentInChildren<VoxelEngine.Building.RailStation>();
                if (railStation != null)
                {
                    entry.hasRailStation = true;
                    entry.railStationName = railStation.HasCustomName ? railStation.StationName : "";
                    entry.railStationRole = (int)railStation.role;
                }
                var railTrack = pb.GetComponentInChildren<VoxelEngine.Building.RailTrack>();
                if (railTrack != null && railTrack.pieceKind == VoxelEngine.Building.RailPieceKind.Switch)
                {
                    entry.hasRailSwitch = true;
                    entry.railSwitchSelection = railTrack.SwitchSelection;
                    // Additive 11.41.0: whether the routing is a player decision or the
                    // straight-through default a fresh junction starts with.
                    entry.railPointsSetByPlayer = railTrack.PointsSetByPlayer;
                }

                var tower = pb.GetComponentInChildren<VoxelEngine.Building.WaterTower>();
                if (tower != null)
                {
                    entry.hasWaterTowerState = true;
                    entry.waterTowerStored = tower.stored;
                }

                var display = pb.GetComponentInChildren<VoxelEngine.Building.RailDisplayScreen>();
                if (display != null)
                {
                    entry.hasDisplayState = true;
                    entry.displayKind = (int)display.Kind;
                    entry.displaySource = (int)display.Source;
                    entry.displayCustomText = display.customText ?? "";
                }

                // Portal (12.39.0-dev). Name and code are the player's addressing
                // scheme between worlds; charge/cooldown keep the cycle honest across
                // a reload. An open aperture is never restored — it recharges.
                var portalController = pb.GetComponentInChildren<VoxelEngine.Building.PortalControllerBlock>();
                if (portalController != null)
                {
                    entry.hasPortalState = true;
                    entry.portalName = portalController.portalName ?? "";
                    entry.portalCode = portalController.portalCode ?? "";
                    entry.portalEndpointId = portalController.EndpointId;
                    entry.portalEndpointLabel = portalController.endpointLabel ?? "";
                    entry.portalDestinationId = portalController.selectedDestinationId ?? "";
                    entry.portalCharge01 = portalController.Charge01;
                    entry.portalCooldown01 = portalController.Cooldown01;
                }

                CaptureFactoryRuntime(pb.gameObject, entry);
                save.placedBlocks.Add(entry);
            }
            // NO DATA LOSS LAW: carry records this session could not rebuild.
            foreach (var carried in _unrestoredPlaced)
                if (carried != null) save.placedBlocks.Add(carried);
        }

        private static void CaptureFactoryRuntime(GameObject go, SavedPlacedBlock entry)
        {
            // Beacon identity first: this block must run before any machine
            // branch returns early, and both beacon kinds ride the same fields.
            var beaconSource = go.GetComponentInChildren<VoxelEngine.GridSystem.IBeaconSource>(true);
            if (beaconSource != null)
            {
                entry.hasBeaconState = true;
                entry.beaconId = beaconSource.BeaconId ?? "";
                entry.beaconOwner = beaconSource.BeaconOwnerId ?? "";
                entry.beaconName = beaconSource.BeaconName ?? "";
                entry.beaconShare = (int)beaconSource.BeaconShareMode;
                entry.beaconRange = beaconSource.BeaconRangeM;
                var beaconTint = beaconSource.BeaconTint;
                entry.hasBeaconColor = true;
                entry.beaconColorR = beaconTint.r;
                entry.beaconColorG = beaconTint.g;
                entry.beaconColorB = beaconTint.b;
                if (beaconSource is VoxelEngine.GridSystem.StationaryRadarBeacon radarBeacon)
                    entry.beaconOn = radarBeacon.isOn;
            }

            // Security Block (14.39.0): owner + access mode ride the runtime
            // seam so one capture serves the save file AND MachineSync - a
            // mode change in the owner's panel replicates like any machine
            // toggle. Runs before the machine branches for the same reason
            // the beacon block does.
            var securityGuard = go.GetComponentInChildren<VoxelEngine.Storage.SecurityBlock>(true);
            if (securityGuard != null)
            {
                entry.hasSecurityState = true;
                entry.securityOwnerId = securityGuard.ownerId ?? "";
                entry.securityMode = securityGuard.accessMode;
                // 14.40.0: the owner's wireless team-share checkbox rides the
                // same seam, so it saves AND replicates like the mode does.
                entry.securityWirelessShare = securityGuard.wirelessTeamShare;
            }

            // Storage network priority (14.40.0): NAS shelves and drawer
            // controllers carry a player-set fill priority. Same seam rule:
            // one capture serves the save file and MachineSync.
            var priorityNas = go.GetComponentInChildren<VoxelEngine.Storage.NASBlock>(true);
            if (priorityNas != null)
            {
                entry.hasStoragePriority = true;
                entry.storagePriority = priorityNas.priority;
            }
            var priorityDrawerCtrl = go.GetComponentInChildren<VoxelEngine.Storage.StorageDrawerController>(true);
            if (priorityDrawerCtrl != null)
            {
                entry.hasStoragePriority = true;
                entry.storagePriority = priorityDrawerCtrl.priority;
            }
            // External Storage bridge (14.41.0): priority rides the shared
            // seam; the access mode gets its own additive flag. One capture
            // serves the save file AND MachineSync, like every runtime seam.
            var externalBridge = go.GetComponentInChildren<VoxelEngine.Storage.ExternalStorageBlock>(true);
            if (externalBridge != null)
            {
                entry.hasStoragePriority = true;
                entry.storagePriority = externalBridge.priority;
                entry.hasExternalStorageMode = true;
                entry.externalStorageMode = (int)externalBridge.mode;
            }

            // Auto-craft queue (14.43.0): the Server Controller's crafter
            // rides the same seam - one capture serves the save file AND
            // MachineSync, so clients converge to the host's live queue.
            var autoCrafter = go.GetComponentInChildren<VoxelEngine.Storage.AutoCrafter>(true);
            if (autoCrafter != null)
            {
                entry.hasAutoCraftState = true;
                entry.autoCraftJson = autoCrafter.CaptureQueueJson();
            }

            // Importer/Exporter item filter (14.44.0): the filter list and
            // mode finally persist and replicate. The exporter adds its
            // keep-stocked target. A block carries at most one of the two.
            var filterImporter = go.GetComponentInChildren<VoxelEngine.Storage.StorageImporter>(true);
            if (filterImporter != null)
            {
                entry.hasItemFilter = true;
                entry.itemFilterMode = (int)filterImporter.filterMode;
                entry.itemFilterIds = new List<string>(filterImporter.filterItemIds);
            }
            var filterExporter = go.GetComponentInChildren<VoxelEngine.Storage.StorageExporter>(true);
            if (filterExporter != null)
            {
                entry.hasItemFilter = true;
                entry.itemFilterMode = (int)filterExporter.filterMode;
                entry.itemFilterIds = new List<string>(filterExporter.filterItemIds);
                entry.hasExporterStock = true;
                entry.exporterStockTarget = filterExporter.stockTarget;
            }

            // Battery charge and gas contents live in the RUNTIME seam
            // (14.34.0): the save path always carried them, but MachineSync
            // rides this capture - without these two blocks a client loaded
            // a full battery as empty and a gas tank as vented.
            var worldBattery = go.GetComponentInChildren<VoxelEngine.Power.PowerBattery>(true);
            if (worldBattery != null)
            {
                entry.hasBatteryCharge = true;
                entry.batteryCharge = worldBattery.charge;
            }

            var gasTank = go.GetComponentInChildren<VoxelEngine.Gas.GasTank>(true);
            if (gasTank != null)
            {
                entry.hasGasState = true;
                entry.gasType = (int)gasTank.storedGasType;
                entry.gasSelectedType = (int)gasTank.selectedGasType;
                entry.gasStoredAmount = gasTank.storedAmount;
            }

            var liquidTank = go.GetComponentInChildren<VoxelEngine.Fluids.WaterTank>(true);
            if (liquidTank != null)
            {
                entry.hasFluidTankState = true;
                entry.fluidTankType = (int)liquidTank.liquidType;
                entry.fluidTankLitres = Mathf.Clamp(liquidTank.StoredLitres, 0f, Mathf.Max(0f, liquidTank.capacityLitres));
            }

            var liquidPump = go.GetComponentInChildren<VoxelEngine.Fluids.WaterPump>(true);
            if (liquidPump != null)
            {
                entry.hasFluidPumpState = true;
                entry.fluidPumpType = (int)liquidPump.liquidType;
                entry.fluidPumpLitres = Mathf.Clamp(liquidPump.internalLitres, 0f, Mathf.Max(0f, liquidPump.internalCapacityLitres));
            }

            var belt = go.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true);
            if (belt != null)
            {
                foreach (var item in belt.Items)
                {
                    if (item.item == null || item.count <= 0) continue;
                    entry.conveyorItems.Add(new SavedTransportItem
                    {
                        itemId = item.item.itemId,
                        count = item.count,
                        progress = Mathf.Clamp01(item.progress),
                        lateralOffset = item.lateralOffset
                    });
                }
            }

            var chute = go.GetComponentInChildren<VoxelEngine.Simulation.ConveyorChute>(true);
            if (chute != null)
            {
                foreach (var item in chute.Items)
                {
                    if (item.item == null || item.count <= 0) continue;
                    entry.chuteItems.Add(new SavedTransportItem
                    {
                        itemId = item.item.itemId,
                        count = item.count,
                        progress = Mathf.Clamp01(item.slideProgress)
                    });
                }
            }

            var crusher = go.GetComponentInChildren<VoxelEngine.Simulation.Crusher>(true);
            if (crusher != null)
            {
                entry.machine = new SavedMachineState
                {
                    recipeId = crusher.CurrentRecipeId,
                    progressSeconds = crusher.ProcessProgressSeconds,
                    userEnabled = crusher.UserEnabled
                };
                return;
            }

            var assembler = go.GetComponentInChildren<VoxelEngine.Simulation.Assembler>(true);
            if (assembler != null)
            {
                entry.machine = new SavedMachineState
                {
                    recipeId = assembler.CurrentRecipeId,
                    progressSeconds = assembler.ProcessProgressSeconds,
                    userEnabled = assembler.UserEnabled
                };
            }

            var funnel = go.GetComponentInChildren<VoxelEngine.Simulation.Funnel>(true);
            if (funnel != null)
            {
                var fs = new SavedFunnelState
                {
                    mode = funnel.Mode.ToString()
                };
                var buf = funnel.Buffer;
                if (buf != null)
                {
                    for (int i = 0; i < buf.Size; i++)
                    {
                        var slot = buf.GetSlot(i);
                        if (slot == null || slot.IsEmpty || slot.item == null) continue;
                        fs.bufferItems.Add(new SavedTransportItem
                        {
                            itemId = slot.item.itemId,
                            count = slot.count,
                            progress = 0f
                        });
                    }
                }
                entry.funnelState = fs;
            }

            var splitter = go.GetComponentInChildren<VoxelEngine.Simulation.ConveyorSplitter>(true);
            if (splitter != null)
            {
                var ss = new SavedSplitterState
                {
                    roundRobinIndex = splitter.RoundRobinIndex,
                    routingMode = splitter.RoutingMode.ToString()
                };
                for (int i = 0; i < splitter.OutputCount; i++)
                    ss.outputFilterItemIds.Add(splitter.GetOutputFilterItem(i) != null ? splitter.GetOutputFilterItem(i).itemId : string.Empty);
                var bufferItems = splitter.BufferItems;
                if (bufferItems != null)
                {
                    for (int i = 0; i < bufferItems.Count; i++)
                    {
                        var packet = bufferItems[i];
                        if (packet.item == null || packet.count <= 0) continue;
                        ss.bufferItems.Add(new SavedTransportItem
                        {
                            itemId = packet.item.itemId,
                            count = packet.count,
                            progress = Mathf.Clamp01(packet.progress),
                            lateralOffset = packet.lateralOffset
                        });
                    }
                }
                entry.splitterState = ss;
            }

            // Capture screen block config
            var screenBlock = go.GetComponentInChildren<VoxelEngine.GridSystem.GridScreenBlock>(true);
            if (screenBlock != null)
            {
                var scfg = new SavedScreenConfig();
                scfg.dataMode = screenBlock.dataMode.ToString();
                scfg.customText = screenBlock.customText ?? "";
                scfg.bannerTeamId = screenBlock.bannerTeamId ?? "";
                scfg.textColorR = screenBlock.textColor.r;
                scfg.textColorG = screenBlock.textColor.g;
                scfg.textColorB = screenBlock.textColor.b;
                scfg.borderStyle = screenBlock.borderStyle;
                scfg.fontStyle = screenBlock.fontStyle;
                // 17.36.0-dev - the split layout and the page in each pane. Stored by name
                // like dataMode, so reordering the enum can never re-point an old save.
                scfg.splitMode = screenBlock.splitMode;
                scfg.splitPageA = screenBlock.splitPageA.ToString();
                scfg.splitPageB = screenBlock.splitPageB.ToString();
                scfg.splitPageC = screenBlock.splitPageC.ToString();
                scfg.splitPageD = screenBlock.splitPageD.ToString();
                scfg.manifestTitle = screenBlock.manifestTitle ?? "";
                scfg.powerGraphPanels = Mathf.Clamp(screenBlock.powerGraphPanels, 1, 3);
                scfg.showBatteryPowerRates = screenBlock.showBatteryPowerRates;
                var xs = new System.Collections.Generic.List<string>();
                var ys = new System.Collections.Generic.List<string>();
                var zs = new System.Collections.Generic.List<string>();
                var ids = new System.Collections.Generic.List<string>();
                for (int si = 0; si < screenBlock.dataSourcePositions.Count; si++)
                {
                    xs.Add(screenBlock.dataSourcePositions[si].x.ToString());
                    ys.Add(screenBlock.dataSourcePositions[si].y.ToString());
                    zs.Add(screenBlock.dataSourcePositions[si].z.ToString());
                    if (si < screenBlock.dataSourceInstanceIds.Count)
                        ids.Add(screenBlock.dataSourceInstanceIds[si].ToString());
                }
                scfg.sourcePositionsX = string.Join(",", xs);
                scfg.sourcePositionsY = string.Join(",", ys);
                scfg.sourcePositionsZ = string.Join(",", zs);
                scfg.sourceInstanceIds = string.Join(",", ids);
                entry.screenConfig = scfg;
            }

            var armorUpgradeStation = go.GetComponentInChildren<VoxelEngine.Combat.ArmorUpgradeStation>(true);
            if (armorUpgradeStation != null)
            {
                entry.armorUpgradeStationState = new SavedArmorUpgradeStationState
                {
                    isUpgrading = armorUpgradeStation.IsUpgrading,
                    elapsedSeconds = armorUpgradeStation.ElapsedSeconds,
                    totalSeconds = armorUpgradeStation.TotalSeconds
                };
            }

            CaptureMaritimePorts(go, entry);
            CapturePipeCargo(go, entry);

            // 21.7.2 - a pipe's shape (variant, length, family) rides THIS seam, not only the
            // world-placed capture in SavePlacedBlocks. A grid block saves its payload through
            // CaptureFactoryRuntime (SavedGridBlock.runtime, filled at CaptureGridBlockState),
            // so a hull pipe that never wrote its shape here reloaded as the prefab's straight
            // 1 m default: its flange endpoints moved off the tank/engine socket, and every
            // pipe-to-port and pipe-to-pipe connection the geometry derives was lost on reload
            // (the engine then read "no pipes yet"). Writing the shape here covers world blocks
            // and hull blocks with one owner; RestoreFactoryRuntime already reads hasPipeShape
            // and applies it through WaterPipe/GasPipe.ApplyShape on both paths.
            var shapeWaterPipe = go.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
            if (shapeWaterPipe != null)
            {
                entry.hasPipeShape = true;
                entry.pipeVariant = (int)shapeWaterPipe.variant;
                entry.pipeLength = shapeWaterPipe.straightLength;
                entry.pipeFamily = (int)shapeWaterPipe.family;
            }
            else
            {
                var shapeGasPipe = go.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true);
                if (shapeGasPipe != null)
                {
                    entry.hasPipeShape = true;
                    entry.pipeVariant = (int)shapeGasPipe.variant;
                    entry.pipeLength = shapeGasPipe.straightLength;
                    entry.pipeFamily = (int)shapeGasPipe.family;
                }
            }

            CaptureLightingRuntime(go, entry);
            CaptureDefenseRuntime(go, entry);

            // 14.14.0: the machine's I/O face config (power/data/fluid/gas ports).
            // Fixed six-face order straight off the component, so the payload is
            // deterministic and the machine-sync change check stays honest.
            var facePortConfig = go.GetComponentInChildren<VoxelEngine.Transport.PortConfig>(true);
            if (facePortConfig != null && facePortConfig.ports != null)
            {
                entry.hasPortConfig = true;
                foreach (var p in facePortConfig.ports)
                    entry.facePorts.Add(new SavedFacePort
                    {
                        face = (int)p.face,
                        direction = (int)p.direction,
                        networkType = (int)p.networkType,
                        enabled = p.enabled
                    });
            }

            // 9.57.0-dev: one shared payload carries the live process state of any
            // machine that implements IMachineProcessState — the batch in progress,
            // the locked recipe, the fluid in every tank it owns and the handful of
            // numbers only that machine has (catalyst bed, reactor temperature, flare
            // totals). Written for static world machines and grid machines alike.
            var processMachine = go.GetComponentInChildren<VoxelEngine.Crafting.IMachineProcessState>(true);
            if (processMachine != null)
            {
                var processState = new VoxelEngine.Crafting.MachineProcessState();
                processMachine.CaptureProcessState(processState);
                entry.machineProcess = processState;
            }
        }


        private static void WriteAmmoPolicy(SavedDefenseState state, VoxelEngine.Combat.IDefenseFirePolicy p)
        {
            if (state == null || p == null) return;
            state.conserveAmmo = p.ConserveAmmo;
            state.reserveStock = p.ReserveStock;
            state.minStock = p.MinStock;
            state.hasAmmoPolicy = true;
        }

        private static void ReadAmmoPolicy(SavedDefenseState state, VoxelEngine.Combat.IDefenseFirePolicy p)
        {
            if (state == null || p == null || !state.hasAmmoPolicy) return;
            p.ConserveAmmo = state.conserveAmmo;
            p.ReserveStock = state.reserveStock;
            p.MinStock = state.minStock;
        }

        private static void WriteEngagement(SavedDefenseState state, VoxelEngine.Combat.IDefenseEngagement e)
        {
            if (state == null || e == null) return;
            state.engagementRange = e.EngagementRange;
            state.firingArcDegrees = e.FiringArcDegrees;
            state.hasEngagement = true;
        }

        private static void ReadEngagement(SavedDefenseState state, VoxelEngine.Combat.IDefenseEngagement e)
        {
            if (state == null || e == null || !state.hasEngagement) return;
            e.EngagementRange = state.engagementRange;
            e.FiringArcDegrees = state.firingArcDegrees;
        }

        private static void CaptureDefenseRuntime(GameObject go, SavedPlacedBlock entry)
        {
            var art = go.GetComponentInChildren<VoxelEngine.Combat.Artillery>(true);
            if (art != null)
            {
                entry.defenseState = new SavedDefenseState
                {
                    filter = (int)art.filter,
                    autoMode = art.autoMode,
                    ammo = 0,
                    fuelSeconds = 0f
                };
                WriteAmmoPolicy(entry.defenseState, art);
                WriteEngagement(entry.defenseState, art);
                return;
            }

            var flame = go.GetComponentInChildren<VoxelEngine.Combat.FlamethrowerTurret>(true);
            if (flame != null)
            {
                entry.defenseState = new SavedDefenseState
                {
                    filter = (int)flame.filter,
                    autoMode = flame.autoMode,
                    ammo = 0,
                    fuelSeconds = flame.CaptureFuelSeconds()
                };
                WriteAmmoPolicy(entry.defenseState, flame);
                WriteEngagement(entry.defenseState, flame);
                return;
            }

            var mortar = go.GetComponentInChildren<VoxelEngine.Combat.MortarTurret>(true);
            if (mortar != null)
            {
                entry.defenseState = new SavedDefenseState
                {
                    filter = (int)mortar.filter,
                    autoMode = mortar.autoMode,
                    ammo = 0,
                    fuelSeconds = 0f
                };
                WriteAmmoPolicy(entry.defenseState, mortar);
                WriteEngagement(entry.defenseState, mortar);
                return;
            }

            var giant = go.GetComponentInChildren<VoxelEngine.Combat.GiantShellTurret>(true);
            if (giant != null)
            {
                entry.defenseState = new SavedDefenseState
                {
                    filter = (int)giant.filter,
                    autoMode = giant.autoMode,
                    ammo = 0,
                    fuelSeconds = 0f
                };
                WriteAmmoPolicy(entry.defenseState, giant);
                WriteEngagement(entry.defenseState, giant);
                return;
            }

            var aa = go.GetComponentInChildren<VoxelEngine.Combat.AntiAirTurret>(true);
            if (aa != null)
            {
                entry.defenseState = new SavedDefenseState
                {
                    filter = (int)aa.filter,
                    autoMode = aa.autoMode,
                    ammo = 0,
                    fuelSeconds = 0f,
                    preferAerial = aa.preferAerialOnly,
                    hasPreferAerial = true
                };
                WriteAmmoPolicy(entry.defenseState, aa);
                WriteEngagement(entry.defenseState, aa);
                return;
            }

            var energy = go.GetComponentInChildren<VoxelEngine.Combat.EnergyRelicTurret>(true);
            if (energy != null)
            {
                entry.defenseState = new SavedDefenseState
                {
                    filter = (int)energy.filter,
                    autoMode = energy.autoMode,
                    ammo = 0,
                    fuelSeconds = 0f
                };
                WriteAmmoPolicy(entry.defenseState, energy);
                WriteEngagement(entry.defenseState, energy);
                return;
            }

            var tur = go.GetComponentInChildren<VoxelEngine.Combat.Turret>(true);
            if (tur != null)
            {
                entry.defenseState = new SavedDefenseState
                {
                    filter = (int)tur.filter,
                    autoMode = tur.autoMode,
                    ammo = tur.ammo,
                    fuelSeconds = 0f
                };
                WriteAmmoPolicy(entry.defenseState, tur);
                WriteEngagement(entry.defenseState, tur);
            }
        }

        /// <summary>Capture a maritime engine's player-installed variable service
        /// ports (color-coded fuel/coolant/oxygen/exhaust). Authored model ports are
        /// baked into the prefab and need no save data; only the additive dynamic
        /// ports are recorded here.</summary>
        private static void CaptureMaritimePorts(GameObject go, SavedPlacedBlock entry)
        {
            // 21.7.1 - an engine's player-installed fuel/coolant/oxygen fittings were the one
            // part of a plumbing run that nothing recorded. `VariablePortRecord` even documents
            // itself as being stored on the engine and re-materialised on save/load, but the
            // capture only ever looked for a tank host, so a reload dropped the engine's own
            // ports and every pipe plugged into one lost the socket it was seated on. That is
            // the whole of "reload resets my pipe connections".
            var enginePorts = go.GetComponentInChildren<VoxelEngine.Maritime.MaritimeVariablePorts>(true);
            if (enginePorts != null && enginePorts.HasRecords)
            {
                var engineRecords = enginePorts.CaptureAttachedRecords(); // 21.7.5 - orphans never reach the save file
                if (engineRecords != null && engineRecords.Count > 0)
                {
                    var engineSaved = new SavedMaritimePorts();
                    for (int i = 0; i < engineRecords.Count; i++)
                    {
                        var r = engineRecords[i];
                        if (r == null) continue;
                        engineSaved.ports.Add(new SavedVariablePort
                        {
                            service = r.service,
                            localPos = r.localPos,
                            localOutward = r.localOutward
                        });
                    }
                    if (engineSaved.ports.Count > 0)
                    {
                        entry.maritimePorts = engineSaved;
                        return;
                    }
                }
            }

            // Reuse the same additive port payload for grid tank variable ports.
            var tankPorts = go.GetComponentInChildren<VoxelEngine.GridSystem.GridTankVariablePorts>(true);
            if (tankPorts == null || !tankPorts.HasRecords) return;
            var tankRecords = tankPorts.CaptureAttachedRecords(); // 21.7.5 - orphans never reach the save file
            if (tankRecords == null || tankRecords.Count == 0) return;
            var tankSaved = new SavedMaritimePorts();
            for (int i = 0; i < tankRecords.Count; i++)
            {
                var r = tankRecords[i];
                if (r == null) continue;
                tankSaved.ports.Add(new SavedVariablePort
                {
                    service = r.family,
                    localPos = r.localPos,
                    localOutward = r.localOutward
                });
            }
            entry.maritimePorts = tankSaved;
        }

        /// <summary>
        /// Records what a pipe run is carrying. Restored as cargo, never as flow: the ticker
        /// re-decides movement from the source it finds, so a restored world cannot show a
        /// run pumping with nothing behind it.
        /// </summary>
        private static void CapturePipeCargo(GameObject go, SavedPlacedBlock entry)
        {
            entry.hasPipeCargo = false;
            entry.pipeCargo = 0;
            entry.pipeCargoIsGas = false;

            var water = go.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
            if (water != null)
            {
                if (!water.carriedFluid.HasValue) return;
                entry.hasPipeCargo = true;
                entry.pipeCargoIsGas = false;
                entry.pipeCargo = (int)water.carriedFluid.Value;
                return;
            }

            var gas = go.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true);
            if (gas == null || !gas.carriedGas.HasValue) return;
            entry.hasPipeCargo = true;
            entry.pipeCargoIsGas = true;
            entry.pipeCargo = (int)gas.carriedGas.Value;
        }

        private static void CaptureLightingRuntime(GameObject go, SavedPlacedBlock entry)
        {
            var gridLight = go.GetComponentInChildren<VoxelEngine.Simulation.GridLightBlock>(true);
            var ledStrip = go.GetComponentInChildren<VoxelEngine.Simulation.LEDStrip>(true);
            if (gridLight == null && ledStrip == null) return;

            var cfg = new SavedLightingConfig();
            if (gridLight != null)
            {
                cfg.hasGridLight = true;
                cfg.lightColorR = gridLight.lightColor.r;
                cfg.lightColorG = gridLight.lightColor.g;
                cfg.lightColorB = gridLight.lightColor.b;
                cfg.lightRange = gridLight.range;
                cfg.lightSpotAngle = gridLight.spotAngle;
                cfg.lightIntensity = gridLight.intensity;
                cfg.lightType = gridLight.lightType.ToString();
                cfg.lightWattsDraw = gridLight.wattsDraw;
                cfg.lightMotionActivated = gridLight.motionActivated;
                cfg.lightMotionRadius = gridLight.motionRadius;
                cfg.lightMotionGraceSeconds = gridLight.motionGraceSeconds;
            }

            if (ledStrip != null)
            {
                cfg.hasLedStrip = true;
                cfg.ledColorR = ledStrip.stripColor.r;
                cfg.ledColorG = ledStrip.stripColor.g;
                cfg.ledColorB = ledStrip.stripColor.b;
                cfg.ledBrightness = ledStrip.brightness;
                cfg.ledLength = ledStrip.stripLength;
                cfg.ledSegmentCount = ledStrip.segmentCount;
                cfg.ledStripWidth = ledStrip.stripWidth;
                cfg.ledOffsetX = ledStrip.stripOffset.x;
                cfg.ledOffsetY = ledStrip.stripOffset.y;
                cfg.ledOffsetZ = ledStrip.stripOffset.z;
                cfg.ledShowSegments = ledStrip.showSegments;
                cfg.ledMode = ledStrip.mode.ToString();
                cfg.ledAnimSpeed = ledStrip.animSpeed;
                cfg.ledMotionActivated = ledStrip.motionActivated;
                cfg.ledMotionChaseOnActivation = ledStrip.motionChaseOnActivation;
                cfg.ledMotionRadius = ledStrip.motionRadius;
                cfg.ledMotionGraceSeconds = ledStrip.motionGraceSeconds;
                cfg.ledWattsDraw = ledStrip.wattsDraw;
            }

            entry.lightingConfig = cfg;
        }

        private void SavePlacedTiered(SaveData save)
        {
            var placed = FindObjectsByType<PlacedTieredBlock>(FindObjectsInactive.Exclude);
            foreach (var pb in placed)
            {
                if (pb == null || pb.definition == null) continue;
                var savedPiece = new SavedPlacedTiered
                {
                    family = pb.definition.family.ToString(),
                    tier   = (int)pb.tier,
                    pos    = pb.transform.position,
                    rot    = pb.transform.rotation,
                    rotY   = pb.transform.eulerAngles.y,
                    hp     = pb.hp,
                    ownerId = pb.ownerId ?? ""
                };
                // 17.26.0-dev: the same body anchor a static block carries.
                var pieceAnchor = FindAnchoringBody(pb.transform.position);
                if (pieceAnchor != null)
                {
                    Vector3 local = pieceAnchor.transform.InverseTransformPoint(pb.transform.position);
                    if (IsFiniteVector(local))
                    {
                        savedPiece.hasBodyAnchor = true;
                        savedPiece.anchorBody    = pieceAnchor.settings.bodyName;
                        savedPiece.anchorLocalX  = local.x;
                        savedPiece.anchorLocalY  = local.y;
                        savedPiece.anchorLocalZ  = local.z;
                    }
                }
                var codeLock = pb.GetComponentInChildren<CodeLock>(true);
                if (codeLock != null)
                {
                    savedPiece.hasCodeLock       = true;
                    savedPiece.lockCode          = codeLock.code;
                    savedPiece.lockLocked        = codeLock.isLocked;
                    savedPiece.lockAuthorizedIds = codeLock.BuildWireAuthorizedList();
                }
                save.placedTiered.Add(savedPiece);
            }
            // NO DATA LOSS LAW (17.17.1-dev): carry records this session could not
            // rebuild, exactly as SavePlacedBlocks already does for static blocks.
            foreach (var carried in _unrestoredTiered)
                if (carried != null) save.placedTiered.Add(carried);
        }

        private void SaveQuarries(SaveData save)
        {
            var quarries = FindObjectsByType<VoxelEngine.Transport.Quarry>(FindObjectsInactive.Exclude);
            foreach (var q in quarries)
            {
                if (q == null) continue;
                q.EnsureOutputPublic();
                save.quarries.Add(new SavedQuarry
                {
                    pos = q.transform.position,
                    rot = q.transform.rotation,
                    rotY = q.transform.eulerAngles.y,
                    currentDepth = q.CurrentDepth,
                    cursorX = q.CursorX,
                    cursorZ = q.CursorZ,
                    phase = (int)q.Phase,
                    rangeLvl = q.InstalledRangeLevel,
                    speedLvl = q.InstalledSpeedLevel,
                    effLvl = q.InstalledEfficiencyLevel,
                    outputContainer = SerializeContainer(q.Output)
                });
            }
        }

        private void RestoreQuarries(SaveData save)
        {
            if (save.quarries == null) return;
            // Quarries are restored by finding already-placed quarry blocks (from RestorePlacedBlocks)
            // and applying their saved state.
            var quarries = FindObjectsByType<VoxelEngine.Transport.Quarry>(FindObjectsInactive.Exclude);
            foreach (var sq in save.quarries)
            {
                // Find the quarry closest to the saved position.
                VoxelEngine.Transport.Quarry best = null;
                float bestDist = 2f; // must be within 2m
                foreach (var q in quarries)
                {
                    float d = Vector3.Distance(q.transform.position, sq.pos);
                    if (d < bestDist) { bestDist = d; best = q; }
                }
                if (best != null)
                {
                    best.RestoreState(sq.currentDepth, sq.cursorX, sq.cursorZ, sq.phase, sq.rangeLvl, sq.speedLvl, sq.effLvl);
                    if (sq.outputContainer != null)
                    {
                        best.EnsureOutputPublic();
                        DeserializeInto(best.Output, sq.outputContainer);
                    }
                }
            }
        }

        // Multi-container blocks (furnace, electric furnace) store ALL their containers under one entry's `extraContainers`.
        // To keep the save schema simple we just check for the well-known component types.
        private SavedContainer TryFindContainer(GameObject go)
        {
            var drawer = go.GetComponentInChildren<VoxelEngine.Storage.StorageDrawer>();
            if (drawer != null)
            {
                var sc = SerializeMultiDrawer(drawer);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var display = go.GetComponentInChildren<VoxelEngine.Storage.StorageItemDisplayBlock>();
            if (display != null)
                return SerializeDisplayFilter(display);

            var drawerController = go.GetComponentInChildren<VoxelEngine.Storage.StorageDrawerController>();
            if (drawerController != null)
            {
                var sc = new SavedContainer();
                AttachPortSnapshot(go, sc);
                return sc;
            }

            // ── 14.40.0 mass-storage hardware ─────────────────────────────
            // Each of these must terminate the lookup: their slot contents
            // (and the disks' DiskData payloads) ride the normal container
            // path, so the network survives save/load and MachineSync.
            var serverRack = go.GetComponentInChildren<VoxelEngine.Storage.ServerRack>(true);
            if (serverRack != null)
            {
                serverRack.EnsureContainers();
                // 14.43.0 additive third container: the auto-crafter's pattern
                // bank. Old saves simply carry two containers; DeserializeMulti
                // is tolerant in both directions, and SerializeMulti records a
                // zero-size entry when the component is somehow absent.
                var rackCrafter = serverRack.GetComponent<VoxelEngine.Storage.AutoCrafter>();
                rackCrafter?.EnsureContainers();
                return SerializeMulti(serverRack.ramSlots, serverRack.cpuSlot,
                    rackCrafter != null ? rackCrafter.patternBank : null);
            }

            var nasBlock = go.GetComponentInChildren<VoxelEngine.Storage.NASBlock>(true);
            if (nasBlock != null)
            {
                nasBlock.EnsureContainers();
                return SerializeMulti(nasBlock.diskSlots);
            }

            var powerStation = go.GetComponentInChildren<VoxelEngine.Storage.Powerstation>(true);
            if (powerStation != null)
            {
                powerStation.EnsureContainers();
                return SerializeMulti(powerStation.psuSlots);
            }

            var diskManipulator = go.GetComponentInChildren<VoxelEngine.Storage.DiskManipulator>(true);
            if (diskManipulator != null)
            {
                diskManipulator.EnsureContainers();
                return SerializeMulti(diskManipulator.sourceSlot, diskManipulator.destSlot);
            }

            var storageImporter = go.GetComponentInChildren<VoxelEngine.Storage.StorageImporter>(true);
            if (storageImporter != null)
            {
                storageImporter.EnsureContainers();
                return SerializeMulti(storageImporter.upgradeSlots);
            }

            var storageExporter = go.GetComponentInChildren<VoxelEngine.Storage.StorageExporter>(true);
            if (storageExporter != null)
            {
                storageExporter.EnsureContainers();
                return SerializeMulti(storageExporter.upgradeSlots);
            }

            var armorUpgradeStation = go.GetComponentInChildren<VoxelEngine.Combat.ArmorUpgradeStation>(true);
            if (armorUpgradeStation != null)
                return SerializeMulti(
                    armorUpgradeStation.ArmorSlot,
                    armorUpgradeStation.ModuleSlot,
                    armorUpgradeStation.OutputSlot);

            // 18.26.0: grid biofarm biomass is its only item container.
            var gridBiofarm = go.GetComponentInChildren<VoxelEngine.GridSystem.GridBiofarm>(true);
            if (gridBiofarm != null)
            {
                gridBiofarm.EnsureBiomassInput();
                return SerializeContainer(gridBiofarm.biomassInput);
            }

            // 18.37.1: static Biofarm biomass input and port routing (offline catch-up reads this container).
            var biofarm = go.GetComponentInChildren<VoxelEngine.Building.Biofarm>(true);
            if (biofarm != null)
            {
                biofarm.EnsureContainers();
                var sc = SerializeContainer(biofarm.biomassInput);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            // 18.37.3: grid machine item buffers previously dropped on save/load.
            var gridFurnace = go.GetComponentInChildren<VoxelEngine.GridSystem.GridElectricFurnace>(true);
            if (gridFurnace != null)
                return SerializeMulti(gridFurnace.inputC, gridFurnace.outputC);

            var gridH2O2 = go.GetComponentInChildren<VoxelEngine.GridSystem.GridH2O2Generator>(true);
            if (gridH2O2 != null)
                return SerializeContainer(gridH2O2.iceInput);

            var gridReactor = go.GetComponentInChildren<VoxelEngine.GridSystem.GridPortableReactor>(true);
            if (gridReactor != null)
            {
                gridReactor.EnsureContainers();
                return SerializeMulti(gridReactor.fuelC, gridReactor.iceC, gridReactor.wasteC);
            }

            var gridDrill = go.GetComponentInChildren<VoxelEngine.GridSystem.GridDrill>(true);
            if (gridDrill != null)
                return SerializeContainer(gridDrill.buffer);

            // 18.5.0-dev: the grid farm plots keep two containers - the seed bin and the
            // harvest bin - so a stack of seeds and a waiting crop both survive a reload.
            var farmPlot = go.GetComponentInChildren<VoxelEngine.GridSystem.GridFarmPlotBase>(true);
            if (farmPlot != null)
            {
                farmPlot.EnsureContainers();
                return SerializeMulti(farmPlot.seedInput, farmPlot.harvestOutput);
            }

            // 18.8.0-dev: Grid Automatic Tree Farm (sapling/fertilizer input, timber output, upgrades)
            // and ground PlantBox (seed bin + harvest bin with port configuration).
            var gridTreeFarm = go.GetComponentInChildren<VoxelEngine.GridSystem.GridAutoTreeFarm>(true);
            if (gridTreeFarm != null)
            {
                gridTreeFarm.EnsureContainers();
                return SerializeMulti(gridTreeFarm.inputC, gridTreeFarm.outputC, gridTreeFarm.upgradeC);
            }

            var plantBox = go.GetComponentInChildren<VoxelEngine.Farming.PlantBox>(true);
            if (plantBox != null)
            {
                plantBox.EnsureContainers();
                var sc = SerializeMulti(plantBox.seedInput, plantBox.harvestOutput);
                if (sc != null) AttachPortSnapshot(go, sc);
                return sc;
            }

            var chest = go.GetComponentInChildren<Chest>();
            if (chest != null)
            {
                var sc = SerializeContainer(chest.container);
                if (sc != null) AttachPortSnapshot(go, sc);
                return sc;
            }

            var furnace = go.GetComponentInChildren<Furnace>();
            if (furnace != null)
            {
                var sc = SerializeMulti(furnace.inputC, furnace.fuelC, furnace.outputC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var efurn = go.GetComponentInChildren<ElectricFurnace>();
            if (efurn != null)
            {
                var sc = SerializeMulti(efurn.inputC, efurn.outputC, efurn.upgradeC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var jackPump = go.GetComponentInChildren<VoxelEngine.Crafting.Pumpjack>();
            if (jackPump != null)
            {
                // The pumpjack has been a tank-only machine since 11.0.0-dev: no input
                // barrel slot, no output slot. Its crude and its part-batch are carried
                // by the machine-process record, not by an item container. The empty
                // record is still written so this block keeps terminating the lookup —
                // without it the search would fall through to the generic container
                // handlers below and look for slots the machine no longer has.
                jackPump.EnsureContainers();
                return SerializeMulti();
            }

            var crusher = go.GetComponentInChildren<VoxelEngine.Simulation.Crusher>();
            if (crusher != null)
                return SerializeMulti(crusher.inputC, crusher.outputC, crusher.upgradeC);

            var oreWasher = go.GetComponentInChildren<VoxelEngine.Simulation.OreWasher>(true);
            if (oreWasher != null)
            {
                oreWasher.EnsureContainers();
                var sc = SerializeMulti(oreWasher.inputC, oreWasher.outputC, oreWasher.upgradeC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var foundry = go.GetComponentInChildren<VoxelEngine.Simulation.MetallurgicalFoundry>(true);
            if (foundry != null)
            {
                foundry.EnsureContainers();
                var sc = SerializeMulti(foundry.inputC, foundry.fuelC, foundry.outputC, foundry.upgradeC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var receivingChute = go.GetComponentInChildren<VoxelEngine.Simulation.ReceivingChute>(true);
            if (receivingChute != null)
            {
                receivingChute.EnsureContainers();
                var sc = SerializeMulti(receivingChute.buffer);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var biomassPress = go.GetComponentInChildren<VoxelEngine.Simulation.BiomassPress>(true);
            if (biomassPress != null)
            {
                biomassPress.EnsureContainers();
                var sc = SerializeMulti(biomassPress.inputC, biomassPress.outputC, biomassPress.upgradeC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var autoTreeFarm = go.GetComponentInChildren<VoxelEngine.Farming.AutoTreeFarm>(true);
            if (autoTreeFarm != null)
            {
                autoTreeFarm.EnsureContainers();
                var sc = SerializeMulti(autoTreeFarm.inputC, autoTreeFarm.outputC, autoTreeFarm.upgradeC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var cropHarvester = go.GetComponentInChildren<VoxelEngine.Farming.Harvester>(true);
            if (cropHarvester != null)
            {
                cropHarvester.EnsureOutputPublic();
                return SerializeMulti(cropHarvester.Output);
            }

            var assembler = go.GetComponentInChildren<VoxelEngine.Simulation.Assembler>();
            if (assembler != null)
                return SerializeMulti(assembler.inputC, assembler.outputC, assembler.upgradeC);

            // Petroleum-era machines (9.57.0-dev). Their item slots used to be dropped on
            // save, which meant a plant that had been fed coal and catalyst for a recipe
            // came back with empty slots. The container list of each machine is written in
            // the fixed order its restore branch mirrors.
            var distillation = go.GetComponentInChildren<VoxelEngine.Crafting.DistillationPlant>(true);
            if (distillation != null)
            {
                distillation.EnsureContainers();
                // 18.15.0-dev: the module slots are APPENDED last. DeserializeMulti matches
                // containers by index, so an older save written when this machine had two
                // containers still lands its entries on the inputs and outputs, and the new
                // upgrade record simply restores empty.
                var sc = SerializeMulti(distillation.inputC, distillation.outputC, distillation.upgradeC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var cracker = go.GetComponentInChildren<VoxelEngine.Crafting.CatalyticCracker>(true);
            if (cracker != null)
            {
                cracker.EnsureContainers();
                var sc = SerializeMulti(cracker.inputC, cracker.outputC, cracker.upgradeC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var oilRefinery = go.GetComponentInChildren<VoxelEngine.Crafting.OilRefinery>(true);
            if (oilRefinery != null)
            {
                oilRefinery.EnsureContainers();
                // The upgrade slots matter as much as the recipe slots: refilling them
                // re-fires OnChanged, so the speed and efficiency multipliers come back
                // with the modules the player installed.
                var sc = SerializeMulti(oilRefinery.inputC, oilRefinery.outputC, oilRefinery.upgradeC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var chemicalPlant = go.GetComponentInChildren<VoxelEngine.Industrial.StationaryChemicalPlant>(true);
            if (chemicalPlant != null)
            {
                chemicalPlant.EnsureContainers();
                var sc = SerializeMulti(chemicalPlant.inputC, chemicalPlant.outputC, chemicalPlant.upgradeC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var carbonHarvester = go.GetComponentInChildren<VoxelEngine.Environment.AtmosphericCarbonHarvester>(true);
            if (carbonHarvester != null)
            {
                carbonHarvester.EnsureContainers();
                var sc = SerializeMulti(carbonHarvester.outputC);
                AttachPortSnapshot(go, sc);
                return sc;
            }

            var maritimeGenerator = go.GetComponentInChildren<VoxelEngine.Maritime.GridMaritimeGenerator>();
            if (maritimeGenerator != null)
            {
                var generatorModules = maritimeGenerator.GetModuleSlots();
                if (generatorModules != null)
                    return SerializeContainer(generatorModules);
                return null;
            }

            // Defense magazines (artillery shells / flamethrower fuel). Additive —
            // legacy saves leave these null and magazines start empty.
            var artillery = go.GetComponentInChildren<VoxelEngine.Combat.Artillery>();
            if (artillery != null)
                return SerializeContainer(artillery.ShellMagazine);

            var flamethrower = go.GetComponentInChildren<VoxelEngine.Combat.FlamethrowerTurret>();
            if (flamethrower != null)
                return SerializeContainer(flamethrower.FuelMagazine);

            var mortar = go.GetComponentInChildren<VoxelEngine.Combat.MortarTurret>();
            if (mortar != null)
                return SerializeContainer(mortar.ShellMagazine);

            var giant = go.GetComponentInChildren<VoxelEngine.Combat.GiantShellTurret>();
            if (giant != null)
                return SerializeContainer(giant.ShellMagazine);

            var aa = go.GetComponentInChildren<VoxelEngine.Combat.AntiAirTurret>();
            if (aa != null)
                return SerializeContainer(aa.AmmoMagazine);

            var energy = go.GetComponentInChildren<VoxelEngine.Combat.EnergyRelicTurret>();
            if (energy != null)
                return SerializeContainer(energy.CellMagazine);

            var gasTank = go.GetComponentInChildren<VoxelEngine.Gas.GasTank>();
            if (gasTank != null)
            {
                gasTank.EnsureContainers();
                var sc = SerializeContainer(gasTank.PortableSlot);
                // Encode bulk gas in custom fields via first empty - use SavedPlacedBlock instead.
                return sc;
            }

            // Grid batteries and world batteries both persist their one-item charger
            // dock through the existing container snapshot; bulk charge remains in
            // their dedicated saved state fields.
            var warpDriveStore = go.GetComponentInChildren<VoxelEngine.GridSystem.GridWarpDrive>(true);
            if (warpDriveStore != null)
            {
                warpDriveStore.EnsureResonatorSlots();
                return SerializeContainer(warpDriveStore.resonatorSlots);
            }

            var gridBattery = go.GetComponentInChildren<VoxelEngine.GridSystem.GridBattery>(true);
            if (gridBattery != null)
            {
                gridBattery.EnsureContainers();
                return SerializeContainer(gridBattery.ChargeSlot);
            }

            // The steam engine's one-slot firebox rides the same container snapshot.
            // Bulk boiler state (water, fire) stays in the dedicated steam fields.
            var steamEngine = go.GetComponentInChildren<VoxelEngine.GridSystem.GridSteamEngine>(true);
            if (steamEngine != null)
            {
                steamEngine.EnsureFirebox();
                return SerializeContainer(steamEngine.firebox);
            }

            var powerBattery = go.GetComponentInChildren<VoxelEngine.Power.PowerBattery>();
            if (powerBattery != null)
            {
                powerBattery.EnsureContainers();
                return SerializeContainer(powerBattery.ChargeSlot);
            }

            var gridGas = go.GetComponentInChildren<VoxelEngine.GridSystem.GridGasTank>();
            if (gridGas != null)
            {
                gridGas.EnsureContainers();
                return SerializeContainer(gridGas.PortableSlot);
            }

            // Full-block ventilation unit: persist the docked suit tank (and its reserve).
            var airVent = go.GetComponentInChildren<VoxelEngine.Pressure.GridAirVent>();
            if (airVent != null && airVent.fullBlock)
            {
                airVent.EnsureContainers();
                return SerializeContainer(airVent.SuitDock);
            }

            // 14.28.1: every remaining grid item store - cargo containers, dock holds,
            // bogie holds - through the interface they already implement, rather than
            // a case per block. Cargo containers were reaching neither this method nor
            // its inverse, so a ship's hold was not saved and could not be replicated.
            // Last, so every specific case above still wins.
            var gridStore = go.GetComponentInChildren<VoxelEngine.GridSystem.IGridItemStore>();
            if (gridStore?.ItemStore != null)
                return SerializeContainer(gridStore.ItemStore);

            return null;
        }

        /// <summary>
        /// Capture the item-port config (faces + routing + filters) from any
        /// machine that carries an <see cref="VoxelEngine.Transport.ItemPortRouting"/>.
        /// </summary>
        private void AttachPortSnapshot(GameObject go, SavedContainer sc)
        {
            if (sc == null) return;

            // Prefer the CHEST's own capture. It writes the wireless request list and a
            // buffer's stock target on top of the routing data; going straight to
            // ItemPortRouting silently dropped both, so a reloaded requester came back
            // asking for nothing.
            var chest = go.GetComponentInChildren<VoxelEngine.Building.Chest>();
            if (chest != null)
            {
                var chestSnap = chest.CapturePortSnapshot();
                if (chestSnap != null && chestSnap.HasData) sc.chestPort = chestSnap;
                return;
            }

            var routing = go.GetComponentInChildren<VoxelEngine.Transport.ItemPortRouting>();
            if (routing == null) return;
            var snap = routing.CaptureSnapshot();
            if (snap != null && snap.HasData) sc.chestPort = snap;
        }

        private SavedContainer SerializeContainer(ItemContainer c)
        {
            if (c == null) return null;
            c.EnsureValid();
            var sc = new SavedContainer();
            for (int i = 0; i < c.Slots.Count; i++)
            {
                var s = c.GetSlot(i);
                sc.entries.Add(SerializeStack(s));
            }
            return sc;
        }

        private SavedContainer SerializeMulti(params ItemContainer[] containers)
        {
            var sc = new SavedContainer();
            foreach (var c in containers)
            {
                // Keep the sizes array 1:1 with the containers array so a null
                // container never shifts later containers out of alignment.
                if (c == null) { sc.containerSizes.Add(0); continue; }
                c.EnsureValid();
                sc.containerSizes.Add(c.Slots.Count);
                for (int i = 0; i < c.Slots.Count; i++)
                {
                    var s = c.GetSlot(i);
                    sc.entries.Add(SerializeStack(s));
                }
            }
            return sc;
        }

        private const int MaxPackedDrawerSaveDepth = 4;

        private SavedStack SerializeStack(ItemStack s, int depth = 0)
        {
            var saved = new SavedStack
            {
                itemId = s == null || s.IsEmpty ? "" : s.item.itemId,
                count = s == null || s.IsEmpty ? 0 : s.count,
                durability = s == null || s.IsEmpty ? 0 : s.durability,
                charge = s == null || s.IsEmpty ? 0 : s.charge
            };
            if (s != null && s.payload is VoxelEngine.Items.LiquidType liquidPayload)
            {
                saved.hasLiquidPayload = true;
                saved.liquidPayloadType = (int)liquidPayload;
            }
            // 14.40.0: a storage disk's contents ride the stack itself.
            if (s != null && s.payload is VoxelEngine.Storage.DiskData diskData)
            {
                saved.hasDiskPayload = true;
                saved.diskDataJson = JsonUtility.ToJson(diskData);
            }
            // 14.43.0: an encoded crafting pattern rides the stack too. The
            // item is a runtime clone, so the record stores the stable blank
            // id plus the payload - the loader rebuilds the clone from those.
            if (s != null && s.payload is VoxelEngine.Storage.PatternData patternData)
            {
                saved.hasPatternPayload = true;
                saved.patternRecipeId = patternData.recipeId ?? "";
                saved.patternOutputItemId = patternData.outputItemId ?? "";
                saved.itemId = VoxelEngine.Storage.PatternItems.BlankItemId;
            }
            if (s != null && s.payload is VoxelEngine.Storage.StorageDrawer.DrawerItemPayload payload)
            {
                saved.isPackedDrawer = true;
                saved.packedOriginalItemId = payload.originalItem != null ? payload.originalItem.itemId : saved.itemId;
                saved.drawerStoredItemId = payload.storedItem != null ? payload.storedItem.itemId : "";
                saved.drawerStoredCount = payload.storedCount;
                saved.drawerInstanceId = payload.instanceId;
                if (payload.upgrades != null && depth < MaxPackedDrawerSaveDepth)
                {
                    foreach (var up in payload.upgrades)
                    {
                        if (up == null || up.IsEmpty || up.item == null) continue;
                        saved.drawerUpgrades.Add(new SavedUpgradeStack
                        {
                            itemId = up.item.itemId,
                            count = up.count,
                            durability = up.durability,
                            charge = up.charge
                        });
                    }
                }
                else if (payload.upgrades != null && payload.upgrades.Count > 0)
                    Debug.LogWarning("[WorldState] Packed drawer upgrade nesting exceeded the safe save limit; deeper upgrades were skipped.");
            }
            // 19.0.0: custom engine assembly payload (full EngineWorksSpec + EngineScale).
            if (s != null && s.payload is VoxelEngine.Maritime.CustomEnginePayload cePayload)
            {
                saved.hasCustomEnginePayload = true;
                saved.customEngineJson = JsonUtility.ToJson(cePayload);
            }
            return saved;
        }

        private SavedContainer SerializeMultiDrawer(VoxelEngine.Storage.StorageDrawer drawer)
        {
            drawer.EnsureContainers();
            var sc = new SavedContainer();
            sc.containerSizes.Add(1);
            sc.entries.Add(new SavedStack
            {
                itemId = drawer.storedItem != null && drawer.storedCount > 0 ? drawer.storedItem.itemId : "",
                count = drawer.storedItem != null ? drawer.storedCount : 0,
                durability = 0
            });
            sc.containerSizes.Add(drawer.upgradeSlots.Size);
            for (int i = 0; i < drawer.upgradeSlots.Size; i++)
            {
                var s = drawer.upgradeSlots.GetSlot(i);
                sc.entries.Add(SerializeStack(s));
            }
            return sc;
        }

        private SavedContainer SerializeDisplayFilter(VoxelEngine.Storage.StorageItemDisplayBlock display)
        {
            var sc = new SavedContainer();
            sc.entries.Add(new SavedStack
            {
                itemId = display.filterItem != null ? display.filterItem.itemId : "",
                count = display.filterItem != null ? 1 : 0,
                durability = 0
            });
            return sc;
        }

        // ============================================================
        //                          LOAD
        // ============================================================
        public void LoadAll()
        {
            // 17.26.1-dev: a world is coming up, so the teardown interlock from the
            // previous session must not survive into this one.
            ClearWorldTearingDown();

            if (_loaded) return;

            // Guest records are independent of the world file: a world can have
            // visitors recorded and still be loading for the first time this
            // session, so this is read before the early return below.
            PlayerRecords.Load();

            // Teams are the same kind of sidecar truth: a world's teams exist
            // whether or not its voxel file does yet, and the roster must be
            // live before the first player could possibly open the panel.
            TeamRegistry.Load();

            // 14.37.0 - and the banners those teams fly, same rule.
            VoxelEngine.Networking.TeamBannerRegistry.Load();

            string path = WorldStatePath();
            if (!File.Exists(path))
            {
                CacheLoadedResearchRanks(null);
                _loaded = true;
                CosmicClockSettled = true;
                return;
            }

            try
            {
                // Try the live file, then fall back to the sidecar the atomic save already
                // maintains. That backup has been written on every save for a long time and
                // was never read by anything - so a truncated or corrupt world was
                // unrecoverable despite a perfectly good copy sitting next to it.
                var save = TryReadSave(path, out string readError);
                if (save == null)
                {
                    string previous = path + ".previous";
                    if (File.Exists(previous))
                    {
                        save = TryReadSave(previous, out string backupError);
                        if (save != null)
                            Debug.LogWarning($"[WorldState] Primary save unreadable ({readError}); " +
                                             $"recovered from {previous}.");
                        else
                            Debug.LogError($"[WorldState] Backup also unreadable ({backupError}).");
                    }
                }

                if (save == null)
                {
                    // Distinguish "no world yet" from "world exists but cannot be read".
                    // Only the second case must block autosave.
                    _loadFailed = true;
                    CacheLoadedResearchRanks(null);
                    _loaded = true;
                    CosmicClockSettled = true;
                    Debug.LogError("[WorldState] Could not read the save. Autosave is DISABLED " +
                                   "for this session so the existing file is not overwritten. " +
                                   "Fix or remove the file, then restart.");
                    return;
                }

                MigrateSave(save);
                CacheLoadedResearchRanks(save.researchRanks);

                // 14.45.0 (milestone 12): remember the local-player block as
                // it was READ. A dedicated server has no local player to
                // re-capture at save time, so SaveAll writes this cached
                // block back verbatim - the owner's inventory and position
                // survive any number of dedicated sessions untouched.
                _carriedPlayerBlock = save.localPlayerAbsent ? null : save.player;

                // 14.65.2 - clock FIRST: the bodies must sit at the saved orbital
                // phase before any body-anchored pose (grids, then the player) resolves.
                RestoreCosmicClock(save.cosmicSimulationSeconds);

                // 17.26.0-dev - AND WAIT FOR IT.
                //
                // Restoring the clock is DEFERRED when the cosmos registry is still
                // building (RestoreCosmicClockWhenReady, 14.60.7). Every body-relative
                // pose in this file - blocks, tiered pieces, ships, quarries, the
                // player - is only meaningful once that clock is applied, and resolving
                // them against a t = 0 solar system is exactly the reported trio:
                // "sometimes it loads, sometimes it comes back kilometres off the
                // planet, sometimes nothing comes back at all". So when the clock has
                // not settled yet and the file actually holds world objects, the whole
                // restore sequence waits for it instead of guessing.
                if (!CosmicClockSettled && HasWorldObjectRecords(save))
                {
                    StartCoroutine(RestoreWorldObjectsWhenClockSettles(save, path));
                    Debug.LogWarning("[WorldState] The cosmos is not at its saved phase yet - " +
                                     DescribeWorldObjectRecords(save) +
                                     " will be restored the moment the orbital clock settles.");
                }
                else
                {
                    RestoreWorldObjects(save, path);
                }
            }
            catch (Exception ex)
            {
                // A partial restore is still a failure: half a world written back over a
                // whole one loses the rest. Block autosave rather than risk it.
                _loadFailed = true;
                CacheLoadedResearchRanks(null);
                Debug.LogError("[WorldState] Load failed: " + ex.Message +
                               " - autosave DISABLED for this session to protect the file.");
            }
            _loaded = true;
            if (_loadFailed) CosmicClockSettled = true;   // failed load: release the waiters
        }

        // ============================================================
        //                    MOVABLE GRID PERSISTENCE
        // ============================================================
        // Additive schema: legacy world_state.json files do not contain `grids` and
        // therefore continue through the normal static-world restore path unchanged.
        private void SaveGrids(SaveData save)
        {
            foreach (var grid in FindObjectsByType<GridEntity>(FindObjectsInactive.Exclude))
            {
                var entry = BuildSavedGrid(grid);
                if (entry != null) save.grids.Add(entry);
            }
            // NO DATA LOSS LAW: records that failed to restore this session go back
            // into the file verbatim — the ship exists in the save even while the
            // live world cannot build it.
            foreach (var carried in _unrestoredGrids)
                if (carried != null) save.grids.Add(carried);

            // NO DATA LOSS LAW, part two (14.65.2): a grid that restored fine but was
            // destroyed by load-settling physics used to vanish from the next save with
            // zero trace (a wrong-frame restore crashed it in-session). Through the
            // settling window, a restored grid that no longer exists - or lost every
            // block - gets its ORIGINAL record written back verbatim instead.
            if (_restoreDeathWatchUntil > 0f && Time.unscaledTime <= _restoreDeathWatchUntil)
            {
                foreach (var watch in _restoreDeathWatch)
                {
                    if (watch.Value == null) continue;
                    if (watch.Key != null && watch.Key.BlockCount > 0) continue;   // alive - saved above
                    Debug.LogError($"[WorldState] Restored grid '{watch.Value.identityName}' " +
                                   $"({(watch.Value.blocks != null ? watch.Value.blocks.Count : 0)} blocks) died within " +
                                   "minutes of loading — its saved record is carried forward instead of being dropped.");
                    save.grids.Add(watch.Value);
                }
            }
        }

        /// <summary>Serialize ONE grid. Split out of SaveGrids in 14.25.0 so the same
        /// record that goes to disk can also go on the wire: a joining client rebuilds a
        /// grid from exactly the bytes the host would have saved, which is the only way
        /// the two machines cannot drift apart in what they think the ship IS.</summary>
        private SavedGrid BuildSavedGrid(GridEntity grid)
        {
            if (grid == null || grid.BlockCount == 0) return null;

            bool useBodyPose = grid.Body != null && !grid.Body.isKinematic;
            var entry = new SavedGrid
            {
                // Rigidbody pose is authoritative for dynamic interpolated movable grids;
                // kinematic or freshly created grids before FixedUpdate store their true
                // pose on transform.
                pos = useBodyPose ? grid.Body.position : grid.transform.position,
                rot = useBodyPose ? grid.Body.rotation : grid.transform.rotation,
                netId = VoxelEngine.Networking.GridSync.IdOf(grid),
                ownerId = grid.ownerId ?? "",
                accessMode = grid.accessMode,
                hasAccessMode = true,
                gridSize = (int)grid.gridSize,
                gravityScale = grid.gravityScale,
                dampenersOn = grid.DampenersOn,
                wheelParkingBrake = grid.WheelControlHeld,
                hydrogenStored = grid.HydrogenStored,
                oxygenStored = grid.OxygenStored,
                warpDrivesToUse = grid.WarpDrivesToUse,
                // 14.65.0 — the Grid Control toolbar and the terminal groups ride
                // the grid record: saved to disk AND carried by the join snapshot,
                // because this very record is what goes on the wire.
                controlBar = VoxelEngine.GridSystem.UI.GridControlHud.ExportBar(grid),
                terminalGroups = VoxelEngine.GridSystem.UI.GridMasterTerminal.ExportGroups(grid)
            };
            var origin = VoxelEngine.Cosmos.SpaceOrigin.Instance;
            if (origin != null)
            {
                var cosmic = origin.GetCosmicKm(entry.pos);
                entry.hasCosmic = true;
                entry.cosmicX = cosmic.x;
                entry.cosmicY = cosmic.y;
                entry.cosmicZ = cosmic.z;
            }

            // Additive 9.34.0: the ship's route book. A recorded haul run is player work,
            // so it rides the grid record rather than the recorder block's own state — the
            // book belongs to the vessel and survives the block being moved or replaced.
            // Construct registry: the name and class the player gave this hull.
            var identity = VoxelEngine.GridSystem.GridIdentity.Find(grid);
            if (identity != null && (identity.HasCustomName || identity.Class != VoxelEngine.GridSystem.GridClass.Vessel))
            {
                entry.identityName = identity.HasCustomName ? identity.DisplayName : "";
                entry.identityClass = (int)identity.Class;
            }

            // A committed orbit is saved as its Keplerian elements, NOT as a pose. The
            // station must come back on the same orbit at the correct phase for the
            // reload time, which a frozen position could never express.
            // Rail bogie (11.31.0). Which cell it sits on is NOT saved: the rail graph
            // rebuilds from placed track on load, so the bogie re-latches from its
            // restored world position. Only the player's intent is state.
            var bogie = grid.GetComponent<VoxelEngine.GridSystem.GridRailBogie>();
            if (bogie != null)
            {
                bogie.CaptureState(out bool railPowered, out bool railReversed);
                entry.hasRailBogie = true;
                entry.railPowered = railPowered;
                entry.railReversed = railReversed;
            }

            var rails = grid.GetComponent<VoxelEngine.Cosmos.OrbitalRails>();
            if (rails != null && rails.IsOnRails)
            {
                rails.CaptureState(out bool onRails, out double[] elements, out string parentName);
                entry.onRails = onRails;
                entry.orbitElements = elements;
                entry.orbitParent = parentName;
            }

            var routeBook = grid.GetComponent<VoxelEngine.Navigation.RouteBook>();
            if (routeBook != null && routeBook.Count > 0)
            {
                var shelf = routeBook.Snapshot();
                for (int r = 0; r < shelf.Count; r++)
                {
                    var route = shelf[r];
                    var savedRoute = new SavedRoute { name = route.routeName, speedProfile = route.speedProfileIndex,
                        travelMode = (int)route.travelMode, sceneCoordinates = route.sceneCoordinates };
                    if (route.waypoints != null)
                    {
                        for (int w = 0; w < route.waypoints.Count; w++)
                        {
                            var wp = route.waypoints[w];
                            savedRoute.waypoints.Add(new SavedWaypoint
                            {
                                xKm = wp.positionKm.x, yKm = wp.positionKm.y, zKm = wp.positionKm.z,
                                bodyId = wp.bodyId, label = wp.label, waymarkName = wp.waymarkName,
                                // Additive: a pinned point without its offset would reload as a
                                // point inside the planet.
                                offXKm = wp.anchorOffsetKm.x, offYKm = wp.anchorOffsetKm.y,
                                offZKm = wp.anchorOffsetKm.z,
                            });
                        }
                    }
                    entry.routes.Add(savedRoute);
                }
            }

            // Additive 9.35.0: the ship's armed loop. A loop that was mid-service is written down as
            // *paused at the same leg*: the schedule survives, the flight does not resume at speed.
            var autopilot = grid.GetComponent<VoxelEngine.Navigation.GridRouteAutopilot>();
            if (autopilot != null && autopilot.IsArmed)
            {
                entry.loops.Add(new SavedRouteLoop
                {
                    routeName = autopilot.routeName ?? string.Empty,
                    startWaymark = autopilot.startWaymark ?? string.Empty,
                    endWaymark = autopilot.endWaymark ?? string.Empty,
                    mode = (int)autopilot.mode,
                    fixedRuns = autopilot.fixedRuns,
                    runsCompleted = autopilot.RunsCompleted,
                    targetCharge01 = autopilot.targetCharge01,
                    targetFuel01 = autopilot.targetFuel01,
                    targetHydrogen01 = autopilot.targetHydrogen01,
                    minimumReserve01 = autopilot.minimumReserve01,
                    haltOnWorstBlockHurt01 = autopilot.haltOnWorstBlockHurt01,
                    stopWhenCargoFull = autopilot.stopWhenCargoFull,
                    stopWhenCargoEmpty = autopilot.stopWhenCargoEmpty,
                    cargoStopModeVersion = VoxelEngine.Navigation.GridRouteAutopilot.CargoStopModeSaveVersion,
                    homeCargoMode = (int)autopilot.homeCargoMode,
                    farCargoMode = (int)autopilot.farCargoMode,
                    // Retained so an older build can still read the additive record conservatively.
                    loadCargoAtStops = autopilot.LoadsAtAnyStop,
                    unloadCargoAtStops = autopilot.UnloadsAtAnyStop,
                });
            }
            if (grid.Body != null)
            {
                entry.velocity = grid.Body.linearVelocity;
                entry.angularVelocity = grid.Body.angularVelocity;
            }

            // ── 10.1.0: anchor the grid to the body it belongs to ──────────────
            // Without this a hull reloads at a scene coordinate that only described
            // its place in the frame the save was written in: after the system has run
            // on, or after a frame switch, that coordinate can be thousands of
            // kilometres away from where the ship was parked — or inside a planet.
            // The scene pose stays in the file as the fallback and the diagnostic.
            CaptureGridBodyAnchor(grid, entry);

            foreach (var block in grid.AllBlocks)
            {
                if (block == null) continue;
                var sourceItem = ResolveGridSourceItem(block);
                if (sourceItem == null || string.IsNullOrEmpty(sourceItem.itemId))
                {
                    Debug.LogWarning($"[WorldState] Skipped grid block '{block.name}' because its source item could not be identified safely.");
                    continue;
                }

                var savedBlock = CaptureGridBlockState(block, sourceItem);
                entry.blocks.Add(savedBlock);
            }

            // Belts are logical links rather than blocks, so they live on the
            // grid payload and restore after their shaft endpoints exist.
            var belts = grid.GetComponent<VoxelEngine.Maritime.MechanicalBeltNetwork>();
            if (belts != null)
            {
                belts.PruneMissingEndpoints();
                foreach (var link in belts.Links)
                {
                    entry.mechanicalBelts.Add(new SavedMechanicalBelt
                    {
                        endpointA = link.endpointA,
                        endpointB = link.endpointB
                    });
                }
            }

            // Sealed-room atmosphere: the oxygen charge plus whatever heat and foul
            // gas the volume has trapped (9.32.0). Room shapes are re-solved from the
            // restored hull, so a rebuilt ship stays valid.
            var pressure = grid.GetComponent<VoxelEngine.Pressure.GridPressureSystem>();
            if (pressure != null)
            {
                foreach (var room in pressure.Rooms)
                {
                    if (room == null) continue;
                    bool hasCharge = room.OxygenLitres > 0.01f;
                    bool hasAtmosphere = room.IsSealed
                        && (room.HeatLoadC > 0.01f || room.ExhaustHeatC > 0.01f);
                    if (!hasCharge && !hasAtmosphere) continue;
                    entry.roomCharges.Add(new SavedRoomCharge
                    {
                        anchor = room.Anchor,
                        oxygenLitres = room.OxygenLitres,
                        heatLoadC = room.IsSealed ? room.HeatLoadC : 0f,
                        exhaustLoadC = room.IsSealed ? room.ExhaustHeatC : 0f
                    });
                }
            }

            return entry;
        }

        /// <summary>
        /// New placements retain their source directly. This conservative fallback also
        /// migrates existing in-memory grids created before 5.69.0 when their authored
        /// GridBlockItem display name has one unambiguous match.
        /// </summary>

        // ── per-block capture / apply (14.28.0) ─────────────────────
        //
        // Pulled out of the whole-grid save loop so ONE block's live state can be
        // captured and applied on its own. The save file still walks every block
        // through here exactly as before, but replication can now ask about a
        // single battery or a single cargo container instead of resending a ship.
        // Same code either way, so the wire can never drift from the save format.

        private SavedGridBlock CaptureGridBlockState(GridBlock block, ItemDefinition sourceItem)
        {
            var savedBlock = new SavedGridBlock
            {
                itemId = sourceItem.itemId,
                localRotation = block.transform.localRotation,
                // Exact pose: ground-lifted machine bottoms and port-centred
                // pipe/shaft snaps must restore identically after save/load.
                hasLocalPose = true,
                localPosition = block.transform.localPosition,
                currentHP = block.currentHP,
                enabled = block.Enabled,
                isPrecision = block.IsPrecisionAttachment,
                gridPos = block.GridPos,
                precisionPos = block.PrecisionGridPos,
                precisionHostPos = block.PrecisionHostGridPos,
                container = TryFindContainer(block.gameObject)
            };

            if (block is GridSatellitePayload payloadBlock)
            {
                // The climate directive is a standing order the player gave, so it
                // must survive a reload rather than silently reverting to Monitor.
                savedBlock.hasSatellitePayloadState = true;
                savedBlock.satelliteDirective = (int)payloadBlock.Directive;
                savedBlock.satelliteRelayUpgrade = (int)payloadBlock.RelayUpgrade;
            }
            else if (block is VoxelEngine.Gas.GasVent ventBlock)
            {
                // Louvre position and the lifetime counter are the only two things
                // a vent remembers; the gas itself is already gone.
                savedBlock.hasGasVentState = true;
                savedBlock.gasVentOpen = ventBlock.open;
                savedBlock.gasVentDumped = ventBlock.TotalDumped;
                savedBlock.hasVentilationScaleState = true;
                savedBlock.ventilationAutoScale = ventBlock.autoScaleFlow;
            }
            else if (block is VoxelEngine.Gas.GridFlareStack flareBlock)
            {
                savedBlock.hasFlareStackState = true;
                savedBlock.flareStackOpen = flareBlock.open;
                savedBlock.flareStackRecovery = flareBlock.wasteHeatRecovery;
                savedBlock.flareStackGasDumped = flareBlock.TotalGasBurned;
                savedBlock.flareStackLiquidDumped = flareBlock.TotalLiquidBurned;
            }

            if (block is VoxelEngine.GridSystem.GridTrainScheduleBlock scheduleBlock)
            {
                // The service pattern is the player's standing order to the train;
                // losing it to a reload would silently turn a scheduled line back
                // into a hand-driven one.
                savedBlock.hasTrainScheduleState = true;
                savedBlock.trainScheduleJson = scheduleBlock.ScheduleJson;
                savedBlock.trainScheduleIndex = scheduleBlock.CurrentIndex;
            }

            if (block is VoxelEngine.GridSystem.GridBiofarm biofarmBlock)
            {
                savedBlock.hasGridBiofarmState = true;
                savedBlock.gridBiofarmWater = biofarmBlock.waterStored;
                savedBlock.gridBiofarmOxygen = biofarmBlock.o2Stored;
                savedBlock.gridBiofarmFuel = biofarmBlock.BiomassTimeRemaining;
                savedBlock.gridBiofarmLastServicedAt = biofarmBlock.OfflineLastServicedAt;
                savedBlock.gridBiofarmPendingSeconds = biofarmBlock.OfflinePendingSeconds;
            }

            if (block is VoxelEngine.GridSystem.GridH2O2Generator h2o2Block)
            {
                savedBlock.hasGridH2O2State = true;
                savedBlock.gridH2O2Water = h2o2Block.waterStored;
                savedBlock.gridH2O2H2 = h2o2Block.h2Stored;
                savedBlock.gridH2O2O2 = h2o2Block.o2Stored;
                savedBlock.gridH2O2VoidOverflow = h2o2Block.voidOverflow;
            }

            if (block is VoxelEngine.GridSystem.GridPortableReactor reactorBlock)
            {
                savedBlock.hasGridReactorState = true;
                savedBlock.gridReactorBurnTimer = reactorBlock.BurnTimer;
            }

            if (block is VoxelEngine.Maritime.GridEngineWorks ewBlock)
            {
                var s = ewBlock.Spec;
                savedBlock.hasEngineWorksState = true;
                savedBlock.ewScale = (int)s.scale;
                savedBlock.ewConfig = (int)s.config;
                savedBlock.ewCylinders = s.cylinders;
                savedBlock.ewBoreStroke = (int)s.boreStroke;
                savedBlock.ewIntakeLitres = s.intakeLitres;
                savedBlock.ewFuel = (int)s.fuel;
                savedBlock.ewCompression = s.compressionRatio;
                savedBlock.ewCooling = (int)s.cooling;
                savedBlock.ewAllowAirFallback = s.allowAirFallback;
                savedBlock.ewRunning = ewBlock.TestRunning;
                ewBlock.EnsurePartsBay();
                savedBlock.ewPartsBayJson = JsonUtility.ToJson(SerializeContainer(ewBlock.partsBay));
            }
            else if (block is VoxelEngine.Maritime.GridCustomEngine customEngBlock)
            {
                savedBlock.hasCustomEngineState = true;
                savedBlock.ceSpecJson = JsonUtility.ToJson(customEngBlock.Spec);
                savedBlock.ceInstanceId = customEngBlock.instanceId ?? "";
                savedBlock.ceRunning = customEngBlock.Running;
                savedBlock.ceOutOfFuel = customEngBlock.OutOfFuel;
                savedBlock.ceFuelBufferL = customEngBlock.FuelBufferL;
                savedBlock.ceCoolantBufferL = customEngBlock.CoolantBufferL;
                // 19.0.5: the casing temperature and the thermal trip survive a reload,
                // so a hot engine is never handed back cold and free.
                savedBlock.ceCasingC = customEngBlock.CasingTemperatureC;
                savedBlock.ceThermalTrip = customEngBlock.ThermalTripped;
            }

            if (block is VoxelEngine.GridSystem.GridSteamEngine engineBlock)
            {
                savedBlock.hasSteamEngineState = true;
                savedBlock.steamEngineWater = engineBlock.waterStored;
                savedBlock.steamEngineFiring = engineBlock.firing;
            }

            if (block is VoxelEngine.GridSystem.GridCockpit cockpitBlock)
            {
                savedBlock.hasCockpitState = true;
                savedBlock.cockpitShellStyle = cockpitBlock.shellStyle;
            }

            if (block is VoxelEngine.GridSystem.GridWindowBlock windowBlock)
            {
                savedBlock.hasGridWindowState = true;
                savedBlock.gridWindowPaneStyle = windowBlock.paneStyle;
                savedBlock.gridWindowShape = (int)windowBlock.windowShape;
            }

            if (block is VoxelEngine.GridSystem.GridWheel hubBlock)
            {
                // 13.0.0: a hub remembers which tire is bolted to it. The tire is an
                // attachment, not a lattice block, so it is not in AllBlocks and would
                // otherwise vanish on reload while the hub came back bare.
                savedBlock.hasWheelHubState = true;
                savedBlock.wheelTireItemId = hubBlock.MountedTireItem != null
                    ? hubBlock.MountedTireItem.itemId : string.Empty;
                savedBlock.wheelMountSide = (int)hubBlock.mountSide;
                savedBlock.wheelSizeClass = (int)hubBlock.sizeClass;
                savedBlock.wheelSteerable = hubBlock.isSteerable;
                savedBlock.wheelSuspensionStrength = hubBlock.suspensionStrength;
                savedBlock.wheelRestLength = hubBlock.restLength;
                savedBlock.wheelTravel = hubBlock.suspensionLength;
                savedBlock.wheelTread01 = hubBlock.Tire != null ? hubBlock.Tire.tread01 : 1f;
            }

            if (block is VoxelEngine.GridSystem.GridBannerBlock bannerBlock)
            {
                savedBlock.hasBannerState = true;
                savedBlock.bannerTeamId = bannerBlock.bannerTeamId ?? "";
            }

            if (block is VoxelEngine.GridSystem.GridRailTruck truckBlock)
            {
                // The snap policy is a standing decision about a parked train;
                // a reload must not silently re-enable or disable it.
                savedBlock.hasRailTruckState = true;
                savedBlock.truckAutoSnap = truckBlock.autoSnap;
            }

            var gridDisplay = block.GetComponent<VoxelEngine.Building.RailDisplayScreen>();
            if (gridDisplay != null)
            {
                savedBlock.hasGridDisplayState = true;
                savedBlock.gridDisplayKind = (int)gridDisplay.Kind;
                savedBlock.gridDisplaySource = (int)gridDisplay.Source;
                savedBlock.gridDisplayCustomText = gridDisplay.customText ?? "";
            }
            else if (block is GridGasTank gasTankBlock)
            {
                savedBlock.hasGasTankState = true;
                savedBlock.gasTankType = (int)gasTankBlock.gasType;
                savedBlock.gasTankStored = gasTankBlock.stored;
                savedBlock.gasTankMode = (int)gasTankBlock.mode;
            }
            else if (block is GridLiquidTank liquidTankBlock)
            {
                savedBlock.hasLiquidTankState = true;
                savedBlock.liquidTankType = (int)liquidTankBlock.liquidType;
                savedBlock.liquidTankStored = liquidTankBlock.stored;
                savedBlock.liquidTankMode = (int)liquidTankBlock.mode;
                // 21.7.0 — a residual fuel's temperature and its heater switch travel with the
                // tank, so a loaded ship does not go cold the moment it is reloaded.
                savedBlock.hasLiquidTankHeatState = true;
                savedBlock.liquidTankTemperatureC = liquidTankBlock.LiquidTemperatureC;
                savedBlock.liquidTankHeaterEnabled = liquidTankBlock.ImmersionHeaterEnabled;
            }

            if (block is VoxelEngine.Thermal.GridHeatshield heatshield)
            {
                savedBlock.hasHeatshieldState = true;
                savedBlock.heatshieldAblator = heatshield.ablatorRemaining;
            }

            if (block is VoxelEngine.Pressure.GridAirVent autoVent
                || block is VoxelEngine.Pressure.GridExhaustScrubber autoScrub
                || block is VoxelEngine.Gas.GasVent autoGas)
            {
                // How hard a ventilation unit is allowed to work is a player decision
                // taken on the panel, and on the scrubber it doubles as the rating of a
                // gas line that no longer exists in the save, so both survive a reload.
                savedBlock.hasVentilationScaleState = true;
                savedBlock.ventilationAutoScale = block is VoxelEngine.Pressure.GridAirVent av
                    ? av.autoScaleFlow : true;
                savedBlock.ventilationSupplyFlow = block is VoxelEngine.Pressure.GridExhaustScrubber as2
                    ? as2.supplyFlowLitresPerSecond : 0f;
            }

            if (block is GridBattery gridBattery)
            {
                savedBlock.hasGridBatteryState = true;
                savedBlock.gridBatteryStoredWh = gridBattery.storedWh;
                savedBlock.gridBatteryMode = (int)gridBattery.mode;
            }

            if (block is GridWarpDrive warpDrive)
            {
                savedBlock.hasWarpDriveState = true;
                savedBlock.warpStoredWh = warpDrive.warpStoredWh;
                savedBlock.warpRecharging = warpDrive.recharging;
                savedBlock.warpCooldown01 = warpDrive.Cooldown01;
            }

            if (block is GridWarpGate warpGate)
            {
                savedBlock.hasWarpGateState = true;
                savedBlock.warpGateCharge01 = warpGate.Charge01;
                savedBlock.warpGateCooldown01 = warpGate.Cooldown01;
                savedBlock.warpGatePairingCode = warpGate.pairingCode;
            }

            if (block is VoxelEngine.Maritime.GridGearbox gearbox)
            {
                savedBlock.hasGearboxState = true;
                savedBlock.gearboxRatio = gearbox.EffectiveRatio;
                savedBlock.gearboxSelectedGear = gearbox.selectedGear;
            }

            if (block is GridCryobed cryoBlock)
            {
                savedBlock.customName = cryoBlock.blockName;
                savedBlock.cryobedClaimed = cryoBlock.claimedByLocalPlayer;
                savedBlock.cryobedOxygen = cryoBlock.oxygenStored;
            }

            var shape = block.GetComponent<GridShapeVariantBlock>();
            if (shape != null)
            {
                savedBlock.hasShapeVariant = true;
                savedBlock.shapeVariant = (int)shape.Variant;
            }

            // Existing machine, screen, and lighting state is deliberately
            // stored through the same tested payload used by static blocks.
            savedBlock.runtime = new SavedPlacedBlock();
            CaptureFactoryRuntime(block.gameObject, savedBlock.runtime);
            return savedBlock;
        }

        private void ApplyGridBlockState(GridBlock block, GameObject go, SavedGridBlock saved, bool settleOffline = true)
        {
            // Exact pose restore (ground lifts / port-centred ports snaps); old
            // saves lack the fields and keep the pure lattice pose instead.
            if (saved.hasLocalPose)
                block.transform.localPosition = saved.localPosition;

            // OnPlaced initializes defaults, so reapply persisted state afterwards,
            // clamped against maxHP in case a shell durability multiplier adjusted maxHP.
            block.currentHP = saved.currentHP > 0f
                ? Mathf.Min(saved.currentHP, block.maxHP)
                : block.maxHP;
            block.Enabled = saved.enabled;
            // A battered hull reloads battered: cracks are derived from saved HP.
            block.RefreshDamageVisual();
            if (saved.paintFinish != 0)
            {
                var gp = block.GetComponent<VoxelEngine.Building.BlockPaint>() ?? block.gameObject.AddComponent<VoxelEngine.Building.BlockPaint>();
                gp.Finish = (VoxelEngine.Building.PaintFinishId)saved.paintFinish;
            }
            if (saved.hasSatellitePayloadState && block is GridSatellitePayload restoredPayload)
            {
                restoredPayload.SetDirective((ClimateDirective)saved.satelliteDirective);
                restoredPayload.SetRelayUpgrade((SatelliteRelayUpgrade)saved.satelliteRelayUpgrade);
            }
            else if (saved.hasGasVentState && block is VoxelEngine.Gas.GasVent restoredVent)
            {
                restoredVent.open = saved.gasVentOpen;
                restoredVent.TotalDumped = Mathf.Max(0f, saved.gasVentDumped);
                if (saved.hasVentilationScaleState) restoredVent.autoScaleFlow = saved.ventilationAutoScale;
            }
            else if (saved.hasFlareStackState && block is VoxelEngine.Gas.GridFlareStack restoredFlare)
            {
                restoredFlare.open = saved.flareStackOpen;
                restoredFlare.wasteHeatRecovery = saved.flareStackRecovery;
                restoredFlare.TotalGasBurned = Mathf.Max(0f, saved.flareStackGasDumped);
                restoredFlare.TotalLiquidBurned = Mathf.Max(0f, saved.flareStackLiquidDumped);
            }
            else if (saved.hasVentilationScaleState
                && (block is VoxelEngine.Pressure.GridAirVent
                    || block is VoxelEngine.Pressure.GridExhaustScrubber))
            {
                // The air vent and the scrubber have no state of their own to restore, so
                // this is a standalone branch: only the two tuning decisions ride on it.
                if (block is VoxelEngine.Pressure.GridAirVent restoredAutoVent)
                    restoredAutoVent.autoScaleFlow = saved.ventilationAutoScale;
                if (block is VoxelEngine.Pressure.GridExhaustScrubber restoredScrub)
                    restoredScrub.supplyFlowLitresPerSecond = Mathf.Max(0f, saved.ventilationSupplyFlow);
            }
            else if (saved.hasGasTankState && block is GridGasTank restoredGridGas)
            {
                if (System.Enum.IsDefined(typeof(VoxelEngine.Gas.GasType), saved.gasTankType))
                    restoredGridGas.gasType = (VoxelEngine.Gas.GasType)saved.gasTankType;
                if (System.Enum.IsDefined(typeof(GridTankMode), saved.gasTankMode))
                    restoredGridGas.mode = (GridTankMode)saved.gasTankMode;
                restoredGridGas.stored = Mathf.Clamp(saved.gasTankStored, 0f, restoredGridGas.capacity);
                restoredGridGas.blockName = $"{restoredGridGas.gasType} Tank";
            }
            else if (saved.hasLiquidTankState && block is GridLiquidTank restoredGridLiquid)
            {
                if (System.Enum.IsDefined(typeof(LiquidType), saved.liquidTankType))
                    restoredGridLiquid.liquidType = (LiquidType)saved.liquidTankType;
                if (System.Enum.IsDefined(typeof(GridTankMode), saved.liquidTankMode))
                    restoredGridLiquid.mode = (GridTankMode)saved.liquidTankMode;
                restoredGridLiquid.stored = Mathf.Clamp(saved.liquidTankStored, 0f, restoredGridLiquid.capacity);
                // Additive: a save from before 21.7.0 carries no heat flag, so the fluid is
                // simply seeded to the world's ambient on its first tick. Nothing freezes.
                if (saved.hasLiquidTankHeatState)
                    restoredGridLiquid.RestoreThermalState(saved.liquidTankTemperatureC, saved.liquidTankHeaterEnabled);
            }

            if (saved.hasHeatshieldState && block is VoxelEngine.Thermal.GridHeatshield restoredShield)
                restoredShield.ablatorRemaining =
                    Mathf.Clamp(saved.heatshieldAblator, 0f, restoredShield.ablatorCapacity);

            if (saved.hasGridBatteryState && block is GridBattery restoredGridBattery)
            {
                if (System.Enum.IsDefined(typeof(GridBatteryMode), saved.gridBatteryMode))
                    restoredGridBattery.mode = (GridBatteryMode)saved.gridBatteryMode;
                restoredGridBattery.storedWh = Mathf.Clamp(saved.gridBatteryStoredWh, 0f, restoredGridBattery.capacityWh);
            }

            if (saved.hasWarpDriveState && block is GridWarpDrive restoredWarp)
                restoredWarp.RestorePersistentState(saved.warpStoredWh, saved.warpRecharging, saved.warpCooldown01);

            if (saved.hasWarpGateState && block is GridWarpGate restoredGate)
                restoredGate.RestorePersistentState(saved.warpGateCharge01, saved.warpGateCooldown01, saved.warpGatePairingCode);

            if (saved.hasGearboxState && block is VoxelEngine.Maritime.GridGearbox restoredGearbox)
                restoredGearbox.RestorePersistentSettings(saved.gearboxRatio, saved.gearboxSelectedGear);

            if (saved.container != null) RestoreContainer(go, saved.container);
            if (saved.runtime != null) RestoreFactoryRuntime(go, saved.runtime);
            if (saved.hasGridBiofarmState && block is VoxelEngine.GridSystem.GridBiofarm restoredBiofarm)
                restoredBiofarm.RestoreOfflineState(saved.gridBiofarmWater, saved.gridBiofarmOxygen,
                    saved.gridBiofarmFuel, saved.gridBiofarmLastServicedAt,
                    saved.gridBiofarmPendingSeconds, settleOffline);
            if (saved.hasGridH2O2State && block is VoxelEngine.GridSystem.GridH2O2Generator restoredH2O2)
            {
                restoredH2O2.waterStored = Mathf.Clamp(saved.gridH2O2Water, 0f, Mathf.Max(0f, restoredH2O2.waterCapacity));
                restoredH2O2.h2Stored = Mathf.Clamp(saved.gridH2O2H2, 0f, Mathf.Max(0f, restoredH2O2.h2Capacity));
                restoredH2O2.o2Stored = Mathf.Clamp(saved.gridH2O2O2, 0f, Mathf.Max(0f, restoredH2O2.o2Capacity));
                restoredH2O2.voidOverflow = saved.gridH2O2VoidOverflow;
            }
            if (saved.hasGridReactorState && block is VoxelEngine.GridSystem.GridPortableReactor restoredReactor)
                restoredReactor.RestoreBurnTimer(saved.gridReactorBurnTimer);

            if (saved.hasEngineWorksState && block is VoxelEngine.Maritime.GridEngineWorks restoredEw)
            {
                var s = new VoxelEngine.Maritime.EngineWorksSpec
                {
                    scale = (VoxelEngine.Maritime.EngineScale)saved.ewScale,
                    config = (VoxelEngine.Maritime.EngineConfiguration)saved.ewConfig,
                    cylinders = saved.ewCylinders,
                    boreStroke = (VoxelEngine.Maritime.EngineBoreStroke)saved.ewBoreStroke,
                    intakeLitres = saved.ewIntakeLitres,
                    fuel = (VoxelEngine.Items.LiquidType)saved.ewFuel,
                    compressionRatio = saved.ewCompression,
                    cooling = (VoxelEngine.Maritime.EngineCooling)saved.ewCooling,
                    allowAirFallback = saved.ewAllowAirFallback,
                };
                restoredEw.EnsurePartsBay();
                if (!string.IsNullOrEmpty(saved.ewPartsBayJson))
                {
                    try
                    {
                        var sc = JsonUtility.FromJson<SavedContainer>(saved.ewPartsBayJson);
                        if (sc != null) DeserializeInto(restoredEw.partsBay, sc);
                    }
                    catch { /* empty bay on corrupt JSON */ }
                }
                restoredEw.RestoreState(s, saved.ewRunning);
            }
            else if (saved.hasCustomEngineState && block is VoxelEngine.Maritime.GridCustomEngine restoredCe)
            {
                var s = VoxelEngine.Maritime.EngineWorksSpec.Default;
                if (!string.IsNullOrEmpty(saved.ceSpecJson))
                {
                    try { s = JsonUtility.FromJson<VoxelEngine.Maritime.EngineWorksSpec>(saved.ceSpecJson); }
                    catch { /* fall back to default */ }
                }
                restoredCe.RestoreState(s, saved.ceInstanceId, saved.ceRunning, saved.ceOutOfFuel,
                    saved.ceFuelBufferL, saved.ceCoolantBufferL,
                    saved.ceCasingC > 0f ? saved.ceCasingC : VoxelEngine.Maritime.GridCustomEngine.AmbientTemperatureC,
                    saved.ceThermalTrip);
            }
        }

        /// <summary>One grid block's live state as JSON - the same payload the save
        /// file holds for it. Replication rides this seam so there is no second
        /// serializer to fall out of step with the first.</summary>
        public string CaptureGridBlockJson(GridBlock block)
        {
            if (block == null) return "";
            var sourceItem = ResolveGridSourceItem(block);
            if (sourceItem == null || string.IsNullOrEmpty(sourceItem.itemId)) return "";
            return JsonUtility.ToJson(CaptureGridBlockState(block, sourceItem));
        }

        /// <summary>Apply a captured block state onto a block that already exists.
        /// Deliberately NOT a rebuild: the block is there, only its contents and
        /// charge are being brought up to date.</summary>
        public void ApplyGridBlockJson(GridBlock block, string json)
        {
            if (block == null || string.IsNullOrEmpty(json)) return;
            var saved = JsonUtility.FromJson<SavedGridBlock>(json);
            if (saved == null) return;
            ApplyGridBlockState(block, block.gameObject, saved, settleOffline: false);
        }

        /// <summary>Build one NEW block onto an existing grid from the same JSON the
        /// save file holds for it (14.29.0). This is the host-side half of grid build
        /// authority: a client that placed a block captures it through
        /// <see cref="CaptureGridBlockJson"/> and the host recreates it here through
        /// the restore path a save file uses, so every rule that path enforces - an
        /// occupied cell refused, an unknown item skipped - applies to a guest's
        /// building exactly as it applies to a loaded world. False when nothing was
        /// added, and adding nothing is always safe.</summary>
        public bool ApplyGridBlockAddJson(VoxelEngine.GridSystem.GridEntity grid, string json)
        {
            if (grid == null || string.IsNullOrEmpty(json)) return false;
            try
            {
                if (_itemById.Count == 0) BuildItemCache();
                var saved = JsonUtility.FromJson<SavedGridBlock>(json);
                return saved != null && RestoreOneGridBlock(grid, saved) != null;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[WorldState] ApplyGridBlockAddJson: " + ex.Message);
                return false;
            }
        }

        private ItemDefinition ResolveGridSourceItem(GridBlock block)
        {
            if (block == null) return null;
            if (block.SourceItem != null) return block.SourceItem;

            GridBlockItem match = null;
            foreach (var candidate in _gridBlockById.Values)
            {
                if (candidate == null || candidate.displayName != block.blockName) continue;
                if (match != null)
                {
                    // Never guess between two identically named authored items.
                    return null;
                }
                match = candidate;
            }
            if (match != null) block.SourceItem = match;
            return match;
        }

        // 14.65.1 — NO DATA LOSS LAW. A record that failed to become a live
        // object is never dropped: it is carried VERBATIM into every future save
        // until the day it restores. Losing a ship because one restore threw —
        // silently — is the one failure mode a save system may never have.
        private readonly List<SavedGrid> _unrestoredGrids = new();
        private readonly List<SavedPlacedBlock> _unrestoredPlaced = new();
        // 17.17.1-dev: the tiered half of the same law. Before this, a tiered record
        // (foundation, wall, window, door, ...) whose definition was not resolvable
        // at restore time was dropped WITHOUT A WORD and was then missing from every
        // later save - the only place in the save system where a record could die
        // silently. It now behaves exactly like its placed-block twin.
        private readonly List<SavedPlacedTiered> _unrestoredTiered = new();

        private int RestoreGrids(SaveData save)
        {
            int anchored = 0;
            _unrestoredGrids.Clear();
            _poseCorrectionQueue.Clear();
            _restoreDeathWatch.Clear();
            if (save.grids == null || save.grids.Count == 0) return 0;

            // 14.65.2 - when the cosmos is not ready (or the clock not yet applied) at
            // this point, every body-anchored pose below resolves against a missing or
            // t=0 universe. Queue those grids for a second-chance placement once it
            // settles - restoring them "successfully" kilometres from their true pose
            // is exactly how three anchored ships died in-session and left the save.
            var cosmosReg = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            bool cosmosSettledNow = cosmosReg != null && cosmosReg.IsReady && CosmicClockSettled;

            foreach (var savedGrid in save.grids)
            {
                GridEntity restored = null;
                bool fromAnchor = false;
                try
                {
                    restored = RestoreOneGrid(savedGrid, out fromAnchor);
                }
                catch (System.Exception e)
                {
                    Debug.LogError("[WorldState] Grid restore THREW — record preserved for the next save. " + e);
                }
                if (restored != null)
                {
                    if (fromAnchor) anchored++;
                    // NO DATA LOSS LAW, part two: watch every restored grid through the
                    // load-settling window - one that dies keeps its record (SaveGrids).
                    _restoreDeathWatch.Add(new KeyValuePair<GridEntity, SavedGrid>(restored, savedGrid));
                    if (!cosmosSettledNow && (savedGrid.hasBodyAnchor || savedGrid.hasCosmic))
                        _poseCorrectionQueue.Add(new KeyValuePair<GridEntity, SavedGrid>(restored, savedGrid));
                    continue;
                }
                // A non-empty record that produced no grid is a loss candidate:
                // say so LOUDLY and carry it forward unchanged.
                if (savedGrid != null && savedGrid.blocks != null && savedGrid.blocks.Count > 0)
                {
                    Debug.LogError($"[WorldState] Grid '{savedGrid.identityName}' ({savedGrid.blocks.Count} blocks) did NOT restore — record carried forward unchanged.");
                    _unrestoredGrids.Add(savedGrid);
                }
            }

            _restoreDeathWatchUntil = Time.unscaledTime + 120f;
            if (_poseCorrectionQueue.Count > 0) StartCoroutine(CorrectRestoredGridPoses());

            return anchored;
        }

        /// <summary>14.65.2 - second-chance placement for anchored grids. RestoreGrids
        /// runs synchronously at scene load, where the cosmos registry can still be
        /// building and the orbital clock unapplied: a body-anchored grid then resolves
        /// against a missing or t=0 body, lands kilometres from its true pose, and dies
        /// to physics before the next save. Once the universe settles, every queued
        /// record is re-resolved; a surviving grid sitting away from its real pose is
        /// re-parked, and a player standing on or floating beside it rides along.</summary>
        private System.Collections.IEnumerator CorrectRestoredGridPoses()
        {
            float deadline = Time.unscaledTime + 25f;
            while (Time.unscaledTime < deadline)
            {
                var reg = VoxelEngine.Cosmos.CosmicRegistry.Instance;
                if (reg != null && reg.IsReady && CosmicClockSettled) break;
                yield return null;
            }
            // One extra frame so a freshly applied clock has actually placed the bodies.
            yield return null;

            foreach (var pair in _poseCorrectionQueue)
            {
                var grid = pair.Key;
                var record = pair.Value;
                if (grid == null || record == null) continue;
                // Someone already flying it owns its pose now.
                if (grid.ActiveCockpit != null && grid.ActiveCockpit.Pilot != null) continue;
                try
                {
                    ResolveSavedGridPose(record, out Vector3 pos, out Quaternion rot, out bool fromAnchor);
                    if (!fromAnchor && !record.hasCosmic) continue;
                    Vector3 current = grid.Body != null ? grid.Body.position : grid.transform.position;
                    Vector3 delta = pos - current;
                    if (delta.sqrMagnitude <= 16f) continue;   // close enough - leave physics alone
                    Debug.LogWarning($"[WorldState] Re-parked restored grid '{grid.name}' {delta.magnitude:0} m onto its " +
                                     "settled anchor pose (the cosmos finished loading after the grid restored).");
                    grid.RestorePersistentPose(pos, rot,
                        record.wheelParkingBrake ? Vector3.zero : record.velocity,
                        record.wheelParkingBrake ? Vector3.zero : record.angularVelocity);

                    // A player standing on (or station-keeping beside) the hull rides the correction.
                    var pc = FindAnyObjectByType<VoxelEngine.Player.PlayerController>();
                    if (pc != null && (pc.transform.position - current).sqrMagnitude < 150f * 150f)
                    {
                        var playerCc = pc.GetComponent<CharacterController>();
                        if (playerCc != null) playerCc.enabled = false;
                        pc.transform.position += delta;
                        if (playerCc != null) playerCc.enabled = true;
                    }
                }
                catch (System.Exception e)
                {
                    Debug.LogError("[WorldState] Grid pose correction failed: " + e);
                }
            }
            _poseCorrectionQueue.Clear();
        }

        /// <summary>Rebuild ONE grid from its record. Split out of RestoreGrids in 14.25.0
        /// so a client can apply a single grid handed to it over the network through the
        /// exact code path that loads one from disk. Returns null when the record is
        /// unusable. <paramref name="fromAnchor"/> reports whether the pose came from a
        /// body anchor rather than the raw saved scene coordinate.</summary>
        private GridEntity RestoreOneGrid(SavedGrid savedGrid, out bool fromAnchor, bool fromNetwork = false)
        {
            fromAnchor = false;
            if (savedGrid == null || savedGrid.blocks == null || savedGrid.blocks.Count == 0) return null;
            if (!System.Enum.IsDefined(typeof(GridSize), savedGrid.gridSize))
            {
                Debug.LogWarning("[WorldState] Skipped a movable grid with an unknown grid size.");
                return null;
            }

            // 10.1.0: the anchor decides where the hull comes back. A grid with no anchor
            // — every save written before this round — resolves to its saved scene pose.
            ResolveSavedGridPose(savedGrid, out Vector3 gridPosition, out Quaternion gridRotation, out fromAnchor);

            var grid = GridEntity.Create(gridPosition, (GridSize)savedGrid.gridSize, gridRotation);
            grid.name = "Grid (restored)";
            // Claim the saved identity before anything else can mint a fresh one.
            VoxelEngine.Networking.GridSync.Adopt(grid, savedGrid.netId);
            grid.ownerId = savedGrid.ownerId ?? "";
            grid.accessMode = savedGrid.hasAccessMode
                ? (int)VoxelEngine.Networking.SharedOwnership.ClampMode(savedGrid.accessMode)
                : (int)VoxelEngine.Networking.AccessShareMode.Team;
            grid.gravityScale = savedGrid.gravityScale > 0f ? savedGrid.gravityScale : grid.gravityScale;
            grid.DampenersOn = savedGrid.dampenersOn;
            grid.SetWheelParkingBrake(savedGrid.wheelParkingBrake);
            grid.RestorePersistentPose(gridPosition, gridRotation,
                savedGrid.wheelParkingBrake ? Vector3.zero : savedGrid.velocity,
                savedGrid.wheelParkingBrake ? Vector3.zero : savedGrid.angularVelocity,
                applyGroundClearance: !fromNetwork);
            grid.HydrogenStored = Mathf.Max(0f, savedGrid.hydrogenStored);
            grid.OxygenStored = Mathf.Max(0f, savedGrid.oxygenStored);

            // Structural blocks must be present before Detail blocks can restore
            // their host-cell relationship and attached pipe topology.
            RestoreGridBlocks(grid, savedGrid.blocks, false);
            RestoreGridBlocks(grid, savedGrid.blocks, true);

            // 14.65.0 — groups first (the bar may reference them), then the bar.
            // Cells resolve against the just-restored blocks. A cosmetic payload
            // may NEVER break a hull restore (14.65.1).
            try
            {
                VoxelEngine.GridSystem.UI.GridMasterTerminal.ImportGroups(grid, savedGrid.terminalGroups);
                VoxelEngine.GridSystem.UI.GridControlHud.ImportBar(grid, savedGrid.controlBar);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[WorldState] Grid Control toolbar restore skipped: " + e.Message);
            }

            // Construct registry (11.13.0). Only attach the component when the save
            // actually carries an identity, so legacy grids stay componentless.
            if (!string.IsNullOrEmpty(savedGrid.identityName) || savedGrid.identityClass != 0)
            {
                var identity = VoxelEngine.GridSystem.GridIdentity.Ensure(grid);
                identity.SetDisplayName(savedGrid.identityName);
                identity.SetGridClass((VoxelEngine.GridSystem.GridClass)savedGrid.identityClass);
            }

            // Restore a committed orbit last: the blocks must exist first so the grid
            // has its real mass and bounds before it is parked kinematic on rails.
            if (savedGrid.hasRailBogie)
            {
                // Deferred a frame: the rail track is restored as placed blocks by this
                // same load pass, so latching now would find an empty graph.
                StartCoroutine(RestoreRailBogieNextFrame(grid, savedGrid.railPowered, savedGrid.railReversed));
            }

            if (savedGrid.onRails && savedGrid.orbitElements != null && savedGrid.orbitElements.Length >= 7)
            {
                var rails = grid.gameObject.AddComponent<VoxelEngine.Cosmos.OrbitalRails>();
                rails.RestoreState(savedGrid.orbitElements, savedGrid.orbitParent);
            }

            // Route books restore onto the grid component, created here if the save has one
            // and the ship somehow lost its recorder: losing a run because a block was
            // uninstalled would be a worse outcome than an orphaned shelf.
            if (savedGrid.routes != null && savedGrid.routes.Count > 0)
            {
                var routeBook = VoxelEngine.Navigation.RouteBook.For(grid, create: true);
                if (routeBook != null)
                {
                    var restored = new List<VoxelEngine.Navigation.ShipRoute>(savedGrid.routes.Count);
                    for (int r = 0; r < savedGrid.routes.Count; r++)
                    {
                        var sr = savedGrid.routes[r];
                        if (sr == null || string.IsNullOrWhiteSpace(sr.name)) continue;
                        var route = new VoxelEngine.Navigation.ShipRoute
                        {
                            routeName = sr.name,
                            travelMode = (VoxelEngine.Navigation.RouteTravelMode)sr.travelMode,
                            sceneCoordinates = sr.sceneCoordinates,
                            speedProfileIndex = Mathf.Clamp(sr.speedProfile, 0, 2),
                        };
                        if (sr.waypoints != null)
                        {
                            for (int w = 0; w < sr.waypoints.Count; w++)
                            {
                                var sw = sr.waypoints[w];
                                if (sw == null) continue;
                                var restoredWp = new VoxelEngine.Navigation.RouteWaypoint(
                                    new Unity.Mathematics.double3(sw.xKm, sw.yKm, sw.zKm), null, sw.label);
                                if (!string.IsNullOrWhiteSpace(sw.waymarkName))
                                    restoredWp.waymarkName = sw.waymarkName;
                                if (!string.IsNullOrWhiteSpace(sw.bodyId))
                                {
                                    // The anchor is re-derived from the offset rather than trusted
                                    // from the record: the registry's live position is the truth,
                                    // and a body whose own place changed shape still gets a sane
                                    // point relative to it.
                                    var reg = VoxelEngine.Cosmos.CosmicRegistry.Instance;
                                    var host = VoxelEngine.Navigation.RouteWaypoint.FindBody(reg, sw.bodyId);
                                    if (host != null)
                                    {
                                        restoredWp.positionKm = reg.CosmicPositionOf(host)
                                            + new Unity.Mathematics.double3(sw.offXKm, sw.offYKm, sw.offZKm);
                                        restoredWp.bodyId = sw.bodyId;
                                        restoredWp.anchorOffsetKm = new Unity.Mathematics.double3(
                                            sw.offXKm, sw.offYKm, sw.offZKm);
                                    }
                                    else
                                    {
                                        restoredWp.bodyId = sw.bodyId;
                                        restoredWp.anchorOffsetKm = new Unity.Mathematics.double3(
                                            sw.offXKm, sw.offYKm, sw.offZKm);
                                    }
                                }
                                route.waypoints.Add(restoredWp);
                            }
                        }
                        if (route.waypoints.Count > 0) restored.Add(route);
                    }
                    routeBook.Restore(restored);
                }
            }

            // Additive 9.35.0: reload the armed loop. Restored *paused*, on purpose: a schedule the
            // player set before quitting should never resume a burn on its own the moment the world
            // loads. One button press in the panel, and the ship has its job back.
            if (savedGrid.loops != null && savedGrid.loops.Count > 0)
            {
                var savedLoop = savedGrid.loops[0];
                if (savedLoop != null)
                {
                    var ap = grid.GetComponent<VoxelEngine.Navigation.GridRouteAutopilot>();
                    if (ap == null) ap = grid.gameObject.AddComponent<VoxelEngine.Navigation.GridRouteAutopilot>();
                    ap.routeName = savedLoop.routeName ?? string.Empty;
                    ap.startWaymark = savedLoop.startWaymark ?? string.Empty;
                    ap.endWaymark = savedLoop.endWaymark ?? string.Empty;
                    ap.mode = (VoxelEngine.Navigation.AutoRunMode)Mathf.Clamp(savedLoop.mode, 0, 2);
                    ap.fixedRuns = Mathf.Max(1, savedLoop.fixedRuns);
                    ap.targetCharge01 = Mathf.Clamp01(savedLoop.targetCharge01);
                    ap.targetFuel01 = Mathf.Clamp01(savedLoop.targetFuel01);
                    ap.targetHydrogen01 = Mathf.Clamp01(savedLoop.targetHydrogen01);
                    ap.minimumReserve01 = Mathf.Clamp01(savedLoop.minimumReserve01);
                    ap.haltOnWorstBlockHurt01 = Mathf.Clamp01(savedLoop.haltOnWorstBlockHurt01);
                    ap.stopWhenCargoFull = savedLoop.stopWhenCargoFull;
                    ap.stopWhenCargoEmpty = savedLoop.stopWhenCargoEmpty;
                    ap.RestoreCargoModes(savedLoop.cargoStopModeVersion, savedLoop.homeCargoMode,
                        savedLoop.farCargoMode, savedLoop.loadCargoAtStops, savedLoop.unloadCargoAtStops);
                    ap.RestorePaused(savedLoop.runsCompleted);
                }
            }

            if (savedGrid.mechanicalBelts != null && savedGrid.mechanicalBelts.Count > 0)
            {
                var links = new List<VoxelEngine.Maritime.MechanicalBeltLink>(savedGrid.mechanicalBelts.Count);
                foreach (var savedBelt in savedGrid.mechanicalBelts)
                {
                    if (savedBelt == null) continue;
                    links.Add(new VoxelEngine.Maritime.MechanicalBeltLink(savedBelt.endpointA, savedBelt.endpointB));
                }
                VoxelEngine.Maritime.MechanicalBeltNetwork.GetOrAdd(grid)?.RestoreLinks(links);
            }

            if (savedGrid.roomCharges != null && savedGrid.roomCharges.Count > 0)
            {
                var pressure = VoxelEngine.Pressure.GridPressureSystem.For(grid);
                if (pressure != null)
                {
                    pressure.Solve();
                    foreach (var charge in savedGrid.roomCharges)
                    {
                        if (charge == null) continue;
                        foreach (var room in pressure.Rooms)
                        {
                            if (room == null || room.Anchor != charge.anchor) continue;
                            room.OxygenLitres = Mathf.Clamp(charge.oxygenLitres, 0f, room.CapacityLitres);
                            // Legacy saves leave both at zero: a room that never
                            // stored an atmosphere loads as a room that has none.
                            room.HeatLoadC = Mathf.Clamp(charge.heatLoadC, 0f,
                                VoxelEngine.Thermal.ThermalRules.RoomMaxRiseC);
                            room.ExhaustHeatC = Mathf.Clamp(charge.exhaustLoadC, 0f,
                                VoxelEngine.Thermal.ThermalRules.RoomExhaustReferenceC);
                            break;
                        }
                    }
                }
            }

            grid.RecalculateMass();
            // A powered/hydrogen-fuelled unlocked grid with dampeners on must
            // never resume a stale serialized drift vector in space.
            grid.StabilizeRestoredVelocityIfPossible();
            // Colliders now exist, so resolve only the small post-load terrain
            // interpenetration before the restore pose releases physics.
            // Skip on live network replication so the Host's authoritative pose is preserved verbatim.
            if (!fromNetwork)
                grid.ResolvePersistentGroundClearance();
            return grid;
        }

        private void RestoreGridBlocks(GridEntity grid, List<SavedGridBlock> blocks, bool precisionPass)
        {
            foreach (var saved in blocks)
            {
                if (saved == null || saved.isPrecision != precisionPass) continue;
                // 14.65.1 — one bad block must never kill a whole ship's restore.
                try { RestoreOneGridBlock(grid, saved); }
                catch (System.Exception e)
                {
                    Debug.LogError($"[WorldState] Grid block '{saved.itemId}' failed to restore on '{grid.name}' — rest of the hull continues. " + e);
                }
            }
        }

        /// <summary>True while an engine carrying this saved instance id already lives on
        /// any grid - the identity check behind the duplicate-engine guard.</summary>
        private static bool EngineInstanceAlreadyRestored(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return false;
            for (int g = 0; g < GridEntity.Active.Count; g++)
            {
                var grid = GridEntity.Active[g];
                if (grid == null) continue;
                foreach (var block in grid.AllBlocks)
                {
                    var engine = block as VoxelEngine.Maritime.GridCustomEngine;
                    if (engine != null && engine.instanceId == instanceId) return true;
                }
            }
            return false;
        }

        /// <summary>21.7.5 - ONE post-restore reconciliation: destroy every variable
        /// port (engine or tank) that no live pipe is mated to. Saves written before
        /// the live-disconnect cleanup persisted orphaned ports unfiltered; this pass
        /// heals them on load instead of stranding the port locked forever.</summary>
        private static void PruneOrphanedVariablePorts()
        {
            var engines = VoxelEngine.Maritime.MaritimeVariablePorts.Live;
            for (int i = engines.Count - 1; i >= 0; i--)
                if (engines[i] != null) engines[i].PruneOrphanedPorts();
            var tanks = VoxelEngine.GridSystem.GridTankVariablePorts.Live;
            for (int i = tanks.Count - 1; i >= 0; i--)
                if (tanks[i] != null) tanks[i].PruneOrphanedPorts();
        }

        /// <summary>Rebuild ONE block onto an existing grid from its saved record.
        /// Pulled out of the whole-grid restore loop (14.29.0) so a single block a
        /// CLIENT built can be added to the host's hull through the exact code path
        /// a save file uses - same prefab resolution, same state application, no
        /// second builder to drift out of step with the first. Returns null when the
        /// record is unusable or the cell is already taken.</summary>
        private GridBlock RestoreOneGridBlock(GridEntity grid, SavedGridBlock saved)
        {
            if (grid == null || saved == null) return null;
            // 21.7.5 - duplicate-engine guard, checked BEFORE Instantiate so a second
            // copy of the same engine can never enter the world (the old code checked
            // only the anchor cell in _blocks AFTER instantiating, and TryAddSavedBlock
            // deliberately allows legacy footprint overlap - so a record anchored on
            // an alias cell of the already-registered engine, or a redelivered network
            // record, spawned a twin engine beside the original on every load).
            // Rules: (a) a structural engine record whose anchor cell is already
            // occupied by ANY registered block is a duplicate; (b) an engine whose
            // footprint cells (AppendFootprintOffsets at the saved tier/rotation)
            // overlap a DIFFERENT registered engine is a duplicate - two legitimately
            // separate engines never share cells, and a fresh client-placed engine
            // (new GUID, free cells) always passes; (c) the same saved instanceId
            // already living on any grid is a duplicate, whatever cell it claims.
            if (!saved.isPrecision && saved.hasCustomEngineState)
            {
                if (grid.OccupiedCells.ContainsKey(saved.gridPos)) return null;
                if (!string.IsNullOrEmpty(saved.ceInstanceId) && EngineInstanceAlreadyRestored(saved.ceInstanceId))
                    return null;
                if (!string.IsNullOrEmpty(saved.ceSpecJson))
                {
                    try
                    {
                        var probeSpec = JsonUtility.FromJson<VoxelEngine.Maritime.EngineWorksSpec>(saved.ceSpecJson);
                        var probeOffsets = new List<Vector3Int>(16);
                        VoxelEngine.Maritime.GridEngineWorks.AppendFootprintOffsets(
                            probeSpec.scale, saved.localRotation, probeOffsets);
                        for (int i = 0; i < probeOffsets.Count; i++)
                        {
                            Vector3Int cell = saved.gridPos + probeOffsets[i];
                            if (grid.OccupiedCells.TryGetValue(cell, out var occupant)
                                && occupant is VoxelEngine.Maritime.GridCustomEngine)
                                return null;
                        }
                    }
                    catch (System.Exception) { /* tier probe is best-effort; anchor + id guards above still apply */ }
                }
            }
            {   // body kept at loop depth: lifted verbatim from RestoreGridBlocks
                if (!_itemById.TryGetValue(saved.itemId, out var sourceItem) || sourceItem == null)
                {
                    Debug.LogWarning($"[WorldState] Skipped grid block '{saved.itemId}' because its source item is unavailable.");
                    return null;
                }

                GameObject prefab = sourceItem is GridBlockItem gridItem ? gridItem.blockPrefab
                    : sourceItem is BlockItem placedItem ? placedItem.placedPrefab : null;
                if (prefab == null)
                {
                    Debug.LogWarning($"[WorldState] Skipped grid block '{saved.itemId}' because its prefab is unavailable.");
                    return null;
                }

                var go = Instantiate(prefab);
                var block = go.GetComponent<GridBlock>() ?? go.AddComponent<GridBlock>();
                // Grid footprints are registered below, before runtime state is applied.
                // Install the saved engine tier now so the correct collider and port
                // geometry exist at registration time; ApplyGridBlockState remains the
                // only place that performs the full engine rebuild.
                if (block is VoxelEngine.Maritime.GridCustomEngine restoredCustomEngine
                    && saved.hasCustomEngineState && !string.IsNullOrEmpty(saved.ceSpecJson))
                {
                    try
                    {
                        var savedSpec = JsonUtility.FromJson<VoxelEngine.Maritime.EngineWorksSpec>(saved.ceSpecJson);
                        restoredCustomEngine.PrepareFootprintRestore(savedSpec, saved.ceInstanceId);
                    }
                    catch (System.Exception e)
                    {
                        Debug.LogWarning($"[WorldState] Engine tier restore deferred for '{saved.itemId}': {e.Message}");
                    }
                }
                block.SourceItem = sourceItem;
                block.blockName = !string.IsNullOrEmpty(saved.customName) ? saved.customName : sourceItem.displayName;
                if (sourceItem is GridBlockItem authoredGridItem)
                {
                    block.BlockMass = authoredGridItem.blockMass;
                    block.maxHP = authoredGridItem.blockHP;
                }
                else if (sourceItem is BlockItem authoredPlacedItem)
                {
                    block.maxHP = authoredPlacedItem.blockHealth;
                }
                block.currentHP = saved.currentHP > 0f ? saved.currentHP : block.maxHP;
                block.Enabled = saved.enabled;
                if (saved.paintFinish != 0)
                {
                    var gp = block.GetComponent<VoxelEngine.Building.BlockPaint>() ?? block.gameObject.AddComponent<VoxelEngine.Building.BlockPaint>();
                    gp.Finish = (VoxelEngine.Building.PaintFinishId)saved.paintFinish;
                }
                if (block is GridCryobed restoredGridCryo)
                {
                    restoredGridCryo.claimedByLocalPlayer = saved.cryobedClaimed;
                    restoredGridCryo.oxygenStored = Mathf.Clamp(saved.cryobedOxygen, 0f, restoredGridCryo.oxygenCapacity);
                }

                var restoredSchedule = block.GetComponent<VoxelEngine.GridSystem.GridTrainScheduleBlock>();
                if (restoredSchedule != null && saved.hasTrainScheduleState)
                {
                    restoredSchedule.ScheduleJson = saved.trainScheduleJson;
                    restoredSchedule.RestoreServiceState(saved.trainScheduleIndex);
                }

                if (block is VoxelEngine.GridSystem.GridRailTruck restoredTruck && saved.hasRailTruckState)
                    restoredTruck.autoSnap = saved.truckAutoSnap;

                // 13.0.0 wheel hub: tuning first, then refit the exact tire item that was
                // bolted on. A legacy save has no flag and restores as a bare hub, which is
                // the intended breaking change — the rig needs tires fitted before it drives.
                if (block is VoxelEngine.GridSystem.GridBannerBlock restoredGridBanner && saved.hasBannerState)
                    restoredGridBanner.SetTeam(saved.bannerTeamId ?? "");

                // 17.39.0 cockpit shell: the hull is part of the block, not of the item.
                // A record written after this version says which shell it wore. An older
                // record does not, but its item id does: a ship built with the cab cockpit
                // comes back as a cockpit wearing the cab, not as the default crawler.
                if (block is VoxelEngine.GridSystem.GridCockpit restoredCockpit)
                {
                    int shell = saved.hasCockpitState
                        ? saved.cockpitShellStyle
                        : string.Equals(saved.itemId, "gitem_cockpitcab", System.StringComparison.OrdinalIgnoreCase)
                            ? VoxelEngine.GridSystem.CockpitShellBuilder.StyleCab
                            : VoxelEngine.GridSystem.CockpitShellBuilder.StyleCrawler;
                    VoxelEngine.GridSystem.CockpitShellBuilder.SetShell(restoredCockpit, shell);
                }

                if (block is VoxelEngine.GridSystem.GridWindowBlock restoredWindow)
                {
                    int paneStyle = saved.hasGridWindowState
                        ? saved.gridWindowPaneStyle
                        : VoxelEngine.GridSystem.GridWindowBlock.PaneClear;
                    int windowShape = saved.hasGridWindowState
                        ? saved.gridWindowShape
                        : (int)VoxelEngine.GridSystem.GridWindowShape.Square;
                    restoredWindow.SetWindowShape(windowShape);
                    restoredWindow.SetPaneStyle(paneStyle);
                }

                if (block is VoxelEngine.GridSystem.GridWheel restoredHub && saved.hasWheelHubState)
                {
                    if (System.Enum.IsDefined(typeof(VoxelEngine.GridSystem.WheelSizeClass), saved.wheelSizeClass))
                    {
                        restoredHub.sizeClass = (VoxelEngine.GridSystem.WheelSizeClass)saved.wheelSizeClass;
                        restoredHub.wheelSizeCells = (int)restoredHub.sizeClass;
                    }
                    if (System.Enum.IsDefined(typeof(VoxelEngine.GridSystem.WheelMountSide), saved.wheelMountSide))
                        restoredHub.mountSide = (VoxelEngine.GridSystem.WheelMountSide)saved.wheelMountSide;
                    restoredHub.isSteerable = saved.wheelSteerable;
                    if (saved.wheelSuspensionStrength > 0.01f) restoredHub.suspensionStrength = saved.wheelSuspensionStrength;
                    if (saved.wheelRestLength > 0.01f) restoredHub.restLength = saved.wheelRestLength;
                    if (saved.wheelTravel > 0.01f) restoredHub.suspensionLength = saved.wheelTravel;

                    if (!string.IsNullOrEmpty(saved.wheelTireItemId)
                        && _itemById.TryGetValue(saved.wheelTireItemId, out var tireItem) && tireItem != null
                        && restoredHub.MountTireFromItem(tireItem) && restoredHub.Tire != null)
                    {
                        restoredHub.Tire.tread01 = Mathf.Clamp01(saved.wheelTread01 <= 0f ? 1f : saved.wheelTread01);
                    }
                }

                // Named apart from the maritime restoredEngine above: same method,
                // and C# forbids shadowing it in a sibling pattern branch.
                if (block is VoxelEngine.GridSystem.GridSteamEngine restoredSteamEngine && saved.hasSteamEngineState)
                {
                    restoredSteamEngine.waterStored = Mathf.Clamp(saved.steamEngineWater, 0f, restoredSteamEngine.waterCapacity);
                    restoredSteamEngine.firing = saved.steamEngineFiring;
                }

                var restoredGridDisplay = block.GetComponent<VoxelEngine.Building.RailDisplayScreen>();
                if (restoredGridDisplay != null && saved.hasGridDisplayState)
                {
                    restoredGridDisplay.Configure(
                        (VoxelEngine.Building.ScreenKind)saved.gridDisplayKind,
                        (VoxelEngine.Building.ScreenSource)saved.gridDisplaySource,
                        saved.gridDisplayCustomText);
                }

                if (sourceItem is BlockItem attachedItem)
                {
                    var placed = go.GetComponent<PlacedBlock>() ?? go.AddComponent<PlacedBlock>();
                    placed.Item = attachedItem;
                    placed.Hp = Mathf.RoundToInt(block.currentHP);
                    placed.onGrid = true;
                }

                if (saved.hasShapeVariant && System.Enum.IsDefined(typeof(VoxelEngine.UI.GridShapeVariant), saved.shapeVariant))
                {
                    var shape = block.GetComponent<GridShapeVariantBlock>() ?? block.gameObject.AddComponent<GridShapeVariantBlock>();
                    shape.Configure((VoxelEngine.UI.GridShapeVariant)saved.shapeVariant,
                        saved.isPrecision ? GridSize.Small : grid.gridSize);
                }

                if (saved.isPrecision)
                {
                    var layer = grid.GetComponent<GridPrecisionAttachmentLayer>() ?? grid.gameObject.AddComponent<GridPrecisionAttachmentLayer>();
                    if (!layer.AddBlock(saved.precisionPos, saved.precisionHostPos, block, saved.localRotation))
                    {
                        Destroy(go);
                        return null;
                    }
                }
                else
                {
                    if (grid.Blocks.ContainsKey(saved.gridPos))
                    {
                        Destroy(go);
                        return null;
                    }
                    block.transform.rotation = grid.transform.rotation * saved.localRotation;
                    if (!grid.TryAddSavedBlock(saved.gridPos, block))
                    {
                        Destroy(go);
                        return null;
                    }
                }

                ApplyGridBlockState(block, go, saved);
                return block;
            }
        }

        private void RestorePlayer(SaveData save) => RestorePlayer(save.player, 0d);   // clock handled by RestoreCosmicClock (14.65.2)

        /// <summary>14.65.2 - apply the saved orbital clock (sync when the registry is
        /// ready, deferred otherwise) and track settlement, so load-order consumers
        /// (PlayerSpawner, the grid pose correction) can wait for a placed universe.</summary>
        private void RestoreCosmicClock(double seconds)
        {
            if (seconds <= 0d) { CosmicClockSettled = true; return; }
            var registry = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            if (registry != null && registry.IsReady)
            {
                registry.RestoreSimulationSeconds(seconds);
                AnchorCosmicClock(seconds);
                CosmicClockSettled = true;
                return;
            }
            StartCoroutine(RestoreCosmicClockWhenReady(seconds));
        }

        // ── 17.17.1-dev: cosmic clock guardianship ────────────────────────────
        // The restore itself was never the weak point - something AFTER it could
        // still rewind the system to t = 0 (a layout regenerated once the bootstrap
        // finishes, a registry rebuilt late), and a save written during such a
        // rewind stored 0 and parked the sun somewhere new every session. These two
        // members remember the reading we restored and how much scaled game time
        // has passed since, so the watchdog can put the system back and a save can never write
        // a clock we know to be wrong.
        private double _clockAnchorSeconds;
        private double _clockAnchorGameTime;
        private bool   _clockWatchdogRunning;
        private float  _nextRetryAt;

        /// <summary>Records a successfully applied clock reading as the session's
        /// baseline and starts the watchdog once.</summary>
        private void AnchorCosmicClock(double seconds)
        {
            if (seconds <= 0d) return;
            _clockAnchorSeconds  = seconds;
            _clockAnchorGameTime = Time.timeAsDouble;
            if (_clockWatchdogRunning) return;
            _clockWatchdogRunning = true;
            StartCoroutine(CosmicClockWatchdog());
        }

        /// <summary>The clock reading this session should be showing right now:
        /// the restored baseline advanced by the same scaled game time used by
        /// CosmicRegistry.Update. Pausing therefore freezes both clocks together.
        /// 0 when this session never restored anything (a fresh world).</summary>
        private double ComputeExpectedCosmicSeconds()
        {
            if (_clockAnchorSeconds <= 0d) return 0d;
            var registry = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            double pace = registry != null && registry.orbitalTimeScale > 0d ? registry.orbitalTimeScale : 1d;
            return _clockAnchorSeconds + (Time.timeAsDouble - _clockAnchorGameTime) * pace;
        }

        /// <summary>Watches the orbital clock for the first minutes of a session and
        /// re-applies the saved reading if anything rewound it to t = 0 underneath
        /// the restore. A clock that only ever advances can never legitimately drop
        /// kilometres below its baseline, so a drop is always somebody's reset.</summary>
        private System.Collections.IEnumerator CosmicClockWatchdog()
        {
            float deadline = Time.unscaledTime + 120f;
            while (Time.unscaledTime < deadline)
            {
                yield return null;
                var registry = VoxelEngine.Cosmos.CosmicRegistry.Instance;
                if (registry == null || !registry.IsReady) continue;
                double expected = ComputeExpectedCosmicSeconds();
                if (expected <= 0d) yield break;
                // 10 s of slack: propagation hitches and a paused editor must never
                // read as a rewind.
                if (registry.SimulationSeconds >= expected - 10d) continue;
                Debug.LogWarning($"[WorldState] Orbital clock rewound to {registry.SimulationSeconds:0.#}s (expected {expected:0.#}s) — re-applying the saved phase.");
                registry.RestoreSimulationSeconds(expected);
                _clockAnchorSeconds  = expected;
                _clockAnchorGameTime = Time.timeAsDouble;
            }
        }

        /// <summary>17.17.1-dev - a self-healing second chance for every record the
        /// first restore pass could not resolve. The definition/item cache sees only
        /// assets that are already loaded when Start runs; on a cold boot the player
        /// (and with it the tiered registry and every inventory item asset) can come
        /// into existence a moment later, which used to cost the session its placed
        /// pieces until the player left the world and came back. While anything is
        /// still unrestored we rebuild the cache and run the ordinary restore paths
        /// again - they recompute their carried lists, so whatever resolves now
        /// appears in the world, and whatever never resolves stays carried, logged
        /// and saved instead of vanishing.</summary>
        private System.Collections.IEnumerator RetryUnrestoredRestores()
        {
            float deadline = Time.unscaledTime + 60f;
            while (Time.unscaledTime < deadline
                   && (_unrestoredPlaced.Count > 0 || _unrestoredTiered.Count > 0))
            {
                yield return null;
                if (Time.unscaledTime < _nextRetryAt) continue;
                _nextRetryAt = Time.unscaledTime + 1.5f;
                if (_loadFailed) yield break;   // a broken save never spawns half a world

                BuildItemCache();
                int placedBefore  = _unrestoredPlaced.Count;
                int tieredBefore  = _unrestoredTiered.Count;
                VoxelEngine.Maritime.ManifoldBundles.BeginRestore();
                VoxelEngine.Maritime.GridCustomEngine.BeginRestore();
                try
                {
                    if (placedBefore > 0)
                        RestorePlacedBlocks(new SaveData { placedBlocks = new List<SavedPlacedBlock>(_unrestoredPlaced) });
                    if (tieredBefore > 0)
                        RestorePlacedTiered(new SaveData { placedTiered = new List<SavedPlacedTiered>(_unrestoredTiered) });
                }
                finally
                {
                    VoxelEngine.Maritime.ManifoldBundles.EndRestore();
                    VoxelEngine.Maritime.GridCustomEngine.EndRestore();
                }

                int recovered = (placedBefore - _unrestoredPlaced.Count) + (tieredBefore - _unrestoredTiered.Count);
                if (recovered > 0)
                {
                    Debug.Log($"[WorldState] Retry restored {recovered} saved record(s) once their assets were loaded " +
                              $"({_unrestoredPlaced.Count + _unrestoredTiered.Count} still pending).");
                    // 21.7.2 - RestorePlacedBlocks no longer rebuilds bundles itself (the single
                    // post-restore pass lives at the end of RestoreWorldObjects), so a record this
                    // retry just recovered gets its manifold lines restated here, once.
                    PruneOrphanedVariablePorts();
                    VoxelEngine.Maritime.GridCustomEngine.RefreshRestoredPlumbing();
                    VoxelEngine.Maritime.ManifoldBundles.RebuildAll();
                }
            }
            int left = _unrestoredPlaced.Count + _unrestoredTiered.Count;
            if (left > 0)
                Debug.LogWarning($"[WorldState] {left} saved record(s) still unrestored after the retry window; " +
                                 "they stay carried in every save until this build can resolve them.");
        }

        /// <summary>14.60.7 - deferred orbital-clock restore for loads where the
        /// cosmos registry finishes building after the save is applied.</summary>
        private System.Collections.IEnumerator RestoreCosmicClockWhenReady(double seconds)
        {
            float deadline = Time.unscaledTime + 20f;
            while (Time.unscaledTime < deadline)
            {
                var reg = VoxelEngine.Cosmos.CosmicRegistry.Instance;
                if (reg != null && reg.IsReady)
                {
                    reg.RestoreSimulationSeconds(seconds);
                    AnchorCosmicClock(seconds);
                    CosmicClockSettled = true;
                    Debug.Log($"[WorldState] Cosmic clock restored (deferred) to t={seconds:0.#}s once the registry was ready.");
                    yield break;
                }
                yield return null;
            }
            Debug.LogWarning("[WorldState] Cosmic clock restore timed out waiting for the registry — session stays at t=0.");
            CosmicClockSettled = true;   // settled wrong is still settled: never leave the waiters hanging
        }

        /// <summary>Puts one player back: pose, inventory, equipment, hotbar.
        /// <paramref name="cosmicSimulationSeconds"/> is 0 for a record that did
        /// not come from this machine's own save - a guest must never wind the
        /// host's solar system back to whenever they last logged off.</summary>
        private void RestorePlayer(SavedPlayer record, double cosmicSimulationSeconds)
        {
            var save = new SaveData { player = record, cosmicSimulationSeconds = cosmicSimulationSeconds };
            if (save.player == null) return;
            var inv = FindAnyObjectByType<Inventory>();
            if (inv == null) return;

            // ── 9.57.1-dev: decide the restore pose BEFORE anything moves the origin ──
            // Priority: the body anchor (exact, frame-independent) → the raw scene
            // coordinate if it is coherent with the scene we just loaded → nothing at all,
            // which leaves the player to PlayerSpawner's bed/world-spawn path. A rejected
            // save is never rewritten and never guessed at.
            Vector3 restorePosition = default;
            bool hasRestorePosition = TryResolveSavedPlayerPosition(save.player, out restorePosition, out bool bodyAnchored);
            if (!hasRestorePosition && save.player.container != null)
            {
                Debug.LogWarning("[WorldState] Saved player position was not coherent with the loaded scene " +
                                 "(inside a celestial body, or stale relative to a re-anchored origin). " +
                                 "The player is placed by the spawn system at the bed/world spawn instead, and the " +
                                 "rejected position is not written back over the save.");
            }

            float restoreRotY = IsFinite(save.player.rotY) ? save.player.rotY : 0f;

            // ── Cosmic clock first (9.57.1-dev) ──
            // The system is generated at t=0 on every load, so bodies must be put back on
            // the reading the save was written at before any cosmic coordinate is resolved.
            var registry = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            if (registry != null && registry.IsReady && save.cosmicSimulationSeconds > 0d)
            {
                registry.RestoreSimulationSeconds(save.cosmicSimulationSeconds);
                AnchorCosmicClock(save.cosmicSimulationSeconds);
            }
            else if (save.cosmicSimulationSeconds > 0d)
                // 14.60.7 - the registry can lag this restore at scene load. The old
                // silent skip left the session at t = 0: every body at the wrong
                // orbital phase, so last session's scene coordinates (player saves,
                // bed points) resolved kilometres away. Defer until it is ready.
                StartCoroutine(RestoreCosmicClockWhenReady(save.cosmicSimulationSeconds));

            bool deepSpaceRestored = false;
            if (hasRestorePosition)
            {
                // Teleport only after validating the coordinates. A corrupt NaN/Infinity
                // player pose must never touch the live transform because it can poison
                // physics, chunk streaming, and follow-up autosaves before PlayerSpawner
                // gets a chance to choose a fresh/bed spawn.
                var cc = inv.GetComponent<CharacterController>();
                if (cc != null) cc.enabled = false;
                inv.transform.position = restorePosition;
                inv.transform.eulerAngles = new Vector3(0, restoreRotY, 0);
                if (cc != null) cc.enabled = true;

                // Real-space restore for a genuine deep-space / high-orbit logout: re-anchor
                // the floating origin at the saved cosmic position and re-enter the saved
                // frame. This is ONLY correct when the saved position is really out in space
                // — re-anchoring for a planet-side save moves every celestial body while the
                // static blocks and grids stay at their saved scene coordinates, which is
                // exactly how a base ends up floating in space beside a player who never
                // left the ground (9.57.1-dev).
                bool deepSpaceSave = !bodyAnchored && IsClearOfEveryBody(restorePosition);
                if (deepSpaceSave && HasUsableCosmicPosition(save.player)
                    && VoxelEngine.Cosmos.CosmicRegistry.Instance != null
                    && VoxelEngine.Cosmos.CosmicRegistry.Instance.IsReady)
                {
                    var bootstrap = VoxelEngine.Cosmos.CosmosBootstrap.Instance;
                    if (bootstrap != null)
                    {
                        bootstrap.RestoreCosmicState(
                            new Vector3((float)save.player.cosmicPosX, (float)save.player.cosmicPosY, (float)save.player.cosmicPosZ),
                            save.player.frameBody);
                        // Re-apply the scene position AFTER the anchor settled so the
                        // CharacterController sits exactly on the saved pose.
                        inv.transform.position = restorePosition;
                        inv.transform.eulerAngles = new Vector3(0, restoreRotY, 0);
                        deepSpaceRestored = true;
                    }
                }
                else if (bodyAnchored)
                {
                    Debug.Log($"[WorldState] Player restored from its body anchor '{save.player.anchorBody}' at {restorePosition} " +
                              "(no origin re-anchor — the scene already matches the body).");
                }
            }

            // 9.57.1-dev: the loaded frame can disagree with where the player actually is
            // (a stale 'SOL'/deep-space frame over a ground position is exactly what turned a
            // normal rejoin into a fall through an unstreamed world). Re-point the frame and
            // the voxel streamer at the body the restored position sits on before anything
            // else runs, so the surface exists when the player is handed control.
            if (hasRestorePosition && !deepSpaceRestored) EnsureStreamingBodyAt(restorePosition);

            // Inventory + equipment.
            if (save.player.container != null) DeserializeInto(inv.container, save.player.container);
            var equipment = inv.GetComponent<VoxelEngine.Player.PlayerEquipment>();
            if (equipment == null) equipment = inv.gameObject.AddComponent<VoxelEngine.Player.PlayerEquipment>();
            if (save.player.jetpackSlots != null) DeserializeInto(equipment.JetpackSlots, save.player.jetpackSlots);
            if (save.player.helmetSlots != null) DeserializeInto(equipment.HelmetSlots, save.player.helmetSlots);
            if (save.player.oxygenTankSlots != null) DeserializeInto(equipment.OxygenTankSlots, save.player.oxygenTankSlots);
            if (save.player.armorSlots != null) DeserializeInto(equipment.ArmorSlots, save.player.armorSlots);
            if (save.player.instrumentSlots != null) DeserializeInto(equipment.InstrumentSlots, save.player.instrumentSlots);
            inv.SetActiveHotbar(save.player.activeHotbarIndex);
        }

        /// <summary>
        /// Resolve the pose a saved player record should be restored at, in this order:
        /// the body anchor (exact and frame-independent), then the raw scene coordinate
        /// when it is coherent with the freshly loaded scene. Returns false when neither
        /// can be trusted, which hands the decision to the bed/world-spawn path.
        /// </summary>
        private bool TryResolveSavedPlayerPosition(SavedPlayer player, out Vector3 position, out bool bodyAnchored)
        {
            position = default;
            bodyAnchored = false;
            if (player == null) return false;

            if (player.hasAnchor && !string.IsNullOrEmpty(player.anchorBody))
            {
                var body = FindSceneBodyByName(player.anchorBody);
                if (body != null)
                {
                    Vector3 anchored = body.transform.TransformPoint(
                        new Vector3(player.anchorLocalX, player.anchorLocalY, player.anchorLocalZ));
                    if (IsFiniteVector(anchored))
                    {
                        position = anchored;
                        bodyAnchored = true;
                        return true;
                    }
                }
                else
                {
                    Debug.LogWarning($"[WorldState] Saved body anchor '{player.anchorBody}' is not in this scene; " +
                                     "falling back to the saved scene coordinate.");
                }
            }

            if (IsFiniteVector(player.pos))
            {
                if (IsSafePlayerSavePosition(player.pos))
                {
                    position = player.pos;
                    return true;
                }
                // 14.65.2 - a grid deck at the saved position is its own truth: the
                // player logged out standing on (or floating beside) a ship, and grids
                // restore at the same relative scene pose this save wrote. The body
                // coherence test above can run against a universe at the wrong orbital
                // phase and must not veto a deck wake. Grids restore BEFORE the player
                // (LoadAll order, 14.65.2), so the hull is already present here.
                var deckHits = Physics.OverlapSphere(player.pos, 6f, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < deckHits.Length; i++)
                {
                    if (deckHits[i] == null) continue;
                    if (deckHits[i].GetComponentInParent<GridEntity>() == null) continue;
                    position = player.pos;
                    return true;
                }
            }
            return false;
        }

        /// <summary>The scene body whose settings name matches, or null. Used by the player and grid restores.</summary>
        private static VoxelEngine.Cosmos.CelestialBody FindSceneBodyByName(string bodyName)
        {
            var registry = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            if (registry != null && registry.SceneBodies != null)
            {
                foreach (var kv in registry.SceneBodies)
                {
                    if (kv.Key == null || kv.Key.settings == null || kv.Value == null) continue;
                    if (string.Equals(kv.Key.settings.bodyName, bodyName, StringComparison.OrdinalIgnoreCase))
                        return kv.Value;
                }
            }
            var active = VoxelEngine.Cosmos.GravityProvider.ActiveBody;
            if (active != null && active.settings != null
                && string.Equals(active.settings.bodyName, bodyName, StringComparison.OrdinalIgnoreCase))
                return active;
            var home = VoxelEngine.Cosmos.CosmosBootstrap.Instance != null
                ? VoxelEngine.Cosmos.CosmosBootstrap.Instance.HomeBody : null;
            if (home != null && home.settings != null
                && string.Equals(home.settings.bodyName, bodyName, StringComparison.OrdinalIgnoreCase))
                return home;
            return null;
        }

        /// <summary>True when the position is clear of every body's surface (2 km of margin) — a real space restore, not a surface one.</summary>
        private static bool IsClearOfEveryBody(Vector3 scenePos)
        {
            var registry = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            if (registry == null || !registry.IsReady) return true;
            bool sawBody = false;
            foreach (var kv in registry.SceneBodies)
            {
                if (kv.Key == null || kv.Key.settings == null || kv.Value == null) continue;
                sawBody = true;
                float altitude = Vector3.Distance(scenePos, kv.Value.transform.position) - kv.Value.SurfaceRadius;
                if (altitude < 2000f) return false;   // inside an atmosphere / low orbit
            }
            return sawBody;
        }

        /// <summary>
        /// Point the reference frame AND the voxel streamer at the body the given scene
        /// position sits on/near (2000 m window). A no-op when they already agree or when no
        /// body is close, so space positions are never dragged onto a planet.
        /// </summary>
        /// <summary>14.65.2 - public bridge for PlayerSpawner: when the load-time
        /// player restore was rejected (registry still building), the spawner resolves
        /// the saved position itself AFTER waiting for the cosmos - and must then point
        /// the frame and the voxel streamer at the body that position sits on, exactly
        /// like a successful load-time restore would have.</summary>
        public static void EnsureStreamingForRestoredPosition(Vector3 scenePos) => EnsureStreamingBodyAt(scenePos);

        private static void EnsureStreamingBodyAt(Vector3 scenePos)
        {
            var registry = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            var origin = VoxelEngine.Cosmos.SpaceOrigin.Instance;
            var bootstrap = VoxelEngine.Cosmos.CosmosBootstrap.Instance;
            if (registry == null || !registry.IsReady || origin == null || bootstrap == null) return;

            VoxelEngine.Cosmos.CelestialBody nearest = null;
            float bestAltitude = 2000f;
            foreach (var kv in registry.SceneBodies)
            {
                if (kv.Key == null || kv.Key.settings == null || kv.Value == null) continue;
                float altitude = Vector3.Distance(scenePos, kv.Value.transform.position) - kv.Value.SurfaceRadius;
                if (altitude < bestAltitude) { bestAltitude = altitude; nearest = kv.Value; }
            }
            if (nearest == null) return;
            if (origin.FrameBody == nearest && bootstrap.CurrentFrameBody == nearest) return;

            origin.SetFrame(nearest);
            bootstrap.ForceStreamingBody(nearest);
            Debug.LogWarning($"[WorldState] The loaded frame did not match the restored player position; " +
                             $"re-targeted streaming to '{nearest.DisplayName}' ({bestAltitude:0} m above its surface) " +
                             "so the ground is streamed under the player.");
        }

        /// <summary>True when the cosmic fields describe a real place and not a never-written record.</summary>
        private static bool HasUsableCosmicPosition(SavedPlayer player)
        {
            if (player == null) return false;
            if (!IsFinite((float)player.cosmicPosX) || !IsFinite((float)player.cosmicPosY)
                || !IsFinite((float)player.cosmicPosZ)) return false;
            return Mathf.Abs((float)player.cosmicPosX)
                 + Mathf.Abs((float)player.cosmicPosY)
                 + Mathf.Abs((float)player.cosmicPosZ) > 0.001f;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static bool IsFiniteVector(Vector3 pos)
        {
            return IsFinite(pos.x) && IsFinite(pos.y) && IsFinite(pos.z);
        }

        private static bool IsFiniteQuaternion(Quaternion q)
        {
            return IsFinite(q.x) && IsFinite(q.y) && IsFinite(q.z) && IsFinite(q.w);
        }

        /// <summary>
        /// Re-applies a saved switch setting after the whole rail network has restored.
        /// A switch clamps its selection against its live link list, and that list is still
        /// being built while neighbouring track is instantiated, so applying immediately
        /// would clamp against a partial list and silently change the player's routing.
        /// </summary>
        /// <summary>
        /// Re-latches a rail bogie once the track exists.
        ///
        /// The bogie deliberately stores no track reference - the graph is rebuilt from
        /// placed blocks - so it finds its cell again from its restored world position.
        /// Running this in the same frame as the load would search an empty network.
        /// </summary>
        private System.Collections.IEnumerator RestoreRailBogieNextFrame(
            GridEntity grid, bool powered, bool reversed)
        {
            yield return null;
            if (grid == null) yield break;

            var bogie = grid.GetComponent<VoxelEngine.GridSystem.GridRailBogie>();
            if (bogie == null) yield break;

            bogie.RestoreState(powered, reversed);
        }

        private System.Collections.IEnumerator ApplySwitchNextFrame(
            VoxelEngine.Building.RailTrack track, int selection, bool pointsSetByPlayer)
        {
            yield return null;
            if (track == null) yield break;
            track.RebuildLinks(true);
            track.RestoreSwitchSelection(selection, pointsSetByPlayer);
        }

        // ============================================================
        //   17.26.0-dev - THE WORLD-OBJECT RESTORE, AS ONE GUARDED UNIT
        // ============================================================
        //
        // Every structure a player built lives in this sequence. It used to run as one
        // straight line inside LoadAll, which meant a single throwing record took the
        // REST of the world with it: the base, then the ships, then the player - all
        // gone from a session that otherwise looked fine, while the file still held
        // every record. Each step is now guarded on its own, so one bad record can cost
        // its own step and nothing else, and every failure is named in the console.
        //
        // It is also a single entry point on purpose: the deferred path (the orbital
        // clock has not settled yet) runs THIS method, so a world restored late is
        // restored by exactly the same code in exactly the same order.

        /// <summary>True when the file holds anything that lives in the world as an
        /// object - i.e. anything whose pose is body-relative and therefore needs the
        /// orbital clock to be applied before it can be resolved.</summary>
        private static bool HasWorldObjectRecords(SaveData save)
        {
            if (save == null) return false;
            return (save.placedBlocks != null && save.placedBlocks.Count > 0)
                || (save.placedTiered != null && save.placedTiered.Count > 0)
                || (save.grids != null && save.grids.Count > 0)
                || (save.quarries != null && save.quarries.Count > 0)
                || (save.refuelPads != null && save.refuelPads.Count > 0)
                || (save.lootBags != null && save.lootBags.Count > 0)
                || (save.dronePorts != null && save.dronePorts.Count > 0)
                || !save.localPlayerAbsent;
        }

        private static string DescribeWorldObjectRecords(SaveData save)
        {
            if (save == null) return "the world";
            int blocks = save.placedBlocks != null ? save.placedBlocks.Count : 0;
            int tiered = save.placedTiered != null ? save.placedTiered.Count : 0;
            int grids = save.grids != null ? save.grids.Count : 0;
            return $"{tiered} tiered piece(s), {blocks} placed block(s) and {grids} movable grid(s)";
        }

        /// <summary>Wait for the orbital clock, then run the ordinary restore sequence.
        /// Bounded: a cosmos that never becomes ready must not hold a world hostage, so
        /// the sequence runs anyway once the window closes (and says so).</summary>
        private System.Collections.IEnumerator RestoreWorldObjectsWhenClockSettles(SaveData save, string path)
        {
            float deadline = Time.unscaledTime + 30f;
            while (!CosmicClockSettled && Time.unscaledTime < deadline)
                yield return null;
            // One extra frame: a clock applied this frame needs a frame to place bodies.
            yield return null;

            if (!CosmicClockSettled)
                Debug.LogWarning("[WorldState] The orbital clock never settled; restoring the world objects " +
                                 "against the current universe. Records that cannot be resolved stay carried " +
                                 "in every save until they can be.");

            RestoreWorldObjects(save, path);
        }

        /// <summary>The one restore sequence for everything that lives in the world.
        /// <paramref name="path"/> is only used for the log line.</summary>
        private void RestoreWorldObjects(SaveData save, string path = null)
        {
            if (save == null) return;
            VoxelEngine.Maritime.ManifoldBundles.BeginRestore();
            VoxelEngine.Maritime.GridCustomEngine.BeginRestore();
            try
            {
            _lastRestoredSave = save;
            int anchoredGrids = 0;
            int failures = 0;

            void Step(string label, System.Action action)
            {
                try { action(); }
                catch (System.Exception e)
                {
                    failures++;
                    Debug.LogError($"[WorldState] Restore step '{label}' failed and was skipped - every other " +
                                   $"step still ran. Nothing was deleted: the records stay in the file. {e}");
                }
            }

            Step("tiered construction", () => RestorePlacedTiered(save));
            Step("placed blocks", () => RestorePlacedBlocks(save));
            // 14.65.2 - grids BEFORE the player: a save written on a ship deck can
            // then prove its raw coordinate against the restored hull (deck rescue)
            // instead of being vetoed by a body comparison at the wrong phase.
            Step("movable grids", () => { anchoredGrids = RestoreGrids(save); });
            Step("player", () => { if (!save.localPlayerAbsent) RestorePlayer(save); });
            Step("quarries", () => RestoreQuarries(save));
            Step("refuel pads", () => RestoreRefuelPads(save));
            Step("drone ports", () => RestoreDronePorts(save));
            Step("loot bags", () => RestoreLootBags(save));
            Step("deep-ore taps", () => RestoreDeepOre(save));
            // Always load, even from an empty list: a stale ledger from a previous
            // world would otherwise hand this one free late-game research.
            Step("boss relics", () => VoxelEngine.Combat.BossRelicLedger.LoadFrom(save.bossRelics));
            Step("station rooms", () => RestoreStationRooms(save));
            Step("cargo flights", () => RestoreCargoFlights(save));

            Debug.Log($"[WorldState] Loaded {save.placedTiered.Count} tiered + {save.placedBlocks.Count} blocks + " +
                      $"{save.grids.Count} movable grids ({anchoredGrids} of them from a body anchor)" +
                      (string.IsNullOrEmpty(path) ? "" : $" from {path}") +
                      (failures > 0 ? $" - {failures} restore step(s) FAILED, see the errors above. Nothing was " +
                                      "deleted: those records stay in the file." : "."));

            }
            finally
            {
                // Always close both scopes, including when a restore step throws outside
                // Step's per-record protection. Refresh is deliberately after the finally:
                // it must never run while another restore scope is still suspended.
                VoxelEngine.Maritime.ManifoldBundles.EndRestore();
                VoxelEngine.Maritime.GridCustomEngine.EndRestore();
            }

            // 21.7.5 - orphan prune first, so the refresh below sees only ports a live
            // pipe actually claims (see PruneOrphanedVariablePorts).
            PruneOrphanedVariablePorts();

            // 21.7.2 - ONE post-restore plumbing pass, strictly after every step above has
            // spawned and restored its blocks, tanks, engines, fittings and pipes (movable
            // grids included - they restore after placed blocks). Each block restored in its
            // own turn, so a host that asked for its lines before its engine's fuel port had
            // been re-materialised drew nothing and was never asked again. Restating every host
            // here is what makes a reloaded engine show the harness and a reloaded tank show
            // its wall plates exactly as they looked before the save. Engine caches are
            // refreshed first: OnEnable/OnPlaced ran before saved ports and pipe shapes arrived.
            VoxelEngine.Maritime.GridCustomEngine.RefreshRestoredPlumbing();
            VoxelEngine.Maritime.ManifoldBundles.RebuildAll();

            // 17.17.1-dev: anything the first pass could not resolve gets a second chance
            // once the rest of the scene (player, registries, item assets) has finished
            // loading - see RetryUnrestoredRestores. It lives here, rather than in
            // LoadAll, so the deferred path (17.26.0-dev) keeps the same safety net: it
            // reaches this method minutes after LoadAll returned.
            if (_unrestoredPlaced.Count > 0 || _unrestoredTiered.Count > 0)
            {
                Debug.LogWarning($"[WorldState] {_unrestoredPlaced.Count + _unrestoredTiered.Count} saved record(s) unresolved on the first pass; retrying while their assets load.");
                StartCoroutine(RetryUnrestoredRestores());
            }

            // 17.26.0-dev: anything restored while the cosmos was still building gets a
            // second chance once it settles - exactly what grids have had since 14.65.2.
            if (_placedPoseCorrectionQueue.Count > 0 || _tieredPoseCorrectionQueue.Count > 0)
                StartCoroutine(CorrectRestoredStructurePoses());
        }

        /// <summary>
        /// 17.26.0-dev - second chance for static blocks and tiered pieces, mirroring
        /// what grids have had since 14.65.2. If the cosmos finished building after the
        /// structures were restored, their body anchors resolved against the wrong
        /// universe; once it settles, every queued record is re-resolved and a piece
        /// sitting far from its true pose is re-parked - with its containers, ports and
        /// machines riding the transform, because it is the same object.
        /// </summary>
        private System.Collections.IEnumerator CorrectRestoredStructurePoses()
        {
            float deadline = Time.unscaledTime + 25f;
            while (Time.unscaledTime < deadline)
            {
                var reg = VoxelEngine.Cosmos.CosmicRegistry.Instance;
                if (reg != null && reg.IsReady && CosmicClockSettled) break;
                yield return null;
            }
            yield return null;   // let a freshly applied clock place its bodies

            int moved = 0;
            foreach (var pair in _placedPoseCorrectionQueue)
            {
                var block = pair.Key;
                var record = pair.Value;
                if (block == null || record == null) continue;
                try
                {
                    Vector3 pos = ResolvePlacedBlockPosition(record, out bool fromAnchor);
                    if (!fromAnchor) continue;
                    Vector3 delta = pos - block.transform.position;
                    if (delta.sqrMagnitude <= 4f) continue;   // close enough - leave it alone
                    Debug.LogWarning($"[WorldState] Re-parked placed block '{record.itemId}' {delta.magnitude:0} m onto " +
                                     "its settled anchor pose (the cosmos finished loading after the block restored).");
                    block.transform.position = pos;
                    if (record.rot.w != 0f || record.rot.x != 0f || record.rot.y != 0f || record.rot.z != 0f)
                        block.transform.rotation = record.rot;
                    VoxelEngine.Power.PowerCable.RefreshNearbyCables(block.transform.position, 6f);
                    VoxelEngine.Networks.DataCable.RefreshNearbyDataCables(block.transform.position, 6f);
                    moved++;
                }
                catch (System.Exception e)
                {
                    Debug.LogError("[WorldState] Placed-block pose correction failed: " + e);
                }
            }
            _placedPoseCorrectionQueue.Clear();

            foreach (var pair in _tieredPoseCorrectionQueue)
            {
                var piece = pair.Key;
                var record = pair.Value;
                if (piece == null || record == null) continue;
                try
                {
                    if (!TryResolveTieredPiecePosition(record, out Vector3 pos)) continue;
                    Vector3 delta = pos - piece.transform.position;
                    if (delta.sqrMagnitude <= 4f) continue;
                    Debug.LogWarning($"[WorldState] Re-parked tiered piece '{record.family}' {delta.magnitude:0} m onto " +
                                     "its settled anchor pose (the cosmos finished loading after the piece restored).");
                    piece.transform.position = pos;
                    if (record.rot.w != 0f || record.rot.x != 0f || record.rot.y != 0f || record.rot.z != 0f)
                        piece.transform.rotation = record.rot;
                    moved++;
                }
                catch (System.Exception e)
                {
                    Debug.LogError("[WorldState] Tiered-piece pose correction failed: " + e);
                }
            }
            _tieredPoseCorrectionQueue.Clear();

            if (moved > 0)
            {
                Debug.Log($"[WorldState] Pose correction re-parked {moved} structure(s) onto their settled anchors.");
                // Quarries match their block by proximity on restore, so a machine that
                // only just moved onto its true pose gets its saved state re-applied.
                if (_lastRestoredSave != null) RestoreQuarries(_lastRestoredSave);
            }
        }

        private void RestorePlacedBlocks(SaveData save)
        {
            int restored = 0;
            int anchored = 0;
            _unrestoredPlaced.Clear();
            // 17.26.0-dev: a block is only queued for the pose pass when the universe it
            // was resolved against may not be the saved one.
            var poseReg = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            bool cosmosSettledNow = poseReg != null && poseReg.IsReady && CosmicClockSettled;
            foreach (var sb in save.placedBlocks)
            {
                if (sb == null) continue;
                if (!_blockById.TryGetValue(sb.itemId, out var blockItem) || blockItem.placedPrefab == null)
                {
                    // 14.65.1 — this used to be a SILENT drop, and the record was
                    // then missing from the next save: a block gone without a word.
                    Debug.LogError($"[WorldState] Placed block '{sb.itemId}' has no item/prefab in this build — record carried forward unchanged.");
                    _unrestoredPlaced.Add(sb);
                    continue;
                }
                Quaternion finalRot = (sb.rot.w != 0f || sb.rot.x != 0f || sb.rot.y != 0f || sb.rot.z != 0f) ? sb.rot : Quaternion.Euler(0, sb.rotY, 0);
                Vector3 spawnPos = ResolvePlacedBlockPosition(sb, out bool fromAnchor);
                if (fromAnchor) anchored++;
                var go = Instantiate(blockItem.placedPrefab, spawnPos, finalRot);
                go.name = blockItem.displayName + " (restored)";
                if (go.GetComponentInChildren<Collider>() == null) go.AddComponent<BoxCollider>();
                var restoredCryobed = go.GetComponentInChildren<VoxelEngine.Building.Cryobed>(true);
                if (restoredCryobed != null)
                {
                    if (!string.IsNullOrEmpty(sb.customName)) restoredCryobed.displayName = sb.customName;
                    restoredCryobed.claimedByLocalPlayer = sb.cryobedClaimed;
                }
                var pb = go.GetComponent<PlacedBlock>();
                if (pb == null) pb = go.AddComponent<PlacedBlock>();
                pb.Item = blockItem; pb.Hp = sb.hp;
                pb.ownerId = sb.ownerId ?? "";
                pb.accessMode = sb.hasAccessMode
                    ? (int)VoxelEngine.Networking.SharedOwnership.ClampMode(sb.accessMode)
                    : (int)VoxelEngine.Networking.AccessShareMode.Team;
                if (!cosmosSettledNow && sb.hasBodyAnchor)
                    _placedPoseCorrectionQueue.Add(
                        new KeyValuePair<PlacedBlock, SavedPlacedBlock>(pb, sb));
                // A battered base still looks battered after a reload (9.30.0).
                VoxelEngine.Thermal.BlockDamageVisual.ReportDamage(pb, pb.Damage01);
                var conveyor = go.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true);
                if (conveyor != null && sb.hasExplicitConveyorShape
                    && System.Enum.IsDefined(typeof(VoxelEngine.Simulation.ConveyorShape), sb.conveyorShape))
                {
                    conveyor.SetBuildShape((VoxelEngine.Simulation.ConveyorShape)sb.conveyorShape);
                }
                // Power cable shape (14.34.0): restore the chosen variant and
                // length, then rebuild - the prefab instantiated as a straight
                // piece and already drew itself that way in OnEnable.
                var restoredCable = go.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true);
                if (restoredCable != null && sb.hasCableShape
                    && System.Enum.IsDefined(typeof(VoxelEngine.Power.EnergyPipeVariant), sb.cableVariant))
                {
                    restoredCable.variant = (VoxelEngine.Power.EnergyPipeVariant)sb.cableVariant;
                    restoredCable.straightLength = Mathf.Clamp(sb.cableLength, 1, 5);
                    restoredCable.RebuildVisuals();
                    VoxelEngine.Power.PowerCable.RefreshNearbyCables(go.transform.position, 6f);
                }
                // Data pipe shape (14.41.0): twin of the capture above. Legacy
                // cube pipes (no flag) reload as the straight 1 m trunk.
                var restoredDataPipe = go.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true);
                if (restoredDataPipe != null && sb.hasCableShape
                    && System.Enum.IsDefined(typeof(VoxelEngine.Power.EnergyPipeVariant), sb.cableVariant))
                {
                    restoredDataPipe.variant = (VoxelEngine.Power.EnergyPipeVariant)sb.cableVariant;
                    restoredDataPipe.straightLength = Mathf.Clamp(sb.cableLength, 1, 5);
                    restoredDataPipe.RebuildVisuals();
                    VoxelEngine.Networks.DataCable.RefreshNearbyDataCables(go.transform.position, 6f);
                }
                // Liquid / gas pipe shape (21.2.0): the twin of the capture above. A block
                // with no flag reloads as the prefab's own straight 1 m default, and the
                // length is clamped rather than trusted so a stale or absent entry cannot
                // ask for a 0 m or 9 m run.
                var restoredWaterPipe = go.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
                if (restoredWaterPipe != null)
                {
                    if (sb.hasPipeShape
                        && System.Enum.IsDefined(typeof(VoxelEngine.Fluids.LiquidPipeVariant), sb.pipeVariant))
                        restoredWaterPipe.ApplyShape((VoxelEngine.Fluids.LiquidPipeVariant)sb.pipeVariant,
                            Mathf.Clamp(sb.pipeLength, 1, 5));
                    else
                        restoredWaterPipe.RebuildVisuals();
                }
                else
                {
                    var restoredGasPipe = go.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true);
                    if (restoredGasPipe != null)
                    {
                        if (sb.hasPipeShape
                            && System.Enum.IsDefined(typeof(VoxelEngine.Fluids.LiquidPipeVariant), sb.pipeVariant))
                            restoredGasPipe.ApplyShape((VoxelEngine.Fluids.LiquidPipeVariant)sb.pipeVariant,
                                Mathf.Clamp(sb.pipeLength, 1, 5));
                        else
                            restoredGasPipe.RebuildVisuals();
                    }
                }
                // Team banner (14.37.0): the team was captured at placement;
                // restoring is an explicit assignment, never a local guess.
                var restoredBanner = go.GetComponentInChildren<VoxelEngine.Combat.BannerDisplay>(true);
                if (restoredBanner != null && sb.hasBannerState)
                    restoredBanner.SetTeam(sb.bannerTeamId ?? "");
                // Bed ownership (14.38.0): ALWAYS explicit on restore. A legacy
                // save has no bed state - that is an explicit "unowned", or the
                // restoring machine's Awake guess would claim every old bed for
                // whoever happens to load the world.
                var restoredBed = go.GetComponentInChildren<VoxelEngine.Building.Bed>(true);
                if (restoredBed != null)
                    restoredBed.SetOwner(sb.hasBedState ? (sb.bedOwnerId ?? "") : "");
                var windPart = go.GetComponent<VoxelEngine.Power.Wind.WindTurbinePart>();
                if (windPart != null && sb.windCondition > 0f)
                    windPart.condition = Mathf.Clamp(sb.windCondition, 0f, 100f);
                if (blockItem.placedMaterial != null || blockItem.texture != null)
                {
                    var tex = go.AddComponent<BlockTexturizer>();
                    tex.overrideMaterial = blockItem.placedMaterial;
                    tex.overrideTexture  = blockItem.texture;
                }
                if (sb.container != null) RestoreContainer(go, sb.container);
                RestoreFactoryRuntime(go, sb);
                // Roads re-form their runs from adjacency as they come back, so the wear has to be
                // applied AFTER the cell exists: raising, never lowering, which is what lets the
                // last cell of a strip to restore set the condition for all of them.
                // Additive label: missing fields in legacy saves restore as unnamed.
                go.GetComponentInChildren<VoxelEngine.Building.AsphaltRoad>(true)
                    ?.SetNetworkName(sb.roadNetworkName);
                var restoredPad = go.GetComponentInChildren<VoxelEngine.Transport.CargoLaunchPad>(true);
                if (restoredPad != null && sb.hasCargoPad)
                {
                    if (!string.IsNullOrEmpty(sb.cargoPadName)) restoredPad.PadName = sb.cargoPadName;
                    if (System.Enum.IsDefined(typeof(VoxelEngine.Transport.PadRole), sb.cargoPadRole))
                        restoredPad.Role = (VoxelEngine.Transport.PadRole)sb.cargoPadRole;
                    restoredPad.destinationPad = sb.cargoPadDestination ?? "";
                    if (System.Enum.IsDefined(typeof(VoxelEngine.Transport.CargoPadHandoffMode), sb.cargoPadHandoff))
                        restoredPad.handoffMode = (VoxelEngine.Transport.CargoPadHandoffMode)sb.cargoPadHandoff;
                    // The recorded body matters most: a pad is restored while the player
                    // may be standing on a completely different world, so it must never
                    // re-sample the active body on load.
                    restoredPad.SetBodyName(sb.cargoPadBody);
                }

                var restoredStation = go.GetComponentInChildren<VoxelEngine.Building.RailStation>(true);
                if (restoredStation != null && sb.hasRailStation)
                {
                    if (!string.IsNullOrEmpty(sb.railStationName)) restoredStation.StationName = sb.railStationName;
                    if (System.Enum.IsDefined(typeof(VoxelEngine.Building.StationRole), sb.railStationRole))
                        restoredStation.role = (VoxelEngine.Building.StationRole)sb.railStationRole;
                }
                var restoredTower = go.GetComponentInChildren<VoxelEngine.Building.WaterTower>(true);
                if (restoredTower != null && sb.hasWaterTowerState)
                    restoredTower.stored = Mathf.Clamp(sb.waterTowerStored, 0f, restoredTower.capacity);

                var restoredDisplay = go.GetComponentInChildren<VoxelEngine.Building.RailDisplayScreen>(true);
                if (restoredDisplay != null && sb.hasDisplayState)
                {
                    restoredDisplay.Configure(
                        (VoxelEngine.Building.ScreenKind)sb.displayKind,
                        (VoxelEngine.Building.ScreenSource)sb.displaySource,
                        sb.displayCustomText);
                }

                var restoredPortal = go.GetComponentInChildren<VoxelEngine.Building.PortalControllerBlock>(true);
                if (restoredPortal != null && sb.hasPortalState)
                    restoredPortal.RestorePersistentState(
                        sb.portalName, sb.portalCode, sb.portalCharge01, sb.portalCooldown01,
                        sb.portalEndpointId, sb.portalEndpointLabel, sb.portalDestinationId);

                var restoredSwitch = go.GetComponentInChildren<VoxelEngine.Building.RailTrack>(true);
                if (restoredSwitch != null && sb.hasRailSwitch)
                {
                    // Deferred: the switch's link list is built by its own OnEnable against
                    // track that may not be restored yet, so the selection is clamped to a
                    // list that is still filling. Re-applying next frame lands it correctly.
                    var target = restoredSwitch;
                    int selection = sb.railSwitchSelection;
                    StartCoroutine(ApplySwitchNextFrame(target, selection, sb.railPointsSetByPlayer));
                }

                if (sb.hasRoadWear)
                {
                    var restoredRoad = go.GetComponentInChildren<VoxelEngine.Building.AsphaltRoad>(true);
                    restoredRoad?.ApplySavedWear(sb.roadWear);
                }
                if (sb.hasBridgeSpan)
                {
                    var restoredDeck = go.GetComponentInChildren<VoxelEngine.Building.AsphaltRoad>(true);
                    if (restoredDeck != null
                        && restoredDeck.surfaceKind == VoxelEngine.Building.RoadSurfaceKind.Bridge)
                    {
                        // The leaf meshes are surfaced from the deck block's own material, so a
                        // reloaded drawbridge swings the same plate it was built from rather than
                        // an untextured quad.
                        Material restoredDeckMat = null;
                        if (blockItem != null && blockItem.placedPrefab != null)
                        {
                            var deckRenderer = blockItem.placedPrefab
                                .GetComponentInChildren<MeshRenderer>(true);
                            if (deckRenderer != null) restoredDeckMat = deckRenderer.sharedMaterial;
                        }
                        VoxelEngine.Building.BridgeSpan.RestoreCell(
                            restoredDeck,
                            (VoxelEngine.Building.BridgeStructure)sb.bridgeStructure,
                            sb.bridgeOpen, restoredDeckMat);
                        restoredDeck.Span?.RestoreControl(sb.bridgeManualControl, sb.hasBridgeCommand,
                            sb.bridgeWantsOpen, sb.bridgeAutoOwned);
                    }
                }
                if (sb.paintFinish != 0)
                {
                    var paint = go.GetComponent<VoxelEngine.Building.BlockPaint>() ?? go.AddComponent<VoxelEngine.Building.BlockPaint>();
                    paint.Finish = (VoxelEngine.Building.PaintFinishId)sb.paintFinish;
                }
                var gst = go.GetComponentInChildren<VoxelEngine.Gas.GasTank>();
                if (gst != null)
                {
                    gst.EnsureContainers();
                    gst.selectedGasType = (VoxelEngine.Gas.GasType)sb.gasSelectedType;
                    gst.storedGasType = (VoxelEngine.Gas.GasType)sb.gasType;
                    gst.storedAmount = Mathf.Max(0f, sb.gasStoredAmount);
                    if (gst.storedAmount <= 0f && gst.selectedGasType != VoxelEngine.Gas.GasType.None)
                        gst.storedGasType = gst.selectedGasType;
                }
                if (sb.hasBatteryCharge)
                {
                    var worldBattery = go.GetComponentInChildren<VoxelEngine.Power.PowerBattery>();
                    if (worldBattery != null)
                        worldBattery.charge = Mathf.Clamp(sb.batteryCharge, 0f, Mathf.Max(1f, worldBattery.capacityWattHours));
                }
                restored++;
            }

            if (restored > 0)
            {
                Debug.Log($"[WorldState] Restored {restored} placed block(s) — {anchored} from a body anchor, " +
                          $"{restored - anchored} at their saved scene coordinate" +
                          (anchored == restored ? "." : " (a scene coordinate is only valid in the frame it was written in)."));

                // 21.7.2 - the manifold rebuild now runs once, after the WHOLE restore in
                // RestoreWorldObjects, because movable grids restore in a LATER step than
                // placed blocks. A hull host (tank/engine bundle) built during the grid pass
                // never got restated by a pass that already ran here, which is why a reloaded
                // ship lost its harness and wall plates. See the single RebuildAll at the end
                // of RestoreWorldObjects; the retry path re-states after it restores records.
            }
        }

        /// <summary>
        /// Where a saved placed block belongs in THIS scene. The body anchor wins: it is the
        /// position taken relative to the body the block was standing on, so it survives the
        /// body moving, the origin rebasing and a frame switch. Without an anchor (legacy
        /// saves, or a block that was floating in deep space) the saved scene coordinate is
        /// used unchanged.
        /// </summary>
        /// <summary>17.26.0-dev: where a saved tiered piece belongs in THIS scene. The
        /// body anchor is the frame-independent answer and is preferred whenever the
        /// record has one; a legacy record falls back to its raw scene coordinate, and
        /// the caller is told which it got.</summary>
        private static bool TryResolveTieredPiecePosition(SavedPlacedTiered piece, out Vector3 position)
        {
            position = default;
            if (piece == null) return false;
            if (piece.hasBodyAnchor && !string.IsNullOrEmpty(piece.anchorBody))
            {
                var body = FindSceneBodyByName(piece.anchorBody);
                if (body != null)
                {
                    Vector3 anchored = body.transform.TransformPoint(
                        new Vector3(piece.anchorLocalX, piece.anchorLocalY, piece.anchorLocalZ));
                    if (IsFiniteVector(anchored)) { position = anchored; return true; }
                }
                else
                {
                    Debug.LogWarning($"[WorldState] Tiered piece '{piece.family}' was anchored to '{piece.anchorBody}', " +
                                     "which is not in this scene; restoring it at its saved scene coordinate instead.");
                }
            }
            if (IsFiniteVector(piece.pos)) { position = piece.pos; return true; }
            return false;
        }

        private static Vector3 ResolvePlacedBlockPosition(SavedPlacedBlock block, out bool fromAnchor)
        {
            fromAnchor = false;
            if (block.hasBodyAnchor && !string.IsNullOrEmpty(block.anchorBody))
            {
                var body = FindSceneBodyByName(block.anchorBody);
                if (body != null)
                {
                    Vector3 anchored = body.transform.TransformPoint(
                        new Vector3(block.anchorLocalX, block.anchorLocalY, block.anchorLocalZ));
                    if (IsFiniteVector(anchored)) { fromAnchor = true; return anchored; }
                }
                else
                {
                    Debug.LogWarning($"[WorldState] Placed block '{block.itemId}' was anchored to '{block.anchorBody}', " +
                                     "which is not in this scene; restoring it at its saved scene coordinate instead.");
                }
            }
            return IsFiniteVector(block.pos) ? block.pos : Vector3.zero;
        }

        /// <summary>
        /// Where a saved movable grid belongs in THIS scene, and which way it faced. The body
        /// anchor wins for the same reason it wins for a placed block: it is the pose taken
        /// relative to the body the hull was standing on or orbiting, so it survives the body
        /// moving, the origin rebasing and a reference-frame switch. Without an anchor (legacy
        /// saves, or a hull drifting in deep space) the saved scene pose is used unchanged, so
        /// nothing this round changes how an older save loads.
        /// </summary>
        private static void ResolveSavedGridPose(SavedGrid g, out Vector3 position, out Quaternion rotation, out bool fromAnchor)
        {
            position = IsFiniteVector(g.pos) ? g.pos : Vector3.zero;
            rotation = IsFiniteQuaternion(g.rot) ? g.rot.normalized : Quaternion.identity;
            fromAnchor = false;

            if (g.hasCosmic)
            {
                var origin = VoxelEngine.Cosmos.SpaceOrigin.Instance;
                if (origin != null)
                {
                    Vector3 fromCosmic = origin.GetScenePos(new double3(g.cosmicX, g.cosmicY, g.cosmicZ));
                    if (IsFiniteVector(fromCosmic)) position = fromCosmic;
                }
            }

            if (!g.hasBodyAnchor || string.IsNullOrEmpty(g.anchorBody)) return;

            var body = FindSceneBodyByName(g.anchorBody);
            if (body == null)
            {
                Debug.LogWarning($"[WorldState] A movable grid was anchored to '{g.anchorBody}', which is not in this scene; " +
                                 "restoring it at its saved scene coordinate instead.");
                return;
            }

            Vector3 anchored = body.transform.TransformPoint(new Vector3(g.anchorLocalX, g.anchorLocalY, g.anchorLocalZ));
            Quaternion anchoredRot = body.transform.rotation
                * new Quaternion(g.anchorRotX, g.anchorRotY, g.anchorRotZ, g.anchorRotW);
            // The stored local rotation is normalized on its way back out, and a rotation too
            // short to be one is refused rather than trusted: an invalid quaternion handed to a
            // Rigidbody poisons every physics step that follows it.
            float rotLengthSqr = anchoredRot.x * anchoredRot.x + anchoredRot.y * anchoredRot.y
                               + anchoredRot.z * anchoredRot.z + anchoredRot.w * anchoredRot.w;
            if (IsFiniteVector(anchored) && IsFinite(rotLengthSqr) && rotLengthSqr > 0.0001f)
            {
                position = anchored;
                rotation = anchoredRot.normalized;
                fromAnchor = true;
                return;
            }

            Debug.LogWarning($"[WorldState] A movable grid's body anchor on '{g.anchorBody}' resolved to an invalid pose; " +
                             "restoring it at its saved scene coordinate instead.");
        }

        /// <summary>
        /// The body a scene object is standing on: the body whose surface is nearest to it,
        /// within half that body's radius so a base on the ground, a platform in the air and
        /// a ship on a pad all anchor while something parked in deep space does not.
        /// </summary>
        private static VoxelEngine.Cosmos.CelestialBody FindAnchoringBody(Vector3 scenePos)
        {
            if (!IsFiniteVector(scenePos)) return null;
            var registry = VoxelEngine.Cosmos.CosmicRegistry.Instance;
            VoxelEngine.Cosmos.CelestialBody best = null;
            float bestGap = float.MaxValue;
            if (registry != null && registry.SceneBodies != null)
            {
                foreach (var kv in registry.SceneBodies)
                {
                    if (kv.Key == null || kv.Key.settings == null || kv.Value == null) continue;
                    float gap = Mathf.Abs(Vector3.Distance(scenePos, kv.Value.transform.position) - kv.Value.SurfaceRadius);
                    if (gap < bestGap) { bestGap = gap; best = kv.Value; }
                }
            }
            if (best == null)
            {
                var active = VoxelEngine.Cosmos.GravityProvider.ActiveBody;
                if (active != null && active.settings != null)
                {
                    best = active;
                    bestGap = Mathf.Abs(Vector3.Distance(scenePos, active.transform.position) - active.SurfaceRadius);
                }
            }
            if (best == null) return null;
            return bestGap <= best.SurfaceRadius * 0.5f ? best : null;
        }

        /// <summary>
        /// Record the grid's pose relative to the body it is standing on or orbiting, so a hull
        /// reloads at the place it was left rather than at a scene coordinate that only meant
        /// anything in the frame the save was written in. The body must also be the frame the
        /// scene is running in, or the local pose would be measured from a body that is not
        /// where the scene's coordinates are — in that case the grid saves unanchored and
        /// restores from its scene coordinate exactly as it did before this round.
        /// </summary>
        private static void CaptureGridBodyAnchor(GridEntity grid, SavedGrid entry)
        {
            if (grid == null || entry == null) return;

            if (!IsFiniteVector(entry.pos) || !IsFiniteQuaternion(entry.rot))
            {
                Debug.LogWarning("[WorldState] A movable grid's saved pose was not finite, so no body anchor was " +
                                 "written for it; the grid will restore from its saved scene coordinate instead.");
                return;
            }

            var origin = VoxelEngine.Cosmos.SpaceOrigin.Instance;
            var frameBody = origin != null ? origin.FrameBody : null;
            if (frameBody == null || frameBody.settings == null || string.IsNullOrEmpty(frameBody.settings.bodyName)) return;

            var anchor = FindAnchoringBody(entry.pos);
            if (anchor == null || anchor != frameBody || anchor.settings == null) return;

            Vector3 localPos = anchor.transform.InverseTransformPoint(entry.pos);
            if (!IsFiniteVector(localPos))
            {
                Debug.LogWarning($"[WorldState] A movable grid's body-local position on '{anchor.settings.bodyName}' " +
                                 "was not finite; the grid was saved at its scene coordinate instead.");
                return;
            }

            Quaternion localRot = Quaternion.Inverse(anchor.transform.rotation) * entry.rot;
            if (!IsFiniteQuaternion(localRot)) localRot = Quaternion.identity;
            localRot.Normalize();

            entry.hasBodyAnchor = true;
            entry.anchorBody    = anchor.settings.bodyName;
            entry.anchorLocalX  = localPos.x;
            entry.anchorLocalY  = localPos.y;
            entry.anchorLocalZ  = localPos.z;
            entry.anchorRotX    = localRot.x;
            entry.anchorRotY    = localRot.y;
            entry.anchorRotZ    = localRot.z;
            entry.anchorRotW    = localRot.w;
        }

        private void RestoreFactoryRuntime(GameObject go, SavedPlacedBlock saved)
        {
            // Liquid / gas pipe shape (21.2.0): the grid-mounted twin of the static
            // restore. A pipe bolted to a hull frame is the same shaped block as one on
            // the ground, and a grid block's payload rides this seam, so this is where a
            // grid pipe gets its fitting and length back.
            if (saved.hasPipeShape)
            {
                var gridWaterPipe = go.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
                if (gridWaterPipe != null)
                {
                    if (System.Enum.IsDefined(typeof(VoxelEngine.Fluids.LiquidPipeVariant), saved.pipeVariant))
                        gridWaterPipe.ApplyShape((VoxelEngine.Fluids.LiquidPipeVariant)saved.pipeVariant,
                            Mathf.Clamp(saved.pipeLength, 1, 5));
                    else
                        gridWaterPipe.RebuildVisuals();
                }
                else
                {
                    var gridGasPipe = go.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true);
                    if (gridGasPipe != null)
                    {
                        if (System.Enum.IsDefined(typeof(VoxelEngine.Fluids.LiquidPipeVariant), saved.pipeVariant))
                            gridGasPipe.ApplyShape((VoxelEngine.Fluids.LiquidPipeVariant)saved.pipeVariant,
                                Mathf.Clamp(saved.pipeLength, 1, 5));
                        else
                            gridGasPipe.RebuildVisuals();
                    }
                }
            }

            if (saved.hasBeaconState)
            {
                var beaconSource = go.GetComponentInChildren<VoxelEngine.GridSystem.IBeaconSource>(true);
                if (beaconSource != null)
                {
                    beaconSource.RestoreBeaconIdentity(saved.beaconId, saved.beaconOwner,
                        saved.beaconName, saved.beaconShare, saved.beaconRange);
                    // Colour is gated behind its own flag: a 14.30.0 payload
                    // deserializes the RGB fields as 0,0,0 and must not paint
                    // every legacy beacon black.
                    if (saved.hasBeaconColor)
                        beaconSource.BeaconTint = new Color(saved.beaconColorR, saved.beaconColorG, saved.beaconColorB);
                    if (beaconSource is VoxelEngine.GridSystem.StationaryRadarBeacon radarBeacon)
                        radarBeacon.isOn = saved.beaconOn;
                }
            }

            // Security Block (14.39.0): ALWAYS an explicit assignment, never a
            // local guess - same rule as bed ownership. This path also applies
            // MachineSync runtime, which is how a mode change reaches clients.
            if (saved.hasSecurityState)
            {
                var securityGuard = go.GetComponentInChildren<VoxelEngine.Storage.SecurityBlock>(true);
                if (securityGuard != null)
                {
                    securityGuard.SetOwner(saved.securityOwnerId ?? "");
                    securityGuard.SetMode(saved.securityMode);
                    securityGuard.SetWirelessTeamShare(saved.securityWirelessShare);
                }
            }

            // Storage network priority (14.40.0) - twin of the capture above.
            if (saved.hasStoragePriority)
            {
                var priorityNas = go.GetComponentInChildren<VoxelEngine.Storage.NASBlock>(true);
                if (priorityNas != null) priorityNas.SetPriority(saved.storagePriority);
                var priorityDrawerCtrl = go.GetComponentInChildren<VoxelEngine.Storage.StorageDrawerController>(true);
                if (priorityDrawerCtrl != null) priorityDrawerCtrl.priority = Mathf.Clamp(saved.storagePriority, -99, 999);
                var priorityExternal = go.GetComponentInChildren<VoxelEngine.Storage.ExternalStorageBlock>(true);
                if (priorityExternal != null) priorityExternal.SetPriority(saved.storagePriority);
            }

            // External Storage access mode (14.41.0) - explicit assignment,
            // replicated to clients through the same MachineSync application.
            if (saved.hasExternalStorageMode)
            {
                var modeExternal = go.GetComponentInChildren<VoxelEngine.Storage.ExternalStorageBlock>(true);
                if (modeExternal != null && System.Enum.IsDefined(
                        typeof(VoxelEngine.Storage.ExternalStorageMode), saved.externalStorageMode))
                    modeExternal.SetMode((VoxelEngine.Storage.ExternalStorageMode)saved.externalStorageMode);
            }

            // Auto-craft queue (14.43.0) - twin of the capture above. The
            // restore is tolerant: a corrupt payload empties the queue and
            // never takes the load or a client join down.
            if (saved.hasAutoCraftState)
            {
                var autoCrafter = go.GetComponentInChildren<VoxelEngine.Storage.AutoCrafter>(true);
                if (autoCrafter != null) autoCrafter.RestoreQueueJson(saved.autoCraftJson);
            }

            // Importer/Exporter filter + keep-stocked target (14.44.0) -
            // twins of the capture above, applied to whichever device the
            // block carries.
            if (saved.hasItemFilter)
            {
                var filterImporter = go.GetComponentInChildren<VoxelEngine.Storage.StorageImporter>(true);
                if (filterImporter != null)
                {
                    if (System.Enum.IsDefined(typeof(VoxelEngine.Storage.FilterMode), saved.itemFilterMode))
                        filterImporter.filterMode = (VoxelEngine.Storage.FilterMode)saved.itemFilterMode;
                    filterImporter.filterItemIds = saved.itemFilterIds != null
                        ? new List<string>(saved.itemFilterIds) : new List<string>();
                }
                var filterExporter = go.GetComponentInChildren<VoxelEngine.Storage.StorageExporter>(true);
                if (filterExporter != null)
                {
                    if (System.Enum.IsDefined(typeof(VoxelEngine.Storage.FilterMode), saved.itemFilterMode))
                        filterExporter.filterMode = (VoxelEngine.Storage.FilterMode)saved.itemFilterMode;
                    filterExporter.filterItemIds = saved.itemFilterIds != null
                        ? new List<string>(saved.itemFilterIds) : new List<string>();
                    if (saved.hasExporterStock)
                        filterExporter.stockTarget = Mathf.Clamp(saved.exporterStockTarget, 0, 10000);
                }
            }

            // Runtime-seam twins of the capture above (14.34.0): these are
            // what a client applies when the host's MachineSync converges it.
            if (saved.hasBatteryCharge)
            {
                var worldBattery = go.GetComponentInChildren<VoxelEngine.Power.PowerBattery>(true);
                if (worldBattery != null)
                    worldBattery.charge = Mathf.Clamp(saved.batteryCharge, 0f, Mathf.Max(1f, worldBattery.capacityWattHours));
            }

            if (saved.hasGasState)
            {
                var gasTank = go.GetComponentInChildren<VoxelEngine.Gas.GasTank>(true);
                if (gasTank != null)
                {
                    gasTank.EnsureContainers();
                    if (System.Enum.IsDefined(typeof(VoxelEngine.Gas.GasType), saved.gasSelectedType))
                        gasTank.selectedGasType = (VoxelEngine.Gas.GasType)saved.gasSelectedType;
                    if (System.Enum.IsDefined(typeof(VoxelEngine.Gas.GasType), saved.gasType))
                        gasTank.storedGasType = (VoxelEngine.Gas.GasType)saved.gasType;
                    gasTank.storedAmount = Mathf.Max(0f, saved.gasStoredAmount);
                    if (gasTank.storedAmount <= 0f && gasTank.selectedGasType != VoxelEngine.Gas.GasType.None)
                        gasTank.storedGasType = gasTank.selectedGasType;
                }
            }

            if (saved.hasFluidTankState)
            {
                var liquidTank = go.GetComponentInChildren<VoxelEngine.Fluids.WaterTank>(true);
                if (liquidTank != null && System.Enum.IsDefined(typeof(VoxelEngine.Items.LiquidType), saved.fluidTankType))
                {
                    liquidTank.liquidType = (VoxelEngine.Items.LiquidType)saved.fluidTankType;
                    liquidTank.water = Mathf.Clamp(saved.fluidTankLitres, 0f, Mathf.Max(0f, liquidTank.capacityLitres));
                }
            }

            if (saved.hasFluidPumpState)
            {
                var liquidPump = go.GetComponentInChildren<VoxelEngine.Fluids.WaterPump>(true);
                if (liquidPump != null && System.Enum.IsDefined(typeof(VoxelEngine.Items.LiquidType), saved.fluidPumpType))
                {
                    liquidPump.liquidType = (VoxelEngine.Items.LiquidType)saved.fluidPumpType;
                    liquidPump.internalLitres = Mathf.Clamp(saved.fluidPumpLitres, 0f, Mathf.Max(0f, liquidPump.internalCapacityLitres));
                }
            }

            var belt = go.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true);
            if (belt != null && saved.conveyorItems != null)
            {
                var restored = new List<VoxelEngine.Simulation.ConveyorItem>();
                foreach (var item in saved.conveyorItems)
                {
                    if (item == null || string.IsNullOrEmpty(item.itemId) || item.count <= 0) continue;
                    if (!_itemById.TryGetValue(item.itemId, out var definition)) continue;
                    restored.Add(new VoxelEngine.Simulation.ConveyorItem
                    {
                        item = definition,
                        count = item.count,
                        progress = Mathf.Clamp01(item.progress),
                        lateralOffset = item.lateralOffset
                    });
                }
                belt.RestoreItems(restored);
            }

            var chute = go.GetComponentInChildren<VoxelEngine.Simulation.ConveyorChute>(true);
            if (chute != null && saved.chuteItems != null)
            {
                var restored = new List<VoxelEngine.Simulation.ChuteItem>();
                foreach (var item in saved.chuteItems)
                {
                    if (item == null || string.IsNullOrEmpty(item.itemId) || item.count <= 0) continue;
                    if (!_itemById.TryGetValue(item.itemId, out var definition)) continue;
                    restored.Add(new VoxelEngine.Simulation.ChuteItem
                    {
                        item = definition,
                        count = item.count,
                        slideProgress = Mathf.Clamp01(item.progress)
                    });
                }
                chute.RestoreItems(restored);
            }

            if (saved.machine != null)
            {
                var crusher = go.GetComponentInChildren<VoxelEngine.Simulation.Crusher>(true);
                if (crusher != null)
                {
                    crusher.RestorePersistentState(
                        saved.machine.recipeId,
                        saved.machine.progressSeconds,
                        saved.machine.userEnabled);
                }
                else
                {
                    var assembler = go.GetComponentInChildren<VoxelEngine.Simulation.Assembler>(true);
                    if (assembler != null)
                    {
                        assembler.RestorePersistentState(
                            saved.machine.recipeId,
                            saved.machine.progressSeconds,
                            saved.machine.userEnabled);
                    }
                }
            }

            var funnel = go.GetComponentInChildren<VoxelEngine.Simulation.Funnel>(true);
            if (funnel != null && saved.funnelState != null)
            {
                // Restore mode
                if (saved.funnelState.mode == "Export")
                    funnel.SetMode(VoxelEngine.Simulation.FunnelMode.Export);
                else
                    funnel.SetMode(VoxelEngine.Simulation.FunnelMode.Import);

                // Restore buffered items
                if (saved.funnelState.bufferItems != null && saved.funnelState.bufferItems.Count > 0)
                {
                    var buf = funnel.Buffer;
                    if (buf != null)
                    {
                        for (int si = 0; si < buf.Size; si++)
                            buf.SetSlot(si, new ItemStack());
                        foreach (var item in saved.funnelState.bufferItems)
                        {
                            if (item == null || string.IsNullOrEmpty(item.itemId) || item.count <= 0) continue;
                            if (!_itemById.TryGetValue(item.itemId, out var definition)) continue;
                            buf.Insert(new ItemStack(definition, item.count));
                        }
                    }
                }
            }

            var splitter = go.GetComponentInChildren<VoxelEngine.Simulation.ConveyorSplitter>(true);
            if (splitter != null && saved.splitterState != null)
            {
                var restored = new List<VoxelEngine.Simulation.ConveyorItem>();
                if (saved.splitterState.bufferItems != null)
                {
                    foreach (var item in saved.splitterState.bufferItems)
                    {
                        if (item == null || string.IsNullOrEmpty(item.itemId) || item.count <= 0) continue;
                        if (!_itemById.TryGetValue(item.itemId, out var definition)) continue;
                        restored.Add(new VoxelEngine.Simulation.ConveyorItem
                        {
                            item = definition,
                            count = item.count,
                            progress = Mathf.Clamp01(item.progress),
                            lateralOffset = item.lateralOffset
                        });
                    }
                }

                var restoredFilters = new List<ItemDefinition>();
                if (saved.splitterState.outputFilterItemIds != null)
                {
                    foreach (var id in saved.splitterState.outputFilterItemIds)
                    {
                        if (string.IsNullOrEmpty(id) || !_itemById.TryGetValue(id, out var definition)) restoredFilters.Add(null);
                        else restoredFilters.Add(definition);
                    }
                }

                var restoredMode = VoxelEngine.Simulation.SplitterRoutingMode.RoundRobin;
                if (!string.IsNullOrEmpty(saved.splitterState.routingMode))
                {
                    try { restoredMode = (VoxelEngine.Simulation.SplitterRoutingMode)System.Enum.Parse(typeof(VoxelEngine.Simulation.SplitterRoutingMode), saved.splitterState.routingMode); }
                    catch { }
                }

                splitter.RestorePersistentState(restored, saved.splitterState.roundRobinIndex, restoredMode, restoredFilters);
            }
            // Restore screen block config
            var screenBlock = go.GetComponentInChildren<VoxelEngine.GridSystem.GridScreenBlock>(true);
            if (screenBlock != null && saved.screenConfig != null)
            {
                var sc = saved.screenConfig;
                if (!string.IsNullOrEmpty(sc.dataMode))
                {
                    try { screenBlock.dataMode = (VoxelEngine.GridSystem.ScreenDataMode)System.Enum.Parse(typeof(VoxelEngine.GridSystem.ScreenDataMode), sc.dataMode); } catch { }
                }
                screenBlock.customText = sc.customText ?? "";
                screenBlock.bannerTeamId = sc.bannerTeamId ?? "";
                screenBlock.textColor = new Color(sc.textColorR, sc.textColorG, sc.textColorB);
                screenBlock.borderStyle = sc.borderStyle;
                screenBlock.fontStyle = sc.fontStyle;
                // 17.36.0-dev. Older saves carry no split fields: splitMode stays 0 and the
                // pane names stay at their defaults, which is exactly a single-page screen.
                screenBlock.splitMode = Mathf.Clamp(sc.splitMode, 0, 3);
                screenBlock.splitPageA = ParseScreenPage(sc.splitPageA, screenBlock.splitPageA);
                screenBlock.splitPageB = ParseScreenPage(sc.splitPageB, screenBlock.splitPageB);
                screenBlock.splitPageC = ParseScreenPage(sc.splitPageC, screenBlock.splitPageC);
                screenBlock.splitPageD = ParseScreenPage(sc.splitPageD, screenBlock.splitPageD);
                screenBlock.manifestTitle = sc.manifestTitle ?? "";
                screenBlock.powerGraphPanels = sc.powerGraphPanels > 0
                    ? Mathf.Clamp(sc.powerGraphPanels, 1, 3)
                    : 3;
                screenBlock.showBatteryPowerRates = sc.showBatteryPowerRates;
                if (!string.IsNullOrEmpty(sc.sourcePositionsX))
                {
                    var xs = sc.sourcePositionsX.Split(',');
                    var ys = sc.sourcePositionsY.Split(',');
                    var zs = sc.sourcePositionsZ.Split(',');
                    screenBlock.dataSourcePositions.Clear();
                    screenBlock.dataSourceInstanceIds.Clear();
                    for (int si = 0; si < xs.Length && si < ys.Length && si < zs.Length; si++)
                    {
                        if (int.TryParse(xs[si], out int px) && int.TryParse(ys[si], out int py) && int.TryParse(zs[si], out int pz))
                        {
                            screenBlock.dataSourcePositions.Add(new Vector3Int(px, py, pz));
                            // Instance ids are session-local handles (older saves stored
                            // raw ints, 6.10+ stores EntityId handles) — neither survives a
                            // reload. Seed None and let ResolveAllProviders() re-bind live ids.
                            screenBlock.dataSourceInstanceIds.Add(EntityId.None);
                        }
                    }
                }
            }

            var armorUpgradeStation = go.GetComponentInChildren<VoxelEngine.Combat.ArmorUpgradeStation>(true);
            if (armorUpgradeStation != null && saved.armorUpgradeStationState != null)
            {
                armorUpgradeStation.RestoreProgress(
                    saved.armorUpgradeStationState.isUpgrading,
                    saved.armorUpgradeStationState.elapsedSeconds,
                    saved.armorUpgradeStationState.totalSeconds);
            }

            RestoreMaritimePorts(go, saved.maritimePorts);
            RestorePipeCargo(go, saved);
            RestoreLightingRuntime(go, saved.lightingConfig);
            RestoreDefenseRuntime(go, saved.defenseState);

            // 9.57.0-dev: the machine's own process state goes last, so a resumed batch
            // reads the containers and tanks that were just refilled rather than the
            // empty ones the prefab spawned with. Machines are found by interface, so
            // this single hook covers the world machines and the grid machines alike,
            // and a save with no record leaves the machine exactly as it loads today.
            // 14.14.0: machine I/O face config - applied through the setters so each
            // face refreshes its indicator and every network manager goes dirty,
            // exactly as a local edit would.
            if (saved.hasPortConfig && saved.facePorts != null)
            {
                var facePortConfig = go.GetComponentInChildren<VoxelEngine.Transport.PortConfig>(true);
                if (facePortConfig != null)
                {
                    foreach (var p in saved.facePorts)
                    {
                        if (p == null) continue;
                        if (!System.Enum.IsDefined(typeof(VoxelEngine.Transport.CubeFace), p.face)) continue;
                        var face = (VoxelEngine.Transport.CubeFace)p.face;
                        if (System.Enum.IsDefined(typeof(VoxelEngine.Transport.PortDirection), p.direction))
                            facePortConfig.SetDirection(face, (VoxelEngine.Transport.PortDirection)p.direction);
                        if (System.Enum.IsDefined(typeof(VoxelEngine.Transport.PortNetworkType), p.networkType))
                            facePortConfig.SetNetworkType(face, (VoxelEngine.Transport.PortNetworkType)p.networkType);
                        facePortConfig.SetFaceEnabled(face, p.enabled);
                    }
                }
            }

            if (saved.machineProcess != null && !saved.machineProcess.IsEmpty)
            {
                var processMachine = go.GetComponentInChildren<VoxelEngine.Crafting.IMachineProcessState>(true);
                if (processMachine != null) processMachine.RestoreProcessState(saved.machineProcess);
            }
        }

        private static void RestoreDefenseRuntime(GameObject go, SavedDefenseState state)
        {
            if (state == null || go == null) return;

            var art = go.GetComponentInChildren<VoxelEngine.Combat.Artillery>(true);
            if (art != null)
            {
                art.filter = (VoxelEngine.Combat.TargetFilter)state.filter;
                art.autoMode = state.autoMode;
                ReadAmmoPolicy(state, art);
                ReadEngagement(state, art);
                return;
            }

            var flame = go.GetComponentInChildren<VoxelEngine.Combat.FlamethrowerTurret>(true);
            if (flame != null)
            {
                flame.filter = (VoxelEngine.Combat.TargetFilter)state.filter;
                flame.autoMode = state.autoMode;
                ReadAmmoPolicy(state, flame);
                ReadEngagement(state, flame);
                flame.RestoreFuelSeconds(state.fuelSeconds);
                return;
            }

            var mortar = go.GetComponentInChildren<VoxelEngine.Combat.MortarTurret>(true);
            if (mortar != null)
            {
                mortar.filter = (VoxelEngine.Combat.TargetFilter)state.filter;
                mortar.autoMode = state.autoMode;
                ReadAmmoPolicy(state, mortar);
                ReadEngagement(state, mortar);
                return;
            }

            var giant = go.GetComponentInChildren<VoxelEngine.Combat.GiantShellTurret>(true);
            if (giant != null)
            {
                giant.filter = (VoxelEngine.Combat.TargetFilter)state.filter;
                giant.autoMode = state.autoMode;
                ReadAmmoPolicy(state, giant);
                ReadEngagement(state, giant);
                return;
            }

            var aa = go.GetComponentInChildren<VoxelEngine.Combat.AntiAirTurret>(true);
            if (aa != null)
            {
                aa.filter = (VoxelEngine.Combat.TargetFilter)state.filter;
                aa.autoMode = state.autoMode;
                ReadAmmoPolicy(state, aa);
                ReadEngagement(state, aa);
                if (state.hasPreferAerial) aa.preferAerialOnly = state.preferAerial;
                return;
            }

            var energy = go.GetComponentInChildren<VoxelEngine.Combat.EnergyRelicTurret>(true);
            if (energy != null)
            {
                energy.filter = (VoxelEngine.Combat.TargetFilter)state.filter;
                energy.autoMode = state.autoMode;
                ReadAmmoPolicy(state, energy);
                ReadEngagement(state, energy);
                return;
            }

            var tur = go.GetComponentInChildren<VoxelEngine.Combat.Turret>(true);
            if (tur != null)
            {
                tur.filter = (VoxelEngine.Combat.TargetFilter)state.filter;
                tur.autoMode = state.autoMode;
                ReadAmmoPolicy(state, tur);
                ReadEngagement(state, tur);
                tur.ammo = UnityEngine.Mathf.Max(0, state.ammo);
            }
        }

        /// <summary>Re-materialise a maritime engine's saved variable service ports.
        /// Idempotent — clears any existing dynamic ports first. Legacy saves pass a
        /// null <paramref name="saved"/> and the engine keeps its authored ports.</summary>
        private static void RestoreMaritimePorts(GameObject go, SavedMaritimePorts saved)
        {
            if (saved == null || saved.ports == null || saved.ports.Count == 0) return;

            // 21.7.1 - an engine carries its fittings on MaritimeVariablePorts, and those
            // records are in engine-local space against that very component, so they are
            // rebuilt there rather than being forced through a tank host.
            var enginePorts = go.GetComponentInChildren<VoxelEngine.Maritime.MaritimeVariablePorts>(true);
            if (enginePorts == null)
                enginePorts = go.GetComponentInChildren<VoxelEngine.Maritime.GridCustomEngine>(true)?.gameObject
                    .AddComponent<VoxelEngine.Maritime.MaritimeVariablePorts>();
            if (enginePorts != null)
            {
                var engineRecords = new List<VoxelEngine.Maritime.VariablePortRecord>(saved.ports.Count);
                for (int i = 0; i < saved.ports.Count; i++)
                {
                    var p = saved.ports[i];
                    if (p == null) continue;
                    engineRecords.Add(new VoxelEngine.Maritime.VariablePortRecord(
                        (VoxelEngine.Maritime.PortService)p.service, p.localPos, p.localOutward));
                }
                if (engineRecords.Count > 0)
                {
                    enginePorts.RebuildFromRecords(engineRecords);
                    return;
                }
            }

            var tankBlock = go.GetComponentInChildren<VoxelEngine.GridSystem.GridBlock>(true);
            if (tankBlock == null) return;
            bool isTank = tankBlock is VoxelEngine.GridSystem.GridLiquidTank
                || tankBlock is VoxelEngine.GridSystem.GridGasTank;
            if (!isTank) return;

            var tankPorts = tankBlock.GetComponent<VoxelEngine.GridSystem.GridTankVariablePorts>();
            if (tankPorts == null) tankPorts = tankBlock.gameObject.AddComponent<VoxelEngine.GridSystem.GridTankVariablePorts>();
            var tankRecords = new List<VoxelEngine.GridSystem.GridTankPortRecord>(saved.ports.Count);
            for (int i = 0; i < saved.ports.Count; i++)
            {
                var p = saved.ports[i];
                if (p == null) continue;
                tankRecords.Add(new VoxelEngine.GridSystem.GridTankPortRecord(
                    (VoxelEngine.GridSystem.GridTankPortFamily)p.service, p.localPos, p.localOutward));
            }
            tankPorts.RebuildFromRecords(tankRecords);
        }

        /// <summary>
        /// Puts the carried liquid or gas back into a restored run. Flow stays off; the ticker
        /// owns that. A legacy save has no flag and the run re-resolves on its first tick.
        /// </summary>
        private static void RestorePipeCargo(GameObject go, SavedPlacedBlock saved)
        {
            if (go == null || saved == null || !saved.hasPipeCargo) return;

            if (!saved.pipeCargoIsGas)
            {
                var water = go.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
                if (water == null) return;
                if (!System.Enum.IsDefined(typeof(VoxelEngine.Items.LiquidType), saved.pipeCargo)) return;
                water.SetCarriedFluid((VoxelEngine.Items.LiquidType)saved.pipeCargo, false);
                return;
            }

            var gas = go.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true);
            if (gas == null) return;
            if (!System.Enum.IsDefined(typeof(VoxelEngine.Gas.GasType), saved.pipeCargo)) return;
            gas.SetCarriedFluid((VoxelEngine.Gas.GasType)saved.pipeCargo, false);
        }

        private static void RestoreLightingRuntime(GameObject go, SavedLightingConfig cfg)
        {
            if (go == null || cfg == null) return;

            if (cfg.hasGridLight)
            {
                var gridLight = go.GetComponentInChildren<VoxelEngine.Simulation.GridLightBlock>(true);
                if (gridLight != null)
                {
                    gridLight.SetColor(new Color(cfg.lightColorR, cfg.lightColorG, cfg.lightColorB));
                    gridLight.SetRange(cfg.lightRange > 0f ? cfg.lightRange : gridLight.range);
                    gridLight.SetIntensity(cfg.lightIntensity >= 0f ? cfg.lightIntensity : gridLight.intensity);
                    gridLight.spotAngle = cfg.lightSpotAngle > 0f ? cfg.lightSpotAngle : gridLight.spotAngle;
                    if (!string.IsNullOrEmpty(cfg.lightType))
                    {
                        try { gridLight.lightType = (LightType)System.Enum.Parse(typeof(LightType), cfg.lightType); } catch { }
                    }
                    if (cfg.lightWattsDraw > 0f) gridLight.wattsDraw = cfg.lightWattsDraw;
                    gridLight.motionActivated = cfg.lightMotionActivated;
                    if (cfg.lightMotionRadius > 0f) gridLight.motionRadius = cfg.lightMotionRadius;
                    if (cfg.lightMotionGraceSeconds > 0f) gridLight.motionGraceSeconds = cfg.lightMotionGraceSeconds;
                }
            }

            if (cfg.hasLedStrip)
            {
                var ledStrip = go.GetComponentInChildren<VoxelEngine.Simulation.LEDStrip>(true);
                if (ledStrip != null)
                {
                    ledStrip.stripColor = new Color(cfg.ledColorR, cfg.ledColorG, cfg.ledColorB);
                    ledStrip.brightness = cfg.ledBrightness > 0f ? cfg.ledBrightness : ledStrip.brightness;
                    ledStrip.segmentCount = cfg.ledSegmentCount > 0 ? cfg.ledSegmentCount : ledStrip.segmentCount;
                    ledStrip.stripWidth = cfg.ledStripWidth > 0f ? cfg.ledStripWidth : ledStrip.stripWidth;
                    ledStrip.stripOffset = new Vector3(cfg.ledOffsetX, cfg.ledOffsetY, cfg.ledOffsetZ);
                    ledStrip.showSegments = cfg.ledShowSegments;
                    if (!string.IsNullOrEmpty(cfg.ledMode))
                    {
                        try { ledStrip.mode = (VoxelEngine.Simulation.LEDMode)System.Enum.Parse(typeof(VoxelEngine.Simulation.LEDMode), cfg.ledMode); } catch { }
                    }
                    if (cfg.ledAnimSpeed > 0f) ledStrip.animSpeed = cfg.ledAnimSpeed;
                    ledStrip.motionActivated = cfg.ledMotionActivated;
                    ledStrip.motionChaseOnActivation = cfg.ledMotionChaseOnActivation;
                    if (cfg.ledMotionRadius > 0f) ledStrip.motionRadius = cfg.ledMotionRadius;
                    if (cfg.ledMotionGraceSeconds > 0f) ledStrip.motionGraceSeconds = cfg.ledMotionGraceSeconds;
                    if (cfg.ledWattsDraw > 0f) ledStrip.wattsDraw = cfg.ledWattsDraw;
                    ledStrip.SetLength(cfg.ledLength > 0f ? cfg.ledLength : ledStrip.stripLength);
                    ledStrip.SetColor(ledStrip.stripColor);
                }
            }
        }

        /// <summary>
        /// Reads and deserializes a save file, returning null with a reason instead of
        /// throwing. Treats an empty or structurally-null result as failure, because
        /// JsonUtility returns a non-null object for some malformed input.
        /// </summary>
        public static bool IsValidWorldSave(string path, out string error)
            => TryReadSave(path, out error) != null;

        private static SaveData TryReadSave(string path, out string error)
        {
            error = null;
            try
            {
                if (!File.Exists(path)) { error = "file missing"; return null; }

                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json)) { error = "file empty"; return null; }

                var save = JsonUtility.FromJson<SaveData>(json);
                if (save == null) { error = "not valid save JSON"; return null; }

                // A truncated write can still parse while losing the player block, which is
                // the one field every save must have.
                if (save.player == null) { error = "missing player data (truncated?)"; return null; }

                return save;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        /// <summary>
        /// Brings an older save up to the current schema.
        ///
        /// Every field added since the format began has been ADDITIVE - a missing list
        /// deserializes to the field's default - which is why old saves have kept working
        /// without a version. That only holds while changes stay additive; the moment one
        /// does not, this is where the fix belongs, and the version number is what makes
        /// it possible to know which fix to apply.
        /// </summary>
        private void MigrateSave(SaveData save)
        {
            if (save == null) return;

            int version = save.schemaVersion <= 0 ? LegacySchemaVersion : save.schemaVersion;

            if (version > CurrentSchemaVersion)
            {
                // Forward-compatibility is not something we can fake. Load what we can and
                // say so, rather than silently dropping whatever the newer build wrote.
                Debug.LogWarning($"[WorldState] Save schema v{version} is NEWER than this " +
                                 $"build understands (v{CurrentSchemaVersion}). Loading anyway; " +
                                 "anything this build does not know about will be lost on the next save.");
                return;
            }

            if (version == LegacySchemaVersion)
            {
                // v1 -> v2 is purely the addition of the version stamp itself; every other
                // difference is an additive list that defaults correctly. Nothing to rewrite.
                save.schemaVersion = CurrentSchemaVersion;
                Debug.Log("[WorldState] Migrated a pre-11.30.0 save to schema v2.");
            }
        }

        private void RestorePlacedTiered(SaveData save)
        {
            // On a retry pass this list still holds the records the earlier pass
            // could not build; clearing first means "still unrestored" is recomputed
            // from exactly the records this pass was handed.
            _unrestoredTiered.Clear();
            foreach (var ps in save.placedTiered)
            {
                if (ps == null) continue;
                if (!_tieredById.TryGetValue(ps.family, out var def) || def == null)
                {
                    // 17.17.1-dev: this used to be a silent `continue`: the piece never
                    // appeared AND vanished from the next save. The definition cache is
                    // built from whatever assets happen to be loaded at Start, so a
                    // cold boot could lose whole walls to a race. Now the record is
                    // named in the log, carried forward verbatim, and retried while
                    // the session runs (see RetryUnrestoredRestores).
                    Debug.LogError($"[WorldState] Tiered piece '{ps.family}' (tier {ps.tier}) has no definition in this build — record carried forward unchanged.");
                    _unrestoredTiered.Add(ps);
                    continue;
                }
                var prefab = def.GetPrefab((BuildTier)ps.tier);
                if (prefab == null)
                {
                    Debug.LogError($"[WorldState] Tiered piece '{ps.family}' tier {ps.tier} has no prefab for that tier — record carried forward unchanged.");
                    _unrestoredTiered.Add(ps);
                    continue;
                }
                Quaternion finalRot = (ps.rot.w != 0f || ps.rot.x != 0f || ps.rot.y != 0f || ps.rot.z != 0f) ? ps.rot : Quaternion.Euler(0, ps.rotY, 0);
                // 17.26.0-dev: the body anchor first (frame-independent), the raw scene
                // coordinate only for legacy records that have no anchor.
                Vector3 piecePos = TryResolveTieredPiecePosition(ps, out Vector3 resolvedPiecePos)
                    ? resolvedPiecePos : ps.pos;
                var go = Instantiate(prefab, piecePos, finalRot);
                go.name = $"{def.displayName} ({(BuildTier)ps.tier}, restored)";
                var pb = go.GetComponent<PlacedTieredBlock>();
                if (pb == null) pb = go.AddComponent<PlacedTieredBlock>();
                pb.Initialize(def, (BuildTier)ps.tier);
                pb.ownerId = ps.ownerId ?? "";
                // 17.26.0-dev: an anchored piece is watched through the settling window
                // like an anchored grid; the correction pass re-parks it if the cosmos
                // was still building when it was restored.
                if (ps.hasBodyAnchor)
                    _tieredPoseCorrectionQueue.Add(
                        new KeyValuePair<PlacedTieredBlock, SavedPlacedTiered>(pb, ps));
                pb.hp = ps.hp > 0 ? ps.hp : pb.hp;
                // Cracks from the saved HP (9.30.0).
                int maxHp = Mathf.Max(1, def.GetStats((BuildTier)ps.tier).hp);
                VoxelEngine.Thermal.BlockDamageVisual.ReportDamage(pb, 1f - Mathf.Clamp01(pb.hp / (float)maxHp));

                if (ps.hasCodeLock)
                {
                    var codeLock = CodeLock.Attach(go);
                    if (codeLock != null)
                    {
                        // 14.56.0 - legacy saves held the plain combination;
                        // it becomes a salted hash the moment it is loaded.
                        codeLock.code     = VoxelEngine.Building.Tiered.LockCodes.Canonicalize(ps.lockCode ?? "");
                        codeLock.isLocked = ps.lockLocked;
                        codeLock.ApplyWireAuthorizedList(ps.lockAuthorizedIds);
                        codeLock.RefreshLed();
                    }
                }
            }
        }

        private void RestoreContainer(GameObject go, SavedContainer sc)
        {
            var drawer = go.GetComponentInChildren<VoxelEngine.Storage.StorageDrawer>();
            if (drawer != null)
            {
                RestoreDrawer(drawer, sc);
                RestorePortSnapshot(go, sc);
                return;
            }

            var display = go.GetComponentInChildren<VoxelEngine.Storage.StorageItemDisplayBlock>();
            if (display != null)
            {
                if (sc != null && sc.entries.Count > 0 && !string.IsNullOrEmpty(sc.entries[0].itemId)
                    && _itemById.TryGetValue(sc.entries[0].itemId, out var item))
                    display.SetFilter(item);
                return;
            }

            var drawerController = go.GetComponentInChildren<VoxelEngine.Storage.StorageDrawerController>();
            if (drawerController != null)
            {
                RestorePortSnapshot(go, sc);
                return;
            }

            // ── 14.40.0 mass-storage hardware (mirrors TryFindContainer) ──
            var serverRack = go.GetComponentInChildren<VoxelEngine.Storage.ServerRack>(true);
            if (serverRack != null)
            {
                serverRack.EnsureContainers();
                // 14.43.0: pattern bank rides as the additive third container.
                var rackCrafter = serverRack.GetComponent<VoxelEngine.Storage.AutoCrafter>();
                rackCrafter?.EnsureContainers();
                DeserializeMulti(sc, serverRack.ramSlots, serverRack.cpuSlot,
                    rackCrafter != null ? rackCrafter.patternBank : null);
                return;
            }

            var nasBlock = go.GetComponentInChildren<VoxelEngine.Storage.NASBlock>(true);
            if (nasBlock != null)
            {
                nasBlock.EnsureContainers();
                DeserializeMulti(sc, nasBlock.diskSlots);
                return;
            }

            var powerStation = go.GetComponentInChildren<VoxelEngine.Storage.Powerstation>(true);
            if (powerStation != null)
            {
                powerStation.EnsureContainers();
                DeserializeMulti(sc, powerStation.psuSlots);
                return;
            }

            var diskManipulator = go.GetComponentInChildren<VoxelEngine.Storage.DiskManipulator>(true);
            if (diskManipulator != null)
            {
                diskManipulator.EnsureContainers();
                DeserializeMulti(sc, diskManipulator.sourceSlot, diskManipulator.destSlot);
                return;
            }

            var storageImporter = go.GetComponentInChildren<VoxelEngine.Storage.StorageImporter>(true);
            if (storageImporter != null)
            {
                storageImporter.EnsureContainers();
                DeserializeMulti(sc, storageImporter.upgradeSlots);
                return;
            }

            var storageExporter = go.GetComponentInChildren<VoxelEngine.Storage.StorageExporter>(true);
            if (storageExporter != null)
            {
                storageExporter.EnsureContainers();
                DeserializeMulti(sc, storageExporter.upgradeSlots);
                return;
            }

            var gasTank = go.GetComponentInChildren<VoxelEngine.Gas.GasTank>();
            if (gasTank != null)
            {
                gasTank.EnsureContainers();
                DeserializeInto(gasTank.PortableSlot, sc);
                return;
            }

            var warpDriveStore = go.GetComponentInChildren<VoxelEngine.GridSystem.GridWarpDrive>(true);
            if (warpDriveStore != null)
            {
                warpDriveStore.EnsureResonatorSlots();
                DeserializeInto(warpDriveStore.resonatorSlots, sc);
                return;
            }

            var gridBattery = go.GetComponentInChildren<VoxelEngine.GridSystem.GridBattery>(true);
            if (gridBattery != null)
            {
                gridBattery.EnsureContainers();
                DeserializeInto(gridBattery.ChargeSlot, sc);
                return;
            }

            var steamEngine = go.GetComponentInChildren<VoxelEngine.GridSystem.GridSteamEngine>(true);
            if (steamEngine != null)
            {
                steamEngine.EnsureFirebox();
                DeserializeInto(steamEngine.firebox, sc);
                return;
            }

            var powerBattery = go.GetComponentInChildren<VoxelEngine.Power.PowerBattery>();
            if (powerBattery != null)
            {
                powerBattery.EnsureContainers();
                DeserializeInto(powerBattery.ChargeSlot, sc);
                return;
            }

            var gridGas = go.GetComponentInChildren<VoxelEngine.GridSystem.GridGasTank>();
            if (gridGas != null)
            {
                gridGas.EnsureContainers();
                DeserializeInto(gridGas.PortableSlot, sc);
                return;
            }

            var airVent = go.GetComponentInChildren<VoxelEngine.Pressure.GridAirVent>();
            if (airVent != null && airVent.fullBlock)
            {
                airVent.EnsureContainers();
                DeserializeInto(airVent.SuitDock, sc);
                return;
            }

            var armorUpgradeStation = go.GetComponentInChildren<VoxelEngine.Combat.ArmorUpgradeStation>(true);
            if (armorUpgradeStation != null)
            {
                DeserializeMulti(sc,
                    armorUpgradeStation.ArmorSlot,
                    armorUpgradeStation.ModuleSlot,
                    armorUpgradeStation.OutputSlot);
                return;
            }

            // 18.26.0: restore the GridBiofarm's biomass input before offline settlement.
            var gridBiofarmRestore = go.GetComponentInChildren<VoxelEngine.GridSystem.GridBiofarm>(true);
            if (gridBiofarmRestore != null)
            {
                gridBiofarmRestore.EnsureBiomassInput();
                DeserializeInto(gridBiofarmRestore.biomassInput, sc);
                return;
            }

            // 18.37.1: mirror of CaptureContainer for static Biofarm so biomass survives reload
            // and is already present before RestoreProcessState queues offline catch-up.
            var biofarmRestore = go.GetComponentInChildren<VoxelEngine.Building.Biofarm>(true);
            if (biofarmRestore != null)
            {
                biofarmRestore.EnsureContainers();
                DeserializeInto(biofarmRestore.biomassInput, sc);
                RestorePortSnapshot(go, sc);
                return;
            }

            // 18.37.3: mirror of TryFindContainer for grid furnace, H2/O2 generator, and drill buffers.
            var gridFurnaceRestore = go.GetComponentInChildren<VoxelEngine.GridSystem.GridElectricFurnace>(true);
            if (gridFurnaceRestore != null)
            {
                if (gridFurnaceRestore.inputC == null)
                    gridFurnaceRestore.inputC = new ItemContainer("Input", VoxelEngine.GridSystem.GridElectricFurnace.INPUT_SLOTS);
                else gridFurnaceRestore.inputC.Resize(VoxelEngine.GridSystem.GridElectricFurnace.INPUT_SLOTS);
                if (gridFurnaceRestore.outputC == null)
                    gridFurnaceRestore.outputC = new ItemContainer("Output", VoxelEngine.GridSystem.GridElectricFurnace.OUTPUT_SLOTS);
                else gridFurnaceRestore.outputC.Resize(VoxelEngine.GridSystem.GridElectricFurnace.OUTPUT_SLOTS);
                DeserializeMulti(sc, gridFurnaceRestore.inputC, gridFurnaceRestore.outputC);
                return;
            }

            var gridH2O2Restore = go.GetComponentInChildren<VoxelEngine.GridSystem.GridH2O2Generator>(true);
            if (gridH2O2Restore != null)
            {
                if (gridH2O2Restore.iceInput == null)
                    gridH2O2Restore.iceInput = new ItemContainer("Ice Input", VoxelEngine.GridSystem.GridH2O2Generator.ICE_SLOTS);
                else gridH2O2Restore.iceInput.Resize(VoxelEngine.GridSystem.GridH2O2Generator.ICE_SLOTS);
                DeserializeInto(gridH2O2Restore.iceInput, sc);
                return;
            }

            var gridReactorRestore = go.GetComponentInChildren<VoxelEngine.GridSystem.GridPortableReactor>(true);
            if (gridReactorRestore != null)
            {
                gridReactorRestore.EnsureContainers();
                DeserializeMulti(sc, gridReactorRestore.fuelC, gridReactorRestore.iceC, gridReactorRestore.wasteC);
                return;
            }

            var gridDrillRestore = go.GetComponentInChildren<VoxelEngine.GridSystem.GridDrill>(true);
            if (gridDrillRestore != null)
            {
                if (gridDrillRestore.buffer == null)
                    gridDrillRestore.buffer = new ItemContainer("Drill Buffer", VoxelEngine.GridSystem.GridDrill.BUFFER_SLOTS);
                else gridDrillRestore.buffer.Resize(VoxelEngine.GridSystem.GridDrill.BUFFER_SLOTS);
                DeserializeInto(gridDrillRestore.buffer, sc);
                return;
            }

            // 18.5.0-dev: mirror of TryFindContainer for the grid farm plots - the seed bin
            // and the harvest bin both come back with their contents.
            var farmPlotRestore = go.GetComponentInChildren<VoxelEngine.GridSystem.GridFarmPlotBase>(true);
            if (farmPlotRestore != null)
            {
                farmPlotRestore.EnsureContainers();
                DeserializeMulti(sc, farmPlotRestore.seedInput, farmPlotRestore.harvestOutput);
                return;
            }

            // 18.8.0-dev: mirror of TryFindContainer for GridAutoTreeFarm and ground PlantBox.
            var gridTreeFarmRestore = go.GetComponentInChildren<VoxelEngine.GridSystem.GridAutoTreeFarm>(true);
            if (gridTreeFarmRestore != null)
            {
                gridTreeFarmRestore.EnsureContainers();
                DeserializeMulti(sc, gridTreeFarmRestore.inputC, gridTreeFarmRestore.outputC, gridTreeFarmRestore.upgradeC);
                return;
            }

            var plantBoxRestore = go.GetComponentInChildren<VoxelEngine.Farming.PlantBox>(true);
            if (plantBoxRestore != null)
            {
                plantBoxRestore.EnsureContainers();
                DeserializeMulti(sc, plantBoxRestore.seedInput, plantBoxRestore.harvestOutput);
                RestorePortSnapshot(go, sc);
                return;
            }

            var chest = go.GetComponentInChildren<Chest>();
            if (chest != null)
            {
                DeserializeInto(chest.container, sc);
                RestorePortSnapshot(go, sc);
                return;
            }

            var furnace = go.GetComponentInChildren<Furnace>();
            if (furnace != null)
            {
                furnace.EnsureContainers();
                DeserializeMulti(sc, furnace.inputC, furnace.fuelC, furnace.outputC);
                RestorePortSnapshot(go, sc);
                return;
            }
            var efurn = go.GetComponentInChildren<ElectricFurnace>();
            if (efurn != null)
            {
                efurn.EnsureContainers();
                DeserializeMulti(sc, efurn.inputC, efurn.outputC, efurn.upgradeC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var jackPump = go.GetComponentInChildren<VoxelEngine.Crafting.Pumpjack>();
            if (jackPump != null)
            {
                // Tank-only machine (11.0.0-dev): nothing item-shaped to restore. Its
                // crude and part-batch come back through the machine-process record.
                // This block still has to terminate the lookup so the search does not
                // fall through to the generic container handlers below.
                jackPump.EnsureContainers();
                return;
            }

            var crusher = go.GetComponentInChildren<VoxelEngine.Simulation.Crusher>();
            if (crusher != null)
            {
                DeserializeMulti(sc, crusher.inputC, crusher.outputC, crusher.upgradeC);
                return;
            }

            var oreWasher = go.GetComponentInChildren<VoxelEngine.Simulation.OreWasher>(true);
            if (oreWasher != null)
            {
                oreWasher.EnsureContainers();
                DeserializeMulti(sc, oreWasher.inputC, oreWasher.outputC, oreWasher.upgradeC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var foundry = go.GetComponentInChildren<VoxelEngine.Simulation.MetallurgicalFoundry>(true);
            if (foundry != null)
            {
                foundry.EnsureContainers();
                DeserializeMulti(sc, foundry.inputC, foundry.fuelC, foundry.outputC, foundry.upgradeC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var receivingChute = go.GetComponentInChildren<VoxelEngine.Simulation.ReceivingChute>(true);
            if (receivingChute != null)
            {
                receivingChute.EnsureContainers();
                DeserializeMulti(sc, receivingChute.buffer);
                RestorePortSnapshot(go, sc);
                return;
            }

            var biomassPress = go.GetComponentInChildren<VoxelEngine.Simulation.BiomassPress>(true);
            if (biomassPress != null)
            {
                biomassPress.EnsureContainers();
                DeserializeMulti(sc, biomassPress.inputC, biomassPress.outputC, biomassPress.upgradeC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var autoTreeFarm = go.GetComponentInChildren<VoxelEngine.Farming.AutoTreeFarm>(true);
            if (autoTreeFarm != null)
            {
                autoTreeFarm.EnsureContainers();
                DeserializeMulti(sc, autoTreeFarm.inputC, autoTreeFarm.outputC, autoTreeFarm.upgradeC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var cropHarvester = go.GetComponentInChildren<VoxelEngine.Farming.Harvester>(true);
            if (cropHarvester != null)
            {
                cropHarvester.EnsureOutputPublic();
                DeserializeMulti(sc, cropHarvester.Output);
                return;
            }

            var assembler = go.GetComponentInChildren<VoxelEngine.Simulation.Assembler>();
            if (assembler != null)
            {
                DeserializeMulti(sc, assembler.inputC, assembler.outputC, assembler.upgradeC);
                return;
            }

            // Petroleum-era machines (9.57.0-dev). Same order as the capture branch.
            var distillation = go.GetComponentInChildren<VoxelEngine.Crafting.DistillationPlant>(true);
            if (distillation != null)
            {
                distillation.EnsureContainers();
                DeserializeMulti(sc, distillation.inputC, distillation.outputC, distillation.upgradeC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var cracker = go.GetComponentInChildren<VoxelEngine.Crafting.CatalyticCracker>(true);
            if (cracker != null)
            {
                cracker.EnsureContainers();
                DeserializeMulti(sc, cracker.inputC, cracker.outputC, cracker.upgradeC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var oilRefinery = go.GetComponentInChildren<VoxelEngine.Crafting.OilRefinery>(true);
            if (oilRefinery != null)
            {
                oilRefinery.EnsureContainers();
                DeserializeMulti(sc, oilRefinery.inputC, oilRefinery.outputC, oilRefinery.upgradeC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var chemicalPlant = go.GetComponentInChildren<VoxelEngine.Industrial.StationaryChemicalPlant>(true);
            if (chemicalPlant != null)
            {
                chemicalPlant.EnsureContainers();
                DeserializeMulti(sc, chemicalPlant.inputC, chemicalPlant.outputC, chemicalPlant.upgradeC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var carbonHarvester = go.GetComponentInChildren<VoxelEngine.Environment.AtmosphericCarbonHarvester>(true);
            if (carbonHarvester != null)
            {
                carbonHarvester.EnsureContainers();
                DeserializeMulti(sc, carbonHarvester.outputC);
                RestorePortSnapshot(go, sc);
                return;
            }

            var maritimeGenerator = go.GetComponentInChildren<VoxelEngine.Maritime.GridMaritimeGenerator>();
            if (maritimeGenerator != null)
            {
                maritimeGenerator.EnsureModuleSlots();
                if (maritimeGenerator.ModuleSlots != null)
                    DeserializeInto(maritimeGenerator.ModuleSlots, sc);
                return;
            }

            var artillery = go.GetComponentInChildren<VoxelEngine.Combat.Artillery>();
            if (artillery != null)
            {
                DeserializeInto(artillery.ShellMagazine, sc);
                return;
            }

            var flamethrower = go.GetComponentInChildren<VoxelEngine.Combat.FlamethrowerTurret>();
            if (flamethrower != null)
            {
                DeserializeInto(flamethrower.FuelMagazine, sc);
                return;
            }

            var mortar = go.GetComponentInChildren<VoxelEngine.Combat.MortarTurret>();
            if (mortar != null)
            {
                DeserializeInto(mortar.ShellMagazine, sc);
                return;
            }

            var giant = go.GetComponentInChildren<VoxelEngine.Combat.GiantShellTurret>();
            if (giant != null)
            {
                DeserializeInto(giant.ShellMagazine, sc);
                return;
            }

            var aa = go.GetComponentInChildren<VoxelEngine.Combat.AntiAirTurret>();
            if (aa != null)
            {
                DeserializeInto(aa.AmmoMagazine, sc);
                return;
            }

            var energy = go.GetComponentInChildren<VoxelEngine.Combat.EnergyRelicTurret>();
            if (energy != null)
            {
                DeserializeInto(energy.CellMagazine, sc);
                return;
            }

            // 14.28.1: the inverse of the grid item store case in TryFindContainer.
            // These two must stay in step - a container captured by one and ignored by
            // the other is a hold that empties itself on load.
            var gridStore = go.GetComponentInChildren<VoxelEngine.GridSystem.IGridItemStore>();
            if (gridStore?.ItemStore != null)
                DeserializeInto(gridStore.ItemStore, sc);
        }

        private void RestoreDrawer(VoxelEngine.Storage.StorageDrawer drawer, SavedContainer sc)
        {
            if (drawer == null || sc == null) return;
            drawer.EnsureContainers();
            if (sc.entries.Count > 0)
            {
                var e = sc.entries[0];
                if (!string.IsNullOrEmpty(e.itemId) && e.count > 0 && _itemById.TryGetValue(e.itemId, out var item))
                {
                    drawer.storedItem = item;
                    drawer.storedCount = e.count;
                }
                else
                {
                    drawer.storedItem = null;
                    drawer.storedCount = 0;
                }
            }
            int idx = sc.containerSizes.Count > 0 ? sc.containerSizes[0] : 1;
            for (int i = 0; i < drawer.upgradeSlots.Size && idx < sc.entries.Count; i++, idx++)
            {
                var e = sc.entries[idx];
                if (string.IsNullOrEmpty(e.itemId) || e.count <= 0) { drawer.upgradeSlots.SetSlot(i, new ItemStack()); continue; }
                if (!_itemById.TryGetValue(e.itemId, out var item)) { drawer.upgradeSlots.SetSlot(i, new ItemStack()); continue; }
                drawer.upgradeSlots.SetSlot(i, new ItemStack { item = item, count = e.count, durability = e.durability, charge = e.charge });
            }
            drawer.RefreshDisplay();
        }

        /// <summary>Restore item-port config onto any machine with ItemPortRouting.</summary>
        private void RestorePortSnapshot(GameObject go, SavedContainer sc)
        {
            if (sc == null || sc.chestPort == null || !sc.chestPort.HasData) return;

            System.Func<string, ItemDefinition> resolve =
                id => _itemById.TryGetValue(id, out var def) ? def : null;

            // Mirror of AttachPortSnapshot: the chest restores its request list and buffer
            // target as well as the routing, so it must be given the chance first.
            var chest = go.GetComponentInChildren<VoxelEngine.Building.Chest>();
            if (chest != null)
            {
                chest.ApplyPortSnapshot(sc.chestPort, resolve);
                return;
            }

            var routing = go.GetComponentInChildren<VoxelEngine.Transport.ItemPortRouting>();
            if (routing == null) return;
            routing.ApplySnapshot(sc.chestPort, resolve);
        }

        private ItemStack DeserializeStack(SavedStack e, int depth = 0)
        {
            if (e == null || string.IsNullOrEmpty(e.itemId) || e.count <= 0) return new ItemStack();

            // 14.43.0: encoded crafting pattern - rebuild the runtime clone
            // around the saved payload (same pattern as the packed drawer).
            if (e.hasPatternPayload)
            {
                _itemById.TryGetValue(VoxelEngine.Storage.PatternItems.BlankItemId, out var blankBase);
                VoxelEngine.Items.ItemDefinition patternOutput = null;
                if (!string.IsNullOrEmpty(e.patternOutputItemId))
                    _itemById.TryGetValue(e.patternOutputItemId, out patternOutput);
                var patternData = new VoxelEngine.Storage.PatternData
                {
                    recipeId = e.patternRecipeId ?? "",
                    outputItemId = e.patternOutputItemId ?? ""
                };
                var patternRecipe = VoxelEngine.Storage.AutoCrafter.ResolveRecipe(patternData.recipeId);
                return VoxelEngine.Storage.PatternItems.Rebuild(blankBase, patternData,
                    patternOutput, patternRecipe != null ? patternRecipe.GetName() : null);
            }

            if (e.isPackedDrawer)
            {
                string baseId = !string.IsNullOrEmpty(e.packedOriginalItemId) ? e.packedOriginalItemId : e.itemId;
                if (!_itemById.TryGetValue(baseId, out var baseDef)) return new ItemStack();
                var baseBlock = baseDef as BlockItem;
                if (baseBlock == null) return new ItemStack();
                var payload = new VoxelEngine.Storage.StorageDrawer.DrawerItemPayload
                {
                    instanceId = string.IsNullOrEmpty(e.drawerInstanceId) ? System.Guid.NewGuid().ToString("N") : e.drawerInstanceId,
                    originalItem = baseBlock,
                    storedItem = !string.IsNullOrEmpty(e.drawerStoredItemId) && _itemById.TryGetValue(e.drawerStoredItemId, out var stored) ? stored : null,
                    storedCount = e.drawerStoredCount,
                    upgrades = new List<ItemStack>()
                };
                if (e.drawerUpgrades != null)
                {
                    foreach (var up in e.drawerUpgrades)
                    {
                        if (up == null || string.IsNullOrEmpty(up.itemId) || up.count <= 0) continue;
                        if (!_itemById.TryGetValue(up.itemId, out var upItem) || upItem == null) continue;
                        payload.upgrades.Add(new ItemStack
                        {
                            item = upItem,
                            count = up.count,
                            durability = up.durability,
                            charge = up.charge
                        });
                    }
                }
                return VoxelEngine.Storage.StorageDrawer.CreatePackedDrawerStack(baseBlock, payload);
            }

            if (!_itemById.TryGetValue(e.itemId, out var item))
            {
                if (_missingSavedItemWarnings.Add(e.itemId))
                    Debug.LogWarning($"[WorldState] Saved item '{e.itemId}' was not present in the runtime item cache. Run the relevant Voxel Engine Setup step to repair the persistence catalog before saving again; this stack could not be restored this session.");
                return new ItemStack();
            }
            var stack = new ItemStack { item = item, count = e.count, durability = e.durability, charge = e.charge };
            if (e.hasLiquidPayload && System.Enum.IsDefined(typeof(VoxelEngine.Items.LiquidType), e.liquidPayloadType))
                stack.payload = (VoxelEngine.Items.LiquidType)e.liquidPayloadType;

            // 14.40.0: rebuild a storage disk's item ledger from its JSON.
            if (e.hasDiskPayload && !string.IsNullOrEmpty(e.diskDataJson))
            {
                try { stack.payload = JsonUtility.FromJson<VoxelEngine.Storage.DiskData>(e.diskDataJson); }
                catch { /* corrupt payload: the disk comes back empty, never crashes the load */ }
            }
            // 19.0.0: rebuild a Custom Engine Assembly payload from JSON.
            if (e.hasCustomEnginePayload && !string.IsNullOrEmpty(e.customEngineJson))
            {
                try { stack.payload = JsonUtility.FromJson<VoxelEngine.Maritime.CustomEnginePayload>(e.customEngineJson); }
                catch { /* corrupt payload: ignore cleanly */ }
            }
            return stack;
        }

        private void DeserializeInto(ItemContainer c, SavedContainer sc)
        {
            if (c == null || sc == null) return;
            c.EnsureValid();
            int min = Mathf.Min(sc.entries.Count, c.Slots.Count);
            for (int i = 0; i < min; i++)
            {
                var e = sc.entries[i];
                c.SetSlot(i, DeserializeStack(e));
            }
        }

        private void DeserializeMulti(SavedContainer sc, params ItemContainer[] containers)
        {
            if (sc == null) return;
            int idx = 0;
            for (int ci = 0; ci < containers.Length; ci++)
            {
                var c = containers[ci];
                int wantSize = ci < sc.containerSizes.Count ? sc.containerSizes[ci] : (c != null ? c.Slots.Count : 0);
                // Skip a null container's recorded entry span so the following
                // containers stay aligned with their saved entries.
                if (c == null) { idx += wantSize; continue; }
                c.EnsureValid();
                int take = Mathf.Min(wantSize, c.Slots.Count);
                for (int i = 0; i < take && idx < sc.entries.Count; i++, idx++)
                {
                    var e = sc.entries[idx];
                    c.SetSlot(i, DeserializeStack(e));
                }
            }
        }

        // ============================================================
        //                       SAVE SCHEMA
        // ============================================================
        [Serializable] private class SaveData
        {
            /// <summary>
            /// Save schema version (11.30.0). Written on every save; absent in every save
            /// made before this release, which deserializes as 0 and is treated as v1.
            ///
            /// This exists so a future format change can MIGRATE rather than guess. Until
            /// now the loader had no way to tell an old save from a corrupt one - both
            /// simply produced missing fields - so it could not react differently to them.
            /// </summary>
            public int schemaVersion;

            public SavedPlayer player;

            /// <summary>14.45.0 additive (milestone 12): true when this save
            /// was written by a dedicated server that never had a local
            /// player block to carry forward. JsonUtility deserializes a
            /// null 'player' as an all-default record - restoring THAT would
            /// teleport a later singleplayer session to a garbage pose, so
            /// the flag says "skip the player block entirely". Legacy saves
            /// omit it (false) and restore exactly as before.</summary>
            public bool localPlayerAbsent;
            // 9.57.1-dev: the cosmic clock the save was written at. The solar system is
            // regenerated at t = 0 on every load, so without this every body sat at its
            // start-of-session phase while the player's saved coordinates described where
            // they were at the END of the session — the drift that turned a planet-side
            // logout into a spawn in open space. Legacy saves read 0 and stay at t = 0.
            public double cosmicSimulationSeconds;
            // 17.13.0-dev additive research ranks. Legacy world saves omit this
            // field and therefore continue to load as an empty progression map.
            public List<ResearchRankEntry> researchRanks = new();
            public List<SavedPlacedBlock>  placedBlocks  = new();
            public List<SavedPlacedTiered> placedTiered = new();
            public List<SavedQuarry>       quarries     = new();
            public List<SavedRefuelPad>      refuelPads   = new();   // 9.36.0-dev — the ground pads
            public List<SavedDronePort>      dronePorts   = new();   // 11.9.0-dev — long-range logistics relays
            public List<SavedLootBag>        lootBags     = new();   // 14.36.0-dev — death loot bags, never expiring
            // Additive in 5.69.0: omitted by legacy saves and initialized by field default.
            public List<SavedGrid>          grids        = new();
            // 11.18.0-dev: how much has been taken out of each deep ore node. Node
            // LOCATIONS are derived from the world seed and never saved; only the
            // depletion the player caused is state. An untouched world writes an empty
            // list, so this costs nothing until the player actually mines one.
            public List<SavedDeepOre>       deepOre      = new();
            // 11.20.0-dev: Boss Relic Cores the player has ever earned. A permanent record
            // of encounters beaten, not an inventory - spending a relic on research must
            // not lock the player out of a second node needing the same one.
            public List<int>                bossRelics   = new();
            // 11.23.0-dev: air held by hammer-built station compartments. Rooms themselves
            // are re-solved from the placed pieces on load, so only the CHARGE is stored -
            // keyed by the room anchor cell, which is derived from the same pieces.
            public List<SavedStationRoom>   stationRooms = new();
            // 11.24.0-dev: cargo between worlds. A shipment in flight is real inventory
            // that has already left its origin hold, so dropping it on save would destroy
            // the player's goods with no trace.
            public List<SavedCargoFlight>   cargoFlights = new();
        }

        [Serializable] private class SavedCargoFlight
        {
            public string originPad;
            public string destinationPad;
            public string destinationBody;
            public string itemId;
            public int count;
            public List<SavedCargoManifestItem> manifest = new();
            public float remaining;
            public float total;
        }

        [Serializable] private class SavedCargoManifestItem
        {
            public string itemId;
            public int count;
        }

        [Serializable] private class SavedStationRoom
        {
            public int x, y, z;
            public float oxygenLitres;
        }

        [Serializable] private class SavedDeepOre
        {
            public string key;
            public int extracted;
        }
        [Serializable] private class SavedGrid
        {
            // Additive 14.25.0: the grid's stable network id. Saved so a grid keeps the
            // same identity across a host restart and every client reconnect - a piece is
            // addressed as (this id, cell), never as a world position, so the address
            // stays valid while the ship is moving. Empty on pre-14.25.0 saves; the host
            // mints one on load.
            public string netId = "";
            public string ownerId = "";         // 18.9.0 — grid owner playerId
            public int accessMode = 1;          // 18.9.0 — 0 Private, 1 Team, 2 Global
            public bool hasAccessMode;
            public string controlBar = "";      // 14.65.0 — Grid Control toolbar
            public string terminalGroups = "";  // 14.65.0 — player-made groups
            public Vector3 pos;
            public Quaternion rot;
            public Vector3 velocity;
            public Vector3 angularVelocity;
            public int gridSize;
            public float gravityScale;
            public bool dampenersOn = true;
            // 9.50.0-dev: active wheel runs reload parked, never restart unattended.
            public bool wheelParkingBrake;
            public float hydrogenStored;
            public float oxygenStored;
            // Additive 12.30.0: how many warp drives the last jump spent. 0 = all.
            public int warpDrivesToUse;
            // Additive 12.31.0: cosmic km so a hull saved in deep space reloads
            // after the origin re-anchors, instead of at a stale scene coordinate.
            public bool hasCosmic;
            public double cosmicX, cosmicY, cosmicZ;
            // Additive 6.81.0: logical shaft-to-shaft belt links. Old saves omit
            // the collection and continue to restore with no belts.
            public List<SavedMechanicalBelt> mechanicalBelts = new();
            // Additive 9.27.0: oxygen charge of each sealed room, keyed by the room's
            // anchor cell. Old saves omit the collection and restore as vacuum, which
            // a running Air Vent refills — no save break.
            // Additive 9.32.0: the same records also carry trapped heat and foul gas.
            public List<SavedRoomCharge> roomCharges = new();
            // Additive 9.34.0: recorded routes, in cosmic km with an optional body anchor.
            public List<SavedRoute> routes = new();
            // Additive 11.13.0: construct registry. A grid the player never named omits
            // these and restores as an unnamed vessel exactly as before.
            public string identityName = "";
            public int identityClass;
            // Additive 11.31.0: rail bogie intent (not its track cell, which is derived).
            public bool hasRailBogie;
            public bool railPowered;
            public bool railReversed;
            // Additive 11.13.0: committed orbit. `orbitElements` is
            // [a, e, inc, raan, argPe, M0, epoch]; empty means the grid is not on rails.
            public bool onRails;
            public double[] orbitElements;
            public string orbitParent = "";
            // Additive 9.35.0: armed auto-run loops. Saved on the grid because a loop is a promise the
            // *ship* made, not block state — the pad may be rebuilt out from under it and the schedule
            // should still reload, then fail honestly at its own reservation check rather than vanish.
            public List<SavedRouteLoop> loops = new();
            public List<SavedGridBlock> blocks = new();

            // ── Additive 10.1.0: the body anchor ────────────────────────────────
            // `pos` and `rot` above are scene coordinates: the celestial bodies move
            // through the scene as the system runs (orbits, origin rebases, reference-frame
            // switches), so a scene pose is only meaningful in the frame it was captured in.
            // These fields record the SAME pose relative to the body the grid was standing
            // on or orbiting, which is the pose that survives all three. The scene pose is
            // still written, and stays the restore path for a grid with no anchor and for
            // every save written before this round.
            public bool hasBodyAnchor;
            public string anchorBody;
            public float anchorLocalX; public float anchorLocalY; public float anchorLocalZ;
            /// <summary>Rotation in the anchor body's local space. Stored as the four
            /// quaternion components rather than Euler angles so the round-trip is exact
            /// and no gimbal case can flip a restored hull.</summary>
            public float anchorRotX; public float anchorRotY; public float anchorRotZ; public float anchorRotW = 1f;
        }
        [Serializable] private class SavedRoomCharge
        {
            public Vector3Int anchor;
            public float oxygenLitres;
            /// <summary>°C of waste heat the compartment has baked in, above the outside air.</summary>
            public float heatLoadC;
            /// <summary>°C of trapped exhaust stream held in the compartment air.</summary>
            public float exhaustLoadC;
        }
        [Serializable] private class SavedRoute
        {
            public string name;
            public int speedProfile;
            public int travelMode;
            public bool sceneCoordinates;
            public List<SavedWaypoint> waypoints = new();
        }

        [Serializable] private class SavedRouteLoop
        {
            public string routeName;
            public string startWaymark;
            public string endWaymark;
            public int mode;
            public int fixedRuns = 4;
            public int runsCompleted;
            public float targetCharge01 = 0.9f;
            public float targetFuel01 = 0.85f;
            public float targetHydrogen01 = 0.85f;
            public float minimumReserve01 = 0.25f;
            public float haltOnWorstBlockHurt01 = 0.25f;
            public bool stopWhenCargoFull = true;
            public bool stopWhenCargoEmpty = false;
            // Additive 18.37.0: one direction per loop end. Version zero is the two vehicle-wide flags.
            public int cargoStopModeVersion;
            public int homeCargoMode;
            public int farCargoMode;
            public bool loadCargoAtStops;
            public bool unloadCargoAtStops;
        }

        [Serializable] private class SavedWaypoint
        {
            // Cosmic positions are kilometres at solar-system scale: a float is a metre of error
            // out here, so the record keeps the double and the waypoint model never converts.
            public double xKm;
            public double yKm;
            public double zKm;
            public string bodyId;
            public string label;
            // Additive 9.35.0: the name of the waymark this point stands for, when it stands for one.
            // The position is still written as well, so a waymark whose pad was destroyed reloads as
            // the point it was last seen at rather than vanishing from somebody else's route.
            public string waymarkName;
            // Additive 9.34.0: a pinned point is stored as an offset from the body it rides, so the
            // record survives the body moving. A legacy record has no offset and loads as absolute.
            public double offXKm;
            public double offYKm;
            public double offZKm;
        }

        [Serializable] private class SavedMechanicalBelt
        {
            public Vector3Int endpointA;
            public Vector3Int endpointB;
        }
        [Serializable] private class SavedGridBlock
        {
            public string itemId;
            // Additive 11.14.0: standing climate directive on a satellite payload.
            public bool hasSatellitePayloadState;
            public int satelliteDirective;
            public int satelliteRelayUpgrade;
            // Additive 12.1.0: train schedule service and grid display configuration.
            // Legacy saves omit the flags; a restored schedule block simply starts with
            // an empty service and a restored screen with its authored defaults.
            public bool hasTrainScheduleState;
            public string trainScheduleJson = "";
            public int trainScheduleIndex;
            public bool hasRailTruckState;
            public bool truckAutoSnap = true;
            // Additive 14.37.0: which team's banner a GridBannerBlock flies.
            // Legacy saves omit the flag - and cannot contain banner blocks.
            public bool hasBannerState;
            public string bannerTeamId = "";
            // Additive 13.0.0: wheel hub tuning plus the tire bolted to its mount socket.
            // Legacy saves omit every field and restore a bare hub with authored defaults.
            public bool hasWheelHubState;
            public string wheelTireItemId = "";
            // Additive 17.39.0: one cockpit item now carries both hulls, so the shell a
            // placed cockpit wears has to travel with the block. A save written before
            // this has no flag and restores as the crawler, which is what those blocks
            // were modelled as.
            public bool hasCockpitState;
            public int cockpitShellStyle;
            // Additive 17.40.0: one Grid Window item records its pane finish here.
            // Older grid saves without a flag restore the transparent clear pane.
            public bool hasGridWindowState;
            public int gridWindowPaneStyle;
            // Additive 17.41.0: shape. Older records default to the one-cell square window.
            public int gridWindowShape;
            public int wheelMountSide;
            public int wheelSizeClass = 3;
            public bool wheelSteerable = true;
            public float wheelSuspensionStrength;
            public float wheelRestLength;
            public float wheelTravel;
            public float wheelTread01 = 1f;
            // Additive 12.4.0: steam engine boiler state. Water and fire survive a
            // reload; pressure deliberately does not - a banked fire restarting hot
            // between sessions would be a free head of steam.
            public bool hasSteamEngineState;
            public float steamEngineWater;
            public bool steamEngineFiring = true;
            // Additive 18.26.0: GridBiofarm buffers, fuel and cosmic offline clock.
            public bool hasGridBiofarmState;
            public float gridBiofarmWater;
            public float gridBiofarmOxygen;
            public float gridBiofarmFuel;
            public double gridBiofarmLastServicedAt;
            public float gridBiofarmPendingSeconds;
            // Additive 18.42.0: GridH2O2Generator internal fluid/gas buffers and overflow toggle.
            public bool hasGridH2O2State;
            public float gridH2O2Water;
            public float gridH2O2H2;
            public float gridH2O2O2;
            public bool gridH2O2VoidOverflow;
            // Additive 18.45.1: GridPortableReactor partial pellet burn timer.
            public bool hasGridReactorState;
            public float gridReactorBurnTimer;
            // 19.0.0: GridEngineWorks workbench spec + persisted Parts Bay + GridCustomEngine state.
            public bool hasEngineWorksState;
            public int ewScale;
            public int ewConfig;
            public int ewCylinders;
            public int ewBoreStroke;
            public float ewIntakeLitres;
            public int ewFuel;
            public float ewCompression;
            public int ewCooling;
            public bool ewAllowAirFallback;
            public bool ewRunning;
            public string ewPartsBayJson = "";
            public bool hasCustomEngineState;
            public string ceSpecJson = "";
            public string ceInstanceId = "";
            public bool ceRunning;
            public bool ceOutOfFuel;
            public float ceFuelBufferL;
            public float ceCoolantBufferL;
            public float ceCasingC;
            public bool ceThermalTrip;
            public bool hasGridDisplayState;
            public int gridDisplayKind;
            public int gridDisplaySource;
            public string gridDisplayCustomText = "";
            public Vector3Int gridPos;
            public bool isPrecision;
            public Vector3Int precisionPos;
            public Vector3Int precisionHostPos;
            public Quaternion localRotation;
            // Exact block pose (present in saves written from game 6.14.0-dev on).
            public bool hasLocalPose;
            public Vector3 localPosition;
            public float currentHP;
            // Cosmetic paint finish id (byte). 0 = none / legacy unpainted.
            public int paintFinish;
            public bool enabled = true;
            public bool hasShapeVariant;
            public int shapeVariant;
            public string customName;
            public bool cryobedClaimed;
            public float cryobedOxygen;
            // Additive grid-tank state. Legacy saves leave these flags false and
            // preserve prefab defaults; current saves retain type, amount, and mode.
            // Additive gas-vent state (9.32.0). Legacy saves leave the flag false and the
            // vent restores from its prefab default: louvres open, counter at zero.
            // Additive engine combustion-air policy (9.32.0). A legacy save has no flag and
            // the engine keeps its forgiving default: fall back to free air on a dry line.
            public bool hasEngineAirModeState;
            public bool engineAirFallback = true;
            public bool hasGasVentState;
            public bool gasVentOpen = true;
            public float gasVentDumped;
            public bool hasFlareStackState;
            public bool flareStackOpen = true;
            public bool flareStackRecovery;
            public float flareStackGasDumped;
            public float flareStackLiquidDumped;
            // Additive ventilation tuning (9.33.0). A legacy save has no flag, and every unit
            // keeps its prefab default, which is what it behaved as before the option existed.
            public bool hasVentilationScaleState;
            public bool ventilationAutoScale = true;
            public float ventilationSupplyFlow;
            public bool hasGasTankState;
            public int gasTankType;
            public float gasTankStored;
            public int gasTankMode;
            public bool hasLiquidTankState;
            public int liquidTankType;
            public float liquidTankStored;
            public int liquidTankMode;
            // Additive fluid-heat state (21.7.0). Legacy saves leave the flag false and the
            // tank seeds itself to ambient, which is exactly how it behaved before heating.
            public bool hasLiquidTankHeatState;
            public float liquidTankTemperatureC;
            public bool liquidTankHeaterEnabled;
            // Additive grid-battery state. Stored charge is required for autonomous
            // dampeners to hold a restored ship still before a generator spins up.
            // Additive heat-shield ablator charge. Legacy saves leave the flag false and
            // keep the prefab's full charge, so old ships are never restored pre-burnt.
            public bool hasHeatshieldState;
            public float heatshieldAblator;
            public bool hasGridBatteryState;
            public float gridBatteryStoredWh;
            public int gridBatteryMode;
            public bool hasWarpDriveState;
            public float warpStoredWh;
            public bool hasWarpGateState;
            public float warpGateCharge01;
            public float warpGateCooldown01;
            public int warpGatePairingCode;
            public bool warpRecharging;
            public float warpCooldown01;
            // Additive gearbox setting state. The exact free-form ratio is the
            // authoritative player choice; selectedGear preserves legacy UI slots.
            public bool hasGearboxState;
            public float gearboxRatio;
            public int gearboxSelectedGear;
            public SavedContainer container;
            public SavedPlacedBlock runtime;
        }
        [Serializable] private class SavedPlayer
        {
            public Vector3 pos; public float rotY;
            // Real-space (7.13.0): cosmic position + reference frame so logging out in
            // deep space / high orbit restores exactly where the player was. Legacy saves
            // omit these (0 + null) and restore through the old scene-anchored path.
            public double cosmicPosX; public double cosmicPosY; public double cosmicPosZ;
            public string frameBody;
            // Body-anchored position (9.57.1-dev). `pos` above is a SCENE coordinate, and the
            // scene origin is re-anchored as the world runs — so it is only valid in the
            // frame it was captured in. This is the same position stored relative to the
            // frame body's own transform, which is what actually survives a reload (the same
            // construction the world spawn has used since 9.2.0). Legacy saves omit it:
            // hasAnchor stays false and the loader falls back to the scene coordinate, then
            // to the bed/world spawn.
            public bool hasAnchor;
            public string anchorBody;
            public float anchorLocalX; public float anchorLocalY; public float anchorLocalZ;
            public SavedContainer container;
            // Additive in 6.22.1: two dedicated jetpack equipment slots.
            // Legacy saves leave this null and restore with empty slots.
            public SavedContainer jetpackSlots;
            // Additive in 6.23.1: sealed helmet + oxygen tank equipment slots.
            public SavedContainer helmetSlots;
            public SavedContainer oxygenTankSlots;
            // Additive armor equipment slot. Legacy saves omit this and keep an
            // empty armor slot; upgraded armor retains its packed durability state.
            public SavedContainer armorSlots;
            public SavedContainer instrumentSlots;
            public int activeHotbarIndex;
            // Additive 14.38.0: the player's claimed bed/linked spawn. Part of
            // the per-player record so a guest's bed survives a rejoin - the
            // unfinished half of milestone 8(c). Legacy records omit it (false)
            // and change nothing.
            public bool hasBedSpawn;
            public Vector3 bedSpawnPos;
            // Additive linked-spawn kind. Legacy records default to false so
            // cryobed-specific wake paths keep their prior behavior.
            public bool bedSpawnIsOrdinaryBed;
            // Additive 17.21.0-dev: per-player research ranks so guest research
            // persists across sessions and merges when Team Shared Research is enabled.
            public List<ResearchRankEntry> researchRanks;
        }
        [Serializable] private class SavedPlacedBlock
        {
            public string itemId;
            // Additive 14.69.0: stable placer identity for map ownership telemetry.
            // Empty in legacy saves is intentionally displayed as legacy/unowned.
            public string ownerId = "";
            // Additive 18.9.0: static block access mode (0 Private, 1 Team, 2 Global).
            public int accessMode = 1;
            public bool hasAccessMode;
            // Additive 14.30.0: beacon identity and sharing (milestone 10). One
            // payload serves both beacon blocks - the grid Beacon rides it inside
            // SavedGridBlock.runtime, the stationary radar tower rides it here
            // directly. Legacy saves omit the flag; their beacons are stamped
            // host-owned, do-not-share on restore, which fails closed.
            public bool hasBeaconState;
            public string beaconId = "";
            public string beaconOwner = "";
            public string beaconName = "";
            public int beaconShare;
            public float beaconRange;
            public bool beaconOn = true;

            // Additive 14.31.0: beacon colour. Its own presence flag, because a
            // 14.30.0 payload deserializes the RGB floats as zero and black is
            // a legal colour - the flag is what distinguishes "unset" from it.
            public bool hasBeaconColor;
            public float beaconColorR = 1f;
            public float beaconColorG = 1f;
            public float beaconColorB = 1f;

            // Additive 14.38.0: bed ownership (per-player bed spawns). Legacy
            // saves omit the flag; their beds restore explicitly UNOWNED and
            // stay claimable by anyone - an old save never locks anyone out.
            public bool hasBedState;
            public string bedOwnerId = "";
            // Additive 14.39.0: mass-storage Security Block. Rides the factory-
            // runtime seam, so MachineSync replicates a live mode change and the
            // save carries owner + mode. Legacy saves cannot contain the block.
            public bool hasSecurityState;
            public string securityOwnerId = "";
            public int securityMode = 1; // 0 Private, 1 Team (default), 2 Global
            // 14.40.0 additive: wireless team-share checkbox (legacy saves → false)
            public bool securityWirelessShare;
            // 14.40.0 additive: NAS / drawer-controller network fill priority.
            public bool hasStoragePriority;
            public int storagePriority;
            // 14.41.0 additive: External Storage bridge access mode
            // (0 Insert+Extract, 1 Extract only, 2 Insert only). Priority rides
            // the hasStoragePriority seam above; legacy saves omit both flags.
            public bool hasExternalStorageMode;
            public int externalStorageMode;
            // 14.43.0 additive: Server Controller auto-craft queue (JSON).
            // Legacy saves omit the flag and start with an empty queue.
            public bool hasAutoCraftState;
            public string autoCraftJson = "";
            // 14.44.0 additive: importer/exporter item filter (mode + ids)
            // and the exporter's keep-stocked target. Legacy saves omit the
            // flags and keep their in-prefab defaults.
            public bool hasItemFilter;
            public int itemFilterMode;
            public List<string> itemFilterIds = new();
            public bool hasExporterStock;
            public int exporterStockTarget;
            // Additive 11.24.0: interplanetary cargo pad identity/routing; 18.23.0 adds saved handoff mode.
            public bool hasCargoPad;
            public string cargoPadName = "";
            public int cargoPadRole;
            public int cargoPadHandoff;
            public string cargoPadDestination = "";
            public string cargoPadBody = "";
            // Additive 11.15.0: rail station identity/role and switch routing.
            public bool hasRailStation;
            public string railStationName = "";
            public int railStationRole;
            public bool hasRailSwitch;
            public int railSwitchSelection;
            // Additive 11.41.0: player-set points vs the straight-through default.
            public bool railPointsSetByPlayer;
            // Additive 12.1.0: stationary display screen configuration. Legacy saves omit
            // the flag and the housing keeps its authored defaults.
            public bool hasWaterTowerState;
            public float waterTowerStored;
            public bool hasDisplayState;
            public int displayKind;
            public int displaySource;
            public string displayCustomText = "";
            // Additive 12.39.0-dev: portal controller identity and cycle position.
            // A portal's name/code is the player's addressing scheme across worlds —
            // losing it on reload would sever every route the player memorised.
            public bool hasPortalState;
            public string portalName = "";
            public string portalCode = "";
            // 12.40.0-dev additive portal-network routing state. Older saves leave
            // these empty and receive a fresh endpoint id during restore.
            public string portalEndpointId = "";
            public string portalEndpointLabel = "";
            public string portalDestinationId = "";
            public float portalCharge01;
            public float portalCooldown01;
            public Vector3 pos; public Quaternion rot; public float rotY;
            // Additive body anchor (9.58.2-dev). A placed block stands on a celestial body,
            // and that body moves through the scene as the system runs (orbits, rebases,
            // frame switches), so the scene coordinate above is only meaningful in the frame
            // it was captured in. The anchor is the frame-independent position the loader
            // prefers; `pos` stays as the fallback and as the diagnostic. Legacy saves have
            // hasBodyAnchor false and restore exactly as they did.
            public bool hasBodyAnchor;
            public string anchorBody;
            public float anchorLocalX; public float anchorLocalY; public float anchorLocalZ;
            public int hp;
            public SavedContainer container;
            public string customName;
            public bool cryobedClaimed;
            // Cosmetic paint finish id (byte). 0 = none / legacy unpainted.
            public int paintFinish;
            // World GasTank bulk contents (additive).
            public int gasType;
            public float gasStoredAmount;
            public int gasSelectedType;
            // World PowerBattery bulk charge (additive). Legacy saves leave
            // hasBatteryCharge false and the block keeps its prefab charge.
            public bool hasBatteryCharge;
            public float batteryCharge;
            // Additive gas-state guard (14.34.0): gas fields always existed but
            // moved into the runtime seam; the flag lets a runtime payload apply
            // them without a legacy payload zeroing somebody's tank.
            public bool hasGasState;
            // Power cable shape (14.34.0). Legacy saves leave hasCableShape
            // false and the cable reloads as its prefab default (straight) -
            // exactly the old behaviour, now only for old files.
            public bool hasCableShape;
            public int cableVariant;
            public int cableLength;
            // Liquid / gas pipe shape (21.2.0). Its own flag for the same reason as the
            // cable above, and one stronger: Straight, 1 m and Liquid are all legal values,
            // so without a flag an entry written before this round would look like it had
            // claimed them. Legacy entries reload as the prefab default.
            public bool hasPipeShape;
            public int pipeVariant;
            public int pipeLength = 1;
            public int pipeFamily;
            // Additive pipe cargo (21.7.1). A pipe's carried liquid or gas is resolved by the
            // shared ticker and was never saved, so a reload left every run dry until the
            // ticker found a source again: glass runs went blank, gauges zeroed, and the
            // service-tinted hardware fell back to the default colour on every joint. Legacy
            // saves leave the flag false and the pipe simply re-resolves from its source.
            public bool hasPipeCargo;
            public bool pipeCargoIsGas;
            public int pipeCargo;
            // Team banner (14.37.0). Legacy saves leave hasBannerState false
            // - which is fine, because no legacy save can contain a banner.
            public bool hasBannerState;
            public string bannerTeamId = "";
            // Additive native liquid persistence. Legacy saves leave the flags false and
            // keep prefab defaults, while new saves retain tank contents and pump buffers.
            public bool hasFluidTankState;
            public int fluidTankType;
            public float fluidTankLitres;
            public bool hasFluidPumpState;
            public int fluidPumpType;
            public float fluidPumpLitres;
            // Wind turbine part condition (0..100). 0 = "not set" (legacy saves)
            // and restores as factory-new. Only written for WindTurbinePart blocks.
            public float windCondition;
            // Additive/backward-compatible conveyor shape state. Legacy saves leave
            // hasExplicitConveyorShape false and rebuild normal straight/corner topology.
            public bool hasExplicitConveyorShape;
            public int conveyorShape;
            // Additive Factory Foundations runtime state. Legacy saves leave these
            // collections empty and machines resume from their restored containers.
            public List<SavedTransportItem> conveyorItems = new();
            public List<SavedTransportItem> chuteItems = new();
            public SavedMachineState machine;
            // Additive 9.57.0-dev: the live process + fluid state of a processing machine
            // (batch in progress, locked recipe, every tank it owns, machine-specific
            // numbers). Null for every other block, and null in every save written before
            // this round — a machine with no record restores empty and idle, exactly as it
            // did before this field existed, which is why no save schema bump is needed.
            public VoxelEngine.Crafting.MachineProcessState machineProcess;
            // Funnel state (mode + buffered items). Null for non-funnel blocks.
            public SavedFunnelState funnelState;
            // Splitter state (buffer + round-robin cursor). Null for non-splitter blocks.
            public SavedSplitterState splitterState;
            // Screen block config (GridScreenBlock display mode, sources, appearance). Null = no screen data.
            public SavedScreenConfig screenConfig;
            // Lighting config for GridLightBlock / LEDStrip. Null = not a configurable light.
            public SavedLightingConfig lightingConfig;
            // Variable engine service ports (color-coded "connect from anywhere").
            // Null for every block except maritime engines that carry player-installed
            // ports. Additive — legacy saves leave it null and engines keep their
            // authored ports exactly as before.
            public SavedMaritimePorts maritimePorts;
            // Defense runtime (turret ammo / filter / autoMode / fuel buffer). Null for
            // non-defense blocks. Additive — legacy saves leave it null.
            public SavedDefenseState defenseState;
            // Machine I/O face config (14.14.0). hasPortConfig guards the restore -
            // JsonUtility materializes empty lists, never null ones.
            public bool hasPortConfig;
            public List<SavedFacePort> facePorts = new();
            // Armor Upgrade Station process state. Inputs are stored in `container`; this
            // additive record only resumes elapsed time after those inputs restore.
            public SavedArmorUpgradeStationState armorUpgradeStationState;
            // Asphalt road wear (9.41.0). Written per block even though wear is a per-RUN number,
            // because run identity is session-scoped and a strip can merge or split between the
            // save and the load; on restore the run takes the worst value any of its cells reported.
            // Additive — legacy saves leave hasRoadWear false and the road restores brand new.
            public bool hasRoadWear;
            public float roadWear;
            // 9.48.0-dev: per-cell labels preserve names across load order, splits and merges.
            public string roadNetworkName;
            // Water-crossing structure (9.44.1-dev). Additive: legacy saves leave hasBridgeSpan
            // false and a restored deck cell classifies itself from the ground beneath it, exactly
            // as a freshly paved one does. Only the structure KIND and how far open it was need
            // storing — the deck level is already baked into `pos`, and the piers are rebuilt from
            // the clearance, so neither is state.
            public bool hasBridgeSpan;
            public int bridgeStructure;
            public float bridgeOpen;
            // 9.49.0-dev: absent manual flag means automatic for legacy saves.
            // Optional command preserves swing direction and manual-open ownership on reload.
            public bool bridgeManualControl;
            public bool hasBridgeCommand;
            public bool bridgeWantsOpen;
            public bool bridgeAutoOwned;
        }
        [Serializable] private class SavedArmorUpgradeStationState
        {
            public bool isUpgrading;
            public float elapsedSeconds;
            public float totalSeconds;
        }
        [Serializable] private class SavedDefenseState
        {
            public int filter;          // TargetFilter flags
            public bool autoMode = true;
            public int ammo;            // Auto Turret magazine count
            public float fuelSeconds;   // Flamethrower continuous fuel buffer
            public bool preferAerial = true; // Anti-Air aerial-only mode (additive)
            public bool hasPreferAerial;     // legacy saves leave this false
            public bool conserveAmmo;        // additive ammo policy
            public int reserveStock;         // additive reserve units
            public int minStock;             // additive logistics resupply target (18.46.0)
            public bool hasAmmoPolicy;       // legacy saves leave false
            public float engagementRange;    // additive engagement range
            public float firingArcDegrees;   // additive firing arc
            public bool hasEngagement;       // legacy saves leave false
        }
        [Serializable] private class SavedMaritimePorts
        {
            public List<SavedVariablePort> ports = new();
        }
        [Serializable] private class SavedVariablePort
        {
            public int service;
            public Vector3 localPos;
            public Vector3 localOutward;
        }
        [Serializable] private class SavedFunnelState
        {
            public string mode; // "Import" or "Export"
            public System.Collections.Generic.List<SavedTransportItem> bufferItems = new System.Collections.Generic.List<SavedTransportItem>();
        }
        [Serializable] private class SavedSplitterState
        {
            public int roundRobinIndex;
            public string routingMode;
            public System.Collections.Generic.List<string> outputFilterItemIds = new System.Collections.Generic.List<string>();
            public System.Collections.Generic.List<SavedTransportItem> bufferItems = new System.Collections.Generic.List<SavedTransportItem>();
        }
        /// <summary>
        /// A saved page name, or the block's current page when the name is missing - which
        /// is every save written before 17.36.0-dev - or no longer exists in the enum.
        /// </summary>
        private static VoxelEngine.GridSystem.ScreenDataMode ParseScreenPage(
            string saved, VoxelEngine.GridSystem.ScreenDataMode fallback)
        {
            if (string.IsNullOrEmpty(saved)) return fallback;
            try
            {
                return (VoxelEngine.GridSystem.ScreenDataMode)System.Enum.Parse(
                    typeof(VoxelEngine.GridSystem.ScreenDataMode), saved);
            }
            catch
            {
                return fallback;
            }
        }

        [Serializable] private class SavedScreenConfig
        {
            public string dataMode;
            public string customText;
            // TeamBanner mode (14.37.0). Legacy saves omit it -> "".
            public string bannerTeamId = "";
            public float textColorR;
            public float textColorG;
            public float textColorB;
            public int borderStyle;
            public int fontStyle;
            // 17.36.0-dev split layout. Legacy saves omit them -> single page, default panes.
            public int splitMode;
            public string splitPageA;
            public string splitPageB;
            public string splitPageC;
            public string splitPageD;
            // Additive 17.40.0-dev page options; missing legacy fields use neutral defaults.
            public string manifestTitle = "";
            public int powerGraphPanels = 3;
            public bool showBatteryPowerRates;
            // Source positions stored as comma-separated strings for JSON compatibility
            public string sourcePositionsX;
            public string sourcePositionsY;
            public string sourcePositionsZ;
            public string sourceInstanceIds;
        }
        [Serializable] private class SavedLightingConfig
        {
            public bool hasGridLight;
            public float lightColorR;
            public float lightColorG;
            public float lightColorB;
            public float lightRange;
            public float lightSpotAngle;
            public float lightIntensity;
            public string lightType;
            public float lightWattsDraw;
            public bool lightMotionActivated;
            public float lightMotionRadius;
            public float lightMotionGraceSeconds;

            public bool hasLedStrip;
            public float ledColorR;
            public float ledColorG;
            public float ledColorB;
            public float ledBrightness;
            public float ledLength;
            public int ledSegmentCount;
            public float ledStripWidth;
            public float ledOffsetX;
            public float ledOffsetY;
            public float ledOffsetZ;
            public bool ledShowSegments;
            public string ledMode;
            public float ledAnimSpeed;
            public bool ledMotionActivated;
            public bool ledMotionChaseOnActivation;
            public float ledMotionRadius;
            public float ledMotionGraceSeconds;
            public float ledWattsDraw;
        }
        [Serializable] private class SavedTransportItem
        {
            public string itemId;
            public int count;
            public float progress;
            public float lateralOffset;
        }
        // Machine I/O face config (power/data/fluid/gas ports). Additive 14.14.0 -
        // this was never persisted before, so player port edits vanished on reload
        // AND never replicated. Legacy saves leave hasPortConfig false and machines
        // keep their prefab-authored faces exactly as before.
        [Serializable] private class SavedFacePort
        {
            public int face; public int direction; public int networkType; public bool enabled;
        }
        [Serializable] private class SavedMachineState
        {
            public string recipeId;
            public float progressSeconds;
            public bool userEnabled;
        }
        [Serializable] private class SavedPlacedTiered
        {
            public string family; public int tier;
            public Vector3 pos;   public Quaternion rot; public float rotY;
            public int hp;
            // 17.26.0-dev - the frame-independent pose, exactly like SavedPlacedBlock and
            // SavedGrid have always had. A tiered piece used to carry ONLY the raw scene
            // coordinate, which is valid in the session that wrote it and nowhere else:
            // the floating origin re-anchors between sessions, so a hammered-up base came
            // back kilometres from where it was built - or not at all.
            public bool hasBodyAnchor;
            public string anchorBody;
            public float anchorLocalX, anchorLocalY, anchorLocalZ;
            // Additive 14.69.0: stable placer identity; empty is a legacy piece.
            public string ownerId = "";
            // Code lock (13.17.0; ids since 14.0.0 - pre-release schema change,
            // per-player authorization keyed by player id).
            public bool hasCodeLock; public string lockCode;
            public bool lockLocked;  public List<string> lockAuthorizedIds;
        }
        [Serializable] private class SavedContainer
        {
            public List<SavedStack> entries = new();
            public List<int>        containerSizes = new();   // for multi-container blocks
            // Advanced port config for chests (per-face direction + item filters).
            // Null/empty for blocks that don't carry one — fully backward compatible.
            public VoxelEngine.Transport.ItemPortSnapshot chestPort;
        }
        [Serializable] private class SavedStack
        {
            public string itemId; public int count; public int durability;
            // Secondary per-instance pool (additive, save-compatible — legacy saves
            // deserialize as 0). Hybrid jetpacks store their power cell (Wh) here.
            public int charge;
            // Additive bucket/liquid payload. A filled bucket must remember whether it
            // carries water or crude oil across save/load.
            public bool hasLiquidPayload;
            public int liquidPayloadType;
            // 14.40.0: storage disks carry their whole DiskData (stored item
            // ledger) as a JSON payload, so a disk pulled out of a NAS keeps
            // its contents through save/load and chest transport.
            public bool hasDiskPayload;
            public string diskDataJson = "";
            // 14.43.0 additive: encoded crafting pattern payload. itemId holds
            // the stable blank-pattern id; the loader rebuilds the clone.
            public bool hasPatternPayload;
            public string patternRecipeId = "";
            public string patternOutputItemId = "";
            // 19.0.0: custom engine assembly payload (full EngineWorksSpec + EngineScale).
            public bool hasCustomEnginePayload;
            public string customEngineJson = "";
            public bool isPackedDrawer;
            public string packedOriginalItemId;
            public string drawerInstanceId;
            public string drawerStoredItemId;
            public int drawerStoredCount;
            // Non-recursive: JsonUtility cannot serialise SavedStack-in-SavedStack
            // (depth limit 10). Upgrades are a flat item list.
            public List<SavedUpgradeStack> drawerUpgrades = new();
        }
        [Serializable] private class SavedUpgradeStack
        {
            public string itemId; public int count; public int durability; public int charge;
        }
        // ── Static refuel pads (9.36.0-dev) ───────────────────────────────────
        // The pad has no block identity of its own in the save format — it is a world block, placed and
        // destroyed by the block system, and it lives at a position. So its own state (what the player
        // named it, what it draws, whether it is switched on) is stored by position and re-bound on load
        // by proximity, exactly the way a quarry's depth is. A pad that was destroyed therefore loses its
        // name and does not resurrect a ghost record, which is the same rule the waymark model runs on.
        private void SaveRefuelPads(SaveData save)
        {
            var pads = FindObjectsByType<VoxelEngine.Navigation.StaticRefuelPad>(FindObjectsInactive.Exclude);
            foreach (var pad in pads)
            {
                if (pad == null) continue;
                save.refuelPads.Add(new SavedRefuelPad
                {
                    pos = pad.transform.position,
                    rot = pad.transform.rotation,
                    rotY = pad.transform.eulerAngles.y,
                    waymarkName = pad.SavedName,
                    enabled = pad.enabled,
                    powerWatts = pad.powerWatts,
                    litresPerSecond = pad.litresPerSecond,
                    itemSlotsPerSecond = pad.itemSlotsPerSecond,
                    // Key names kept from the first cut of the pad (additive-key rule): what they hold now
                    // is the pad's own tank, which the base fills through the pipe graph.
                    drumLitres = pad.TankLitres,
                    drumType = (int)pad.TankType,
                    // The drum's contents and its six port faces ride this entry, the way a quarry's output
                    // rides `SavedQuarry.outputContainer`. The pad's two fluid/gas nodes do NOT need to be
                    // listed here at all: they are a world `WaterTank` and a world `GasTank` on a placed
                    // block, and `SavedPlacedBlock` already persists both — one owner per number.
                    drumContainer = CapturePadDrum(pad)
                });
            }
        }

        private void RestoreRefuelPads(SaveData save)
        {
            if (save.refuelPads == null || save.refuelPads.Count == 0) return;
            var pads = FindObjectsByType<VoxelEngine.Navigation.StaticRefuelPad>(FindObjectsInactive.Exclude);
            foreach (var sp in save.refuelPads)
            {
                VoxelEngine.Navigation.StaticRefuelPad best = null;
                float bestDist = 2f;                          // same tolerance the quarry restore uses
                foreach (var pad in pads)
                {
                    if (pad == null) continue;
                    float d = Vector3.Distance(pad.transform.position, sp.pos);
                    if (d < bestDist) { bestDist = d; best = pad; }
                }
                if (best == null) continue;                   // pad gone: its waymark simply is not any more
                best.enabled = sp.enabled;
                best.powerWatts = sp.powerWatts;
                best.litresPerSecond = sp.litresPerSecond;
                best.itemSlotsPerSecond = sp.itemSlotsPerSecond;
                best.RestoreFromSave(sp.waymarkName);
                best.RestoreTank(sp.drumLitres, (VoxelEngine.Items.LiquidType)sp.drumType);
                best.EnsureBuffersPublic();
                if (sp.drumContainer != null)
                {
                    DeserializeInto(best.Drum, sp.drumContainer);
                    RestorePortSnapshot(best.gameObject, sp.drumContainer);
                }
            }
        }

        [Serializable] private class SavedQuarry
        {
            public Vector3 pos; public Quaternion rot; public float rotY;
            public int currentDepth; public int cursorX; public int cursorZ;
            public int phase; public int rangeLvl; public int speedLvl; public int effLvl; // upgrade levels
            public SavedContainer outputContainer;
        }

        // ── Interplanetary cargo (11.24.0-dev) ────────────────────────────────
        // Each manifest line is saved by ITEM ID rather than by reference, so mixed
        // shipments survive the item database being rebuilt. Empty manifest fields keep
        // older single-item flight saves loadable.
        private void SaveCargoFlights(SaveData save)
        {
            var flights = VoxelEngine.Transport.CargoFlightRegistry.Flights;
            for (int i = 0; i < flights.Count; i++)
            {
                var flight = flights[i];
                if (flight == null || flight.Manifest == null || flight.Count <= 0) continue;
                var entry = new SavedCargoFlight
                {
                    originPad = flight.OriginPad,
                    destinationPad = flight.DestinationPad,
                    destinationBody = flight.DestinationBody,
                    remaining = flight.Remaining,
                    total = flight.Total,
                };
                for (int m = 0; m < flight.Manifest.Count; m++)
                {
                    var cargo = flight.Manifest[m];
                    if (cargo == null || cargo.Item == null || cargo.Count <= 0) continue;
                    entry.manifest.Add(new SavedCargoManifestItem { itemId = cargo.Item.itemId, count = cargo.Count });
                }
                if (entry.manifest.Count == 0) continue;
                entry.itemId = entry.manifest[0].itemId; // 11.24 single-item field remains loadable
                entry.count = entry.manifest[0].count;
                save.cargoFlights.Add(entry);
            }
        }

        private void RestoreCargoFlights(SaveData save)
        {
            VoxelEngine.Transport.CargoFlightRegistry.Clear();
            if (save.cargoFlights == null || save.cargoFlights.Count == 0) return;

            var restored = new List<VoxelEngine.Transport.CargoFlight>(save.cargoFlights.Count);
            foreach (var entry in save.cargoFlights)
            {
                if (entry == null) continue;
                var flight = new VoxelEngine.Transport.CargoFlight
                {
                    OriginPad = entry.originPad,
                    DestinationPad = entry.destinationPad,
                    DestinationBody = entry.destinationBody,
                    Remaining = entry.remaining,
                    Total = entry.total,
                };
                if (entry.manifest != null && entry.manifest.Count > 0)
                {
                    foreach (var cargo in entry.manifest)
                    {
                        if (cargo == null || cargo.count <= 0 || string.IsNullOrEmpty(cargo.itemId)) continue;
                        if (_itemById.TryGetValue(cargo.itemId, out var item) && item != null)
                            flight.Manifest.Add(new VoxelEngine.Transport.CargoManifestItem(item, cargo.count));
                        else Debug.LogWarning("[WorldState] Cargo manifest referenced unknown item '" + cargo.itemId + "'.");
                    }
                }
                else if (entry.count > 0 && !string.IsNullOrEmpty(entry.itemId)
                    && _itemById.TryGetValue(entry.itemId, out var legacyItem) && legacyItem != null)
                {
                    flight.Manifest.Add(new VoxelEngine.Transport.CargoManifestItem(legacyItem, entry.count));
                }

                if (flight.Count > 0) restored.Add(flight);
                else Debug.LogWarning("[WorldState] Cargo flight had no restorable manifest and was skipped.");
            }

            VoxelEngine.Transport.CargoFlightRegistry.Restore(restored);
        }

        // ── Station room air (11.23.0-dev) ────────────────────────────────────
        // Only the CHARGE is saved. The rooms themselves are a pure function of which
        // station pieces exist, and those are already saved as placed blocks, so storing
        // the geometry too would be a second copy that could disagree with the first.
        private void SaveStationRooms(SaveData save)
        {
            var rooms = VoxelEngine.Pressure.StationRoomSolver.Rooms;
            for (int i = 0; i < rooms.Count; i++)
            {
                var room = rooms[i];
                if (room == null || room.OxygenLitres <= 0f) continue;
                save.stationRooms.Add(new SavedStationRoom
                {
                    x = room.Anchor.x,
                    y = room.Anchor.y,
                    z = room.Anchor.z,
                    oxygenLitres = room.OxygenLitres,
                });
            }
        }

        private void RestoreStationRooms(SaveData save)
        {
            // Always clear first: a stale solve from a previous world would otherwise
            // leave its compartments pressurised in this one.
            VoxelEngine.Pressure.StationRoomSolver.Clear();
            if (save.stationRooms == null || save.stationRooms.Count == 0) return;

            var charges = new Dictionary<Vector3Int, float>(save.stationRooms.Count);
            foreach (var entry in save.stationRooms)
            {
                if (entry == null || entry.oxygenLitres <= 0f) continue;
                charges[new Vector3Int(entry.x, entry.y, entry.z)] = entry.oxygenLitres;
            }

            // Deferred by a frame: the station pieces are restored as placed blocks by the
            // same load, and a solve that ran now would find an empty world and produce no
            // rooms for the charges to land in.
            StartCoroutine(ApplyStationChargesNextFrame(charges));
        }

        private System.Collections.IEnumerator ApplyStationChargesNextFrame(
            Dictionary<Vector3Int, float> charges)
        {
            yield return null;
            VoxelEngine.Pressure.StationRoomSolver.Solve();
            VoxelEngine.Pressure.StationRoomSolver.ApplyCharges(charges);
        }

        // ── Deep ore depletion (11.18.0-dev) ──────────────────────────────────
        // Deliberately the smallest possible save surface for a finite resource. A node's
        // position, material and capacity are all pure functions of the world seed, so the
        // only thing worth storing is what the player removed.
        private void SaveDeepOre(SaveData save)
        {
            foreach (var kv in VoxelEngine.Generation.DeepOreField.ExtractionState)
            {
                if (kv.Value <= 0) continue;
                save.deepOre.Add(new SavedDeepOre { key = kv.Key, extracted = kv.Value });
            }
        }

        private void RestoreDeepOre(SaveData save)
        {
            // Always clear, even when the save has no entries: a stale field left over from
            // a previous world would otherwise show its depletion in the new one.
            VoxelEngine.Generation.DeepOreField.ClearExtractionState();
            if (save.deepOre == null || save.deepOre.Count == 0) return;

            var restored = new List<KeyValuePair<string, int>>(save.deepOre.Count);
            foreach (var entry in save.deepOre)
            {
                if (entry == null || string.IsNullOrEmpty(entry.key) || entry.extracted <= 0) continue;
                restored.Add(new KeyValuePair<string, int>(entry.key, entry.extracted));
            }
            VoxelEngine.Generation.DeepOreField.LoadExtractionState(restored);
        }

        // ── Drone ports (11.9.0-dev) ──────────────────────────────────────────
        // Same model as the refuel pad: a world block with no save identity of its own, so its
        // state is stored by position and re-bound on load by proximity. What matters here is
        // the IN-FLIGHT manifest: the cargo left the source chests at takeoff, so if a save
        // caught a drone mid-air and we dropped the manifest, those items would be destroyed by
        // the reload. The flight is therefore saved and resumed exactly where it was.
        [Serializable] private class SavedLootBag
        {
            public string id;
            public string ownerId;
            public string ownerName;
            public Vector3 pos;
            public string json;   // slot-indexed stack payload (bag's own format)
        }

        // 14.36.0 - death loot bags persist until collected: a crash or a quit
        // between death and recovery must never cost the run.
        private void SaveLootBags(SaveData save)
        {
            foreach (var bag in VoxelEngine.Items.DeathLootBag.All)
            {
                if (bag == null) continue;
                save.lootBags.Add(new SavedLootBag
                {
                    id = bag.BagId,
                    ownerId = bag.OwnerId,
                    ownerName = bag.OwnerName,
                    pos = bag.transform.position,
                    json = bag.ToPayloadJson()
                });
            }
        }

        private void RestoreLootBags(SaveData save)
        {
            if (save.lootBags == null) return;   // legacy save: no bags, nothing to do
            foreach (var sb in save.lootBags)
            {
                if (sb == null || string.IsNullOrEmpty(sb.id)) continue;
                VoxelEngine.Items.DeathLootBag.SpawnExisting(sb.id, sb.ownerId, sb.ownerName, sb.pos, sb.json);
            }
        }

        private void SaveDronePorts(SaveData save)
        {
            var ports = FindObjectsByType<VoxelEngine.Transport.DronePort>(FindObjectsInactive.Include);
            foreach (var port in ports)
            {
                if (port == null) continue;
                var saved = new SavedDronePort
                {
                    pos = port.NetworkPosition,
                    portName = port.portName,
                    showDrone = port.showDrone,
                    heavyLiftMode = port.heavyLiftMode,
                    linkRange = port.linkRange,
                    payloadPerTrip = port.payloadPerTrip,
                    droneSpeed = port.droneSpeed,
                    speedLevel = port.speedLevel,
                    capacityLevel = port.capacityLevel,
                    tripsCompleted = port.TripsCompleted,
                    itemsDelivered = port.ItemsDelivered,
                    hasBatteryState = true,
                    batteryWh = port.BatteryWh,
                    cargoItemId = port.CargoItem != null ? port.CargoItem.itemId : "",
                    cargoCount = port.CargoCount,
                    flightRemaining = port.FlightRemaining,
                    flightTotal = port.FlightTotal,
                    partnerPos = port.CurrentPartner != null ? port.CurrentPartner.NetworkPosition : Vector3.zero,
                    hasPartner = port.CurrentPartner != null,
                    cargoManifest = new List<SavedDroneCargo>()
                };
                foreach (var cargo in port.CargoManifest)
                    saved.cargoManifest.Add(new SavedDroneCargo { itemId = cargo.item.itemId, count = cargo.count });
                save.dronePorts.Add(saved);
            }
        }

        private void RestoreDronePorts(SaveData save)
        {
            if (save.dronePorts == null || save.dronePorts.Count == 0) return;
            var ports = FindObjectsByType<VoxelEngine.Transport.DronePort>(FindObjectsInactive.Include);

            foreach (var sp in save.dronePorts)
            {
                VoxelEngine.Transport.DronePort best = null;
                float bestDist = 2f;                      // same tolerance the pad restore uses
                foreach (var port in ports)
                {
                    if (port == null) continue;
                    float d = Vector3.Distance(port.NetworkPosition, sp.pos);
                    if (d < bestDist) { bestDist = d; best = port; }
                }
                if (best == null) continue;               // port gone: nothing to restore onto

                if (!string.IsNullOrEmpty(sp.portName)) best.portName = sp.portName;
                best.showDrone      = sp.showDrone;
                best.heavyLiftMode = sp.heavyLiftMode;
                if (sp.linkRange      > 0f) best.linkRange      = sp.linkRange;
                if (sp.payloadPerTrip > 0)  best.payloadPerTrip = sp.payloadPerTrip;
                if (sp.droneSpeed     > 0f) best.droneSpeed     = sp.droneSpeed;
                best.RestoreUpgrades(sp.speedLevel, sp.capacityLevel);
                best.RestoreTotals(sp.tripsCompleted, sp.itemsDelivered);
                if (sp.hasBatteryState) best.RestoreBattery(sp.batteryWh);
            }

            // Second pass for the flights: every port must already exist and be positioned
            // before a manifest can be re-bound to its destination.
            foreach (var sp in save.dronePorts)
            {
                var manifest = new List<ItemStack>();
                if (sp.cargoManifest != null && sp.cargoManifest.Count > 0)
                {
                    // 18.35.1: one unknown id skips only its own stack, matching cargo-pad flights.
                    foreach (var entry in sp.cargoManifest)
                    {
                        if (entry == null || entry.count <= 0 || string.IsNullOrEmpty(entry.itemId)) continue;
                        if (_itemById.TryGetValue(entry.itemId, out var item) && item != null)
                            manifest.Add(new ItemStack(item, entry.count));
                        else Debug.LogWarning("[WorldState] Drone manifest referenced unknown item '" + entry.itemId + "'.");
                    }
                }
                else if (sp.cargoCount > 0 && !string.IsNullOrEmpty(sp.cargoItemId)
                    && _itemById.TryGetValue(sp.cargoItemId, out var legacyItem) && legacyItem != null)
                    manifest.Add(new ItemStack(legacyItem, sp.cargoCount));
                else continue;
                if (manifest.Count == 0) continue;

                VoxelEngine.Transport.DronePort owner = null, partner = null;
                float bestOwner = 2f, bestPartner = 2f;
                foreach (var port in ports)
                {
                    if (port == null) continue;
                    float d = Vector3.Distance(port.NetworkPosition, sp.pos);
                    if (d < bestOwner) { bestOwner = d; owner = port; }
                    if (sp.hasPartner)
                    {
                        float pd = Vector3.Distance(port.NetworkPosition, sp.partnerPos);
                        if (pd < bestPartner) { bestPartner = pd; partner = port; }
                    }
                }
                if (owner != null) owner.RestoreFlight(partner, manifest, sp.flightRemaining, sp.flightTotal);
            }
        }

        [Serializable] private class SavedDronePort
        {
            public Vector3 pos;
            public string portName = "";
            public bool showDrone = true;
            public bool heavyLiftMode;
            public float linkRange;
            public int payloadPerTrip;
            public float droneSpeed;
            public int speedLevel;
            public int capacityLevel;
            public int tripsCompleted;
            public int itemsDelivered;
            public bool hasBatteryState;
            public float batteryWh;
            public string cargoItemId = "";
            public int cargoCount;
            public float flightRemaining;
            public float flightTotal;
            public Vector3 partnerPos;
            public bool hasPartner;
            public List<SavedDroneCargo> cargoManifest = new();
        }

        [Serializable] private class SavedDroneCargo
        {
            public string itemId = "";
            public int count;
        }

        [Serializable] private class SavedRefuelPad
        {
            public Vector3 pos; public Quaternion rot; public float rotY;
            public string waymarkName = "";
            public bool enabled = true;
            public float powerWatts;
            public float litresPerSecond;
            public int itemSlotsPerSecond;
            public float drumLitres;
            public int drumType;
            public SavedContainer drumContainer;
        }

        /// <summary>Drum items plus the pad's port-face snapshot, in the one shape the container ladder
        /// already understands.</summary>
        private SavedContainer CapturePadDrum(VoxelEngine.Navigation.StaticRefuelPad pad)
        {
            if (pad == null) return null;
            pad.EnsureBuffersPublic();
            var sc = SerializeContainer(pad.Drum);
            if (sc != null) AttachPortSnapshot(pad.gameObject, sc);
            return sc;
        }
    }
}
