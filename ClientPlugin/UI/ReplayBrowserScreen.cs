using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sandbox.Graphics.GUI;
using SESensorView.Replay;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace SESensorView.UI
{
    /// <summary>
    /// Replay Browser, Dual-Run Comparison loader, and Direct Timeline Scrubber UI (Phase 4B).
    /// </summary>
    internal sealed class ReplayBrowserScreen : MyGuiScreenBase
    {
        private MyGuiControlListbox _fileList;
        private MyGuiControlLabel _statusLabel;
        private MyGuiControlLabel _playbackInfoLabel;
        private MyGuiControlSlider _seekSlider;
        private MyGuiControlButton _alignButton;
        private MyGuiControlButton _playPauseButton;
        private MyGuiControlButton _reverseButton;
        private MyGuiControlButton _coopSyncButton;
        private bool _updatingSliderFromPlayback;

        public ReplayBrowserScreen()
            : base(
                position: new Vector2(0.5f, 0.5f),
                backgroundColor: new Vector4(0.08f, 0.10f, 0.14f, 0.94f),
                size: new Vector2(0.76f, 0.80f))
        {
            EnabledBackgroundFade = true;
            CloseButtonEnabled = true;
            RecreateControls(true);
        }

        public override string GetFriendlyName() => "SESensorViewReplayBrowserScreen";

        public override void RecreateControls(bool constructor)
        {
            base.RecreateControls(constructor);

            AddCaption("SE Sensor View — Replays & Dual-Run Scrubber", Vector4.One, new Vector2(0f, 0.005f), 0.82f);

            // Folder info label
            Controls.Add(new MyGuiControlLabel(
                position: new Vector2(-0.34f, -0.315f),
                text: "Folder: " + ReplayRecorder.GetReplaysDirectory(),
                textScale: 0.52f,
                font: MyFontEnum.Blue,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));

            // Replay list
            _fileList = new MyGuiControlListbox(
                position: new Vector2(0f, -0.145f),
                visualStyle: MyGuiControlListboxStyleEnum.Default)
            {
                Size = new Vector2(0.68f, 0.28f),
                VisibleRowsCount = 8,
                MultiSelect = false
            };
            _fileList.ItemDoubleClicked += _ => LoadSelectedAsPrimary();
            Controls.Add(_fileList);

            // Load / Compare / Refresh row
            float loadRowY = 0.035f;
            Controls.Add(new MyGuiControlButton(
                position: new Vector2(-0.26f, loadRowY),
                size: new Vector2(0.15f, 0.042f),
                text: new StringBuilder("Load Run A"),
                onButtonClick: _ => LoadSelectedAsPrimary()));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(-0.09f, loadRowY),
                size: new Vector2(0.16f, 0.042f),
                text: new StringBuilder("Load Run B"),
                onButtonClick: _ => LoadSelectedAsComparison()));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(0.08f, loadRowY),
                size: new Vector2(0.14f, 0.042f),
                text: new StringBuilder("Clear B"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.ClearComparison();
                    RefreshPlaybackStatus();
                }));

            _alignButton = new MyGuiControlButton(
                position: new Vector2(0.255f, loadRowY),
                size: new Vector2(0.17f, 0.042f),
                text: new StringBuilder("Align: Start"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.ToggleAlignMode();
                    RefreshPlaybackStatus();
                });
            Controls.Add(_alignButton);

            // Loaded status summary
            _statusLabel = new MyGuiControlLabel(
                position: new Vector2(-0.34f, 0.095f),
                text: "No replay loaded.",
                textScale: 0.60f,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            Controls.Add(_statusLabel);

            _playbackInfoLabel = new MyGuiControlLabel(
                position: new Vector2(-0.34f, 0.130f),
                text: "Time: 00:00.0 / 00:00.0 | Speed: 1.0x | Cam: FREE CAM",
                textScale: 0.58f,
                font: MyFontEnum.Blue,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            Controls.Add(_playbackInfoLabel);

            _coopSyncButton = new MyGuiControlButton(
                position: new Vector2(0.235f, 0.112f),
                size: new Vector2(0.21f, 0.038f),
                text: new StringBuilder(CoopReplaySync.GetUiButtonLabel()),
                onButtonClick: _ =>
                {
                    Config.Current.SyncCoopReplayTimeline = !Config.Current.SyncCoopReplayTimeline;
                    Config.Save();
                    if (Config.Current.SyncCoopReplayTimeline)
                        CoopReplaySync.NotifyLocalStateChanged();
                    RefreshPlaybackStatus();
                });
            Controls.Add(_coopSyncButton);

            // Direct Timeline Seek Slider
            Controls.Add(new MyGuiControlLabel(
                position: new Vector2(-0.34f, 0.175f),
                text: "Timeline Seek (s)",
                textScale: 0.60f,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));

            _seekSlider = new MyGuiControlSlider(
                position: new Vector2(0.07f, 0.175f),
                minValue: 0f,
                maxValue: 1f,
                width: 0.44f,
                defaultValue: 0f,
                labelText: "{0:0.0}s",
                labelDecimalPlaces: 1,
                labelScale: 0.60f,
                labelSpaceWidth: 0.065f,
                intValue: false,
                showLabel: true);
            _seekSlider.ValueChanged = s =>
            {
                if (_updatingSliderFromPlayback || !ReplayPlaybackManager.IsActive)
                    return;
                ReplayPlaybackManager.Seek(s.Value);
                RefreshPlaybackStatus();
            };
            Controls.Add(_seekSlider);

            // Transport controls row
            float transY = 0.240f;
            _playPauseButton = new MyGuiControlButton(
                position: new Vector2(-0.27f, transY),
                size: new Vector2(0.13f, 0.042f),
                text: new StringBuilder("Play"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.TogglePlayPause();
                    RefreshPlaybackStatus();
                });
            Controls.Add(_playPauseButton);

            _reverseButton = new MyGuiControlButton(
                position: new Vector2(-0.13f, transY),
                size: new Vector2(0.12f, 0.042f),
                text: new StringBuilder("Forward"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.ToggleReverse();
                    RefreshPlaybackStatus();
                });
            Controls.Add(_reverseButton);

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(-0.005f, transY),
                size: new Vector2(0.105f, 0.042f),
                text: new StringBuilder("-1 Fr"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.StepFrame(-1);
                    RefreshPlaybackStatus();
                }));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(0.105f, transY),
                size: new Vector2(0.105f, 0.042f),
                text: new StringBuilder("+1 Fr"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.StepFrame(1);
                    RefreshPlaybackStatus();
                }));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(0.21f, transY),
                size: new Vector2(0.085f, 0.042f),
                text: new StringBuilder("Spd -"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.CycleSpeed(-1);
                    RefreshPlaybackStatus();
                }));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(0.30f, transY),
                size: new Vector2(0.085f, 0.042f),
                text: new StringBuilder("Spd +"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.CycleSpeed(1);
                    RefreshPlaybackStatus();
                }));

            // Bottom utility row
            float botY = 0.325f;
            Controls.Add(new MyGuiControlButton(
                position: new Vector2(-0.24f, botY),
                size: new Vector2(0.14f, 0.042f),
                text: new StringBuilder("Cycle Cam"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.CycleCameraTarget();
                    RefreshPlaybackStatus();
                }));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(-0.08f, botY),
                size: new Vector2(0.14f, 0.042f),
                text: new StringBuilder("Unload"),
                onButtonClick: _ =>
                {
                    ReplayPlaybackManager.Unload();
                    RefreshPlaybackStatus();
                }));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(0.08f, botY),
                size: new Vector2(0.14f, 0.042f),
                text: new StringBuilder("Refresh"),
                onButtonClick: _ => PopulateReplayList()));

            Controls.Add(new MyGuiControlButton(
                position: new Vector2(0.24f, botY),
                size: new Vector2(0.14f, 0.042f),
                text: new StringBuilder("Close"),
                onButtonClick: _ => CloseScreen()));

            PopulateReplayList();
            RefreshPlaybackStatus();
        }

        private void PopulateReplayList()
        {
            _fileList.Items.Clear();

            try
            {
                string dir = ReplayRecorder.GetReplaysDirectory();
                if (!Directory.Exists(dir))
                {
                    _fileList.Items.Add(new MyGuiControlListbox.Item(
                        new StringBuilder("(No recordings yet — press Ctrl+Alt+R in SP to record)"),
                        userData: null));
                    return;
                }

                string[] files = Directory.GetFiles(dir, "*.svreplay", SearchOption.TopDirectoryOnly);
                if (files.Length == 0)
                {
                    _fileList.Items.Add(new MyGuiControlListbox.Item(
                        new StringBuilder("(No .svreplay files found — press Ctrl+Alt+R to record)"),
                        userData: null));
                    return;
                }

                // Sort newest first
                Array.Sort(files, (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));

                for (int i = 0; i < files.Length; i++)
                {
                    ReplayFileSummary s = ReplayPlaybackSession.ReadSummary(files[i]);
                    string label;
                    if (s.IsValid)
                    {
                        DateTime localDt = s.StartUtcTicks > 0
                            ? new DateTime(s.StartUtcTicks, DateTimeKind.Utc).ToLocalTime()
                            : File.GetLastWriteTime(files[i]);
                        label = string.Format("{0}  |  {1}  |  {2} ent  |  {3:yyyy-MM-dd HH:mm}",
                            s.FileName,
                            ReplayHudRenderer.FormatTime(s.DurationSeconds),
                            s.EntityCount,
                            localDt);
                    }
                    else
                    {
                        label = s.FileName + "  (incomplete / unreadable)";
                    }

                    _fileList.Items.Add(new MyGuiControlListbox.Item(
                        new StringBuilder(label),
                        toolTip: s.FilePath,
                        userData: s.IsValid ? s.FilePath : null));
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ReplayBrowserScreen.PopulateReplayList");
            }
        }

        private string GetSelectedFilePath()
        {
            if (_fileList == null || _fileList.SelectedItems == null || _fileList.SelectedItems.Count == 0)
                return null;
            return _fileList.SelectedItems[0].UserData as string;
        }

        private void LoadSelectedAsPrimary()
        {
            string path = GetSelectedFilePath();
            if (string.IsNullOrEmpty(path))
                return;

            ReplayPlaybackManager.LoadPrimary(path);
            RefreshPlaybackStatus();
        }

        private void LoadSelectedAsComparison()
        {
            string path = GetSelectedFilePath();
            if (string.IsNullOrEmpty(path))
                return;

            ReplayPlaybackManager.LoadComparison(path);
            RefreshPlaybackStatus();
        }

        private void RefreshPlaybackStatus()
        {
            if (_statusLabel == null)
                return;

            if (_coopSyncButton != null)
                _coopSyncButton.Text = CoopReplaySync.GetUiButtonLabel();

            if (!ReplayPlaybackManager.IsActive)
            {
                _statusLabel.Text = "No replay loaded. Select a file above and click Load Run A.";
                _playbackInfoLabel.Text = "Time: 00:00.0 / 00:00.0  |  Speed: 1.0x  |  Cam: FREE CAM";
                _playPauseButton.Text = "Play";
                _reverseButton.Text = "Forward";
                _alignButton.Text = ReplayPlaybackManager.AlignMode == DualRunAlignMode.FirstImpact ? "Align: Impact" : "Align: Start";

                _updatingSliderFromPlayback = true;
                _seekSlider.MaxValue = 1f;
                _seekSlider.Value = 0f;
                _updatingSliderFromPlayback = false;
                return;
            }

            string runA = ReplayPlaybackManager.Primary.FileName;
            string runB = ReplayPlaybackManager.HasComparison ? ReplayPlaybackManager.Comparison.FileName : "None";
            _statusLabel.Text = string.Format("Run A: {0}   |   Run B: {1}", runA, runB);

            string camName = string.IsNullOrEmpty(ReplayPlaybackManager.CameraTargetName)
                ? "FREE CAM"
                : ReplayPlaybackManager.CameraTargetName;

            _playbackInfoLabel.Text = string.Format(
                "Time: {0} / {1}  |  {2}  |  Speed: {3:0.##}x  |  Cam: {4}",
                ReplayHudRenderer.FormatTime(ReplayPlaybackManager.CurrentTime),
                ReplayHudRenderer.FormatTime(ReplayPlaybackManager.Duration),
                ReplayPlaybackManager.IsPlaying ? (ReplayPlaybackManager.IsReverse ? "REV" : "PLAY") : "PAUSED",
                ReplayPlaybackManager.CurrentSpeed,
                camName);

            _playPauseButton.Text = ReplayPlaybackManager.IsPlaying ? "Pause" : "Play";
            _reverseButton.Text = ReplayPlaybackManager.IsReverse ? "Reverse" : "Forward";
            _alignButton.Text = ReplayPlaybackManager.AlignMode == DualRunAlignMode.FirstImpact ? "Align: Impact" : "Align: Start";

            _updatingSliderFromPlayback = true;
            float maxDur = (float)Math.Max(0.1, ReplayPlaybackManager.Duration);
            if (Math.Abs(_seekSlider.MaxValue - maxDur) > 0.01f)
                _seekSlider.MaxValue = maxDur;
            _seekSlider.Value = (float)MathHelper.Clamp(ReplayPlaybackManager.CurrentTime, 0.0, maxDur);
            _updatingSliderFromPlayback = false;
        }

        public override bool Update(bool hasFocus)
        {
            bool ret = base.Update(hasFocus);
            if (ReplayPlaybackManager.IsActive && ReplayPlaybackManager.IsPlaying)
            {
                RefreshPlaybackStatus();
            }
            return ret;
        }
    }
}
