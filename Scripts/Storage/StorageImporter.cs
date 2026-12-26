// Assets/Scripts/VoxelEngine/Storage/StorageImporter.cs
//
// Auto-imports items from adjacent chests into the storage network.
// Configurable whitelist/blacklist filter. Supports speed + stack upgrades.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Building;
using VoxelEngine.Items;

namespace VoxelEngine.Storage
{
    [RequireComponent(typeof(PlacedBlock))]
    
    public class StorageImporter : MonoBehaviour
    {
        [Header("Import")]
        public float baseInterval = 1f;
        public int baseStackSize = 1;

        [Header("Filter")]
        public FilterMode filterMode = FilterMode.Blacklist; // default: import everything
        public List<string> filterItemIds = new();

        [Header("Upgrades")]
        public ItemContainer upgradeSlots;
        public int maxSpeedUpgrades = 4;
        public int maxStackUpgrades = 1;

        public float CurrentInterval { get; private set; }
        public int CurrentStackSize { get; private set; }
        public ServerRack ConnectedRack { get; private set; }

        private float _timer, _searchTimer;

        private void OnEnable() => StorageNetwork.RegisterDevice(this);
        private void OnDisable() => StorageNetwork.UnregisterDevice(this);

        private void Awake() => EnsureContainers();

        public void EnsureContainers()
        {
            if (upgradeSlots == null) upgradeSlots = new ItemContainer("Upgrades", 2);
            else upgradeSlots.Resize(2);
        }

        private void Update()
        {
            _searchTimer += Time.deltaTime;
            if (_searchTimer >= 2f) { _searchTimer = 0; FindRack(); }

            
            if (ConnectedRack == null || !ConnectedRack.IsOnline) return;

            int speedUps = 0, stackUps = 0;
            for (int i = 0; i < upgradeSlots.Size; i++)
            {
                var s = upgradeSlots.GetSlot(i);
                if (s.IsEmpty) continue;
                if (s.item.itemId.Contains("speed")) speedUps += s.count;
                if (s.item.itemId.Contains("stack")) stackUps += s.count;
            }
            speedUps = Mathf.Min(speedUps, maxSpeedUpgrades);
            stackUps = Mathf.Min(stackUps, maxStackUpgrades);
            CurrentInterval = baseInterval / (1 + speedUps);
            CurrentStackSize = baseStackSize * (1 + stackUps * 63);

            // 14.58.0 - item movement is host-simulated: on a guest the rack
            // search and tooltip stats above still run, but the actual pull
            // happens once, on the host, and arrives here as replicated
            // container state. No more two machines moving the same stack.
            if (Networking.NetworkSession.SimulationIsRemote) return;

            _timer += Time.deltaTime;
            if (_timer < CurrentInterval) return;
            _timer = 0;

            DoImport();
        }

        private void DoImport()
        {
            var hits = Physics.OverlapSphere(transform.position, 2f);
            foreach (var col in hits)
            {
                if (col.gameObject == gameObject) continue;
                var chest = col.GetComponent<Chest>();
                if (chest?.container == null) continue;

                for (int i = 0; i < chest.container.Size; i++)
                {
                    var slot = chest.container.GetSlot(i);
                    if (slot.IsEmpty) continue;
                    if (!PassesFilter(slot.item.itemId)) continue;

                    int amount = Mathf.Min(slot.count, CurrentStackSize);
                    int leftover = ConnectedRack.NetworkInsert(slot.item, amount);
                    int accepted = amount - leftover;
                    if (accepted > 0)
                    {
                        chest.container.Remove(slot.item, accepted);
                        return; // one import per tick
                    }
                }
            }
        }

        private bool PassesFilter(string itemId)
        {
            if (filterItemIds.Count == 0) return filterMode == FilterMode.Blacklist;
            bool inList = filterItemIds.Contains(itemId);
            return filterMode == FilterMode.Whitelist ? inList : !inList;
        }

        private void FindRack()
        {
            // 14.40.0: piped or touching - network membership, never radius.
            ConnectedRack = StorageNetwork.ControllerOf(this);
        }
    }
}
