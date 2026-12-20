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
            : base(new Vector2(0.5f, 0.5f), MyGuiConstants.SCREEN_BACKGROUND_COLOR, new Vector2(0.58f, 0.92f), false, null, MySandboxGame.Config.UIBkOpacity, MySandboxGame.Config.UIOpacity)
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

            float y = -0.405f;
            const float step = 0.0335f;
            const float leftX = -0.24f;
            const float checkX = 0.17f;

            AddCheckboxRow("Enable Overlay (Ctrl+Alt+V)", leftX, checkX, y, cfg.Enabled, v => { cfg.Enabled = v; Plugin.ShaderPass.SetEnabled(v); }); y += step;
            AddCheckboxRow("Sensor View Shader Pass (Dark World + Grid Glow)", leftX, checkX, y, cfg.EnableSensorShader, v => cfg.EnableSensorShader = v); y += step;
            AddCheckboxRow("3D Block Silhouettes (OFF = Bounding Box)", leftX, checkX, y, cfg.UseMeshSilhouettes, v => cfg.UseMeshSilhouettes = v); y += step;
            AddCheckboxRow("X-Ray Mode (See Grids & Trails Through Terrain, Ctrl+Alt+X)", leftX, checkX, y, cfg.XRayMode, v => cfg.XRayMode = v); y += step;
            AddCheckboxRow("3D Flight Trails", leftX, checkX, y, cfg.ShowTrails, v => cfg.ShowTrails = v); y += step;
            AddCheckboxRow("2D HUD Telemetry Boxes", leftX, checkX, y, cfg.ShowTelemetry, v => cfg.ShowTelemetry = v); y += step;
            AddCheckboxRow("Impact / Destruction Markers", leftX, checkX, y, cfg.ShowImpactMarkers, v => cfg.ShowImpactMarkers = v); y += step;
            AddCheckboxRow("Post-Hit Damage Heatmap (Ctrl+Alt+H)", leftX, checkX, y, cfg.ShowDamageHeatmap, v => cfg.ShowDamageHeatmap = v); y += step;
            AddCheckboxRow("Velocity Vector Lines", leftX, checkX, y, cfg.ShowVelocityVectors, v => cfg.ShowVelocityVectors = v); y += step;
            AddCheckboxRow("Track Vanilla Rockets", leftX, checkX, y, cfg.TrackVanillaMissiles, v => cfg.TrackVanillaMissiles = v); y += step;
            AddCheckboxRow("Use Torch Server Track Sync (MP)", leftX, checkX, y, cfg.UseServerSync, v => cfg.UseServerSync = v); y += step;
            AddCheckboxRow("Auto-Record Replays in Single-Player", leftX, checkX, y, cfg.AutoRecordInSp, v => cfg.AutoRecordInSp = v); y += step;
            AddCheckboxRow("Replay Outer-Hull Proxy Meshes", leftX, checkX, y, cfg.IncludeReplayProxyMeshes, v => cfg.IncludeReplayProxyMeshes = v); y += step;
            AddCheckboxRow("Small Grids Only (Missiles / Fighters)", leftX, checkX, y, cfg.TrackFilter == GridTrackFilter.SmallGridsOnly, v =>
            {
                cfg.TrackFilter = v ? GridTrackFilter.SmallGridsOnly : GridTrackFilter.AllMovingGrids;
            }); y += step + 0.008f;

            AddSliderRow("Min Speed (m/s)", leftX, 0.06f, y, 0f, 50f, cfg.MinSpeedMetersPerSec, true, v => cfg.MinSpeedMetersPerSec = v); y += step;
            AddSliderRow("Trail Lifetime (s)", leftX, 0.06f, y, 10f, 300f, cfg.TrailLifetimeSeconds, true, v => cfg.TrailLifetimeSeconds = v); y += step;
            AddSliderRow("Trail Thickness", leftX, 0.06f, y, 0.05f, 1.5f, cfg.TrailThickness, false, v => cfg.TrailThickness = v); y += step;
            AddSliderRow("Telemetry Range (m)", leftX, 0.06f, y, 500f, 30000f, cfg.MaxTelemetryDistanceMeters, true, v => cfg.MaxTelemetryDistanceMeters = v); y += step;
            AddSliderRow("Replay Rate (Hz)", leftX, 0.06f, y, 15f, 60f, cfg.ReplayRecordRateHz, true, v => cfg.ReplayRecordRateHz = (int)Math.Round(v)); y += step + 0.010f;

            Controls.Add(new MyGuiControlLabel(
                position: new Vector2(0f, y),
                text: "Hotkeys (Ctrl+Alt+): V Overlay | X X-Ray | H Heatmap | R Rec | C Clear | -/+ Speed | P Pause | . Step",
                textScale: 0.56f,
                font: MyFontEnum.Blue,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER));

            float btnY = 0.405f;
            Controls.Add(new MyGuiControlButton(
                position: new Vector2(-0.11f, btnY),
                text: new StringBuilder("Clear All"),
                onButtonClick: _ =>
                {
                    TrackManager.Clear();
                    DamageHeatmapManager.Clear();
                    Log.Hud("Trails & heatmap cleared", 1500);
                }));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(0.11f, btnY),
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
                textScale: 0.70f,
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
                textScale: 0.70f,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));

            var slider = new MyGuiControlSlider(
                position: new Vector2(sliderX, y),
                minValue: min,
                maxValue: max,
                width: 0.24f,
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
