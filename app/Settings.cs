using GHelper.Ally;
using GHelper.AnimeMatrix;
using GHelper.AutoUpdate;
using GHelper.Battery;
using GHelper.Display;
using GHelper.Fan;
using GHelper.Gpu;
using GHelper.Helpers;
using GHelper.Input;
using GHelper.Mode;
using GHelper.Peripherals;
using GHelper.Peripherals.Keyboard;
using GHelper.Peripherals.Mouse;
using GHelper.Properties;
using GHelper.UI;
using GHelper.USB;
using System.Diagnostics;
using System.Timers;

namespace GHelper
{
    public partial class SettingsForm : RForm
    {
        ContextMenuStrip contextMenuStrip = new CustomContextMenu();
        ToolStripMenuItem menuEco, menuStandard, menuUltimate, menuOptimized;
        DonateControl donateControl;

        public GPUModeControl gpuControl;
        public AllyControl allyControl;
        AutoUpdateControl updateControl;

        AsusMouseSettings? mouseSettings;
        AsusKeyboardSettings? keyboardSettings;

        public AniMatrixControl matrixControl;

        public static System.Timers.Timer sensorTimer = default!;
        private static readonly bool sensorsAlways = AppConfig.Is("sensors_always");
        private readonly System.Windows.Forms.Timer batteryTimer = new() { Interval = 200 };
        private static long _lastHiddenAt; // Track when window was last hidden for adaptive background polling

        public Matrix? matrixForm;
        public Slash? slashForm;
        public Fans? fansForm;
        public Extra? extraForm;
        public Updates? updatesForm;
        public Handheld? handheldForm;
        public OverlayConfig? overlayForm;

        static long lastRefresh;
        static long lastBatteryRefresh;
        static long lastPeripheralCheck;
        static long lastLostFocus;

        bool isGpuSection = true;
        bool isMuxGpu = true;
        bool isEcoGpu = true;

        bool batteryMouseOver = false;
        bool batteryFullMouseOver = false;

        bool sliderGammaIgnore = false;
        bool isProgrammaticBrightnessChange = false;
        bool activateCheck = false;
        bool _displayOff = false;

        private GHelper.UI.RButton? buttonAutoScreen;
        private GHelper.UI.RButton? buttonAutoKeyboard;
        private MainSparklinePanel? _mainSparkline;
        private TableLayoutPanel? _panelExtBrightness;
        private GHelper.UI.Slider? _trackExtBrightness;
        private Label? _labelExtBrightness;
        private GHelper.UI.RButton? _buttonSyncExtBrightness;
        private bool _isProgrammaticExtBrightness = false;

        public void RefreshExternalDisplayVisibility()
        {
            if (_panelExtBrightness == null) return;
            if (InvokeRequired) { BeginInvoke(RefreshExternalDisplayVisibility); return; }
            bool extConnected = ExternalDisplayBrightness.HasExternalDisplayConnected();
            if (_panelExtBrightness.Visible != extConnected)
            {
                _panelExtBrightness.Visible = extConnected;
            }
            if (extConnected)
            {
                Task.Run(() =>
                {
                    int extB = ExternalDisplayBrightness.Get();
                    if (extB >= 0 && IsHandleCreated)
                    {
                        BeginInvoke(() =>
                        {
                            _isProgrammaticExtBrightness = true;
                            if (_trackExtBrightness != null) _trackExtBrightness.Value = extB;
                            if (_labelExtBrightness != null) _labelExtBrightness.Text = $"External: {extB}%";
                            _isProgrammaticExtBrightness = false;
                        });
                    }
                });
            }
        }

        public void SetMainSparklineVisible(bool visible)
        {
            if (_mainSparkline == null) return;
            if (InvokeRequired) { BeginInvoke(() => SetMainSparklineVisible(visible)); return; }
            _mainSparkline.Visible = visible;
            if (visible) _mainSparkline.Invalidate();
        }

        private Windows.Devices.Sensors.LightSensor? ambientLightSensor;
        private System.Windows.Forms.Timer? ambientLightPollTimer;
        private float _smoothedLux = -1f;
        public static float CurrentLux { get; private set; } = -1f;
        public static bool HasHardwareLightSensor { get; private set; } = false;
        private static int[][]? _cachedScreenCurve = null;
        private static int[][]? _cachedKeyboardCurve = null;

        public static void InvalidateCurveCache()
        {
            _cachedScreenCurve = null;
            _cachedKeyboardCurve = null;
        }

        public static string GetAmbientSourceShortLabel()
        {
            if (HasHardwareLightSensor) return "ALS";
            int mode = AppConfig.Get("als_fallback_mode", 0);
            return mode == 1 ? "Solar+Screen" : "Solar";
        }

        private void InitAmbientLightSensor()
        {
            try
            {
                ambientLightSensor = Windows.Devices.Sensors.LightSensor.GetDefault();
                HasHardwareLightSensor = ambientLightSensor != null;
                if (ambientLightSensor != null)
                {
                    ambientLightSensor.ReportInterval = Math.Max(ambientLightSensor.MinimumReportInterval, 1000);
                    ambientLightSensor.ReadingChanged += LightSensor_ReadingChanged;
                }
            }
            catch
            {
                ambientLightSensor = null;
                HasHardwareLightSensor = false;
            }

            ambientLightPollTimer = new System.Windows.Forms.Timer
            {
                Interval = HasHardwareLightSensor ? 2000 : 4000
            };
            ambientLightPollTimer.Tick += (s, e) => PollLightSensor();
            ambientLightPollTimer.Start();
            CurrentLux = HasHardwareLightSensor ? -1f : ComputeFallbackAmbientLux();
        }

        public static float ComputeFallbackAmbientLux()
        {
            DateTime now = DateTime.Now;
            double hour = now.Hour + (now.Minute / 60.0) + (now.Second / 3600.0);

            // Smooth solar illuminance curve (0 - 500 Lux)
            // Night (22:00 - 06:00): 12 Lux
            // Dawn ramp (06:00 - 09:00): 12 -> 240 Lux
            // Daytime (09:00 - 17:00): 240 -> 420 (at 13:00) -> 240 Lux
            // Dusk/Evening ramp (17:00 - 22:00): 240 -> 12 Lux
            float solarLux;
            if (hour >= 6.0 && hour < 9.0)
            {
                double t = (hour - 6.0) / 3.0;
                solarLux = (float)(12.0 + t * (240.0 - 12.0));
            }
            else if (hour >= 9.0 && hour < 17.0)
            {
                double t = (hour - 9.0) / 8.0; // 0..1, peak at 0.5 (13:00)
                solarLux = (float)(240.0 + Math.Sin(t * Math.PI) * 180.0);
            }
            else if (hour >= 17.0 && hour < 22.0)
            {
                double t = (hour - 17.0) / 5.0;
                solarLux = (float)(240.0 - t * (240.0 - 12.0));
            }
            else
            {
                solarLux = 12f;
            }

            // Power state awareness: slightly lower effective Lux on battery so screen dims ~10-15% and saves power
            bool onBattery = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online;
            if (onBattery)
                solarLux *= 0.78f;

            // Optional Mode 1: Blend with average desktop screen luminance (16x16 fast GDI sample)
            if (AppConfig.Get("als_fallback_mode", 0) == 1)
            {
                float luma = SampleDesktopLuminance();
                if (luma >= 0f)
                {
                    // Map screen content luma (0..1) into -60..+90 Lux adjustment
                    float contentOffset = (luma - 0.35f) * 150f;
                    solarLux = Math.Clamp(solarLux + contentOffset, 5f, 500f);
                }
            }

            return Math.Clamp((float)Math.Round(solarLux), 0f, 500f);
        }

        private static float SampleDesktopLuminance()
        {
            try
            {
                var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
                using var bmp = new Bitmap(16, 16);
                using (var g = Graphics.FromImage(bmp))
                {
                    // Sample 4x4 grid points from screen to 16x16 bitmap using StretchBlt via CopyFromScreen
                    int stepX = Math.Max(1, bounds.Width / 4);
                    int stepY = Math.Max(1, bounds.Height / 4);
                    double sum = 0;
                    int count = 0;
                    for (int gx = 0; gx < 4; gx++)
                    {
                        for (int gy = 0; gy < 4; gy++)
                        {
                            int sx = bounds.X + gx * stepX + stepX / 2;
                            int sy = bounds.Y + gy * stepY + stepY / 2;
                            g.CopyFromScreen(sx, sy, gx * 4, gy * 4, new Size(2, 2), CopyPixelOperation.SourceCopy);
                            Color c = bmp.GetPixel(gx * 4, gy * 4);
                            sum += (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
                            count++;
                        }
                    }
                    return count > 0 ? (float)(sum / count) : -1f;
                }
            }
            catch
            {
                return -1f;
            }
        }

        private int InterpolateCurve(string key, float lux, int defaultMax)
        {
            int[][]? points = key == "screen_curve" ? _cachedScreenCurve : _cachedKeyboardCurve;
            if (points == null)
            {
                string? saved = AppConfig.GetString(key);
                if (!string.IsNullOrEmpty(saved))
                {
                    try { points = System.Text.Json.JsonSerializer.Deserialize<int[][]>(saved); } catch { }
                }
                if (points == null || points.Length == 0)
                {
                    if (defaultMax == 100)
                        points = new int[][] { new int[] { 0, 20 }, new int[] { 100, 50 }, new int[] { 500, 100 } };
                    else
                        points = new int[][] { new int[] { 0, 3 }, new int[] { 50, 2 }, new int[] { 200, 1 }, new int[] { 500, 0 } };
                }
                if (key == "screen_curve") _cachedScreenCurve = points;
                else _cachedKeyboardCurve = points;
            }

            if (lux <= points[0][0]) return points[0][1];
            if (lux >= points[points.Length - 1][0]) return points[points.Length - 1][1];

            for (int i = 0; i < points.Length - 1; i++)
            {
                if (lux >= points[i][0] && lux <= points[i + 1][0])
                {
                    int span = points[i + 1][0] - points[i][0];
                    if (span <= 0) return points[i][1];
                    float t = (lux - points[i][0]) / (float)span;
                    return (int)Math.Round(points[i][1] + t * (points[i + 1][1] - points[i][1]));
                }
            }
            return points[0][1];
        }

        public void TriggerAlsUpdate()
        {
            PollLightSensor(force: true);
        }

        private bool ShouldSkipAlsPoll(bool force)
        {
            if (force) return false;
            if (InputDispatcher.lidClose || Aura.sessionLock || _displayOff) return true;
            if (!Visible && AppConfig.Get("auto_screen_brightness") != 1 && AppConfig.Get("auto_keyboard_brightness") != 1) return true;
            return false;
        }

        private void PollLightSensor(bool force = false)
        {
            if (ShouldSkipAlsPoll(force)) return;
            try
            {
                if (ambientLightSensor != null)
                {
                    var reading = ambientLightSensor.GetCurrentReading();
                    if (reading != null)
                    {
                        ProcessLightReading(reading.IlluminanceInLux, force);
                        return;
                    }
                }
                ProcessLightReading(ComputeFallbackAmbientLux(), force);
            }
            catch { }
        }

        private void LightSensor_ReadingChanged(Windows.Devices.Sensors.LightSensor sender, Windows.Devices.Sensors.LightSensorReadingChangedEventArgs args)
        {
            if (ShouldSkipAlsPoll(false)) return;
            try
            {
                if (args?.Reading != null)
                {
                    ProcessLightReading(args.Reading.IlluminanceInLux, force: false);
                }
            }
            catch { }
        }

        private void ProcessLightReading(float rawLux, bool force)
        {
            CurrentLux = rawLux;
            if (_smoothedLux < 0 || force)
                _smoothedLux = rawLux;
            else
                _smoothedLux = (_smoothedLux * 0.65f) + (rawLux * 0.35f);

            float lux = _smoothedLux;
            if (!IsHandleCreated || IsDisposed || Disposing) return;

            try
            {
                this.BeginInvoke(new Action(() =>
                {
                    if (IsDisposed || Disposing) return;
                    if (AppConfig.Get("auto_screen_brightness") == 1)
                    {
                        int newScreenBright = Math.Clamp(InterpolateCurve("screen_curve", lux, 100), 0, 100);
                        int diff = Math.Abs(trackScreenBrightness.Value - newScreenBright);
                        // Require >= 2% change (hysteresis) unless forced or hitting 0%/100% endpoints
                        if (force || diff >= 2 || (diff >= 1 && (newScreenBright == 0 || newScreenBright == 100)))
                        {
                            UpdateBrightnessSlider(newScreenBright);
                            ScreenBrightness.SetAsync(newScreenBright);
                        }
                    }
                    if (AppConfig.Get("auto_keyboard_brightness") == 1)
                    {
                        // Do not turn keyboard backlight back on when folded in Tablet/Tent mode, lid closed, or idle-off
                        if (!InputDispatcher.tabletMode && !InputDispatcher.tentMode && !InputDispatcher.lidClose && InputDispatcher.backlightActivity)
                        {
                            int newKbBright = Math.Clamp(InterpolateCurve("keyboard_curve", lux, 3), 0, 3);
                            if (trackKeyboardBrightness.Value != newKbBright)
                            {
                                try
                                {
                                    isProgrammaticBrightnessChange = true;
                                    trackKeyboardBrightness.Value = newKbBright;
                                }
                                finally
                                {
                                    isProgrammaticBrightnessChange = false;
                                }
                            }
                            if (AppConfig.HasRearLight() && AppConfig.Get("auto_rear_brightness", 1) == 1)
                            {
                                int curRear = Aura.GetRearBrightness();
                                if (curRear != newKbBright)
                                {
                                    AppConfig.Set("rear_brightness", newKbBright);
                                    UpdateRearBrightnessButton();
                                    Task.Run(() => Aura.ApplyRearBrightness(newKbBright));
                                }
                            }
                        }
                    }
                    UpdateScreenHeaderLabel();
                }));
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private string _baseScreenTitle = "";

        public void UpdateScreenHeaderLabel()
        {
            if (string.IsNullOrEmpty(_baseScreenTitle))
                _baseScreenTitle = Properties.Strings.LaptopScreen;

            string posturePart = InputDispatcher.tabletMode
                ? "  •  Tablet"
                : (InputDispatcher.tentMode ? "  •  Tent" : "");
            SetLabelText(labelSreen, $"{_baseScreenTitle}{posturePart}");

            if (buttonAutoScreen != null && CurrentLux >= 0)
            {
                string luxStr = HasHardwareLightSensor
                    ? $"{Math.Round(CurrentLux)} Lux (ALS)"
                    : $"~{Math.Round(CurrentLux)} Lux ({GetAmbientSourceShortLabel()})";
                string tip = $"Ambient Light: {luxStr}\nLeft-click: Toggle Auto Screen Brightness  |  Right-click: Edit Auto Brightness Curve  |  Ctrl+Right-click: Switch Solar / Solar+Screen Mode";
                if (toolTip.GetToolTip(buttonAutoScreen) != tip)
                    toolTip.SetToolTip(buttonAutoScreen, tip);
            }
        }

        private static void SetLabelText(Label label, string text)
        {
            if (label.Text != text) label.Text = text;
        }

        public SettingsForm()
        {

            InitializeComponent();
            InitAmbientLightSensor();

            if (ambientLightSensor == null)
            {
                AppConfig.Set("auto_screen_brightness", 0);
                AppConfig.Set("auto_keyboard_brightness", 0);
            }
            else
            {
                Task.Run(() => PollLightSensor());
            }

            this.trackScreenBrightness = new GHelper.UI.Slider();
            this.labelScreenBrightness = new System.Windows.Forms.Label();
            this.trackKeyboardBrightness = new GHelper.UI.Slider();
            this.labelKeyboardBrightness = new System.Windows.Forms.Label();

            this.trackScreenBrightness.Max = 100;
            this.trackScreenBrightness.Step = 1;
            this.trackScreenBrightness.Min = 0;

            this.trackKeyboardBrightness.Max = 3;
            this.trackKeyboardBrightness.Step = 1;
            this.trackKeyboardBrightness.Min = 0;

            int minLabelWidth = TextRenderer.MeasureText("Brightness: 100%  ", this.Font).Width;
            int sliderRowHeight = Math.Max(28, sliderBattery.Height);
            int smallBtnWidth = Math.Max(56, TextRenderer.MeasureText("Curve  ", this.Font).Width);
            int smallBtnHeight = Math.Max(24, sliderRowHeight - 4);

            // ==== Screen Second Row Switches (Touch/Pen, Rotation, HDR, Auto HDR, Overlay) ====
            buttonTouchscreen.Click += (s, e) =>
            {
                var currentMode = _cachedTouchPenMode ?? TouchPenMode.TouchAndPen;
                var nextMode = currentMode switch
                {
                    TouchPenMode.TouchAndPen => TouchPenMode.PenOnly,
                    TouchPenMode.PenOnly => TouchPenMode.Off,
                    _ => TouchPenMode.TouchAndPen
                };
                ApplyTouchPenModeUI(nextMode);
            };
            buttonTouchscreen.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    var currentMode = _cachedTouchPenMode ?? TouchPenMode.TouchAndPen;
                    var nextMode = currentMode == TouchPenMode.PenOnly
                        ? TouchPenMode.TouchAndPen
                        : TouchPenMode.PenOnly;
                    ApplyTouchPenModeUI(nextMode);
                }
            };
            toolTip.SetToolTip(buttonTouchscreen, "Left-click: Cycle Touch: On → Pen Only (Palm Rejection) → Touch: Off  |  Right-click: Quick Pen Only Mode");

            buttonRotation.Click += (s, e) =>
            {
                int nextOrient = AutoRotationControl.CycleOrientation();
                VisualiseRotation();
                SetContextMenu();
                Program.toast.RunToast("Screen Rotation: " + AutoRotationControl.GetOrientationLabel(nextOrient), ToastIcon.Touchpad);
            };
            buttonRotation.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    if (AutoRotationControl.GetOrientation() != AutoRotationControl.DMDO_DEFAULT)
                    {
                        AutoRotationControl.SetOrientation(AutoRotationControl.DMDO_DEFAULT);
                        VisualiseRotation();
                        SetContextMenu();
                        Program.toast.RunToast("Screen Rotation: Reset to Landscape (0°)", ToastIcon.Touchpad);
                    }
                    else
                    {
                        bool unlocked = AutoRotationControl.Toggle();
                        VisualiseRotation();
                        SetContextMenu();
                        Program.toast.RunToast(unlocked ? "Sensor Auto-Rotation: Unlocked" : "Sensor Auto-Rotation: Locked", ToastIcon.Touchpad);
                    }
                }
            };
            toolTip.SetToolTip(buttonRotation, "Left-click: Rotate Display (0° → 90° → 180° → 270°)  |  Right-click: Reset to 0° or Toggle Sensor Auto-Rotation Lock");


