using Sandbox;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using VRage.Game;

namespace SESensorView.Core
{
    /// <summary>
    /// Offline single-player simulation speed controller and single-tick stepper.
    /// Keeps every executed simulation tick at SE's native 1/60s step so Havok physics
    /// and Programmable Block Update1 scripts behave identically to real time.
    /// Strictly disabled in multiplayer.
    /// </summary>
    internal static class TimeControl
    {
        private static readonly float[] SpeedPresets = { 0.0f, 0.1f, 0.25f, 0.5f, 1.0f };
        private static int _presetIndex = 4; // 1.0x default
        private static int _lastActivePresetIndex = 4;
        private static double _tickAccumulator;
        private static int _pendingStepTicks;

        public static float CurrentScale => SpeedPresets[_presetIndex];
        public static bool IsCustomPaused => _presetIndex == 0;
        public static bool IsModified => _presetIndex != 4;

        public static bool IsOfflineSinglePlayer(MySession session = null)
        {
            var s = session ?? MySession.Static;
            if (s == null || s.IsUnloading)
                return false;

            if (MyMultiplayer.Static != null)
                return false;

            if (!Sync.IsServer)
                return false;

            return s.IsPausable();
        }

        public static void Reset()
        {
            _presetIndex = 4;
            _lastActivePresetIndex = 4;
            _tickAccumulator = 0.0;
            _pendingStepTicks = 0;
        }

        public static void Slower()
        {
            if (!IsOfflineSinglePlayer())
            {
                Log.Hud("Time control is only available in offline single-player", 2500, MyFontEnum.Red);
                return;
            }

            if (_presetIndex > 0)
            {
                _presetIndex--;
                if (_presetIndex > 0)
                    _lastActivePresetIndex = _presetIndex;
                _tickAccumulator = 0.0;
                _pendingStepTicks = 0;
            }

            AnnounceState();
        }

        public static void Faster()
        {
            if (!IsOfflineSinglePlayer())
            {
                Log.Hud("Time control is only available in offline single-player", 2500, MyFontEnum.Red);
                return;
            }

            if (_presetIndex < SpeedPresets.Length - 1)
            {
                _presetIndex++;
                if (_presetIndex > 0)
                    _lastActivePresetIndex = _presetIndex;
                _tickAccumulator = 0.0;
                _pendingStepTicks = 0;
            }

            AnnounceState();
        }

        public static void TogglePause()
        {
            if (!IsOfflineSinglePlayer())
            {
                Log.Hud("Time control is only available in offline single-player", 2500, MyFontEnum.Red);
                return;
            }

            if (_presetIndex == 0)
            {
                _presetIndex = _lastActivePresetIndex > 0 ? _lastActivePresetIndex : 4;
            }
            else
            {
                _lastActivePresetIndex = _presetIndex;
                _presetIndex = 0;
            }

            _tickAccumulator = 0.0;
            _pendingStepTicks = 0;
            AnnounceState();
        }

        public static void StepOneTick()
        {
            if (!IsOfflineSinglePlayer())
            {
                Log.Hud("Tick-step is only available in offline single-player", 2500, MyFontEnum.Red);
                return;
            }

            if (_presetIndex != 0)
            {
                _lastActivePresetIndex = _presetIndex;
                _presetIndex = 0;
                _tickAccumulator = 0.0;
            }

            _pendingStepTicks++;
            Log.Hud("Step +1 tick (Paused)", 1000, MyFontEnum.White);
        }

        /// <summary>
        /// Called from MySession.Update prefix. Returns true to execute this simulation tick,
        /// or false to skip it (while keeping rendering &amp; spectator camera smooth).
        /// </summary>
        public static bool ShouldRunSimulationTick(MySession session)
        {
            // Never interfere when the game itself is paused (Esc menu / Pause key)
            if (MySandboxGame.IsPaused)
                return true;

            if (!IsOfflineSinglePlayer(session))
            {
                if (IsModified)
                    Reset();
                return true;
            }

            if (_presetIndex == 4)
                return true;

            if (_presetIndex == 0)
            {
                if (_pendingStepTicks > 0)
                {
                    _pendingStepTicks--;
                    return true;
                }
                return false;
            }

            _tickAccumulator += SpeedPresets[_presetIndex];
            if (_tickAccumulator >= 1.0)
            {
                _tickAccumulator -= 1.0;
                return true;
            }

            return false;
        }

        public static string GetStatusText()
        {
            if (!IsOfflineSinglePlayer() || !IsModified)
                return null;

            if (_presetIndex == 0)
                return "SIM PAUSED (Ctrl+Alt+. to step 1 tick, Ctrl+Alt+P to resume)";

            return string.Format("SIM SPEED: {0:0.##}x", SpeedPresets[_presetIndex]);
        }

        private static void AnnounceState()
        {
            if (_presetIndex == 0)
                Log.Hud("Simulation PAUSED (Ctrl+Alt+. to step +1 tick)", 2000, MyFontEnum.White);
            else
                Log.Hud(string.Format("Simulation speed: {0:0.##}x", SpeedPresets[_presetIndex]), 1800, MyFontEnum.White);
        }
    }
}
