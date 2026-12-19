using System;
using HarmonyLib;
using Sandbox.Game.Gui;
using SESensorView.Rendering;

namespace SESensorView.Patches
{
    [HarmonyPatch(typeof(MyGuiScreenHudSpace), nameof(MyGuiScreenHudSpace.Draw))]
    internal static class HudDrawPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            try
            {
                HudTelemetryRenderer.Draw();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HudDrawPatch.Postfix");
            }
        }
    }
}
