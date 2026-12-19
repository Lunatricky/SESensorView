using System;
using System.Reflection;
using HarmonyLib;
using SESensorView.Rendering;
using VRage.Render11.Resources;
using VRageRender;

namespace SESensorView.Patches
{
    [HarmonyPatch]
    internal static class RenderScenePatch
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(MyRender11), "DrawGameScene");
        }

        private static void Postfix(IRtvBindable renderTarget)
        {
            try
            {
                var pass = Plugin.ShaderPass as SensorShaderPass;
                pass?.Render(renderTarget);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "RenderScenePatch.Postfix");
            }
        }
    }
}
