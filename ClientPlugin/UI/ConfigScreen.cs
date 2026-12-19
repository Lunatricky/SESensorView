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
            : base(new Vector2(0.5f, 0.5f), MyGuiConstants.SCREEN_BACKGROUND_COLOR, new Vector2(0.54f, 0.78f), false, null, MySandboxGame.Config.UIBkOpacity, MySandboxGame.Config.UIOpacity)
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

            float y = -0.31f;
            const float step = 0.044f;
            const float leftX = -0.23f;
            const float checkX = 0.16f;

            AddCheckboxRow("Enable Overlay (Ctrl+Alt+V)", leftX, checkX, y, cfg.Enabled, v => cfg.Enabled = v); y += step;
            AddCheckboxRow("3D Flight Trails", leftX, checkX, y, cfg.ShowTrails, v => cfg.ShowTrails = v); y += step;
            AddCheckboxRow("2D HUD Telemetry Boxes", leftX, checkX, y, cfg.ShowTelemetry, v => cfg.ShowTelemetry = v); y += step;
            AddCheckboxRow("Impact / Destruction Markers", leftX, checkX, y, cfg.ShowImpactMarkers, v => cfg.ShowImpactMarkers = v); y += step;
            AddCheckboxRow("Velocity Vector Lines", leftX, checkX, y, cfg.ShowVelocityVectors, v => cfg.ShowVelocityVectors = v); y += step;
            AddCheckboxRow("Track Vanilla Rockets", leftX, checkX, y, cfg.TrackVanillaMissiles, v => cfg.TrackVanillaMissiles = v); y += step;
            AddCheckboxRow("Depth-Read Trails (Occluded by Terrain)", leftX, checkX, y, cfg.DepthReadTrails, v => cfg.DepthReadTrails = v); y += step;
            AddCheckboxRow("Small Grids Only (Missiles / Fighters)", leftX, checkX, y, cfg.TrackFilter == GridTrackFilter.SmallGridsOnly, v =>
            {
                cfg.TrackFilter = v ? GridTrackFilter.SmallGridsOnly : GridTrackFilter.AllMovingGrids;
            }); y += step + 0.01f;

            AddSliderRow("Min Speed (m/s)", leftX, 0.06f, y, 0f, 50f, cfg.MinSpeedMetersPerSec, true, v => cfg.MinSpeedMetersPerSec = v); y += step;
            AddSliderRow("Trail Lifetime (s)", leftX, 0.06f, y, 10f, 300f, cfg.TrailLifetimeSeconds, true, v => cfg.TrailLifetimeSeconds = v); y += step;
            AddSliderRow("Trail Thickness", leftX, 0.06f, y, 0.05f, 1.5f, cfg.TrailThickness, false, v => cfg.TrailThickness = v); y += step;
            AddSliderRow("Telemetry Range (m)", leftX, 0.06f, y, 500f, 20000f, cfg.MaxTelemetryDistanceMeters, true, v => cfg.MaxTelemetryDistanceMeters = v); y += step + 0.015f;

            // Hotkey reference footer
            Controls.Add(new MyGuiControlLabel(
                position: new Vector2(0f, y),
                text: "Hotkeys (Ctrl+Alt+): V Toggle | C Clear | -/+ Sim Speed | P Pause | . Step +1 Tick",
                textScale: 0.58f,
                font: MyFontEnum.Blue,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER));

            // Action buttons
            float btnY = 0.335f;
            var clearBtn = new MyGuiControlButton(
                position: new Vector2(-0.11f, btnY),
                text: new StringBuilder("Clear Trails"),
                onButtonClick: _ =>
                {
                    TrackManager.Clear();
                    Log.Hud("Trails cleared", 1500);
                });
            Controls.Add(clearBtn);

            var closeBtn = new MyGuiControlButton(
                position: new Vector2(0.11f, btnY),
                text: new StringBuilder("Save & Close"),
                onButtonClick: _ =>
                {
                    Config.Save();
                    CloseScreen();
                });
            Controls.Add(closeBtn);
        }

        private void AddCheckboxRow(string label, float labelX, float checkX, float y, bool initialValue, Action<bool> onChanged)
        {
            Controls.Add(new MyGuiControlLabel(
                position: new Vector2(labelX, y),
                text: label,
                textScale: 0.75f,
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
                textScale: 0.72f,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));

            var slider = new MyGuiControlSlider(
                position: new Vector2(sliderX, y),
                minValue: min,
                maxValue: max,
                width: 0.24f,
                defaultValue: initial,
                labelText: intValue ? "{0:0}" : "{0:0.00}",
                labelDecimalPlaces: intValue ? 0 : 2,
                labelScale: 0.68f,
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
