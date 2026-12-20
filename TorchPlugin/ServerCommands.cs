using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;

namespace SensorViewServer
{
    [Category("svrec")]
    public sealed class ServerCommands : CommandModule
    {
        private ServerReplayRecorder GetRecorder()
        {
            var plugin = Context.Plugin as SensorViewServerPlugin ?? SensorViewServerPlugin.Instance;
            return plugin != null ? plugin.Recorder : null;
        }

        [Command("start", "Start recording a server-side Sensor View .svreplay file. Usage: !svrec start [name]")]
        [Permission(MyPromoteLevel.Admin)]
        public void Start(string name = null)
        {
            ServerReplayRecorder rec = GetRecorder();
            if (rec == null)
            {
                Context.Respond("SensorViewServer recorder is not initialized.");
                return;
            }

            string msg;
            rec.Start(name, out msg);
            Context.Respond("[SensorView] " + msg);
        }

        [Command("stop", "Stop and finalize the active Sensor View server replay recording.")]
        [Permission(MyPromoteLevel.Admin)]
        public void Stop()
        {
            ServerReplayRecorder rec = GetRecorder();
            if (rec == null)
            {
                Context.Respond("SensorViewServer recorder is not initialized.");
                return;
            }

            string summary;
            rec.Stop("stopped by admin", out summary);
            Context.Respond("[SensorView] " + summary);
        }

        [Command("status", "Show Sensor View server replay recorder status.")]
        [Permission(MyPromoteLevel.Admin)]
        public void Status()
        {
            ServerReplayRecorder rec = GetRecorder();
            if (rec == null)
            {
                Context.Respond("SensorViewServer recorder is not initialized.");
                return;
            }

            Context.Respond("[SensorView] " + rec.GetStatusSummary());
        }
    }
}
