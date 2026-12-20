using System;
using System.Diagnostics;
using System.IO;
using Sandbox.Engine.Multiplayer;
using Sandbox.Engine.Platform;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using SESensorView.Core;
using VRageMath;

namespace SESensorView.Replay
{
    /// <summary>
    /// Co-Op Review Timeline Sync (Phase 4C).
    /// Synchronizes replay file selection, play/pause/reverse, speed, dual-run alignment,
    /// and playback timestamp from the co-op host to connected peers on channel 49271
    /// (packet 0x10) while keeping every viewer's 360-degree spectator camera independent.
    /// </summary>
    internal static class CoopReplaySync
    {
        public const byte PacketTypeReplaySync = 0x10;
        private const byte ProtocolVersion = 1;
        private const double HeartbeatIntervalSeconds = 0.25; // ~4 Hz while playing

        private static long _lastHeartbeatTicks;
        private static bool _hasReceivedFromHost;
        private static string _missingPrimaryNotified;
        private static string _missingCompNotified;

        public static bool IsMultiplayer => MySession.Static != null && MyMultiplayer.Static != null;
        public static bool IsCoopHost => IsMultiplayer && Sync.IsServer && !Game.IsDedicated;
        public static bool IsCoopClient => IsMultiplayer && !Sync.IsServer;
        public static bool IsReceivingFromHost => IsCoopClient && Config.Current.SyncCoopReplayTimeline && _hasReceivedFromHost;
        public static string MissingFileName { get; private set; }

        public static void NotifyLocalStateChanged()
        {
            if (!IsCoopHost || !Config.Current.SyncCoopReplayTimeline)
                return;

            SendSnapshot(reliable: true);
            _lastHeartbeatTicks = Stopwatch.GetTimestamp();
        }

        public static void UpdateFrame()
        {
            if (!IsMultiplayer)
            {
                if (_hasReceivedFromHost || MissingFileName != null)
                    ResetSession();
                return;
            }

            if (!Config.Current.SyncCoopReplayTimeline)
            {
                if (_hasReceivedFromHost || MissingFileName != null)
                {
                    _hasReceivedFromHost = false;
                    MissingFileName = null;
                    _missingPrimaryNotified = null;
                    _missingCompNotified = null;
                }
                return;
            }

            if (IsCoopHost && ReplayPlaybackManager.IsActive && ReplayPlaybackManager.IsPlaying)
            {
                long now = Stopwatch.GetTimestamp();
                double elapsed = _lastHeartbeatTicks == 0L
                    ? HeartbeatIntervalSeconds
                    : (double)(now - _lastHeartbeatTicks) / Stopwatch.Frequency;

                if (elapsed >= HeartbeatIntervalSeconds)
                {
                    _lastHeartbeatTicks = now;
                    SendSnapshot(reliable: false);
                }
            }
        }

