using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using SpaceEngineers.Game.ModAPI;
using VRage.Game.Entity;
using VRageMath;

namespace SESensorView.Core
{
    internal struct AntennaRangeEntry
    {
        public MyCubeBlock Block;
        public long EntityId;
        public Vector3D Center;
        public float Radius;
        public bool IsBeacon;
        public SensorRelation Relation;
    }

    internal struct AntennaPulseEvent
    {
        public MyCubeBlock Block;
        public Vector3D Center;
        public float MaxRadius;
        public bool TurnedOn;
        public double StartSimTime;
        public SensorRelation Relation;
    }

    internal struct TurretRangeEntry
    {
        public MyCubeBlock Block;
        public Vector3D Center;
        public float Range;
        public bool IsCtc;
        public SensorRelation Relation;
        public double DistSqToCam;
    }

    internal struct SensorZoneEntry
    {
        public MySensorBlock Block;
        public MatrixD WorldMatrix;
        public Vector3 LocalMin;
        public Vector3 LocalMax;
        public bool IsActive;
        public SensorRelation Relation;
        public double DistSqToCam;
    }

    internal static class RangeOverlayManager
    {
        public const float PulseOnDurationSeconds = 1.5f;
        public const float PulseOffDurationSeconds = 1.2f;

        private const int ScanIntervalTicks = 10; // 6 Hz at 60 TPS
        private const int MaxPulseEvents = 32;
        private const int MaxRenderedAntennas = 64;
        private const int MaxRenderedTurrets = 64;
        private const int MaxRenderedSensors = 64;

        private static readonly List<AntennaRangeEntry> ActiveAntennasList = new List<AntennaRangeEntry>(32);
        private static readonly List<AntennaPulseEvent> ActivePulsesList = new List<AntennaPulseEvent>(MaxPulseEvents);
        private static readonly List<TurretRangeEntry> ActiveTurretsList = new List<TurretRangeEntry>(64);
        private static readonly List<SensorZoneEntry> ActiveSensorsList = new List<SensorZoneEntry>(32);

        private static readonly Dictionary<long, bool> AntennaBroadcastStates = new Dictionary<long, bool>(128);
        private static readonly Dictionary<long, float> AntennaLastRadii = new Dictionary<long, float>(128);
        private static readonly HashSet<long> SeenAntennaIds = new HashSet<long>();
        private static readonly List<long> StaleAntennaIds = new List<long>(32);

        private static readonly Comparison<TurretRangeEntry> CompareTurretByDistSq =
            (a, b) => a.DistSqToCam.CompareTo(b.DistSqToCam);
        private static readonly Comparison<SensorZoneEntry> CompareSensorByDistSq =
            (a, b) => a.DistSqToCam.CompareTo(b.DistSqToCam);

        private static int _tickCounter;

        public static IReadOnlyList<AntennaRangeEntry> ActiveAntennas => ActiveAntennasList;
        public static IReadOnlyList<AntennaPulseEvent> ActivePulses => ActivePulsesList;
        public static IReadOnlyList<TurretRangeEntry> ActiveTurrets => ActiveTurretsList;
        public static IReadOnlyList<SensorZoneEntry> ActiveSensors => ActiveSensorsList;

        public static void Clear()
        {
            ActiveAntennasList.Clear();
            ActivePulsesList.Clear();
            ActiveTurretsList.Clear();
            ActiveSensorsList.Clear();
            AntennaBroadcastStates.Clear();
            AntennaLastRadii.Clear();
            SeenAntennaIds.Clear();
            StaleAntennaIds.Clear();
            _tickCounter = 0;
        }

        public static void ResetSession()
        {
            Clear();
        }

