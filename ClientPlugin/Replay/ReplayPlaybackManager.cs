using System;
using System.Collections.Generic;
using System.Diagnostics;
using Sandbox.Engine.Utils;
using Sandbox.Game.World;
using SESensorView.Core;
using VRageMath;

namespace SESensorView.Replay
{
    /// <summary>
    /// Client-side replay playback controller (Phase 4B).
    /// Zero Havok mutation: evaluates pure ghost snapshots from in-memory indexed .svreplay sessions
    /// at full render framerate even while the live SE simulation is paused.
    /// </summary>
    internal static class ReplayPlaybackManager
    {
        public static readonly float[] SpeedPresets = { 0.05f, 0.1f, 0.25f, 0.5f, 1.0f, 2.0f, 4.0f };
        public const int DefaultSpeedIndex = 4; // 1.0x

        private static readonly ReplayEvaluatedFrame PrimaryFrameBuffer = new ReplayEvaluatedFrame();
        private static readonly ReplayEvaluatedFrame ComparisonFrameBuffer = new ReplayEvaluatedFrame();

        private static long _lastTimestamp;
        private static bool _hasLastTrackedPos;
        private static Vector3D _lastTrackedEntityPos;

        public static ReplayPlaybackSession Primary { get; private set; }
        public static ReplayPlaybackSession Comparison { get; private set; }

        public static bool IsActive => Primary != null;
        public static bool HasComparison => Comparison != null;
        public static bool IsPlaying { get; private set; }
        public static bool IsReverse { get; private set; }
        public static double CurrentTime { get; private set; }
        public static double Duration { get; private set; }
        public static int SpeedIndex { get; private set; } = DefaultSpeedIndex;
        public static float CurrentSpeed => SpeedPresets[SpeedIndex];
        public static DualRunAlignMode AlignMode { get; private set; } = DualRunAlignMode.StartTime;
        public static double ComparisonTimeOffset { get; private set; }

        // Optional spectator follow-camera target (0 = Free Cam)
        public static long CameraTargetEntityId { get; private set; }
        public static string CameraTargetName { get; private set; }

        public static ReplayEvaluatedFrame PrimarySnapshot => PrimaryFrameBuffer;
        public static ReplayEvaluatedFrame ComparisonSnapshot => ComparisonFrameBuffer;

        public static bool LoadPrimary(string filePath)
        {
            try
            {
                ReplayPlaybackSession loaded = ReplayPlaybackSession.Load(filePath);
                Primary = loaded;
                CurrentTime = 0.0;
                IsPlaying = false;
                IsReverse = false;
                SpeedIndex = DefaultSpeedIndex;
                CameraTargetEntityId = 0L;
                CameraTargetName = null;
                _hasLastTrackedPos = false;
                _lastTimestamp = Stopwatch.GetTimestamp();

                RecomputeTiming();
                EvaluateNow();

                Log.Info("Loaded primary replay: " + loaded.FileName + " (" + loaded.DurationSeconds.ToString("0.0") + "s, " + loaded.TimelineList.Count + " entities)");
                Log.Hud("Replay loaded: " + loaded.FileName, 2500);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ReplayPlaybackManager.LoadPrimary");
                Log.Hud("Failed to load replay (see log)", 2500);
                return false;
            }
        }

        public static bool LoadComparison(string filePath)
        {
            if (Primary == null)
                return LoadPrimary(filePath);

            try
            {
                ReplayPlaybackSession loaded = ReplayPlaybackSession.Load(filePath);
                Comparison = loaded;
                RecomputeTiming();
                EvaluateNow();

                Log.Info("Loaded comparison replay (Run B): " + loaded.FileName + " (" + loaded.DurationSeconds.ToString("0.0") + "s)");
                Log.Hud("Compare Run B loaded: " + loaded.FileName, 2500);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ReplayPlaybackManager.LoadComparison");
                Log.Hud("Failed to load comparison replay", 2500);
                return false;
            }
        }

        public static void ClearComparison()
        {
            Comparison = null;
            ComparisonFrameBuffer.Clear();
            RecomputeTiming();
            EvaluateNow();
            Log.Hud("Comparison Run B cleared", 1600);
        }

