using System;
using HarmonyLib;
using Sandbox.Game.World;
using SESensorView.Rendering;
using SESensorView.Replay;

namespace SESensorView.Patches
{
    [HarmonyPatch(typeof(MySession), nameof(MySession.DrawSync))]
    internal static class SessionDrawPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            try
            {
                TrailRenderer.Draw();
                TacticalOverlayRenderer.Draw();
                RangeOverlayRenderer.Draw();
                ReplayRenderer.Draw();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SessionDrawPatch.Postfix");
            }
        }
    }
}
