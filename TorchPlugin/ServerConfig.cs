using System;
using System.IO;
using System.Xml.Serialization;
using NLog;

namespace SensorViewServer
{
    public class ServerConfig
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        public bool Enabled { get; set; } = true;
        public bool AllowAllPlayers { get; set; } = true;
        public int UpdateRateHz { get; set; } = 15;
        public float BroadcastRangeMeters { get; set; } = 15000.0f;
        public float MinSpeedMetersPerSec { get; set; } = 3.0f;
        public int MaxTrackedObjects { get; set; } = 128;
        public float ImpactDecelThresholdMps { get; set; } = 35.0f;
        public int ImpactBlockDropThreshold { get; set; } = 2;

        // Phase 4C: Server-side background .svreplay recorder
        public bool AutoRecordReplays { get; set; } = false;
        public int ReplayRecordRateHz { get; set; } = 15;
        public string ReplayStoragePath { get; set; } = "";

        public static ServerConfig Load(string storagePath)
        {
            string path = Path.Combine(storagePath, "SensorViewServer.cfg");
            try
            {
                if (File.Exists(path))
                {
                    var ser = new XmlSerializer(typeof(ServerConfig));
                    using (var fs = File.OpenRead(path))
                    {
                        var cfg = ser.Deserialize(fs) as ServerConfig;
                        if (cfg != null)
                        {
                            cfg.Clamp();
                            return cfg;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to load SensorViewServer.cfg; using defaults.");
            }

            var fresh = new ServerConfig();
            fresh.Save(storagePath);
            return fresh;
        }

        public void Save(string storagePath)
        {
            try
            {
                Clamp();
                if (!Directory.Exists(storagePath))
                    Directory.CreateDirectory(storagePath);

                string path = Path.Combine(storagePath, "SensorViewServer.cfg");
                var ser = new XmlSerializer(typeof(ServerConfig));
                using (var fs = File.Create(path))
                    ser.Serialize(fs, this);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to save SensorViewServer.cfg.");
            }
        }

        public void Clamp()
        {
            if (UpdateRateHz < 1) UpdateRateHz = 1;
            if (UpdateRateHz > 60) UpdateRateHz = 60;
            if (BroadcastRangeMeters < 500f) BroadcastRangeMeters = 500f;
            if (BroadcastRangeMeters > 100000f) BroadcastRangeMeters = 100000f;
            if (MinSpeedMetersPerSec < 0f) MinSpeedMetersPerSec = 0f;
            if (MaxTrackedObjects < 8) MaxTrackedObjects = 8;
            if (MaxTrackedObjects > 512) MaxTrackedObjects = 512;
            if (ReplayRecordRateHz < 5) ReplayRecordRateHz = 5;
            if (ReplayRecordRateHz > 60) ReplayRecordRateHz = 60;
            if (ReplayStoragePath == null) ReplayStoragePath = string.Empty;
        }
    }
}
