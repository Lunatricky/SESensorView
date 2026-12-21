using System;
using System.IO;
using System.Xml.Serialization;
using VRage.FileSystem;
using VRage.Input;

namespace SESensorView
{
    public enum GridTrackFilter
    {
        AllMovingGrids = 0,
        SmallGridsOnly = 1,
        AllGrids = 2
    }

    public class Config
    {
        public static Config Current { get; private set; } = new Config();

        // Master & feature toggles
        public bool Enabled { get; set; } = false;
        public bool EnableSensorShader { get; set; } = true;
        public bool XRayMode { get; set; } = false; // Occluded by terrain by default (A2)
        public bool UseMeshSilhouettes { get; set; } = true; // 3D block-accurate silhouettes (false = OBB box)
        public bool ShowTrails { get; set; } = true;
        public bool ShowPhaseColors { get; set; } = true; // Phase 6B: PB script phase-colored trails + HUD badge
        public bool ShowTelemetry { get; set; } = true;
        public bool ShowImpactMarkers { get; set; } = true;
        public bool ShowDamageHeatmap { get; set; } = true;
        public bool ShowVelocityVectors { get; set; } = true;
        public bool TrackVanillaMissiles { get; set; } = true;
        public bool TrackBallistics { get; set; } = true;
        public bool IndividualBulletsInSlowMo { get; set; } = true;
        public bool UseServerSync { get; set; } = true;
        public bool ShowTargetLocks { get; set; } = true;
        public bool ShowCpaMissDistance { get; set; } = true;
        public bool ShowTurretAimLines { get; set; } = false;
        public bool ShowSeekerCones { get; set; } = true;
        public bool ShowAntennaRanges { get; set; } = false;
        public bool ShowTurretRanges { get; set; } = false;
        public bool ShowSensorZones { get; set; } = false;
        public bool ShowGridNames { get; set; } = true; // Compact grid-name tags above grids without a telemetry box

        // Tracking filters & impact triggers (B1)
        public GridTrackFilter TrackFilter { get; set; } = GridTrackFilter.AllMovingGrids;
        public float MinSpeedMetersPerSec { get; set; } = 3.0f;
        public float ImpactDecelThresholdMps { get; set; } = 35.0f;
        public int ImpactBlockDropThreshold { get; set; } = 2;
        public int MaxTrailPoints { get; set; } = 600;
        public int SampleIntervalTicks { get; set; } = 2;
        public float TrailLifetimeSeconds { get; set; } = 90.0f;
        public float ImpactMarkerLifetimeSeconds { get; set; } = 7.0f; // hit markers fade out fast (was tied to 90 s trail lifetime)
        public float HeatmapLifetimeSeconds { get; set; } = 180.0f;

        // Replay recording (Phase 4A)
        public int ReplayRecordRateHz { get; set; } = 30;
        public bool AutoRecordInSp { get; set; } = false;
        public bool IncludeReplayProxyMeshes { get; set; } = true;
        public bool SyncCoopReplayTimeline { get; set; } = true;
        public float TrailThickness { get; set; } = 0.25f;
        public int MaxTrackedObjects { get; set; } = 128;

        // Telemetry HUD
        public float MaxTelemetryDistanceMeters { get; set; } = 15000.0f;
        public int MaxTelemetryLabels { get; set; } = 24;
        public float TelemetryTextScale { get; set; } = 0.55f;

        // Hotkeys (all require Ctrl+Alt to avoid colliding with SE or Advanced Shaders)
        public bool HotkeysEnabled { get; set; } = true;
        public MyKeys ToggleOverlayKey { get; set; } = MyKeys.V;
        public MyKeys ToggleXRayKey { get; set; } = MyKeys.X;
        public MyKeys ToggleHeatmapKey { get; set; } = MyKeys.H;
        public MyKeys ToggleRecordKey { get; set; } = MyKeys.R;
        public MyKeys ClearTrailsKey { get; set; } = MyKeys.C;
        public MyKeys SlowerTimeKey { get; set; } = MyKeys.OemMinus;
        public MyKeys FasterTimeKey { get; set; } = MyKeys.OemPlus;
        public MyKeys PauseTimeKey { get; set; } = MyKeys.P;
        public MyKeys StepTickKey { get; set; } = MyKeys.OemPeriod;
        public MyKeys OpenSettingsKey { get; set; } = MyKeys.K;
        public MyKeys OpenReplayBrowserKey { get; set; } = MyKeys.L;

