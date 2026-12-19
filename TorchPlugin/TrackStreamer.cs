using System;
using System.Collections.Generic;
using System.IO;
using NLog;
using Sandbox.Game.Entities;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRageMath;

namespace SensorViewServer
{
    internal sealed class TrackStreamer
    {
        public const ushort ChannelId = 49271;
        private const byte MsgSubscribe = 1;
        private const byte MsgTrackBatch = 2;
        private const byte MsgImpactEvent = 3;

        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        private sealed class TrackState
        {
            public long EntityId;
            public string Name;
            public bool IsSmallGrid;
            public bool IsVanillaMissile;
            public long OwnerId;
            public Vector3D Position;
            public Vector3D Velocity;
            public float Speed;
            public int LastBlocksCount;
            public int CooldownTicks;
        }

        private readonly ServerConfig _config;
        private readonly Dictionary<ulong, int> _subscribers = new Dictionary<ulong, int>();
        private readonly Dictionary<long, TrackState> _tracks = new Dictionary<long, TrackState>(128);
        private readonly HashSet<long> _seenThisTick = new HashSet<long>();
        private readonly List<long> _toRemove = new List<long>(32);
        private readonly List<MyEntity> _missileScratch = new List<MyEntity>(64);
        private readonly List<IMyPlayer> _playerScratch = new List<IMyPlayer>(32);

        private bool _registered;
        private int _tickCounter;

        public TrackStreamer(ServerConfig config)
        {
            _config = config;
        }

        public void Register()
        {
            if (_registered || MyAPIGateway.Multiplayer == null)
                return;

            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(ChannelId, OnClientMessage);
            _registered = true;
            Log.Info("SensorViewServer registered network channel {0}.", ChannelId);
        }

        public void Unregister()
        {
            if (!_registered)
                return;

            try
            {
                if (MyAPIGateway.Multiplayer != null)
                    MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(ChannelId, OnClientMessage);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error unregistering SensorViewServer network channel.");
            }
            finally
            {
                _registered = false;
                _subscribers.Clear();
                _tracks.Clear();
            }
        }

        private void OnClientMessage(ushort handlerId, byte[] data, ulong senderId, bool isArrivedFromServer)
        {
            if (isArrivedFromServer || data == null || data.Length < 2)
                return;

            if (data[0] != MsgSubscribe)
                return;

            bool enable = data[1] != 0;
            if (!enable)
            {
                _subscribers.Remove(senderId);
                return;
            }

            if (!IsAuthorized(senderId))
            {
                _subscribers.Remove(senderId);
                return;
            }

            // Refresh subscriber TTL (~30 seconds at 60Hz)
            _subscribers[senderId] = 1800;
        }

        private bool IsAuthorized(ulong steamId)
        {
            if (!_config.Enabled)
                return false;

            if (_config.AllowAllPlayers)
                return true;

            return MySession.Static != null && MySession.Static.IsUserAdmin(steamId);
        }

        public void Update()
        {
            if (!_registered || !_config.Enabled || MySession.Static == null)
                return;

            // Decay subscriber TTLs
            if (_subscribers.Count == 0)
            {
                if (_tracks.Count > 0)
                    _tracks.Clear();
                return;
            }

            var expired = new List<ulong>();
            var keys = new List<ulong>(_subscribers.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                ulong id = keys[i];
                int ttl = _subscribers[id] - 1;
                if (ttl <= 0)
                    expired.Add(id);
                else
                    _subscribers[id] = ttl;
            }
            for (int i = 0; i < expired.Count; i++)
                _subscribers.Remove(expired[i]);

            if (_subscribers.Count == 0)
                return;

            SampleEntities();

            _tickCounter++;
            int sendInterval = Math.Max(1, 60 / _config.UpdateRateHz);
            if (_tickCounter >= sendInterval)
            {
                _tickCounter = 0;
                BroadcastSnapshots();
            }
        }

