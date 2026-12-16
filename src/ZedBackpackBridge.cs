using System;
using System.Collections;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.UI;

namespace ZedZone.PatrolBackpackAddon;

internal static class ZedBackpackBridge
{
    internal static bool Resolved { get; private set; }

    internal static Type PluginType;
    internal static Type BackpackItemType;
    internal static Type LocalizedType;
    internal static Type TabUIType;
    internal static Type TabUIHostType;
    internal static Type BagsType;
    internal static Type BagsBagType;
    internal static Type BagsMetaType;
    internal static Type BagsTabType;
    internal static Type BackpackSearchType;
    internal static Type ProtectionType;
    internal static Type VirtualGridType;

    // Key members cached for fast runtime use
    internal static FieldInfo PluginEnabledField;
    internal static FieldInfo BackpackItemAttrField;
    internal static FieldInfo BackpackItemLegacyAttrField;
    internal static MethodInfo BackpackItemOwnsMethod;
    private static Func<int, bool> _ownsDelegate;
    private static IDictionary _cachedByInventory;
    internal static FieldInfo TabUILastLanguageField;
    internal static FieldInfo TabUIHostsField;
    internal static MethodInfo TabUINoticeMethod;
    internal static FieldInfo HostPanelField;
    internal static FieldInfo HostBagField;
    internal static FieldInfo HostFontField;
    internal static FieldInfo HostOriginalPopupField;
    internal static FieldInfo HostOriginalStatusLabelField;
    internal static FieldInfo HostStripRootField;
    internal static FieldInfo BagsByInventoryField;
    internal static FieldInfo BagsSizeBypassField;
    internal static FieldInfo BagsSortDepthField;
    internal static FieldInfo BagItemField;
    internal static FieldInfo BagInvField;
    internal static FieldInfo BagMetaField;
    internal static PropertyInfo MetaTabsProp;
    internal static PropertyInfo MetaBandsProp;
    internal static PropertyInfo MetaRulesProp;
    internal static PropertyInfo TabIdProp;
    internal static PropertyInfo TabNameProp;
    internal static PropertyInfo SearchIsTypingProp;
    internal static FieldInfo SearchStatesField;
    internal static FieldInfo StateLastLanguageField;
    internal static FieldInfo StateInputField;

    internal static MethodInfo BagsCurrentMethod;
    internal static MethodInfo BagsSwitchToMethod;
    internal static MethodInfo BagsCreateTabMethod;
    internal static MethodInfo BagsNormalizeMethod;
    internal static MethodInfo BagsRegisterMethod;
    internal static MethodInfo VirtualGridSetScrollMethod;
    internal static PropertyInfo VirtualGridHasNativeDragProp;
    internal static MethodInfo TabUIMakeButtonMethod;
    internal static MethodInfo TabUIPlaceTopLeftMethod;