        private static string GetConfigPath()
        {
            string storageDir = Path.Combine(MyFileSystem.UserDataPath, "Storage");
            return Path.Combine(storageDir, "SensorView.xml");
        }

        public static void Load()
        {
            try
            {
                string path = GetConfigPath();
                if (!File.Exists(path))
                {
                    Current = new Config();
                    return;
                }

                var serializer = new XmlSerializer(typeof(Config));
                using (var stream = File.OpenRead(path))
                {
                    var loaded = serializer.Deserialize(stream) as Config;
                    Current = loaded ?? new Config();
                }
                bool migrated = false;
                if (Current.OpenSettingsKey == MyKeys.OemSemicolon || Current.OpenSettingsKey == MyKeys.O)
                {
                    Current.OpenSettingsKey = MyKeys.K;
                    migrated = true;
                }
                Current.Clamp();
                if (migrated)
                {
                    Save();
                    Log.Info("Migrated OpenSettingsKey from ; / O to K (Ctrl+Alt+K)");
                }
                Log.Info("Loaded config from " + path);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Config.Load");
                Current = new Config();
            }
        }

        public static void Save()
        {
            try
            {
                Current.Clamp();
                string path = GetConfigPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var serializer = new XmlSerializer(typeof(Config));
                using (var stream = File.Create(path))
                {
                    serializer.Serialize(stream, Current);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Config.Save");
            }
        }

        public void Clamp()
        {
            if (MinSpeedMetersPerSec < 0f) MinSpeedMetersPerSec = 0f;
            if (MinSpeedMetersPerSec > 500f) MinSpeedMetersPerSec = 500f;
            if (ImpactDecelThresholdMps < 10f) ImpactDecelThresholdMps = 10f;
            if (ImpactDecelThresholdMps > 200f) ImpactDecelThresholdMps = 200f;
            if (ImpactBlockDropThreshold < 1) ImpactBlockDropThreshold = 1;
            if (ImpactBlockDropThreshold > 50) ImpactBlockDropThreshold = 50;
            if (MaxTrailPoints < 20) MaxTrailPoints = 20;
            if (MaxTrailPoints > 3600) MaxTrailPoints = 3600;
            if (SampleIntervalTicks < 1) SampleIntervalTicks = 1;
            if (SampleIntervalTicks > 30) SampleIntervalTicks = 30;
            if (TrailLifetimeSeconds < 5f) TrailLifetimeSeconds = 5f;
            if (ImpactMarkerLifetimeSeconds < 1f) ImpactMarkerLifetimeSeconds = 1f;
            if (ImpactMarkerLifetimeSeconds > 120f) ImpactMarkerLifetimeSeconds = 120f;
            if (TrailLifetimeSeconds > 600f) TrailLifetimeSeconds = 600f;
            if (HeatmapLifetimeSeconds < 10f) HeatmapLifetimeSeconds = 10f;
            if (HeatmapLifetimeSeconds > 600f) HeatmapLifetimeSeconds = 600f;
            if (ReplayRecordRateHz < 15) ReplayRecordRateHz = 15;
            if (ReplayRecordRateHz > 60) ReplayRecordRateHz = 60;
            if (TrailThickness < 0.05f) TrailThickness = 0.05f;
            if (TrailThickness > 3.0f) TrailThickness = 3.0f;
            if (MaxTrackedObjects < 8) MaxTrackedObjects = 8;
            if (MaxTrackedObjects > 512) MaxTrackedObjects = 512;
            if (MaxTelemetryDistanceMeters < 100f) MaxTelemetryDistanceMeters = 100f;
            if (MaxTelemetryDistanceMeters > 50000f) MaxTelemetryDistanceMeters = 50000f;
            if (MaxTelemetryLabels < 1) MaxTelemetryLabels = 1;
            if (MaxTelemetryLabels > 64) MaxTelemetryLabels = 64;
            if (TelemetryTextScale < 0.35f) TelemetryTextScale = 0.35f;
            if (TelemetryTextScale > 1.2f) TelemetryTextScale = 1.2f;
        }
    }
}