        private void SampleEntities()
        {
            _seenThisTick.Clear();

            var entities = MyEntities.GetEntities();
            if (entities != null)
            {
                foreach (MyEntity entity in entities)
                {
                    var grid = entity as MyCubeGrid;
                    if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview || grid.Physics == null)
                        continue;

                    Vector3D vel = grid.Physics.LinearVelocity;
                    float speed = (float)vel.Length();
                    bool already = _tracks.ContainsKey(grid.EntityId);
                    if (!already)
                    {
                        if (_tracks.Count >= _config.MaxTrackedObjects || speed < _config.MinSpeedMetersPerSec)
                            continue;
                    }

                    Vector3D pos = grid.PositionComp != null ? grid.PositionComp.WorldAABB.Center : grid.WorldMatrix.Translation;
                    long ownerId = grid.BigOwners != null && grid.BigOwners.Count > 0
                        ? grid.BigOwners[0]
                        : (grid.SmallOwners != null && grid.SmallOwners.Count > 0 ? grid.SmallOwners[0] : 0L);

                    string name = string.IsNullOrEmpty(grid.DisplayName) ? "Grid" : grid.DisplayName;
                    if (name.Length > 32) name = name.Substring(0, 32);

                    UpdateTrack(grid.EntityId, name, grid.GridSizeEnum == MyCubeSize.Small, false, ownerId, pos, vel, speed, grid.BlocksCount);
                    _seenThisTick.Add(grid.EntityId);
                }
            }

            if (MyMissiles.Static != null)
            {
                _missileScratch.Clear();
                var sphere = new BoundingSphereD(Vector3D.Zero, 1000000.0);
                MyMissiles.Static.GetAllMissilesInSphere(ref sphere, _missileScratch);

                for (int i = 0; i < _missileScratch.Count; i++)
                {
                    var missile = _missileScratch[i] as MyMissile;
                    if (missile == null || missile.Closed || missile.MarkedForClose)
                        continue;

                    if (!_tracks.ContainsKey(missile.EntityId) && _tracks.Count >= _config.MaxTrackedObjects)
                        continue;

                    Vector3D pos = missile.PositionComp != null ? missile.PositionComp.GetPosition() : Vector3D.Zero;
                    Vector3D vel = missile.LinearVelocity;
                    float speed = (float)vel.Length();

                    UpdateTrack(missile.EntityId, "Rocket", true, true, missile.Owner, pos, vel, speed, 1);
                    _seenThisTick.Add(missile.EntityId);
                }
            }

            // Detect disappeared / destroyed entities and broadcast impact events
            _toRemove.Clear();
            foreach (var kv in _tracks)
            {
                if (!_seenThisTick.Contains(kv.Key))
                {
                    TrackState st = kv.Value;
                    BroadcastImpact(st.Position, st.IsSmallGrid, st.OwnerId);
                    _toRemove.Add(kv.Key);
                }
            }
            for (int i = 0; i < _toRemove.Count; i++)
                _tracks.Remove(_toRemove[i]);
        }

        private void UpdateTrack(long entityId, string name, bool isSmall, bool isVanillaMissile, long ownerId, Vector3D pos, Vector3D vel, float speed, int blocksCount)
        {
            TrackState st;
            if (!_tracks.TryGetValue(entityId, out st))
            {
                st = new TrackState
                {
                    EntityId = entityId,
                    Name = name,
                    IsSmallGrid = isSmall,
                    IsVanillaMissile = isVanillaMissile,
                    OwnerId = ownerId,
                    Position = pos,
                    Velocity = vel,
                    Speed = speed,
                    LastBlocksCount = blocksCount
                };
                _tracks[entityId] = st;
                return;
            }

            if (st.CooldownTicks > 0)
                st.CooldownTicks--;

            // B1 server-side impact trigger for custom PB missiles
            if (isSmall && !isVanillaMissile && st.CooldownTicks == 0)
            {
                float speedDrop = st.Speed - speed;
                bool sharpDecel = st.Speed > 40.0f && speedDrop >= _config.ImpactDecelThresholdMps;
                bool blockDrop = st.LastBlocksCount > 0 && st.Speed > 15.0f && (st.LastBlocksCount - blocksCount) >= _config.ImpactBlockDropThreshold;
                if (sharpDecel || blockDrop)
                {
                    st.CooldownTicks = 90; // 1.5s cooldown
                    BroadcastImpact(pos, true, ownerId);
                }
            }

            st.Name = name;
            st.OwnerId = ownerId;
            st.Position = pos;
            st.Velocity = vel;
            st.Speed = speed;
            st.LastBlocksCount = blocksCount;
        }

