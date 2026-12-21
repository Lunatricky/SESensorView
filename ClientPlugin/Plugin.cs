using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using SESensorView.Core;
using SESensorView.Rendering;
using SESensorView.Replay;
using SESensorView.UI;
using VRage.Input;
using VRage.Plugins;

#if !LOCAL_BUILD
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]
#endif

namespace SESensorView
{
    public class Plugin : IPlugin
    {
        public const string Name = "SESensorView";
        public static Plugin Instance { get; private set; }

        internal static ISensorShaderPass ShaderPass { get; private set; } = new SensorShaderPass();

        private bool _updateFailed;

        // Called by Pulsar before Init with <Asset Name="AssetFolder">
        public void LoadAssets(string folder)
        {
            Log.Info("Shader asset folder: " + folder);
            var pass = ShaderPass as SensorShaderPass;
            pass?.SetAssetFolder(folder);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Init(object gameInstance)
        {
            Instance = this;
            Log.Info("Initializing Sensor View (Phase 2 + MP Sync)...");
            Config.Load();
            ShaderPass.SetEnabled(Config.Current.Enabled);
            ApplyPatches();
            Log.Info("Sensor View initialized.");
        }

        private static void ApplyPatches()
        {
            var harmony = new Harmony(Name);
            foreach (Type type in AccessTools.GetTypesFromAssembly(Assembly.GetExecutingAssembly()))
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0)
                    continue;

                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                    Log.Info("Applied Harmony patch: " + type.Name);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Failed to apply patch " + type.Name);
                }
            }
        }

        public void Update()
        {
            if (_updateFailed)
                return;

            try
            {
                ReplayPlaybackManager.UpdateFrame();
                HandleHotkeys();
            }
            catch (Exception ex)
            {
                _updateFailed = true;
                Log.Error(ex, "Plugin.Update");
            }
        }

        private static void HandleHotkeys()
        {
            Config cfg = Config.Current;
            if (!cfg.HotkeysEnabled)
                return;

            IMyInput input = MyInput.Static;
            if (input == null || MySession.Static == null)
                return;

            if (!input.IsAnyCtrlKeyPressed() || !input.IsAnyAltKeyPressed())
                return;

            if (input.IsNewKeyPressed(cfg.ToggleOverlayKey))
            {
                cfg.Enabled = !cfg.Enabled;
                ShaderPass.SetEnabled(cfg.Enabled);
                Config.Save();
                Log.Hud(cfg.Enabled ? "Sensor View ON" : "Sensor View OFF", 1800);
            }
            else if (input.IsNewKeyPressed(cfg.ToggleXRayKey))
            {
                cfg.XRayMode = !cfg.XRayMode;
                Config.Save();
                Log.Hud(cfg.XRayMode ? "X-Ray Mode ON (see-through)" : "X-Ray Mode OFF (terrain occluded)", 1800);
            }
            else if (input.IsNewKeyPressed(cfg.ToggleRecordKey))
            {
                ReplayRecorder.ToggleRecording();
            }
            else if (input.IsNewKeyPressed(cfg.ToggleHeatmapKey))
            {
                cfg.ShowDamageHeatmap = !cfg.ShowDamageHeatmap;
                Config.Save();
                Log.Hud(cfg.ShowDamageHeatmap ? "Damage Heatmap ON" : "Damage Heatmap OFF", 1800);
            }
            else if (input.IsNewKeyPressed(cfg.ClearTrailsKey))
            {
                TrackManager.Clear();
                DamageHeatmapManager.Clear();
                BallisticTracker.Clear();
                TacticalOverlayManager.Clear();
                Log.Hud("Trails & heatmap cleared", 1500);
            }
            else if (input.IsNewKeyPressed(cfg.SlowerTimeKey))
            {
                TimeControl.Slower();
            }
            else if (input.IsNewKeyPressed(cfg.FasterTimeKey))
            {
                TimeControl.Faster();
            }
            else if (input.IsNewKeyPressed(cfg.PauseTimeKey))
            {
                TimeControl.TogglePause();
            }
            else if (input.IsNewKeyPressed(cfg.StepTickKey))
            {
                TimeControl.StepOneTick();
            }
            else if (input.IsNewKeyPressed(cfg.OpenSettingsKey))
            {
                Instance?.OpenConfigDialog();
            }
            else if (input.IsNewKeyPressed(cfg.OpenReplayBrowserKey))
            {
                MyGuiSandbox.AddScreen(new ReplayBrowserScreen());
            }
        }

        public void OpenConfigDialog()
        {
            MyGuiSandbox.AddScreen(new ConfigScreen());
        }

        public void Dispose()
        {
            try
            {
                ChatCommands.Unhook();
                ClientMpSync.Unregister();
                ShaderPass?.Dispose();
                TimeControl.Reset();
                TrackManager.ResetSession();
                DamageHeatmapManager.ResetSession();
                BallisticTracker.ResetSession();
                TacticalOverlayManager.ResetSession();
                ReplayRecorder.ResetSession();
                ReplayPlaybackManager.ResetSession();
                Config.Save();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Plugin.Dispose");
            }

            Instance = null;
        }
    }
}
