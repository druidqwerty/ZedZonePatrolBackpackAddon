using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace ZedZone.PatrolBackpackAddon;

internal static class SafeHarmonyPatcher
{
    internal static int AppliedCount { get; private set; }
    internal static int FailedCount { get; private set; }

    internal static void ResetCounters()
    {
        AppliedCount = 0;
        FailedCount = 0;
    }

    internal static bool TryPatch(
        Harmony harmony,
        ManualLogSource log,
        string label,
        MethodBase target,
        MethodInfo prefix = null,
        MethodInfo postfix = null,
        MethodInfo finalizer = null,
        int? prefixPriority = null,
        int? postfixPriority = null)
    {
        if (target == null)
        {
            FailedCount++;
            log?.LogWarning($"[Harmony] Missing target for {label}");
            return false;
        }

        try
        {
            var pre = prefix != null ? new HarmonyMethod(prefix) : null;
            if (pre != null && prefixPriority.HasValue)
                pre.priority = prefixPriority.Value;

            var post = postfix != null ? new HarmonyMethod(postfix) : null;
            if (post != null && postfixPriority.HasValue)
                post.priority = postfixPriority.Value;

            var fin = finalizer != null ? new HarmonyMethod(finalizer) : null;

            harmony.Patch(target, prefix: pre, postfix: post, finalizer: fin);
            AppliedCount++;
            return true;
        }
        catch (Exception ex)
        {
            FailedCount++;
            log?.LogWarning($"[Harmony] Failed to patch {label}: {ex.Message}");
            return false;
        }
    }
}