            buttonHDR.Click += (s, e) =>
            {
                bool nextHdr = !ScreenCCD.GetHDRStatus();
                buttonHDR.Activated = nextHdr || ScreenCCD.GetAutoHDR();
                Program.toast.RunToast(nextHdr ? "HDR: On" : "HDR: Off", nextHdr ? ToastIcon.BrightnessUp : ToastIcon.BrightnessDown);
                Task.Run(() =>
                {
                    ScreenCCD.ToggleHDR();
                    ScreenControl.InitScreen();
                });
            };
            buttonHDR.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    bool nowAuto = ScreenCCD.ToggleAutoHDR();
                    VisualiseScreenSwitches(ScreenCCD.GetHDRStatus());
                    Program.toast.RunToast(nowAuto ? "Game Auto HDR: On" : "Game Auto HDR: Off", nowAuto ? ToastIcon.BrightnessUp : ToastIcon.BrightnessDown);
                }
            };
            toolTip.SetToolTip(buttonHDR, "Left-click: Toggle Windows Display HDR  |  Right-click: Toggle Windows 11 Auto HDR for Games");
            buttonAutoHDR.Visible = false;

            toolTip.SetToolTip(buttonOverdrive, "Toggle Panel Overdrive (faster pixel response time)");
            toolTip.SetToolTip(buttonOverlay, "Left-click: Configure Overlay  |  Right-click: Toggle Overlay On/Off");

            // ==== Screen Brightness Layout ====
            TableLayoutPanel panelScreenBrightnessContainer = new TableLayoutPanel();
            panelScreenBrightnessContainer.AutoSize = true;
            panelScreenBrightnessContainer.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            panelScreenBrightnessContainer.Dock = DockStyle.Top;
            panelScreenBrightnessContainer.Margin = new Padding(8, 2, 8, 2);
            panelScreenBrightnessContainer.Padding = new Padding(4, 0, 4, 0);
            panelScreenBrightnessContainer.ColumnCount = 3;
            panelScreenBrightnessContainer.RowCount = 1;
            panelScreenBrightnessContainer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, minLabelWidth));
            panelScreenBrightnessContainer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panelScreenBrightnessContainer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            panelScreenBrightnessContainer.RowStyles.Add(new RowStyle(SizeType.Absolute, sliderRowHeight));

            labelScreenBrightness.AutoSize = false;
            labelScreenBrightness.MinimumSize = new Size(minLabelWidth, smallBtnHeight);
            labelScreenBrightness.Dock = DockStyle.Fill;
            labelScreenBrightness.Margin = new Padding(2, 0, 4, 0);
            labelScreenBrightness.TextAlign = ContentAlignment.MiddleLeft;
            labelScreenBrightness.Text = "Brightness:";

            buttonAutoScreen = new GHelper.UI.RButton();
            buttonAutoScreen.Size = new Size(smallBtnWidth, smallBtnHeight);
            buttonAutoScreen.Margin = new Padding(3, 2, 6, 2);
            buttonAutoScreen.BorderRadius = 5;
            buttonAutoScreen.Secondary = false;
            buttonAutoScreen.BorderColor = colorEco;
            buttonAutoScreen.Text = "Auto";
            buttonAutoScreen.Activated = AppConfig.Get("auto_screen_brightness") == 1;
            toolTip.SetToolTip(buttonAutoScreen, "Left-click: Toggle Auto Screen Brightness  |  Right-click: Edit Auto Brightness Curve  |  Ctrl+Right-click: Switch Solar / Solar+Screen Mode");

            trackScreenBrightness.Dock = DockStyle.Fill;
            trackScreenBrightness.Margin = new Padding(0, 1, 0, 1);
            trackScreenBrightness.Size = new Size(200, sliderRowHeight - 2);
            trackScreenBrightness.Enabled = true;
            trackScreenBrightness.accentColor = buttonAutoScreen.Activated ? colorEco : colorStandard;

            buttonAutoScreen.Click += (s, e) => {
                int next = AppConfig.Get("auto_screen_brightness") == 1 ? 0 : 1;
                AppConfig.Set("auto_screen_brightness", next);
                buttonAutoScreen.Activated = next == 1;
                buttonAutoScreen.Invalidate();
                trackScreenBrightness.accentColor = buttonAutoScreen.Activated ? colorEco : colorStandard;
                trackScreenBrightness.Invalidate();
                if (buttonAutoScreen.Activated) Task.Run(() => PollLightSensor(force: true));
            };
            buttonAutoScreen.MouseDown += (s, e) => {
                if (e.Button == MouseButtons.Right)
                {
                    if (Control.ModifierKeys == Keys.Control && !HasHardwareLightSensor)
                    {
                        int nextMode = AppConfig.Get("als_fallback_mode", 0) == 0 ? 1 : 0;
                        AppConfig.Set("als_fallback_mode", nextMode);
                        Task.Run(() => PollLightSensor(force: true));
                        Program.toast?.RunToast(nextMode == 1 ? "Auto Brightness Source: Solar + Screen Luminance" : "Auto Brightness Source: Smart Solar Schedule", ToastIcon.BrightnessUp);
                    }
                    else
                    {
                        new BrightnessCurve().ShowDialog(this);
                    }
                }
            };
            panelScreenBrightnessContainer.Controls.Add(labelScreenBrightness, 0, 0);
            panelScreenBrightnessContainer.Controls.Add(buttonAutoScreen, 1, 0);
            panelScreenBrightnessContainer.Controls.Add(trackScreenBrightness, 2, 0);

            this.panelScreen.Controls.Add(panelScreenBrightnessContainer);
            this.panelScreen.Controls.SetChildIndex(panelScreenBrightnessContainer, 1);

            // ==== External Monitor DDC/CI Brightness Layout (ONLY shown when an external display is connected) ====
            _panelExtBrightness = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Margin = new Padding(0),
                Padding = new Padding(4, 0, 4, 0),
                ColumnCount = 3,
                RowCount = 1,
                Visible = ExternalDisplayBrightness.HasExternalDisplayConnected()
            };
            _panelExtBrightness.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _panelExtBrightness.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _panelExtBrightness.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _panelExtBrightness.RowStyles.Add(new RowStyle(SizeType.Absolute, sliderRowHeight));

            _labelExtBrightness = new Label
            {
                AutoSize = true,
                MinimumSize = new Size(minLabelWidth, smallBtnHeight),
                Dock = DockStyle.Fill,
                Margin = new Padding(4, 0, 6, 0),
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "External: 80%"
            };

            _buttonSyncExtBrightness = new GHelper.UI.RButton
            {
                Text = "Sync",
                Size = new Size(smallBtnWidth, smallBtnHeight),
                Margin = new Padding(2, 2, 6, 2),
                BorderRadius = 4,
                Secondary = true,
                BorderColor = colorStandard,
                Activated = AppConfig.Is("sync_ext_brightness")
            };
            toolTip.SetToolTip(_buttonSyncExtBrightness, "Sync external monitor DDC/CI brightness automatically with the laptop screen brightness slider");

            _trackExtBrightness = new GHelper.UI.Slider
            {
                Min = 0,
                Max = 100,
                Step = 1,
                Value = AppConfig.Get("ext_brightness", 80),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 1, 0, 1),
                Size = new Size(200, sliderRowHeight - 2),
                accentColor = _buttonSyncExtBrightness.Activated ? colorEco : colorStandard
            };

            _buttonSyncExtBrightness.Click += (s, e) =>
            {
                bool next = !AppConfig.Is("sync_ext_brightness");
                AppConfig.Set("sync_ext_brightness", next ? 1 : 0);
                _buttonSyncExtBrightness.Activated = next;
                _buttonSyncExtBrightness.Invalidate();
                _trackExtBrightness.accentColor = next ? colorEco : colorStandard;
                _trackExtBrightness.Invalidate();
                if (next)
                {
                    int b = trackScreenBrightness.Value;
                    _isProgrammaticExtBrightness = true;
                    _trackExtBrightness.Value = b;
                    _labelExtBrightness.Text = $"External: {b}%";
                    _isProgrammaticExtBrightness = false;
                    ExternalDisplayBrightness.SetAsync(b);
                }
            };

            _trackExtBrightness.ValueChanged += (s, e) =>
            {
                if (_isProgrammaticExtBrightness) return;
                int v = _trackExtBrightness.Value;
                _labelExtBrightness.Text = $"External: {v}%";
                ExternalDisplayBrightness.SetAsync(v);
            };

            _panelExtBrightness.Controls.Add(_labelExtBrightness, 0, 0);
            _panelExtBrightness.Controls.Add(_buttonSyncExtBrightness, 1, 0);
            _panelExtBrightness.Controls.Add(_trackExtBrightness, 2, 0);

            this.panelScreen.Controls.Add(_panelExtBrightness);
            this.panelScreen.Controls.SetChildIndex(_panelExtBrightness, 1);

            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) => RefreshExternalDisplayVisibility();

            // ==== Keyboard Brightness Layout ====
            TableLayoutPanel panelKeyboardBrightnessContainer = new TableLayoutPanel();
            panelKeyboardBrightnessContainer.AutoSize = true;
            panelKeyboardBrightnessContainer.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            panelKeyboardBrightnessContainer.Dock = DockStyle.Top;
            panelKeyboardBrightnessContainer.Margin = new Padding(8, 2, 8, 2);
            panelKeyboardBrightnessContainer.Padding = new Padding(4, 0, 4, 0);
            panelKeyboardBrightnessContainer.ColumnCount = 3;
            panelKeyboardBrightnessContainer.RowCount = 1;
            panelKeyboardBrightnessContainer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, minLabelWidth));
            panelKeyboardBrightnessContainer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panelKeyboardBrightnessContainer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            panelKeyboardBrightnessContainer.RowStyles.Add(new RowStyle(SizeType.Absolute, sliderRowHeight));

            labelKeyboardBrightness.AutoSize = false;
            labelKeyboardBrightness.MinimumSize = new Size(minLabelWidth, smallBtnHeight);
            labelKeyboardBrightness.Dock = DockStyle.Fill;
            labelKeyboardBrightness.Margin = new Padding(2, 0, 4, 0);
            labelKeyboardBrightness.TextAlign = ContentAlignment.MiddleLeft;
            labelKeyboardBrightness.Text = "Backlight:";
            labelKeyboardBrightness.Cursor = Cursors.Hand;
            labelKeyboardBrightness.Visible = true;
            toolTip.SetToolTip(labelKeyboardBrightness, "Right-click: Cycle Keyboard Backlight Idle Auto-Off Timer (Off / 30s / 60s / 120s)");
            labelKeyboardBrightness.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    bool onBat = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online;
                    int curTimeout = onBat ? AppConfig.Get("keyboard_timeout", 60) : AppConfig.Get("keyboard_ac_timeout", 0);
                    int nextTimeout = curTimeout switch
                    {
                        0 => 30,
                        <= 30 => 60,
                        <= 60 => 120,
                        _ => 0
                    };
                    AppConfig.Set("keyboard_timeout", nextTimeout);
                    AppConfig.Set("keyboard_ac_timeout", nextTimeout);
                    Program.inputDispatcher?.InitBacklightTimer();
                    UpdateKeyboardBrightnessLabel(trackKeyboardBrightness.Value);
                    Program.toast.RunToast(nextTimeout > 0 ? $"Keyboard Idle Auto-Off: {nextTimeout}s" : "Keyboard Idle Auto-Off: Off", ToastIcon.BacklightUp);
                }
            };

            buttonAutoKeyboard = new GHelper.UI.RButton();
            buttonAutoKeyboard.Text = "Auto";
            buttonAutoKeyboard.Size = new Size(smallBtnWidth, smallBtnHeight);
            buttonAutoKeyboard.Margin = new Padding(3, 2, 6, 2);
            buttonAutoKeyboard.BorderRadius = 5;
            buttonAutoKeyboard.Secondary = false;
            buttonAutoKeyboard.BorderColor = colorEco;
            buttonAutoKeyboard.Activated = AppConfig.Get("auto_keyboard_brightness") == 1;
            toolTip.SetToolTip(buttonAutoKeyboard, AppConfig.HasRearLight()
                ? "Left-click: Toggle Auto Keyboard & Rear Window Brightness  |  Right-click: Edit Auto Brightness Curve  |  Ctrl+Right-click: Toggle Rear Window Auto-Sync"
                : "Left-click: Toggle Auto Keyboard Backlight  |  Right-click: Edit Auto Brightness Curve");

            trackKeyboardBrightness.Dock = DockStyle.Fill;
            trackKeyboardBrightness.Margin = new Padding(0, 1, 0, 1);
            trackKeyboardBrightness.Size = new Size(200, sliderRowHeight - 2);
            trackKeyboardBrightness.Enabled = true;
            trackKeyboardBrightness.accentColor = buttonAutoKeyboard.Activated ? colorEco : colorStandard;

            buttonAutoKeyboard.Click += (s, e) => {
                int next = AppConfig.Get("auto_keyboard_brightness") == 1 ? 0 : 1;
                AppConfig.Set("auto_keyboard_brightness", next);
                buttonAutoKeyboard.Activated = next == 1;
                buttonAutoKeyboard.Invalidate();
                trackKeyboardBrightness.accentColor = buttonAutoKeyboard.Activated ? colorEco : colorStandard;
                trackKeyboardBrightness.Invalidate();
                if (buttonAutoKeyboard.Activated) Task.Run(() => PollLightSensor(force: true));
            };
            buttonAutoKeyboard.MouseDown += (s, e) => {
                if (e.Button == MouseButtons.Right)
                {
                    if (Control.ModifierKeys == Keys.Control && AppConfig.HasRearLight())
                    {
                        int nextSync = AppConfig.Get("auto_rear_brightness", 1) == 1 ? 0 : 1;
                        AppConfig.Set("auto_rear_brightness", nextSync);
                        if (nextSync == 1 && AppConfig.Get("auto_keyboard_brightness") == 1)
                            Task.Run(() => PollLightSensor(force: true));
                        Program.toast?.RunToast(nextSync == 1 ? "Sync Rear Window RGB with Auto Backlight: On" : "Sync Rear Window RGB with Auto Backlight: Off", ToastIcon.BacklightUp);
                    }
                    else
                    {
                        new BrightnessCurve().ShowDialog(this);
                    }
                }
            };
            panelKeyboardBrightnessContainer.Controls.Add(labelKeyboardBrightness, 0, 0);
            panelKeyboardBrightnessContainer.Controls.Add(buttonAutoKeyboard, 1, 0);
            panelKeyboardBrightnessContainer.Controls.Add(trackKeyboardBrightness, 2, 0);

            this.panelKeyboard.Controls.Add(panelKeyboardBrightnessContainer);
            this.panelKeyboard.Controls.SetChildIndex(panelKeyboardBrightnessContainer, 1);

            // ==== Battery Longevity & Power-Saver Bar (5 Buttons matching Screen Buttons) ====
            toolTip.SetToolTip(buttonPauseCharge, "Stop charging when plugged in (sets EC limit to 40% for AC bypass when battery > 40%)");
            buttonPauseCharge.Click += (s, e) =>
            {
                BatteryControl.ToggleChargePause();
                VisualiseBatteryOptions();
            };

            toolTip.SetToolTip(buttonSmartCharge, "Left-click: Toggle Smart Charge Threshold (only charge when battery drops below threshold; stays on AC bypass above it)  |  Right-click: Cycle threshold (<50% / <60% / <70%)");
            buttonSmartCharge.Click += (s, e) =>
            {
                BatteryControl.ToggleSmartCharge();
                VisualiseBatteryOptions();
            };
            buttonSmartCharge.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    BatteryControl.CycleSmartChargeMin();
                    VisualiseBatteryOptions();
                }
            };

            toolTip.SetToolTip(buttonBatteryBoost, "Left-click: Disable CPU Turbo Boost on battery  |  Right-click: Toggle Ultra-Eco Travel Mode (Silent + Eco GPU + 60Hz + 1-Zone + No Boost + Power Saver)");
            buttonBatteryBoost.Click += (s, e) =>
            {
                int next = AppConfig.Is("limit_cpu_boost_battery") ? 0 : 1;
                AppConfig.Set("limit_cpu_boost_battery", next);
                VisualiseBatteryOptions();
                Task.Run(() =>
                {
                    if (Program.modeControl != null) Program.modeControl.SetPerformanceMode();
                });
            };
            buttonBatteryBoost.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    TravelMode.Toggle();
                }
            };

            buttonBatteryMiniled.Visible = false;
            buttonBatteryHDR.Visible = false;

            InitTheme(true);
            checkStartup.BackColor = RForm.formBack;
            VisualiseBatteryOptions();

            gpuControl = new GPUModeControl(this);
            updateControl = new AutoUpdateControl(this);
            matrixControl = new AniMatrixControl(this);
            allyControl = new AllyControl(this);

            buttonSilent.Text = Properties.Strings.Silent;
            buttonBalanced.Text = Properties.Strings.Balanced;
            buttonTurbo.Text = Properties.Strings.Turbo;
            buttonFans.Text = Properties.Strings.FansPower;

            buttonEco.Text = Properties.Strings.EcoMode;
            buttonUltimate.Text = Properties.Strings.UltimateMode;
            buttonStandard.Text = Properties.Strings.StandardMode;
            buttonOptimized.Text = Properties.Strings.Optimized;
            buttonStopGPU.Text = Properties.Strings.StopGPUApps;

            buttonScreenAuto.Text = Properties.Strings.AutoMode;
            buttonOverdrive.Text = Properties.Strings.Overdrive;
            buttonMiniled.Text = Properties.Strings.Multizone;

            buttonKeyboardColor.Text = Properties.Strings.Color;
            buttonKeyboard.Text = Properties.Strings.Extra;

            labelPerf.Text = Properties.Strings.PerformanceMode;
            labelGPU.Text = Properties.Strings.GPUMode;
            labelSreen.Text = Properties.Strings.LaptopScreen;
            UpdateKeyboardLabel();
            labelMatrix.Text = Properties.Strings.AnimeMatrix;
            labelBatteryTitle.Text = Properties.Strings.BatteryChargeLimit;
            labelBatteryTitle.Cursor = Cursors.Hand;
            pictureBattery.Cursor = Cursors.Hand;
            labelBattery.Cursor = Cursors.Hand;

            EventHandler openBatteryHealth = (s, e) =>
            {
                new GHelper.Battery.BatteryHealthForm().ShowDialog(this);
            };

            labelBatteryTitle.Click += openBatteryHealth;
            pictureBattery.Click += openBatteryHealth;
            labelBattery.Click += openBatteryHealth;

            checkStartup.Text = Properties.Strings.RunOnStartup;

            buttonMatrix.Text = "Matrix";
            buttonQuit.Text = Properties.Strings.Quit;
            buttonUpdates.Text = Properties.Strings.Updates;
            buttonDonate.Text = Properties.Strings.Donate;

            buttonController.Text = Properties.Strings.Controller;
            labelAlly.Text = Properties.Strings.AllyController;

            // Accessible Labels

            panelMatrix.AccessibleName = Properties.Strings.AnimeMatrix;
            sliderBattery.AccessibleName = Properties.Strings.BatteryChargeLimit;
            buttonQuit.AccessibleName = Properties.Strings.Quit;
            buttonUpdates.AccessibleName = Properties.Strings.BiosAndDriverUpdates;
            panelPerformance.AccessibleName = Properties.Strings.PerformanceMode;
            buttonSilent.AccessibleName = Properties.Strings.Silent;
            buttonBalanced.AccessibleName = Properties.Strings.Balanced;
            buttonTurbo.AccessibleName = Properties.Strings.Turbo;
            buttonFans.AccessibleName = Properties.Strings.FansAndPower;
            panelGPU.AccessibleName = Properties.Strings.GPUMode;
            buttonEco.AccessibleName = Properties.Strings.EcoMode;
            buttonStandard.AccessibleName = Properties.Strings.StandardMode;
            buttonOptimized.AccessibleName = Properties.Strings.Optimized;
            buttonUltimate.AccessibleName = Properties.Strings.UltimateMode;
            panelScreen.AccessibleName = Properties.Strings.LaptopScreen;

            buttonScreenAuto.AccessibleName = Properties.Strings.AutoMode;

            panelKeyboard.AccessibleName = Properties.Strings.LaptopKeyboard;
            buttonKeyboard.AccessibleName = Properties.Strings.ExtraSettings;
            buttonKeyboardColor.AccessibleName = Properties.Strings.LaptopKeyboard + " " + Properties.Strings.Color;
            comboKeyboard.AccessibleName = Properties.Strings.LaptopBacklight;

            FormClosing += SettingsForm_FormClosing;
            Deactivate += SettingsForm_LostFocus;
            Activated += SettingsForm_Focused;

            buttonSilent.BorderColor = colorEco;
            buttonBalanced.BorderColor = colorStandard;
            buttonTurbo.BorderColor = colorTurbo;
            buttonFans.BorderColor = colorCustom;

            buttonEco.BorderColor = colorEco;
            buttonStandard.BorderColor = colorStandard;
            buttonUltimate.BorderColor = colorTurbo;
            buttonOptimized.BorderColor = colorEco;
            buttonXGM.BorderColor = colorTurbo;

            button60Hz.BorderColor = colorGray;
            button120Hz.BorderColor = colorGray;
            buttonScreenAuto.BorderColor = colorGray;
            buttonOverdrive.BorderColor = colorTurbo;
            buttonMiniled.BorderColor = colorTurbo;

            buttonTouchscreen.BorderColor = colorEco;
            buttonRotation.BorderColor = colorStandard;
            buttonHDR.BorderColor = colorTurbo;
            buttonAutoHDR.BorderColor = colorStandard;
            buttonOverlay.BorderColor = colorEco;

            buttonFnLock.BorderColor = colorStandard;
            buttonMicMute.BorderColor = colorTurbo;
            buttonPowerSaver.BorderColor = colorEco;

            buttonPauseCharge.BorderColor = colorStandard;
            buttonSmartCharge.BorderColor = colorStandard;
            buttonBatteryBoost.BorderColor = colorEco;
            buttonBatteryMiniled.BorderColor = colorEco;
            buttonBatteryHDR.BorderColor = colorEco;

            buttonEnergySaver.BackColor = colorEco;
            buttonEnergySaver.ForeColor = SystemColors.ControlLightLight;
            buttonEnergySaver.Click += ButtonEnergySaver_Click;

            buttonAmdOled.BackColor = colorTurbo;
            buttonAmdOled.ForeColor = SystemColors.ControlLightLight;
            buttonAmdOled.Click += ButtonAmdOled_Click;

            buttonArmoury.BackColor = colorTurbo;
            buttonArmoury.ForeColor = SystemColors.ControlLightLight;
            buttonArmoury.Click += ButtonArmoury_Click;

            buttonSilent.Click += ButtonSilent_Click;
            toolTip.SetToolTip(buttonSilent, "Left-click: Silent Mode  |  Right-click: Toggle Auto-Silent Mode when folded into Tablet Mode");
            buttonSilent.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    int next = AppConfig.Get("auto_tablet_silent", 1) == 1 ? 0 : 1;
                    AppConfig.Set("auto_tablet_silent", next);
                    Program.toast.RunToast(next == 1 ? "Auto Tablet Silent Mode: On" : "Auto Tablet Silent Mode: Off", ToastIcon.Touchpad);
                }
            };
            buttonBalanced.Click += ButtonBalanced_Click;
            buttonTurbo.Click += ButtonTurbo_Click;

            buttonEco.Click += ButtonEco_Click;
            buttonStandard.Click += ButtonStandard_Click;
            buttonUltimate.Click += ButtonUltimate_Click;
            buttonOptimized.Click += ButtonOptimized_Click;
            buttonStopGPU.Click += ButtonStopGPU_Click;
            pictureGPU.Click += PictureGPU_Click;

            VisibleChanged += SettingsForm_VisibleChanged;

            button60Hz.Click += Button60Hz_Click;
            button120Hz.Click += Button120Hz_Click;
            buttonScreenAuto.Click += ButtonScreenAuto_Click;
            buttonOverdrive.Click += ButtonOverdrive_Click;
            buttonMiniled.Click += ButtonMiniled_Click;
            buttonFHD.Click += ButtonFHD_Click;
            buttonHDRControl.Click += ButtonHDRControl_Click;

            buttonQuit.Click += ButtonQuit_Click;

            buttonKeyboardColor.Click += ButtonKeyboardColor_Click;
            buttonKeyboardColor.Swatch2Click += ButtonKeyboardColor2_Click;

            buttonFans.Click += ButtonFans_Click;
            buttonKeyboard.Click += ButtonKeyboard_Click;
            buttonController.Click += ButtonHandheld_Click;

            labelCPUFan.Click += LabelCPUFan_Click;
            labelGPUFan.Click += LabelCPUFan_Click;
            labelMidFan.Click += LabelCPUFan_Click;
            labelXGMFan.Click += LabelCPUFan_Click;
            tableFans.Click += LabelCPUFan_Click;

            string fanTip = "Left-click: Toggle Fan RPM / %  |  Right-click: Trim Standby RAM";
            toolTip.SetToolTip(labelCPUFan, fanTip);
            toolTip.SetToolTip(labelGPUFan, fanTip);
            toolTip.SetToolTip(labelMidFan, fanTip);

            MouseEventHandler fanRightClick = (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    Task.Run(() =>
                    {
                        long freedMB = MemoryCleaner.TrimWorkingSet();
                        Program.toast.RunToast($"RAM Trimmed: Freed ~{freedMB} MB");
                    });
                }
            };
            labelCPUFan.MouseDown += fanRightClick;
            labelGPUFan.MouseDown += fanRightClick;
            labelMidFan.MouseDown += fanRightClick;
            labelXGMFan.MouseDown += fanRightClick;
            tableFans.MouseDown += fanRightClick;

            comboMatrix.DropDownStyle = ComboBoxStyle.DropDownList;
            comboMatrixRunning.DropDownStyle = ComboBoxStyle.DropDownList;

            comboMatrix.DropDownClosed += ComboMatrix_SelectedValueChanged;
            comboMatrixRunning.DropDownClosed += ComboMatrixRunning_SelectedValueChanged;

            buttonMatrix.Click += ButtonMatrix_Click;

            checkStartup.Checked = Startup.IsScheduled();
            checkStartup.CheckedChanged += CheckStartup_CheckedChanged;

            labelVersion.Click += LabelVersion_Click;
            labelVersion.ForeColor = Color.FromArgb(128, Color.Gray);

            toolTip.SetToolTip(buttonOptimized, Properties.Strings.OptimizedGPUTooltip);
            toolTip.SetToolTip(buttonEco, Properties.Strings.EcoGPUTooltip);
            toolTip.SetToolTip(buttonStandard, Properties.Strings.StandardGPUTooltip);
            toolTip.SetToolTip(buttonUltimate, Properties.Strings.UltimateGPUTooltip);
            toolTip.SetToolTip(buttonScreenAuto, Properties.Strings.AutoRefreshTooltip.Replace("60", ScreenControl.MIN_RATE.ToString()));
            toolTip.SetToolTip(button60Hz, Properties.Strings.MinRefreshTooltip.Replace("60", ScreenControl.MIN_RATE.ToString()));
            toolTip.SetToolTip(button120Hz, Properties.Strings.MaxRefreshTooltip);

            buttonOptimized.MouseMove += ButtonOptimized_MouseHover;
            buttonOptimized.MouseLeave += ButtonGPU_MouseLeave;

            buttonEco.MouseMove += ButtonEco_MouseHover;
            buttonEco.MouseLeave += ButtonGPU_MouseLeave;

            buttonStandard.MouseMove += ButtonStandard_MouseHover;
            buttonStandard.MouseLeave += ButtonGPU_MouseLeave;

            buttonUltimate.MouseMove += ButtonUltimate_MouseHover;
            buttonUltimate.MouseLeave += ButtonGPU_MouseLeave;

            tableGPU.MouseMove += ButtonXGM_MouseMove;
            tableGPU.MouseLeave += ButtonGPU_MouseLeave;

            buttonXGM.Click += ButtonXGM_Click;

            buttonScreenAuto.MouseMove += ButtonScreenAuto_MouseHover;
            buttonScreenAuto.MouseLeave += ButtonScreen_MouseLeave;

            button60Hz.MouseMove += Button60Hz_MouseHover;
            button60Hz.MouseLeave += ButtonScreen_MouseLeave;

            button120Hz.MouseMove += Button120Hz_MouseHover;
            button120Hz.MouseLeave += ButtonScreen_MouseLeave;

            buttonFHD.MouseMove += ButtonFHD_MouseHover;
            buttonFHD.MouseLeave += ButtonScreen_MouseLeave;

            buttonUpdates.Click += ButtonUpdates_Click;

            sliderBattery.MouseUp += SliderBattery_MouseUp;
            sliderBattery.KeyUp += SliderBattery_KeyUp;
            sliderBattery.ValueChanged += SliderBattery_ValueChanged;
            batteryTimer.Tick += (_, _) => { batteryTimer.Stop(); BatteryControl.SetBatteryChargeLimit(sliderBattery.Value); };
            if (AppConfig.IsChargeLimit6080()) sliderBattery.supportedValues = new() { 60, 65, 70, 75, 80, 100 };

            sensorTimer = new System.Timers.Timer(AppConfig.Get("sensor_timer", 1000));
            sensorTimer.Elapsed += OnTimedEvent;
            sensorTimer.Enabled = sensorsAlways || FlowFeaturesHelper.NeedsBackgroundSensorPolling();

            labelCharge.MouseEnter += PanelBattery_MouseEnter;
            labelCharge.MouseLeave += PanelBattery_MouseLeave;
            labelBattery.Click += LabelBattery_Click;

            buttonPeripheral1.Click += ButtonPeripheral_Click;
            buttonPeripheral2.Click += ButtonPeripheral_Click;
            buttonPeripheral3.Click += ButtonPeripheral_Click;

            buttonPeripheral1.MouseEnter += ButtonPeripheral_MouseEnter;
            buttonPeripheral2.MouseEnter += ButtonPeripheral_MouseEnter;
            buttonPeripheral3.MouseEnter += ButtonPeripheral_MouseEnter;

            buttonBatteryFull.MouseEnter += ButtonBatteryFull_MouseEnter;
            buttonBatteryFull.MouseLeave += ButtonBatteryFull_MouseLeave;
            buttonBatteryFull.Click += ButtonBatteryFull_Click;

            buttonControllerMode.Click += ButtonControllerMode_Click;
            buttonBacklight.Click += ButtonBacklight_Click;

            int initialBrightness = ScreenBrightness.Get();
            if (initialBrightness >= 0 && initialBrightness <= 100)
            {
                isProgrammaticBrightnessChange = true;
                trackScreenBrightness.Value = initialBrightness;
                labelScreenBrightness.Text = $"{Properties.Strings.Brightness}: {initialBrightness}%";
                isProgrammaticBrightnessChange = false;
                AppConfig.Set("screen_brightness", initialBrightness);
            }
            else
            {
                int savedBrightness = AppConfig.Get("screen_brightness", -1);
                if (savedBrightness >= 0)
                {
                    isProgrammaticBrightnessChange = true;
                    trackScreenBrightness.Value = savedBrightness;
                    labelScreenBrightness.Text = $"{Properties.Strings.Brightness}: {savedBrightness}%";
                    isProgrammaticBrightnessChange = false;
                }
            }

            int initialKb = InputDispatcher.GetBacklight();
            trackKeyboardBrightness.Value = Math.Clamp(initialKb, 0, 3);
            UpdateKeyboardBrightnessLabel(initialKb);

            
            trackScreenBrightness.ValueChanged += TrackScreenBrightness_ValueChanged;
            trackKeyboardBrightness.ValueChanged += TrackKeyboardBrightness_ValueChanged;

            buttonFPS.Click += ButtonFPS_Click;
            buttonOverlay.Click += ButtonOverlay_Click;
            buttonOverlay.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right) ToggleOverlay(); };
            buttonOverlay.Text = Properties.Strings.Overlay;
            VisualiseOverlay();

            buttonAutoTDP.Click += ButtonAutoTDP_Click;
            buttonAutoTDP.BorderColor = colorTurbo;

            Text = "G-Helper " + (ProcessHelper.IsUserAdministrator() ? "—" : "-") + " " + AppConfig.GetModelShort();
            TopMost = AppConfig.Is("topmost");

            //This will auto position the window again when it resizes. Might mess with position if people drag the window somewhere else.
            this.Resize += SettingsForm_Resize;

            VisualiseFnLock();
            buttonFnLock.Click += ButtonFnLock_Click;

            toolTip.SetToolTip(buttonMicMute, "Left-click: Toggle Microphone Mute (+ ASUS Mic LED)  |  Right-click: Cycle Audio Output Device (Speakers / Headphones)");
            buttonMicMute.Click += ButtonMicMute_Click;
            buttonMicMute.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    Task.Run(() =>
                    {
                        string? nextOut = Audio.CycleAudioOutput();
                        if (nextOut != null)
                        {
                            Program.toast.RunToast("Audio: " + nextOut, ToastIcon.Microphone);
                            if (IsHandleCreated) BeginInvoke(VisualiseMicAndPowerSaver);
                        }
                    });
                }
            };

            toolTip.SetToolTip(buttonPowerSaver, "Left-click: Toggle Windows Power Saver & Energy Saver  |  Right-click: Cycle Keep Awake / Caffeine Timer (30m → 1h → 2h → ∞ → Off)");
            buttonPowerSaver.Click += ButtonPowerSaver_Click;
            buttonPowerSaver.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    string msg = PowerNative.CycleKeepAwake();
                    Program.toast.RunToast(msg, ToastIcon.Battery);
                    VisualiseMicAndPowerSaver();
                    SetContextMenu();
                }
            };
            VisualiseMicAndPowerSaver();

            labelVisual.Click += LabelVisual_Click;
            labelCharge.Click += LabelCharge_Click;

            donateControl = new DonateControl(this, buttonDonate);
            donateControl.Init();

            labelBacklight.ForeColor = colorStandard;
            labelBacklight.Click += LabelBacklight_Click;

            _mainSparkline = new MainSparklinePanel
            {
                Visible = AppConfig.Is("show_main_sparkline")
            };
            toolTip.SetToolTip(_mainSparkline, "Left-click: Cycle CPU/GPU Temps → Power Draw → Session Battery Estimator  |  Right-click: Hide Sparkline");
            panelPerformance.Controls.Add(_mainSparkline);
            panelPerformance.Controls.SetChildIndex(_mainSparkline, 0);

            panelPerformance.Focus();
            InitVisual();
        }

        private void ButtonArmoury_Click(object? sender, EventArgs e)
        {
            var dialogResult = ShowMessage("Armoury Crate is active, download official uninstaller app?", "Armoury Crate", MessageBoxButtons.YesNo);
            if (dialogResult == DialogResult.Yes) AsusService.RunArmouryUninstaller();
        }


        private void ButtonAmdOled_Click(object? sender, EventArgs e)
        {
            AmdDisplay.RunAdrenaline();
            activateCheck = true;
        }

        private void LabelBattery_Click(object? sender, EventArgs e)
        {
            HardwareControl.chargeWatt = !HardwareControl.chargeWatt;
            RefreshSensors(true);
        }

        private void ButtonEnergySaver_Click(object? sender, EventArgs e)
        {
            PowerNative.SetEnergySaver(false);
        }

        private void LabelBacklight_Click(object? sender, EventArgs e)
        {
            if (AppConfig.IsDynamicLighting() && DynamicLightingHelper.IsEnabled())
            {
                DynamicLightingHelper.SetRegStatus(0);
                SetAura();
                Program.toast?.RunToast("Windows Dynamic Lighting Disabled", ToastIcon.BacklightUp);
            }
        }

        private void ButtonFHD_Click(object? sender, EventArgs e)
        {
            ScreenControl.ToogleFHD();
        }

        private void ButtonHDRControl_Click(object? sender, EventArgs e)
        {
            ScreenControl.ToogleHDRControl();
        }

        private void SliderBattery_ValueChanged(object? sender, EventArgs e)
        {
            VisualiseBatteryTitle(sliderBattery.Value);
        }

        private void SliderBattery_KeyUp(object? sender, KeyEventArgs e)
        {
            batteryTimer.Stop();
            batteryTimer.Start();
        }

        private void SliderBattery_MouseUp(object? sender, MouseEventArgs e)
        {
            batteryTimer.Stop();
            batteryTimer.Start();
        }

        private void ButtonAutoTDP_Click(object? sender, EventArgs e)
        {
            allyControl.ToggleAutoTDP();
        }

        private void LabelCharge_Click(object? sender, EventArgs e)
        {
            BatteryControl.BatteryReport();
        }

        private void LabelVisual_Click(object? sender, EventArgs e)
        {
            labelVisual.Visible = false;
            tableVisual.Visible = true;
            VisualControl.forceVisual = true;
        }

        public void InitVisual()
        {

            if (AppConfig.Is("hide_visual")) return;

            if (AppConfig.IsOLED())
            {
                panelGamma.Visible = true;
                panelGammaTitle.Visible = true;
                sliderGamma.Visible = true;
                labelGammaTitle.Text = Properties.Strings.FlickerFreeDimming + " / " + Properties.Strings.VisualMode;

                VisualiseBrightness();

                sliderGamma.ValueChanged -= SliderGamma_ValueChanged;
                sliderGamma.ValueChanged += SliderGamma_ValueChanged;
                sliderGamma.MouseUp -= SliderGamma_ValueChanged;
                sliderGamma.MouseUp += SliderGamma_ValueChanged;

            }
            else
            {
                panelGammaTitle.Visible = false;
                labelGammaTitle.Text = Properties.Strings.VisualMode;
            }

            var gamuts = VisualControl.GetGamutModes();

            // Color profiles exist
            if (gamuts.Count > 0)
            {
                tableVisual.ColumnCount = 3;
                buttonInstallColor.Visible = false;
            }
            else
            {
                // If it's possible to retrieve color profiles
                if (ColorProfileHelper.ProfileExists())
                {
                    tableVisual.ColumnCount = 2;

                    buttonInstallColor.Text = Properties.Strings.DownloadColorProfiles;
                    buttonInstallColor.Visible = true;
                    buttonInstallColor.Click -= ButtonInstallColorProfile_Click;
                    buttonInstallColor.Click += ButtonInstallColorProfile_Click;

                    panelGamma.Visible = true;
                    tableVisual.Visible = true;
                }

                return;
            }

            panelGamma.Visible = true;
            tableVisual.Visible = true;

            var visualValue = (SplendidCommand)AppConfig.Get("visual", (int)VisualControl.GetDefaultVisualMode());
            var colorTempValue = AppConfig.Get("color_temp", VisualControl.DefaultColorTemp);

            comboVisual.DropDownStyle = ComboBoxStyle.DropDownList;
            comboVisual.DataSource = new BindingSource(VisualControl.GetVisualModes(), null);
            comboVisual.DisplayMember = "Value";
            comboVisual.ValueMember = "Key";
            comboVisual.SelectedValue = visualValue;

            comboColorTemp.DropDownStyle = ComboBoxStyle.DropDownList;
            comboColorTemp.DataSource = new BindingSource(VisualControl.GetTemperatures(), null);
            comboColorTemp.DisplayMember = "Value";
            comboColorTemp.ValueMember = "Key";
            comboColorTemp.SelectedValue = colorTempValue;

            VisualControl.SetVisual(visualValue, colorTempValue, true);

            comboVisual.SelectionChangeCommitted -= ComboVisual_SelectedValueChanged;
            comboVisual.SelectionChangeCommitted += ComboVisual_SelectedValueChanged;
            comboVisual.Visible = true;
            VisualiseDisabled();

            comboColorTemp.SelectionChangeCommitted -= ComboVisual_SelectedValueChanged;
            comboColorTemp.SelectionChangeCommitted += ComboVisual_SelectedValueChanged;
            comboColorTemp.Visible = true;

            if (gamuts.Count <= 1) return;

            comboGamut.DropDownStyle = ComboBoxStyle.DropDownList;
            comboGamut.DataSource = new BindingSource(gamuts, null);
            comboGamut.DisplayMember = "Value";
            comboGamut.ValueMember = "Key";
            comboGamut.SelectedValue = (SplendidGamut)AppConfig.Get("gamut", (int)VisualControl.GetDefaultGamut());

            comboGamut.SelectionChangeCommitted -= ComboGamut_SelectedValueChanged;
            comboGamut.SelectionChangeCommitted += ComboGamut_SelectedValueChanged;
            comboGamut.Visible = true;

        }

        public void CycleVisualMode(int delta)
        {

            if (comboVisual.Items.Count < 1) return;

            if (delta > 0)
            {
                if (comboVisual.SelectedIndex < comboVisual.Items.Count - 1)
                    comboVisual.SelectedIndex += 1;
                else
                    comboVisual.SelectedIndex = 0;
            }
            else
            {
                if (comboVisual.SelectedIndex > 0)
                    comboVisual.SelectedIndex -= 1;
                else
                    comboVisual.SelectedIndex = comboVisual.Items.Count - 1;
            }

            ComboVisual_SelectedValueChanged(comboVisual, EventArgs.Empty);
            Program.toast.RunToast(comboVisual.GetItemText(comboVisual.SelectedItem), ToastIcon.BrightnessUp);
        }

        private async void ButtonInstallColorProfile_Click(object? sender, EventArgs e)
        {
            try
            {
                await ColorProfileHelper.InstallProfile();
                InitVisual();
            }
            catch (Exception ex)
            {
                Logger.WriteLine("InstallColorProfile: " + ex.Message);
            }
        }

        private void ComboGamut_SelectedValueChanged(object? sender, EventArgs e)
        {
            if (comboGamut.SelectedValue is SplendidGamut gamut)
                VisualControl.SetGamut((int)gamut);
            else if (comboGamut.SelectedValue is int gamutInt)
                VisualControl.SetGamut(gamutInt);
        }

        private void ComboVisual_SelectedValueChanged(object? sender, EventArgs e)
        {
            if (comboVisual.SelectedValue is not SplendidCommand cmd || comboColorTemp.SelectedValue is not int temp) return;
            VisualControl.SetVisual(cmd, temp);
            VisualiseDisabled();
        }

        public void VisualiseBrightness()
        {
            if (InvokeRequired) { Invoke(VisualiseBrightness); return; }
            sliderGammaIgnore = true;
            sliderGamma.Value = VisualControl.GetBrightness();
            labelGamma.Text = sliderGamma.Value + "%";
            sliderGammaIgnore = false;
        }

        public void VisualiseAmdOled(bool status = false)
        {
            if (InvokeRequired) { Invoke(() => VisualiseAmdOled(status)); return; }
            buttonAmdOled.Visible = status;
        }

        public void VisualiseArmoury(bool status = false)
        {
            if (InvokeRequired) { Invoke(() => VisualiseArmoury(status)); return; }
            buttonArmoury.Visible = status;
        }

        public void VisualiseDisabled()
        {
            comboGamut.Enabled = comboColorTemp.Enabled = (SplendidCommand)AppConfig.Get("visual") != SplendidCommand.Disabled;
        }

        public void VisualiseGamut()
        {
            if (InvokeRequired) { Invoke(VisualiseGamut); return; }
            if (comboGamut.Items.Count > 0) comboGamut.SelectedIndex = 0;
        }

        private void SliderGamma_ValueChanged(object? sender, EventArgs e)
        {
            if (sliderGammaIgnore) return;
            VisualControl.SetBrightness(sliderGamma.Value);
        }

        private void ButtonOverlay_Click(object? sender, EventArgs e)
        {
            if (overlayForm == null || overlayForm.Text == "")
            {
                overlayForm = new OverlayConfig();
                AddOwnedForm(overlayForm);
            }

            if (overlayForm.Visible)
                overlayForm.Close();
            else
                overlayForm.Show();
        }

        private void ButtonHandheld_Click(object? sender, EventArgs e)
        {
            if (handheldForm == null || handheldForm.Text == "")
            {
                handheldForm = new Handheld();
                AddOwnedForm(handheldForm);
            }

            if (handheldForm.Visible)
            {
                handheldForm.Close();
            }
            else
            {
                //handheldForm.FormPosition();
                handheldForm.Show();
            }
        }

        private void ButtonFPS_Click(object? sender, EventArgs e)
        {
            allyControl.ToggleFPSLimit();
        }

        private void ButtonBacklight_Click(object? sender, EventArgs e)
        {
            allyControl.ToggleBacklight();
        }

        private void ButtonControllerMode_Click(object? sender, EventArgs e)
        {
            allyControl.ToggleMode();
        }

        public void VisualiseAlly(bool visible = false)
        {
            if (!visible) return;
            if (InvokeRequired) { Invoke(() => VisualiseAlly(visible)); return; }

            panelAlly.Visible = true;
            panelKeyboardTitle.Visible = false;
            panelKeyboard.Padding = new Padding(panelKeyboard.Padding.Left, 0, panelKeyboard.Padding.Right, panelKeyboard.Padding.Bottom);

            tableAMD.Visible = true;
        }

        public void VisualiseController(ControllerMode mode)
        {
            switch (mode)
            {
                case ControllerMode.Gamepad:
                    buttonControllerMode.Text = "Gamepad";
                    break;
                case ControllerMode.Mouse:
                    buttonControllerMode.Text = "Mouse";
                    break;
                case ControllerMode.Skip:
                    buttonControllerMode.Text = "Skip";
                    break;
                default:
                    buttonControllerMode.Text = "Auto";
                    break;
            }
        }

        public void VisualiseBacklight(int backlight)
        {
            if (InvokeRequired) { Invoke(() => VisualiseBacklight(backlight)); return; }
            buttonBacklight.Text = Math.Round((double)backlight * 33.33).ToString() + "%";
            trackKeyboardBrightness.ValueChanged -= TrackKeyboardBrightness_ValueChanged;
            trackKeyboardBrightness.Value = Math.Clamp(backlight, 0, 3);
            trackKeyboardBrightness.ValueChanged += TrackKeyboardBrightness_ValueChanged;
            UpdateKeyboardBrightnessLabel(backlight);
        }

        private void UpdateKeyboardBrightnessLabel(int val)
        {
            string[] backlightNames = [Properties.Strings.BacklightOff, Properties.Strings.BacklightLow, Properties.Strings.BacklightMid, Properties.Strings.BacklightMax];
            string name = (val >= 0 && val < backlightNames.Length) ? backlightNames[val] : val.ToString();
            bool onBat = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online;
            int timeout = onBat ? AppConfig.Get("keyboard_timeout", 60) : AppConfig.Get("keyboard_ac_timeout", 0);
            string timeoutStr = timeout > 0 ? $" ({timeout}s)" : "";
            labelKeyboardBrightness.Text = $"Backlight: {name}{timeoutStr}";
        }

        private void TrackKeyboardBrightness_ValueChanged(object? sender, EventArgs e)
        {
            if (!isProgrammaticBrightnessChange && AppConfig.Get("auto_keyboard_brightness") == 1)
            {
                AppConfig.Set("auto_keyboard_brightness", 0);
                if (buttonAutoKeyboard != null)
                {
                    buttonAutoKeyboard.Activated = false;
                    buttonAutoKeyboard.Invalidate();
                }
                trackKeyboardBrightness.accentColor = colorStandard;
                trackKeyboardBrightness.Invalidate();
            }

            int val = Math.Clamp(trackKeyboardBrightness.Value, 0, 3);
            bool onBattery = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online;
            if (onBattery)
                AppConfig.Set("keyboard_brightness_ac", val);
            else
                AppConfig.Set("keyboard_brightness", val);

            InputDispatcher.backlightActivity = true;
            UpdateKeyboardBrightnessLabel(val);
            buttonBacklight.Text = Math.Round((double)val * 33.33).ToString() + "%";
            if (extraForm != null && extraForm.Text != "") extraForm.VisualiseBacklight(val);
            Task.Run(() => Aura.ApplyBrightness(val, "Slider"));
        }

        public void UpdateBrightnessSlider(int brightness)
        {
            if (InvokeRequired) { Invoke(() => UpdateBrightnessSlider(brightness)); return; }
            if (brightness < 0 || brightness > 100) return;
            try
            {
                isProgrammaticBrightnessChange = true;
                trackScreenBrightness.Value = brightness;
                labelScreenBrightness.Text = $"{Properties.Strings.Brightness}: {brightness}%";
            }
            catch (Exception ex)
            {
                Logger.WriteLine("UpdateBrightnessSlider error: " + ex.Message);
            }
            finally
            {
                isProgrammaticBrightnessChange = false;
            }
        }

        private void DisengageAutoScreenIfManual()
        {
            if (!isProgrammaticBrightnessChange && AppConfig.Get("auto_screen_brightness") == 1)
            {
                AppConfig.Set("auto_screen_brightness", 0);
                if (buttonAutoScreen != null)
                {
                    buttonAutoScreen.Activated = false;
                    buttonAutoScreen.Invalidate();
                }
                trackScreenBrightness.accentColor = colorStandard;
                trackScreenBrightness.Invalidate();
            }
        }

        private void TrackScreenBrightness_Scroll(object? sender, EventArgs e)
        {
            DisengageAutoScreenIfManual();
            int val = trackScreenBrightness.Value;
            labelScreenBrightness.Text = $"{Properties.Strings.Brightness}: {val}%";
            ScreenBrightness.SetAsync(val);
        }

        private void TrackScreenBrightness_ValueChanged(object? sender, EventArgs e)
        {
            if (isProgrammaticBrightnessChange) return;
            DisengageAutoScreenIfManual();
            int val = trackScreenBrightness.Value;
            labelScreenBrightness.Text = $"{Properties.Strings.Brightness}: {val}%";
            ScreenBrightness.SetAsync(val);
            if (AppConfig.Is("sync_ext_brightness") && _panelExtBrightness != null && _panelExtBrightness.Visible)
            {
                _isProgrammaticExtBrightness = true;
                if (_trackExtBrightness != null) _trackExtBrightness.Value = val;
                if (_labelExtBrightness != null) _labelExtBrightness.Text = $"External: {val}%";
                _isProgrammaticExtBrightness = false;
                ExternalDisplayBrightness.SetAsync(val);
            }
        }

        public void VisualiseFPSLimit(int limit)
        {
            if (InvokeRequired) { Invoke(() => VisualiseFPSLimit(limit)); return; }
            buttonFPS.Text = "FPS Limit " + ((limit > 0 && limit <= 120) ? limit : "OFF");
        }

        public void VisualiseAutoTDP(bool status)
        {
            Logger.WriteLine($"Auto TDP: {status}");
            buttonAutoTDP.Activated = status;
        }

        private void SettingsForm_Focused(object? sender, EventArgs e)
        {
            if (activateCheck)
            {
                buttonAmdOled.Visible = AmdDisplay.IsOledPowerOptimization();
                activateCheck = false;
            }
        }
        private void SettingsForm_LostFocus(object? sender, EventArgs e)
        {
            lastLostFocus = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        }

        private void ButtonBatteryFull_Click(object? sender, EventArgs e)
        {
            BatteryControl.ToggleBatteryLimitFull();
        }

        private void ButtonBatteryFull_MouseLeave(object? sender, EventArgs e)
        {
            batteryFullMouseOver = false;
            RefreshSensors(true);
        }

        private void ButtonBatteryFull_MouseEnter(object? sender, EventArgs e)
        {
            batteryFullMouseOver = true;
            labelCharge.Text = Properties.Strings.BatteryLimitFull;
        }

        private void SettingsForm_Resize(object? sender, EventArgs e)
        {
            if (WindowState != FormWindowState.Normal)
            {
                WindowState = FormWindowState.Normal;
                return;
            }

            var screen = Screen.FromControl(this);
            Left = screen.WorkingArea.Right - 10 - Width;
            Top = screen.WorkingArea.Top - screen.Bounds.Top > screen.Bounds.Bottom - screen.WorkingArea.Bottom ? screen.WorkingArea.Top + 10 : screen.WorkingArea.Bottom - 10 - Height;
        }

        private void PanelBattery_MouseEnter(object? sender, EventArgs e)
        {
            batteryMouseOver = true;
            ShowBatteryWear();
        }

        private void PanelBattery_MouseLeave(object? sender, EventArgs e)
        {
            batteryMouseOver = false;
            RefreshSensors(true);
        }

        private async void ShowBatteryWear()
        {
            //Refresh again only after 15 Minutes since the last refresh
            if (lastBatteryRefresh == 0 || Math.Abs(DateTimeOffset.Now.ToUnixTimeMilliseconds() - lastBatteryRefresh) > 15 * 60_000)
            {
                lastBatteryRefresh = DateTimeOffset.Now.ToUnixTimeMilliseconds();
                try { await Task.Run(HardwareControl.RefreshBatteryHealth); }
                catch (Exception ex) { Logger.WriteLine("ShowBatteryWear: " + ex.Message); }
            }

            if (batteryMouseOver && HardwareControl.batteryHealth != -1)
            {
                labelCharge.Text = !string.IsNullOrEmpty(HardwareControl.batteryHealthStr)
                    ? HardwareControl.batteryHealthStr
                    : (Properties.Strings.BatteryHealth + ": " + Math.Round(HardwareControl.batteryHealth, 1) + "%");
            }
        }

        private void SettingsForm_VisibleChanged(object? sender, EventArgs e)
        {
            if (this.Visible)
            {
                sensorTimer.Interval = AppConfig.Get("sensor_timer_active", 500);
                sensorTimer.Enabled = true;
            }
            else
            {
                _lastHiddenAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();
                // When hidden, use longer interval to reduce CPU usage
                // Start at 2s, gradually increase up to 8s the longer the window stays hidden
                int backgroundInterval = AppConfig.Get("sensor_timer", 2000);
                sensorTimer.Interval = backgroundInterval;
                sensorTimer.Enabled = sensorsAlways || FlowFeaturesHelper.NeedsBackgroundSensorPolling();
            }

            if (this.Visible)
            {
                Task.Run(() =>
                {
                    int liveBrightness = ScreenBrightness.Get();
                    if (liveBrightness >= 0) UpdateBrightnessSlider(liveBrightness);
                    if (lastBatteryRefresh == 0 || Math.Abs(DateTimeOffset.Now.ToUnixTimeMilliseconds() - lastBatteryRefresh) > 15 * 60_000)
                    {
                        lastBatteryRefresh = DateTimeOffset.Now.ToUnixTimeMilliseconds();
                        HardwareControl.RefreshBatteryHealth();
                    }
                });
                RefreshExternalDisplayVisibility();
                VisualiseScreenSwitches(ScreenCCD.GetHDRStatus());
                VisualiseBatteryOptions();
                Task.Run((Action)RefreshPeripheralsBattery);
                updateControl.CheckForUpdates();
                RefreshSensors(true);
            }
        }

        private void RefreshPeripheralsBattery()
        {
            PeripheralsProvider.RefreshBatteryForAllDevices(true);
        }

        private void ButtonUpdates_Click(object? sender, EventArgs e)
        {
            if (updatesForm == null || updatesForm.Text == "")
            {
                updatesForm = new Updates();
                AddOwnedForm(updatesForm);
            }

            if (updatesForm.Visible)
            {
                updatesForm.Close();
            }
            else
            {
                updatesForm.Show();
            }
        }

        public void VisualiseMatrixPicture(string image)
        {
            if (matrixForm == null || matrixForm.Text == "") return;
            matrixForm.VisualiseMatrix(image);
        }

        protected override void WndProc(ref Message m)
        {

            if (m.Msg == NativeMethods.WM_POWERBROADCAST && m.WParam == (IntPtr)NativeMethods.PBT_APMSUSPEND)
            {
                Logger.WriteLine("System Suspend");
                GPUModeControl.suspended = true;
                Program.modeControl.SleepReset();
                m.Result = (IntPtr)1;
            }

            if (m.Msg == NativeMethods.WM_POWERBROADCAST && m.WParam == (IntPtr)NativeMethods.PBT_APMRESUMEAUTOMATIC)
            {
                Logger.WriteLine("System Resume");
                GPUModeControl.suspended = false;
                BatteryControl.AutoBattery();
                m.Result = (IntPtr)1;
            }

            if (m.Msg == NativeMethods.WM_POWERBROADCAST && m.WParam == (IntPtr)NativeMethods.PBT_POWERSETTINGCHANGE)
            {
                var settings = (NativeMethods.POWERBROADCAST_SETTING)m.GetLParam(typeof(NativeMethods.POWERBROADCAST_SETTING));
                if (settings.PowerSetting == NativeMethods.PowerSettingGuid.LIDSWITCH_STATE_CHANGE)
                {
                    switch (settings.Data)
                    {
                        case 0:
                            Logger.WriteLine("Lid Closed");
                            BatteryControl.AutoBattery();
                            InputDispatcher.lidClose = AniMatrixControl.lidClose = true;
                            Aura.ApplyBrightness(0, "Lid");
                            matrixControl.SetLidMode();
                            break;
                        case 1:
                            Logger.WriteLine("Lid Open");
                            InputDispatcher.InitFNLock();
                            InputDispatcher.lidClose = AniMatrixControl.lidClose = false;
                            Aura.ApplyBrightness(InputDispatcher.GetBacklight(), "Lid");
                            Aura.ApplyRearBrightness();
                            Task.Run(InputDispatcher.AutoKeyboard);
                            matrixControl.SetLidMode();
                            Task.Run(() => PollLightSensor(force: true));
                            break;
                    }

                }
                else if (settings.PowerSetting == NativeMethods.PowerSettingGuid.EnergySaverStatus)
                {
                    Logger.WriteLine("Battery Saver: " + settings.Data);
                    buttonEnergySaver.Visible = settings.Data != 0;
                }
                else
                {
                    switch (settings.Data)
                    {
                        case 0:
                            Logger.WriteLine("Monitor Power Off");
                            _displayOff = true;
                            Aura.SleepBrightness();
                            XGM.NotifyShutdown();
                            Program.hardwareOverlay?.SuspendForDisplayOff();
                            break;
                        case 1:
                            Logger.WriteLine("Monitor Power On");
                            _displayOff = false;
                            GPUModeControl.suspended = false;
                            Thread.Sleep(1000);
                            if (!Program.SetAutoModes(wakeup: true)) BatteryControl.AutoBattery();
                            Task.Delay(2000).ContinueWith(_ => InputDispatcher.InitFNLock());
                            Program.hardwareOverlay?.ResumeForDisplayOn();
                            Task.Run(() => PollLightSensor(force: true));
                            break;
                        case 2:
                            Logger.WriteLine("Monitor Dimmed");
                            break;
                    }
                }
                m.Result = (IntPtr)1;
            }

            if (m.Msg == NativeMethods.WM_DEVICECHANGE)
            {
                int eventType = m.WParam.ToInt32();
                if (eventType == NativeMethods.DBT_DEVICEARRIVAL || eventType == NativeMethods.DBT_DEVICEREMOVECOMPLETE)
                {
                    DebounceDeviceCheck();
                }
            }

            if (m.Msg == Program.WM_TASKBARCREATED)
            {
                Logger.WriteLine("Taskbar created, re-creating tray icon");
                if (Program.trayIcon is not null) Program.trayIcon.Visible = true;
            }

            try
            {
                base.WndProc(ref m);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.ToString());
            }
        }

        private System.Timers.Timer? xgmDebounceTimer;
        private bool wasXgmConnected = false;

        public void DebounceDeviceCheck()
        {
            if (xgmDebounceTimer is null)
            {
                wasXgmConnected = Program.acpi.IsXGConnected() || XGM.IsConnected();
                xgmDebounceTimer = new System.Timers.Timer(1000) { AutoReset = false };
                xgmDebounceTimer.Elapsed += (s, e) =>
                {
                    BeginInvoke(() =>
                    {
                        XGM.InvalidateCache();
                        RefreshExternalDisplayVisibility();
                        SetContextMenu();
                        VisualizeXGM();

                        bool isXgm = Program.acpi.IsXGConnected() || XGM.IsConnected();
                        if (isXgm && !wasXgmConnected)
                        {
                            Battery.BatteryControl.OnXgmConnected();
                        }
                        else if (!isXgm && wasXgmConnected)
                        {
                            Battery.BatteryControl.OnXgmDisconnected();
                        }
                        wasXgmConnected = isXgm;

                        if (XGM.IsConnected())
                        {
                            XGM.Init();
                            if (Program.acpi.IsXGConnected() && AppConfig.IsApplyFans())
                            {
                                Program.modeControl.AutoFans();
                            }
                        }
                        if (fansForm is not null && fansForm.Text != "") fansForm.InitFans();
                    });
                };
            }
            xgmDebounceTimer.Stop();
            xgmDebounceTimer.Start();
        }

        private bool _contextMenuOpeningWired = false;
        private ToolStripMenuItem? _menuSensorHeader;

        private string GetLiveSensorHeaderText()
        {
            var parts = new List<string>();
            if (HardwareControl.cpuTemp > 0) parts.Add($"CPU {Math.Round((decimal)HardwareControl.cpuTemp)}°C");
            if (HardwareControl.gpuTemp > 0) parts.Add($"GPU {Math.Round((decimal)HardwareControl.gpuTemp)}°C");
            float? xgmT = HardwareControl.GetXGMTemp();
            if (xgmT.HasValue && xgmT.Value > 0) parts.Add($"XGM {Math.Round(xgmT.Value)}°C");
            if (HardwareControl.batteryCapacity >= 0)
            {
                string bat = $"Bat {Math.Round(HardwareControl.batteryCapacity)}%";
                if (HardwareControl.batteryRate != 0)
                {
                    string sign = HardwareControl.batteryRate > 0 ? "+" : "";
                    bat += $" ({sign}{HardwareControl.batteryRate:0.0}W)";
                }
                parts.Add(bat);
            }
            return parts.Count > 0 ? "⚡ " + string.Join("  |  ", parts) : $"⚡ Mode: {Modes.GetCurrentName()}";
        }

        private bool _contextMenuRebuildPending = false;

        public void SetContextMenu()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                if (IsHandleCreated) BeginInvoke(SetContextMenu);
                return;
            }
            if (contextMenuStrip.Visible)
            {
                if (!_contextMenuRebuildPending && IsHandleCreated)
                {
                    _contextMenuRebuildPending = true;
                    BeginInvoke(delegate
                    {
                        _contextMenuRebuildPending = false;
                        SetContextMenu();
                    });
                }
                return;
            }

            var currentMode = Modes.GetCurrent();

            foreach (ToolStripItem item in contextMenuStrip.Items.Cast<ToolStripItem>().ToList())
            {
                item.Dispose();
            }
            contextMenuStrip.Items.Clear();
            contextMenuStrip.ShowCheckMargin = true;
            contextMenuStrip.ImageScalingSize = new Size(16, 16);
            contextMenuStrip.ShowImageMargin = false;
            Padding padding = new Padding(5, 5, 5, 5);

            if (!_contextMenuOpeningWired)
            {
                _contextMenuOpeningWired = true;
                contextMenuStrip.Opening += (s, e) =>
                {
                    if (_menuSensorHeader != null && !_menuSensorHeader.IsDisposed)
                    {
                        _menuSensorHeader.Text = GetLiveSensorHeaderText();
                    }
                };
            }

            _menuSensorHeader = new ToolStripMenuItem(GetLiveSensorHeaderText())
            {
                Margin = padding,
                ToolTipText = "Click to open Fans + Power tuning window"
            };
            _menuSensorHeader.Click += (s, e) => FansToggle(0);
            contextMenuStrip.Items.Add(_menuSensorHeader);
            contextMenuStrip.Items.Add("-");

            // --- Performance Modes (inline one-click access) ---
            foreach (var mode in Modes.GetDictonary())
            {
                var menuMode = new ToolStripMenuItem(mode.Value);
                menuMode.Tag = mode.Key;
                menuMode.Click += (sender, args) => { Program.modeControl.SetPerformanceMode(mode.Key); };
                menuMode.Margin = padding;
                menuMode.Checked = (mode.Key == currentMode);
                contextMenuStrip.Items.Add(menuMode);
            }

            if (isGpuSection)
            {
                var menuGpuSub = new ToolStripMenuItem(Properties.Strings.GPUMode) { Margin = padding };
                menuGpuSub.DropDown.BackColor = this.BackColor;
                menuGpuSub.DropDown.ForeColor = this.ForeColor;

                menuEco = new ToolStripMenuItem(Properties.Strings.EcoMode);
                menuEco.Click += ButtonEco_Click;
                menuEco.Margin = padding;
                menuEco.Checked = buttonEco.Activated;
                menuGpuSub.DropDownItems.Add(menuEco);

                menuStandard = new ToolStripMenuItem(Properties.Strings.StandardMode);
                menuStandard.Click += ButtonStandard_Click;
                menuStandard.Margin = padding;
                menuStandard.Checked = buttonStandard.Activated;
                menuGpuSub.DropDownItems.Add(menuStandard);

                menuUltimate = new ToolStripMenuItem(Properties.Strings.UltimateMode);
                menuUltimate.Click += ButtonUltimate_Click;
                menuUltimate.Margin = padding;
                menuUltimate.Checked = buttonUltimate.Activated;
                menuUltimate.Visible = isMuxGpu;
                menuGpuSub.DropDownItems.Add(menuUltimate);

                menuOptimized = new ToolStripMenuItem(Properties.Strings.Optimized);
                menuOptimized.Click += ButtonOptimized_Click;
                menuOptimized.Margin = padding;
                menuOptimized.Checked = buttonOptimized.Activated;
                menuGpuSub.DropDownItems.Add(menuOptimized);

                contextMenuStrip.Items.Add(menuGpuSub);
            }

            bool xgmConnected = Program.acpi.IsXGConnected() || XGM.IsConnected();
            if (xgmConnected || XGM.AlwaysShowFanCurve() || AppConfig.IsXGM())
            {
                string xgmMenuTitle = xgmConnected ? "ROG XG Mobile (Connected)" : "ROG XG Mobile";
                var menuXGM = new ToolStripMenuItem(xgmMenuTitle);
                menuXGM.Margin = padding;
                menuXGM.DropDown.BackColor = this.BackColor;
                menuXGM.DropDown.ForeColor = this.ForeColor;

                if (xgmConnected)
                {
                    float? xgmTemp = HardwareControl.GetXGMTemp();
                    string tempStr = xgmTemp.HasValue && xgmTemp.Value > 0 ? $"{Math.Round(xgmTemp.Value)}°C" : "N/A";
                    string hotStr = XGM.LastHotspotTemp.HasValue ? $" (Hotspot {XGM.LastHotspotTemp.Value}°C)" : "";
                    string rpmStr = !string.IsNullOrEmpty(HardwareControl.xgmFan) ? $"  •  {HardwareControl.xgmFan}" : "";
                    var itemXgmStatus = new ToolStripMenuItem($"Status: {tempStr}{hotStr}{rpmStr}")
                    {
                        Margin = padding,
                        Enabled = false
                    };
                    menuXGM.DropDownItems.Add(itemXgmStatus);
                    menuXGM.DropDownItems.Add("-");
                }

                var itemXgmIndep = new ToolStripMenuItem("Independent XGM Fan Curve")
                {
                    Margin = padding,
                    Checked = XGM.IsIndependentFanEnabled()
                };
                itemXgmIndep.Click += (s, e) =>
                {
                    bool next = !XGM.IsIndependentFanEnabled();
                    AppConfig.Set("xgm_independent_fan", next ? 1 : 0);
                    Program.modeControl?.AutoFans();
                    Program.toast?.RunToast(next ? "XGM Independent Fan Curve: On" : "XGM Independent Fan Curve: Linked to Apply Fans");
                    SetContextMenu();
                };
                menuXGM.DropDownItems.Add(itemXgmIndep);

                var itemXgmMidBoost = new ToolStripMenuItem("Boost Laptop Mid Fan to Match CPU when Docked")
                {
                    Margin = padding,
                    Checked = AppConfig.Get("xgm_mid_boost", AppConfig.Get("xgm_mid_fan_boost", 1)) == 1
                };
                itemXgmMidBoost.Click += (s, e) =>
                {
                    bool next = AppConfig.Get("xgm_mid_boost", AppConfig.Get("xgm_mid_fan_boost", 1)) != 1;
                    AppConfig.Set("xgm_mid_boost", next ? 1 : 0);
                    AppConfig.Set("xgm_mid_fan_boost", next ? 1 : 0);
                    Program.modeControl?.AutoFans();
                    Program.toast?.RunToast(next ? "XGM Docked Mid-Fan Boost: On" : "XGM Docked Mid-Fan Boost: Off");
                    SetContextMenu();
                };
                menuXGM.DropDownItems.Add(itemXgmMidBoost);

                var itemXgmShowChart = new ToolStripMenuItem("Always Show XGM Fan Chart (Even Unplugged)")
                {
                    Margin = padding,
                    Checked = XGM.AlwaysShowFanCurve()
                };
                itemXgmShowChart.Click += (s, e) =>
                {
                    bool next = !XGM.AlwaysShowFanCurve();
                    AppConfig.Set("show_xgm_fan", next ? 1 : 0);
                    if (fansForm != null && fansForm.Text != "") fansForm.InitFans();
                    SetContextMenu();
                };
                menuXGM.DropDownItems.Add(itemXgmShowChart);

                var menuXgmPresets = new ToolStripMenuItem("XGM Fan Curve Presets") { Margin = padding };
                menuXgmPresets.DropDown.BackColor = this.BackColor;
                menuXgmPresets.DropDown.ForeColor = this.ForeColor;

                var xgmPresets = new (string label, byte[] curve)[]
                {
                    ("Silent / Zero-RPM Idle (<55°C)", new byte[] { 20, 35, 45, 55, 62, 70, 78, 86, 0, 0, 0, 0, 12, 26, 45, 68 }),
                    ("Quiet Balanced",                 new byte[] { 20, 35, 48, 58, 66, 74, 82, 90, 0, 0, 6, 15, 28, 44, 62, 80 }),
                    ("Linear Standard",                new byte[] { 20, 30, 40, 50, 60, 70, 80, 90, 5, 15, 25, 38, 50, 65, 80, 95 }),
                    ("Aggressive Cooling",             new byte[] { 20, 30, 40, 50, 60, 68, 75, 82, 15, 25, 40, 55, 72, 85, 95, 100 }),
                    ("Max Cooling (Constant 95%)",     new byte[] { 20, 30, 40, 50, 60, 70, 80, 90, 95, 95, 95, 95, 95, 95, 100, 100 }),
                };

                foreach (var p in xgmPresets)
                {
                    string pLabel = p.label;
                    byte[] pCurve = p.curve;
                    var itemPreset = new ToolStripMenuItem(pLabel) { Margin = padding };
                    itemPreset.Click += (s, e) =>
                    {
                        AppConfig.SetFanConfig(AsusFan.XGM, pCurve);
                        AppConfig.Set("xgm_independent_fan", 1);
                        if (XGM.IsConnected()) XGM.SetFan(pCurve);
                        if (fansForm != null && fansForm.Text != "") fansForm.InitFans();
                        Program.toast?.RunToast($"XGM Fan Preset: {pLabel}");
                        SetContextMenu();
                    };
                    menuXgmPresets.DropDownItems.Add(itemPreset);
                }

                menuXgmPresets.DropDownItems.Add("-");
                var itemXgmResetFw = new ToolStripMenuItem("Reset to Firmware Default") { Margin = padding };
                itemXgmResetFw.Click += (s, e) =>
                {
                    AppConfig.SetFanConfig(AsusFan.XGM, new byte[0]);
                    if (XGM.IsConnected()) XGM.Reset();
                    if (fansForm != null && fansForm.Text != "") fansForm.InitFans();
                    Program.toast?.RunToast("XGM Fan Reset to Firmware Default");
                };
                menuXgmPresets.DropDownItems.Add(itemXgmResetFw);

                menuXGM.DropDownItems.Add(menuXgmPresets);

                var itemXgmOpenEditor = new ToolStripMenuItem("Open XGM Fan Curve Editor...") { Margin = padding };
                itemXgmOpenEditor.Click += (s, e) =>
                {
                    AppConfig.Set("show_xgm_fan", 1);
                    FansToggle(0);
                };
                menuXGM.DropDownItems.Add(itemXgmOpenEditor);

                menuXGM.DropDownItems.Add("-");

                var menuXgmLight = new ToolStripMenuItem("LED Light");
                menuXgmLight.Margin = padding;
                menuXgmLight.Checked = !(AppConfig.Get("xmg_light") == 0);
                menuXgmLight.Click += (sender, args) =>
                {
                    menuXgmLight.Checked = !menuXgmLight.Checked;
                    AppConfig.Set("xmg_light", menuXgmLight.Checked ? 1 : 0);
                    int val = menuXgmLight.Checked ? AppConfig.Get("xgm_brightness", 80) : 0;
                    if (val <= 0 && menuXgmLight.Checked) val = 80;
                    XGM.Light(val);
                };
                menuXGM.DropDownItems.Add(menuXgmLight);

                var menuXgmTest = new ToolStripMenuItem("Test Fan (8s)");
                menuXgmTest.Margin = padding;
                menuXgmTest.Enabled = xgmConnected;
                menuXgmTest.Click += async (sender, args) =>
                {
                    await XGM.TestFan(8);
                };
                menuXGM.DropDownItems.Add(menuXgmTest);

                if (xgmConnected)
                {
                    menuXGM.DropDownItems.Add("-");

                    var menuXgmDisconnect = new ToolStripMenuItem("Safe Disconnect");
                    menuXgmDisconnect.Margin = padding;
                    menuXgmDisconnect.Click += (sender, args) =>
                    {
                        gpuControl.ToggleXGM();
                    };
                    menuXGM.DropDownItems.Add(menuXgmDisconnect);
                }

                contextMenuStrip.Items.Add(menuXGM);
            }

            contextMenuStrip.Items.Add("-");

            // --- 1-Click Scenario Presets Submenu ---
            string scenarioLabel = !string.IsNullOrEmpty(FlowFeaturesHelper.ActiveScenarioName)
                ? $"Quick Scenarios ({FlowFeaturesHelper.ActiveScenarioName})"
                : "Quick Scenarios (1-Click Presets)";
            var menuScenarios = new ToolStripMenuItem(scenarioLabel) { Margin = padding };
            menuScenarios.DropDown.BackColor = this.BackColor;
            menuScenarios.DropDown.ForeColor = this.ForeColor;

            bool hasMiniled = ScreenControl.IsMiniledSupported();
            int maxHz = AppConfig.Get("max_frequency", 165);

            var scGaming = new ToolStripMenuItem(hasMiniled
                ? $"Gaming Unleashed (Turbo • {maxHz}Hz+OD • 512Z Mini-LED)"
                : $"Gaming Unleashed (Turbo • {maxHz}Hz+OD)")
            {
                Margin = padding,
                Checked = FlowFeaturesHelper.ActiveScenarioName == "Gaming Unleashed"
            };
            scGaming.Click += (s, e) => FlowFeaturesHelper.ApplyScenario(ScenarioPreset.Gaming);
            menuScenarios.DropDownItems.Add(scGaming);

            var scCreator = new ToolStripMenuItem(hasMiniled
                ? "HDR Creator Studio (Balanced • HDR • 512Z • DCI-P3)"
                : $"HDR Creator Studio (Balanced • HDR • {maxHz}Hz • DCI-P3)")
            {
                Margin = padding,
                Checked = FlowFeaturesHelper.ActiveScenarioName == "HDR Creator Studio"
            };
            scCreator.Click += (s, e) => FlowFeaturesHelper.ApplyScenario(ScenarioPreset.CreatorHDR);
            menuScenarios.DropDownItems.Add(scCreator);

            var scStudy = new ToolStripMenuItem(hasMiniled
                ? "Silent Study / Eco (Silent • 60Hz • 1Z Clarity)"
                : "Silent Study / Eco (Silent • 60Hz • Eco)")
            {
                Margin = padding,
                Checked = FlowFeaturesHelper.ActiveScenarioName == "Silent Study / Eco"
            };
            scStudy.Click += (s, e) => FlowFeaturesHelper.ApplyScenario(ScenarioPreset.SilentStudy);
            menuScenarios.DropDownItems.Add(scStudy);

            var scTablet = new ToolStripMenuItem(hasMiniled
                ? "Tablet / Stylus Note (Silent • Pen-Only • 1Z • Auto-Rotate)"
                : "Tablet / Stylus Note (Silent • Pen-Only • Auto-Rotate)")
            {
                Margin = padding,
                Checked = FlowFeaturesHelper.ActiveScenarioName == "Tablet / Stylus Note"
            };
            scTablet.Click += (s, e) => FlowFeaturesHelper.ApplyScenario(ScenarioPreset.TabletNote);
            menuScenarios.DropDownItems.Add(scTablet);

            if (FlowFeaturesHelper.HasScenarioUndo)
            {
                menuScenarios.DropDownItems.Add("-");
                var scUndo = new ToolStripMenuItem("Undo Last Scenario (Restore Previous Settings)") { Margin = padding };
                scUndo.Click += (s, e) => FlowFeaturesHelper.UndoScenario();
                menuScenarios.DropDownItems.Add(scUndo);
            }

            contextMenuStrip.Items.Add(menuScenarios);

            contextMenuStrip.Items.Add("-");

            // --- Grouped navigation submenus (added in display order; content blocks below fill them) ---
            int batHeaderLimit = BatteryControl.chargeFull ? 100 : AppConfig.Get("charge_limit", 85);
            var menuBatteryPower = new ToolStripMenuItem($"Battery && Power ({batHeaderLimit}%)") { Margin = padding };
            var menuDisplayTouch = new ToolStripMenuItem("Display && Touch") { Margin = padding };
            var menuLighting = new ToolStripMenuItem("Lighting && Colors") { Margin = padding };
            var menuAudioMic = new ToolStripMenuItem("Audio && Microphone") { Margin = padding };
            var menuHardware = new ToolStripMenuItem("Hardware && Memory") { Margin = padding };
            var menuAutomations = new ToolStripMenuItem("Smart Automations") { Margin = padding };
            var menuOverlaySub = new ToolStripMenuItem(AppConfig.IsOverlay() ? "HUD Overlay (On)" : "HUD Overlay (Off)") { Margin = padding };
            var menuAppearance = new ToolStripMenuItem("Appearance && Logs") { Margin = padding };
            foreach (var menuGroup in new ToolStripMenuItem[] { menuBatteryPower, menuDisplayTouch, menuLighting, menuAudioMic, menuHardware, menuAutomations, menuOverlaySub, menuAppearance })
            {
                menuGroup.DropDown.BackColor = this.BackColor;
                menuGroup.DropDown.ForeColor = this.ForeColor;
                contextMenuStrip.Items.Add(menuGroup);
            }

            // --- Power & Sleep items → Battery & Power group ---

            var menuSleepNow = new ToolStripMenuItem("Sleep Now") { Margin = padding };
            menuSleepNow.Click += (s, e) =>
            {
                Application.SetSuspendState(PowerState.Suspend, false, false);
            };
            menuBatteryPower.DropDownItems.Add(menuSleepNow);

            var menuHibernateNow = new ToolStripMenuItem("Hibernate Now") { Margin = padding };
            menuHibernateNow.Click += (s, e) =>
            {
                Application.SetSuspendState(PowerState.Hibernate, false, false);
            };
            menuBatteryPower.DropDownItems.Add(menuHibernateNow);

            menuBatteryPower.DropDownItems.Add("-");

            bool isWinPowerSaver = PowerNative.IsPowerSaverActive();
            var menuWinPowerSaver = new ToolStripMenuItem("Windows Power Saver Mode")
            {
                Margin = padding,
                Checked = isWinPowerSaver
            };
            menuWinPowerSaver.Click += (s, e) =>
            {
                Task.Run(() =>
                {
                    bool active = PowerNative.TogglePowerSaver();
                    Program.toast?.RunToast(active ? "Power Saver: On" : "Power Saver: Off", ToastIcon.Battery);
                    if (IsHandleCreated) BeginInvoke(() => { VisualiseMicAndPowerSaver(); SetContextMenu(); });
                });
            };
            menuBatteryPower.DropDownItems.Add(menuWinPowerSaver);

            string awakeSuffix = PowerNative.IsKeepAwake ? $" ({PowerNative.GetKeepAwakeShortLabel()})" : "";
            var menuKeepAwake = new ToolStripMenuItem("Keep Awake (Caffeine)" + awakeSuffix)
            {
                Margin = padding,
                Checked = PowerNative.IsKeepAwake
            };
            menuKeepAwake.DropDown.BackColor = this.BackColor;
            menuKeepAwake.DropDown.ForeColor = this.ForeColor;

            var awakePresets = new (int min, string label)[]
            {
                (0, "Off (Allow Normal Sleep)"),
                (30, "30 Minutes"),
                (60, "1 Hour"),
                (120, "2 Hours"),
                (-1, "Always On (∞)")
            };
            foreach (var preset in awakePresets)
            {
                int m = preset.min;
                var item = new ToolStripMenuItem(preset.label)
                {
                    Margin = padding,
                    Checked = (PowerNative.KeepAwakePresetMinutes == m)
                };
                item.Click += (s, e) =>
                {
                    PowerNative.SetKeepAwake(m);
                    VisualiseMicAndPowerSaver();
                    SetContextMenu();
                    string toastText = m == 0 ? "Keep Awake: Off"
                                     : m < 0 ? "Keep Awake: Always On (∞)"
                                     : $"Keep Awake: {m}m Timer";
                    Program.toast?.RunToast(toastText, ToastIcon.Battery);
                };
                menuKeepAwake.DropDownItems.Add(item);
            }
            menuBatteryPower.DropDownItems.Add(menuKeepAwake);

            menuBatteryPower.DropDownItems.Add("-");

            var lidActions = new (int id, string name)[]
            {
                (1, "Sleep"),
                (0, "Do nothing"),
                (2, "Hibernate"),
                (3, "Shut down")
            };

            var menuLidAC = new ToolStripMenuItem("When Lid Closed (Plugged In)") { Margin = padding };
            menuLidAC.DropDown.BackColor = this.BackColor;
            menuLidAC.DropDown.ForeColor = this.ForeColor;
            int curLidAC = PowerNative.GetLidAction(true);
            foreach (var opt in lidActions)
            {
                var item = new ToolStripMenuItem(opt.name) { Checked = (curLidAC == opt.id), Margin = padding };
                int val = opt.id;
                string titleName = opt.name;
                item.Click += (s, e) =>
                {
                    PowerNative.SetLidAction(val, true);
                    if (val > 0) AppConfig.Set("clamshell_default_lid_action", val);
                    Program.toast?.RunToast($"Lid Closed (Plugged In): {titleName}");
                    SetContextMenu();
                };
                menuLidAC.DropDownItems.Add(item);
            }
            menuBatteryPower.DropDownItems.Add(menuLidAC);

            var menuLidDC = new ToolStripMenuItem("When Lid Closed (On Battery)") { Margin = padding };
            menuLidDC.DropDown.BackColor = this.BackColor;
            menuLidDC.DropDown.ForeColor = this.ForeColor;
            int curLidDC = PowerNative.GetLidAction(false);
            foreach (var opt in lidActions)
            {
                var item = new ToolStripMenuItem(opt.name) { Checked = (curLidDC == opt.id), Margin = padding };
                int val = opt.id;
                string titleName = opt.name;
                item.Click += (s, e) =>
                {
                    PowerNative.SetLidAction(val, false);
                    Program.toast?.RunToast($"Lid Closed (On Battery): {titleName}");
                    SetContextMenu();
                };
                menuLidDC.DropDownItems.Add(item);
            }
            menuBatteryPower.DropDownItems.Add(menuLidDC);

            menuBatteryPower.DropDownItems.Add("-");

            // Adaptive Brightness
            var menuAdaptive = new ToolStripMenuItem("Adaptive Screen Brightness") { Margin = padding };
            menuAdaptive.DropDown.BackColor = this.BackColor;
            menuAdaptive.DropDown.ForeColor = this.ForeColor;

            bool adaptAC = PowerNative.GetAdaptiveBrightness(true);
            var menuAdaptAC = new ToolStripMenuItem("Enable on AC (Plugged In)") { Checked = adaptAC, Margin = padding };
            menuAdaptAC.Click += (s, e) =>
            {
                bool next = !PowerNative.GetAdaptiveBrightness(true);
                PowerNative.SetAdaptiveBrightness(next, true);
                Program.toast?.RunToast(next ? "Adaptive Brightness (AC): On" : "Adaptive Brightness (AC): Off");
                SetContextMenu();
            };
            menuAdaptive.DropDownItems.Add(menuAdaptAC);

            bool adaptDC = PowerNative.GetAdaptiveBrightness(false);
            var menuAdaptDC = new ToolStripMenuItem("Enable on Battery") { Checked = adaptDC, Margin = padding };
            menuAdaptDC.Click += (s, e) =>
            {
                bool next = !PowerNative.GetAdaptiveBrightness(false);
                PowerNative.SetAdaptiveBrightness(next, false);
                Program.toast?.RunToast(next ? "Adaptive Brightness (Battery): On" : "Adaptive Brightness (Battery): Off");
                SetContextMenu();
            };
            menuAdaptive.DropDownItems.Add(menuAdaptDC);

            menuBatteryPower.DropDownItems.Add(menuAdaptive);

            // Auto Keyboard Backlight
            bool autoKbd = AppConfig.Is("auto_keyboard_backlight");
            var menuAutoKbd = new ToolStripMenuItem("Auto Keyboard Backlight (Dim on Battery)")
            {
                Checked = autoKbd,
                Margin = padding
            };
            menuAutoKbd.Click += (s, e) =>
            {
                bool next = !AppConfig.Is("auto_keyboard_backlight");
                AppConfig.Set("auto_keyboard_backlight", next ? 1 : 0);
                InputDispatcher.SetBacklightAuto();
                VisualiseBacklight(InputDispatcher.GetBacklight());
                Program.toast?.RunToast(next ? "Auto Keyboard Backlight: On" : "Auto Keyboard Backlight: Off");
                SetContextMenu();
            };
            menuLighting.DropDownItems.Add(menuAutoKbd);

            // Keyboard Backlight Idle Auto-Off Timer (matches right-clicking Backlight label)
            bool onBatMenu = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online;
            int curKbdIdle = onBatMenu ? AppConfig.Get("keyboard_timeout", 60) : AppConfig.Get("keyboard_ac_timeout", 0);
            var menuKbdIdle = new ToolStripMenuItem(curKbdIdle > 0 ? $"Keyboard Backlight Idle Timer ({curKbdIdle}s)" : "Keyboard Backlight Idle Timer (Off)")
            {
                Margin = padding
            };
            menuKbdIdle.DropDown.BackColor = this.BackColor;
            menuKbdIdle.DropDown.ForeColor = this.ForeColor;
            foreach (var kt in new (int sec, string label)[] { (0, "Off (Always Stay Lit)"), (30, "30 Seconds"), (60, "60 Seconds"), (120, "120 Seconds") })
            {
                int secVal = kt.sec;
                string secLbl = kt.label;
                var itemKt = new ToolStripMenuItem(secLbl) { Checked = (curKbdIdle == secVal), Margin = padding };
                itemKt.Click += (s, e) =>
                {
                    AppConfig.Set("keyboard_timeout", secVal);
                    AppConfig.Set("keyboard_ac_timeout", secVal);
                    Program.inputDispatcher?.InitBacklightTimer();
                    UpdateKeyboardBrightnessLabel(trackKeyboardBrightness.Value);
                    Program.toast?.RunToast(secVal > 0 ? $"Keyboard Idle Auto-Off: {secVal}s" : "Keyboard Idle Auto-Off: Off", ToastIcon.BacklightUp);
                    SetContextMenu();
                };
                menuKbdIdle.DropDownItems.Add(itemKt);
            }
            menuLighting.DropDownItems.Add(menuKbdIdle);

            // Dim screen inactivity timeouts
            var menuDimScreen = new ToolStripMenuItem("Dim Screen After (Inactivity)") { Margin = padding };
            menuDimScreen.DropDown.BackColor = this.BackColor;
            menuDimScreen.DropDown.ForeColor = this.ForeColor;

            var dimTimeouts = new (int min, string name)[]
            {
                (1, "1 minute"),
                (2, "2 minutes"),
                (3, "3 minutes"),
                (5, "5 minutes"),
                (10, "10 minutes"),
                (15, "15 minutes"),
                (0, "Never")
            };

            var menuDimAC = new ToolStripMenuItem("Plugged In") { Margin = padding };
            menuDimAC.DropDown.BackColor = this.BackColor;
            menuDimAC.DropDown.ForeColor = this.ForeColor;
            int curDimAC = PowerNative.GetDisplayDimTimeout(true);
            foreach (var opt in dimTimeouts)
            {
                var item = new ToolStripMenuItem(opt.name) { Checked = (curDimAC == opt.min), Margin = padding };
                int m = opt.min;
                string label = opt.name;
                item.Click += (s, e) =>
                {
                    PowerNative.SetDisplayDimTimeout(m, true);
                    Program.toast?.RunToast($"Dim Screen (Plugged In): {label}");
                    SetContextMenu();
                };
                menuDimAC.DropDownItems.Add(item);
            }
            menuDimScreen.DropDownItems.Add(menuDimAC);

            var menuDimDC = new ToolStripMenuItem("On Battery") { Margin = padding };
            menuDimDC.DropDown.BackColor = this.BackColor;
            menuDimDC.DropDown.ForeColor = this.ForeColor;
            int curDimDC = PowerNative.GetDisplayDimTimeout(false);
            foreach (var opt in dimTimeouts)
            {
                var item = new ToolStripMenuItem(opt.name) { Checked = (curDimDC == opt.min), Margin = padding };
                int m = opt.min;
                string label = opt.name;
                item.Click += (s, e) =>
                {
                    PowerNative.SetDisplayDimTimeout(m, false);
                    Program.toast?.RunToast($"Dim Screen (On Battery): {label}");
                    SetContextMenu();
                };
                menuDimDC.DropDownItems.Add(item);
            }
            menuDimScreen.DropDownItems.Add(menuDimDC);

            menuBatteryPower.DropDownItems.Add(menuDimScreen);

            menuBatteryPower.DropDownItems.Add("-");

            var menuPowerExtra = new ToolStripMenuItem("Power Settings (Extra)...") { Margin = padding };
            menuPowerExtra.Click += (s, e) =>
            {
                if (extraForm == null || extraForm.Text == "")
                {
                    extraForm = new Extra();
                    AddOwnedForm(extraForm);
                }
                extraForm.Show();
                extraForm.BringToFront();
            };
            menuBatteryPower.DropDownItems.Add(menuPowerExtra);

            // --- Battery & Eco items → Battery & Power group ---

            int currentLimit = AppConfig.Get("charge_limit", 85);
            bool isFullCharge = BatteryControl.chargeFull;

            Action<int> updateBatteryLimit = null!;
            updateBatteryLimit = (limit) =>
            {
                if (InvokeRequired)
                {
                    BeginInvoke(() => updateBatteryLimit(limit));
                    return;
                }
                if (limit == 100)
                {
                    sliderBattery.Value = 100;
                    BatteryControl.SetBatteryLimitFull();
                }
                else
                {
                    BatteryControl.chargeFull = false;
                    sliderBattery.Value = limit;
                    BatteryControl.SetBatteryChargeLimit(limit);
                }
                VisualiseBatteryFull();
                SetContextMenu();
                Program.toast?.RunToast($"Battery Limit: {limit}%", ToastIcon.Battery);
            };

            var itemBatSessionEst = new ToolStripMenuItem(BatterySessionTracker.GetSparklineSummaryLine1())
            {
                Margin = padding,
                ToolTipText = BatterySessionTracker.GetSparklineSummaryLine2() + " (Click to open Battery Health & Telemetry)"
            };
            itemBatSessionEst.Click += (s, e) => new GHelper.Battery.BatteryHealthForm().ShowDialog(this);
            menuBatteryPower.DropDownItems.Add(itemBatSessionEst);
            menuBatteryPower.DropDownItems.Add("-");

            var limitFullOnce = new ToolStripMenuItem("One-Time Full Charge (until unplugged)") { Checked = isFullCharge, Margin = padding };
            limitFullOnce.Click += (s, e) =>
            {
                if (InvokeRequired) { BeginInvoke(() => limitFullOnce.PerformClick()); return; }
                BatteryControl.ToggleBatteryLimitFull();
                VisualiseBatteryFull();
                SetContextMenu();
                Program.toast?.RunToast(BatteryControl.chargeFull ? "One-Time Full Charge: 100%" : $"Battery Limit: {currentLimit}%", ToastIcon.Battery);
            };
            menuBatteryPower.DropDownItems.Add(limitFullOnce);
            menuBatteryPower.DropDownItems.Add("-");

            var menuPauseCharge = new ToolStripMenuItem("Pause Charge (AC Bypass)") { Checked = BatteryControl.chargePaused, Margin = padding };
            menuPauseCharge.Click += (s, e) =>
            {
                BatteryControl.ToggleChargePause();
                VisualiseBatteryOptions();
                SetContextMenu();
            };
            menuBatteryPower.DropDownItems.Add(menuPauseCharge);

            var menuSmartCharge = new ToolStripMenuItem($"Smart Charge (<{BatteryControl.smartChargeMin}%)") { Checked = BatteryControl.smartCharge, Margin = padding };
            menuSmartCharge.DropDown.BackColor = this.BackColor;
            menuSmartCharge.DropDown.ForeColor = this.ForeColor;
            var itemSmartToggle = new ToolStripMenuItem("Enable Smart Charge Hold") { Checked = BatteryControl.smartCharge, Margin = padding };
            itemSmartToggle.Click += (s, e) =>
            {
                BatteryControl.ToggleSmartCharge();
                VisualiseBatteryOptions();
                SetContextMenu();
            };
            menuSmartCharge.DropDownItems.Add(itemSmartToggle);
            menuSmartCharge.DropDownItems.Add("-");
            foreach (int scMin in new[] { 50, 60, 70, 80 })
            {
                int mVal = scMin;
                var itemScMin = new ToolStripMenuItem($"Start Charging Below <{mVal}%")
                {
                    Checked = BatteryControl.smartCharge && BatteryControl.smartChargeMin == mVal,
                    Margin = padding
                };
                itemScMin.Click += (s, e) =>
                {
                    BatteryControl.smartChargeMin = mVal;
                    BatteryControl.smartCharge = true;
                    BatteryControl.chargePaused = false;
                    BatteryControl.SetBatteryChargeLimit();
                    VisualiseBatteryOptions();
                    SetContextMenu();
                    Program.toast?.RunToast($"Smart Charge Threshold: <{mVal}%", ToastIcon.Battery);
                };
                menuSmartCharge.DropDownItems.Add(itemScMin);
            }
            menuBatteryPower.DropDownItems.Add(menuSmartCharge);

            var itemBatNoBoost = new ToolStripMenuItem("Disable CPU Turbo Boost on Battery")
            {
                Checked = AppConfig.Is("limit_cpu_boost_battery"),
                Margin = padding
            };
            itemBatNoBoost.Click += (s, e) =>
            {
                int next = AppConfig.Is("limit_cpu_boost_battery") ? 0 : 1;
                AppConfig.Set("limit_cpu_boost_battery", next);
                VisualiseBatteryOptions();
                SetContextMenu();
                Task.Run(() => { Program.modeControl?.SetPerformanceMode(); });
            };
            menuAutomations.DropDownItems.Add(itemBatNoBoost);

            if (hasMiniled)
            {
                var itemBatMiniled = new ToolStripMenuItem("Auto Single-Zone Mini-LED on Battery")
                {
                    Checked = AppConfig.Is("auto_miniled"),
                    Margin = padding
                };
                itemBatMiniled.Click += (s, e) =>
                {
                    int next = AppConfig.Is("auto_miniled") ? 0 : 1;
                    AppConfig.Set("auto_miniled", next);
                    VisualiseBatteryOptions();
                    SetContextMenu();
                    Task.Run(() => ScreenControl.AutoScreen());
                };
                menuAutomations.DropDownItems.Add(itemBatMiniled);
            }
            else
            {
                var itemBatNoRgb = new ToolStripMenuItem("Auto Disable Keyboard && Rear RGB on Battery")
                {
                    Checked = AppConfig.Is("rgb_battery_off"),
                    Margin = padding
                };
                itemBatNoRgb.Click += (s, e) =>
                {
                    int next = AppConfig.Is("rgb_battery_off") ? 0 : 1;
                    AppConfig.Set("rgb_battery_off", next);
                    VisualiseBatteryOptions();
                    SetContextMenu();
                    Task.Run(() =>
                    {
                        Aura.ApplyBrightness(InputDispatcher.GetBacklight(), "BatRGB");
                        Aura.ApplyRearBrightness();
                    });
                };
                menuAutomations.DropDownItems.Add(itemBatNoRgb);
            }

            var itemBatNoHdr = new ToolStripMenuItem("Auto Disable HDR on Battery")
            {
                Checked = AppConfig.Is("hdr_battery_off"),
                Margin = padding
            };
            itemBatNoHdr.Click += (s, e) =>
            {
                int next = AppConfig.Is("hdr_battery_off") ? 0 : 1;
                AppConfig.Set("hdr_battery_off", next);
                VisualiseBatteryOptions();
                SetContextMenu();
                Task.Run(() => ScreenControl.AutoScreen());
            };
            menuAutomations.DropDownItems.Add(itemBatNoHdr);

            menuBatteryPower.DropDownItems.Add("-");

            var limit80 = new ToolStripMenuItem("80% (Maximum Longevity)") { Checked = !isFullCharge && currentLimit == 80, Margin = padding };
            limit80.Click += (s, e) => updateBatteryLimit(80);
            menuBatteryPower.DropDownItems.Add(limit80);

            var limit85 = new ToolStripMenuItem("85% (Balanced Daily)") { Checked = !isFullCharge && currentLimit == 85, Margin = padding };
            limit85.Click += (s, e) => updateBatteryLimit(85);
            menuBatteryPower.DropDownItems.Add(limit85);

            var limit100 = new ToolStripMenuItem("100% (Full Capacity)") { Checked = isFullCharge || currentLimit == 100, Margin = padding };
            limit100.Click += (s, e) => updateBatteryLimit(100);
            menuBatteryPower.DropDownItems.Add(limit100);

            menuBatteryPower.DropDownItems.Add("-");
            var itemBatReport = new ToolStripMenuItem("Generate Windows Battery Report (HTML)") { Margin = padding };
            itemBatReport.Click += (s, e) => BatteryControl.BatteryReport();
            menuBatteryPower.DropDownItems.Add(itemBatReport);

            var menuTravelMode = new ToolStripMenuItem("Ultra-Eco Travel Mode") { Checked = TravelMode.IsActive, Margin = padding };
            menuTravelMode.Click += (s, e) =>
            {
                TravelMode.Toggle();
            };
            menuBatteryPower.DropDownItems.Add(menuTravelMode);

            // --- Hardware & System Tuning ---
            if (Program.acpi.IsSupported(AsusACPI.ScreenMiniled1) || Program.acpi.IsSupported(AsusACPI.ScreenMiniled2))
            {
                var menuMiniled = new ToolStripMenuItem("Mini-LED Backlight");
                menuMiniled.Margin = padding;
                menuMiniled.DropDown.BackColor = this.BackColor;
                menuMiniled.DropDown.ForeColor = this.ForeColor;

                int currentMiniled = AppConfig.Get("miniled", 1);
                var menuMultiZone = new ToolStripMenuItem("Multi-Zone (HDR / Gaming)") { Checked = currentMiniled == 1, Margin = padding };
                menuMultiZone.Click += (s, e) =>
                {
                    AppConfig.Set("miniled", 1);
                    ScreenControl.SetMiniled(1);
                    ScreenControl.InitScreen();
                    Program.toast?.RunToast("Mini-LED: Multi-Zone", ToastIcon.BrightnessUp);
                };
                menuMiniled.DropDownItems.Add(menuMultiZone);

                var menuSingleZone = new ToolStripMenuItem("Single-Zone (Clarity / Battery)") { Checked = currentMiniled == 0, Margin = padding };
                menuSingleZone.Click += (s, e) =>
                {
                    AppConfig.Set("miniled", 0);
                    ScreenControl.SetMiniled(0);
                    ScreenControl.InitScreen();
                    Program.toast?.RunToast("Mini-LED: Single-Zone", ToastIcon.BrightnessDown);
                };
                menuMiniled.DropDownItems.Add(menuSingleZone);

                var menuAutoMiniled = new ToolStripMenuItem("Auto Single-Zone on Battery") { Checked = AppConfig.Is("auto_miniled"), Margin = padding };
                menuAutoMiniled.Click += (s, e) =>
                {
                    menuAutoMiniled.Checked = !menuAutoMiniled.Checked;
                    AppConfig.Set("auto_miniled", menuAutoMiniled.Checked ? 1 : 0);
                    ScreenControl.AutoScreen(true);
                };
                menuMiniled.DropDownItems.Add(menuAutoMiniled);

                var menuAutoHdrMiniled = new ToolStripMenuItem("Auto Multi-Zone on HDR (Nebula Sync)") { Checked = AppConfig.Is("auto_hdr_miniled"), Margin = padding };
                menuAutoHdrMiniled.Click += (s, e) =>
                {
                    menuAutoHdrMiniled.Checked = !menuAutoHdrMiniled.Checked;
                    AppConfig.Set("auto_hdr_miniled", menuAutoHdrMiniled.Checked ? 1 : 0);
                    ScreenControl.AutoScreen(true);
                    Program.toast?.RunToast(menuAutoHdrMiniled.Checked ? "Auto Multi-Zone on HDR: Enabled" : "Auto Multi-Zone on HDR: Disabled");
                    SetContextMenu();
                };
                menuMiniled.DropDownItems.Add(menuAutoHdrMiniled);

                menuMiniled.DropDownItems.Add("-");
                var itemMledPresetHeader = new ToolStripMenuItem("Blooming / Halo && Brightness Presets") { Enabled = false, Margin = padding };
                menuMiniled.DropDownItems.Add(itemMledPresetHeader);

                void ApplyMiniLedScenePreset(int mledZone, int brightnessPct, bool enableHdr, string label)
                {
                    AppConfig.Set("miniled", mledZone);
                    ScreenControl.SetMiniled(mledZone);
                    if (ScreenCCD.GetHDRStatus() != enableHdr)
                        ScreenCCD.SetHDRStatus(enableHdr);
                    ScreenBrightness.SetAsync(brightnessPct);
                    UpdateBrightnessSlider(brightnessPct);
                    ScreenControl.InitScreen();
                    Program.toast?.RunToast($"Mini-LED Preset: {label}", mledZone == 1 ? ToastIcon.BrightnessUp : ToastIcon.BrightnessDown);
                    SetContextMenu();
                }

                var itemDarkRoom = new ToolStripMenuItem("🌙 Dark Room Anti-Halo (1-Zone • 25% Brightness)") { Margin = padding };
                itemDarkRoom.Click += (s, e) => ApplyMiniLedScenePreset(0, 25, false, "Dark Room Anti-Halo (1Z • 25%)");
                menuMiniled.DropDownItems.Add(itemDarkRoom);

                var itemCoding = new ToolStripMenuItem("💻 Balanced Desktop Coding (1-Zone • 55% Brightness)") { Margin = padding };
                itemCoding.Click += (s, e) => ApplyMiniLedScenePreset(0, 55, false, "Balanced Coding (1Z • 55%)");
                menuMiniled.DropDownItems.Add(itemCoding);

                var itemCreatorRef = new ToolStripMenuItem("🎨 Creator Reference (512-Zone • SDR • 80% Brightness)") { Margin = padding };
                itemCreatorRef.Click += (s, e) => ApplyMiniLedScenePreset(1, 80, false, "Creator Reference (512Z • 80%)");
                menuMiniled.DropDownItems.Add(itemCreatorRef);

                var itemCinemaMax = new ToolStripMenuItem("🎬 HDR Cinema & Gaming Max (512-Zone • HDR • 100%)") { Margin = padding };
                itemCinemaMax.Click += (s, e) => ApplyMiniLedScenePreset(1, 100, true, "HDR Cinema Max (512Z • HDR • 100%)");
                menuMiniled.DropDownItems.Add(itemCinemaMax);

                menuDisplayTouch.DropDownItems.Add(menuMiniled);
            }

            if (VisualControl.IsEnabled())
            {
                var gamuts = VisualControl.GetGamutModes();
                if (gamuts.Count > 1)
                {
                    var menuGamut = new ToolStripMenuItem("Display Color Gamut");
                    menuGamut.Margin = padding;
                    menuGamut.DropDown.BackColor = this.BackColor;
                    menuGamut.DropDown.ForeColor = this.ForeColor;

                    int currentGamut = AppConfig.Get("gamut", (int)VisualControl.GetDefaultGamut());
                    foreach (var g in gamuts)
                    {
                        int gVal = (int)g.Key;
                        string gName = g.Value.Replace("Gamut: ", "");
                        var itemG = new ToolStripMenuItem(gName) { Checked = (currentGamut == gVal), Margin = padding };
                        itemG.Click += (s, e) =>
                        {
                            AppConfig.Set("gamut", gVal);
                            VisualControl.SetGamut(gVal);
                            if (comboGamut != null && comboGamut.Visible)
                            {
                                comboGamut.SelectedValueChanged -= ComboGamut_SelectedValueChanged;
                                comboGamut.SelectedValue = (SplendidGamut)gVal;
                                comboGamut.SelectedValueChanged += ComboGamut_SelectedValueChanged;
                            }
                            Program.toast?.RunToast($"Gamut: {gName}", ToastIcon.BrightnessUp);
                            SetContextMenu();
                        };
                        menuGamut.DropDownItems.Add(itemG);
                    }
                    menuDisplayTouch.DropDownItems.Add(menuGamut);
                }
            }


            if (PawnIO.CpuInfo.IsAMD)
            {
                int vramUnitMb = 0;
                int[] vramOpts = Program.acpi.GetFlowZ13VramOptions(out vramUnitMb, out int totalRamGb);
                if (vramOpts.Length > 0)
                {
                    int curVram = Program.acpi.GetVramMem();
                    if (curVram == 0) curVram = AppConfig.Get("vram_mem", 0);
                    string curVramStr = AsusACPI.FormatVramOptionLabel(curVram, vramUnitMb, totalRamGb, compact: true);
                    string z13TierStr = AppConfig.IsZ13() ? $" • {totalRamGb}GB Z13" : "";
                    var menuVram = new ToolStripMenuItem($"UMA / GPU Memory Allocation ({curVramStr}{z13TierStr})") { Margin = padding };
                    menuVram.DropDown.BackColor = this.BackColor;
                    menuVram.DropDown.ForeColor = this.ForeColor;

                    foreach (int opt in vramOpts)
                    {
                        int vOpt = opt;
                        string vLabel = AsusACPI.FormatVramOptionLabel(vOpt, vramUnitMb, totalRamGb);
                        var itemVram = new ToolStripMenuItem(vLabel) { Checked = (curVram == vOpt), Margin = padding };
                        itemVram.Click += (s, e) =>
                        {
                            ApplyVramOptionWithPrompt(vOpt, vramUnitMb);
                        };
                        menuVram.DropDownItems.Add(itemVram);
                    }

                    menuVram.DropDownItems.Add("-");
                    var menuZ13Tier = new ToolStripMenuItem($"Flow Z13 RAM Profile ({totalRamGb}GB Active)") { Margin = padding };
                    menuZ13Tier.DropDown.BackColor = this.BackColor;
                    menuZ13Tier.DropDown.ForeColor = this.ForeColor;

                    int curTierOverride = AppConfig.Get("z13_ram_tier", 0);
                    var tierProfiles = new (int tier, string label)[]
                    {
                        (0,   "Auto-Detect Physical RAM"),
                        (32,  "Flow Z13 32GB (Presets up to 24GB VRAM)"),
                        (64,  "Flow Z13 64GB (Presets up to 48GB VRAM)"),
                        (128, "Flow Z13 128GB (Presets up to 112GB VRAM)")
                    };
                    foreach (var tp in tierProfiles)
                    {
                        int tVal = tp.tier;
                        string tLbl = tp.label;
                        var itemTier = new ToolStripMenuItem(tLbl) { Checked = (curTierOverride == tVal), Margin = padding };
                        itemTier.Click += (s, e) =>
                        {
                            AppConfig.Set("z13_ram_tier", tVal);
                            RefreshVramUI();
                            if (extraForm != null && !extraForm.IsDisposed) extraForm.InitVramMem();
                            Program.toast?.RunToast(tVal == 0 ? $"Flow Z13 RAM Tier: Auto ({Program.acpi.DetectFlowZ13TotalRamGb()}GB)" : $"Flow Z13 RAM Tier: {tVal}GB Profile");
                        };
                        menuZ13Tier.DropDownItems.Add(itemTier);
                    }
                    menuVram.DropDownItems.Add(menuZ13Tier);

                    menuHardware.DropDownItems.Add(menuVram);
                }
            }

            if (PawnIO.CpuInfo.IsAMD)
            {
                bool pawnInstalled = PawnIO.RyzenSmuService.IsPawnInstalled();
                int currentUV = AppConfig.GetMode("cpu_uv", 0);
                string uvLabel = !pawnInstalled 
                    ? "CPU Undervolt: Driver Required" 
                    : (currentUV < 0 ? $"CPU Undervolt: {currentUV} (Active)" : "CPU Undervolt: Disabled (0)");
                var menuUV = new ToolStripMenuItem(uvLabel) { Margin = padding };
                menuUV.DropDown.BackColor = this.BackColor;
                menuUV.DropDown.ForeColor = this.ForeColor;

                if (!pawnInstalled)
                {
                    var itemInstall = new ToolStripMenuItem("Install PawnIO Driver (Unlocks Undervolting)") { Margin = padding };
                    itemInstall.Click += async (s, e) =>
                    {
                        itemInstall.Text = "Installing PawnIO...";
                        bool ok = await PawnIO.PawnInstaller.InstallAsync();
                        if (ok)
                        {
                            Program.toast?.RunToast("PawnIO Installed: CPU Undervolting Unlocked!");
                            SetContextMenu();
                        }
                        else
                        {
                            itemInstall.Text = "Install Failed (Click to retry)";
                        }
                    };
                    menuUV.DropDownItems.Add(itemInstall);
                }
                else
                {
                    Action<int> applyUVPreset = (uv) =>
                    {
                        AppConfig.SetMode("cpu_uv", uv);
                        AppConfig.SetMode("auto_uv", uv < 0 ? 1 : 0);
                        Program.modeControl.SetUV(uv);
                        Program.toast?.RunToast(uv < 0 ? $"CPU Undervolt: {uv} Applied" : "CPU Undervolt: Disabled (Stock)");
                        SetContextMenu();
                    };

                    var uv0 = new ToolStripMenuItem("Stock / Off (0)") { Checked = currentUV == 0, Margin = padding };
                    uv0.Click += (s, e) => applyUVPreset(0);
                    menuUV.DropDownItems.Add(uv0);

                    var uv10 = new ToolStripMenuItem("Light (-10)") { Checked = currentUV == -10, Margin = padding };
                    uv10.Click += (s, e) => applyUVPreset(-10);
                    menuUV.DropDownItems.Add(uv10);

                    var uv15 = new ToolStripMenuItem("Balanced (-15)") { Checked = currentUV == -15, Margin = padding };
                    uv15.Click += (s, e) => applyUVPreset(-15);
                    menuUV.DropDownItems.Add(uv15);

                    var uv20 = new ToolStripMenuItem("Aggressive (-20)") { Checked = currentUV == -20, Margin = padding };
                    uv20.Click += (s, e) => applyUVPreset(-20);
                    menuUV.DropDownItems.Add(uv20);

                    var uvCustom = new ToolStripMenuItem("Custom Sliders (Fans + Power)...") { Margin = padding };
                    uvCustom.Click += (s, e) => { FansToggle(1); };
                    menuUV.DropDownItems.Add(uvCustom);
                }

                menuHardware.DropDownItems.Add(menuUV);
            }

            if (Program.acpi.IsSupported(AsusACPI.FanHysteresis))
            {
                var menuHyst = new ToolStripMenuItem("Smart Fan Hysteresis (Anti-Revving)")
                {
                    Checked = AppConfig.IsNotFalse("smart_fan_hysteresis"),
                    Margin = padding
                };
                menuHyst.Click += (s, e) =>
                {
                    bool next = !AppConfig.IsNotFalse("smart_fan_hysteresis");
                    AppConfig.Set("smart_fan_hysteresis", next ? 1 : 0);
                    Program.modeControl?.ApplyHysteresis();
                    Program.toast?.RunToast(next ? "Smart Fan Hysteresis: Anti-Revving Enabled" : "Smart Fan Hysteresis: Stock (EC Default)");
                    SetContextMenu();
                };
                menuHardware.DropDownItems.Add(menuHyst);
            }


            var curTouchMode = _cachedTouchPenMode ?? TouchPenMode.TouchAndPen;
            var menuTouchPen = new ToolStripMenuItem("Touch / Pen Mode") { Margin = padding };
            menuTouchPen.DropDown.BackColor = this.BackColor;
            menuTouchPen.DropDown.ForeColor = this.ForeColor;

            var itemQuickPenToggle = new ToolStripMenuItem("Quick Toggle Pen-Only Mode (Palm Rejection)")
            {
                Checked = curTouchMode == TouchPenMode.PenOnly,
                Margin = padding
            };
            itemQuickPenToggle.Click += (s, e) =>
            {
                var nextMode = curTouchMode == TouchPenMode.PenOnly ? TouchPenMode.TouchAndPen : TouchPenMode.PenOnly;
                ApplyTouchPenModeUI(nextMode);
                SetContextMenu();
            };
            menuTouchPen.DropDownItems.Add(itemQuickPenToggle);
            menuTouchPen.DropDownItems.Add("-");

            var itemTouchAndPen = new ToolStripMenuItem("Touch + Pen (Default)") { Checked = curTouchMode == TouchPenMode.TouchAndPen, Margin = padding };
            itemTouchAndPen.Click += (s, e) => { ApplyTouchPenModeUI(TouchPenMode.TouchAndPen); SetContextMenu(); };
            menuTouchPen.DropDownItems.Add(itemTouchAndPen);

            var itemPenOnly = new ToolStripMenuItem("Pen Only (Palm Rejection)") { Checked = curTouchMode == TouchPenMode.PenOnly, Margin = padding };
            itemPenOnly.Click += (s, e) => { ApplyTouchPenModeUI(TouchPenMode.PenOnly); SetContextMenu(); };
            menuTouchPen.DropDownItems.Add(itemPenOnly);

            var itemTouchOff = new ToolStripMenuItem("Touchscreen Off") { Checked = curTouchMode == TouchPenMode.Off, Margin = padding };
            itemTouchOff.Click += (s, e) => { ApplyTouchPenModeUI(TouchPenMode.Off); SetContextMenu(); };
            menuTouchPen.DropDownItems.Add(itemTouchOff);

            menuTouchPen.DropDownItems.Add("-");
            var itemAutoPenApps = new ToolStripMenuItem("Auto Pen-Only in Drawing/Note Apps")
            {
                Checked = GameWatcher.IsPenDrawingAppsEnabled(),
                Margin = padding
            };
            itemAutoPenApps.Click += (s, e) =>
            {
                bool next = !GameWatcher.IsPenDrawingAppsEnabled();
                GameWatcher.TogglePenDrawingApps(next);
                Program.toast?.RunToast(next ? "Auto Pen-Only (Drawing Apps): On" : "Auto Pen-Only (Drawing Apps): Off", ToastIcon.Touchpad);
                SetContextMenu();
            };
            menuTouchPen.DropDownItems.Add(itemAutoPenApps);

            menuDisplayTouch.DropDownItems.Add(menuTouchPen);

            var itemToggleMic = new ToolStripMenuItem("Toggle Microphone Mute")
            {
                Checked = buttonMicMute.Activated,
                Margin = padding
            };
            itemToggleMic.Click += (s, e) => ButtonMicMute_Click(s, e);
            menuAudioMic.DropDownItems.Add(itemToggleMic);

            var itemCycleAudio = new ToolStripMenuItem("Cycle Audio Output Device") { Margin = padding };
            itemCycleAudio.Click += (s, e) =>
            {
                Task.Run(() =>
                {
                    string? nextOut = Audio.CycleAudioOutput();
                    if (nextOut != null)
                    {
                        Program.toast?.RunToast("Audio: " + nextOut, ToastIcon.Microphone);
                        if (IsHandleCreated) BeginInvoke(VisualiseMicAndPowerSaver);
                    }
                });
            };
            menuAudioMic.DropDownItems.Add(itemCycleAudio);

            if (AutoRotationControl.IsSupported())
            {
                int curOrient = AutoRotationControl.GetOrientation();
                var menuRotation = new ToolStripMenuItem($"Screen Rotation && Orientation ({AutoRotationControl.GetOrientationLabel(curOrient)})")
                {
                    Margin = padding
                };
                menuRotation.DropDown.BackColor = this.BackColor;
                menuRotation.DropDown.ForeColor = this.ForeColor;

                var itemRotateNext = new ToolStripMenuItem("Rotate 90° Next") { Margin = padding };
                itemRotateNext.Click += (s, e) =>
                {
                    int nextO = AutoRotationControl.CycleOrientation();
                    VisualiseRotation();
                    SetContextMenu();
                    Program.toast?.RunToast("Screen Rotation: " + AutoRotationControl.GetOrientationLabel(nextO), ToastIcon.Touchpad);
                };
                menuRotation.DropDownItems.Add(itemRotateNext);
                menuRotation.DropDownItems.Add("-");

                foreach (var oOpt in new (int o, string label)[]
                {
                    (AutoRotationControl.DMDO_DEFAULT, "Landscape (0° - Default)"),
                    (AutoRotationControl.DMDO_90, "Portrait (90°)"),
                    (AutoRotationControl.DMDO_180, "Landscape Flipped (180° - Tent Mode)"),
                    (AutoRotationControl.DMDO_270, "Portrait Flipped (270°)")
                })
                {
                    int oVal = oOpt.o;
                    string oLbl = oOpt.label;
                    var itemO = new ToolStripMenuItem(oLbl) { Checked = (curOrient == oVal), Margin = padding };
                    itemO.Click += (s, e) =>
                    {
                        AutoRotationControl.SetOrientation(oVal);
                        VisualiseRotation();
                        SetContextMenu();
                        Program.toast?.RunToast("Screen Rotation: " + AutoRotationControl.GetOrientationLabel(oVal), ToastIcon.Touchpad);
                    };
                    menuRotation.DropDownItems.Add(itemO);
                }

                menuRotation.DropDownItems.Add("-");
                bool isAutoRotUnlocked = AutoRotationControl.IsEnabled();
                var itemSensorRot = new ToolStripMenuItem("Sensor Auto-Rotation Unlocked")
                {
                    Checked = isAutoRotUnlocked,
                    Margin = padding
                };
                itemSensorRot.Click += (s, e) =>
                {
                    bool newAutoRotate = AutoRotationControl.Toggle();
                    VisualiseRotation();
                    SetContextMenu();
                    Program.toast?.RunToast(newAutoRotate ? "Sensor Auto-Rotation: Unlocked" : "Sensor Auto-Rotation: Locked", ToastIcon.Touchpad);
                };
                menuRotation.DropDownItems.Add(itemSensorRot);

                var itemAutoTabletRot = new ToolStripMenuItem("Auto-Unlock Rotation in Tablet / Tent Mode")
                {
                    Checked = AppConfig.Get("auto_tablet_rotation", 1) == 1,
                    Margin = padding
                };
                itemAutoTabletRot.Click += (s, e) =>
                {
                    int nextAuto = AppConfig.Get("auto_tablet_rotation", 1) == 1 ? 0 : 1;
                    AppConfig.Set("auto_tablet_rotation", nextAuto);
                    VisualiseRotation();
                    SetContextMenu();
                    Program.toast?.RunToast(nextAuto == 1 ? "Auto Tablet Rotation: On" : "Auto Tablet Rotation: Off", ToastIcon.Touchpad);
                };
                menuRotation.DropDownItems.Add(itemAutoTabletRot);

                menuDisplayTouch.DropDownItems.Add(menuRotation);
            }

            var itemAutoTabletSilent = new ToolStripMenuItem("Auto-Silent Mode in Tablet Posture")
            {
                Margin = padding,
                Checked = AppConfig.Get("auto_tablet_silent", 1) == 1
            };
            itemAutoTabletSilent.Click += (s, e) =>
            {
                int next = AppConfig.Get("auto_tablet_silent", 1) == 1 ? 0 : 1;
                AppConfig.Set("auto_tablet_silent", next);
                Program.toast?.RunToast(next == 1 ? "Auto Tablet Silent Mode: On" : "Auto Tablet Silent Mode: Off", ToastIcon.Touchpad);
                SetContextMenu();
            };
            menuAutomations.DropDownItems.Add(itemAutoTabletSilent);

            var menuGameMode = new ToolStripMenuItem("Auto Game Mode (Turbo in AAA / Silent 35W in Indie)");
            menuGameMode.Margin = padding;
            menuGameMode.Checked = GameWatcher.IsEnabled();
            menuGameMode.Click += (s, e) =>
            {
                menuGameMode.Checked = !menuGameMode.Checked;
                GameWatcher.Toggle(menuGameMode.Checked);
                Program.toast?.RunToast(menuGameMode.Checked ? "Auto Game Mode Enabled" : "Auto Game Mode Disabled");
            };
            menuAutomations.DropDownItems.Add(menuGameMode);

            var menuAppRules = new ToolStripMenuItem("Per-App Custom Performance && Fan Profiles (.exe Rules)...")
            {
                Margin = padding
            };
            menuAppRules.Click += (s, e) => AppProfileRulesForm.ShowManager(this);
            menuAutomations.DropDownItems.Add(menuAppRules);

            var menuCreatorAuto = new ToolStripMenuItem(hasMiniled
                ? "Auto Creator Profile (512Z Mini-LED in Creative Apps)"
                : $"Auto Creator Profile ({maxHz}Hz + Overdrive in Creative Apps)")
            {
                Margin = padding,
                Checked = GameWatcher.IsCreatorAppsEnabled()
            };
            menuCreatorAuto.Click += (s, e) =>
            {
                bool next = !GameWatcher.IsCreatorAppsEnabled();
                GameWatcher.ToggleCreatorApps(next);
                Program.toast?.RunToast(next ? "Auto Creator Profile: Enabled" : "Auto Creator Profile: Disabled");
                SetContextMenu();
            };
            menuAutomations.DropDownItems.Add(menuCreatorAuto);

            // External Monitor DDC/CI Brightness (ONLY shown when an external display is connected)
            if (ExternalDisplayBrightness.HasExternalDisplayConnected())
            {
                int curExtB = AppConfig.Get("ext_brightness", 80);
                var menuExtDisplay = new ToolStripMenuItem($"External Monitor Brightness ({curExtB}%)") { Margin = padding };
                menuExtDisplay.DropDown.BackColor = this.BackColor;
                menuExtDisplay.DropDown.ForeColor = this.ForeColor;

                foreach (int pct in new[] { 100, 80, 60, 40, 20, 0 })
                {
                    int p = pct;
                    var itemExtP = new ToolStripMenuItem($"{p}% Brightness") { Checked = (curExtB == p), Margin = padding };
                    itemExtP.Click += (s, e) =>
                    {
                        ExternalDisplayBrightness.SetAsync(p);
                        if (_trackExtBrightness != null && _labelExtBrightness != null)
                        {
                            _isProgrammaticExtBrightness = true;
                            _trackExtBrightness.Value = p;
                            _labelExtBrightness.Text = $"External: {p}%";
                            _isProgrammaticExtBrightness = false;
                        }
                        Program.toast?.RunToast($"External Display Brightness: {p}%", ToastIcon.BrightnessUp);
                        SetContextMenu();
                    };
                    menuExtDisplay.DropDownItems.Add(itemExtP);
                }

                menuExtDisplay.DropDownItems.Add("-");
                var itemSyncExt = new ToolStripMenuItem("Sync with Laptop Screen Brightness")
                {
                    Checked = AppConfig.Is("sync_ext_brightness"),
                    Margin = padding
                };
                itemSyncExt.Click += (s, e) =>
                {
                    bool next = !AppConfig.Is("sync_ext_brightness");
                    AppConfig.Set("sync_ext_brightness", next ? 1 : 0);
                    if (_buttonSyncExtBrightness != null) _buttonSyncExtBrightness.Activated = next;
                    if (next) ExternalDisplayBrightness.SetAsync(trackScreenBrightness.Value);
                    Program.toast?.RunToast(next ? "External Brightness Sync: Enabled" : "External Brightness Sync: Disabled");
                    SetContextMenu();
                };
                menuExtDisplay.DropDownItems.Add(itemSyncExt);
                menuDisplayTouch.DropDownItems.Add(menuExtDisplay);
            }

            // Wi-Fi Low-Latency Gaming & Anti-Ping-Spike Submenu
            bool wifiLowLat = WifiLatencyHelper.IsLowLatencyActive();
            var menuWifi = new ToolStripMenuItem(wifiLowLat ? "Wi-Fi: Low-Latency Gaming (Active)" : "Wi-Fi Latency & Power Saving") { Margin = padding };
            menuWifi.DropDown.BackColor = this.BackColor;
            menuWifi.DropDown.ForeColor = this.ForeColor;

            var itemWifiToggle = new ToolStripMenuItem("Low-Latency Gaming Mode (Max Wi-Fi Performance / Anti-Ping Spike)")
            {
                Checked = wifiLowLat,
                Margin = padding
            };
            itemWifiToggle.Click += (s, e) =>
            {
                WifiLatencyHelper.Toggle(true);
                SetContextMenu();
            };
            menuWifi.DropDownItems.Add(itemWifiToggle);

            var itemWifiAutoGame = new ToolStripMenuItem("Auto Low-Latency Wi-Fi in Games")
            {
                Checked = AppConfig.Is("auto_wifi_gaming"),
                Margin = padding
            };
            itemWifiAutoGame.Click += (s, e) =>
            {
                bool next = !AppConfig.Is("auto_wifi_gaming");
                AppConfig.Set("auto_wifi_gaming", next ? 1 : 0);
                Program.toast?.RunToast(next ? "Auto Low-Latency Wi-Fi in Games: On" : "Auto Low-Latency Wi-Fi in Games: Off");
                SetContextMenu();
            };
            menuWifi.DropDownItems.Add(itemWifiAutoGame);
            menuAutomations.DropDownItems.Add(menuWifi);

            // Convertible Posture OSD Pill Submenu
            var menuPosture = new ToolStripMenuItem("Convertible Posture Touch Bar") { Margin = padding };
            menuPosture.DropDown.BackColor = this.BackColor;
            menuPosture.DropDown.ForeColor = this.ForeColor;

            var itemShowPostureNow = new ToolStripMenuItem("Show Floating Posture Touch Bar Now") { Margin = padding };
            itemShowPostureNow.Click += (s, e) => PostureOsdForm.ShowPostureBar();
            menuPosture.DropDownItems.Add(itemShowPostureNow);

            var itemAutoPostureOsd = new ToolStripMenuItem("Auto-Popup Bar when Folded into Tablet / Tent Mode")
            {
                Checked = AppConfig.IsNotFalse("posture_osd_enabled"),
                Margin = padding
            };
            itemAutoPostureOsd.Click += (s, e) =>
            {
                bool next = !AppConfig.IsNotFalse("posture_osd_enabled");
                AppConfig.Set("posture_osd_enabled", next ? 1 : 0);
                Program.toast?.RunToast(next ? "Convertible Posture Touch Bar: Auto-Popup On" : "Convertible Posture Touch Bar: Auto-Popup Off");
                SetContextMenu();
            };
            menuPosture.DropDownItems.Add(itemAutoPostureOsd);
            menuAutomations.DropDownItems.Add(menuPosture);

            // --- Appearance & Logs items → Appearance group ---

            // 1. Live Tray Icon Telemetry
            var menuTrayMode = new ToolStripMenuItem("Tray Icon Display") { Margin = padding };
            menuTrayMode.DropDown.BackColor = this.BackColor;
            menuTrayMode.DropDown.ForeColor = this.ForeColor;
            var curTrayMode = FlowFeaturesHelper.GetTrayMode();
            var trayOptions = new (TrayTelemetryMode mode, string label)[]
            {
                (TrayTelemetryMode.DefaultLogo, "Default ROG GPU Mode Icon"),
                (TrayTelemetryMode.CpuTemp, "Live CPU Temperature (°C)"),
                (TrayTelemetryMode.BatteryWattage, "Live Battery Power Draw (W)"),
                (TrayTelemetryMode.GpuTemp, "Live GPU Temperature (°C)"),
                (TrayTelemetryMode.FanRpm, "Live Max Fan Speed (kRPM)"),
                (TrayTelemetryMode.RamUsage, "Live RAM Usage (%)"),
                (TrayTelemetryMode.BatteryCapacity, "Live Battery Capacity (%)"),
                (TrayTelemetryMode.CpuPower, "Live CPU Package Power (W)"),
                (TrayTelemetryMode.MidFanRpm, "Live Mid Fan Speed (RPM)")
            };
            foreach (var opt in trayOptions)
            {
                var tm = opt.mode;
                var lbl = opt.label;
                var itemTm = new ToolStripMenuItem(lbl) { Checked = (curTrayMode == tm), Margin = padding };
                itemTm.Click += (s, e) =>
                {
                    FlowFeaturesHelper.SetTrayMode(tm);
                    Program.toast?.RunToast($"Tray Icon: {lbl}");
                    SetContextMenu();
                };
                menuTrayMode.DropDownItems.Add(itemTm);
            }
            menuAppearance.DropDownItems.Add(menuTrayMode);

            // 2. Theme & Color Style
            var menuStyle = new ToolStripMenuItem("UI Theme && Style") { Margin = padding };
            menuStyle.DropDown.BackColor = this.BackColor;
            menuStyle.DropDown.ForeColor = this.ForeColor;
            string curStyle = AppConfig.GetString("theme")?.ToLower() ?? "default";
            var styleOpts = new (string key, string label)[]
            {
                ("default", "Default Dark"),
                ("flat", "Flat Minimal Dark"),
                ("rog_cyber", "ROG Cyber Red"),
                ("nebula_blue", "Nebula Midnight Blue"),
                ("amoled", "AMOLED Pitch Black"),
                ("emerald_matrix", "Emerald Stealth Matrix"),
                ("solar_amber", "Solaris Cyberpunk Gold"),
                ("vapor_violet", "Vaporwave Twilight Violet"),
                ("frost_titanium", "Frost Titanium Silver"),
                ("nordic_frost", "Nordic Glacier Frost"),
                ("synthwave_neon", "Synthwave 80s Neon"),
                ("dracula_vampire", "Dracula Dark Velvet"),
                ("crimson_carbon", "Crimson Carbon Fiber"),
                ("forest_moss", "Deep Forest Moss"),
                ("tokyo_night", "Tokyo Night Storm"),
                ("light", "Clean Daylight Light")
            };
            foreach (var st in styleOpts)
            {
                string k = st.key;
                string l = st.label;
                var itemSt = new ToolStripMenuItem(l) { Checked = (curStyle == k), Margin = padding };
                itemSt.Click += (s, e) =>
                {
                    AppConfig.Set("theme", k);
                    AppConfig.Set("ui_mode", k == "light" ? "light" : "dark");
                    RForm.RefreshAllThemes();
                    SetContextMenu();
                };
                menuStyle.DropDownItems.Add(itemSt);
            }
            menuAppearance.DropDownItems.Add(menuStyle);

            // 3. Font Family
            var menuFont = new ToolStripMenuItem("Interface Font Family") { Margin = padding };
            menuFont.DropDown.BackColor = this.BackColor;
            menuFont.DropDown.ForeColor = this.ForeColor;
            string curFont = AppConfig.GetString("ui_font_family") ?? "Segoe UI";
            var fontOpts = new (string fam, string label)[]
            {
                ("Segoe UI", "Segoe UI (Default)"),
                ("Segoe UI Semibold", "Segoe UI Semibold"),
                ("Segoe UI Variable Display", "Segoe UI Variable (Win11)"),
                ("Bahnschrift", "Bahnschrift (Geometric Sans)"),
                ("Cascadia Code", "Cascadia Code (Modern Terminal)"),
                ("Cascadia Mono", "Cascadia Mono"),
                ("Consolas", "Consolas (Technical Mono)"),
                ("Verdana", "Verdana (High Legibility)"),
                ("Calibri", "Calibri (Clean Sans)"),
                ("Arial", "Arial (Clean Universal)"),
                ("Century Gothic", "Century Gothic (Wide Geometric)"),
                ("Trebuchet MS", "Trebuchet MS")
            };
            foreach (var f in fontOpts)
            {
                string fam = f.fam;
                string lbl = f.label;
                var itemF = new ToolStripMenuItem(lbl) { Checked = string.Equals(curFont, fam, StringComparison.OrdinalIgnoreCase), Margin = padding };
                itemF.Click += (s, e) =>
                {
                    AppConfig.Set("ui_font_family", fam);
                    RForm.RefreshAllThemes();
                    SetContextMenu();
                };
                menuFont.DropDownItems.Add(itemF);
            }
            menuAppearance.DropDownItems.Add(menuFont);

            // 4. Text Scale
            var menuScale = new ToolStripMenuItem("Text Size / Scale") { Margin = padding };
            menuScale.DropDown.BackColor = this.BackColor;
            menuScale.DropDown.ForeColor = this.ForeColor;
            int curScale = AppConfig.Get("ui_font_scale", 100);
            var scaleOpts = new (int pct, string label)[]
            {
                (85, "Extra Compact (85%)"),
                (90, "Compact (90%)"),
                (95, "Dense (95%)"),
                (100, "Default (100%)"),
                (105, "Balanced (105%)"),
                (108, "Comfortable (108%)"),
                (112, "Medium-Large (112%)"),
                (115, "Large (115%)"),
                (120, "Extra Large (120%)")
            };
            foreach (var sc in scaleOpts)
            {
                int p = sc.pct;
                string lbl = sc.label;
                var itemSc = new ToolStripMenuItem(lbl) { Checked = (curScale == p), Margin = padding };
                itemSc.Click += (s, e) =>
                {
                    AppConfig.Set("ui_font_scale", p);
                    RForm.RefreshAllThemes();
                    SetContextMenu();
                };
                menuScale.DropDownItems.Add(itemSc);
            }
            menuAppearance.DropDownItems.Add(menuScale);

            // 5. Button Corner Style
            var menuRadius = new ToolStripMenuItem("Button Corner Style") { Margin = padding };
            menuRadius.DropDown.BackColor = this.BackColor;
            menuRadius.DropDown.ForeColor = this.ForeColor;
            int curRadius = AppConfig.Get("ui_button_radius", 8);
            var radiusOpts = new (int rad, string label)[]
            {
                (1, "Sharp Rectangular (1px)"),
                (4, "Subtle (4px)"),
                (6, "Medium (6px)"),
                (8, "Default Rounded (8px)"),
                (10, "Smooth (10px)"),
                (12, "Curved (12px)"),
                (14, "Soft Pill (14px)"),
                (18, "Full Capsule (18px)")
            };
            foreach (var ro in radiusOpts)
            {
                int r = ro.rad;
                string lbl = ro.label;
                var itemRo = new ToolStripMenuItem(lbl) { Checked = (curRadius == r), Margin = padding };
                itemRo.Click += (s, e) =>
                {
                    AppConfig.Set("ui_button_radius", r);
                    RForm.RefreshAllThemes();
                    SetContextMenu();
                };
                menuRadius.DropDownItems.Add(itemRo);
            }
            menuAppearance.DropDownItems.Add(menuRadius);

            menuAppearance.DropDownItems.Add("-");

            // 5. Optional Main Window Sparkline
            var itemSparkline = new ToolStripMenuItem("Show Live 60s Sensor Sparkline in Main Window")
            {
                Margin = padding,
                Checked = AppConfig.Is("show_main_sparkline")
            };
            itemSparkline.Click += (s, e) =>
            {
                bool next = !AppConfig.Is("show_main_sparkline");
                AppConfig.Set("show_main_sparkline", next ? 1 : 0);
                SetMainSparklineVisible(next);
                SetContextMenu();
            };
            menuAppearance.DropDownItems.Add(itemSparkline);

            // 6. Optional Smart Thermal & Battery Alerts
            var itemThermalAlert = new ToolStripMenuItem("Smart Thermal Alert (Toast at ≥92°C CPU / ≥88°C GPU)")
            {
                Margin = padding,
                Checked = AppConfig.Is("thermal_alert_enabled")
            };
            itemThermalAlert.Click += (s, e) =>
            {
                bool next = !AppConfig.Is("thermal_alert_enabled");
                AppConfig.Set("thermal_alert_enabled", next ? 1 : 0);
                if (next && sensorTimer != null) sensorTimer.Enabled = true;
                Program.toast?.RunToast(next ? "Smart Thermal Alert: Enabled" : "Smart Thermal Alert: Disabled");
                SetContextMenu();
            };
            menuAppearance.DropDownItems.Add(itemThermalAlert);

            var itemBatAlert = new ToolStripMenuItem("Smart Battery Target Alert (Toast when Charge Limit Reached)")
            {
                Margin = padding,
                Checked = AppConfig.Is("battery_alert_enabled")
            };
            itemBatAlert.Click += (s, e) =>
            {
                bool next = !AppConfig.Is("battery_alert_enabled");
                AppConfig.Set("battery_alert_enabled", next ? 1 : 0);
                if (next && sensorTimer != null) sensorTimer.Enabled = true;
                Program.toast?.RunToast(next ? "Smart Battery Target Alert: Enabled" : "Smart Battery Target Alert: Disabled");
                SetContextMenu();
            };
            menuAppearance.DropDownItems.Add(itemBatAlert);

            menuAppearance.DropDownItems.Add("-");

            var itemExportCfg = new ToolStripMenuItem("Export Settings Backup (.json)...") { Margin = padding };
            itemExportCfg.Click += (s, e) => FlowFeaturesHelper.ExportSettingsBackup(this);
            menuAppearance.DropDownItems.Add(itemExportCfg);

            var itemImportCfg = new ToolStripMenuItem("Restore Settings Backup (.json)...") { Margin = padding };
            itemImportCfg.Click += (s, e) => FlowFeaturesHelper.ImportSettingsBackup(this);
            menuAppearance.DropDownItems.Add(itemImportCfg);

            var menuTrimRam = new ToolStripMenuItem("Trim Standby Memory (Free RAM)");
            menuTrimRam.Margin = padding;
            menuTrimRam.Click += (s, e) =>
            {
                Task.Run(() =>
                {
                    long freedMB = MemoryCleaner.TrimWorkingSet();
                    Program.toast?.RunToast($"RAM Trimmed: Freed ~{freedMB} MB");
                });
            };
            menuHardware.DropDownItems.Add(menuTrimRam);

            var menuFanRpmToggle = new ToolStripMenuItem("Fan Speed Display: Show RPM (vs %)")
            {
                Margin = padding,
                Checked = FanSensorControl.fanRpm
            };
            menuFanRpmToggle.Click += (s, e) =>
            {
                LabelCPUFan_Click(s, e);
                SetContextMenu();
            };
            menuOverlaySub.DropDownItems.Add(menuFanRpmToggle);

            // --- Display OSD & Tools ---
            var menuOverlay = new ToolStripMenuItem(Properties.Strings.Overlay);
            menuOverlay.Click += (sender, args) => ToggleOverlay();
            menuOverlay.Margin = padding;
            menuOverlay.Checked = AppConfig.IsOverlay();
            menuOverlaySub.DropDownItems.Add(menuOverlay);

            var menuOverlayConfig = new ToolStripMenuItem("Configure Hardware Overlay...")
            {
                Margin = padding
            };
            menuOverlayConfig.Click += ButtonOverlay_Click;
            menuOverlaySub.DropDownItems.Add(menuOverlayConfig);

            var menuOverlayGameOnly = new ToolStripMenuItem(Properties.Strings.OverlayOnlyInGames);
            menuOverlayGameOnly.Click += (sender, args) => ToggleOverlayGameOnly();
            menuOverlayGameOnly.Margin = padding;
            menuOverlayGameOnly.Checked = AppConfig.IsOverlayGameOnly();
            menuOverlayGameOnly.Enabled = AppConfig.IsOverlay();
            menuOverlaySub.DropDownItems.Add(menuOverlayGameOnly);

            var bwIcon = new ToolStripMenuItem(Properties.Strings.BWTrayIcon);
            bwIcon.Margin = padding;
            bwIcon.Checked = AppConfig.IsBWIcon();
            bwIcon.Click += (sender, args) =>
            {
                bwIcon.Checked = !bwIcon.Checked;
                AppConfig.Set("bw_icon", bwIcon.Checked ? 1 : 0);
                VisualiseIcon();
            };
            menuAppearance.DropDownItems.Add(bwIcon);

            var itemOpenMain = new ToolStripMenuItem("Open G-Helper") { Margin = padding };
            itemOpenMain.Click += (s, e) => Program.SettingsToggle(false);
            contextMenuStrip.Items.Add(itemOpenMain);

            var menuExtraSettings = new ToolStripMenuItem(Properties.Strings.ExtraSettings + "...") { Margin = padding };
            menuExtraSettings.Click += (s, e) =>
            {
                if (extraForm == null || extraForm.Text == "")
                {
                    extraForm = new Extra();
                    AddOwnedForm(extraForm);
                }
                extraForm.Show();
                extraForm.BringToFront();
            };
            contextMenuStrip.Items.Add(menuExtraSettings);

            contextMenuStrip.Items.Add("-");

            var quit = new ToolStripMenuItem(Properties.Strings.Quit);
            quit.Click += ButtonQuit_Click;
            quit.Margin = padding;
            contextMenuStrip.Items.Add(quit);

            //contextMenuStrip.ShowCheckMargin = true;
            contextMenuStrip.Renderer = new CustomMenuRenderer();

            InitContextMenuTheme();

            if (Program.trayIcon is not null) Program.trayIcon.ContextMenuStrip = contextMenuStrip;


        }

        public void InitContextMenuTheme()
        {
            if (contextMenuStrip is not null)
            {
                contextMenuStrip.BackColor = this.BackColor;
                contextMenuStrip.ForeColor = this.ForeColor;
                ApplyThemeToMenuItems(contextMenuStrip.Items);
            }

            donateControl?.ApplyTheme();
        }

        private void ApplyThemeToMenuItems(ToolStripItemCollection items)
        {
            foreach (ToolStripItem item in items)
            {
                if (item is ToolStripMenuItem menuItem && menuItem.HasDropDownItems)
                {
                    menuItem.DropDown.BackColor = this.BackColor;
                    menuItem.DropDown.ForeColor = this.ForeColor;
                    ApplyThemeToMenuItems(menuItem.DropDownItems);
                }
            }
        }

        private void ButtonXGM_Click(object? sender, EventArgs e)
        {
            if (!Program.acpi.IsXGConnected() && !XGM.IsConnected()) return;
            gpuControl.ToggleXGM();
        }


        public void SetVersionLabel(string label, bool update = false)
        {
            if (InvokeRequired)
                Invoke(delegate
                {
                    labelVersion.Text = label;
                    if (update) labelVersion.ForeColor = colorTurbo;
                });
            else
            {
                labelVersion.Text = label;
                if (update) labelVersion.ForeColor = colorTurbo;
            }
        }


        private void LabelVersion_Click(object? sender, EventArgs e)
        {
            updateControl.Update();
        }


        private static void OnTimedEvent(Object? source, ElapsedEventArgs? e)
        {
            Program.settingsForm.RefreshSensors();
        }

        private void ButtonFHD_MouseHover(object? sender, EventArgs e)
        {
            labelTipScreen.Text = "Switch to " + ((buttonFHD.Text == "FHD") ? "UHD" : "FHD") + " Mode";
        }

        private void Button120Hz_MouseHover(object? sender, EventArgs e)
        {
            labelTipScreen.Text = Properties.Strings.MaxRefreshTooltip;
        }

        private void Button60Hz_MouseHover(object? sender, EventArgs e)
        {
            labelTipScreen.Text = Properties.Strings.MinRefreshTooltip.Replace("60", ScreenControl.MIN_RATE.ToString());
        }

        private void ButtonScreen_MouseLeave(object? sender, EventArgs e)
        {
            labelTipScreen.Text = "";
        }

        private void ButtonScreenAuto_MouseHover(object? sender, EventArgs e)
        {
            labelTipScreen.Text = Properties.Strings.AutoRefreshTooltip.Replace("60", ScreenControl.MIN_RATE.ToString());
        }

        private void ButtonUltimate_MouseHover(object? sender, EventArgs e)
        {
            labelTipGPU.Text = Properties.Strings.UltimateGPUTooltip;
        }

        private void ButtonStandard_MouseHover(object? sender, EventArgs e)
        {
            labelTipGPU.Text = Properties.Strings.StandardGPUTooltip;
        }

        private void ButtonEco_MouseHover(object? sender, EventArgs e)
        {
            labelTipGPU.Text = Properties.Strings.EcoGPUTooltip;
        }

        private void ButtonOptimized_MouseHover(object? sender, EventArgs e)
        {
            labelTipGPU.Text = Properties.Strings.OptimizedGPUTooltip;
        }

        private void ButtonGPU_MouseLeave(object? sender, EventArgs e)
        {
            labelTipGPU.Text = "";
        }

        private void ButtonXGM_MouseMove(object? sender, MouseEventArgs e)
        {
            if (sender is null) return;
            TableLayoutPanel table = (TableLayoutPanel)sender;

            if (!buttonXGM.Visible) return;

            labelTipGPU.Text = buttonXGM.Bounds.Contains(table.PointToClient(Cursor.Position)) ?
                "XGMobile toggle works only in Standard mode" : "";

        }


        private void ButtonScreenAuto_Click(object? sender, EventArgs e)
        {
            buttonScreenAuto.Activated = true;
            button60Hz.Activated = false;
            button120Hz.Activated = false;
            ScreenControl.SetAutoRefresh(1);
            Task.Run(() => ScreenControl.AutoScreen());
        }


        private void CheckStartup_CheckedChanged(object? sender, EventArgs e)
        {
            if (sender is null) return;
            CheckBox chk = (CheckBox)sender;

            if (chk.Checked)
                Startup.Schedule();
            else
                Startup.UnSchedule();
        }

        private void ButtonMatrix_Click(object? sender, EventArgs e)
        {

            if (matrixControl.IsSlash)
            {
                if (slashForm == null || slashForm.Text == "")
                {
                    slashForm = new Slash();
                    AddOwnedForm(slashForm);
                }

                if (slashForm.Visible)
                {
                    slashForm.Close();
                }
                else
                {
                    slashForm.FormPosition();
                    slashForm.Show();
                }

                return;
            }

            if (matrixForm == null || matrixForm.Text == "")
            {
                matrixForm = new Matrix();
                AddOwnedForm(matrixForm);
            }

            if (matrixForm.Visible)
            {
                matrixForm.Close();
            }
            else
            {
                matrixForm.FormPosition();
                matrixForm.Show();
            }

        }

        public void VisualiseMatrixRunning(int mode)
        {
            if (InvokeRequired) { Invoke(() => VisualiseMatrixRunning(mode)); return; }
            comboMatrixRunning.SelectedIndex = mode;
            if (comboMatrix.SelectedIndex == 0) comboMatrix.SelectedIndex = 3;
        }

        public void SetMatrixRunning(int mode)
        {
            VisualiseMatrixRunning(mode);
            AppConfig.Set("matrix_running", mode);
            matrixControl.SetDevice();
            if (!matrixControl.IsSlash && matrixForm != null && matrixForm.Text != "") matrixForm.VisualiseMode();
        }

        private void ComboMatrixRunning_SelectedValueChanged(object? sender, EventArgs e)
        {
            SetMatrixRunning(comboMatrixRunning.SelectedIndex);
            if (!matrixControl.IsSlash && comboMatrixRunning.SelectedIndex == (int)MatrixMode.Text && (matrixForm == null || !matrixForm.Visible)) ButtonMatrix_Click(sender, e);
        }


        private void ComboMatrix_SelectedValueChanged(object? sender, EventArgs e)
        {
            AppConfig.Set("matrix_brightness", comboMatrix.SelectedIndex);
            matrixControl.SetDevice();
        }


        private void LabelCPUFan_Click(object? sender, EventArgs e)
        {
            FanSensorControl.fanRpm = !FanSensorControl.fanRpm;
            RefreshSensors(true);
        }

        private void ButtonKeyboardColor2_Click(object? sender, EventArgs e)
        {
            SetColorPicker("aura_color2", Aura.Color2);
        }

        private void ButtonKeyboard_Click(object? sender, EventArgs e)
        {
            if (extraForm == null || extraForm.Text == "")
            {
                extraForm = new Extra();
                AddOwnedForm(extraForm);
            }

            if (extraForm.Visible)
            {
                extraForm.Close();
            }
            else
            {
                extraForm.Show();
            }
        }

        public void FansInit()
        {
            if (fansForm == null || fansForm.Text == "") return;
            Invoke(fansForm.InitAll);
        }

        public void GPUInit()
        {
            if (fansForm == null || fansForm.Text == "") return;
            Invoke(fansForm.InitGPU);
        }

        public void FansToggle(int index = 0)
        {
            if (fansForm == null || fansForm.Text == "")
            {
                fansForm = new Fans();
                AddOwnedForm(fansForm);
            }

            if (fansForm.Visible)
            {
                fansForm.Close();
            }
            else
            {
                fansForm.FormPosition();
                fansForm.Show();
                fansForm.ToggleNavigation(index);
            }

        }

        private void ButtonFans_Click(object? sender, EventArgs e)
        {
            FansToggle();
        }

        private void SetColorPicker(string colorField, Color initial)
        {
            RColorPicker colorDlg = new RColorPicker(initial, colorField == "aura_color" && Aura.HasRandomColor());
            colorDlg.ColorChanged += c =>
            {
                AppConfig.Set(colorField, c.ToArgb());
                SetAura();
            };
            colorDlg.ShowDialog(this);
        }

        private void ButtonKeyboardColor_Click(object? sender, EventArgs e)
        {
            SetColorPicker("aura_color", Aura.Color1);
        }

        private void ButtonRearColor_Click(object? sender, EventArgs e)
        {
            SetColorPicker("rear_color", Aura.RearColor);
        }

        private void ComboRearLight_SelectedValueChanged(object? sender, EventArgs e)
        {
            AppConfig.Set("rear_mode", (int)comboRearLight.SelectedValue);
            SetAura();
        }

        private RButton? buttonRearBrightness;

        private void UpdateRearBrightnessButton()
        {
            if (buttonRearBrightness == null) return;
            int b = Aura.GetRearBrightness();
            string[] names = ["Window: Off", "Window: Low", "Window: Mid", "Window: Max"];
            buttonRearBrightness.Text = names[Math.Clamp(b, 0, 3)];
            buttonRearBrightness.Activated = b > 0;
            buttonRearBrightness.BorderColor = b > 0 ? colorTurbo : colorGray;
        }

        public void InitRearLight()
        {
            if (!AppConfig.HasRearLight())
                return;

            Aura.RearMode = (AuraMode)AppConfig.Get("rear_mode");
            Aura.SetRearColor(AppConfig.Get("rear_color"));

            comboRearLight.DropDownStyle = ComboBoxStyle.DropDownList;
            comboRearLight.DataSource = new BindingSource(Aura.GetRearModes(), null);
            comboRearLight.DisplayMember = "Value";
            comboRearLight.ValueMember = "Key";
            comboRearLight.SelectedValue = Aura.RearMode;
            comboRearLight.SelectedValueChanged -= ComboRearLight_SelectedValueChanged;
            comboRearLight.SelectedValueChanged += ComboRearLight_SelectedValueChanged;

            buttonRearColor.Click -= ButtonRearColor_Click;
            buttonRearColor.Click += ButtonRearColor_Click;

            if (buttonRearBrightness == null)
            {
                buttonRearBrightness = new RButton
                {
                    Secondary = false,
                    Dock = DockStyle.Top,
                    FlatStyle = FlatStyle.Flat,
                    BorderRadius = 5,
                    Margin = buttonRearColor.Margin,
                    Padding = buttonRearColor.Padding,
                    Size = buttonRearColor.Size,
                    MinimumSize = buttonRearColor.MinimumSize,
                    MaximumSize = buttonRearColor.MaximumSize,
                    UseVisualStyleBackColor = false
                };
                buttonRearBrightness.FlatAppearance.BorderSize = 0;
                toolTip.SetToolTip(buttonRearBrightness, "Left-click: Cycle Rear Window RGB brightness (Max / Mid / Low / Off)  |  Right-click: Toggle Rear Window RGB On/Off");
                buttonRearBrightness.Click += (s, e) =>
                {
                    int cur = Aura.GetRearBrightness();
                    int next = cur <= 0 ? 3 : cur - 1;
                    AppConfig.Set("rear_brightness", next);
                    UpdateRearBrightnessButton();
                    Task.Run(() => Aura.ApplyRearBrightness(next));
                };
                buttonRearBrightness.MouseDown += (s, e) =>
                {
                    if (e.Button == MouseButtons.Right)
                    {
                        int cur = Aura.GetRearBrightness();
                        int next = cur > 0 ? 0 : 3;
                        AppConfig.Set("rear_brightness", next);
                        UpdateRearBrightnessButton();
                        Task.Run(() => Aura.ApplyRearBrightness(next));
                    }
                };
                tableLayoutRearLight.Controls.Add(buttonRearBrightness, 2, 0);
                InitTheme(setDPI: false, forceAdjust: true);
            }
            UpdateRearBrightnessButton();

            buttonRearColor.SwatchColor = Aura.RearColor;
            panelRearLight.Visible = true;
        }

        public void InitAura()
        {
            comboKeyboard.DropDownStyle = ComboBoxStyle.DropDownList;
            if (!Aura.IsBacklightDetected)
                Aura.Init();

            Aura.Mode = (AuraMode)AppConfig.Get("aura_mode");
            Aura.Speed = (AuraSpeed)AppConfig.Get("aura_speed");
            Aura.SetColor(AppConfig.Get("aura_color"));
            Aura.SetColor2(AppConfig.Get("aura_color2"));

            comboKeyboard.DataSource = new BindingSource(Aura.GetModes(), null);
            comboKeyboard.DisplayMember = "Value";
            comboKeyboard.ValueMember = "Key";
            comboKeyboard.SelectedValue = Aura.Mode;
            comboKeyboard.SelectedValueChanged += ComboKeyboard_SelectedValueChanged;


            if (Aura.isWhite)
            {
                buttonKeyboardColor.Visible = false;
            }

            if (AppConfig.NoAura())
            {
                comboKeyboard.Visible = false;
            }

            VisualiseAura();

            InitRearLight();
        }

        public void SetAura()
        {
            Task.Run(() =>
            {
                Aura.ApplyAura();
                VisualiseAura();
            });
        }

        private void _VisualiseAura()
        {
            buttonKeyboardColor.SwatchColor = Aura.Color1;
            buttonKeyboardColor.SwatchColor2 = Aura.HasSecondColor() ? Aura.Color2 : (Color?)null;

            if (panelRearLight.Visible) buttonRearColor.SwatchColor = Aura.RearColor;

            bool dynamic = !AppConfig.IsZ13() && AppConfig.IsDynamicLighting() && DynamicLightingHelper.IsEnabled() && !AppConfig.IsDynamicLightingOnly();

            if (dynamic)
            {
                labelBacklight.Cursor = Cursors.Hand;
                labelBacklight.Text = Strings.DisableDynamicLighting;
            } else if (Aura.Mode == AuraMode.AMBIENT)
            {
                labelBacklight.Cursor = Cursors.Default;
                labelBacklight.Text = Strings.AmbientModeResources;
            } else
            {
                labelBacklight.Cursor = Cursors.Default;
                labelBacklight.Text = "";
            }
            labelBacklight.Visible = !string.IsNullOrEmpty(labelBacklight.Text);
        }

        public void VisualiseAura()
        {
            if (InvokeRequired)
                Invoke(_VisualiseAura);
            else
                _VisualiseAura();
        }

        public void InitMatrix()
        {

            if (!matrixControl.IsValid)
            {
                panelMatrix.Visible = false;
                return;
            }

            if (matrixControl.IsSlash)
            {
                labelMatrix.Text = "Slash Lighting";
                pictureMatrix.BackgroundImage = ControlHelper.TintImage(Properties.Resources.slash_32, foreMain);
                comboMatrixRunning.Items.Clear();

                foreach (var item in SlashDevice.Modes)
                {
                    comboMatrixRunning.Items.Add(item.Value);
                }

                buttonMatrix.Text = "Slash";
            }

            comboMatrix.SelectedIndex = Math.Max(0, Math.Min(AppConfig.Get("matrix_brightness", 0), comboMatrix.Items.Count - 1));
            comboMatrixRunning.SelectedIndex = Math.Min(AppConfig.Get("matrix_running", 0), comboMatrixRunning.Items.Count - 1);
        }


        public void CycleMatrix(int delta)
        {
            comboMatrix.SelectedIndex = Math.Min(Math.Max(0, comboMatrix.SelectedIndex + delta), comboMatrix.Items.Count - 1);
            AppConfig.Set("matrix_brightness", comboMatrix.SelectedIndex);
            matrixControl.SetDevice();
            Program.toast.RunToast(comboMatrix.GetItemText(comboMatrix.SelectedItem), delta > 0 ? ToastIcon.BacklightUp : ToastIcon.BacklightDown);
        }


        public void CycleAuraMode(int delta)
        {
            if (delta > 0)
            {
                if (comboKeyboard.SelectedIndex < comboKeyboard.Items.Count - 1)
                    comboKeyboard.SelectedIndex += 1;
                else
                    comboKeyboard.SelectedIndex = 0;
            }
            else
            {
                if (comboKeyboard.SelectedIndex > 0)
                    comboKeyboard.SelectedIndex -= 1;
                else
                    comboKeyboard.SelectedIndex = comboKeyboard.Items.Count - 1;
            }

            Program.toast.RunToast(comboKeyboard.GetItemText(comboKeyboard.SelectedItem), ToastIcon.BacklightUp);
        }

        private void ComboKeyboard_SelectedValueChanged(object? sender, EventArgs e)
        {
            AppConfig.Set("aura_mode", (int)comboKeyboard.SelectedValue);
            SetAura();
        }


        private void Button120Hz_Click(object? sender, EventArgs e)
        {
            buttonScreenAuto.Activated = false;
            button60Hz.Activated = false;
            button120Hz.Activated = true;
            ScreenControl.SetAutoRefresh(0);
            Task.Run(() => ScreenControl.SetScreen(ScreenControl.MAX_REFRESH));
        }

        private void Button60Hz_Click(object? sender, EventArgs e)
        {
            buttonScreenAuto.Activated = false;
            button60Hz.Activated = true;
            button120Hz.Activated = false;
            ScreenControl.SetAutoRefresh(0);
            Task.Run(() => ScreenControl.SetScreen(ScreenControl.MIN_RATE));
        }

        private void ButtonOverdrive_Click(object? sender, EventArgs e)
        {
            bool nextOd = !buttonOverdrive.Activated;
            buttonOverdrive.Activated = nextOd;
            Program.toast.RunToast($"{Properties.Strings.Overdrive}: {(nextOd ? Properties.Strings.On : Properties.Strings.Off)}", nextOd ? ToastIcon.BrightnessUp : ToastIcon.BrightnessDown);
            Task.Run(() => ScreenControl.ToggleOverdrive());
        }

        public void ToogleMiniled(bool hotkey = false)
        {
            ButtonMiniled_Click(buttonMiniled, EventArgs.Empty);
        }

        private void ButtonMiniled_Click(object? sender, EventArgs e)
        {
            bool wasMultizone = buttonMiniled.Activated;
            if (wasMultizone && buttonHDR != null && buttonHDR.Activated)
            {
                buttonHDR.Activated = false;
                buttonHDR.Text = "HDR: Off";
            }
            Task.Run(() =>
            {
                string modeName = ScreenControl.ToogleMiniled();
                if (IsHandleCreated)
                {
                    BeginInvoke(() =>
                    {
                        SetContextMenu();
                        int curMled = AppConfig.Get("miniled", 1);
                        string detailToast = curMled == 1
                            ? "Mini-LED: 512-Zone Nebula HDR"
                            : "Mini-LED: 1-Zone Uniform (Zero Halo)";
                        Program.toast.RunToast(detailToast, curMled == 1 ? ToastIcon.BrightnessUp : ToastIcon.BrightnessDown);
                    });
                }
            });
        }



        public void VisualiseScreen(bool screenEnabled, bool screenAuto, int frequency, int maxFrequency, int overdrive, bool overdriveSetting, int miniled1, int miniled2, bool hdr, bool acm, int fhd, int hdrControl)
        {
            bool advancedColor = hdr || acm;

            ButtonEnabled(button60Hz, screenEnabled);
            ButtonEnabled(button120Hz, screenEnabled);
            ButtonEnabled(buttonScreenAuto, screenEnabled);
            ButtonEnabled(buttonOverdrive, screenEnabled);
            ButtonEnabled(buttonMiniled, screenEnabled);

            _baseScreenTitle = screenEnabled
                ? Properties.Strings.LaptopScreen + ": " + frequency + "Hz" + ((overdrive == 1) ? " + " + Properties.Strings.Overdrive : "")
                : Properties.Strings.LaptopScreen + ": " + Properties.Strings.TurnedOff;

            UpdateScreenHeaderLabel();
            panelScreen.AccessibleName = _baseScreenTitle;

            button60Hz.Activated = false;
            button120Hz.Activated = false;
            buttonScreenAuto.Activated = false;

            if (screenAuto)
            {
                buttonScreenAuto.Activated = true;
            }
            else if (frequency == ScreenControl.MIN_RATE)
            {
                button60Hz.Activated = true;
            }
            else if (frequency > ScreenControl.MIN_RATE)
            {
                button120Hz.Activated = true;
            }

            button60Hz.Text = ScreenControl.MIN_RATE + "Hz";

            if (overdrive >= 0)
            {
                buttonOverdrive.Visible = true;
                buttonOverdrive.Activated = overdrive == 1;
                buttonOverdrive.Text = Properties.Strings.Overdrive;
            }
            else
            {
                buttonOverdrive.Visible = false;
            }

            if (maxFrequency > ScreenControl.MIN_RATE)
            {
                button120Hz.Text = maxFrequency.ToString() + "Hz";
                panelScreen.Visible = true;
                tableScreen.Visible = true;
            }
            else if (maxFrequency > 0)
            {
                tableScreen.Visible = false;
                panelScreen.Visible = AppConfig.NoGpu();
            }

            if (fhd >= 0)
            {
                buttonFHD.Visible = true;
                buttonFHD.Text = fhd > 0 ? "FHD" : "UHD";
            }

            bool hdrControlVisible = (hdr && hdrControl >= 0);

            if (miniled1 >= 0)
            {
                buttonMiniled.Visible = !hdrControlVisible;
                ButtonEnabled(buttonMiniled, screenEnabled);
                buttonMiniled.Activated = miniled1 == 1;
                buttonMiniled.Text = (miniled1 == 1) ? Properties.Strings.Multizone : Properties.Strings.OneZone;
                buttonMiniled.BorderColor = (miniled1 == 1) ? colorTurbo : colorStandard;
            }
            else if (miniled2 >= 0)
            {
                buttonMiniled.Visible = !hdrControlVisible;
                ButtonEnabled(buttonMiniled, screenEnabled);

                switch (miniled2)
                {
                    // Multizone On
                    case 0:
                        buttonMiniled.Text = Properties.Strings.Multizone;
                        buttonMiniled.BorderColor = colorStandard;
                        buttonMiniled.Activated = true;
                        break;
                    // Multizone Strong
                    case 1:
                        buttonMiniled.Text = Properties.Strings.MultizoneStrong;
                        buttonMiniled.BorderColor = colorTurbo;
                        buttonMiniled.Activated = true;
                        break;
                    // Multizone Off
                    case 2:
                        buttonMiniled.Text = Properties.Strings.OneZone;
                        buttonMiniled.BorderColor = colorStandard;
                        buttonMiniled.Activated = false;
                        break;
                }
            }
            else
            {
                buttonMiniled.Visible = false;
            }

            if (hdrControlVisible)
            {
                buttonHDRControl.Visible = true;
                buttonHDRControl.Activated = hdrControl > 0;
                buttonHDRControl.BorderColor = colorTurbo;
            }
            else
            {
                buttonHDRControl.Visible = false;
            }

            bool hasCol4 = (miniled1 >= 0) || (miniled2 >= 0) || hdrControlVisible || (fhd >= 0);
            if (hasCol4)
                tableScreen.ColumnCount = 5;
            else if (overdrive >= 0)
                tableScreen.ColumnCount = 4;
            else
                tableScreen.ColumnCount = 3;

            if (advancedColor) labelVisual.Text = Properties.Strings.VisualModesHDR;
            if (!screenEnabled) labelVisual.Text = Properties.Strings.VisualModesScreen;

            VisualiseScreenSwitches(hdr);

            Task.Run(() =>
            {
                try
                {
                    int currentBrightness = ScreenBrightness.Get();
                    if (currentBrightness >= 0 && currentBrightness <= 100)
                    {
                        UpdateBrightnessSlider(currentBrightness);
                        AppConfig.Set("screen_brightness", currentBrightness);
                    }
                }
                catch { }
            });

            if ((!screenEnabled || advancedColor) && !VisualControl.forceVisual)
            {
                tableVisual.Visible = false;
                labelVisual.Visible = hdr;
                panelGamma.Visible = hdr;
            }
            else
            {
                labelVisual.Visible = false;
                if (comboVisual.Items.Count > 0 || buttonInstallColor.Visible)
                {
                    panelGamma.Visible = true;
                    tableVisual.Visible = true;
                    if (comboVisual.Items.Count > 0)
                        comboVisual.SelectedValue = (SplendidCommand)AppConfig.Get("visual", (int)VisualControl.GetDefaultVisualMode());
                    if (comboColorTemp.Items.Count > 0)
                        comboColorTemp.SelectedValue = AppConfig.Get("color_temp", VisualControl.DefaultColorTemp);
                    if (comboGamut.Items.Count > 0)
                        comboGamut.SelectedValue = (SplendidGamut)AppConfig.Get("gamut", (int)VisualControl.GetDefaultGamut());
                    VisualiseDisabled();
                }
            }


        }

        private void ButtonQuit_Click(object? sender, EventArgs e)
        {
            AsusLampArray.Release();
            matrixControl.Dispose();
            Close();
            Program.trayIcon.Visible = false;
            Application.Exit();
        }

        /// <summary>
        /// Closes all forms except the settings. Hides the settings
        /// </summary>
        public void HideAll()
        {
            this.Hide();
            if (fansForm != null && fansForm.Text != "") fansForm.Close();
            if (extraForm != null && extraForm.Text != "") extraForm.Close();
            if (updatesForm != null && updatesForm.Text != "") updatesForm.Close();
            if (matrixForm != null && matrixForm.Text != "") matrixForm.Close();
            if (slashForm != null && slashForm.Text != "") slashForm.Close();
            if (handheldForm != null && handheldForm.Text != "") handheldForm.Close();
            if (overlayForm != null && overlayForm.Text != "") overlayForm.Close();
            if (mouseSettings != null && mouseSettings.Text != "") mouseSettings.Close();
            if (keyboardSettings != null && keyboardSettings.Text != "") keyboardSettings.Close();
            MemoryHelper.TrimAfter();
        }

        /// <summary>
        /// Brings all visible windows to the top, with settings being the focus
        /// </summary>
        public void ShowAll()
        {
            this.Activate();
            this.TopMost = true;
            this.TopMost = AppConfig.Is("topmost");
        }

        public DialogResult ShowMessage(string text, string title = "", MessageBoxButtons buttons = MessageBoxButtons.OK)
        {
            DialogResult result = DialogResult.None;
            Invoke((MethodInvoker)delegate
            {
                result = MessageBox.Show(this, text, title, buttons);
            });
            return result;
        }

        /// <summary>
        /// Check if any of fans, keyboard, update, or itself has focus
        /// </summary>
        /// <returns>Focus state</returns>
        public bool HasAnyFocus(bool lostFocusCheck = false)
        {
            return (fansForm != null && fansForm.ContainsFocus) ||
                   (extraForm != null && extraForm.ContainsFocus) ||
                   (updatesForm != null && updatesForm.ContainsFocus) ||
                   (matrixForm != null && matrixForm.ContainsFocus) ||
                   (slashForm != null && slashForm.ContainsFocus) ||
                   (handheldForm != null && handheldForm.ContainsFocus) ||
                   (overlayForm != null && overlayForm.ContainsFocus) ||
                   this.ContainsFocus ||
                   (lostFocusCheck && Math.Abs(DateTimeOffset.Now.ToUnixTimeMilliseconds() - lastLostFocus) < 300);
        }

        private void SettingsForm_FormClosing(object? sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideAll();
            }
        }

        private void ButtonUltimate_Click(object? sender, EventArgs e)
        {
            gpuControl.SetGPUMode(AsusACPI.GPUModeUltimate);
        }

        private void ButtonStandard_Click(object? sender, EventArgs e)
        {
            gpuControl.SetGPUMode(AsusACPI.GPUModeStandard);
        }

        private void ButtonEco_Click(object? sender, EventArgs e)
        {
            gpuControl.SetGPUMode(AsusACPI.GPUModeEco);
        }


        private void ButtonOptimized_Click(object? sender, EventArgs e)
        {
            AppConfig.Set("gpu_auto", (AppConfig.Get("gpu_auto") == 1) ? 0 : 1);
            VisualiseGPUMode();
            Task.Run(() => gpuControl.AutoGPUMode(true));
        }

        private void ButtonStopGPU_Click(object? sender, EventArgs e)
        {
            gpuControl.KillGPUApps();
        }

        private int _sensorReadBusy = 0;

        public async void RefreshSensors(bool force = false)
        {
            bool isIdleOrDisplayOff = _displayOff || (!Visible && NativeMethods.GetIdleTime().TotalMinutes >= 5.0);
            
            // Adaptive throttling: increase interval the longer the UI stays hidden
            long hiddenMs = !Visible ? DateTimeOffset.Now.ToUnixTimeMilliseconds() - _lastHiddenAt : 0;
            bool longHidden = hiddenMs > 60_000; // hidden for >1 minute
            
            int throttle = isIdleOrDisplayOff
                ? 8000
                : longHidden
                    ? 6000
                    : ((!Visible && (sensorsAlways || FlowFeaturesHelper.NeedsBackgroundSensorPolling())) ? 4000 : (Visible ? 400 : 2000));
            if (!force && Math.Abs(DateTimeOffset.Now.ToUnixTimeMilliseconds() - lastRefresh) < throttle) return;

            // Prevent overlapping sensor reads from concurrent timer ticks / forced refreshes
            if (Interlocked.Exchange(ref _sensorReadBusy, 1) == 1) return;
            lastRefresh = DateTimeOffset.Now.ToUnixTimeMilliseconds();

            string battery = "";
            string charge = "";

            try
            {
                await Task.Run(() => HardwareControl.ReadSensors());
            }
            catch (Exception ex)
            {
                // async void: an unhandled exception here would terminate the whole app
                Logger.WriteLine("RefreshSensors: " + ex.GetType().Name + ": " + ex.Message);
                return;
            }
            finally
            {
                Interlocked.Exchange(ref _sensorReadBusy, 0);
            }

            string pctPrefix = HardwareControl.batteryCapacity > 0
                ? Math.Round((decimal)HardwareControl.batteryCapacity, 0) + "% | "
                : "";
            string timeSuffix = !string.IsNullOrEmpty(HardwareControl.batteryTimeStr)
                ? " (" + HardwareControl.batteryTimeStr + ")"
                : "";

            if (HardwareControl.batteryCapacity > 0)
            {
                if (HardwareControl.batteryHealth > 0 && HardwareControl.fullCapacity > 0)
                {
                    decimal healthPct = Math.Min(100m, Math.Round(HardwareControl.batteryHealth, 1));
                    decimal fullWh = Math.Round((decimal)HardwareControl.fullCapacity / 1000m, 1);
                    charge = $"Health: {healthPct}% ({fullWh} Wh)";
                }
                else
                {
                    charge = Properties.Strings.BatteryCharge + ": " + HardwareControl.batteryCharge;
                }
            }

            string trayBattery = "";
            if (HardwareControl.batteryRate < 0)
            {
                string watts = Math.Round(-(decimal)HardwareControl.batteryRate, 1).ToString() + "W";
                battery = pctPrefix + Properties.Strings.Discharging + ": " + watts + timeSuffix;
                trayBattery = (HardwareControl.batteryCapacity > 0 ? Math.Round((decimal)HardwareControl.batteryCapacity, 0) + "% " : "") + "-" + watts + timeSuffix;
            }
            else if (HardwareControl.batteryRate > 0)
            {
                string watts = "+" + Math.Round((decimal)HardwareControl.batteryRate, 1).ToString() + "W";
                battery = pctPrefix + Properties.Strings.Charging + ": " + watts + timeSuffix;
                trayBattery = (HardwareControl.batteryCapacity > 0 ? Math.Round((decimal)HardwareControl.batteryCapacity, 0) + "% " : "") + watts + timeSuffix;
            }
            else if (HardwareControl.batteryCapacity > 0)
            {
                if (BatteryControl.chargePaused)
                    battery = pctPrefix + "AC Bypass (Paused)";
                else if (BatteryControl.isSmartHoldActive)
                    battery = pctPrefix + $"Smart Hold (<{BatteryControl.smartChargeMin}%)";
                else
                    battery = pctPrefix + "AC Bypass (0.0W)";
                trayBattery = battery;
            }


            bool isXgm = HardwareControl.IsXGConnectedCached();

            string cpuTempStr = HardwareControl.cpuTemp > 0 ? TempHelper.FormatTemp((double)HardwareControl.cpuTemp) : "";
            string cpuFanStr = HardwareControl.cpuFan is not null ? HardwareControl.cpuFan : "";

            string gpuTempStr = HardwareControl.gpuTemp > 0 ? TempHelper.FormatTemp((double)HardwareControl.gpuTemp) : "";
            string gpuFanStr = HardwareControl.gpuFan is not null ? HardwareControl.gpuFan : "";

            string xgmTempStr = HardwareControl.xgmTemp > 0 ? TempHelper.FormatTemp((double)HardwareControl.xgmTemp) : "";
            if (HardwareControl.xgmHotspotTemp is not null && HardwareControl.xgmHotspotTemp > 0)
                xgmTempStr += "/" + Math.Round((double)HardwareControl.xgmHotspotTemp) + "°C";
            string xgmFanStr = HardwareControl.xgmFan is not null ? HardwareControl.xgmFan : "";

            string trayTip = "CPU: " + (cpuTempStr.Length > 0 ? cpuTempStr : "--") + (cpuFanStr.Length > 0 ? " " + cpuFanStr : "");
            if (gpuTempStr.Length > 0 || gpuFanStr.Length > 0)
                trayTip += "\nGPU: " + (gpuTempStr.Length > 0 ? gpuTempStr : "--") + (gpuFanStr.Length > 0 ? " " + gpuFanStr : "");
            
            string midTempStr = HardwareControl.midTemp > 0 ? TempHelper.FormatTemp((double)HardwareControl.midTemp) : "";
            if (HardwareControl.midFan is not null)
                trayTip += "\nMid: " + (midTempStr.Length > 0 ? midTempStr : "--") + " " + HardwareControl.midFan;
                
            if (isXgm && (xgmTempStr.Length > 0 || xgmFanStr.Length > 0))
                trayTip += "\nXGM: " + (xgmTempStr.Length > 0 ? xgmTempStr : "--") + (xgmFanStr.Length > 0 ? " " + xgmFanStr : "");
            if (trayBattery.Length > 0)
                trayTip += "\nBat: " + trayBattery;
            if (trayTip.Length > 127)
                trayTip = trayTip.Substring(0, 127);
            
            if (Program.settingsForm.IsHandleCreated)
                Program.settingsForm.BeginInvoke(delegate
                {
                    FlowFeaturesHelper.RecordSensorSampleAndUpdate();
                    if (Program.trayIcon is not null && Program.trayIcon.Text != trayTip)
                        Program.trayIcon.Text = trayTip;

                    // Zero background UI overhead when main window and Fans & Power window are hidden
                    bool fansVisible = fansForm != null && !fansForm.IsDisposed && fansForm.Visible;
                    if (!Visible && !fansVisible)
                        return;

                    if (Visible)
                    {
                        if (DateTimeOffset.Now.ToUnixTimeMilliseconds() - lastPeripheralCheck > 30000)
                        {
                            lastPeripheralCheck = DateTimeOffset.Now.ToUnixTimeMilliseconds();
                            _ = Task.Run((Action)PeripheralsProvider.RefreshBatteryForAllDevices);
                        }
                        if (buttonXGM.Visible != isXgm)
                        {
                            VisualizeXGM();
                        }
                    }

                    string cpuHeader = "CPU: " + (cpuTempStr.Length > 0 ? cpuTempStr : "--") + (cpuFanStr.Length > 0 ? " " + cpuFanStr : "");
                    SetLabelText(labelCPUFan, cpuHeader);
                    Color cpuColor = HardwareControl.cpuTemp >= 85 ? colorTurbo
                                   : HardwareControl.cpuTemp >= 75 ? colorCustom
                                   : foreMain;
                    if (labelCPUFan.ForeColor != cpuColor) labelCPUFan.ForeColor = cpuColor;

                    string gpuHeader;
                    if (HardwareControl.gpuTemp > 0 || HardwareControl.gpuFan is not null)
                    {
                        gpuHeader = "GPU: " + (gpuTempStr.Length > 0 ? gpuTempStr : "--") + (gpuFanStr.Length > 0 ? " " + gpuFanStr : "");
                    }
                    else
                    {
                        gpuHeader = AppConfig.Get("gpu_mode") == AsusACPI.GPUModeEco ? "GPU: Off (Eco)" : "GPU: --";
                    }
                    SetLabelText(labelGPUFan, gpuHeader);
                    Color gpuColor = HardwareControl.gpuTemp >= 85 ? colorTurbo
                                   : HardwareControl.gpuTemp >= 75 ? colorCustom
                                   : foreMain;
                    if (labelGPUFan.ForeColor != gpuColor) labelGPUFan.ForeColor = gpuColor;

                    if (HardwareControl.ramUsedMb > 0)
                    {
                        string fanTip = $"System RAM: {HardwareControl.ramUsedMb / 1024.0:F1} GB used ({HardwareControl.ramUsage}%)  |  Left-click: Toggle Fan RPM / %  |  Right-click: Trim Standby RAM";
                        if (toolTip.GetToolTip(labelCPUFan) != fanTip)
                        {
                            toolTip.SetToolTip(labelCPUFan, fanTip);
                            toolTip.SetToolTip(labelGPUFan, fanTip);
                            toolTip.SetToolTip(labelMidFan, fanTip);
                        }
                    }

                    string midHeader = "";
                    if (AppConfig.IsMidFan() || HardwareControl.midFan is not null)
                    {
                        string midFanStr = HardwareControl.midFan ?? (FanSensorControl.fanRpm ? "0RPM" : "0%");
                        midHeader = "Mid: " + (midTempStr.Length > 0 ? midTempStr + " " : "") + midFanStr;
                        if (!labelMidFan.Visible) labelMidFan.Visible = true;
                    }
                    SetLabelText(labelMidFan, midHeader);

                    string xgmHeader = "";
                    if (isXgm)
                    {
                        xgmHeader = "XGM: " + (xgmTempStr.Length > 0 ? xgmTempStr : "--") + (xgmFanStr.Length > 0 ? " " + xgmFanStr : "");
                        if (!labelXGMFan.Visible) labelXGMFan.Visible = true;
                    }
                    else
                    {
                        if (labelXGMFan.Visible) labelXGMFan.Visible = false;
                    }
                    SetLabelText(labelXGMFan, xgmHeader);

                    SetLabelText(labelBattery, battery);
                    if (HardwareControl.batteryCapacity > 0)
                    {
                        Color batColor;
                        if (HardwareControl.batteryRate < 0)
                        {
                            decimal absRate = Math.Abs((decimal)HardwareControl.batteryRate);
                            batColor = absRate < 12m ? colorEco : (absRate <= 25m ? colorStandard : colorTurbo);
                        }
                        else if (HardwareControl.batteryRate > 0)
                        {
                            batColor = colorStandard;
                        }
                        else
                        {
                            batColor = colorEco;
                        }
                        if (labelBattery.ForeColor != batColor) labelBattery.ForeColor = batColor;
                    }
                    UpdateScreenHeaderLabel();
                    if (Visible && PowerNative.KeepAwakeExpiresAt.HasValue) VisualiseMicAndPowerSaver();
                    if (!batteryMouseOver && !batteryFullMouseOver) SetLabelText(labelCharge, charge);
                    if (!string.IsNullOrEmpty(HardwareControl.batteryHealthStr))
                    {
                        string richBatTip = HardwareControl.batteryHealthStr + "\n" + BatterySessionTracker.GetSparklineSummaryLine1() + " • " + BatterySessionTracker.GetSparklineSummaryLine2() + " (Click for Battery Health & Telemetry)";
                        if (toolTip.GetToolTip(labelBattery) != richBatTip)
                        {
                            toolTip.SetToolTip(labelBatteryTitle, richBatTip);
                            toolTip.SetToolTip(labelBattery, richBatTip);
                        }
                    }

                    if (_mainSparkline != null && _mainSparkline.Visible)
                        _mainSparkline.Invalidate();

                    if (fansForm != null && !fansForm.IsDisposed && fansForm.Visible)
                        fansForm.UpdateSensors();
                });
        }

        public void LabelFansResult(string text)
        {
            if (fansForm != null && !fansForm.IsDisposed && fansForm.Text != "")
                fansForm.LabelFansResult(text);
        }

        public void ToggleOverlay(bool fromHotkey = false)
        {
            bool enable = !AppConfig.IsOverlay();
            AppConfig.Set("overlay", enable ? 1 : 0);
            Logger.WriteLine("Overlay " + (enable ? "On" : "Off") + (AppConfig.IsOverlayGameOnly() ? " (game only)" : ""));
            if (enable)
                Program.hardwareOverlay?.StartOverlay();
            else
                Program.hardwareOverlay?.StopOverlay();

            VisualiseOverlay();

            if (fromHotkey && AppConfig.IsOverlayGameOnly())
                Program.toast.RunToast(Properties.Strings.Overlay + " " + (enable ? Properties.Strings.On : Properties.Strings.Off));

            SetContextMenu();
        }

        public void ToggleOverlayGameOnly()
        {
            AppConfig.Set("overlay_game_only", AppConfig.IsOverlayGameOnly() ? 0 : 1);
            if (AppConfig.IsOverlay())
            {
                Program.hardwareOverlay?.StopOverlay();
                Program.hardwareOverlay?.StartOverlay();
            }
            SetContextMenu();
        }

        public void ShowMode(int mode)
        {
            if (InvokeRequired)
                Invoke(delegate
                {
                    VisualiseMode(mode);
                });
            else
                VisualiseMode(mode);
        }

        protected void VisualiseMode(int mode)
        {
            buttonSilent.Activated = false;
            buttonBalanced.Activated = false;
            buttonTurbo.Activated = false;
            buttonFans.Activated = false;

            switch (mode)
            {
                case AsusACPI.PerformanceSilent:
                    buttonSilent.Activated = true;
                    break;
                case AsusACPI.PerformanceTurbo:
                    buttonTurbo.Activated = true;
                    break;
                case AsusACPI.PerformanceBalanced:
                    buttonBalanced.Activated = true;
                    break;
                default:
                    buttonFans.Activated = true;
                    buttonFans.BorderColor = Modes.GetBase(mode) switch
                    {
                        AsusACPI.PerformanceSilent => colorEco,
                        AsusACPI.PerformanceTurbo => colorTurbo,
                        AsusACPI.PerformanceFullSpeed => Color.Orange,
                        _ => colorStandard,
                    };
                    break;
            }

            foreach (var item in contextMenuStrip.Items)
            {
                if (item is ToolStripMenuItem menuItem && menuItem.Tag is not null)
                {
                    menuItem.Checked = ((int)menuItem.Tag == mode);
                }
            }
        }


        public void SetModeLabel(string modeText)
        {
            if (InvokeRequired)
            {
                Invoke(delegate
                {
                    labelPerf.Text = modeText;
                    panelPerformance.AccessibleName = labelPerf.Text;
                });
            }
            else
            {
                labelPerf.Text = modeText;
                panelPerformance.AccessibleName = labelPerf.Text;
            }

        }



        public void VisualizeXGM(int GPUMode = -1)
        {
            Task.Run(() =>
            {
                bool connected = Program.acpi.IsXGConnected() || XGM.IsConnected();
                int activated = connected ? Program.acpi.DeviceGet(AsusACPI.GPUXG) : -1;
                if (IsHandleCreated)
                    BeginInvoke(() => VisualizeXGM(connected, activated, GPUMode));
            });
        }

        void VisualizeXGM(bool connected, int activated, int GPUMode)
        {
            buttonXGM.Visible = connected;
            buttonXGM.Enabled = connected;

            if (!AppConfig.IsAlly() && isGpuSection)
            {
                if (connected || !isEcoGpu)
                    tableGPU.ColumnCount = 5;
                else
                    tableGPU.ColumnCount = (!isEcoGpu || !isMuxGpu) ? 3 : 4;
            }

            if (!connected)
            {
                ButtonEnabled(buttonXGM, false);
                return;
            }

            if (GPUMode != -1)
                ButtonEnabled(buttonXGM, true);


            Logger.WriteLine("XGM Activated flag: " + activated);

            buttonXGM.Activated = activated == 1;

            if (activated == 1)
            {
                ButtonEnabled(buttonOptimized, false);
                ButtonEnabled(buttonEco, false);
                ButtonEnabled(buttonStandard, false);
                ButtonEnabled(buttonUltimate, false);
            }
            else
            {
                ButtonEnabled(buttonOptimized, true);
                ButtonEnabled(buttonEco, true);
                ButtonEnabled(buttonStandard, true);
                ButtonEnabled(buttonUltimate, true);
            }

        }

        public void VisualiseGPUButtons(bool eco = true, bool ultimate = true)
        {
            if (InvokeRequired) { Invoke(() => VisualiseGPUButtons(eco, ultimate)); return; }
            isMuxGpu = ultimate;
            isEcoGpu = eco;

            if (!eco)
            {
                menuEco.Visible = buttonEco.Visible = false;
                menuOptimized.Visible = buttonOptimized.Visible = false;
                buttonStopGPU.Visible = true;
                tableGPU.ColumnCount = 5;
            }
            else
            {
                buttonStopGPU.Visible = false;
            }

            if (!ultimate)
            {
                menuUltimate.Visible = buttonUltimate.Visible = false;
                if (!buttonXGM.Visible && isEcoGpu)
                    tableGPU.ColumnCount = 3;
            }
        }

        private TableLayoutPanel? _tableVramMain;
        private GHelper.UI.RButton[]? _vramPresetButtons;
        private GHelper.UI.RComboBox? _comboVramMain;
        private int[] _vramMainOptions = [];
        private int _vramMainUnitMb = 512;
        private bool _suppressVramMainCombo = false;

        public void ApplyVramOptionWithPrompt(int vOpt, int unitMb)
        {
            Program.acpi.SetFlowZ13VramMem(vOpt, unitMb);
            RefreshVramUI();
            if (extraForm != null && !extraForm.IsDisposed) extraForm.InitVramMem();

            int totalRamGb = Program.acpi.DetectFlowZ13TotalRamGb();
            string vramLabel = AsusACPI.FormatVramOptionLabel(vOpt, unitMb, totalRamGb, compact: true);
            Program.toast?.RunToast($"VRAM Allocation: {vramLabel} (Applied Live)");

            Task.Run(() =>
            {
                try { HardwareControl.RecreateGpuControl(); } catch { }
            });

            if (Control.ModifierKeys == Keys.Control)
            {
                DialogResult dialogResult = MessageBox.Show(Properties.Strings.AlertAPUMemoryRestart, Properties.Strings.AlertAPUMemoryRestartTitle, MessageBoxButtons.YesNo);
                if (dialogResult == DialogResult.Yes)
                {
                    Process.Start(new ProcessStartInfo("shutdown", "/r /t 1") { CreateNoWindow = true, UseShellExecute = false });
                }
            }
        }

        private void CycleZ13RamTierProfile()
        {
            int cur = AppConfig.Get("z13_ram_tier", 0);
            int next = cur switch
            {
                0 => 32,
                32 => 64,
                64 => 128,
                _ => 0
            };
            AppConfig.Set("z13_ram_tier", next);
            RefreshVramUI();
            if (extraForm != null && !extraForm.IsDisposed) extraForm.InitVramMem();
            string tierMsg = next == 0
                ? $"Flow Z13 RAM Profile: Auto-Detect ({Program.acpi.DetectFlowZ13TotalRamGb()}GB)"
                : $"Flow Z13 RAM Profile: {next}GB Presets";
            Program.toast?.RunToast(tierMsg);
        }

        public void RefreshVramUI()
        {
            if (InvokeRequired) { BeginInvoke(RefreshVramUI); return; }
            if (!PawnIO.CpuInfo.IsAMD) return;

            _vramMainOptions = Program.acpi.GetFlowZ13VramOptions(out _vramMainUnitMb, out int totalRamGb);
            if (_vramMainOptions.Length == 0) return;

            if (_tableVramMain == null)
            {
                int rowHeight = Math.Max(34, tableScreen.Height);
                _tableVramMain = new TableLayoutPanel
                {
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Dock = DockStyle.Top,
                    ColumnCount = 4,
                    RowCount = 1,
                    Margin = tableScreen.Margin,
                    Padding = tableScreen.Padding,
                    Name = "tableVramMain"
                };
                _tableVramMain.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
                _tableVramMain.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
                _tableVramMain.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
                _tableVramMain.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
                _tableVramMain.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));

                _vramPresetButtons = new GHelper.UI.RButton[3];
                for (int i = 0; i < 3; i++)
                {
                    var btn = new GHelper.UI.RButton
                    {
                        Dock = DockStyle.Fill,
                        Margin = buttonScreenAuto.Margin,
                        BorderRadius = 5,
                        Secondary = false,
                        FlatStyle = FlatStyle.Flat,
                        UseVisualStyleBackColor = false,
                        Text = "VRAM"
                    };
                    btn.FlatAppearance.BorderSize = 0;
                    btn.Click += (s, e) =>
                    {
                        if (btn.Tag is int targetOpt)
                            ApplyVramOptionWithPrompt(targetOpt, _vramMainUnitMb);
                    };
                    btn.MouseDown += (s, e) =>
                    {
                        if (e.Button == MouseButtons.Right)
                            CycleZ13RamTierProfile();
                    };
                    _vramPresetButtons[i] = btn;
                    _tableVramMain.Controls.Add(btn, i, 0);
                }

                _comboVramMain = new GHelper.UI.RComboBox
                {
                    Dock = DockStyle.Fill,
                    Margin = buttonScreenAuto.Margin,
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    FlatStyle = FlatStyle.Flat,
                    Font = comboKeyboard.Font,
                    BackColor = RForm.buttonMain,
                    ForeColor = RForm.foreMain,
                    BorderColor = RForm.borderMain,
                    ButtonColor = RForm.buttonMain,
                    ArrowColor = RForm.foreMain
                };
                _comboVramMain.SelectionChangeCommitted += (s, e) =>
                {
                    if (_suppressVramMainCombo) return;
                    int idx = _comboVramMain.SelectedIndex;
                    if (idx >= 0 && idx < _vramMainOptions.Length)
                        ApplyVramOptionWithPrompt(_vramMainOptions[idx], _vramMainUnitMb);
                };
                _tableVramMain.Controls.Add(_comboVramMain, 3, 0);

                panelGPU.Controls.Add(_tableVramMain);
                panelGPU.Controls.SetChildIndex(_tableVramMain, 0);
                labelGPU.Click += (s, e) =>
                {
                    int cur = Program.acpi.GetVramMem();
                    int boot = Program.acpi.GetBootVramMem();
                    if (cur != boot && !(cur == 224 && boot == 192))
                    {
                        DialogResult dialogResult = MessageBox.Show(
                            Properties.Strings.AlertAPUMemoryRestart,
                            Properties.Strings.AlertAPUMemoryRestartTitle,
                            MessageBoxButtons.YesNo);
                        if (dialogResult == DialogResult.Yes)
                        {
                            Process.Start(new ProcessStartInfo("shutdown", "/r /t 1") { CreateNoWindow = true, UseShellExecute = false });
                        }
                    }
                };
                InitTheme(setDPI: false, forceAdjust: true);
            }

            int curVram = Program.acpi.GetVramMem();
            int bootVram = Program.acpi.GetBootVramMem();

            int[] quickPresets = AsusACPI.GetFlowZ13QuickVramPresets(_vramMainUnitMb, totalRamGb);
            if (_vramPresetButtons != null)
            {
                for (int i = 0; i < _vramPresetButtons.Length && i < quickPresets.Length; i++)
                {
                    int optVal = quickPresets[i];
                    var btn = _vramPresetButtons[i];
                    btn.Tag = optVal;
                    btn.Text = AsusACPI.FormatVramOptionLabel(optVal, _vramMainUnitMb, totalRamGb, compact: true);
                    btn.Activated = (curVram == optVal);
                    btn.BorderColor = i == 0 ? colorEco : colorStandard;
                    string fullDesc = AsusACPI.FormatVramOptionLabel(optVal, _vramMainUnitMb, totalRamGb, compact: false);
                    toolTip.SetToolTip(btn, $"Left-click: Apply {fullDesc} (Live Registry & WDDM Pool — No Reboot Required)\nCtrl+Click: Apply & Reboot Now (updates BIOS physical Task Manager carve-out)\nRight-click: Cycle Flow Z13 RAM Profile (Auto / 32GB / 64GB / 128GB)");
                    btn.Invalidate();
                }
            }

            if (_comboVramMain != null)
            {
                // Re-apply theme colors so the combo always matches the preset buttons
                _comboVramMain.BackColor = RForm.buttonMain;
                _comboVramMain.ForeColor = RForm.foreMain;
                _comboVramMain.ButtonColor = RForm.buttonMain;
                _comboVramMain.ArrowColor = RForm.foreMain;

                _suppressVramMainCombo = true;
                _comboVramMain.Items.Clear();
                foreach (int opt in _vramMainOptions)
                    _comboVramMain.Items.Add(AsusACPI.FormatVramOptionLabel(opt, _vramMainUnitMb, totalRamGb, compact: true));
                int selIdx = Array.IndexOf(_vramMainOptions, curVram);
                _comboVramMain.SelectedIndex = selIdx >= 0 ? selIdx : 0;
                _comboVramMain.BorderColor = selIdx >= 0 ? colorStandard : RForm.borderMain;
                toolTip.SetToolTip(_comboVramMain, $"Select any VRAM allocation for {totalRamGb}GB Flow Z13 (Applied Live — up to {(totalRamGb >= 128 ? "112 GB" : totalRamGb >= 64 ? "48 GB" : "24 GB")})");
                _suppressVramMainCombo = false;
            }

            if (!isGpuSection)
            {
                string activeVramText = AsusACPI.FormatVramOptionLabel(curVram, _vramMainUnitMb, totalRamGb, compact: true);
                bool pendingBootSync = curVram != bootVram && !(curVram == 224 && bootVram == 192);
                if (pendingBootSync)
                {
                    string bootVramText = AsusACPI.FormatVramOptionLabel(bootVram, _vramMainUnitMb, totalRamGb, compact: true);
                    labelGPU.Text = $"VRAM Allocation: {activeVramText} (Live • {bootVramText} Boot UMA)";
                    labelGPU.Cursor = Cursors.Hand;
                    toolTip.SetToolTip(labelGPU, $"Live GPU registry & WDDM memory pool updated to {activeVramText}. Physical BIOS/Task Manager UMA carve-out (currently {bootVramText}) updates on next restart. Click here to restart now.");
                }
                else
                {
                    string tierOverride = AppConfig.Get("z13_ram_tier", 0) > 0 ? $"{totalRamGb}GB Profile" : $"{totalRamGb}GB RAM";
                    labelGPU.Text = $"VRAM Allocation: {activeVramText} ({tierOverride})";
                    labelGPU.Cursor = Cursors.Default;
                    toolTip.SetToolTip(labelGPU, $"Active VRAM Allocation: {activeVramText} ({tierOverride})");
                }
            }

            SetContextMenu();
        }

        public void HideGPUModes(bool gpuExists)
        {
            isGpuSection = false;

            buttonEco.Visible = false;
            buttonStandard.Visible = false;
            buttonUltimate.Visible = false;
            buttonOptimized.Visible = false;
            buttonStopGPU.Visible = gpuExists;

            tableGPU.ColumnCount = 0;
            tableGPU.Visible = gpuExists;

            bool hasVramPanel = false;
            if (PawnIO.CpuInfo.IsAMD)
            {
                int[] vramOpts = Program.acpi.GetFlowZ13VramOptions(out _, out _);
                if (vramOpts.Length > 0)
                {
                    hasVramPanel = true;
                    RefreshVramUI();
                }
            }

            SetContextMenu();

            panelGPU.Visible = gpuExists || hasVramPanel;

        }


        public void LockGPUModes(string text = null)
        {
            if (InvokeRequired) { Invoke(() => LockGPUModes(text)); return; }
            if (text is null) text = Properties.Strings.GPUMode + ": " + Properties.Strings.GPUChanging + " ...";

            ButtonEnabled(buttonOptimized, false);
            ButtonEnabled(buttonEco, false);
            ButtonEnabled(buttonStandard, false);
            ButtonEnabled(buttonUltimate, false);
            ButtonEnabled(buttonXGM, false);

            labelGPU.Text = text;
        }

        public void VisualiseGPUMode(int GPUMode = -1)
        {
            if (InvokeRequired) { Invoke(() => VisualiseGPUMode(GPUMode)); return; }

            if (toolTip.GetToolTip(pictureGPU) != (GPUModeControl.gpuError ?? ""))
            {
                pictureGPU.BackgroundImage = GPUModeControl.gpuError is null ? Properties.Resources.icons8_video_card_32 : SystemIcons.Warning.ToBitmap();
                pictureGPU.Cursor = GPUModeControl.gpuError is null ? Cursors.Default : Cursors.Hand;
                toolTip.SetToolTip(pictureGPU, GPUModeControl.gpuError);
            }

            if (AppConfig.IsAlly())
            {
                tableGPU.Visible = false;
                labelGPU.Text = "GPU";
                if (Program.acpi.IsXGConnected())
                {
                    tableAMD.Controls.Add(buttonXGM, 1, 0);
                    VisualizeXGM();
                }
                VisualiseIcon();
                return;
            }

            ButtonEnabled(buttonOptimized, true);
            ButtonEnabled(buttonEco, true);
            ButtonEnabled(buttonStandard, true);
            ButtonEnabled(buttonUltimate, true);

            if (GPUMode == -1)
                GPUMode = AppConfig.Get("gpu_mode");

            bool GPUAuto = AppConfig.Is("gpu_auto");

            buttonEco.Activated = false;
            buttonStandard.Activated = false;
            buttonUltimate.Activated = false;
            buttonOptimized.Activated = false;

            if (!isGpuSection && _vramMainOptions.Length > 0)
            {
                VisualiseIcon();
                VisualizeXGM(GPUMode);
                return;
            }

            switch (GPUMode)
            {
                case AsusACPI.GPUModeEco:
                    buttonOptimized.BorderColor = colorEco;
                    buttonEco.Activated = !GPUAuto;
                    buttonOptimized.Activated = GPUAuto;
                    labelGPU.Text = Properties.Strings.GPUMode + ": " + Properties.Strings.GPUModeEco;
                    panelGPU.AccessibleName = Properties.Strings.GPUMode + " - " + (GPUAuto ? Properties.Strings.Optimized : Properties.Strings.EcoMode);
                    break;
                case AsusACPI.GPUModeUltimate:
                    buttonUltimate.Activated = true;
                    labelGPU.Text = Properties.Strings.GPUMode + ": " + Properties.Strings.GPUModeUltimate;
                    panelGPU.AccessibleName = Properties.Strings.GPUMode + " - " + Properties.Strings.UltimateMode;
                    break;
                default:
                    buttonOptimized.BorderColor = colorStandard;
                    buttonStandard.Activated = !GPUAuto;
                    buttonOptimized.Activated = GPUAuto;
                    labelGPU.Text = Properties.Strings.GPUMode + ": " + (AppConfig.IsAlwaysUltimate() ? Properties.Strings.GPUModeUltimate : Properties.Strings.GPUModeStandard);
                    panelGPU.AccessibleName = Properties.Strings.GPUMode + " - " + (GPUAuto ? Properties.Strings.Optimized : Properties.Strings.StandardMode);
                    break;
            }

            VisualiseIcon();
            VisualizeXGM(GPUMode);

            if (isGpuSection)
            {
                menuEco.Checked = buttonEco.Activated;
                menuStandard.Checked = buttonStandard.Activated;
                menuUltimate.Checked = buttonUltimate.Activated;
                menuOptimized.Checked = buttonOptimized.Activated;
            }

            // UI Fix for small screeens
            if (Top < 0)
            {
                labelTipGPU.Visible = false;
                labelTipScreen.Visible = false;
                Top = 5;
            }

        }


        private (int, bool, bool)? lastIcon;
        private bool isDark = CheckSystemDarkModeStatus();

        public void VisualiseIcon(bool themeChange = false, bool force = false)
        {
            if (Program.trayIcon is null) return;
            if (FlowFeaturesHelper.GetTrayMode() != TrayTelemetryMode.DefaultLogo)
            {
                FlowFeaturesHelper.UpdateLiveTrayIcon();
                return;
            }
            if (themeChange) isDark = CheckSystemDarkModeStatus();
            if (force) lastIcon = null;

            int GPUMode = AppConfig.Get("gpu_mode");
            bool bw = AppConfig.IsBWIcon();

            if (lastIcon == (GPUMode, isDark, bw)) return;
            lastIcon = (GPUMode, isDark, bw);

            Icon newIcon = GPUMode switch
            {
                AsusACPI.GPUModeEco => bw ? (isDark ? Properties.Resources.light_eco : Properties.Resources.dark_eco) : Properties.Resources.eco,
                AsusACPI.GPUModeUltimate => bw ? (isDark ? Properties.Resources.light_standard : Properties.Resources.dark_standard) : Properties.Resources.ultimate,
                _ => bw ? (isDark ? Properties.Resources.light_standard : Properties.Resources.dark_standard) : Properties.Resources.standard,
            };

            Icon? oldIcon = Program.trayIcon.Icon;
            Program.trayIcon.Icon = newIcon;
            oldIcon?.Dispose();
        }

        private void PictureGPU_Click(object? sender, EventArgs e)
        {
            if (GPUModeControl.gpuError is null) return;
            GPUModeControl.CheckGpuError();
            Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true });
        }

        private void ButtonSilent_Click(object? sender, EventArgs e)
        {
            Program.modeControl.SetPerformanceMode(AsusACPI.PerformanceSilent);
        }

        private void ButtonBalanced_Click(object? sender, EventArgs e)
        {
            Program.modeControl.SetPerformanceMode(AsusACPI.PerformanceBalanced);
        }

        private void ButtonTurbo_Click(object? sender, EventArgs e)
        {
            Program.modeControl.SetPerformanceMode(AsusACPI.PerformanceTurbo);
        }


        public void ButtonEnabled(RButton but, bool enabled)
        {
            but.Enabled = enabled;
            but.BackColor = but.Enabled ? Color.FromArgb(255, but.BackColor) : Color.FromArgb(100, but.BackColor);
        }

        public void VisualiseBatteryTitle(int limit)
        {
            string suffix = BatteryControl.chargePaused ? " (Paused)" : "";
            labelBatteryTitle.Text = Properties.Strings.BatteryChargeLimit + ": " + limit.ToString() + "%" + suffix;

            if (sliderBattery != null)
            {
                Color sliderColor = (limit <= 80 || BatteryControl.chargePaused || BatteryControl.isSmartHoldActive)
                    ? colorEco
                    : (limit <= 95 ? colorStandard : colorCustom);
                if (sliderBattery.accentColor != sliderColor)
                {
                    sliderBattery.accentColor = sliderColor;
                    sliderBattery.Invalidate();
                }
            }
        }

        public void VisualiseBattery(int limit)
        {
            if (InvokeRequired) { Invoke(() => VisualiseBattery(limit)); return; }
            VisualiseBatteryTitle(limit);
            sliderBattery.Value = limit;

            sliderBattery.AccessibleName = Properties.Strings.BatteryChargeLimit + ": " + limit.ToString() + "%";

            VisualiseBatteryFull();
            VisualiseBatteryOptions();
        }

        public void VisualiseBatteryOptions()
        {
            if (InvokeRequired) { Invoke(VisualiseBatteryOptions); return; }
            if (buttonPauseCharge == null) return;

            buttonPauseCharge.Text = "Pause";
            buttonPauseCharge.Activated = BatteryControl.chargePaused;
            if (buttonSmartCharge != null)
            {
                buttonSmartCharge.Activated = BatteryControl.smartCharge;
                buttonSmartCharge.Text = $"Smart <{BatteryControl.smartChargeMin}%";
                buttonSmartCharge.BorderColor = BatteryControl.isSmartHoldActive ? colorEco : colorStandard;
            }
            if (TravelMode.IsActive)
            {
                buttonBatteryBoost.Activated = true;
                buttonBatteryBoost.BorderColor = colorStandard;
                buttonBatteryBoost.Text = "Travel";
            }
            else
            {
                buttonBatteryBoost.Activated = AppConfig.Is("limit_cpu_boost_battery");
                buttonBatteryBoost.BorderColor = colorEco;
                buttonBatteryBoost.Text = "No Boost";
            }
            if (ScreenControl.IsMiniledSupported())
            {
                buttonBatteryMiniled.Text = "1-Zone Bat";
                buttonBatteryMiniled.Activated = AppConfig.Is("auto_miniled");
                toolTip.SetToolTip(buttonBatteryMiniled, "Automatically switch Mini-LED to Single-Zone on battery (saves 4–6W) and Multi-Zone on AC");
            }
            else
            {
                buttonBatteryMiniled.Text = "No RGB Bat";
                buttonBatteryMiniled.Activated = AppConfig.Is("rgb_battery_off");
                toolTip.SetToolTip(buttonBatteryMiniled, "Automatically disable Keyboard & Rear Window RGB lighting on battery to save power, and restore on AC");
            }
            buttonBatteryHDR.Text = "No HDR Bat";
            buttonBatteryHDR.Activated = AppConfig.Is("hdr_battery_off");
            VisualiseBatteryTitle(sliderBattery.Value);
        }

        private TouchPenMode? _cachedTouchPenMode;
        private bool _touchStatusChecked;

        public void SyncTouchPenMode(TouchPenMode mode)
        {
            _cachedTouchPenMode = mode;
            if (IsHandleCreated)
            {
                BeginInvoke(() => UpdateTouchButtonDisplay(mode));
            }
        }

        private void ApplyTouchPenModeUI(TouchPenMode nextMode)
        {
            _cachedTouchPenMode = nextMode;
            UpdateTouchButtonDisplay(nextMode);
            string toastMsg = nextMode switch
            {
                TouchPenMode.TouchAndPen => "Touchscreen + Pen: On",
                TouchPenMode.PenOnly => "Pen Only Mode (Touch Off for Palm Rejection)",
                _ => "Touchscreen + Pen: Off"
            };
            Program.toast.RunToast(toastMsg, ToastIcon.Touchpad);
            Task.Run(() =>
            {
                TouchscreenHelper.SetMode(nextMode);
                _cachedTouchPenMode = TouchscreenHelper.GetMode();
                if (IsHandleCreated)
                    BeginInvoke(() => VisualiseScreenSwitches(ScreenCCD.GetHDRStatus()));
            });
        }

        private void UpdateTouchButtonDisplay(TouchPenMode mode)
        {
            buttonTouchscreen.Visible = true;
            switch (mode)
            {
                case TouchPenMode.TouchAndPen:
                    buttonTouchscreen.Text = "Touch";
                    buttonTouchscreen.BorderColor = colorEco;
                    buttonTouchscreen.Activated = true;
                    break;
                case TouchPenMode.PenOnly:
                    buttonTouchscreen.Text = "Pen Only";
                    buttonTouchscreen.BorderColor = colorStandard;
                    buttonTouchscreen.Activated = true;
                    break;
                default:
                    buttonTouchscreen.Text = "Touch";
                    buttonTouchscreen.BorderColor = colorEco;
                    buttonTouchscreen.Activated = false;
                    break;
            }
        }

        public void VisualiseRotation()
        {
            if (InvokeRequired) { Invoke(VisualiseRotation); return; }
            if (buttonRotation == null) return;

            bool unlocked = AutoRotationControl.IsEnabled();
            int orient = AutoRotationControl.GetOrientation();
            bool autoTablet = AppConfig.Get("auto_tablet_rotation", 1) == 1;
            buttonRotation.Activated = (orient != AutoRotationControl.DMDO_DEFAULT) || unlocked;
            buttonRotation.BorderColor = (orient != AutoRotationControl.DMDO_DEFAULT) ? colorEco : (autoTablet ? colorStandard : colorGray);
            buttonRotation.Text = AutoRotationControl.GetShortButtonText();
        }

        public void VisualiseScreenSwitches(bool hdr)
        {
            if (InvokeRequired) { Invoke(() => VisualiseScreenSwitches(hdr)); return; }
            if (buttonHDR == null) return;

            bool autoHdr = ScreenCCD.GetAutoHDR();
            buttonHDR.Text = (hdr && autoHdr) ? "HDR + Auto"
                           : hdr ? "HDR: On"
                           : autoHdr ? "Auto HDR"
                           : "HDR";
            buttonHDR.Activated = hdr || autoHdr;
            buttonHDR.BorderColor = hdr ? colorTurbo : colorStandard;

            VisualiseRotation();

            if (!_touchStatusChecked)
            {
                _touchStatusChecked = true;
                Task.Run(() =>
                {
                    _cachedTouchPenMode = TouchscreenHelper.GetMode();
                    if (IsHandleCreated)
                        BeginInvoke(() => VisualiseScreenSwitches(ScreenCCD.GetHDRStatus()));
                });
            }

            if (_cachedTouchPenMode.HasValue)
            {
                UpdateTouchButtonDisplay(_cachedTouchPenMode.Value);
            }
            else
            {
                buttonTouchscreen.Text = "Touchscreen";
                buttonTouchscreen.Activated = false;
            }
        }

        public void VisualiseBatteryFull()
        {
            if (InvokeRequired) { Invoke(VisualiseBatteryFull); return; }
            if (BatteryControl.chargeFull)
            {
                buttonBatteryFull.BackColor = colorStandard;
                buttonBatteryFull.ForeColor = SystemColors.ControlLightLight;
                buttonBatteryFull.AccessibleName = Properties.Strings.BatteryChargeLimit + "100% on";
            }
            else
            {
                buttonBatteryFull.BackColor = buttonSecond;
                buttonBatteryFull.ForeColor = SystemColors.ControlDark;
                buttonBatteryFull.AccessibleName = Properties.Strings.BatteryChargeLimit + "100% off";
            }

        }


        public void UpdateKeyboardLabel()
        {
            string suffix = PeripheralsProvider.IsAuraSync ? " +" : "";
            if (AppConfig.IsZ13() && !AsusHid.IsKeyboardConnected())
                suffix += " (Detached)";
            labelKeyboard.Text = Properties.Strings.LaptopKeyboard + suffix;
            UpdateRearBrightnessButton();
        }

        public void VisualizePeripherals()
        {
            if (!PeripheralsProvider.IsAnyPeripheralConnect())
            {
                panelPeripherals.Visible = false;
                return;
            }

            Button[] buttons = new Button[] { buttonPeripheral1, buttonPeripheral2, buttonPeripheral3 };

            //we only support 4 devces for now. Who has more than 4 mice connected to the same PC anyways....
            List<IPeripheral> lp = PeripheralsProvider.AllPeripherals();

            for (int i = 0; i < lp.Count && i < buttons.Length; ++i)
            {
                IPeripheral m = lp.ElementAt(i);
                Button b = buttons[i];

                string id = m.GetDisplayName();
                bool ready = m.IsDeviceReady;
                bool hasBat = m.HasBattery();
                bool charging = ready && hasBat && m.Charging;
                int level = (ready && hasBat) ? Math.Min(5, (m.Battery + 10) / 20) : -1;
                bool showPercent = AppConfig.Is("mouse_battery") && ready && hasBat;
                int cacheBattery = showPercent ? m.Battery : -1;
                var state = (id, ready, charging, level, cacheBattery, b.ForeColor.ToArgb());

                if (b.Tag is ValueTuple<string, bool, bool, int, int, int> prev && prev.Equals(state) && b.Visible)
                    continue;

                b.Text = showPercent ? id + "\n" + m.Battery + "%" : id;

                Image? baseIcon = m.DeviceType() switch
                {
                    PeripheralType.Mouse => Properties.Resources.icons8_maus_48,
                    PeripheralType.Keyboard => Properties.Resources.icons8_keyboard_48,
                    _ => null,
                };

                if (baseIcon is not null)
                {
                    int ih = baseIcon.Height;
                    // icon PNG may be wider than tall (baked-in right text padding); badge/bars anchor to the glyph square
                    int iw = Math.Min(baseIcon.Width, ih);
                    Image composed = ControlHelper.TintImage(baseIcon, b.ForeColor);
                    if (!ready)
                    {
                        composed = ControlHelper.OverlayBadge(composed, Properties.Resources.icons8_cancel_48, RForm.colorTurbo, iconWidth: iw, iconHeight: ih);
                    }
                    else if (hasBat)
                    {
                        if (charging)
                            composed = ControlHelper.OverlayBadge(composed, Properties.Resources.icons8_flash_48, RForm.colorEco, iconWidth: iw, iconHeight: ih);

                        Color barColor = level <= 1 ? colorTurbo
                                       : level <= 3 ? colorStandard
                                       : colorEco;
                        composed = ControlHelper.OverlayChargeBars(composed, level, 5, barColor, iconWidth: iw, iconHeight: ih);
                    }

                    b.Image = ControlHelper.ResizeImage(composed, ControlHelper.Scale);
                }

                b.Tag = state;
                b.Visible = true;
            }

            for (int i = lp.Count; i < buttons.Length; ++i)
            {
                buttons[i].Visible = false;
            }

            panelPeripherals.Visible = true;
        }

        private void ButtonPeripheral_MouseEnter(object? sender, EventArgs e)
        {
            int index = 0;
            if (sender == buttonPeripheral2) index = 1;
            if (sender == buttonPeripheral3) index = 2;
            IPeripheral iph = PeripheralsProvider.AllPeripherals().ElementAt(index);


            if (iph is null)
            {
                return;
            }

            if (!iph.IsDeviceReady)
            {
                //Refresh battery on hover if the device is marked as "Not Ready"
                iph.ReadBattery();
            }
        }

        private void ButtonPeripheral_Click(object? sender, EventArgs e)
        {
            if (mouseSettings is not null)
            {
                mouseSettings.Close();
                return;
            }

            if (keyboardSettings is not null)
            {
                keyboardSettings.Close();
                return;
            }

            int index = 0;
            if (sender == buttonPeripheral2) index = 1;
            if (sender == buttonPeripheral3) index = 2;

            IPeripheral iph = PeripheralsProvider.AllPeripherals().ElementAt(index);

            if (iph is null)
            {
                //Can only happen when the user hits the button in the exact moment a device is disconnected.
                return;
            }

            if (iph.DeviceType() == PeripheralType.Mouse)
            {
                AsusMouse? am = iph as AsusMouse;
                if (am is null || !am.IsDeviceReady)
                {
                    //Should not happen if all device classes are implemented correctly. But better safe than sorry.
                    return;
                }
                mouseSettings = new AsusMouseSettings(am);
                mouseSettings.TopMost = AppConfig.Is("topmost");
                mouseSettings.FormClosed += MouseSettings_FormClosed;
                mouseSettings.Disposed += MouseSettings_Disposed;
                if (!mouseSettings.IsDisposed)
                {
                    mouseSettings.Show();
                }
                else
                {
                    mouseSettings = null;
                }

            }

            if (iph.DeviceType() == PeripheralType.Keyboard)
            {
                AsusKeyboard? kb = iph as AsusKeyboard;
                if (kb is null || !kb.IsDeviceReady)
                {
                    return;
                }
                ShowKeyboardSettings(kb);
            }
        }

        private void ShowKeyboardSettings(AsusKeyboard kb)
        {
            AsusKeyboardSettings.RequestReopen = ShowKeyboardSettings;
            keyboardSettings = new AsusKeyboardSettings(kb);
            keyboardSettings.TopMost = AppConfig.Is("topmost");
            keyboardSettings.FormClosed += KeyboardSettings_FormClosed;
            keyboardSettings.Disposed += KeyboardSettings_Disposed;
            if (!keyboardSettings.IsDisposed)
            {
                keyboardSettings.Show();
            }
            else
            {
                keyboardSettings = null;
            }
        }

        private void KeyboardSettings_Disposed(object? sender, EventArgs e)
        {
            keyboardSettings = null;
        }

        private void KeyboardSettings_FormClosed(object? sender, FormClosedEventArgs e)
        {
            keyboardSettings = null;
        }

        private void MouseSettings_Disposed(object? sender, EventArgs e)
        {
            mouseSettings = null;
        }

        private void MouseSettings_FormClosed(object? sender, FormClosedEventArgs e)
        {
            mouseSettings = null;
        }

        public void VisualiseAudio(double level)
        {
            if (InvokeRequired) { Invoke(() => VisualiseAudio(level)); return; }
            int filledSquares = (int)Math.Round(level/2);
            string squares = new string('|', filledSquares);
            labelMatrix.Text = $"Slash Lighting: {squares}";
        }

        public void VisualiseOverlay()
        {
            if (InvokeRequired) { Invoke(VisualiseOverlay); return; }
            bool enabled = AppConfig.IsOverlay();
            buttonOverlay.Activated = enabled;
            buttonOverlay.Text = enabled ? $"{Properties.Strings.Overlay}: {Properties.Strings.On}" : Properties.Strings.Overlay;
        }

        public void VisualiseFnLock()
        {
            if (InvokeRequired) { Invoke(VisualiseFnLock); return; }
            bool fnLock = AppConfig.Is("fn_lock");
            buttonFnLock.Activated = fnLock;
            buttonFnLock.AccessibleName = fnLock ? "Fn-Lock on" : "Fn-Lock off";
        }


        private void ButtonFnLock_Click(object? sender, EventArgs e)
        {
            buttonFnLock.Activated = !buttonFnLock.Activated;
            Task.Run(() => InputDispatcher.ToggleFnLock());
        }

        public void VisualiseMicAndPowerSaver()
        {
            if (InvokeRequired) { Invoke(VisualiseMicAndPowerSaver); return; }
            if (buttonMicMute != null)
            {
                bool muted = Audio.IsMicMuted();
                buttonMicMute.Activated = !muted;
                buttonMicMute.BorderColor = muted ? colorTurbo : colorEco;
                buttonMicMute.Text = muted ? "Mic: Muted" : "Mic: On";
            }
            if (buttonPowerSaver != null)
            {
                bool saver = PowerNative.IsPowerSaverActive();
                bool awake = PowerNative.IsKeepAwake;
                string awakeShort = PowerNative.GetKeepAwakeShortLabel();
                buttonPowerSaver.Activated = saver || awake;
                buttonPowerSaver.BorderColor = awake ? colorStandard : colorEco;
                buttonPowerSaver.Text = (saver && awake) ? $"Saver + {awakeShort}"
                                      : awake ? $"Awake: {awakeShort}"
                                      : saver ? "Power Saver: On"
                                      : "Power Saver";
            }
        }

        private void ButtonMicMute_Click(object? sender, EventArgs e)
        {
            Task.Run(() =>
            {
                InputDispatcher.ToggleMic();
            });
        }

        private void ButtonPowerSaver_Click(object? sender, EventArgs e)
        {
            Task.Run(() =>
            {
                bool active = PowerNative.TogglePowerSaver();
                Program.toast.RunToast(active ? "Power Saver: On" : "Power Saver: Off", ToastIcon.Battery);
                if (IsHandleCreated) BeginInvoke(VisualiseMicAndPowerSaver);
            });
        }

    }


}






