        public static void UpdateSimulationTick()
        {
            Config cfg = Config.Current;
            if (!cfg.Enabled)
                return;

            bool anyEnabled = cfg.ShowAntennaRanges || cfg.ShowTurretRanges || cfg.ShowSensorZones;
            if (!anyEnabled)
            {
                if (ActiveAntennasList.Count > 0 || ActivePulsesList.Count > 0 ||
                    ActiveTurretsList.Count > 0 || ActiveSensorsList.Count > 0 ||
                    AntennaBroadcastStates.Count > 0)
                {
                    Clear();
                }
                return;
            }

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            double now = TrackManager.CurrentSimTime;
            _tickCounter++;

            if (_tickCounter % ScanIntervalTicks == 1)
            {
                ScanGridsAndBlocks(cfg, now);
            }
            else
            {
                RefreshLiveTransforms(cfg);
            }

            if (!cfg.ShowAntennaRanges)
            {
                if (ActiveAntennasList.Count > 0) ActiveAntennasList.Clear();
                if (ActivePulsesList.Count > 0) ActivePulsesList.Clear();
                if (AntennaBroadcastStates.Count > 0)
                {
                    AntennaBroadcastStates.Clear();
                    AntennaLastRadii.Clear();
                }
            }
            else
            {
                PruneExpiredPulses(now);
            }

            if (!cfg.ShowTurretRanges && ActiveTurretsList.Count > 0)
                ActiveTurretsList.Clear();

            if (!cfg.ShowSensorZones && ActiveSensorsList.Count > 0)
                ActiveSensorsList.Clear();
        }

        private static void ScanGridsAndBlocks(Config cfg, double now)
        {
            bool scanAntennas = cfg.ShowAntennaRanges;
            bool scanTurrets = cfg.ShowTurretRanges;
            bool scanSensors = cfg.ShowSensorZones;

            if (scanAntennas)
            {
                ActiveAntennasList.Clear();
                SeenAntennaIds.Clear();
            }

            if (scanTurrets)
                ActiveTurretsList.Clear();

            if (scanSensors)
                ActiveSensorsList.Clear();

            var entities = MyEntities.GetEntities();
            if (entities == null)
                return;

            bool hasCamera = MySector.MainCamera != null;
            Vector3D camPos = hasCamera ? MySector.MainCamera.Position : Vector3D.Zero;
            double maxDist = Math.Max(cfg.MaxTelemetryDistanceMeters, 15000.0);
            double maxDistSq = maxDist * maxDist;

            foreach (MyEntity entity in entities)
            {
                var grid = entity as MyCubeGrid;
                if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview || grid.PositionComp == null)
                    continue;

                Vector3D gridCenter = grid.PositionComp.WorldAABB.Center;
                if (hasCamera && Vector3D.DistanceSquared(camPos, gridCenter) > maxDistSq)
                    continue;

                SensorRelation gridRelation = SensorRelation.Neutral;
                bool relationResolved = false;

                foreach (MyCubeBlock block in grid.GetFatBlocks())
                {
                    if (block == null || block.Closed || block.MarkedForClose)
                        continue;

                    // 1. Radio Antennas & Beacons + ON/OFF pulse detection
                    if (scanAntennas)
                    {
                        var radioAntenna = block as MyRadioAntenna;
                        if (radioAntenna != null)
                        {
                            var apiAntenna = radioAntenna as IMyRadioAntenna;
                            bool isBroadcasting = radioAntenna.IsWorking &&
                                (apiAntenna != null ? apiAntenna.EnableBroadcasting : radioAntenna.EnableBroadcasting.Value);
                            float radius = apiAntenna != null ? apiAntenna.Radius : radioAntenna.GetRadius();

                            if (!relationResolved)
                            {
                                gridRelation = RelationHelper.ClassifyGrid(grid);
                                relationResolved = true;
                            }

                            ProcessBroadcaster(radioAntenna, false, isBroadcasting, radius, gridRelation, now);
                            continue;
                        }

                        var beacon = block as MyBeacon;
                        if (beacon != null)
                        {
                            var apiBeacon = beacon as IMyBeacon;
                            bool isBroadcasting = beacon.IsWorking;
                            float radius = apiBeacon != null
                                ? apiBeacon.Radius
                                : (beacon.RadioBroadcaster != null ? beacon.RadioBroadcaster.BroadcastRadius : 0f);

                            if (!relationResolved)
                            {
                                gridRelation = RelationHelper.ClassifyGrid(grid);
                                relationResolved = true;
                            }

                            ProcessBroadcaster(beacon, true, isBroadcasting, radius, gridRelation, now);
                            continue;
                        }
                    }

                    // 2. Vanilla Turrets & Custom Turret Controllers (CTC)
                    if (scanTurrets)
                    {
                        var turret = block as MyLargeTurretBase;
                        if (turret != null)
                        {
                            if (turret.IsWorking)
                            {
                                float range = turret.ShootRange;
                                if (range <= 0f)
                                {
                                    var apiTurret = turret as IMyLargeTurretBase;
                                    if (apiTurret != null)
                                        range = apiTurret.Range;
                                }

                                if (range >= 5f)
                                {
                                    if (!relationResolved)
                                    {
                                        gridRelation = RelationHelper.ClassifyGrid(grid);
                                        relationResolved = true;
                                    }

                                    Vector3D pos = turret.WorldMatrix.Translation;
                                    ActiveTurretsList.Add(new TurretRangeEntry
                                    {
                                        Block = turret,
                                        Center = pos,
                                        Range = range,
                                        IsCtc = false,
                                        Relation = gridRelation,
                                        DistSqToCam = hasCamera ? Vector3D.DistanceSquared(camPos, pos) : 0.0
                                    });
                                }
                            }
                            continue;
                        }

                        var ctc = block as IMyTurretControlBlock;
                        if (ctc != null)
                        {
                            if (ctc.IsWorking && ctc.AIEnabled && ctc.Range >= 5f)
                            {
                                if (!relationResolved)
                                {
                                    gridRelation = RelationHelper.ClassifyGrid(grid);
                                    relationResolved = true;
                                }

                                Vector3D pos = block.WorldMatrix.Translation;
                                ActiveTurretsList.Add(new TurretRangeEntry
                                {
                                    Block = block,
                                    Center = pos,
                                    Range = ctc.Range,
                                    IsCtc = true,
                                    Relation = gridRelation,
                                    DistSqToCam = hasCamera ? Vector3D.DistanceSquared(camPos, pos) : 0.0
                                });
                            }
                            continue;
                        }
                    }

                    // 3. Sensor Blocks (exact asymmetric oriented detection box)
                    if (scanSensors)
                    {
                        var sensor = block as MySensorBlock;
                        if (sensor != null && sensor.IsWorking)
                        {
                            Vector3 min = sensor.FieldMin;
                            Vector3 max = sensor.FieldMax;
                            if (Vector3.DistanceSquared(min, max) < 0.01f)
                            {
                                min = new Vector3(-sensor.LeftExtend, -sensor.BottomExtend, -sensor.FrontExtend);
                                max = new Vector3(sensor.RightExtend, sensor.TopExtend, sensor.BackExtend);
                            }

                            if (!relationResolved)
                            {
                                gridRelation = RelationHelper.ClassifyGrid(grid);
                                relationResolved = true;
                            }

                            MatrixD wm = sensor.WorldMatrix;
                            ActiveSensorsList.Add(new SensorZoneEntry
                            {
                                Block = sensor,
                                WorldMatrix = wm,
                                LocalMin = min,
                                LocalMax = max,
                                IsActive = sensor.IsActive,
                                Relation = gridRelation,
                                DistSqToCam = hasCamera ? Vector3D.DistanceSquared(camPos, wm.Translation) : 0.0
                            });
                        }
                    }
                }
            }

