using NLog;
using Torch;
using Torch.API;
using Torch.API.Managers;
using Torch.API.Session;

namespace SensorViewServer
{
    public sealed class SensorViewServerPlugin : TorchPluginBase
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        private ServerConfig _config;
        private TrackStreamer _streamer;
        private ITorchSessionManager _sessionManager;

        public override void Init(ITorchBase torch)
        {
            base.Init(torch);
            _config = ServerConfig.Load(StoragePath);
            _streamer = new TrackStreamer(_config);

            _sessionManager = torch.Managers.GetManager<ITorchSessionManager>();
            if (_sessionManager != null)
                _sessionManager.SessionStateChanged += OnSessionStateChanged;

            Log.Info("SensorViewServer v1.0.0 initialized (Enabled={0}, AllowAllPlayers={1}, Rate={2}Hz, Range={3}m).",
                _config.Enabled, _config.AllowAllPlayers, _config.UpdateRateHz, _config.BroadcastRangeMeters);
        }

        private void OnSessionStateChanged(ITorchSession session, TorchSessionState newState)
        {
            if (newState == TorchSessionState.Loaded)
                _streamer?.Register();
            else if (newState == TorchSessionState.Unloading)
                _streamer?.Unregister();
        }

        public override void Update()
        {
            base.Update();
            _streamer?.Update();
        }

        public override void Dispose()
        {
            if (_sessionManager != null)
                _sessionManager.SessionStateChanged -= OnSessionStateChanged;

            _streamer?.Unregister();
            _config?.Save(StoragePath);
            base.Dispose();
        }
    }
}
