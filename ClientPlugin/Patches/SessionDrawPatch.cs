using System;
using HarmonyLib;
using Sandbox.Game.World;
using SESensorView.Rendering;

namespace SESensorView.Patches
{
    [HarmonyPatch(typeof(MySession), nameof(MySession.Draw))]
    internal static class SessionDrawPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            try
            {
                TrailRenderer.Draw();
                TacticalOverlayRenderer.Draw();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SessionDrawPatch.Postfix");
            }
        }
    }
}
