using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.Graphics;
using SESensorView.Core;
using SESensorView.Replay;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.Utils;
using VRage.Utils;
using VRageMath;

namespace SESensorView.Rendering
{
    internal static class HudTelemetryRenderer
    {
        private const string BlankTexture = @"Textures\GUI\Blank.dds";
        private static readonly List<LabelCandidate> Candidates = new List<LabelCandidate>(64);
        private static readonly List<BallisticLabelCandidate> BallisticCandidates = new List<BallisticLabelCandidate>(64);
        private static readonly List<BurstCluster> BurstClusters = new List<BurstCluster>(32);
        private static readonly Stack<BurstCluster> BurstClusterPool = new Stack<BurstCluster>(32);

        // Rapid-fire burst label: one per (firing grid | firing owner, ammo, relation)
        private const double SpatialClusterRadiusSq = 85.0 * 85.0;
        private const float BurstStackGap = 0.004f;

        private struct BallisticLabelCandidate
        {
            public string Text;
            public SensorRelation Relation;
            public double Distance;
            public Vector2 ScreenNorm;
            public bool IsHeavy;
            // Anchored to a firing entity's AABB center: draw below its ship box, stacked
            public bool EntityAnchored;
            public long AnchorEntityId;
            public string SortKey;
            public int StackIndex;
        }

        private sealed class BurstCluster
        {
            public string AmmoLabel;
            public SensorRelation Relation;
            public long FiringGridEntityId;
            public long FiringOwnerEntityId;
            public Vector3D PositionSum;
            public Vector3D FirstPosition;
            public float SpeedSum;
            public int Count;

            public void Reset()
            {
                AmmoLabel = null;
                Relation = SensorRelation.Neutral;
                FiringGridEntityId = 0L;
                FiringOwnerEntityId = 0L;
                PositionSum = Vector3D.Zero;
                FirstPosition = Vector3D.Zero;
                SpeedSum = 0f;
                Count = 0;
            }
        }

        private struct LabelCandidate
        {
            public TrackedObject Track;
            public double Distance;
            public Vector2 ScreenNorm;
        }

        public static void Draw()
        {
            if (MySession.Static == null || MySector.MainCamera == null)
                return;

            // Always show the compact sim-speed banner when slow-mo or pause is active
            DrawTimeControlBanner();

            // Always show the REC indicator while recording a replay
            DrawRecordingBanner();

            // Replay ghost telemetry & bottom timeline scrubber when replay playback is active
            ReplayHudRenderer.Draw();

            Config cfg = Config.Current;
            if (!cfg.Enabled)
                return;

            if (cfg.ShowDamageHeatmap)
                DrawDamageHeatmapBanner();

            if (!cfg.ShowTelemetry && !cfg.ShowTargetLocks && !cfg.ShowCpaMissDistance && !cfg.ShowGridNames)
                return;

            var cam = MySector.MainCamera;
            Vector3D camPos = cam.Position;
            Vector3D camFwd = cam.ForwardVector;
            double maxDistSq = (double)cfg.MaxTelemetryDistanceMeters * cfg.MaxTelemetryDistanceMeters;
            double now = TrackManager.CurrentSimTime;

            BoxedEntityIds.Clear();
            OccupiedRects.Clear();
            GroupRepCache.Clear();

            if (cfg.ShowTelemetry)
            {
                Candidates.Clear();
                foreach (TrackedObject track in TrackManager.ActiveTracks)
                {
                    if (!track.IsAlive)
                        continue;

                    Vector3D worldPos = track.LastPosition;
                    Vector3D toTarget = worldPos - camPos;
                    double distSq = toTarget.LengthSquared();
                    if (distSq > maxDistSq || distSq < 4.0)
                        continue;

                    // Must be in front of the camera
                    if (Vector3D.Dot(toTarget, camFwd) <= 0.0)
                        continue;

                    Vector3D ndc = cam.WorldToScreen(ref worldPos);
                    if (ndc.Z < 0.0 || ndc.Z > 1.0)
                        continue;

                    if (ndc.X < -0.98 || ndc.X > 0.98 || ndc.Y < -0.98 || ndc.Y > 0.98)
                        continue;

                    float normX = (float)((ndc.X + 1.0) * 0.5);
                    float normY = (float)((1.0 - ndc.Y) * 0.5);

                    Candidates.Add(new LabelCandidate
                    {
                        Track = track,
                        Distance = Math.Sqrt(distSq),
                        ScreenNorm = new Vector2(normX, normY)
                    });
                }

                if (Candidates.Count > 0)
                {
                    // Nearest targets first so clutter cap keeps the most relevant callouts
                    Candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));

                    int maxLabels = cfg.MaxTelemetryLabels;
                    float scale = cfg.TelemetryTextScale;
                    int drawnBoxes = 0;

                    for (int i = 0; i < Candidates.Count && drawnBoxes < maxLabels; i++)
                    {
                        long boxId = Candidates[i].Track.EntityId;
                        MyEntity trackEnt;
                        var trackGrid = MyEntities.TryGetEntityById(boxId, out trackEnt) ? trackEnt as MyCubeGrid : null;
                        if (trackGrid != null)
                        {
                            // One box per physically connected group (rotors, pistons, hinges, connectors, landing gear):
                            // only the group's main grid gets a box while connected; detached ships split back out.
                            MyCubeGrid groupRep = GetGroupRepresentative(trackGrid);
                            if (groupRep != trackGrid || BoxedEntityIds.Contains(groupRep.EntityId))
                                continue;
                        }

                        DrawTelemetryBox(Candidates[i], now, scale);
                        BoxedEntityIds.Add(boxId);
                        drawnBoxes++;
                    }
                }