    private static Assembly FindZedBackpackAssembly()
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            string name = asm.GetName().Name;
            if (string.Equals(name, "ZedBackpack", StringComparison.OrdinalIgnoreCase))
                return asm;
        }
        return null;
    }

    internal static bool Resolve(ManualLogSource log)
    {
        var asm = FindZedBackpackAssembly();
        if (asm == null)
        {
            log?.LogError("ZedBackpack assembly (Workshop 3837676256) not found. Install and enable Expedition Fresh Backpack first.");
            Resolved = false;
            return false;
        }

        PluginType = asm.GetType("ZedBackpack.Plugin");
        BackpackItemType = asm.GetType("ZedBackpack.BackpackItem");
        LocalizedType = asm.GetType("ZedBackpack.Localized");
        TabUIType = asm.GetType("ZedBackpack.TabUI");
        BagsType = asm.GetType("ZedBackpack.Bags");
        BackpackSearchType = asm.GetType("ZedBackpack.BackpackSearch");
        ProtectionType = asm.GetType("ZedBackpack.Protection");
        VirtualGridType = asm.GetType("VirtualGrid") ?? asm.GetType("ZedBackpack.VirtualGrid");

        if (BackpackItemType == null || LocalizedType == null || TabUIType == null || BagsType == null)
        {
            log?.LogError("ZedBackpack (Workshop 3837676256) types not found. Install and enable Expedition Fresh Backpack first.");
            Resolved = false;
            return false;
        }

        const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags AnyInst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        TabUIHostType = TabUIType.GetNestedType("Host", BindingFlags.Public | BindingFlags.NonPublic);
        BagsBagType = BagsType.GetNestedType("Bag", BindingFlags.Public | BindingFlags.NonPublic);
        BagsMetaType = BagsType.GetNestedType("Meta", BindingFlags.Public | BindingFlags.NonPublic);
        BagsTabType = BagsType.GetNestedType("Tab", BindingFlags.Public | BindingFlags.NonPublic);

        PluginEnabledField = PluginType?.GetField("Enabled", AnyStatic);
        BackpackItemAttrField = BackpackItemType.GetField("Attr", AnyStatic);
        BackpackItemLegacyAttrField = BackpackItemType.GetField("LegacyAttr", AnyStatic);
        BackpackItemOwnsMethod = BackpackItemType.GetMethod("Owns", AnyStatic);
        _ownsDelegate = null;
        if (BackpackItemOwnsMethod != null)
        {
            try
            {
                _ownsDelegate = (Func<int, bool>)Delegate.CreateDelegate(typeof(Func<int, bool>), BackpackItemOwnsMethod);
            }
            catch { }
        }
        TabUILastLanguageField = TabUIType.GetField("lastLanguage", AnyStatic);
        TabUIHostsField = TabUIType.GetField("hosts", AnyStatic);
        TabUINoticeMethod = TabUIType.GetMethod("Notice", AnyStatic);

        if (TabUIHostType != null)
        {
            HostPanelField = TabUIHostType.GetField("Panel", AnyInst);
            HostBagField = TabUIHostType.GetField("Bag", AnyInst);
            HostFontField = TabUIHostType.GetField("Font", AnyInst);
            HostOriginalPopupField = TabUIHostType.GetField("OriginalPopup", AnyInst);
            HostOriginalStatusLabelField = TabUIHostType.GetField("OriginalStatusLabel", AnyInst);
            HostStripRootField = TabUIHostType.GetField("StripRoot", AnyInst);
        }

        BagsByInventoryField = BagsType.GetField("byInventory", AnyStatic);
        _cachedByInventory = null;
        try { _cachedByInventory = BagsByInventoryField?.GetValue(null) as IDictionary; } catch { }
        BagsSizeBypassField = BagsType.GetField("sizeBypass", AnyStatic);
        BagsSortDepthField = BagsType.GetField("sortDepth", AnyStatic);

        if (BagsBagType != null)
        {
            BagItemField = BagsBagType.GetField("Item", AnyInst);
            BagInvField = BagsBagType.GetField("Inv", AnyInst);
            BagMetaField = BagsBagType.GetField("Meta", AnyInst);
        }
        if (BagsMetaType != null)
        {
            MetaTabsProp = BagsMetaType.GetProperty("Tabs", AnyInst);
            MetaBandsProp = BagsMetaType.GetProperty("Bands", AnyInst);
            MetaRulesProp = BagsMetaType.GetProperty("Rules", AnyInst);
        }
        if (BagsTabType != null)
        {
            TabIdProp = BagsTabType.GetProperty("Id", AnyInst);
            TabNameProp = BagsTabType.GetProperty("Name", AnyInst);
        }

        BagsCurrentMethod = BagsType.GetMethod("Current", AnyStatic);
        BagsSwitchToMethod = BagsType.GetMethod("SwitchTo", AnyStatic);
        BagsCreateTabMethod = BagsType.GetMethod("CreateTab", AnyStatic);
        BagsNormalizeMethod = BagsType.GetMethod("Normalize", AnyStatic);
        BagsRegisterMethod = BagsType.GetMethod("Register", AnyStatic);

        if (VirtualGridType != null)
        {
            VirtualGridSetScrollMethod = VirtualGridType.GetMethod("SetPanelScrollNormalized", AnyStatic);
            VirtualGridHasNativeDragProp = VirtualGridType.GetProperty("HasNativeDrag", AnyStatic);
            if (VirtualGridHasNativeDragProp == null || VirtualGridSetScrollMethod == null)
            {
                log?.LogWarning(
                    $"[ZedBackpackBridge] VirtualGrid resolved, but some optional members are missing " +
                    $"(HasNativeDrag={VirtualGridHasNativeDragProp != null}, SetPanelScrollNormalized={VirtualGridSetScrollMethod != null}).");
            }
        }
        else
        {
            log?.LogWarning("[ZedBackpackBridge] VirtualGrid type not found in ZedBackpack assembly; drag guard and scroll reset will be skipped.");
        }

        if (BackpackSearchType != null)
        {
            SearchIsTypingProp = BackpackSearchType.GetProperty("IsTyping", AnyStatic);
            SearchStatesField = BackpackSearchType.GetField("States", AnyStatic);
            var stateType = BackpackSearchType.GetNestedType("State", BindingFlags.Public | BindingFlags.NonPublic);
            if (stateType != null)
            {
                StateLastLanguageField = stateType.GetField("LastLanguage", AnyInst);
                StateInputField = stateType.GetField("Input", AnyInst);
            }
        }

        TabUIMakeButtonMethod = TabUIType.GetMethod("MakeButton", AnyStatic);
        TabUIPlaceTopLeftMethod = TabUIType.GetMethod("PlaceTopLeft", AnyStatic);

        Resolved = true;
        return true;
    }

    internal static bool IsSearchOrTabTyping()
    {
        try
        {
            if (SearchIsTypingProp != null && SearchIsTypingProp.GetValue(null) is bool b && b)
                return true;
        }
        catch { }
        return false;
    }

    internal static bool HasNativeDrag()
    {
        try
        {
            if (VirtualGridHasNativeDragProp != null && VirtualGridHasNativeDragProp.GetValue(null) is bool b)
                return b;
        }
        catch { }
        return false;
    }

    internal static void ResetTabUILanguageCache()
    {
        try
        {
            TabUILastLanguageField?.SetValue(null, "");
        }
        catch { }

        try
        {
            if (SearchStatesField?.GetValue(null) is IDictionary dict)
            {
                foreach (object state in dict.Values)
                {
                    if (state == null) continue;
                    StateLastLanguageField?.SetValue(state, "");
                    if (StateInputField?.GetValue(state) is InputField input && input != null && input.placeholder != null)
                    {
                        var txt = input.placeholder.TryCast<Text>();
                        if (txt != null)
                            txt.text = RussianLocalization.GetSearchPlaceholder();
                    }
                }
            }
        }
        catch { }
    }

    internal static bool TryCreateTab(object bag, string name, out string error)
    {
        error = "";
        if (bag == null || BagsCreateTabMethod == null) return false;
        try
        {
            object[] args = new object[] { bag, name, null, null };
            bool ok = (bool)BagsCreateTabMethod.Invoke(null, args);
            error = args[3] as string ?? "";
            return ok;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    internal static bool IsBaseModEnabled()
    {
        try
        {
            if (PluginEnabledField != null && PluginEnabledField.GetValue(null) is bool enabled)
                return enabled;
        }
        catch { }
        return true;
    }

    internal static bool OwnsItem(int itemId)
    {
        if (itemId == 925722 || itemId == 925721)
            return true;
        if (itemId == PatrolBackpackPatches.PatrolBackpackId)
            return AddonConfig.EnablePatrolBackpack != null && AddonConfig.EnablePatrolBackpack.Value;

        if (_ownsDelegate != null)
        {
            try { return _ownsDelegate(itemId); } catch { }
        }
        else if (BackpackItemOwnsMethod != null)
        {
            try
            {
                if (BackpackItemOwnsMethod.Invoke(null, new object[] { itemId }) is bool b)
                    return b;
            }
            catch { }
        }
        return false;
    }

    internal static bool IsSizeBypassActive()
    {
        try
        {
            if (BagsSizeBypassField != null && BagsSizeBypassField.GetValue(null) is int depth)
                return depth > 0;
        }
        catch { }
        return false;
    }

    internal static bool IsSorting()
    {
        try
        {
            if (BagsSortDepthField != null && BagsSortDepthField.GetValue(null) is int depth)
                return depth > 0;
        }
        catch { }
        return false;
    }

    internal static void PushSizeBypass()
    {
        try
        {
            if (BagsSizeBypassField != null && BagsSizeBypassField.GetValue(null) is int depth)
                BagsSizeBypassField.SetValue(null, depth + 1);
        }
        catch { }
    }

    internal static void PopSizeBypass()
    {
        try
        {
            if (BagsSizeBypassField != null && BagsSizeBypassField.GetValue(null) is int depth && depth > 0)
                BagsSizeBypassField.SetValue(null, depth - 1);
        }
        catch { }
    }

    internal static bool TryGetRegisteredBag(InventoryData inv, out object bag)
    {
        bag = null;
        if (inv == null || BagsByInventoryField == null)
            return false;
        try
        {
            IDictionary dict = _cachedByInventory ?? (BagsByInventoryField.GetValue(null) as IDictionary);
            if (dict == null || dict.Count == 0)
                return false;
            _cachedByInventory ??= dict;

            IntPtr ptr = ((Il2CppObjectBase)inv).Pointer;
            if (ptr == IntPtr.Zero || !dict.Contains(ptr))
                return false;

            object candidate = dict[ptr];
            if (candidate == null)
                return false;

            var item = BagItemField?.GetValue(candidate) as ItemData;
            if (item == null || item.inventoryData == null || ((Il2CppObjectBase)item.inventoryData).Pointer != ptr)
                return false;
            if (!OwnsItem(item.itemId))
                return false;

            bag = candidate;
            return true;
        }
        catch
        {
            bag = null;
            return false;
        }
    }

    internal static object RegisterBag(ItemData item)
    {
        if (item == null || BagsRegisterMethod == null)
            return null;
        try
        {
            return BagsRegisterMethod.Invoke(null, new object[] { item });
        }
        catch
        {
            return null;
        }
    }

    internal static ItemData GetBagItem(object bag)
    {
        if (bag == null || BagItemField == null) return null;
        try { return BagItemField.GetValue(bag) as ItemData; } catch { return null; }
    }

    internal static InventoryData GetBagInv(object bag)
    {
        if (bag == null || BagInvField == null) return null;
        try { return BagInvField.GetValue(bag) as InventoryData; } catch { return null; }
    }

    internal static object GetBagMeta(object bag)
    {
        if (bag == null || BagMetaField == null) return null;
        try { return BagMetaField.GetValue(bag); } catch { return null; }
    }

    internal static IList GetMetaTabs(object meta)
    {
        if (meta == null || MetaTabsProp == null) return null;
        try { return MetaTabsProp.GetValue(meta) as IList; } catch { return null; }
    }

    internal static IList GetMetaBands(object meta)
    {
        if (meta == null || MetaBandsProp == null) return null;
        try { return MetaBandsProp.GetValue(meta) as IList; } catch { return null; }
    }

    internal static IList EnsureMetaTabs(object meta)
    {
        if (meta == null || MetaTabsProp == null) return null;
        try
        {
            if (MetaTabsProp.GetValue(meta) is IList existing)
                return existing;
            if (MetaTabsProp.CanWrite && Activator.CreateInstance(MetaTabsProp.PropertyType) is IList created)
            {
                MetaTabsProp.SetValue(meta, created);
                return created;
            }
        }
        catch { }
        return null;
    }

    internal static IList EnsureMetaBands(object meta)
    {
        if (meta == null || MetaBandsProp == null) return null;
        try
        {
            if (MetaBandsProp.GetValue(meta) is IList existing)
                return existing;
            if (MetaBandsProp.CanWrite && Activator.CreateInstance(MetaBandsProp.PropertyType) is IList created)
            {
                MetaBandsProp.SetValue(meta, created);
                return created;
            }
        }
        catch { }
        return null;
    }

    internal static IDictionary GetMetaRules(object meta)
    {
        if (meta == null || MetaRulesProp == null) return null;
        try { return MetaRulesProp.GetValue(meta) as IDictionary; } catch { return null; }
    }

    internal static string GetTabId(object tab)
    {
        if (tab == null || TabIdProp == null) return null;
        try { return TabIdProp.GetValue(tab) as string; } catch { return null; }
    }

    internal static string GetTabName(object tab)
    {
        if (tab == null || TabNameProp == null) return null;
        try { return TabNameProp.GetValue(tab) as string; } catch { return null; }
    }

    internal static object CreateTabInstance(string id, string name)
    {
        if (BagsTabType == null) return null;
        try
        {
            object tab = Activator.CreateInstance(BagsTabType);
            TabIdProp?.SetValue(tab, id ?? "");
            TabNameProp?.SetValue(tab, name ?? "");
            return tab;
        }
        catch
        {
            return null;
        }
    }

    internal static void ShowNotice(string message)
    {
        if (string.IsNullOrEmpty(message)) return;
        try
        {
            if (TabUINoticeMethod != null)
            {
                TabUINoticeMethod.Invoke(null, new object[] { message });
                return;
            }
        }
        catch { }

        try
        {
            SystemNotificationPanel.ShowNotificationSafe(message, true);
        }
        catch { }
    }
}