            // Clean up tracked antenna states for blocks that were destroyed/despawned
            if (scanAntennas && AntennaBroadcastStates.Count > SeenAntennaIds.Count)
            {
                StaleAntennaIds.Clear();
                foreach (var kvp in AntennaBroadcastStates)
                {
                    if (!SeenAntennaIds.Contains(kvp.Key))
                        StaleAntennaIds.Add(kvp.Key);
                }

                for (int i = 0; i < StaleAntennaIds.Count; i++)
                {
                    long id = StaleAntennaIds[i];
                    AntennaBroadcastStates.Remove(id);
                    AntennaLastRadii.Remove(id);
                }
            }

            // Enforce distance-priority caps to keep frame times crisp on turret-heavy fleets
            if (scanTurrets && ActiveTurretsList.Count > MaxRenderedTurrets)
            {
                ActiveTurretsList.Sort(CompareTurretByDistSq);
                ActiveTurretsList.RemoveRange(MaxRenderedTurrets, ActiveTurretsList.Count - MaxRenderedTurrets);
            }

            if (scanSensors && ActiveSensorsList.Count > MaxRenderedSensors)
            {
                ActiveSensorsList.Sort(CompareSensorByDistSq);
                ActiveSensorsList.RemoveRange(MaxRenderedSensors, ActiveSensorsList.Count - MaxRenderedSensors);
            }
        }