        public static void Unload()
        {
            Primary = null;
            Comparison = null;
            IsPlaying = false;
            IsReverse = false;
            CurrentTime = 0.0;
            Duration = 0.0;
            ComparisonTimeOffset = 0.0;
            CameraTargetEntityId = 0L;
            CameraTargetName = null;
            _hasLastTrackedPos = false;
            PrimaryFrameBuffer.Clear();
            ComparisonFrameBuffer.Clear();
        }

        public static void ResetSession()
        {
            Unload();
        }

        public static void TogglePlayPause()
        {
            if (!IsActive)
                return;

            if (!IsPlaying)
            {
                // If parked at the end while going forward, wrap to start; if at 0 while reversed, wrap to end
                if (!IsReverse && CurrentTime >= Duration - 0.001)
                    CurrentTime = 0.0;
                else if (IsReverse && CurrentTime <= 0.001)
                    CurrentTime = Duration;

                IsPlaying = true;
                _lastTimestamp = Stopwatch.GetTimestamp();
                Log.Hud(IsReverse ? "Replay: REVERSE PLAY" : "Replay: PLAY", 1200);
            }
            else
            {
                IsPlaying = false;
                Log.Hud("Replay: PAUSED", 1200);
            }
        }

        public static void ToggleReverse()
        {
            if (!IsActive)
                return;

            IsReverse = !IsReverse;
            Log.Hud(IsReverse ? "Replay direction: REVERSE" : "Replay direction: FORWARD", 1400);
        }

        public static void StepFrame(int deltaFrames)
        {
            if (!IsActive || deltaFrames == 0)
                return;

            IsPlaying = false;
            double nextTime = Primary.StepFrameTime(CurrentTime, deltaFrames);
            Seek(nextTime);
        }

        public static void Seek(double timeSeconds)
        {
            if (!IsActive)
                return;

            double clamped = Math.Max(0.0, Math.Min(Duration, timeSeconds));
            CurrentTime = clamped;
            _lastTimestamp = Stopwatch.GetTimestamp();
            EvaluateNow();
            UpdateSpectatorFollow(snapIfFirst: false);
        }

        public static void SetSpeedPreset(int index)
        {
            if (index < 0) index = 0;
            if (index >= SpeedPresets.Length) index = SpeedPresets.Length - 1;
            SpeedIndex = index;
            Log.Hud(string.Format("Replay speed: {0:0.##}x", CurrentSpeed), 1200);
        }

        public static void CycleSpeed(int delta)
        {
            SetSpeedPreset(SpeedIndex + delta);
        }

        public static void ToggleAlignMode()
        {
            SetAlignMode(AlignMode == DualRunAlignMode.StartTime
                ? DualRunAlignMode.FirstImpact
                : DualRunAlignMode.StartTime);
        }

        public static void SetAlignMode(DualRunAlignMode mode)
        {
            AlignMode = mode;
            RecomputeTiming();
            EvaluateNow();

            string label = mode == DualRunAlignMode.FirstImpact
                ? "Dual-Run Align: FIRST IMPACT"
                : "Dual-Run Align: START TIME";
            Log.Hud(label, 1800);
        }

        public static void CycleCameraTarget()
        {
            if (!IsActive || Primary.TimelineList.Count == 0)
                return;

            if (CameraTargetEntityId == 0L)
            {
                SelectCameraTarget(Primary.TimelineList[0]);
                return;
            }

            int currentIdx = -1;
            for (int i = 0; i < Primary.TimelineList.Count; i++)
            {
                if (Primary.TimelineList[i].EntityId == CameraTargetEntityId)
                {
                    currentIdx = i;
                    break;
                }
            }

            int nextIdx = currentIdx + 1;
            if (nextIdx >= Primary.TimelineList.Count)
            {
                CameraTargetEntityId = 0L;
                CameraTargetName = null;
                _hasLastTrackedPos = false;
                Log.Hud("Replay Cam: FREE CAM", 1600);
            }
            else
            {
                SelectCameraTarget(Primary.TimelineList[nextIdx]);
            }
        }

        private static void SelectCameraTarget(EntityTimeline tl)
        {
            CameraTargetEntityId = tl.EntityId;
            CameraTargetName = tl.InitialDef != null ? tl.InitialDef.DisplayName : ("Entity " + tl.EntityId);
            _hasLastTrackedPos = false;
            UpdateSpectatorFollow(snapIfFirst: true);
            Log.Hud("Replay Cam: " + CameraTargetName, 1800);
        }

