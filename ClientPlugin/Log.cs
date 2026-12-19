using System;
using Sandbox.Game.Gui;
using VRage.Game;
using VRage.Utils;

namespace SESensorView
{
    internal static class Log
    {
        private const string Prefix = "[SensorView] ";

        public static void Info(string message)
        {
            if (MyLog.Default != null)
                MyLog.Default.WriteLine(Prefix + message);
        }

        public static void Error(Exception ex, string context)
        {
            if (MyLog.Default != null)
                MyLog.Default.WriteLine(Prefix + "ERROR (" + context + "): " + ex);
        }

        public static void Hud(string message, int ms = 2000, string font = MyFontEnum.White)
        {
            try
            {
                if (MyHud.Notifications == null)
                    return;

                var notif = new MyHudNotification(MyStringId.GetOrCompute(Prefix + message), ms, font);
                MyHud.Notifications.Add(notif);
            }
            catch
            {
                // Ignore HUD notification errors if HUD is not ready
            }
        }
    }
}
