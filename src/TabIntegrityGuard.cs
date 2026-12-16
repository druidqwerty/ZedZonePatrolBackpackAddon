using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using ZedZone.Net;

namespace ZedZone.PatrolBackpackAddon;

internal static class TabIntegrityGuard
{
    internal const int TargetWidth = PatrolBackpackPatches.TargetWidth;
    internal const int TargetHeight = PatrolBackpackPatches.TargetHeight;
    internal const int MaxNormalTabs = 40;

    private const string MetaKey = "zedbackpack.tabs.v2";
    private const string MainId = "main";

    private static readonly Regex RxAutoTabName = new(@"^(?:Tab|分页|Вкладка)\s*\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxPrefixDigits = new(@"^([^\d]+?)\s*\d+$", RegexOptions.Compiled);

    [ThreadStatic]
    private static int _internalSizeChangeDepth;

    [ThreadStatic]
    private static int _allowNativeResetDepth;

    [ThreadStatic]
    private static int _allowNetworkSyncDepth;

    private static IntPtr _observedGamePtr = IntPtr.Zero;
    private static readonly Dictionary<IntPtr, ItemData> KnownBagOwners = new();
    private static readonly Dictionary<IntPtr, int> LastNotifyFrameByInv = new();
    private static readonly HashSet<IntPtr> NotifiedRepairedBags = new();

    internal static void PushNativeResetBypass() => _allowNativeResetDepth++;

    internal static void PopNativeResetBypass()
    {
        if (_allowNativeResetDepth > 0)
            _allowNativeResetDepth--;
    }

    internal static void PushNetworkSyncBypass() => _allowNetworkSyncDepth++;

    internal static void PopNetworkSyncBypass()
    {
        if (_allowNetworkSyncDepth > 0)
            _allowNetworkSyncDepth--;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool IsOnlineMode()
    {
        try
        {
            return NetworkManager.isOnline;
        }
        catch
        {
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static CharacterData GetLocalPlayerData()
    {
        var gc = GameController.instance;
        if (gc == null) return null;
        return gc.gameData?.playerData;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool IsItemOwnedByLocalPlayer(ItemData item)
    {
        if (item == null) return false;
        IntPtr targetPtr = ((Il2CppObjectBase)item).Pointer;
        if (targetPtr == IntPtr.Zero) return false;

        var player = GetLocalPlayerData();
        if (player == null) return false;

        var worn = player.characterEquipmentData?.backpackItemData;
        if (worn != null && ((Il2CppObjectBase)worn).Pointer == targetPtr)
            return true;

        var rootInv = player.inventoryData;
        if (rootInv == null) return false;

        var visited = new HashSet<IntPtr>();
        var queue = new Queue<InventoryData>();
        queue.Enqueue(rootInv);

        int steps = 0;
        while (queue.Count > 0 && steps++ < 256)
        {
            var cur = queue.Dequeue();
            if (cur == null) continue;
            IntPtr curPtr = ((Il2CppObjectBase)cur).Pointer;
            if (curPtr == IntPtr.Zero || !visited.Add(curPtr)) continue;

            var list = cur.itemList;
            if (list == null) continue;
            for (int i = 0; i < list.Count; i++)
            {
                var it = list[i];
                if (it == null) continue;
                if (((Il2CppObjectBase)it).Pointer == targetPtr)
                    return true;
                if (it.inventoryData != null)
                    queue.Enqueue(it.inventoryData);
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CanMutateBagInCurrentSession(ItemData ownerItem)
    {
        if (!IsOnlineMode())
            return true;
        return ownerItem != null && IsItemOwnedByLocalPlayer(ownerItem);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ResetCachesIfWorldChanged()
    {
        try
        {
            var gc = GameController.instance;
            var gd = gc != null ? gc.gameData : null;
            IntPtr ptr = gd != null ? ((Il2CppObjectBase)gd).Pointer : IntPtr.Zero;
            if (ptr != _observedGamePtr)
            {
                _observedGamePtr = ptr;
                KnownBagOwners.Clear();
                LastNotifyFrameByInv.Clear();
                NotifiedRepairedBags.Clear();
            }
        }
        catch { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void RegisterKnownOwner(InventoryData inv, ItemData owner)
    {
        if (inv == null || owner == null) return;
        IntPtr invPtr = ((Il2CppObjectBase)inv).Pointer;
        if (invPtr == IntPtr.Zero) return;

        ResetCachesIfWorldChanged();
        if (KnownBagOwners.Count > 256)
            KnownBagOwners.Clear();
        KnownBagOwners[invPtr] = owner;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void SyncBackpackItemProperties(ItemData item)
    {
        if (item == null || !ZedBackpackBridge.IsBaseModEnabled() || !ZedBackpackBridge.OwnsItem(item.itemId))
            return;
        if (!CanMutateBagInCurrentSession(item))
            return;

        var props = item.properties;
        if (props == null || props.Length < 3)
            return;

        if (Mathf.Abs(props[1] - TargetWidth) > 0.01f || Mathf.Abs(props[2] - TargetHeight) > 0.01f)
        {
            props[1] = TargetWidth;
            props[2] = TargetHeight;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool EnsureManagedBagSize(
        ItemData ownerItem,
        InventoryData inv,
        bool allowOneTimeLegacyNotify = false,
        bool fastPath = false)
    {
        if (inv == null) return false;
        if (!ZedBackpackBridge.IsBaseModEnabled()) return false;
        if (_internalSizeChangeDepth > 0 || _allowNativeResetDepth > 0 || _allowNetworkSyncDepth > 0 ||
            ZedBackpackBridge.IsSizeBypassActive() || ZedBackpackBridge.IsSorting())
            return false;

        if (ownerItem != null)
        {
            if (!ZedBackpackBridge.OwnsItem(ownerItem.itemId))
                return false;
            if (!CanMutateBagInCurrentSession(ownerItem))
                return false;
            RegisterKnownOwner(inv, ownerItem);
            SyncBackpackItemProperties(ownerItem);
        }

        bool registered = ZedBackpackBridge.TryGetRegisteredBag(inv, out object bag);
        if (registered && fastPath)
        {
            object meta = ZedBackpackBridge.GetBagMeta(bag);
            IList bands = ZedBackpackBridge.GetMetaBands(meta);
            int bandCount = bands != null && bands.Count > 0 ? bands.Count : 1;
            if (bandCount <= MaxNormalTabs &&
                inv.inventorySizeX == TargetWidth &&
                inv.inventorySizeY == bandCount * TargetHeight)
            {
                return false;
            }
        }

        if (!registered && ownerItem != null)
        {
            bool autoRepair = AddonConfig.AutoRepairRunawayTabs == null || AddonConfig.AutoRepairRunawayTabs.Value;
            int metaBands = ReadSavedBandCount(ownerItem, out int rawTabCount);
            int maxItemBand = GetMaxOccupiedItemBand(inv);
            bool looksRunaway = autoRepair && (rawTabCount > MaxNormalTabs || metaBands > MaxNormalTabs || inv.inventorySizeY > MaxNormalTabs * TargetHeight);

            if (looksRunaway)
            {
                if (inv.inventorySizeX != TargetWidth)
                {
                    int safeBands = Math.Max(1, Math.Max(Math.Min(Math.Max(metaBands, 1), MaxNormalTabs), maxItemBand + 1));
                    ApplyInventorySizeAuthoritative(inv, safeBands, notifyChange: false);
                }

                // Trigger ZedBackpack's Register -> Normalize -> our BagsNormalize_Prefix safely compacts it right away,
                // but ONLY when ownerItem.inventoryData points to this exact inv (otherwise fall through and still repair inv).
                IntPtr invPtr = ((Il2CppObjectBase)inv).Pointer;
                if (ownerItem.inventoryData != null && ((Il2CppObjectBase)ownerItem.inventoryData).Pointer == invPtr)
                {
                    object reg = ZedBackpackBridge.RegisterBag(ownerItem);
                    if (reg != null)
                        return true;
                }
            }
        }

        int expectedBands = ComputeAuthoritativeBandCount(bag, ownerItem, inv);
        int expectedY = expectedBands * TargetHeight;

        if (inv.inventorySizeX == TargetWidth && inv.inventorySizeY == expectedY)
            return false;

        bool wasInvalidShape = inv.inventorySizeX != TargetWidth || inv.inventorySizeY < TargetHeight || (inv.inventorySizeY % TargetHeight) != 0;
        bool shouldNotify = allowOneTimeLegacyNotify && wasInvalidShape;
        return ApplyInventorySizeAuthoritative(inv, expectedBands, notifyChange: shouldNotify);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void VerifyWornBackpackSize(bool fastPath = false)
    {
        try
        {
            if (!ZedBackpackBridge.IsBaseModEnabled())
                return;
            if (_internalSizeChangeDepth > 0 || _allowNativeResetDepth > 0 || _allowNetworkSyncDepth > 0 ||
                ZedBackpackBridge.IsSizeBypassActive() || ZedBackpackBridge.IsSorting())
                return;

            var player = GetLocalPlayerData();
            if (player == null || player.inventoryData == null)
                return;

            var worn = player.characterEquipmentData?.backpackItemData;
            if (worn == null || !ZedBackpackBridge.OwnsItem(worn.itemId))
                return;

            SyncBackpackItemProperties(worn);

            IntPtr playerInvPtr = ((Il2CppObjectBase)player.inventoryData).Pointer;
            IntPtr wornInvPtr = worn.inventoryData != null ? ((Il2CppObjectBase)worn.inventoryData).Pointer : IntPtr.Zero;

            // Only treat player.inventoryData as the worn backpack's inventory if worn.inventoryData is null or matches it.
            // During UnequipBackpack, worn.inventoryData points to the old bag while player.inventoryData is a brand-new bare-hands inventory!
            if (wornInvPtr == IntPtr.Zero || wornInvPtr == playerInvPtr)
            {
                EnsureManagedBagSize(worn, player.inventoryData, allowOneTimeLegacyNotify: true, fastPath: fastPath);
            }
            else
            {
                EnsureManagedBagSize(worn, worn.inventoryData, allowOneTimeLegacyNotify: false, fastPath: fastPath);
            }
        }
        catch { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ApplyInventorySizeAuthoritative(InventoryData inv, int bands, bool notifyChange)
    {
        int targetY = Math.Max(1, bands) * TargetHeight;
        if (inv.inventorySizeX == TargetWidth && inv.inventorySizeY == targetY)
            return false;

        _internalSizeChangeDepth++;
        ZedBackpackBridge.PushSizeBypass();
        try
        {
            inv.inventorySize = new Vector2Int(TargetWidth, targetY);
            if (inv.inventorySizeX != TargetWidth) inv.inventorySizeX = TargetWidth;
            if (inv.inventorySizeY != targetY) inv.inventorySizeY = targetY;
        }
        finally
        {
            ZedBackpackBridge.PopSizeBypass();
            if (_internalSizeChangeDepth > 0)
                _internalSizeChangeDepth--;
        }

        inv.SetOccupyDataDirty();
        inv.weightMemoDirty = true;

        if (notifyChange)
        {
            ResetCachesIfWorldChanged();
            IntPtr ptr = ((Il2CppObjectBase)inv).Pointer;
            if (ptr != IntPtr.Zero)
            {
                if (LastNotifyFrameByInv.Count > 256)
                    LastNotifyFrameByInv.Clear();
                int frame = Time.frameCount;
                if (!LastNotifyFrameByInv.TryGetValue(ptr, out int lastFrame) || frame - lastFrame > 30)
                {
                    LastNotifyFrameByInv[ptr] = frame;
                    try { inv.onChangeAction?.Invoke(inv); } catch { }
                }
            }
        }

        return true;
    }

    // --- Harmony hooks on InventoryData.set_inventorySize ---

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void SetInventorySize_Prefix(InventoryData __instance, ref Vector2Int value)
    {
        try
        {
            if (__instance == null) return;
            if (!ZedBackpackBridge.IsBaseModEnabled()) return;
            if (_internalSizeChangeDepth > 0 || _allowNativeResetDepth > 0 || _allowNetworkSyncDepth > 0 ||
                ZedBackpackBridge.IsSizeBypassActive() || ZedBackpackBridge.IsSorting())
                return;

            if (!TryResolveManagedBag(__instance, out object bag, out ItemData ownerItem))
                return;

            SyncBackpackItemProperties(ownerItem);
            int expectedBands = ComputeAuthoritativeBandCount(bag, ownerItem, __instance);
            int expectedY = expectedBands * TargetHeight;

            if (value.x != TargetWidth || value.y != expectedY)
            {
                value = new Vector2Int(TargetWidth, expectedY);
            }
        }
        catch { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void SetInventorySize_Postfix(InventoryData __instance)
    {
        try
        {
            if (__instance == null) return;
            if (!ZedBackpackBridge.IsBaseModEnabled()) return;
            if (_internalSizeChangeDepth > 0 || _allowNativeResetDepth > 0 || _allowNetworkSyncDepth > 0)
                return;

            if (!TryResolveManagedBag(__instance, out object bag, out ItemData ownerItem))
                return;

            bool sorting = ZedBackpackBridge.IsSorting();
            bool bypass = ZedBackpackBridge.IsSizeBypassActive();

            int expectedY;
            if (sorting)
            {
                // During ZedBackpack.Bags.BeforeSort (sortDepth > 0), band 0 is temporarily isolated at 20x100.
                // Guard against 3rd-party set_inventorySize hooks corrupting that temporary sort size.
                expectedY = TargetHeight;
            }
            else if (bypass && bag == null)
            {
                // Inside initial Bags.Normalize SizeBypass before bag enters byInventory: only repair invalid shapes.
                if (__instance.inventorySizeX == TargetWidth &&
                    __instance.inventorySizeY >= TargetHeight &&
                    (__instance.inventorySizeY % TargetHeight) == 0)
                    return;

                expectedY = ComputeAuthoritativeBandCount(null, ownerItem, __instance) * TargetHeight;
            }
            else
            {
                // Even inside ZedBackpack's SizeBypass (CreateTab, Delete, AfterSort), bag.Meta.Bands is already updated
                // to the exact authoritative band count, so clamping here also blocks 3rd-party Postfix/Prefix modifiers!
                expectedY = ComputeAuthoritativeBandCount(bag, ownerItem, __instance) * TargetHeight;
            }

            if (__instance.inventorySizeX != TargetWidth || __instance.inventorySizeY != expectedY)
            {
                __instance.inventorySizeX = TargetWidth;
                __instance.inventorySizeY = expectedY;
                __instance.SetOccupyDataDirty();
            }
        }
        catch { }
    }

    // --- Harmony hook on ZedBackpack.Bags.Normalize ---

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void BagsNormalize_Prefix(object __0)
    {
        try
        {
            if (__0 == null || !ZedBackpackBridge.IsBaseModEnabled()) return;
            var item = ZedBackpackBridge.GetBagItem(__0);
            var inv = ZedBackpackBridge.GetBagInv(__0);
            var meta = ZedBackpackBridge.GetBagMeta(__0);
            if (item == null || inv == null || meta == null)
                return;
            if (!ZedBackpackBridge.OwnsItem(item.itemId))
                return;

            if (!CanMutateBagInCurrentSession(item))
                return;

            RegisterKnownOwner(inv, item);
            SyncBackpackItemProperties(item);

            IList tabs = ZedBackpackBridge.EnsureMetaTabs(meta);
            IList bands = ZedBackpackBridge.EnsureMetaBands(meta);
            IDictionary rules = ZedBackpackBridge.GetMetaRules(meta);

            var occupiedBands = CollectOccupiedBands(inv, out int maxItemBand, out int itemCount);

            // Build canonical deduplicated tab map matching Bags.Normalize semantics.
            var tabById = new Dictionary<string, object>(StringComparer.Ordinal);
            var tabOrder = new List<string>();
            if (tabs != null)
            {
                for (int i = 0; i < tabs.Count; i++)
                {
                    object t = tabs[i];
                    string id = ZedBackpackBridge.GetTabId(t);
                    if (string.IsNullOrEmpty(id)) continue;
                    if (!tabById.ContainsKey(id))
                    {
                        tabById[id] = t;
                        tabOrder.Add(id);
                    }
                }
            }

            if (!tabById.ContainsKey(MainId))
            {
                object mainTab = ZedBackpackBridge.CreateTabInstance(MainId, "");
                if (mainTab != null)
                {
                    tabById[MainId] = mainTab;
                    tabOrder.Insert(0, MainId);
                }
            }
            else if (tabOrder.Count > 0 && tabOrder[0] != MainId)
            {
                tabOrder.Remove(MainId);
                tabOrder.Insert(0, MainId);
            }

            // Preserve exact physical band indices: physicalSlots[i] corresponds strictly to rows [i*100 .. i*100+99].
            // Invalid, orphaned, or duplicate entries stay as null placeholders so subsequent physical bands never shift left!
            var seenBandIds = new HashSet<string>(StringComparer.Ordinal);
            var physicalSlots = new List<string>();
            int validUniqueBandCount = 0;
            bool hasNullBeforeOccupied = false;
            int firstNullIndex = -1;

            if (bands != null)
            {
                for (int i = 0; i < bands.Count; i++)
                {
                    string bid = bands[i] as string;
                    if (!string.IsNullOrEmpty(bid) && (bid == MainId || tabById.ContainsKey(bid)) && seenBandIds.Add(bid))
                    {
                        physicalSlots.Add(bid);
                        validUniqueBandCount++;
                    }
                    else
                    {
                        physicalSlots.Add(null);
                        if (firstNullIndex < 0) firstNullIndex = i;
                    }
                }
            }

            for (int i = 0; i < tabOrder.Count; i++)
            {
                string tid = tabOrder[i];
                if (seenBandIds.Add(tid))
                {
                    physicalSlots.Add(tid);
                    validUniqueBandCount++;
                }
            }

            if (validUniqueBandCount == 0)
            {
                physicalSlots.Clear();
                physicalSlots.Add(MainId);
                seenBandIds.Add(MainId);
                validUniqueBandCount = 1;
                firstNullIndex = -1;
            }

            if (firstNullIndex >= 0 && maxItemBand >= firstNullIndex)
                hasNullBeforeOccupied = true;

            var ruleTabIds = new HashSet<string>(StringComparer.Ordinal);
            if (rules != null)
            {
                foreach (DictionaryEntry entry in rules)
                {
                    if (entry.Value is string targetId && !string.IsNullOrEmpty(targetId) && targetId != MainId && tabById.ContainsKey(targetId))
                        ruleTabIds.Add(targetId);
                }
            }

            bool autoRepair = AddonConfig.AutoRepairRunawayTabs == null || AddonConfig.AutoRepairRunawayTabs.Value;
            bool needsCompaction = autoRepair &&
                (validUniqueBandCount > MaxNormalTabs || tabOrder.Count > MaxNormalTabs || maxItemBand >= MaxNormalTabs || hasNullBeforeOccupied);

            bool compacted = false;
            if (needsCompaction && tabs != null && bands != null)
            {
                compacted = CompactRunawayTabs(
                    item,
                    inv,
                    tabs,
                    bands,
                    rules,
                    tabById,
                    tabOrder,
                    physicalSlots,
                    occupiedBands,
                    itemCount,
                    ruleTabIds);
            }

            // Re-scan actual item bands & authoritative band count so Bags.Normalize NEVER synthesizes
            // empty phantom tabs from an externally inflated inv.inventorySizeY or dirty meta.Bands!
            CollectOccupiedBands(inv, out int finalMaxItemBand, out _);
            int authoritativeBandsCount = compacted ? Math.Max(1, bands.Count) : Math.Max(1, validUniqueBandCount);
            int authoritativeBands = Math.Max(1, Math.Max(authoritativeBandsCount, finalMaxItemBand + 1));

            ApplyInventorySizeAuthoritative(inv, authoritativeBands, notifyChange: false);
        }
        catch (Exception ex)
        {
            PatrolBackpackAddonPlugin.LogSource?.LogWarning($"[BagsNormalize_Prefix] {ex.Message}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CompactRunawayTabs(
        ItemData item,
        InventoryData inv,
        IList tabs,
        IList bands,
        IDictionary rules,
        Dictionary<string, object> tabById,
        List<string> tabOrder,
        List<string> physicalSlots,
        HashSet<int> occupiedBands,
        int itemCount,
        HashSet<string> ruleTabIds)
    {
        var usedTabNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in tabById)
        {
            string nm = (ZedBackpackBridge.GetTabName(kv.Value) ?? "").Trim();
            if (nm.Length > 0) usedTabNames.Add(nm);
        }

        int recoveredIdx = 1;
        object CreateUniqueRecoveredTab(out string newId)
        {
            newId = Guid.NewGuid().ToString("N");
            string name;
            do
            {
                name = GetRecoveredTabName(recoveredIdx++);
            } while (!usedTabNames.Add(name));

            return ZedBackpackBridge.CreateTabInstance(newId, name);
        }

        // Fill any OCCUPIED null/orphan physical slots with unique recovered tabs so no item is orphaned.
        int slotCount = physicalSlots.Count;
        int recoveredInPlace = 0;
        for (int b = 0; b < slotCount; b++)
        {
            if (physicalSlots[b] == null && occupiedBands.Contains(b))
            {
                object recTab = CreateUniqueRecoveredTab(out string recId);
                if (recTab == null) return false;
                tabById[recId] = recTab;
                tabOrder.Add(recId);
                physicalSlots[b] = recId;
                recoveredInPlace++;
            }
        }

        // Collect ONLY actually occupied out-of-range bands (>= slotCount), never allocating empty phantom tabs!
        var extraOccupiedBands = new List<int>();
        foreach (int occ in occupiedBands)
        {
            if (occ >= slotCount)
                extraOccupiedBands.Add(occ);
        }
        extraOccupiedBands.Sort();

        var extraRecoveredTabIds = new List<(int oldBand, string tabId)>(extraOccupiedBands.Count);
        for (int i = 0; i < extraOccupiedBands.Count; i++)
        {
            object recTab = CreateUniqueRecoveredTab(out string recId);
            if (recTab == null) return false;
            tabById[recId] = recTab;
            tabOrder.Add(recId);
            extraRecoveredTabIds.Add((extraOccupiedBands[i], recId));
        }

        // Detect dominant auto-generated prefix for unknown translations (high threshold to protect custom numbered tabs).
        var prefixCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int totalEmptyRuleFree = 0;
        for (int b = 0; b < slotCount; b++)
        {
            string tid = physicalSlots[b];
            if (string.IsNullOrEmpty(tid) || tid == MainId || occupiedBands.Contains(b) || ruleTabIds.Contains(tid))
                continue;
            totalEmptyRuleFree++;
            string nm = tabById.TryGetValue(tid, out object tObj) ? (ZedBackpackBridge.GetTabName(tObj) ?? "").Trim() : "";
            if (nm.Length == 0) continue;
            var m = RxPrefixDigits.Match(nm);
            if (m.Success)
            {
                string pfx = m.Groups[1].Value.Trim();
                if (pfx.Length > 0)
                {
                    prefixCounts.TryGetValue(pfx, out int c);
                    prefixCounts[pfx] = c + 1;
                }
            }
        }

        var autoPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in prefixCounts)
        {
            if (kv.Value >= 20 && totalEmptyRuleFree > 0 && kv.Value * 100 >= totalEmptyRuleFree * 40)
                autoPrefixes.Add(kv.Key);
        }

        // Pass 1: Keep main, occupied bands, rule-bearing tabs, and custom-named tabs; drop null/orphan empty slots & auto-tabs.
        bool[] keep = new bool[slotCount];
        int keptCount = 0;
        int validBefore = 0;
        for (int b = 0; b < slotCount; b++)
        {
            string tid = physicalSlots[b];
            if (string.IsNullOrEmpty(tid))
            {
                keep[b] = false;
                continue;
            }
            validBefore++;
            bool isMain = tid == MainId;
            bool hasItems = occupiedBands.Contains(b);
            bool hasRules = ruleTabIds.Contains(tid);
            string nm = tabById.TryGetValue(tid, out object tObj) ? (ZedBackpackBridge.GetTabName(tObj) ?? "").Trim() : "";
            bool isAuto = !isMain && IsAutoGeneratedTabName(nm, autoPrefixes);

            keep[b] = isMain || hasItems || hasRules || !isAuto;
            if (keep[b]) keptCount++;
        }

        // Pass 2: If still above MaxNormalTabs, drop trailing empty, rule-free, non-main tabs until <= MaxNormalTabs.
        int totalKeptBudget = MaxNormalTabs - extraRecoveredTabIds.Count;
        for (int b = slotCount - 1; b >= 0 && keptCount > Math.Max(1, totalKeptBudget); b--)
        {
            if (!keep[b]) continue;
            string tid = physicalSlots[b];
            if (tid == MainId || occupiedBands.Contains(b) || ruleTabIds.Contains(tid))
                continue;
            keep[b] = false;
            keptCount--;
        }

        int totalRemovedTabs = validBefore - keptCount;
        bool hasStructuralChange = totalRemovedTabs > 0 || recoveredInPlace > 0 || extraRecoveredTabIds.Count > 0 || slotCount != validBefore;
        if (!hasStructuralChange)
            return false;

        // Build compacted band order. Keep old band 0 at index 0 if it survived; otherwise place "main" at index 0.
        var survivingOldBands = new List<int>(keptCount);
        int mainOldBand = physicalSlots.IndexOf(MainId);
        int activeOldBand = (slotCount > 0 && keep[0]) ? 0 : (mainOldBand >= 0 && keep[mainOldBand] ? mainOldBand : -1);
        if (activeOldBand >= 0)
            survivingOldBands.Add(activeOldBand);

        for (int b = 0; b < slotCount; b++)
        {
            if (keep[b] && b != activeOldBand)
                survivingOldBands.Add(b);
        }

        var oldToNewBand = new Dictionary<int, int>(survivingOldBands.Count + extraRecoveredTabIds.Count);
        var newBandIds = new List<string>(survivingOldBands.Count + extraRecoveredTabIds.Count);
        var survivingIdSet = new HashSet<string>(StringComparer.Ordinal);

        for (int newIdx = 0; newIdx < survivingOldBands.Count; newIdx++)
        {
            int oldIdx = survivingOldBands[newIdx];
            oldToNewBand[oldIdx] = newIdx;
            string tid = physicalSlots[oldIdx];
            newBandIds.Add(tid);
            survivingIdSet.Add(tid);
        }

        for (int i = 0; i < extraRecoveredTabIds.Count; i++)
        {
            var (oldBand, tabId) = extraRecoveredTabIds[i];
            int newIdx = newBandIds.Count;
            oldToNewBand[oldBand] = newIdx;
            newBandIds.Add(tabId);
            survivingIdSet.Add(tabId);
        }

        // Safety invariant: EVERY occupied band MUST be mapped before mutating a single coordinate!
        foreach (int occBand in occupiedBands)
        {
            if (!oldToNewBand.ContainsKey(occBand))
            {
                PatrolBackpackAddonPlugin.LogSource?.LogWarning(
                    $"[TabIntegrityGuard] Aborted compaction for itemId={item.itemId}: occupied band {occBand} missing from remap table.");
                return false;
            }
        }

        // Atomically remap all item coordinates (guarding against duplicate ItemData references in itemList!).
        var itemList = inv.itemList;
        if (itemList != null)
        {
            var remappedPtrs = new HashSet<IntPtr>();
            for (int i = 0; i < itemList.Count; i++)
            {
                ItemData it = itemList[i];
                if (it == null) continue;
                IntPtr itPtr = ((Il2CppObjectBase)it).Pointer;
                if (itPtr != IntPtr.Zero && !remappedPtrs.Add(itPtr))
                    continue;

                Vector2Int coord = it.inventoryCoordinate;
                if (coord.y < 0) continue;
                int oldB = coord.y / TargetHeight;
                int localY = coord.y - oldB * TargetHeight;
                if (oldToNewBand.TryGetValue(oldB, out int newB) && newB != oldB)
                {
                    it.inventoryCoordinate = new Vector2Int(coord.x, newB * TargetHeight + localY);
                }
            }
        }

        // Always mark occupy matrix & weight dirty after coordinate compaction, even if inventorySize stays identical.
        inv.SetOccupyDataDirty();
        inv.weightMemoDirty = true;

        // Write compacted Bands and Tabs back into meta.
        bands.Clear();
        for (int i = 0; i < newBandIds.Count; i++)
            bands.Add(newBandIds[i]);

        tabs.Clear();
        var addedTabIds = new HashSet<string>(StringComparer.Ordinal);
        if (tabById.TryGetValue(MainId, out object mainObj) && survivingIdSet.Contains(MainId))
        {
            tabs.Add(mainObj);
            addedTabIds.Add(MainId);
        }
        for (int i = 0; i < tabOrder.Count; i++)
        {
            string tid = tabOrder[i];
            if (survivingIdSet.Contains(tid) && addedTabIds.Add(tid) && tabById.TryGetValue(tid, out object tObj))
                tabs.Add(tObj);
        }
        for (int i = 0; i < newBandIds.Count; i++)
        {
            string tid = newBandIds[i];
            if (addedTabIds.Add(tid) && tabById.TryGetValue(tid, out object tObj))
                tabs.Add(tObj);
        }

        // Resize inventory cleanly down to compacted band count.
        ApplyInventorySizeAuthoritative(inv, newBandIds.Count, notifyChange: false);

        int ruleCount = rules?.Count ?? 0;
        PatrolBackpackAddonPlugin.LogSource?.LogInfo(
            $"[TabIntegrityGuard] Auto-repaired corrupted backpack (itemId={item.itemId}): removed {Math.Max(0, totalRemovedTabs)} empty runaway tab(s), " +
            $"kept {newBandIds.Count} tab(s), preserved {itemCount} item(s) and {ruleCount} rule(s).");

        ResetCachesIfWorldChanged();
        IntPtr invPtr = ((Il2CppObjectBase)inv).Pointer;
        if (invPtr != IntPtr.Zero)
        {
            if (NotifiedRepairedBags.Count > 256)
                NotifiedRepairedBags.Clear();
            if (NotifiedRepairedBags.Add(invPtr))
            {
                ZedBackpackBridge.ShowNotice(GetRepairNoticeText(Math.Max(0, totalRemovedTabs), newBandIds.Count));
            }
        }

        return true;
    }

    private static bool IsAutoGeneratedTabName(string trimmedName, HashSet<string> extraAutoPrefixes)
    {
        if (string.IsNullOrEmpty(trimmedName))
            return true;
        if (RxAutoTabName.IsMatch(trimmedName))
            return true;
        if (extraAutoPrefixes != null && extraAutoPrefixes.Count > 0)
        {
            var m = RxPrefixDigits.Match(trimmedName);
            if (m.Success && extraAutoPrefixes.Contains(m.Groups[1].Value.Trim()))
                return true;
        }
        return false;
    }

    private static string GetRecoveredTabName(int index)
    {
        string baseName = RussianLocalization.GetLanguageBucket() switch
        {
            "ru" => "Восстан.",
            "cn" => "恢复",
            _ => "Recovered"
        };
        return index <= 1 ? baseName : $"{baseName}{index}";
    }

    private static string GetRepairNoticeText(int removed, int kept)
    {
        if (removed <= 0)
        {
            return RussianLocalization.GetLanguageBucket() switch
            {
                "ru" => $"Структура вкладок рюкзака восстановлена (вкладок: {kept}, все вещи на месте).",
                "cn" => $"背包分页结构已自动修复（保留 {kept} 个分页及全部物品）。",
                _ => $"Backpack tab layout repaired ({kept} tab(s), all items preserved)."
            };
        }

        return RussianLocalization.GetLanguageBucket() switch
        {
            "ru" => $"Рюкзак восстановлен: удалено {removed} пустых дублей вкладок, сохранено вкладок: {kept} (все вещи на месте).",
            "cn" => $"背包已自动修复：清理了 {removed} 个空白异常分页，保留 {kept} 个分页及全部物品。",
            _ => $"Backpack repaired: removed {removed} empty duplicate tab(s), kept {kept} tab(s) and all items."
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryResolveManagedBag(InventoryData inv, out object registeredBag, out ItemData ownerItem)
    {
        registeredBag = null;
        ownerItem = null;
        if (inv == null) return false;

        IntPtr invPtr = ((Il2CppObjectBase)inv).Pointer;
        if (invPtr == IntPtr.Zero) return false;

        if (ZedBackpackBridge.TryGetRegisteredBag(inv, out registeredBag))
        {
            ownerItem = ZedBackpackBridge.GetBagItem(registeredBag);
            if (!CanMutateBagInCurrentSession(ownerItem))
            {
                registeredBag = null;
                ownerItem = null;
                return false;
            }
            return true;
        }

        try
        {
            var player = GetLocalPlayerData();
            var worn = player?.characterEquipmentData?.backpackItemData;
            if (worn != null && ZedBackpackBridge.OwnsItem(worn.itemId))
            {
                IntPtr wornInvPtr = worn.inventoryData != null ? ((Il2CppObjectBase)worn.inventoryData).Pointer : IntPtr.Zero;
                if (wornInvPtr == invPtr)
                {
                    ownerItem = worn;
                    return true;
                }

                // Match player.inventoryData ONLY when worn.inventoryData is not pointing at a different InventoryData!
                // During UnequipBackpack / UnequipBackpackKeepItem, worn.inventoryData already holds the old bag
                // while player.inventoryData is a brand-new bare-hands inventory being sized to defaultInventorySize.
                if (wornInvPtr == IntPtr.Zero &&
                    player.inventoryData != null &&
                    ((Il2CppObjectBase)player.inventoryData).Pointer == invPtr)
                {
                    ownerItem = worn;
                    return true;
                }
            }
        }
        catch { }

        ResetCachesIfWorldChanged();
        if (KnownBagOwners.TryGetValue(invPtr, out ItemData known))
        {
            if (known != null && known.inventoryData != null &&
                ((Il2CppObjectBase)known.inventoryData).Pointer == invPtr &&
                ZedBackpackBridge.OwnsItem(known.itemId))
            {
                if (!CanMutateBagInCurrentSession(known))
                    return false;
                ownerItem = known;
                return true;
            }
            KnownBagOwners.Remove(invPtr);
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ComputeAuthoritativeBandCount(object registeredBag, ItemData ownerItem, InventoryData inv)
    {
        int maxItemBand = GetMaxOccupiedItemBand(inv);
        int minForItems = maxItemBand >= 0 ? maxItemBand + 1 : 1;

        if (registeredBag != null)
        {
            object meta = ZedBackpackBridge.GetBagMeta(registeredBag);
            IList bands = ZedBackpackBridge.GetMetaBands(meta);
            IList tabs = ZedBackpackBridge.GetMetaTabs(meta);
            int metaCount = bands != null && bands.Count > 0 ? bands.Count : (tabs != null && tabs.Count > 0 ? tabs.Count : 1);
            return Math.Max(1, Math.Max(metaCount, minForItems));
        }

        int savedBands = ReadSavedBandCount(ownerItem, out _);
        if (savedBands > MaxNormalTabs && (AddonConfig.AutoRepairRunawayTabs == null || AddonConfig.AutoRepairRunawayTabs.Value))
        {
            // Never shrink below actual occupied item bands before full compaction runs in BagsNormalize_Prefix.
            return Math.Max(1, Math.Max(MaxNormalTabs, minForItems));
        }

        return Math.Max(1, Math.Max(savedBands, minForItems));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ReadSavedBandCount(ItemData item, out int rawTabCount)
    {
        rawTabCount = 0;
        if (item == null) return 1;
        try
        {
            string json = item.GetProperty(MetaKey);
            if (string.IsNullOrEmpty(json))
                return 1;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            int bandsLen = 0;
            if (root.TryGetProperty("Bands", out var bandsEl) && bandsEl.ValueKind == JsonValueKind.Array)
                bandsLen = bandsEl.GetArrayLength();
            if (root.TryGetProperty("Tabs", out var tabsEl) && tabsEl.ValueKind == JsonValueKind.Array)
                rawTabCount = tabsEl.GetArrayLength();

            return Math.Max(1, Math.Max(bandsLen, rawTabCount));
        }
        catch
        {
            return 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int GetMaxOccupiedItemBand(InventoryData inv)
    {
        int maxBand = -1;
        var list = inv?.itemList;
        if (list == null) return maxBand;
        for (int i = 0; i < list.Count; i++)
        {
            ItemData it = list[i];
            if (it == null) continue;
            int y = it.inventoryCoordinate.y;
            if (y >= 0)
            {
                int b = y / TargetHeight;
                if (b > maxBand) maxBand = b;
            }
        }
        return maxBand;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static HashSet<int> CollectOccupiedBands(InventoryData inv, out int maxBand, out int itemCount)
    {
        var occupied = new HashSet<int>();
        maxBand = -1;
        itemCount = 0;
        var list = inv?.itemList;
        if (list == null) return occupied;
        for (int i = 0; i < list.Count; i++)
        {
            ItemData it = list[i];
            if (it == null) continue;
            itemCount++;
            int y = it.inventoryCoordinate.y;
            if (y >= 0)
            {
                int b = y / TargetHeight;
                occupied.Add(b);
                if (b > maxBand) maxBand = b;
            }
        }
        return occupied;
    }
}