        private void BroadcastSnapshots()
        {
            if (_tracks.Count == 0 || MyAPIGateway.Multiplayer == null || MyAPIGateway.Players == null)
                return;

            _playerScratch.Clear();
            MyAPIGateway.Players.GetPlayers(_playerScratch);
            double maxRangeSq = (double)_config.BroadcastRangeMeters * _config.BroadcastRangeMeters;

            for (int p = 0; p < _playerScratch.Count; p++)
            {
                IMyPlayer player = _playerScratch[p];
                if (player == null || player.IsBot || !_subscribers.ContainsKey(player.SteamUserId))
                    continue;

                Vector3D playerPos = player.GetPosition();
                var inRange = new List<TrackState>(32);
                foreach (var st in _tracks.Values)
                {
                    if (Vector3D.DistanceSquared(playerPos, st.Position) <= maxRangeSq)
                        inRange.Add(st);
                }

                if (inRange.Count == 0)
                    continue;

                using (var ms = new MemoryStream(64 + inRange.Count * 64))
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write(MsgTrackBatch);
                    bw.Write((ushort)inRange.Count);
                    for (int i = 0; i < inRange.Count; i++)
                    {
                        TrackState st = inRange[i];
                        byte flags = (byte)((st.IsSmallGrid ? 1 : 0) | (st.IsVanillaMissile ? 2 : 0));
                        bw.Write(st.EntityId);
                        bw.Write(flags);
                        bw.Write(st.OwnerId);
                        bw.Write(st.Position.X);
                        bw.Write(st.Position.Y);
                        bw.Write(st.Position.Z);
                        bw.Write((float)st.Velocity.X);
                        bw.Write((float)st.Velocity.Y);
                        bw.Write((float)st.Velocity.Z);
                        bw.Write(st.Name ?? string.Empty);
                    }

                    MyAPIGateway.Multiplayer.SendMessageTo(ChannelId, ms.ToArray(), player.SteamUserId, false);
                }
            }
        }

        private void BroadcastImpact(Vector3D pos, bool isSmall, long ownerId)
        {
            if (_subscribers.Count == 0 || MyAPIGateway.Multiplayer == null || MyAPIGateway.Players == null)
                return;

            byte[] payload;
            using (var ms = new MemoryStream(40))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(MsgImpactEvent);
                bw.Write(pos.X);
                bw.Write(pos.Y);
                bw.Write(pos.Z);
                bw.Write(isSmall ? (byte)1 : (byte)0);
                bw.Write(ownerId);
                payload = ms.ToArray();
            }

            _playerScratch.Clear();
            MyAPIGateway.Players.GetPlayers(_playerScratch);
            double maxRangeSq = (double)_config.BroadcastRangeMeters * _config.BroadcastRangeMeters;

            for (int p = 0; p < _playerScratch.Count; p++)
            {
                IMyPlayer player = _playerScratch[p];
                if (player == null || player.IsBot || !_subscribers.ContainsKey(player.SteamUserId))
                    continue;

                if (Vector3D.DistanceSquared(player.GetPosition(), pos) <= maxRangeSq)
                    MyAPIGateway.Multiplayer.SendMessageTo(ChannelId, payload, player.SteamUserId, true);
            }
        }
    }
}
