using System;
using System.Collections.Generic;
using Sandbox.Game.World;
using Sandbox.Graphics;
using SESensorView.Core;
using SESensorView.Replay;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace SESensorView.Rendering
{
    internal static class HudTelemetryRenderer
    {
        private const string BlankTexture = @"Textures\GUI\Blank.dds";
        private static readonly List<LabelCandidate> Candidates = new List<LabelCandidate>(64);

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

            Config cfg = Config.Current;
            if (cfg.Enabled && cfg.ShowDamageHeatmap)
                DrawDamageHeatmapBanner();

            if (!cfg.Enabled || !cfg.ShowTelemetry)
                return;

            var cam = MySector.MainCamera;
            Vector3D camPos = cam.Position;
            Vector3D camFwd = cam.ForwardVector;
            double maxDistSq = (double)cfg.MaxTelemetryDistanceMeters * cfg.MaxTelemetryDistanceMeters;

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

            if (Candidates.Count == 0)
                return;

            // Nearest targets first so clutter cap keeps the most relevant callouts
            Candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));

            int maxLabels = Math.Min(Candidates.Count, cfg.MaxTelemetryLabels);
            double now = TrackManager.CurrentSimTime;
            float scale = cfg.TelemetryTextScale;

            for (int i = 0; i < maxLabels; i++)
            {
                DrawTelemetryBox(Candidates[i], now, scale);
            }
        }

        private static void DrawTelemetryBox(LabelCandidate item, double now, float scale)
        {
            TrackedObject track = item.Track;
            Color accent = RelationHelper.GetColor(track.Relation);

            string distStr = item.Distance >= 1000.0
                ? string.Format("{0:0.00} km", item.Distance / 1000.0)
                : string.Format("{0:0} m", item.Distance);

            double flightTime = Math.Max(0.0, now - track.FirstSeenSimTime);
            string line1 = string.Format("{0}  [{1}]", Truncate(track.Name, 20), distStr);
            string line2 = string.Format("{0:0.0} m/s | {1:0.0}G | {2:0.0}s", track.Speed, track.GLoad, flightTime);

            Vector2 size1 = MyGuiManager.MeasureString(MyFontEnum.White, line1, scale);
            Vector2 size2 = MyGuiManager.MeasureString(MyFontEnum.White, line2, scale);

            float padX = 0.005f;
            float padY = 0.004f;
            float boxW = Math.Max(size1.X, size2.X) + padX * 2f;
            float lineH = Math.Max(size1.Y, size2.Y);
            float boxH = lineH * 2f + padY * 2.5f;

            // Offset slightly up-right from the target dot so it doesn't obscure the object
            Vector2 topLeft = new Vector2(item.ScreenNorm.X + 0.012f, item.ScreenNorm.Y - boxH * 0.5f);
            topLeft.X = MathHelper.Clamp(topLeft.X, 0.005f, 0.995f - boxW);
            topLeft.Y = MathHelper.Clamp(topLeft.Y, 0.005f, 0.995f - boxH);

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
                new Vector2(0.0022f, boxH),
                accent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            // Text lines
            MyGuiManager.DrawString(
                MyFontEnum.White,
                line1,
                new Vector2(topLeft.X + padX + 0.002f, topLeft.Y + padY),
                scale,
                accent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawString(
                MyFontEnum.White,
                line2,
                new Vector2(topLeft.X + padX + 0.002f, topLeft.Y + padY + lineH),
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

        private static string Truncate(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLen)
                return value ?? string.Empty;
            return value.Substring(0, maxLen - 1) + "~";
        }
    }
}
