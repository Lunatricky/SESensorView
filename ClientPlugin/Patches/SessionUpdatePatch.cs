using System;
using HarmonyLib;
using Sandbox.Game.World;
using SESensorView.Core;
using SESensorView.Replay;
using VRage.Library.Utils;

namespace SESensorView.Patches
{
    [HarmonyPatch(typeof(MySession))]
    internal static class SessionUpdatePatch
    {
        [HarmonyPrefix]
        [HarmonyPatch(nameof(MySession.Update), new[] { typeof(MyTimeSpan) })]
        private static bool UpdatePrefix(MySession __instance)
        {
            try
            {
                if (TimeControl.ShouldRunSimulationTick(__instance))
                    return true;

                __instance.UpdateComponentsWhilePaused();
                return false;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SessionUpdatePatch.UpdatePrefix");
                return true;
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(MySession.Update), new[] { typeof(MyTimeSpan) })]
        private static void UpdatePostfix(bool __runOriginal)
        {
            if (!__runOriginal)
                return;

            try
            {
                ChatCommands.EnsureHooked();
                ClientMpSync.UpdateTick();
                TrackManager.UpdateSimulationTick();
                DamageHeatmapManager.UpdateSimulationTick();
                BallisticTracker.UpdateSimulationTick();
                TacticalOverlayManager.UpdateSimulationTick();
                RangeOverlayManager.UpdateSimulationTick();
                ReplayRecorder.UpdateSimulationTick();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SessionUpdatePatch.UpdatePostfix");
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(MySession.Unload))]
        private static void UnloadPostfix()
        {
            ChatCommands.Unhook();
            ClientMpSync.Unregister();
            TimeControl.Reset();
            TrackManager.ResetSession();
            DamageHeatmapManager.ResetSession();
            BallisticTracker.ResetSession();
            TacticalOverlayManager.ResetSession();
            RangeOverlayManager.ResetSession();
            ReplayRecorder.ResetSession();
            ReplayPlaybackManager.ResetSession();
        }
    }
}
