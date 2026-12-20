using System;
using Sandbox.Game.World;
using Sandbox.Graphics;
using SESensorView.Core;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace SESensorView.Replay
{
    /// <summary>
    /// Draws replay ghost telemetry labels and the compact bottom-center timeline scrubber bar
    /// (with Impact tick marks, play/pause/reverse state, speed, dual-run badge, and hotkey hints).
    /// </summary>
    internal static class ReplayHudRenderer
    {
        private const string BlankTexture = @"Textures\GUI\Blank.dds";

        public static void Draw()
        {
            if (MySession.Static == null || MySector.MainCamera == null)
                return;

            if (!ReplayPlaybackManager.IsActive)
            {
                string missingBadge;
                Color missingColor;
                if (!string.IsNullOrEmpty(CoopReplaySync.MissingFileName) && CoopReplaySync.GetHudBadge(out missingBadge, out missingColor))
                    DrawCoopBadge(missingBadge, missingColor, 0.5f, 0.92f, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP);
                return;
            }

            Config cfg = Config.Current;
            if (cfg.ShowTelemetry)
            {
                DrawGhostLabels(ReplayPlaybackManager.PrimarySnapshot, isRunB: false, cfg);
                if (ReplayPlaybackManager.HasComparison)
                    DrawGhostLabels(ReplayPlaybackManager.ComparisonSnapshot, isRunB: true, cfg);
            }

            DrawTimelineScrubberBar();
        }

        private static void DrawGhostLabels(ReplayEvaluatedFrame frame, bool isRunB, Config cfg)
        {
            var cam = MySector.MainCamera;
            Vector3D camPos = cam.Position;
            Vector3D camFwd = cam.ForwardVector;
            double maxDistSq = (double)cfg.MaxTelemetryDistanceMeters * cfg.MaxTelemetryDistanceMeters;

            var entities = frame.Entities;
            for (int i = 0; i < entities.Count; i++)
            {
                EvaluatedGhostEntity ent = entities[i];
                if (!ent.IsAlive)
                    continue;

                Vector3D worldPos = new Vector3D(ent.Position.X, ent.Position.Y, ent.Position.Z);
                Vector3D toTarget = worldPos - camPos;
                double distSq = toTarget.LengthSquared();
                if (distSq > maxDistSq || distSq < 4.0)
                    continue;

                if (Vector3D.Dot(toTarget, camFwd) <= 0.0)
                    continue;

                Vector3D ndc = cam.WorldToScreen(ref worldPos);
                if (ndc.Z < 0.0 || ndc.Z > 1.0)
                    continue;
                if (ndc.X < -0.98 || ndc.X > 0.98 || ndc.Y < -0.98 || ndc.Y > 0.98)
                    continue;

                float normX = (float)((ndc.X + 1.0) * 0.5);
                float normY = (float)((1.0 - ndc.Y) * 0.5);

                double dist = Math.Sqrt(distSq);
                string distStr = dist >= 1000.0
                    ? string.Format("{0:0.0}km", dist / 1000.0)
                    : string.Format("{0:0}m", dist);

                string name = string.IsNullOrEmpty(ent.DisplayName) ? "Ghost" : ent.DisplayName;
                if (name.Length > 24)
                    name = name.Substring(0, 24);

                string suffix = isRunB ? " [B]" : "";
                string phaseTag = (cfg.ShowPhaseColors && !isRunB && ent.PhaseRgba != 0u) ? " [PHASE]" : "";
                string text = string.Format("{0}{1}{2} | {3:0} m/s | {4}", name, suffix, phaseTag, ent.Speed, distStr);

                Color accent = ReplayRenderer.GetGhostColor(ent.Relation, isRunB);
                if (cfg.ShowPhaseColors && !isRunB && ent.PhaseRgba != 0u)
                {
                    accent = new Color(
                        ScriptPhaseParser.R(ent.PhaseRgba),
                        ScriptPhaseParser.G(ent.PhaseRgba),
                        ScriptPhaseParser.B(ent.PhaseRgba));
                }

                const float scale = 0.52f;
                Vector2 textSize = MyGuiManager.MeasureString(MyFontEnum.White, text, scale);
                float padX = 0.005f;
                float padY = 0.0025f;
                Vector2 boxSize = new Vector2(textSize.X + padX * 2f + 0.003f, textSize.Y + padY * 2f);
                Vector2 topLeft = new Vector2(normX - boxSize.X * 0.5f, normY - boxSize.Y - (isRunB ? 0.022f : 0.008f));

                Color bg = isRunB ? new Color(34, 12, 34, 185) : new Color(10, 14, 22, 185);
                MyGuiManager.DrawSpriteBatch(
                    BlankTexture,
                    topLeft,
                    boxSize,
                    bg,
                    MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                    useFullClientArea: true);

                MyGuiManager.DrawSpriteBatch(
                    BlankTexture,
                    topLeft,
                    new Vector2(0.0025f, boxSize.Y),
                    accent,
                    MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                    useFullClientArea: true);

                MyGuiManager.DrawString(
                    MyFontEnum.White,
                    text,
                    new Vector2(topLeft.X + padX + 0.0025f, topLeft.Y + padY),
                    scale,
                    new Color(235, 242, 250, 245),
                    MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                    useFullClientArea: true);
            }
        }

        private static void DrawTimelineScrubberBar()
        {
            const float barW = 0.56f;
            const float barH = 0.078f;
            float left = 0.5f - barW * 0.5f;
            float top = 0.885f;

            // Optional Co-op Sync badge above the top-right edge of the scrubber bar
            string coopBadge;
            Color coopColor;
            if (CoopReplaySync.GetHudBadge(out coopBadge, out coopColor))
                DrawCoopBadge(coopBadge, coopColor, left + barW, top - 0.025f, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP);

            // Main dark translucent panel
            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                new Vector2(left, top),
                new Vector2(barW, barH),
                new Color(10, 14, 22, 218),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            // Top accent line
            Color stateAccent = !ReplayPlaybackManager.IsPlaying
                ? new Color(255, 195, 55, 235)
                : (ReplayPlaybackManager.IsReverse ? new Color(255, 105, 180, 235) : new Color(70, 200, 255, 235));

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                new Vector2(left, top),
                new Vector2(barW, 0.0025f),
                stateAccent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            // Row 1: State + Speed + Cam | Time | Dual-Run badge or filename
            string stateText = !ReplayPlaybackManager.IsPlaying
                ? "PAUSED"
                : (ReplayPlaybackManager.IsReverse ? "REV" : "PLAY");
            string camText = string.IsNullOrEmpty(ReplayPlaybackManager.CameraTargetName)
                ? "FREE CAM"
                : ("CAM: " + Truncate(ReplayPlaybackManager.CameraTargetName, 16));
            string leftText = string.Format("{0}  {1:0.##}x  |  {2}", stateText, ReplayPlaybackManager.CurrentSpeed, camText);

            string timeText = string.Format("{0} / {1}",
                FormatTime(ReplayPlaybackManager.CurrentTime),
                FormatTime(ReplayPlaybackManager.Duration));

            string rightText;
            Color rightColor;
            if (ReplayPlaybackManager.HasComparison)
            {
                rightText = ReplayPlaybackManager.AlignMode == DualRunAlignMode.FirstImpact
                    ? "DUAL [IMPACT ALIGN]"
                    : "DUAL [START ALIGN]";
                rightColor = new Color(255, 130, 235, 255);
            }
            else
            {
                rightText = Truncate(ReplayPlaybackManager.Primary.FileName, 26);
                rightColor = new Color(175, 195, 215, 235);
            }

            float row1Y = top + 0.007f;
            float padX = 0.012f;

            MyGuiManager.DrawString(
                MyFontEnum.White,
                leftText,
                new Vector2(left + padX, row1Y),
                0.55f,
                stateAccent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawString(
                MyFontEnum.White,
                timeText,
                new Vector2(0.5f, row1Y),
                0.58f,
                Color.White,
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawString(
                MyFontEnum.White,
                rightText,
                new Vector2(left + barW - padX, row1Y),
                0.54f,
                rightColor,
                MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            // Row 2: Scrubber track + progress fill + impact ticks + playhead
            float trackLeft = left + padX;
            float trackW = barW - padX * 2f;
            float trackTop = top + 0.035f;
            float trackH = 0.012f;

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                new Vector2(trackLeft, trackTop),
                new Vector2(trackW, trackH),
                new Color(40, 50, 68, 225),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            double duration = ReplayPlaybackManager.Duration;
            float frac = duration > 1e-6
                ? (float)MathHelper.Clamp(ReplayPlaybackManager.CurrentTime / duration, 0.0, 1.0)
                : 0f;

            if (frac > 0f)
            {
                MyGuiManager.DrawSpriteBatch(
                    BlankTexture,
                    new Vector2(trackLeft, trackTop),
                    new Vector2(trackW * frac, trackH),
                    new Color(65, 185, 255, 235),
                    MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                    useFullClientArea: true);
            }

            // Run A impact ticks (yellow/red)
            if (duration > 1e-6 && ReplayPlaybackManager.Primary != null)
            {
                var impactsA = ReplayPlaybackManager.Primary.ImpactEvents;
                for (int i = 0; i < impactsA.Count; i++)
                {
                    float tFrac = (float)MathHelper.Clamp(impactsA[i].TimeSeconds / duration, 0.0, 1.0);
                    float tickX = trackLeft + trackW * tFrac;
                    MyGuiManager.DrawSpriteBatch(
                        BlankTexture,
                        new Vector2(tickX - 0.0012f, trackTop - 0.003f),
                        new Vector2(0.0024f, trackH + 0.006f),
                        new Color(255, 210, 45, 250),
                        MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                        useFullClientArea: true);
                }

                // Run B impact ticks (magenta, aligned to primary timeline)
                if (ReplayPlaybackManager.Comparison != null)
                {
                    double offset = ReplayPlaybackManager.ComparisonTimeOffset;
                    var impactsB = ReplayPlaybackManager.Comparison.ImpactEvents;
                    for (int i = 0; i < impactsB.Count; i++)
                    {
                        double primaryTime = impactsB[i].TimeSeconds - offset;
                        if (primaryTime < 0.0 || primaryTime > duration)
                            continue;
                        float tFrac = (float)(primaryTime / duration);
                        float tickX = trackLeft + trackW * tFrac;
                        MyGuiManager.DrawSpriteBatch(
                            BlankTexture,
                            new Vector2(tickX - 0.001f, trackTop - 0.002f),
                            new Vector2(0.002f, trackH + 0.004f),
                            new Color(255, 80, 225, 240),
                            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                            useFullClientArea: true);
                    }
                }
            }

            // Playhead handle
            float headX = trackLeft + trackW * frac;
            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                new Vector2(headX - 0.0025f, trackTop - 0.0045f),
                new Vector2(0.005f, trackH + 0.009f),
                Color.White,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            // Row 3: Compact hotkey hint line
            const string hints = "Ctrl+Alt: Space Play/Pause | Left/Right -/+2s (+Shift -/+1f) | Up/Down Speed | B Rev | N Cam | L Browser";
            MyGuiManager.DrawString(
                MyFontEnum.White,
                hints,
                new Vector2(0.5f, top + 0.056f),
                0.46f,
                new Color(160, 178, 200, 215),
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP,
                useFullClientArea: true);
        }

        private static void DrawCoopBadge(string text, Color accent, float anchorX, float topY, MyGuiDrawAlignEnum align)
        {
            const float scale = 0.48f;
            Vector2 size = MyGuiManager.MeasureString(MyFontEnum.White, text, scale);
            float padX = 0.007f;
            float padY = 0.003f;
            Vector2 boxSize = new Vector2(size.X + padX * 2f + 0.003f, size.Y + padY * 2f);
            float boxLeft = anchorX;
            if (align == MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP)
                boxLeft = anchorX - boxSize.X;
            else if (align == MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP)
                boxLeft = anchorX - boxSize.X * 0.5f;

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                new Vector2(boxLeft, topY),
                boxSize,
                new Color(10, 14, 22, 215),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawSpriteBatch(
                BlankTexture,
                new Vector2(boxLeft, topY),
                new Vector2(0.0028f, boxSize.Y),
                accent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);

            MyGuiManager.DrawString(
                MyFontEnum.White,
                text,
                new Vector2(boxLeft + padX + 0.0028f, topY + padY),
                scale,
                accent,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                useFullClientArea: true);
        }

        internal static string FormatTime(double seconds)
        {
            if (seconds < 0.0) seconds = 0.0;
            int mins = (int)(seconds / 60.0);
            double rem = seconds - mins * 60.0;
            return string.Format("{0:00}:{1:00.0}", mins, rem);
        }

        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= maxLen)
                return s ?? string.Empty;
            return s.Substring(0, maxLen - 1) + "~";
        }
    }
}
