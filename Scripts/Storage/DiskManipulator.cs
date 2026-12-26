// Assets/Scripts/VoxelEngine/Storage/DiskManipulator.cs
//
// Transfer items from one disk to another (for upgrading disk tiers).
// Has 2 disk slots: Source and Destination. Transfers all items from source to dest.

using UnityEngine;
using VoxelEngine.Building;
using VoxelEngine.Items;
using VoxelEngine.Persistence;

namespace VoxelEngine.Storage
{
    [RequireComponent(typeof(PlacedBlock))]
    public class DiskManipulator : MonoBehaviour
    {
        public ItemContainer sourceSlot;  // 1 slot
        public ItemContainer destSlot;    // 1 slot

        public bool IsTransferring { get; private set; }
        public float Progress01 { get; private set; }
        public string StatusText { get; private set; } = "Insert disks";

        private DiskData _srcDisk;
        private DiskData _dstDisk;
        private float _timer;
        private int _totalToTransfer;
        private int _transferred;
        private int _shownPercent = -1;

        private void OnEnable() => StorageNetwork.RegisterDevice(this);
        private void OnDisable() => StorageNetwork.UnregisterDevice(this);

        private void Awake()
        {
            if (sourceSlot == null) sourceSlot = new ItemContainer("Source Disk", 1);
            if (destSlot == null) destSlot = new ItemContainer("Dest Disk", 1);
        }

        public void EnsureContainers()
        {
            if (sourceSlot == null) sourceSlot = new ItemContainer("Source Disk", 1);
            if (destSlot == null) destSlot = new ItemContainer("Dest Disk", 1);
        }

        private void Update()
        {
            EnsureContainers();

            // Validate slots — only StorageDisk items allowed.
            var srcSlot = sourceSlot.GetSlot(0);
            var dstSlot = destSlot.GetSlot(0);

            if (srcSlot.IsEmpty || !(srcSlot.item is StorageDisk))
            { _srcDisk = null; IsTransferring = false; StatusText = "Insert source disk"; return; }
            if (dstSlot.IsEmpty || !(dstSlot.item is StorageDisk))
            { _dstDisk = null; IsTransferring = false; StatusText = "Insert destination disk"; return; }

            // Pull the disks' persistent DiskData straight off the inserted ItemStacks.
            // This means a disk full of items keeps those items when slotted here, and
            // the transfer below operates on the SAME object the rack saw — so when the
            // disk is pulled out and put back in a rack, the new contents are still there.
            _srcDisk = srcSlot.payload as DiskData;
            if (_srcDisk == null || _srcDisk.tier != ((StorageDisk)srcSlot.item).tier)
            {
                _srcDisk = new DiskData { tier = ((StorageDisk)srcSlot.item).tier };
                srcSlot.payload = _srcDisk;
                sourceSlot.SetSlot(0, srcSlot);
            }

            _dstDisk = dstSlot.payload as DiskData;
            if (_dstDisk == null || _dstDisk.tier != ((StorageDisk)dstSlot.item).tier)
            {
                _dstDisk = new DiskData { tier = ((StorageDisk)dstSlot.item).tier };
                dstSlot.payload = _dstDisk;
                destSlot.SetSlot(0, dstSlot);
            }

            if (_srcDisk.totalStored == 0)
            { IsTransferring = false; StatusText = "Source disk empty"; Progress01 = 1f; return; }

            if (_dstDisk.FreeSpace <= 0)
            { IsTransferring = false; StatusText = "Dest disk full!"; return; }

            // 14.58.0 - the transfer itself is host-simulated; a guest's
            // panel shows the state of the replicated disks while the host
            // moves the items.
            if (Networking.NetworkSession.SimulationIsRemote)
            {
                IsTransferring = true;
                StatusText = "Transferring...";
                Progress01 = _totalToTransfer > 0
                    ? 1f - (float)_srcDisk.totalStored / _totalToTransfer : 0f;
                if (_totalToTransfer == 0) _totalToTransfer = _srcDisk.totalStored;
                return;
            }

            // Transfer items one batch per tick.
            IsTransferring = true;
            _timer += Time.deltaTime;
            if (_timer < 0.1f) return;
            _timer = 0;

            if (_totalToTransfer == 0) _totalToTransfer = _srcDisk.totalStored;

            // Transfer one item type per tick.
            if (_srcDisk.items.Count > 0)
            {
                var entry = _srcDisk.items[0];
                int amount = Mathf.Min(entry.count, _dstDisk.FreeSpace);
                if (amount > 0)
                {
                    // 18.17.2-dev: the item definition comes from the persistence layer's
                    // cached id -> asset table. This used to call
                    // Resources.FindObjectsOfTypeAll<ItemDefinition>() here, which walks every
                    // loaded object and allocates the whole asset array - ten times a second,
                    // on every manipulator in the base, to answer a question that never changes.
                    ItemDefinition itemDef = WorldStatePersistence.Instance != null
                        ? WorldStatePersistence.Instance.FindItemById(entry.itemId)
                        : null;

                    if (itemDef != null)
                    {
                        _dstDisk.Insert(itemDef, amount);
                        _srcDisk.Extract(entry.itemId, amount);
                        _transferred += amount;
                    }
                }
            }

            Progress01 = _totalToTransfer > 0 ? (float)_transferred / _totalToTransfer : 0;

            // Only rebuild the label when the number it prints moves. The old line built a
            // fresh interpolated string every frame for a percentage that changes once a tick.
            int percent = Mathf.Clamp(Mathf.FloorToInt(Progress01 * 100f), 0, 100);
            if (percent != _shownPercent)
            {
                _shownPercent = percent;
                StatusText = $"Transferring... {percent}%";
            }

            if (_srcDisk.totalStored == 0)
            {
                StatusText = "Transfer complete!";
                IsTransferring = false;
                _totalToTransfer = 0;
                _transferred = 0;
            }
        }
    }
}