        public static void UpdateFrame()
        {
            if (!IsActive || MySession.Static == null)
                return;

            long nowTicks = Stopwatch.GetTimestamp();
            if (_lastTimestamp == 0L)
            {
                _lastTimestamp = nowTicks;
                EvaluateNow();
                return;
            }

            double dt = (double)(nowTicks - _lastTimestamp) / Stopwatch.Frequency;
            _lastTimestamp = nowTicks;
            if (dt < 0.0) dt = 0.0;
            if (dt > 0.1) dt = 0.1;

            if (IsPlaying && dt > 0.0)
            {
                double delta = dt * CurrentSpeed * (IsReverse ? -1.0 : 1.0);
                double next = CurrentTime + delta;
                if (next >= Duration)
                {
                    CurrentTime = Duration;
                    IsPlaying = false;
                }
                else if (next <= 0.0)
                {
                    CurrentTime = 0.0;
                    IsPlaying = false;
                }
                else
                {
                    CurrentTime = next;
                }
            }

            EvaluateNow();
            UpdateSpectatorFollow(snapIfFirst: false);
        }

        private static void RecomputeTiming()
        {
            if (Primary == null)
            {
                Duration = 0.0;
                ComparisonTimeOffset = 0.0;
                return;
            }

            ComparisonTimeOffset = ReplayPlaybackSession.ComputeComparisonOffset(Primary, Comparison, AlignMode);
            double dur = Primary.DurationSeconds;
            if (Comparison != null)
            {
                double compEndInPrimaryTime = Comparison.DurationSeconds - ComparisonTimeOffset;
                if (compEndInPrimaryTime > dur)
                    dur = compEndInPrimaryTime;
            }
            Duration = Math.Max(0.0, dur);
            if (CurrentTime > Duration)
                CurrentTime = Duration;
        }

        private static void EvaluateNow()
        {
            if (Primary == null)
                return;

            double impactWindow = Config.Current.TrailLifetimeSeconds;
            double ballisticWindow = Math.Min(impactWindow, 12.0);

            Primary.EvaluateAt(CurrentTime, impactWindow, ballisticWindow, PrimaryFrameBuffer);

            if (Comparison != null)
            {
                double compTime = CurrentTime + ComparisonTimeOffset;
                Comparison.EvaluateAt(compTime, impactWindow, ballisticWindow, ComparisonFrameBuffer);
            }
            else
            {
                ComparisonFrameBuffer.Clear();
            }
        }

        private static void UpdateSpectatorFollow(bool snapIfFirst)
        {
            if (CameraTargetEntityId == 0L || MySession.Static == null)
                return;

            MySpectatorCameraController spec = MySpectatorCameraController.Static;
            if (spec == null)
                return;

            if (!MySession.Static.IsCameraUserAnySpectator())
                return;

            // Find target entity in current evaluated Run A snapshot
            bool found = false;
            Vector3D entityPos = Vector3D.Zero;
            var entities = PrimaryFrameBuffer.Entities;
            for (int i = 0; i < entities.Count; i++)
            {
                if (entities[i].EntityId == CameraTargetEntityId)
                {
                    ReplayVec3D p = entities[i].Position;
                    entityPos = new Vector3D(p.X, p.Y, p.Z);
                    found = true;
                    break;
                }
            }

            if (!found)
                return;

            try
            {
                if (!_hasLastTrackedPos)
                {
                    _lastTrackedEntityPos = entityPos;
                    _hasLastTrackedPos = true;

                    if (snapIfFirst)
                    {
                        double dist = Vector3D.Distance(spec.Position, entityPos);
                        if (dist > 250.0)
                        {
                            spec.Position = entityPos + new Vector3D(0.0, 25.0, 60.0);
                        }
                        spec.Target = entityPos;
                    }
                    return;
                }

                // Delta-follow: translates the spectator camera with the ghost while preserving
                // full 360-degree user orbit/pan/zoom freedom!
                Vector3D delta = entityPos - _lastTrackedEntityPos;
                if (delta.LengthSquared() > 1e-8)
                {
                    spec.Position += delta;
                }
                _lastTrackedEntityPos = entityPos;
            }
            catch
            {
                // Ignore spectator camera update errors during transitions
            }
        }
    }
}