        private static void ProcessBroadcaster(
            MyCubeBlock block,
            bool isBeacon,
            bool isBroadcasting,
            float radius,
            SensorRelation relation,
            double now)
        {
            long id = block.EntityId;
            SeenAntennaIds.Add(id);

            float trackedRadius = radius > 1f ? radius : 1f;
            float prevRadius;
            if (!AntennaLastRadii.TryGetValue(id, out prevRadius))
                prevRadius = trackedRadius;

            bool prevState;
            if (AntennaBroadcastStates.TryGetValue(id, out prevState))
            {
                if (prevState != isBroadcasting)
                {
                    float pulseRadius = isBroadcasting ? trackedRadius : Math.Max(prevRadius, trackedRadius);
                    if (pulseRadius > 1f)
                    {
                        EmitPulse(block, block.WorldMatrix.Translation, pulseRadius, isBroadcasting, now, relation);
                    }
                }
            }

            AntennaBroadcastStates[id] = isBroadcasting;
            if (radius > 1f)
                AntennaLastRadii[id] = radius;

            if (isBroadcasting && radius > 1f && ActiveAntennasList.Count < MaxRenderedAntennas)
            {
                ActiveAntennasList.Add(new AntennaRangeEntry
                {
                    Block = block,
                    EntityId = id,
                    Center = block.WorldMatrix.Translation,
                    Radius = radius,
                    IsBeacon = isBeacon,
                    Relation = relation
                });
            }
        }

        private static void EmitPulse(
            MyCubeBlock block,
            Vector3D center,
            float maxRadius,
            bool turnedOn,
            double now,
            SensorRelation relation)
        {
            if (ActivePulsesList.Count >= MaxPulseEvents)
                ActivePulsesList.RemoveAt(0);

            ActivePulsesList.Add(new AntennaPulseEvent
            {
                Block = block,
                Center = center,
                MaxRadius = maxRadius,
                TurnedOn = turnedOn,
                StartSimTime = now,
                Relation = relation
            });
        }

        private static void RefreshLiveTransforms(Config cfg)
        {
            if (cfg.ShowAntennaRanges)
            {
                for (int i = ActiveAntennasList.Count - 1; i >= 0; i--)
                {
                    AntennaRangeEntry entry = ActiveAntennasList[i];
                    if (entry.Block == null || entry.Block.Closed || entry.Block.MarkedForClose)
                    {
                        ActiveAntennasList.RemoveAt(i);
                        continue;
                    }

                    entry.Center = entry.Block.WorldMatrix.Translation;
                    ActiveAntennasList[i] = entry;
                }

                for (int i = 0; i < ActivePulsesList.Count; i++)
                {
                    AntennaPulseEvent ev = ActivePulsesList[i];
                    if (ev.Block != null && !ev.Block.Closed && !ev.Block.MarkedForClose)
                    {
                        ev.Center = ev.Block.WorldMatrix.Translation;
                        ActivePulsesList[i] = ev;
                    }
                }
            }

            if (cfg.ShowTurretRanges)
            {
                for (int i = ActiveTurretsList.Count - 1; i >= 0; i--)
                {
                    TurretRangeEntry entry = ActiveTurretsList[i];
                    if (entry.Block == null || entry.Block.Closed || entry.Block.MarkedForClose)
                    {
                        ActiveTurretsList.RemoveAt(i);
                        continue;
                    }

                    entry.Center = entry.Block.WorldMatrix.Translation;
                    ActiveTurretsList[i] = entry;
                }
            }

            if (cfg.ShowSensorZones)
            {
                for (int i = ActiveSensorsList.Count - 1; i >= 0; i--)
                {
                    SensorZoneEntry entry = ActiveSensorsList[i];
                    if (entry.Block == null || entry.Block.Closed || entry.Block.MarkedForClose)
                    {
                        ActiveSensorsList.RemoveAt(i);
                        continue;
                    }

                    entry.WorldMatrix = entry.Block.WorldMatrix;
                    entry.IsActive = entry.Block.IsActive;
                    ActiveSensorsList[i] = entry;
                }
            }
        }

        private static void PruneExpiredPulses(double now)
        {
            for (int i = ActivePulsesList.Count - 1; i >= 0; i--)
            {
                AntennaPulseEvent ev = ActivePulsesList[i];
                float duration = ev.TurnedOn ? PulseOnDurationSeconds : PulseOffDurationSeconds;
                double age = now - ev.StartSimTime;
                if (age > duration || age < -0.5)
                    ActivePulsesList.RemoveAt(i);
            }
        }
    }
}
