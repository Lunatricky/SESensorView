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

        public static SensorViewServerPlugin Instance { get; private set; }

        private ServerConfig _config;
        private TrackStreamer _streamer;
        private ServerReplayRecorder _recorder;
        private ITorchSessionManager _sessionManager;

        internal ServerReplayRecorder Recorder => _recorder;

        public override void Init(ITorchBase torch)
        {
            base.Init(torch);
            Instance = this;
            _config = ServerConfig.Load(StoragePath);
            _streamer = new TrackStreamer(_config);
            _recorder = new ServerReplayRecorder(_config, StoragePath);

            _sessionManager = torch.Managers.GetManager<ITorchSessionManager>();
            if (_sessionManager != null)
                _sessionManager.SessionStateChanged += OnSessionStateChanged;

            Log.Info("SensorViewServer v1.0.0 initialized (Enabled={0}, AllowAllPlayers={1}, Rate={2}Hz, Range={3}m, AutoRecord={4}, RecRate={5}Hz).",
                _config.Enabled, _config.AllowAllPlayers, _config.UpdateRateHz, _config.BroadcastRangeMeters,
                _config.AutoRecordReplays, _config.ReplayRecordRateHz);
        }

        private void OnSessionStateChanged(ITorchSession session, TorchSessionState newState)
        {
            if (newState == TorchSessionState.Loaded)
            {
                _streamer?.Register();
                if (_config != null && _config.Enabled && _config.AutoRecordReplays && _recorder != null)
                {
                    string msg;
                    _recorder.Start(null, out msg);
                }
            }
            else if (newState == TorchSessionState.Unloading)
            {
                if (_recorder != null && _recorder.IsRecording)
                {
                    string summary;
                    _recorder.Stop("world unload", out summary);
                }
                _streamer?.Unregister();
            }
        }

        public override void Update()
        {
            base.Update();
            _streamer?.Update();
            _recorder?.Update();
        }

        public override void Dispose()
        {
            if (_sessionManager != null)
                _sessionManager.SessionStateChanged -= OnSessionStateChanged;

            if (_recorder != null && _recorder.IsRecording)
            {
                string summary;
                _recorder.Stop("server shutdown", out summary);
            }

            _streamer?.Unregister();
            _config?.Save(StoragePath);
            Instance = null;
            base.Dispose();
        }
    }
}
