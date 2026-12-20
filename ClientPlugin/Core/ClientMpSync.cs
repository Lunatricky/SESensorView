using System;
using System.IO;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using SESensorView.Replay;
using VRageMath;

namespace SESensorView.Core
{
    internal static class ClientMpSync
    {
        public const ushort ChannelId = 49271;
        private const byte MsgSubscribe = 1;
        private const byte MsgTrackBatch = 2;
        private const byte MsgImpactEvent = 3;

        private static bool _registered;
        private static int _heartbeatCounter;
        private static bool _lastSentEnabled;

        public static bool IsInMultiplayer => MySession.Static != null && MyMultiplayer.Static != null;
        public static bool IsConnectedToServer => IsInMultiplayer && !Sync.IsServer;

        public static void UpdateTick()
        {
            if (!IsInMultiplayer)
            {
                if (_registered)
                    Unregister();
                return;
            }

            if (!_registered)
                Register();

            // Only remote clients subscribe to Torch dedicated-server track streaming
            if (!IsConnectedToServer)
                return;

            Config cfg = Config.Current;
            bool wantSync = cfg.Enabled && cfg.UseServerSync;
            _heartbeatCounter++;

            // Send immediate update on state change or every 10 seconds (600 ticks) as keepalive
            if (wantSync != _lastSentEnabled || _heartbeatCounter >= 600)
            {
                _heartbeatCounter = 0;
                _lastSentEnabled = wantSync;
                SendSubscribe(wantSync);
            }
        }

        public static void Register()
        {
            if (_registered)
                return;

            try
            {
                if (MyAPIGateway.Multiplayer == null)
                    return;

                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(ChannelId, OnServerMessage);
                _registered = true;
                _heartbeatCounter = 600; // trigger immediate subscribe on next tick
                Log.Info("Registered MP SensorView sync handler on channel " + ChannelId);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ClientMpSync.Register");
            }
        }

        public static void Unregister()
        {
            if (!_registered)
                return;

            try
            {
                if (MyAPIGateway.Multiplayer != null)
                    MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(ChannelId, OnServerMessage);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ClientMpSync.Unregister");
            }
            finally
            {
                _registered = false;
                _lastSentEnabled = false;
                _heartbeatCounter = 0;
            }
        }

        private static void SendSubscribe(bool enabled)
        {
            try
            {
                if (MyAPIGateway.Multiplayer == null)
                    return;

                byte[] payload = new byte[] { MsgSubscribe, enabled ? (byte)1 : (byte)0 };
                MyAPIGateway.Multiplayer.SendMessageToServer(ChannelId, payload, true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ClientMpSync.SendSubscribe");
            }
        }

        private static void OnServerMessage(ushort handlerId, byte[] data, ulong senderId, bool isArrivedFromServer)
        {
            if (!isArrivedFromServer || data == null || data.Length < 2)
                return;

            try
            {
                using (var ms = new MemoryStream(data))
                using (var br = new BinaryReader(ms))
                {
                    byte msgType = br.ReadByte();
                    if (msgType == MsgTrackBatch)
                    {
                        ushort count = br.ReadUInt16();
                        for (int i = 0; i < count; i++)
                        {
                            long entityId = br.ReadInt64();
                            byte flags = br.ReadByte();
                            long ownerId = br.ReadInt64();
                            double px = br.ReadDouble();
                            double py = br.ReadDouble();
                            double pz = br.ReadDouble();
                            float vx = br.ReadSingle();
                            float vy = br.ReadSingle();
                            float vz = br.ReadSingle();
                            string name = br.ReadString();

                            bool isSmall = (flags & 1) != 0;
                            bool isVanillaMissile = (flags & 2) != 0;
                            TrackManager.IngestServerTrack(
                                entityId,
                                name,
                                isVanillaMissile,
                                isSmall,
                                ownerId,
                                new Vector3D(px, py, pz),
                                new Vector3D(vx, vy, vz));
                        }
                    }
                    else if (msgType == MsgImpactEvent)
                    {
                        double px = br.ReadDouble();
                        double py = br.ReadDouble();
                        double pz = br.ReadDouble();
                        bool isSmall = br.ReadByte() != 0;
                        long ownerId = br.ReadInt64();
                        TrackManager.IngestServerImpact(new Vector3D(px, py, pz), isSmall, ownerId);
                    }
                    else if (msgType == CoopReplaySync.PacketTypeReplaySync)
                    {
                        CoopReplaySync.OnReplaySyncPacket(br);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ClientMpSync.OnServerMessage");
            }
        }
    }
}
