using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using SESensorView.Core;
using SESensorView.Rendering;
using SESensorView.UI;
using VRage.Input;
using VRage.Plugins;

#if !LOCAL_BUILD
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]
#endif

namespace SESensorView
{
    public class Plugin : IPlugin
    {
        public const string Name = "SESensorView";
        public static Plugin Instance { get; private set; }

        // Phase 2 hook: shader pass (no-op in Phase 1)
        internal static ISensorShaderPass ShaderPass { get; private set; } = new NullSensorShaderPass();

        private bool _updateFailed;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Init(object gameInstance)
        {
            Instance = this;
            Log.Info("Initializing Sensor View (Phase 1)...");
            Config.Load();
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
            if (input == null)
                return;

            // Only process gameplay hotkeys when a session is loaded
            if (MySession.Static == null)
                return;

            // Require Ctrl + Alt modifier to avoid colliding with SE controls or Advanced Shaders
            if (!input.IsAnyCtrlKeyPressed() || !input.IsAnyAltKeyPressed())
                return;

            if (input.IsNewKeyPressed(cfg.ToggleOverlayKey))
            {
                cfg.Enabled = !cfg.Enabled;
                ShaderPass.SetEnabled(cfg.Enabled);
                Config.Save();
                Log.Hud(cfg.Enabled ? "Overlay ON" : "Overlay OFF", 1800);
            }
            else if (input.IsNewKeyPressed(cfg.ClearTrailsKey))
            {
                TrackManager.Clear();
                Log.Hud("Trails cleared", 1500);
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
        }

        // Pulsar displays a gear icon in the Plugins list when this method is present
        public void OpenConfigDialog()
        {
            MyGuiSandbox.AddScreen(new ConfigScreen());
        }

        public void Dispose()
        {
            // Do not call harmony.UnpatchAll() so other plugins remain unaffected
            try
            {
                ShaderPass?.Dispose();
                TimeControl.Reset();
                TrackManager.ResetSession();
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
