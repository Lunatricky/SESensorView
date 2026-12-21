using System;
using System.Text;
using Sandbox.ModAPI;
using VRage.Input;

namespace SESensorView.Core
{
    /// <summary>Client-only chat commands: /svhelp, /svkeys, /svconfig, /svsettings.</summary>
    internal static class ChatCommands
    {
        private const string Sender = "SensorView";
        private static bool _hooked;

        public static void EnsureHooked()
        {
            if (_hooked)
                return;

            try
            {
                if (MyAPIGateway.Utilities == null)
                    return;

                MyAPIGateway.Utilities.MessageEntered += OnMessageEntered;
                _hooked = true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ChatCommands.EnsureHooked");
            }
        }

        public static void Unhook()
        {
            if (!_hooked)
                return;

            try
            {
                if (MyAPIGateway.Utilities != null)
                    MyAPIGateway.Utilities.MessageEntered -= OnMessageEntered;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ChatCommands.Unhook");
            }

            _hooked = false;
        }

        private static void OnMessageEntered(string messageText, ref bool sendToOthers)
        {
            if (string.IsNullOrEmpty(messageText))
                return;

            string cmd = messageText.Trim();
            if (string.Equals(cmd, "/svhelp", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cmd, "/svkeys", StringComparison.OrdinalIgnoreCase))
            {
                sendToOthers = false;
                try
                {
                    ShowKeybinds();
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "ChatCommands.ShowKeybinds");
                }
                return;
            }

            if (string.Equals(cmd, "/svconfig", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cmd, "/svsettings", StringComparison.OrdinalIgnoreCase))
            {
                sendToOthers = false;
                try
                {
                    Plugin.Instance?.OpenConfigDialog();
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "ChatCommands.OpenConfigDialog");
                }
            }
        }

        private static void ShowKeybinds()
        {
            Config cfg = Config.Current;
            var utils = MyAPIGateway.Utilities;
            if (utils == null)
                return;

            const string mod = "Ctrl+Alt+";
            var sb = new StringBuilder(512);
            sb.Append("Keybinds").Append(cfg.HotkeysEnabled ? "" : " (hotkeys DISABLED in config)").Append(":\n");
            Line(sb, "Toggle Sensor View", mod + KeyName(cfg.ToggleOverlayKey));
            Line(sb, "Settings UI", mod + KeyName(cfg.OpenSettingsKey) + " (or /svconfig)");
            Line(sb, "X-Ray Mode", mod + KeyName(cfg.ToggleXRayKey));
            Line(sb, "Clear Trails/Heatmap/Overlays", mod + KeyName(cfg.ClearTrailsKey));
            Line(sb, "Damage Heatmap", mod + KeyName(cfg.ToggleHeatmapKey));
            Line(sb, "Clear Heatmap", mod + KeyName(cfg.ClearTrailsKey) + " (or Settings > Clear All)");
            Line(sb, "Slow-Mo Slower / Faster", mod + KeyName(cfg.SlowerTimeKey) + " / " + mod + KeyName(cfg.FasterTimeKey) + " (offline SP)");
            Line(sb, "Pause", mod + KeyName(cfg.PauseTimeKey) + " (offline SP)");
            Line(sb, "+1 Tick Step", mod + KeyName(cfg.StepTickKey) + " (while paused)");
            Line(sb, "Record Replay", mod + KeyName(cfg.ToggleRecordKey));
            Line(sb, "Replay Browser", mod + KeyName(cfg.OpenReplayBrowserKey) + " (or Settings > Replays...)");
            Line(sb, "Playback Scrubber", "Play/Pause, Reverse, +/-1 frame & speed buttons in the Replay Browser");
            sb.Append("Chat: /svhelp (/svkeys) lists keybinds; /svconfig (/svsettings) opens Settings.");

            utils.ShowMessage(Sender, sb.ToString());
        }

        private static void Line(StringBuilder sb, string label, string keys)
        {
            sb.Append("  ").Append(label).Append(": ").Append(keys).Append('\n');
        }

        private static string KeyName(MyKeys key)
        {
            switch (key)
            {
                case MyKeys.OemSemicolon: return ";";
                case MyKeys.OemPeriod: return ".";
                case MyKeys.OemComma: return ",";
                case MyKeys.OemMinus: return "-";
                case MyKeys.OemPlus: return "+";
                case MyKeys.OemQuestion: return "/";
                case MyKeys.OemTilde: return "~";
                case MyKeys.OemOpenBrackets: return "[";
                case MyKeys.OemCloseBrackets: return "]";
                case MyKeys.OemQuotes: return "'";
                case MyKeys.OemPipe: return "\\";
                default:
                    string s = key.ToString();
                    if (s.Length == 2 && s[0] == 'D' && char.IsDigit(s[1]))
                        return s.Substring(1);
                    return s;
            }
        }
    }
}