        private static void SendSnapshot(bool reliable)
        {
            try
            {
                if (MyAPIGateway.Multiplayer == null)
                    return;

                bool isActive = ReplayPlaybackManager.IsActive;
                bool isPlaying = isActive && ReplayPlaybackManager.IsPlaying;
                bool isReverse = isActive && ReplayPlaybackManager.IsReverse;
                byte flags = (byte)((isActive ? 1 : 0) | (isPlaying ? 2 : 0) | (isReverse ? 4 : 0));

                string primaryName = isActive && ReplayPlaybackManager.Primary != null
                    ? (ReplayPlaybackManager.Primary.FileName ?? string.Empty)
                    : string.Empty;
                string compName = isActive && ReplayPlaybackManager.HasComparison && ReplayPlaybackManager.Comparison != null
                    ? (ReplayPlaybackManager.Comparison.FileName ?? string.Empty)
                    : string.Empty;

                byte[] payload;
                using (var ms = new MemoryStream(128))
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write(PacketTypeReplaySync);
                    bw.Write(ProtocolVersion);
                    bw.Write(flags);
                    bw.Write((byte)ReplayPlaybackManager.SpeedIndex);
                    bw.Write((byte)ReplayPlaybackManager.AlignMode);
                    bw.Write(ReplayPlaybackManager.CurrentTime);
                    bw.Write(primaryName);
                    bw.Write(compName);
                    payload = ms.ToArray();
                }

                MyAPIGateway.Multiplayer.SendMessageToOthers(ClientMpSync.ChannelId, payload, reliable);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "CoopReplaySync.SendSnapshot");
            }
        }

        public static void OnReplaySyncPacket(BinaryReader br)
        {
            if (!IsCoopClient || !Config.Current.SyncCoopReplayTimeline)
                return;

            try
            {
                byte version = br.ReadByte();
                if (version != ProtocolVersion)
                    return;

                byte flags = br.ReadByte();
                bool isActive = (flags & 1) != 0;
                bool isPlaying = (flags & 2) != 0;
                bool isReverse = (flags & 4) != 0;

                int speedIndex = br.ReadByte();
                byte alignByte = br.ReadByte();
                double currentTime = br.ReadDouble();
                string primaryFileName = br.ReadString();
                string comparisonFileName = br.ReadString();

                _hasReceivedFromHost = true;

                if (!isActive)
                {
                    MissingFileName = null;
                    _missingPrimaryNotified = null;
                    _missingCompNotified = null;
                    if (ReplayPlaybackManager.IsActive)
                        ReplayPlaybackManager.Unload(fromCoopSync: true);
                    return;
                }

                string safePrimary = string.IsNullOrEmpty(primaryFileName) ? string.Empty : Path.GetFileName(primaryFileName);
                if (string.IsNullOrEmpty(safePrimary))
                    return;

                string replaysDir = ReplayRecorder.GetReplaysDirectory();

                bool needPrimary = !ReplayPlaybackManager.IsActive
                    || ReplayPlaybackManager.Primary == null
                    || !string.Equals(ReplayPlaybackManager.Primary.FileName, safePrimary, StringComparison.OrdinalIgnoreCase);

                if (needPrimary)
                {
                    string fullPath = Path.Combine(replaysDir, safePrimary);
                    if (!File.Exists(fullPath))
                    {
                        MissingFileName = safePrimary;
                        if (!string.Equals(_missingPrimaryNotified, safePrimary, StringComparison.OrdinalIgnoreCase))
                        {
                            _missingPrimaryNotified = safePrimary;
                            Log.Hud("CO-OP SYNC: Missing " + safePrimary + " in SensorViewReplays", 5000);
                        }
                        return;
                    }

                    MissingFileName = null;
                    _missingPrimaryNotified = null;
                    if (!ReplayPlaybackManager.LoadPrimary(fullPath, fromCoopSync: true))
                        return;
                }
                else
                {
                    MissingFileName = null;
                    _missingPrimaryNotified = null;
                }

                string safeComp = string.IsNullOrEmpty(comparisonFileName) ? string.Empty : Path.GetFileName(comparisonFileName);
                if (string.IsNullOrEmpty(safeComp))
                {
                    _missingCompNotified = null;
                    if (ReplayPlaybackManager.HasComparison)
                        ReplayPlaybackManager.ClearComparison(fromCoopSync: true);
                }
                else
                {
                    bool needComp = !ReplayPlaybackManager.HasComparison
                        || ReplayPlaybackManager.Comparison == null
                        || !string.Equals(ReplayPlaybackManager.Comparison.FileName, safeComp, StringComparison.OrdinalIgnoreCase);

                    if (needComp)
                    {
                        string compPath = Path.Combine(replaysDir, safeComp);
                        if (File.Exists(compPath))
                        {
                            _missingCompNotified = null;
                            ReplayPlaybackManager.LoadComparison(compPath, fromCoopSync: true);
                        }
                        else if (!string.Equals(_missingCompNotified, safeComp, StringComparison.OrdinalIgnoreCase))
                        {
                            _missingCompNotified = safeComp;
                            Log.Hud("CO-OP SYNC: Missing " + safeComp + " in SensorViewReplays", 4000);
                        }
                    }
                }

                DualRunAlignMode alignMode = alignByte == (byte)DualRunAlignMode.FirstImpact
                    ? DualRunAlignMode.FirstImpact
                    : DualRunAlignMode.StartTime;

                ReplayPlaybackManager.ApplyCoopSyncState(isPlaying, isReverse, speedIndex, alignMode, currentTime);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "CoopReplaySync.OnReplaySyncPacket");
            }
        }

        public static string GetUiButtonLabel()
        {
            if (!Config.Current.SyncCoopReplayTimeline)
                return "Co-op Sync: OFF";

            if (IsCoopHost)
                return "Co-op Sync: ON (Host)";

            if (IsCoopClient)
                return "Co-op Sync: ON (Client)";

            return "Co-op Sync: ON";
        }

        public static bool GetHudBadge(out string text, out Color color)
        {
            text = null;
            color = Color.White;

            if (!IsMultiplayer || !Config.Current.SyncCoopReplayTimeline)
                return false;

            if (IsCoopHost)
            {
                text = "CO-OP HOST";
                color = new Color(90, 235, 165, 245);
                return true;
            }

            if (IsCoopClient)
            {
                if (!string.IsNullOrEmpty(MissingFileName))
                {
                    text = "CO-OP MISSING: " + MissingFileName;
                    color = new Color(255, 115, 75, 245);
                    return true;
                }

                if (_hasReceivedFromHost)
                {
                    text = "CO-OP SYNC";
                    color = new Color(95, 195, 255, 245);
                    return true;
                }
            }

            return false;
        }

        public static void ResetSession()
        {
            _lastHeartbeatTicks = 0L;
            _hasReceivedFromHost = false;
            MissingFileName = null;
            _missingPrimaryNotified = null;
            _missingCompNotified = null;
        }
    }
}
