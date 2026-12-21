using System;
using System.Text;
using Sandbox;
using Sandbox.Graphics.GUI;
using SESensorView.Core;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace SESensorView.UI
{
    internal sealed class ConfigScreen : MyGuiScreenBase
    {
        public ConfigScreen()
            : base(new Vector2(0.5f, 0.5f), MyGuiConstants.SCREEN_BACKGROUND_COLOR, new Vector2(0.78f, 0.88f), false, null, MySandboxGame.Config.UIBkOpacity, MySandboxGame.Config.UIOpacity)
        {
            EnabledBackgroundFade = true;
            CloseButtonEnabled = true;
            RecreateControls(true);
        }

        public override string GetFriendlyName() => "SensorViewConfigScreen";

        public override void RecreateControls(bool constructor)
        {
            base.RecreateControls(constructor);

            Config cfg = Config.Current;

            AddCaption("Sensor View Settings", Vector4.One, new Vector2(0f, 0.003f));

            const float startY = -0.375f;
            const float step = 0.034f;
            const float leftLabelX = -0.355f;
            const float leftCheckX = -0.025f;
            const float rightLabelX = 0.025f;
            const float rightCheckX = 0.355f;

            // Left column (core & visual overlays)
            float yL = startY;
            AddCheckboxRow("Enable Overlay (Ctrl+Alt+V)", leftLabelX, leftCheckX, yL, cfg.Enabled, v => { cfg.Enabled = v; Plugin.ShaderPass.SetEnabled(v); }); yL += step;
            AddCheckboxRow("Sensor View Shader (Dark + Glow)", leftLabelX, leftCheckX, yL, cfg.EnableSensorShader, v => cfg.EnableSensorShader = v); yL += step;
            AddCheckboxRow("3D Block Silhouettes (OFF = Box)", leftLabelX, leftCheckX, yL, cfg.UseMeshSilhouettes, v => cfg.UseMeshSilhouettes = v); yL += step;
            AddCheckboxRow("X-Ray Mode (Ctrl+Alt+X)", leftLabelX, leftCheckX, yL, cfg.XRayMode, v => cfg.XRayMode = v); yL += step;
            AddCheckboxRow("3D Flight Trails", leftLabelX, leftCheckX, yL, cfg.ShowTrails, v => cfg.ShowTrails = v); yL += step;
            AddCheckboxRow("Script Phase-Colored Trails", leftLabelX, leftCheckX, yL, cfg.ShowPhaseColors, v => cfg.ShowPhaseColors = v); yL += step;
            AddCheckboxRow("2D HUD Telemetry Boxes", leftLabelX, leftCheckX, yL, cfg.ShowTelemetry, v => cfg.ShowTelemetry = v); yL += step;
            AddCheckboxRow("Grid Name Labels", leftLabelX, leftCheckX, yL, cfg.ShowGridNames, v => cfg.ShowGridNames = v); yL += step;
            AddCheckboxRow("Impact / Destruction Markers", leftLabelX, leftCheckX, yL, cfg.ShowImpactMarkers, v => cfg.ShowImpactMarkers = v); yL += step;
            AddCheckboxRow("Post-Hit Damage Heatmap (Ctrl+Alt+H)", leftLabelX, leftCheckX, yL, cfg.ShowDamageHeatmap, v => cfg.ShowDamageHeatmap = v); yL += step;
            AddCheckboxRow("Velocity Vector Lines", leftLabelX, leftCheckX, yL, cfg.ShowVelocityVectors, v => cfg.ShowVelocityVectors = v); yL += step;
            AddCheckboxRow("Auto-Record Replays (SP, Ctrl+Alt+R)", leftLabelX, leftCheckX, yL, cfg.AutoRecordInSp, v => cfg.AutoRecordInSp = v); yL += step;
            AddCheckboxRow("Small Grids Only (Missiles)", leftLabelX, leftCheckX, yL, cfg.TrackFilter == GridTrackFilter.SmallGridsOnly, v =>
            {
                cfg.TrackFilter = v ? GridTrackFilter.SmallGridsOnly : GridTrackFilter.AllMovingGrids;
            }); yL += step;

            // Right column (projectiles, targeting, tactical & MP)
            float yR = startY;
            AddCheckboxRow("Target-Lock Lines (A->B / A<->B)", rightLabelX, rightCheckX, yR, cfg.ShowTargetLocks, v => cfg.ShowTargetLocks = v); yR += step;
            AddCheckboxRow("CPA Miss-Distance Callouts", rightLabelX, rightCheckX, yR, cfg.ShowCpaMissDistance, v => cfg.ShowCpaMissDistance = v); yR += step;
            AddCheckboxRow("Maneuver / Turn Cones", rightLabelX, rightCheckX, yR, cfg.ShowSeekerCones, v => cfg.ShowSeekerCones = v); yR += step;
            AddCheckboxRow("Turret & CTC Aim Lines + Lead", rightLabelX, rightCheckX, yR, cfg.ShowTurretAimLines, v => cfg.ShowTurretAimLines = v); yR += step;
            AddCheckboxRow("Antenna & Beacon Ranges + Pulse", rightLabelX, rightCheckX, yR, cfg.ShowAntennaRanges, v => cfg.ShowAntennaRanges = v); yR += step;
            AddCheckboxRow("Turret & CTC Engagement Ranges", rightLabelX, rightCheckX, yR, cfg.ShowTurretRanges, v => cfg.ShowTurretRanges = v); yR += step;
            AddCheckboxRow("Sensor Block Detection Zones", rightLabelX, rightCheckX, yR, cfg.ShowSensorZones, v => cfg.ShowSensorZones = v); yR += step;
            AddCheckboxRow("Track Vanilla Rockets / Shells", rightLabelX, rightCheckX, yR, cfg.TrackVanillaMissiles, v => cfg.TrackVanillaMissiles = v); yR += step;
            AddCheckboxRow("Track Ballistic Projectiles", rightLabelX, rightCheckX, yR, cfg.TrackBallistics, v => cfg.TrackBallistics = v); yR += step;
            AddCheckboxRow("Per-Bullet Labels in Slow-Mo", rightLabelX, rightCheckX, yR, cfg.IndividualBulletsInSlowMo, v => cfg.IndividualBulletsInSlowMo = v); yR += step;
            AddCheckboxRow("Torch Server Track Sync (MP)", rightLabelX, rightCheckX, yR, cfg.UseServerSync, v => cfg.UseServerSync = v); yR += step;
            AddCheckboxRow("Replay Outer-Hull Proxy Meshes", rightLabelX, rightCheckX, yR, cfg.IncludeReplayProxyMeshes, v => cfg.IncludeReplayProxyMeshes = v); yR += step;

            float y = Math.Max(yL, yR) + 0.015f;
            const float sliderLabelX = -0.25f;
            const float sliderX = 0.06f;
            const float sliderStep = 0.040f;

            AddSliderRow("Min Speed (m/s)", sliderLabelX, sliderX, y, 0f, 50f, cfg.MinSpeedMetersPerSec, true, v => cfg.MinSpeedMetersPerSec = v); y += sliderStep;
            AddSliderRow("Trail Lifetime (s)", sliderLabelX, sliderX, y, 10f, 300f, cfg.TrailLifetimeSeconds, true, v => cfg.TrailLifetimeSeconds = v); y += sliderStep;
            AddSliderRow("Trail Thickness", sliderLabelX, sliderX, y, 0.05f, 1.5f, cfg.TrailThickness, false, v => cfg.TrailThickness = v); y += sliderStep;
            AddSliderRow("Telemetry Range (m)", sliderLabelX, sliderX, y, 500f, 30000f, cfg.MaxTelemetryDistanceMeters, true, v => cfg.MaxTelemetryDistanceMeters = v); y += sliderStep;
            AddSliderRow("Replay Rate (Hz)", sliderLabelX, sliderX, y, 15f, 60f, cfg.ReplayRecordRateHz, true, v => cfg.ReplayRecordRateHz = (int)Math.Round(v)); y += sliderStep + 0.014f;

            Controls.Add(new MyGuiControlLabel(
                position: new Vector2(0f, y),
                text: "Hotkeys (Ctrl+Alt+): V Toggle | K Settings | X X-Ray | H Heatmap | R Rec | L Replays | C Clear | -/+ Spd | P Pause | . Step | /svhelp /svconfig",
                textScale: 0.56f,
                font: MyFontEnum.Blue,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER));

            float btnY = 0.385f;
            Controls.Add(new MyGuiControlButton(
                position: new Vector2(-0.18f, btnY),
                text: new StringBuilder("Clear All"),
                onButtonClick: _ =>
                {
                    TrackManager.Clear();
                    DamageHeatmapManager.Clear();
                    BallisticTracker.Clear();
                    TacticalOverlayManager.Clear();
                    RangeOverlayManager.Clear();
                    Log.Hud("Trails, heatmap & tactical overlays cleared", 1500);
                }));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(0f, btnY),
                text: new StringBuilder("Replays..."),
                onButtonClick: _ =>
                {
                    Config.Save();
                    MyGuiSandbox.AddScreen(new ReplayBrowserScreen());
                }));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(0.18f, btnY),
                text: new StringBuilder("Save & Close"),
                onButtonClick: _ =>
                {
                    Config.Save();
                    CloseScreen();
                }));
        }

        private void AddCheckboxRow(string label, float labelX, float checkX, float y, bool initialValue, Action<bool> onChanged)
        {
            Controls.Add(new MyGuiControlLabel(
                position: new Vector2(labelX, y),
                text: label,
                textScale: 0.66f,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));

            var cb = new MyGuiControlCheckbox(
                position: new Vector2(checkX, y),
                isChecked: initialValue,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
            cb.IsCheckedChanged = c => onChanged(c.IsChecked);
            Controls.Add(cb);
        }

        private void AddSliderRow(string label, float labelX, float sliderX, float y, float min, float max, float initial, bool intValue, Action<float> onChanged)
        {
            Controls.Add(new MyGuiControlLabel(
                position: new Vector2(labelX, y),
                text: label,
                textScale: 0.68f,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));

            var slider = new MyGuiControlSlider(
                position: new Vector2(sliderX, y),
                minValue: min,
                maxValue: max,
                width: 0.28f,
                defaultValue: initial,
                labelText: intValue ? "{0:0}" : "{0:0.00}",
                labelDecimalPlaces: intValue ? 0 : 2,
                labelScale: 0.66f,
                labelSpaceWidth: 0.055f,
                intValue: intValue,
                showLabel: true);
            slider.ValueChanged = s => onChanged(s.Value);
            Controls.Add(slider);
        }

        protected override void OnClosed()
        {
            base.OnClosed();
            Config.Save();
        }
    }
}