                if (cfg.TrackBallistics)
                {
                    DrawBallisticLabels(camPos, camFwd, maxDistSq, cfg);
                }
            }

            // Lock cards first so grid-name labels can avoid them
            if (cfg.ShowTargetLocks)
            {
                DrawTargetLockLabels(camPos, camFwd, maxDistSq, cfg);
            }

            if (cfg.ShowGridNames)
            {
                DrawGridNameLabels(camPos, camFwd, maxDistSq, cfg);
            }

            if (cfg.ShowCpaMissDistance)
            {
                DrawCpaLabels(camPos, camFwd, maxDistSq, now, cfg);
            }
        }

        private static void DrawBallisticLabels(Vector3D camPos, Vector3D camFwd, double maxDistSq, Config cfg)
        {
            var cam = MySector.MainCamera;
            if (cam == null)
                return;

            var tracks = BallisticTracker.ActiveTracks;
            if (tracks.Count == 0)
                return;

            bool perBullet = cfg.IndividualBulletsInSlowMo && TimeControl.IsModified;

            BallisticCandidates.Clear();
            for (int c = 0; c < BurstClusters.Count; c++)
            {
                BurstClusters[c].Reset();
                BurstClusterPool.Push(BurstClusters[c]);
            }
            BurstClusters.Clear();

            for (int i = 0; i < tracks.Count; i++)
            {
                BallisticTrack bt = tracks[i];
                if (!bt.IsAlive)
                    continue;

                Vector3D pos = bt.LastPosition;
                Vector3D toTarget = pos - camPos;
                double distSq = toTarget.LengthSquared();
                if (distSq > maxDistSq || distSq < 2.0)
                    continue;

                if (bt.IsHeavy || perBullet)
                {
                    Vector2 screen;
                    if (!TryProject(cam, camPos, camFwd, pos, out screen))
                        continue;

                    double dist = Math.Sqrt(distSq);
                    BallisticCandidates.Add(new BallisticLabelCandidate
                    {
                        Text = string.Format("{0} | {1:0} m/s | {2}", bt.AmmoLabel, bt.Speed, FormatDist(dist)),
                        Relation = bt.Relation,
                        Distance = dist,
                        ScreenNorm = screen,
                        IsHeavy = bt.IsHeavy
                    });
                    continue;
                }

                // Rapid-fire rounds: grid-fired bursts group per firing grid (never per gun barrel),
                // hand-weapon shots per firing owner, unknown shooters by spatial proximity.
                BurstCluster matched = null;
                for (int c = 0; c < BurstClusters.Count; c++)
                {
                    BurstCluster cl = BurstClusters[c];
                    if (cl.Relation != bt.Relation || !string.Equals(cl.AmmoLabel, bt.AmmoLabel, StringComparison.Ordinal))
                        continue;

                    if (bt.FiringGridEntityId != 0L)
                    {
                        if (cl.FiringGridEntityId == bt.FiringGridEntityId) { matched = cl; break; }
                    }
                    else if (bt.FiringOwnerEntityId != 0L)
                    {
                        if (cl.FiringGridEntityId == 0L && cl.FiringOwnerEntityId == bt.FiringOwnerEntityId) { matched = cl; break; }
                    }
                    else if (cl.FiringGridEntityId == 0L && cl.FiringOwnerEntityId == 0L &&
                             Vector3D.DistanceSquared(cl.FirstPosition, pos) <= SpatialClusterRadiusSq)
                    {
                        matched = cl;
                        break;
                    }
                }

                if (matched == null)
                {
                    matched = BurstClusterPool.Count > 0 ? BurstClusterPool.Pop() : new BurstCluster();
                    matched.AmmoLabel = bt.AmmoLabel;
                    matched.Relation = bt.Relation;
                    matched.FiringGridEntityId = bt.FiringGridEntityId;
                    matched.FiringOwnerEntityId = bt.FiringGridEntityId != 0L ? 0L : bt.FiringOwnerEntityId;
                    matched.FirstPosition = pos;
                    BurstClusters.Add(matched);
                }

                matched.PositionSum += pos;
                matched.SpeedSum += bt.Speed;
                matched.Count++;
            }

            // Convert burst clusters to compact summary labels
            for (int c = 0; c < BurstClusters.Count; c++)
            {
                BurstCluster cl = BurstClusters[c];
                if (cl.Count <= 0)
                    continue;

                Vector3D centroid = cl.PositionSum / cl.Count;
                float avgSpeed = cl.SpeedSum / cl.Count;

                Vector2 screen;
                Vector3D anchorPos;
                bool anchored = false;
                long anchorId = cl.FiringGridEntityId != 0L ? cl.FiringGridEntityId : cl.FiringOwnerEntityId;

                if (anchorId != 0L && TryGetEntityCenter(anchorId, out anchorPos) &&
                    TryProject(cam, camPos, camFwd, anchorPos, out screen))
                {
                    anchored = true;
                }
                else
                {
                    // Shooter off-screen or gone: follow the averaged bullet centroid (smooth, no barrel hopping)
                    anchorPos = centroid;
                    if (!TryProject(cam, camPos, camFwd, anchorPos, out screen))
                        continue;
                }

                // Range reported to the bullets themselves, not the shooter
                double dist = (centroid - camPos).Length();
                string distStr = FormatDist(dist);
                string text = cl.Count > 1
                    ? string.Format("{0} x{1} | {2:0} m/s | {3}", cl.AmmoLabel, cl.Count, avgSpeed, distStr)
                    : string.Format("{0} | {1:0} m/s | {2}", cl.AmmoLabel, avgSpeed, distStr);

                BallisticCandidates.Add(new BallisticLabelCandidate
                {
                    Text = text,
                    Relation = cl.Relation,
                    Distance = (anchorPos - camPos).Length(),
                    ScreenNorm = screen,
                    IsHeavy = false,
                    EntityAnchored = anchored,
                    AnchorEntityId = anchored ? anchorId : 0L,
                    SortKey = cl.AmmoLabel
                });
            }

            if (BallisticCandidates.Count == 0)
                return;

            // Heavy shells first, then nearest; anchored stacks deterministic by ammo name
            BallisticCandidates.Sort(CompareBallistic);

            // Assign stack slots for labels sharing the same anchor entity
            for (int i = 0; i < BallisticCandidates.Count; i++)
            {
                BallisticLabelCandidate item = BallisticCandidates[i];
                if (!item.EntityAnchored)
                    continue;
                int slot = 0;
                for (int j = 0; j < i; j++)
                {
                    if (BallisticCandidates[j].EntityAnchored && BallisticCandidates[j].AnchorEntityId == item.AnchorEntityId)
                        slot++;
                }
                item.StackIndex = slot;
                BallisticCandidates[i] = item;
            }

            int maxLabels = Math.Min(BallisticCandidates.Count, 16);
            float scale = Math.Max(0.42f, cfg.TelemetryTextScale * 0.85f);

            // Ship telemetry boxes are vertically centred on the grid centre with 2 text lines;
            // anchored burst boxes start just below that box.
            float shipLineH = MyGuiManager.MeasureString(MyFontEnum.White, "Ag", cfg.TelemetryTextScale).Y;
            float shipHalfH = (shipLineH * 2f + 0.004f * 2.5f) * 0.5f;

            for (int i = 0; i < maxLabels; i++)
            {
                BallisticLabelCandidate item = BallisticCandidates[i];
                Color accent = RelationHelper.GetColor(item.Relation);
                Vector2 sz = MyGuiManager.MeasureString(MyFontEnum.White, item.Text, scale);
                float padX = 0.004f;
                float padY = 0.0025f;
                float boxW = sz.X + padX * 2f;
                float boxH = sz.Y + padY * 2f;

                Vector2 topLeft;
                if (item.EntityAnchored)
                {
                    // Same left edge as the ship box (+0.012), below it, stacked per ammo type
                    topLeft = new Vector2(
                        item.ScreenNorm.X + 0.012f,
                        item.ScreenNorm.Y + shipHalfH + BurstStackGap + item.StackIndex * (boxH + BurstStackGap));
                }
                else
                {
                    topLeft = new Vector2(item.ScreenNorm.X + 0.008f, item.ScreenNorm.Y - boxH * 0.5f);
                }
                topLeft.X = MathHelper.Clamp(topLeft.X, 0.005f, Math.Max(0.005f, 0.995f - boxW));
                topLeft.Y = MathHelper.Clamp(topLeft.Y, 0.005f, Math.Max(0.005f, 0.995f - boxH));

                MyGuiManager.DrawSpriteBatch(
                    BlankTexture,
                    topLeft,
                    new Vector2(boxW, boxH),
                    new Color(10, 14, 18, 175),
                    MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                    useFullClientArea: true);

                MyGuiManager.DrawSpriteBatch(
                    BlankTexture,
                    topLeft,
                    new Vector2(0.002f, boxH),
                    accent,
                    MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                    useFullClientArea: true);

                MyGuiManager.DrawString(
                    MyFontEnum.White,
                    item.Text,
                    new Vector2(topLeft.X + padX + 0.0015f, topLeft.Y + padY),
                    scale,
                    item.IsHeavy ? accent : new Color(235, 240, 245, 255),
                    MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                    useFullClientArea: true);
            }
        }

        private static readonly Comparison<BallisticLabelCandidate> CompareBallistic = (a, b) =>
        {
            if (a.IsHeavy != b.IsHeavy) return a.IsHeavy ? -1 : 1;
            if (a.EntityAnchored && b.EntityAnchored && a.AnchorEntityId == b.AnchorEntityId)
                return string.CompareOrdinal(a.SortKey, b.SortKey);
            int d = a.Distance.CompareTo(b.Distance);
            if (d != 0) return d;
            int e = a.AnchorEntityId.CompareTo(b.AnchorEntityId);
            if (e != 0) return e;
            return string.CompareOrdinal(a.SortKey, b.SortKey);
        };

        private static string FormatDist(double dist)
        {
            return dist >= 1000.0
                ? string.Format("{0:0.0} km", dist / 1000.0)
                : string.Format("{0:0} m", dist);
        }

        private static bool TryProject(MyCamera cam, Vector3D camPos, Vector3D camFwd, Vector3D pos, out Vector2 screen)
        {
            screen = Vector2.Zero;
            if (Vector3D.Dot(pos - camPos, camFwd) <= 0.0)
                return false;
            Vector3D ndc = cam.WorldToScreen(ref pos);
            if (ndc.Z < 0.0 || ndc.Z > 1.0 || ndc.X < -0.98 || ndc.X > 0.98 || ndc.Y < -0.98 || ndc.Y > 0.98)
                return false;
            screen = new Vector2((float)((ndc.X + 1.0) * 0.5), (float)((1.0 - ndc.Y) * 0.5));
            return true;
        }

        private static bool TryGetEntityCenter(long entityId, out Vector3D center)
        {
            center = Vector3D.Zero;
            MyEntity ent;
            if (!MyEntities.TryGetEntityById(entityId, out ent) || ent == null || ent.Closed || ent.MarkedForClose || ent.PositionComp == null)
                return false;
            center = ent.PositionComp.WorldAABB.Center;
            return true;
        }

        private static void DrawTelemetryBox(LabelCandidate item, double now, float scale)
        {
            TrackedObject track = item.Track;
            Color accent = RelationHelper.GetColor(track.Relation);

            string distStr = item.Distance >= 1000.0
                ? string.Format("{0:0.00} km", item.Distance / 1000.0)
                : string.Format("{0:0} m", item.Distance);

            double flightTime = Math.Max(0.0, now - track.FirstSeenSimTime);
            string line1 = (Config.Current.ShowPhaseColors && !string.IsNullOrEmpty(track.ActivePhase))
                ? string.Format("{0} [{1}]  [{2}]", Truncate(track.Name, 20), track.ActivePhase, distStr)
                : string.Format("{0}  [{1}]", Truncate(track.Name, 20), distStr);
            string line2 = string.Format("{0:0.0} m/s | {1:0.0}G | {2:0.0}s", track.Speed, track.GLoad, flightTime);

            float k = DistanceScale(item.Distance);
            scale = Math.Max(MinScaledTextScale, scale * k);

            Vector2 size1 = MyGuiManager.MeasureString(MyFontEnum.White, line1, scale);
            Vector2 size2 = MyGuiManager.MeasureString(MyFontEnum.White, line2, scale);

            float padX = 0.005f * k;
            float padY = 0.004f * k;
            float boxW = Math.Max(size1.X, size2.X) + padX * 2f;
            float lineH = Math.Max(size1.Y, size2.Y);
            float boxH = lineH * 2f + padY * 2.5f;

            // Offset slightly up-right from the target dot so it doesn't obscure the object
            Vector2 topLeft = new Vector2(item.ScreenNorm.X + 0.012f * k, item.ScreenNorm.Y - boxH * 0.5f);
            topLeft.X = MathHelper.Clamp(topLeft.X, 0.005f, 0.995f - boxW);
            topLeft.Y = MathHelper.Clamp(topLeft.Y, 0.005f, 0.995f - boxH);
            OccupiedRects.Add(new ScreenRect { X = topLeft.X, Y = topLeft.Y, W = boxW, H = boxH });

            // Target reticle dot
            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                item.ScreenNorm,
                new Vector2(0.005f, 0.008f),
                accent,
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
                useFullClientArea: true);

            // Dark translucent box background
            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                topLeft,
                new Vector2(boxW, boxH),
                new Color(10, 14, 18, 195),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            // Left accent bar
            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                topLeft,
                new Vector2(0.0022f * k, boxH),
                accent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            // Text lines
            MyGuiManager.DrawString(
                MyFontEnum.White,
                line1,
                new Vector2(topLeft.X + padX + 0.002f * k, topLeft.Y + padY),
                scale,
                accent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawString(
                MyFontEnum.White,
                line2,
                new Vector2(topLeft.X + padX + 0.002f * k, topLeft.Y + padY + lineH),
                scale,
                new Color(230, 235, 240, 255),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);
        }

        private static void DrawTimeControlBanner()
        {
            string text = TimeControl.GetStatusText();
            if (string.IsNullOrEmpty(text))
                return;

            const float scale = 0.7f;
            Vector2 textSize = MyGuiManager.MeasureString(MyFontEnum.White, text, scale);
            float padX = 0.012f;
            float padY = 0.006f;
            Vector2 boxSize = new Vector2(textSize.X + padX * 2f, textSize.Y + padY * 2f);
            Vector2 centerTop = new Vector2(0.5f, 0.025f);

            Color borderColor = TimeControl.IsCustomPaused
                ? new Color(255, 195, 50, 255)
                : new Color(70, 195, 255, 255);

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                centerTop,
                boxSize,
                new Color(12, 16, 22, 210),
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawString(
                MyFontEnum.White,
                text,
                new Vector2(centerTop.X, centerTop.Y + padY),
                scale,
                borderColor,
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP,
                useFullClientArea: true);
        }

        private static void DrawRecordingBanner()
        {
            if (!ReplayRecorder.IsRecording)
                return;

            double elapsed = ReplayRecorder.ElapsedSeconds;
            int mins = (int)(elapsed / 60.0);
            int secs = (int)(elapsed % 60.0);
            double kb = ReplayRecorder.BytesWritten / 1024.0;
            string sizeStr = kb >= 1024.0
                ? string.Format("{0:0.0} MB", kb / 1024.0)
                : string.Format("{0:0} KB", kb);

            string text = string.Format("REC {0:00}:{1:00}  |  {2}  |  {3} ENT", mins, secs, sizeStr, ReplayRecorder.EntityCount);
            const float scale = 0.62f;
            Vector2 textSize = MyGuiManager.MeasureString(MyFontEnum.White, text, scale);
            float padX = 0.010f;
            float padY = 0.005f;
            Vector2 boxSize = new Vector2(textSize.X + padX * 2f, textSize.Y + padY * 2f);
            Vector2 topLeft = new Vector2(0.015f, 0.025f);

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                topLeft,
                boxSize,
                new Color(28, 8, 10, 210),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                topLeft,
                new Vector2(0.003f, boxSize.Y),
                new Color(255, 55, 55, 255),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawString(
                MyFontEnum.White,
                text,
                new Vector2(topLeft.X + padX + 0.002f, topLeft.Y + padY),
                scale,
                new Color(255, 95, 95, 255),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);
        }

        private static void DrawDamageHeatmapBanner()
        {
            int destroyed, heavy, light;
            DamageHeatmapManager.GetCounts(out destroyed, out heavy, out light);
            if (destroyed + heavy + light <= 0)
                return;

            string text = string.Format("HEATMAP  RED:{0} DESTROYED  |  ORG:{1} HEAVY  |  YEL:{2} LIGHT", destroyed, heavy, light);
            const float scale = 0.58f;
            Vector2 textSize = MyGuiManager.MeasureString(MyFontEnum.White, text, scale);
            float padX = 0.010f;
            float padY = 0.004f;
            Vector2 boxSize = new Vector2(textSize.X + padX * 2f, textSize.Y + padY * 2f);
            float topY = string.IsNullOrEmpty(TimeControl.GetStatusText()) ? 0.025f : 0.068f;
            Vector2 centerTop = new Vector2(0.5f, topY);

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                centerTop,
                boxSize,
                new Color(14, 12, 16, 200),
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawString(
                MyFontEnum.White,
                text,
                new Vector2(centerTop.X, centerTop.Y + padY),
                scale,
                new Color(255, 165, 70, 255),
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP,
                useFullClientArea: true);
        }


        private static void DrawTargetLockLabels(Vector3D camPos, Vector3D camFwd, double maxDistSq, Config cfg)
        {
            var cam = MySector.MainCamera;
            if (cam == null)
                return;

            var locks = TacticalOverlayManager.ActiveLocks;
            if (locks.Count == 0)
                return;

            float scale = Math.Max(0.46f, cfg.TelemetryTextScale * 0.90f);
            Color mutualAccent = new Color(255, 100, 235, 255);

            for (int i = 0; i < locks.Count; i++)
            {
                TargetLockEntry entry = locks[i];
                Vector3D mid = (entry.SourcePos + entry.TargetPos) * 0.5;
                Vector3D toMid = mid - camPos;
                double distSq = toMid.LengthSquared();
                if (distSq > maxDistSq || distSq < 4.0)
                    continue;

                if (Vector3D.Dot(toMid, camFwd) <= 0.0)
                    continue;

                Vector3D ndc = cam.WorldToScreen(ref mid);
                if (ndc.Z < 0.0 || ndc.Z > 1.0)
                    continue;

                if (ndc.X < -0.96 || ndc.X > 0.96 || ndc.Y < -0.96 || ndc.Y > 0.96)
                    continue;

                double lockDist = Vector3D.Distance(entry.SourcePos, entry.TargetPos);
                string distStr = lockDist >= 1000.0
                    ? string.Format("{0:0.00} km", lockDist / 1000.0)
                    : string.Format("{0:0} m", lockDist);

                string src = Truncate(entry.SourceName, 14);
                string tgt = Truncate(entry.TargetName, 14);
                string text = entry.IsMutual
                    ? string.Format("MUTUAL LOCK: {0} <-> {1} [{2}]", src, tgt, distStr)
                    : string.Format("LOCK: {0} -> {1} [{2}]", src, tgt, distStr);

                Color accent = entry.IsMutual ? mutualAccent : RelationHelper.GetColor(entry.SourceRelation);
                Vector2 screenNorm = new Vector2((float)((ndc.X + 1.0) * 0.5), (float)((1.0 - ndc.Y) * 0.5));
                // Sit the card above the line so it never hides the beam or its arrowheads
                float lk = DistanceScale(Math.Sqrt(distSq));
                screenNorm.Y -= 0.028f * lk;
                DrawCompactPill(screenNorm, text, accent, new Color(12, 14, 20, 200), Math.Max(MinScaledTextScale, scale * lk), lk);
            }
        }

        private struct PillCandidate
        {
            public string Text;
            public Vector2 Screen;
            public Color Accent;
            public Color Bg;
            public double Distance;
            public double Range; // true camera distance (Distance may carry a sort bias)
            public long EntityId;
            public SensorRelation Relation;
        }

        private const int MaxCpaCards = 6;
        private const int MaxGridNameLabels = 8;
        private const float MaxGridNameShift = 0.078f; // max vertical nudge from a grid's anchor before the label is dropped
        private const float MinScaledTextScale = 0.32f;
        private const double NearScaleDistance = 250.0;
        private const double FarScaleDistance = 1800.0;
        private const float FarCardScale = 0.58f;
        private static readonly List<ScreenRect> OccupiedRects = new List<ScreenRect>(64);
        private static readonly Dictionary<long, MyCubeGrid> GroupRepCache = new Dictionary<long, MyCubeGrid>();
        private static readonly HashSet<long> LockedRepIds = new HashSet<long>();

        private struct ScreenRect
        {
            public float X, Y, W, H;

            public bool Overlaps(ScreenRect o, float margin)
            {
                return X < o.X + o.W + margin && o.X < X + W + margin && Y < o.Y + o.H + margin && o.Y < Y + H + margin;
            }
        }

        /// <summary>1.0 up to 250 m, smoothly (log-distance smoothstep) down to 0.58 at 1800 m and beyond.</summary>
        private static float DistanceScale(double dist)
        {
            if (dist <= NearScaleDistance)
                return 1f;
            if (dist >= FarScaleDistance)
                return FarCardScale;
            double t = Math.Log(dist / NearScaleDistance) / Math.Log(FarScaleDistance / NearScaleDistance);
            t = t * t * (3.0 - 2.0 * t);
            return (float)(1.0 - (1.0 - FarCardScale) * t);
        }

        /// <summary>Main grid of a grid's physical group (rotors, pistons, hinges, locked connectors, landing gear).</summary>
        private static MyCubeGrid GetGroupRepresentative(MyCubeGrid grid)
        {
            if (grid == null)
                return null;

            MyCubeGrid rep;
            if (GroupRepCache.TryGetValue(grid.EntityId, out rep))
                return rep;

            rep = grid;
            try
            {
                var group = MyCubeGridGroups.Static != null ? MyCubeGridGroups.Static.Physical.GetGroup(grid) : null;
                if (group != null)
                {
                    foreach (var node in group.Nodes)
                    {
                        MyCubeGrid g = node.NodeData;
                        if (g == null || g.Closed || g.MarkedForClose)
                            continue;
                        if (IsBetterRepresentative(g, rep))
                            rep = g;
                    }

                    foreach (var node in group.Nodes)
                    {
                        if (node.NodeData != null)
                            GroupRepCache[node.NodeData.EntityId] = rep;
                    }
                }
            }
            catch (Exception)
            {
                rep = grid;
            }

            GroupRepCache[grid.EntityId] = rep;
            return rep;
        }

        private static bool IsBetterRepresentative(MyCubeGrid a, MyCubeGrid b)
        {
            if (a.BlocksCount != b.BlocksCount)
                return a.BlocksCount > b.BlocksCount;
            if (a.IsStatic != b.IsStatic)
                return a.IsStatic;
            if (a.GridSizeEnum != b.GridSizeEnum)
                return a.GridSizeEnum == MyCubeSize.Large;
            bool aNamed = !IsGenericGridName(a.DisplayName);
            bool bNamed = !IsGenericGridName(b.DisplayName);
            if (aNamed != bNamed)
                return aNamed;
            return a.EntityId < b.EntityId;
        }

        private static bool IsGenericGridName(string name)
        {
            return string.IsNullOrEmpty(name)
                || name.StartsWith("Large Grid ", StringComparison.Ordinal)
                || name.StartsWith("Small Grid ", StringComparison.Ordinal)
                || name.StartsWith("Static Grid ", StringComparison.Ordinal)
                || name.StartsWith("Subgrid", StringComparison.Ordinal)
                || name == "Grid";
        }

        private static bool OverlapsOccupied(ScreenRect r)
        {
            for (int i = 0; i < OccupiedRects.Count; i++)
            {
                if (r.Overlaps(OccupiedRects[i], 0.002f))
                    return true;
            }
            return false;
        }
        private static readonly List<PillCandidate> CpaCards = new List<PillCandidate>(16);
        private static readonly List<PillCandidate> GridNameCards = new List<PillCandidate>(64);
        private static readonly List<Vector2> PlacedLabels = new List<Vector2>(32);
        private static readonly HashSet<long> BoxedEntityIds = new HashSet<long>();
        private static readonly HashSet<long> LockedGridIds = new HashSet<long>();

        private static readonly Comparison<PillCandidate> CompareByDistance = (a, b) => a.Distance.CompareTo(b.Distance);
        private static readonly Comparison<PillCandidate> CompareByScreenY = (a, b) => a.Screen.Y.CompareTo(b.Screen.Y);

        private static void DrawCpaLabels(Vector3D camPos, Vector3D camFwd, double maxDistSq, double now, Config cfg)
        {
            var cam = MySector.MainCamera;
            if (cam == null)
                return;

            var events = TacticalOverlayManager.ActiveCpaEvents;
            if (events.Count == 0)
                return;

            float scale = Math.Max(0.46f, cfg.TelemetryTextScale * 0.90f);
            CpaCards.Clear();

            // Newest first; keep only the 6 most recent visible cards
            for (int i = events.Count - 1; i >= 0 && CpaCards.Count < MaxCpaCards; i--)
            {
                CpaEvent ev = events[i];
                Vector3D worldPos = ev.MissilePosAtCpa;
                double distSq = (worldPos - camPos).LengthSquared();
                if (distSq > maxDistSq || distSq < 2.0)
                    continue;

                Vector2 screenNorm;
                if (!TryProject(cam, camPos, camFwd, worldPos, out screenNorm))
                    continue;

                float age = (float)(now - ev.EventSimTimeSeconds);
                float fade = MathHelper.Clamp(1.0f - (age / TacticalOverlayManager.CpaLifetimeSeconds), 0.25f, 1.0f);

                string text = string.Format(
                    "CPA: {0:0.0}m vs {1} @ T+{2:0.0}s ({3})",
                    ev.MissDistanceMeters,
                    Truncate(string.IsNullOrEmpty(ev.TargetName) ? "Grid" : ev.TargetName, 16),
                    ev.FlightTimeAtCpaSeconds,
                    Truncate(ev.MissileName, 14));

                CpaCards.Add(new PillCandidate
                {
                    Text = text,
                    Screen = screenNorm,
                    Accent = new Color((byte)255, (byte)205, (byte)70, (byte)(fade * 255f)),
                    Bg = new Color((byte)14, (byte)14, (byte)18, (byte)(fade * 205f)),
                    Distance = Math.Sqrt(distSq)
                });
            }

            if (CpaCards.Count == 0)
                return;

            // Screen-space vertical de-overlap: top to bottom, nudge lower cards down
            CpaCards.Sort(CompareByScreenY);
            PlacedLabels.Clear();
            for (int i = 0; i < CpaCards.Count; i++)
            {
                PillCandidate card = CpaCards[i];
                float ck = DistanceScale(card.Distance);
                card.Screen = Deoverlap(card.Screen, 0.18f * ck, 0.032f * ck);
                PlacedLabels.Add(card.Screen);
                DrawCompactPill(card.Screen, card.Text, card.Accent, card.Bg, Math.Max(MinScaledTextScale, scale * ck), ck);
            }
        }

        /// <summary>Nudges a label down until it is clear of every label in PlacedLabels.</summary>
        private static Vector2 Deoverlap(Vector2 pos, float dx, float dy)
        {
            for (int pass = 0; pass < 24; pass++)
            {
                bool moved = false;
                for (int j = 0; j < PlacedLabels.Count; j++)
                {
                    Vector2 o = PlacedLabels[j];
                    if (Math.Abs(o.X - pos.X) < dx && Math.Abs(o.Y - pos.Y) < dy)
                    {
                        pos.Y = o.Y + dy;
                        moved = true;
                    }
                }
                if (!moved)
                    break;
            }
            return pos;
        }

        private static void DrawGridNameLabels(Vector3D camPos, Vector3D camFwd, double maxDistSq, Config cfg)
        {
            var cam = MySector.MainCamera;
            if (cam == null)
                return;

            LockedGridIds.Clear();
            LockedRepIds.Clear();
            if (cfg.ShowTargetLocks)
            {
                var locks = TacticalOverlayManager.ActiveLocks;
                for (int i = 0; i < locks.Count; i++)
                {
                    LockedGridIds.Add(locks[i].SourceGridId);
                    LockedGridIds.Add(locks[i].TargetGridId);
                }
                foreach (long lockedId in LockedGridIds)
                {
                    MyEntity lockedEnt;
                    var lockedGrid = MyEntities.TryGetEntityById(lockedId, out lockedEnt) ? lockedEnt as MyCubeGrid : null;
                    LockedRepIds.Add(lockedGrid != null ? GetGroupRepresentative(lockedGrid).EntityId : lockedId);
                }
            }

            GridNameCards.Clear();
            Vector3D camUp = cam.UpVector;
            var entities = MyEntities.GetEntities();
            if (entities == null)
                return;

            foreach (MyEntity entity in entities)
            {
                var grid = entity as MyCubeGrid;
                if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview || grid.Physics == null || grid.PositionComp == null)
                    continue;

                // Connected grids/subgrids collapse to one label on their group's main grid;
                // skip the whole group if any member already got a telemetry box (boxes are keyed by group rep).
                if (GetGroupRepresentative(grid) != grid)
                    continue;

                long id = grid.EntityId;
                if (BoxedEntityIds.Contains(id))
                    continue;

                bool locked = LockedRepIds.Contains(id);
                if (!locked && grid.BlocksCount < 5)
                    continue;

                BoundingBoxD aabb = grid.PositionComp.WorldAABB;
                Vector3D center = aabb.Center;
                double distSq = (center - camPos).LengthSquared();
                if (!locked && distSq > maxDistSq)
                    continue;
                if (distSq < 4.0)
                    continue;

                // Anchor just above the top of the grid's bounds (camera-up), plus a small margin
                double halfHeight = Math.Abs(aabb.HalfExtents.Dot(new Vector3D(Math.Abs(camUp.X), Math.Abs(camUp.Y), Math.Abs(camUp.Z))));
                double dist = Math.Sqrt(distSq);
                Vector3D anchor = center + camUp * (halfHeight + Math.Max(1.0, dist * 0.01));

                Vector2 screenNorm;
                if (!TryProject(cam, camPos, camFwd, anchor, out screenNorm))
                    continue;

                GridNameCards.Add(new PillCandidate
                {
                    Text = string.Format("{0} [{1}]", Truncate(string.IsNullOrEmpty(grid.DisplayName) ? "Grid" : grid.DisplayName, 22), FormatDist(dist)),
                    Screen = screenNorm,
                    Distance = locked ? dist - 1e9 : dist, // locked grids sort first
                    Range = dist,
                    EntityId = id,
                    Relation = RelationHelper.ClassifyGrid(grid)
                });
            }

            if (GridNameCards.Count == 0)
                return;

            GridNameCards.Sort(CompareByDistance);
            float baseScale = Math.Max(0.44f, cfg.TelemetryTextScale * 0.82f);
            Color labelBg = new Color(10, 12, 16, 170);
            int drawn = 0;

            for (int i = 0; i < GridNameCards.Count && drawn < MaxGridNameLabels; i++)
            {
                PillCandidate card = GridNameCards[i];
                float k = DistanceScale(card.Range);
                float textScale = Math.Max(MinScaledTextScale, baseScale * k);
                Vector2 size = MeasurePill(card.Text, textScale, k);
                Vector2 anchor = new Vector2(card.Screen.X, card.Screen.Y - 0.012f * k);
                float step = size.Y + 0.003f * k;

                // Try the anchor, then small nudges up/down (at most 2 slots each way, capped at
                // MaxGridNameShift). Still colliding with boxes, lock cards or other names: drop it.
                for (int slot = 0; slot < 5; slot++)
                {
                    float offset = slot == 0 ? 0f : ((slot + 1) / 2) * step * (slot % 2 == 1 ? -1f : 1f);
                    if (Math.Abs(offset) > MaxGridNameShift)
                        break;

                    ScreenRect rect = PillRect(new Vector2(anchor.X, anchor.Y + offset), size);
                    if (OverlapsOccupied(rect))
                        continue;

                    DrawPill(rect, card.Text, RelationHelper.GetColor(card.Relation), labelBg, textScale, k);
                    OccupiedRects.Add(rect);
                    drawn++;
                    break;
                }
            }
        }

        private static Vector2 MeasurePill(string text, float scale, float k)
        {
            Vector2 size = MyGuiManager.MeasureString(MyFontEnum.White, text, scale);
            float padX = 0.0045f * k;
            float padY = 0.003f * k;
            return new Vector2(size.X + padX * 2f + 0.002f * k, size.Y + padY * 2f);
        }

        private static ScreenRect PillRect(Vector2 centerNorm, Vector2 size)
        {
            float x = MathHelper.Clamp(centerNorm.X - size.X * 0.5f, 0.005f, 0.995f - size.X);
            float y = MathHelper.Clamp(centerNorm.Y - size.Y * 0.5f, 0.005f, 0.995f - size.Y);
            return new ScreenRect { X = x, Y = y, W = size.X, H = size.Y };
        }

        private static void DrawCompactPill(Vector2 centerNorm, string text, Color accent, Color bg, float scale, float k = 1f)
        {
            ScreenRect rect = PillRect(centerNorm, MeasurePill(text, scale, k));
            DrawPill(rect, text, accent, bg, scale, k);
            OccupiedRects.Add(rect);
        }

        private static void DrawPill(ScreenRect rect, string text, Color accent, Color bg, float scale, float k)
        {
            Vector2 topLeft = new Vector2(rect.X, rect.Y);
            float padX = 0.0045f * k;
            float padY = 0.003f * k;

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                topLeft,
                new Vector2(rect.W, rect.H),
                bg,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                topLeft,
                new Vector2(0.0022f * k, rect.H),
                accent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawString(
                MyFontEnum.White,
                text,
                new Vector2(topLeft.X + padX + 0.002f * k, topLeft.Y + padY),
                scale,
                accent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);
        }

        private static string Truncate(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLen)
                return value ?? string.Empty;
            return value.Substring(0, maxLen - 1) + "~";
        }
    }
}
