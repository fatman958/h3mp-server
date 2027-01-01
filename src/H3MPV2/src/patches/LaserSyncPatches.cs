using System;
using System.Collections.Generic;
using FistVR;
using HarmonyLib;
using H3MP.Tracking;

namespace H3MP.Patches
{
    public static class LaserSyncPatches
    {
        private static readonly Dictionary<TrackedItem, AttachmentSync> attachments =
            new Dictionary<TrackedItem, AttachmentSync>();

        public static void DoPatching(Harmony harmony)
        {
            harmony.Patch(
                AccessTools.Method(typeof(TrackedItem), "InitItemType"),
                postfix: new HarmonyMethod(typeof(LaserSyncPatches).GetMethod("InitItemTypePostfix",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)));
            harmony.Patch(
                AccessTools.Method(typeof(TrackedItem), "OnDestroy"),
                prefix: new HarmonyMethod(typeof(LaserSyncPatches).GetMethod("OnDestroyPrefix",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)));
        }

        public static void InitItemTypePostfix(TrackedItem __instance)
        {
            FVRFireArmAttachment attachment = __instance.dataObject as FVRFireArmAttachment;
            LaserLightAttachment laser = attachment != null
                ? attachment.AttachmentInterface as LaserLightAttachment : null;
            if (laser == null || __instance.updateFunc == null) return;
            if (__instance.updateGivenFunc == null ||
                __instance.updateFunc.Method.Name != "UpdateAttachment" ||
                __instance.updateGivenFunc.Method.Name != "UpdateGivenAttachment")
            {
                Mod.LogWarning("H3MPV2 laser attachment uses an unsupported H3MP item layout; leaving it unchanged.");
                return;
            }
            if (__instance.attachmentInterfaceUpdateFunc != null ||
                __instance.attachmentInterfaceUpdateGivenFunc != null ||
                __instance.attachmentInterfaceDataSize != 0)
            {
                Mod.LogWarning("H3MPV2 laser attachment already has an H3MP state handler; leaving it unchanged.");
                return;
            }

            AttachmentSync sync = new AttachmentSync(__instance, laser, __instance.updateFunc);
            attachments.Add(__instance, sync);
            __instance.attachmentInterfaceDataSize = LaserState.Size;
            __instance.attachmentInterfaceUpdateFunc = sync.Write;
            __instance.attachmentInterfaceUpdateGivenFunc = sync.Apply;
            __instance.updateFunc = sync.Update;
        }

        public static void OnDestroyPrefix(TrackedItem __instance)
        {
            AttachmentSync sync;
            if (attachments.TryGetValue(__instance, out sync))
            {
                sync.RestoreAutoToggle();
                attachments.Remove(__instance);
            }
        }

        private sealed class AttachmentSync
        {
            private readonly TrackedItem item;
            private readonly LaserLightAttachment laser;
            private readonly TrackedItem.UpdateData originalUpdate;
            private bool autoToggleDisabled;
            private bool previousAutoToggle;
            private bool receivedState;

            internal AttachmentSync(TrackedItem item, LaserLightAttachment laser, TrackedItem.UpdateData originalUpdate)
            {
                this.item = item;
                this.laser = laser;
                this.originalUpdate = originalUpdate;
            }

            internal bool Update()
            {
                RestoreAutoToggle();
                bool resized = false;
                byte[] data = item.itemData.data;
                if (data != null && data.Length < LaserState.Offset + LaserState.Size)
                {
                    Array.Resize(ref data, LaserState.Offset + LaserState.Size);
                    item.itemData.data = data;
                    resized = true;
                }
                return originalUpdate() | resized;
            }

            internal void RestoreAutoToggle()
            {
                if (!autoToggleDisabled) return;
                if (laser != null) laser.UsesInteractionHeldToggle = previousAutoToggle;
                autoToggleDisabled = false;
                receivedState = false;
            }

            internal void Write(FVRFireArmAttachment attachment, ref bool modified)
            {
                modified |= LaserState.Write(item.itemData.data, laser.SettingsIndex,
                    laser.ColorSettingsIndex, laser.ZeroDistanceIndex);
            }

            internal void Apply(FVRFireArmAttachment attachment, byte[] data, ref bool modified)
            {
                int setting, color, zero;
                if (!LaserState.TryRead(data, out setting, out color, out zero)) return;
                if (laser.Settings == null || laser.ColorSettings == null || laser.ZeroDistanceValues == null ||
                    !LaserState.ValidIndex(setting, laser.Settings.Count) ||
                    !LaserState.ValidIndex(color, laser.ColorSettings.Count) ||
                    !LaserState.ValidIndex(zero, laser.ZeroDistanceValues.Length))
                {
                    Mod.LogWarning("H3MPV2 ignored invalid laser attachment state.");
                    return;
                }
                if (!autoToggleDisabled)
                {
                    previousAutoToggle = laser.UsesInteractionHeldToggle;
                    laser.UsesInteractionHeldToggle = false;
                    autoToggleDisabled = true;
                }
                bool changed = laser.SettingsIndex != setting || laser.ColorSettingsIndex != color ||
                    laser.ZeroDistanceIndex != zero;
                if (!changed && receivedState) return;
                laser.SettingsIndex = setting;
                laser.ColorSettingsIndex = color;
                laser.ZeroDistanceIndex = zero;
                laser.UpdateParams();
                receivedState = true;
                modified |= changed;
            }
        }
    }
}
