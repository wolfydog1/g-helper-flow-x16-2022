using GHelper.Battery;
using GHelper.Display;
using GHelper.Input;
using GHelper.Mode;
using GHelper.UI;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace GHelper.Helpers
{
    public enum TrayTelemetryMode
    {
        DefaultLogo = 0,
        CpuTemp = 1,
        BatteryWattage = 2,
        GpuTemp = 3,
        FanRpm = 4,
        RamUsage = 5,
        BatteryCapacity = 6,
        CpuPower = 7,
        MidFanRpm = 8
    }

    public enum ScenarioPreset
    {
        Gaming = 0,
        CreatorHDR = 1,
        SilentStudy = 2,
        TabletNote = 3
    }

    public static class FlowFeaturesHelper
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static IntPtr _lastCustomTrayHIcon = IntPtr.Zero;
        private static string _lastRenderedTrayText = "";
        private static Color _lastRenderedTrayColor = Color.Empty;
        private static readonly StringFormat _trayStringFormat = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        private static readonly Font _trayTopFontSmall = new("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly Font _trayTopFontLarge = new("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly Font _trayBotFont = new("Segoe UI", 8.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly SolidBrush _trayBgBrush = new(Color.FromArgb(235, 20, 22, 26));
        private static readonly SolidBrush _trayWhiteBrush = new(Color.White);

        // Snapshot for Undo Last Scenario
        private static bool _hasSnapshot = false;
        private static int _snapMode = 0;
        private static int _snapMiniled = 0;
        private static int _snapGamut = 0;
        private static TouchPenMode _snapTouch = TouchPenMode.TouchAndPen;
        private static string _activeScenarioName = "";

        public static bool HasScenarioUndo => _hasSnapshot;
        public static string ActiveScenarioName => _activeScenarioName;

        // Thermal & Battery Alert state
        private static int _highTempStreak = 0;
        private static DateTime _lastThermalAlert = DateTime.MinValue;
        private static bool _batteryTargetNotifiedThisCycle = false;
        private static float _lastBatteryPercent = -1f;

        // Rolling history for Main Window Sparkline (60 samples)
        public const int HistoryLength = 60;
        private static readonly float[] _cpuTempHist = new float[HistoryLength];
        private static readonly float[] _gpuTempHist = new float[HistoryLength];
        private static readonly float[] _batWattHist = new float[HistoryLength];
        private static int _histHead = 0;
        private static int _histCount = 0;
        private static readonly object _histLock = new();

        public static TrayTelemetryMode GetTrayMode() =>
            (TrayTelemetryMode)Math.Clamp(AppConfig.Get("tray_icon_mode", 0), 0, 8);

        public static bool NeedsBackgroundSensorPolling() =>
            GetTrayMode() != TrayTelemetryMode.DefaultLogo ||
            AppConfig.Is("thermal_alert_enabled") ||
            AppConfig.Is("battery_alert_enabled");

        public static void SetTrayMode(TrayTelemetryMode mode)
        {
            AppConfig.Set("tray_icon_mode", (int)mode);
            _lastRenderedTrayText = "";
            if (mode == TrayTelemetryMode.DefaultLogo)
            {
                Program.settingsForm?.VisualiseIcon(themeChange: true, force: true);
                CleanupCustomIcon();
            }
            else
            {
                if (SettingsForm.sensorTimer != null) SettingsForm.sensorTimer.Enabled = true;
                UpdateLiveTrayIcon();
            }
        }

        private static void CleanupCustomIcon()
        {
            if (_lastCustomTrayHIcon != IntPtr.Zero)
            {
                try { DestroyIcon(_lastCustomTrayHIcon); } catch { }
                _lastCustomTrayHIcon = IntPtr.Zero;
            }
        }

        public static void RecordSensorSampleAndUpdate()
        {
            float cpuT = HardwareControl.cpuTemp ?? 0f;
            float gpuT = HardwareControl.gpuTemp ?? 0f;
            float batW = (float)Math.Abs(HardwareControl.batteryRate ?? 0m);

            lock (_histLock)
            {
                _cpuTempHist[_histHead] = cpuT;
                _gpuTempHist[_histHead] = gpuT;
                _batWattHist[_histHead] = batW;
                _histHead = (_histHead + 1) % HistoryLength;
                if (_histCount < HistoryLength) _histCount++;
            }

            BatterySessionTracker.RecordSample();

            if (GetTrayMode() != TrayTelemetryMode.DefaultLogo)
            {
                UpdateLiveTrayIcon();
            }

            CheckSmartAlerts(cpuT, gpuT);
        }

        public static void GetHistorySnapshot(out float[] cpu, out float[] gpu, out float[] bat, out int count)
        {
            lock (_histLock)
            {
                count = _histCount;
                cpu = new float[count];
                gpu = new float[count];
                bat = new float[count];
                int start = (_histHead - count + HistoryLength) % HistoryLength;
                for (int i = 0; i < count; i++)
                {
                    int idx = (start + i) % HistoryLength;
                    cpu[i] = _cpuTempHist[idx];
                    gpu[i] = _gpuTempHist[idx];
                    bat[i] = _batWattHist[idx];
                }
            }
        }

        public static void UpdateLiveTrayIcon()
        {
            if (Program.trayIcon == null) return;
            var mode = GetTrayMode();
            if (mode == TrayTelemetryMode.DefaultLogo) return;

            string topText = "";
            string bottomText = "";
            Color accent = Color.FromArgb(58, 174, 239);

            switch (mode)
            {
                case TrayTelemetryMode.CpuTemp:
                {
                    int t = (int)Math.Round(HardwareControl.cpuTemp ?? 0);
                    topText = t > 0 ? t.ToString() : "--";
                    bottomText = "°C";
                    accent = t >= 85 ? Color.FromArgb(255, 70, 70)
                           : t >= 70 ? Color.FromArgb(255, 190, 40)
                           : Color.FromArgb(50, 225, 150);
                    break;
                }
                case TrayTelemetryMode.GpuTemp:
                {
                    int t = (int)Math.Round(HardwareControl.gpuTemp ?? 0);
                    topText = t > 0 ? t.ToString() : "--";
                    bottomText = "GPU";
                    accent = t >= 82 ? Color.FromArgb(255, 70, 70)
                           : t >= 68 ? Color.FromArgb(255, 190, 40)
                           : Color.FromArgb(60, 210, 255);
                    break;
                }
                case TrayTelemetryMode.BatteryWattage:
                {
                    decimal rate = HardwareControl.batteryRate ?? 0m;
                    int w = (int)Math.Round(Math.Abs(rate));
                    topText = w.ToString();
                    bottomText = rate > 0 ? "+W" : "W";
                    accent = rate > 0 ? Color.FromArgb(50, 230, 140)
                           : w <= 15 ? Color.FromArgb(80, 210, 255)
                           : w <= 30 ? Color.FromArgb(255, 190, 40)
                           : Color.FromArgb(255, 80, 80);
                    break;
                }
                case TrayTelemetryMode.FanRpm:
                {
                    int rpm = Math.Max(HardwareControl.cpuFanRPM ?? 0, HardwareControl.gpuFanRPM ?? 0);
                    topText = rpm > 0 ? (rpm / 1000.0).ToString("0.0") : "0";
                    bottomText = "kRPM";
                    accent = rpm >= 4800 ? Color.FromArgb(255, 90, 90)
                           : rpm >= 3200 ? Color.FromArgb(255, 195, 50)
                           : Color.FromArgb(90, 220, 170);
                    break;
                }
                case TrayTelemetryMode.RamUsage:
                {
                    int ram = HardwareControl.ramUsage ?? 0;
                    topText = ram > 0 ? ram.ToString() : "--";
                    bottomText = "RAM";
                    accent = ram >= 85 ? Color.FromArgb(255, 80, 80)
                           : ram >= 70 ? Color.FromArgb(255, 190, 40)
                           : Color.FromArgb(120, 200, 255);
                    break;
                }
                case TrayTelemetryMode.BatteryCapacity:
                {
                    int cap = (int)Math.Round(HardwareControl.batteryCapacity);
                    topText = cap > 0 ? cap.ToString() : "--";
                    bottomText = "%";
                    accent = cap <= 20 ? Color.FromArgb(255, 75, 75)
                           : cap <= 40 ? Color.FromArgb(255, 190, 40)
                           : Color.FromArgb(50, 225, 140);
                    break;
                }
                case TrayTelemetryMode.CpuPower:
                {
                    int pwr = (int)Math.Round(HardwareControl.cpuPower ?? 0);
                    topText = pwr > 0 ? pwr.ToString() : "--";
                    bottomText = "CPW";
                    accent = pwr >= 65 ? Color.FromArgb(255, 80, 80)
                           : pwr >= 45 ? Color.FromArgb(255, 190, 40)
                           : Color.FromArgb(60, 210, 255);
                    break;
                }
                case TrayTelemetryMode.MidFanRpm:
                {
                    int rpm = HardwareControl.midFanRPM ?? 0;
                    topText = rpm > 0 ? (rpm / 1000.0).ToString("0.0") : "0";
                    bottomText = "MID";
                    accent = rpm >= 4800 ? Color.FromArgb(255, 90, 90)
                           : rpm >= 3200 ? Color.FromArgb(255, 195, 50)
                           : Color.FromArgb(90, 220, 170);
                    break;
                }
            }

            string cacheKey = $"{topText}|{bottomText}";
            if (cacheKey == _lastRenderedTrayText && accent == _lastRenderedTrayColor && _lastCustomTrayHIcon != IntPtr.Zero)
                return;

            try
            {
                using var bmp = new Bitmap(32, 32);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    g.Clear(Color.Transparent);

                    using (var borderPen = new Pen(accent, 2f))
                    using (var path = RComboBox.RoundedRect(new Rectangle(1, 1, 30, 30), 6, 6))
                    {
                        g.FillPath(_trayBgBrush, path);
                        g.DrawPath(borderPen, path);
                    }

                    var topFont = topText.Length >= 3 ? _trayTopFontSmall : _trayTopFontLarge;
                    using var accentBrush = new SolidBrush(accent);

                    g.DrawString(topText, topFont, _trayWhiteBrush, new RectangleF(0, 2, 32, 18), _trayStringFormat);
                    g.DrawString(bottomText, _trayBotFont, accentBrush, new RectangleF(0, 18, 32, 12), _trayStringFormat);
                }

                IntPtr newHIcon = bmp.GetHicon();
                IntPtr oldHIcon = _lastCustomTrayHIcon;
                _lastCustomTrayHIcon = newHIcon;
                _lastRenderedTrayText = cacheKey;
                _lastRenderedTrayColor = accent;

                Program.trayIcon.Icon = Icon.FromHandle(newHIcon);
                if (oldHIcon != IntPtr.Zero)
                {
                    try { DestroyIcon(oldHIcon); } catch { }
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine("UpdateLiveTrayIcon error: " + ex.Message);
            }
        }

        private static void CheckSmartAlerts(float cpuTemp, float gpuTemp)
        {
            // 1. Thermal Alert (Optional)
            if (AppConfig.Is("thermal_alert_enabled"))
            {
                int threshold = AppConfig.Get("thermal_alert_threshold", 92);
                if (cpuTemp >= threshold || gpuTemp >= (threshold - 4))
                {
                    _highTempStreak++;
                    if (_highTempStreak >= 3 && (DateTime.Now - _lastThermalAlert).TotalMinutes >= 5)
                    {
                        _lastThermalAlert = DateTime.Now;
                        _highTempStreak = 0;
                        string msg = cpuTemp >= threshold
                            ? $"Thermal Alert: CPU at {Math.Round(cpuTemp)}°C (≥{threshold}°C)"
                            : $"Thermal Alert: GPU at {Math.Round(gpuTemp)}°C";
                        Program.toast?.RunToast(msg);
                    }
                }
                else
                {
                    _highTempStreak = 0;
                }
            }

            // 2. Battery Charge Limit Reached Alert (Optional)
            if (AppConfig.Is("battery_alert_enabled"))
            {
                bool online = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                float pct = SystemInformation.PowerStatus.BatteryLifePercent * 100f;
                int limit = BatteryControl.chargeFull ? 100 : AppConfig.Get("charge_limit", 85);

                if (!online || pct < limit - 3)
                {
                    _batteryTargetNotifiedThisCycle = false;
                }
                else if (online && !_batteryTargetNotifiedThisCycle && _lastBatteryPercent >= 0 && pct >= limit && _lastBatteryPercent <= limit)
                {
                    _batteryTargetNotifiedThisCycle = true;
                    Program.toast?.RunToast($"Battery Reached Target ({limit}%) • Ready", ToastIcon.Battery);
                }
                _lastBatteryPercent = pct;
            }
        }

        public static void ApplyScenario(ScenarioPreset preset)
        {
            // Capture undo snapshot before applying first scenario (preserve original baseline across scenario switches)
            if (!_hasSnapshot)
            {
                _snapMode = Modes.GetCurrent();
                _snapMiniled = AppConfig.Get("miniled", 1);
                _snapGamut = AppConfig.Get("gamut", (int)VisualControl.GetDefaultGamut());
                _snapTouch = TouchscreenHelper.GetMode();
                _hasSnapshot = true;
            }

            bool hasMiniled = ScreenControl.IsMiniledSupported();
            int maxHz = AppConfig.Get("max_frequency", 165);

            switch (preset)
            {
                case ScenarioPreset.Gaming:
                    _activeScenarioName = "Gaming Unleashed";
                    Program.modeControl.SetPerformanceMode(AsusACPI.PerformanceTurbo);
                    if (hasMiniled)
                    {
                        AppConfig.Set("miniled", 1);
                        ScreenControl.SetMiniled(1);
                    }
                    ScreenControl.SetScreen(frequency: ScreenControl.MAX_REFRESH, overdrive: 1);
                    VisualControl.SetGamut((int)VisualControl.GetDefaultGamut());
                    TouchscreenHelper.SetMode(TouchPenMode.TouchAndPen);
                    Program.settingsForm?.SyncTouchPenMode(TouchPenMode.TouchAndPen);
                    Program.toast?.RunToast(hasMiniled
                        ? $"Scenario: Gaming (Turbo • {maxHz}Hz • 512Z Mini-LED)"
                        : $"Scenario: Gaming (Turbo • {maxHz}Hz • Overdrive)", ToastIcon.Controller);
                    break;

                case ScenarioPreset.CreatorHDR:
                    _activeScenarioName = "HDR Creator Studio";
                    Program.modeControl.SetPerformanceMode(AsusACPI.PerformanceBalanced);
                    if (!ScreenCCD.GetHDRStatus()) ScreenCCD.SetHDRStatus(true);
                    if (hasMiniled)
                    {
                        AppConfig.Set("miniled", 1);
                        ScreenControl.SetMiniled(1);
                    }
                    ScreenControl.SetScreen(frequency: ScreenControl.MAX_REFRESH, overdrive: 1);
                    VisualControl.SetGamut((int)SplendidGamut.DCIP3);
                    Program.toast?.RunToast(hasMiniled
                        ? "Scenario: Creator (Balanced • HDR • 512Z • DCI-P3)"
                        : $"Scenario: Creator (Balanced • HDR • {maxHz}Hz • DCI-P3)", ToastIcon.BrightnessUp);
                    break;

                case ScenarioPreset.SilentStudy:
                    _activeScenarioName = "Silent Study / Eco";
                    Program.modeControl.SetPerformanceMode(AsusACPI.PerformanceSilent);
                    if (ScreenCCD.GetHDRStatus()) ScreenCCD.SetHDRStatus(false);
                    if (hasMiniled)
                    {
                        AppConfig.Set("miniled", 0);
                        ScreenControl.SetMiniled(0);
                    }
                    ScreenControl.SetScreen(frequency: ScreenControl.MIN_RATE, overdrive: 0);
                    Program.toast?.RunToast(hasMiniled
                        ? "Scenario: Silent Study (Silent • 60Hz • 1Z Clarity)"
                        : "Scenario: Silent Study (Silent • 60Hz • Eco)", ToastIcon.Battery);
                    break;

                case ScenarioPreset.TabletNote:
                    _activeScenarioName = "Tablet / Stylus Note";
                    Program.modeControl.SetPerformanceMode(AsusACPI.PerformanceSilent);
                    if (hasMiniled)
                    {
                        AppConfig.Set("miniled", 0);
                        ScreenControl.SetMiniled(0);
                    }
                    TouchscreenHelper.SetMode(TouchPenMode.PenOnly);
                    Program.settingsForm?.SyncTouchPenMode(TouchPenMode.PenOnly);
                    if (AutoRotationControl.IsSupported()) AutoRotationControl.SetAutoRotation(true);
                    Program.toast?.RunToast(hasMiniled
                        ? "Scenario: Stylus Note (Silent • Pen-Only • 1Z)"
                        : "Scenario: Stylus Note (Silent • Pen-Only • Auto-Rotate)", ToastIcon.Touchpad);
                    break;
            }

            ScreenControl.InitScreen();
            Program.settingsForm?.SetContextMenu();
        }

        public static void UndoScenario()
        {
            if (!_hasSnapshot) return;
            _hasSnapshot = false;
            _activeScenarioName = "";

            Program.modeControl.SetPerformanceMode(_snapMode);
            AppConfig.Set("miniled", _snapMiniled);
            ScreenControl.SetMiniled(_snapMiniled);
            VisualControl.SetGamut(_snapGamut);
            TouchscreenHelper.SetMode(_snapTouch);
            Program.settingsForm?.SyncTouchPenMode(_snapTouch);
            ScreenControl.AutoScreen(true);
            Program.settingsForm?.SetContextMenu();
            Program.toast?.RunToast("Scenario Reverted to Previous Settings");
        }

        public static void ExportSettingsBackup(Form? owner)
        {
            try
            {
                string configPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GHelper", "config.json");
                if (!File.Exists(configPath))
                {
                    MessageBox.Show(owner, "Configuration file not found.", "Export Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                string modelTag = AppConfig.GetModelShort().Replace(" ", "_").Replace("/", "-");
                if (string.IsNullOrWhiteSpace(modelTag)) modelTag = "ROG_Flow";

                using var sfd = new SaveFileDialog
                {
                    Title = "Export G-Helper Settings & Profiles Backup",
                    Filter = "G-Helper Backup (*.json)|*.json",
                    FileName = $"GHelper_{modelTag}_Backup_{DateTime.Now:yyyy-MM-dd}.json"
                };

                if (sfd.ShowDialog(owner) == DialogResult.OK)
                {
                    File.Copy(configPath, sfd.FileName, overwrite: true);
                    Program.toast?.RunToast("Settings Backup Exported!");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "Failed to export backup: " + ex.Message, "Export Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        public static void ImportSettingsBackup(Form? owner)
        {
            try
            {
                using var ofd = new OpenFileDialog
                {
                    Title = "Restore G-Helper Settings & Profiles Backup",
                    Filter = "G-Helper Backup (*.json)|*.json|All Files (*.*)|*.*"
                };

                if (ofd.ShowDialog(owner) != DialogResult.OK) return;

                string json = File.ReadAllText(ofd.FileName);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, object>>(json);
                if (parsed == null || parsed.Count == 0)
                {
                    MessageBox.Show(owner, "The selected file is not a valid G-Helper configuration backup.", "Restore Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                string configPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GHelper", "config.json");
                File.WriteAllText(configPath, json);
                AppConfig.Reload();

                RForm.RefreshAllThemes();
                Program.modeControl?.SetPerformanceMode();
                ScreenControl.AutoScreen(true);
                Program.settingsForm?.SetContextMenu();
                Program.toast?.RunToast("Settings Backup Restored Successfully!");
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "Failed to restore backup: " + ex.Message, "Restore Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    // =========================================================================
    // FEATURE 1: External Monitor DDC/CI Brightness Control & Sync
    // Strict constraint: ONLY visible in UI/menus when an external display is connected
    // =========================================================================
    public static class ExternalDisplayBrightness
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

        private static int _lastKnownBrightness = -1;
        private static long _lastSetTick = 0;

        /// <summary>
        /// Returns true ONLY when an external display is connected (either multiple displays active,
        /// or external display active while internal laptop panel is turned off / in clamshell mode).
        /// </summary>
        public static bool HasExternalDisplayConnected()
        {
            try
            {
                var screens = Screen.AllScreens;
                if (screens.Length > 1) return true;
                if (screens.Length == 1)
                {
                    string? internalScreen = ScreenNative.FindLaptopScreen(true);
                    if (!string.IsNullOrEmpty(internalScreen) &&
                        !string.Equals(screens[0].DeviceName, internalScreen, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static List<IntPtr> GetExternalHMonitors()
        {
            var result = new List<IntPtr>();
            string? internalDevice = null;
            try { internalDevice = ScreenNative.FindLaptopScreen(true); } catch { }

            var allMonitors = new List<(IntPtr hMon, string device, bool isPrimary)>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT rc, IntPtr data) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMon, ref mi))
                {
                    bool primary = (mi.dwFlags & 1) != 0;
                    allMonitors.Add((hMon, mi.szDevice ?? "", primary));
                }
                return true;
            }, IntPtr.Zero);

            foreach (var m in allMonitors)
            {
                if (!string.IsNullOrEmpty(internalDevice))
                {
                    if (!string.Equals(m.device, internalDevice, StringComparison.OrdinalIgnoreCase))
                        result.Add(m.hMon);
                }
                else if (allMonitors.Count > 1 && !m.isPrimary)
                {
                    result.Add(m.hMon);
                }
            }

            if (result.Count == 0 && allMonitors.Count > 1)
            {
                foreach (var m in allMonitors)
                {
                    if (!m.isPrimary) result.Add(m.hMon);
                }
            }

            return result;
        }

        public static int Get()
        {
            if (!HasExternalDisplayConnected()) return -1;
            if (Environment.TickCount64 - _lastSetTick < 1200 && _lastKnownBrightness >= 0)
                return _lastKnownBrightness;

            try
            {
                foreach (IntPtr hMon in GetExternalHMonitors())
                {
                    if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) || count == 0)
                        continue;

                    var phys = new PHYSICAL_MONITOR[count];
                    if (GetPhysicalMonitorsFromHMONITOR(hMon, count, phys))
                    {
                        try
                        {
                            for (int i = 0; i < count; i++)
                            {
                                if (GetMonitorBrightness(phys[i].hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
                                {
                                    int pct = (int)Math.Round((double)(cur - min) / (max - min) * 100.0);
                                    _lastKnownBrightness = Math.Clamp(pct, 0, 100);
                                    return _lastKnownBrightness;
                                }
                            }
                        }
                        finally
                        {
                            DestroyPhysicalMonitors(count, phys);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ExternalDisplayBrightness.Get error: " + ex.Message);
            }

            return _lastKnownBrightness >= 0 ? _lastKnownBrightness : AppConfig.Get("ext_brightness", 80);
        }

        public static bool Set(int percent)
        {
            if (!HasExternalDisplayConnected()) return false;
            percent = Math.Clamp(percent, 0, 100);
            _lastKnownBrightness = percent;
            _lastSetTick = Environment.TickCount64;
            AppConfig.Set("ext_brightness", percent);

            bool anySuccess = false;
            try
            {
                foreach (IntPtr hMon in GetExternalHMonitors())
                {
                    if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) || count == 0)
                        continue;

                    var phys = new PHYSICAL_MONITOR[count];
                    if (GetPhysicalMonitorsFromHMONITOR(hMon, count, phys))
                    {
                        try
                        {
                            for (int i = 0; i < count; i++)
                            {
                                uint min = 0, cur = 0, max = 100;
                                GetMonitorBrightness(phys[i].hPhysicalMonitor, out min, out cur, out max);
                                if (max <= min) { min = 0; max = 100; }
                                uint target = (uint)Math.Round(min + (percent / 100.0) * (max - min));
                                if (SetMonitorBrightness(phys[i].hPhysicalMonitor, target))
                                {
                                    anySuccess = true;
                                }
                            }
                        }
                        finally
                        {
                            DestroyPhysicalMonitors(count, phys);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ExternalDisplayBrightness.Set error: " + ex.Message);
            }
            return anySuccess;
        }

        public static void SetAsync(int percent)
        {
            int target = Math.Clamp(percent, 0, 100);
            _lastKnownBrightness = target;
            _lastSetTick = Environment.TickCount64;
            Task.Run(() => Set(target));
        }
    }

    // =========================================================================
    // FEATURE 4: Wi-Fi Power-Saving & Low-Latency Gaming Toggle
    // Eliminates MediaTek / Intel Wi-Fi ping spikes by setting Wireless Adapter
    // Power Saving Mode to Maximum Performance (0) + WLAN Media Streaming Mode
    // =========================================================================
    public static class WifiLatencyHelper
    {
        // Wireless Adapter Settings Subgroup: 19cbb8fa-5279-450e-9fac-8a3d5fedd0c1
        private static readonly Guid GUID_WIRELESS_SUBGROUP = new("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1");
        // Power Saving Mode Setting: 12bbebe6-58d6-4636-95bb-3217ef867c1a
        // 0 = Maximum Performance (Low Latency), 1 = Low Power Saving, 2 = Medium Power Saving, 3 = Maximum Power Saving
        private static readonly Guid GUID_WIRELESS_POWERMODE = new("12bbebe6-58d6-4636-95bb-3217ef867c1a");

        [DllImport("PowrProf.dll", CharSet = CharSet.Unicode)]
        private static extern uint PowerGetActiveScheme(IntPtr UserPowerKey, out IntPtr ActivePolicyGuid);

        [DllImport("PowrProf.dll", CharSet = CharSet.Unicode)]
        private static extern uint PowerReadACValueIndex(IntPtr RootPowerKey, [MarshalAs(UnmanagedType.LPStruct)] Guid SchemeGuid, [MarshalAs(UnmanagedType.LPStruct)] Guid SubGroupGuid, [MarshalAs(UnmanagedType.LPStruct)] Guid SettingGuid, out IntPtr AcValueIndex);

        [DllImport("PowrProf.dll", CharSet = CharSet.Unicode)]
        private static extern uint PowerReadDCValueIndex(IntPtr RootPowerKey, [MarshalAs(UnmanagedType.LPStruct)] Guid SchemeGuid, [MarshalAs(UnmanagedType.LPStruct)] Guid SubGroupGuid, [MarshalAs(UnmanagedType.LPStruct)] Guid SettingGuid, out IntPtr DcValueIndex);

        [DllImport("PowrProf.dll", CharSet = CharSet.Unicode)]
        private static extern uint PowerWriteACValueIndex(IntPtr RootPowerKey, [MarshalAs(UnmanagedType.LPStruct)] Guid SchemeGuid, [MarshalAs(UnmanagedType.LPStruct)] Guid SubGroupGuid, [MarshalAs(UnmanagedType.LPStruct)] Guid SettingGuid, int AcValueIndex);

        [DllImport("PowrProf.dll", CharSet = CharSet.Unicode)]
        private static extern uint PowerWriteDCValueIndex(IntPtr RootPowerKey, [MarshalAs(UnmanagedType.LPStruct)] Guid SchemeGuid, [MarshalAs(UnmanagedType.LPStruct)] Guid SubGroupGuid, [MarshalAs(UnmanagedType.LPStruct)] Guid SettingGuid, int DcValueIndex);

        [DllImport("PowrProf.dll", CharSet = CharSet.Unicode)]
        private static extern uint PowerSetActiveScheme(IntPtr RootPowerKey, [MarshalAs(UnmanagedType.LPStruct)] Guid SchemeGuid);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern void WlanFreeMemory(IntPtr pMemory);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanSetInterface(IntPtr hClientHandle, [MarshalAs(UnmanagedType.LPStruct)] Guid pInterfaceGuid, uint OpCode, uint dwDataSize, ref int pData, IntPtr pReserved);

        private const uint wlan_intf_opcode_media_streaming_mode = 3;

        private static Guid GetActiveSchemeGuid()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    return Marshal.PtrToStructure<Guid>(ptr);
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
            return new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        }

        public static bool IsLowLatencyActive()
        {
            try
            {
                Guid scheme = GetActiveSchemeGuid();
                bool onBattery = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online;
                if (onBattery)
                {
                    if (PowerReadDCValueIndex(IntPtr.Zero, scheme, GUID_WIRELESS_SUBGROUP, GUID_WIRELESS_POWERMODE, out IntPtr dcVal) == 0)
                        return dcVal.ToInt32() == 0;
                }
                else
                {
                    if (PowerReadACValueIndex(IntPtr.Zero, scheme, GUID_WIRELESS_SUBGROUP, GUID_WIRELESS_POWERMODE, out IntPtr acVal) == 0)
                        return acVal.ToInt32() == 0;
                }
            }
            catch { }
            return AppConfig.Is("wifi_low_latency");
        }

        public static void SetLowLatency(bool enable, bool showToast = false)
        {
            AppConfig.Set("wifi_low_latency", enable ? 1 : 0);
            try
            {
                Guid scheme = GetActiveSchemeGuid();
                // 0 = Maximum Performance (no power-saving ping spikes)
                // 2 = Medium Power Saving on battery when disabled
                int acMode = enable ? 0 : 0;
                int dcMode = enable ? 0 : 2;
                if (!enable) acMode = 1; // Low Power Saving when user explicitly turns off Low-Latency mode

                PowerWriteACValueIndex(IntPtr.Zero, scheme, GUID_WIRELESS_SUBGROUP, GUID_WIRELESS_POWERMODE, acMode);
                PowerWriteDCValueIndex(IntPtr.Zero, scheme, GUID_WIRELESS_SUBGROUP, GUID_WIRELESS_POWERMODE, dcMode);
                PowerSetActiveScheme(IntPtr.Zero, scheme);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("WifiLatencyHelper PowerWrite error: " + ex.Message);
            }

            // Also toggle WLAN media streaming mode for lowest packet latency on MediaTek/Intel Wi-Fi 6E
            try
            {
                if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr hClient) == 0 && hClient != IntPtr.Zero)
                {
                    try
                    {
                        if (WlanEnumInterfaces(hClient, IntPtr.Zero, out IntPtr pList) == 0 && pList != IntPtr.Zero)
                        {
                            try
                            {
                                int count = Marshal.ReadInt32(pList, 0);
                                for (int i = 0; i < count; i++)
                                {
                                    // Each WLAN_INTERFACE_INFO is 532 bytes: 16-byte GUID + 512-byte WCHAR description + 4-byte state
                                    IntPtr itemPtr = IntPtr.Add(pList, 8 + i * 532);
                                    Guid ifGuid = Marshal.PtrToStructure<Guid>(itemPtr);
                                    int streaming = enable ? 1 : 0;
                                    WlanSetInterface(hClient, ifGuid, wlan_intf_opcode_media_streaming_mode, sizeof(int), ref streaming, IntPtr.Zero);
                                }
                            }
                            finally
                            {
                                WlanFreeMemory(pList);
                            }
                        }
                    }
                    finally
                    {
                        WlanCloseHandle(hClient, IntPtr.Zero);
                    }
                }
            }
            catch { }

            if (showToast)
            {
                Program.toast?.RunToast(enable
                    ? "Wi-Fi: Low-Latency Gaming Mode (Max Performance)"
                    : "Wi-Fi: Eco Power-Saving Mode");
            }
        }

        public static bool Toggle(bool showToast = true)
        {
            bool next = !IsLowLatencyActive();
            SetLowLatency(next, showToast);
            return next;
        }
    }

    // =========================================================================
    // FEATURE 5: Interactive Battery Charge Estimator & Session Stats
    // Tracks session Wh used/charged, average session power draw, time-to-target
    // charge limit, and live runtime comparison (Current vs 60Hz+1Z Eco)
    // =========================================================================
    public static class BatterySessionTracker
    {
        private static readonly DateTime _sessionStart = DateTime.Now;
        private static DateTime _lastSampleTime = DateTime.MinValue;
        private static double _dischargedWh = 0.0;
        private static double _chargedWh = 0.0;
        private static double _dischargeSeconds = 0.0;
        private static double _chargeSeconds = 0.0;

        public static void RecordSample()
        {
            DateTime now = DateTime.Now;
            if (_lastSampleTime == DateTime.MinValue)
            {
                _lastSampleTime = now;
                return;
            }

            double dtSec = (now - _lastSampleTime).TotalSeconds;
            _lastSampleTime = now;
            if (dtSec <= 0.05 || dtSec > 30.0) return;

            double rateW = (double)(HardwareControl.batteryRate ?? 0m);
            if (rateW < -0.3)
            {
                double absW = -rateW;
                _dischargedWh += absW * (dtSec / 3600.0);
                _dischargeSeconds += dtSec;
            }
            else if (rateW > 0.3)
            {
                _chargedWh += rateW * (dtSec / 3600.0);
                _chargeSeconds += dtSec;
            }
        }

        public static string GetSparklineSummaryLine1()
        {
            decimal rate = HardwareControl.batteryRate ?? 0m;
            decimal pct = HardwareControl.batteryCapacity;
            int limit = BatteryControl.chargeFull ? 100 : AppConfig.Get("charge_limit", 85);

            if (rate > 0.4m && HardwareControl.fullCapacity > 0 && HardwareControl.chargeCapacity > 0)
            {
                decimal targetWh = ((decimal)HardwareControl.fullCapacity / 1000m) * (limit / 100m);
                decimal curWh = (decimal)HardwareControl.chargeCapacity / 1000m;
                decimal remWh = Math.Max(0m, targetWh - curWh);
                if (remWh > 0.1m)
                {
                    int mins = (int)Math.Round((double)(remWh / rate * 60m));
                    string eta = mins >= 60 ? $"~{mins / 60}h {mins % 60}m" : $"~{mins}m";
                    return $"Charging (+{rate:0.0}W)  •  {eta} to {limit}% target";
                }
                return $"Target {limit}% Reached (+{rate:0.0}W)";
            }

            if (rate < -0.4m && HardwareControl.chargeCapacity > 0)
            {
                decimal absW = -rate;
                decimal curWh = (decimal)HardwareControl.chargeCapacity / 1000m;
                int nowMins = (int)Math.Round((double)(curWh / absW * 60m));
                string nowStr = nowMins >= 60 ? $"~{nowMins / 60}h {nowMins % 60}m" : $"~{nowMins}m";

                // Estimate savings if switching to 60Hz + 1-Zone Mini-LED
                decimal potSavingsW = 0m;
                if (AppConfig.Get("frequency", 165) > 60) potSavingsW += 2.2m;
                if (AppConfig.Get("miniled", 1) == 1) potSavingsW += 3.3m;

                if (potSavingsW > 0.5m && absW > potSavingsW + 4m)
                {
                    decimal ecoW = absW - potSavingsW;
                    int ecoMins = (int)Math.Round((double)(curWh / ecoW * 60m));
                    string ecoStr = ecoMins >= 60 ? $"~{ecoMins / 60}h {ecoMins % 60}m" : $"~{ecoMins}m";
                    return $"Est: {nowStr} now  •  {ecoStr} in 60Hz+1Z";
                }
                return $"Est Runtime: {nowStr} left at -{absW:0.0}W";
            }

            return $"Battery {Math.Round(pct)}% (AC Bypass • Target {limit}%)";
        }

        public static string GetSparklineSummaryLine2()
        {
            TimeSpan up = DateTime.Now - _sessionStart;
            string upStr = up.TotalHours >= 1 ? $"{(int)up.TotalHours}h {up.Minutes}m" : $"{Math.Max(1, up.Minutes)}m";

            if (_dischargeSeconds > 10 && _dischargedWh > 0.01)
            {
                double avgW = _dischargedWh / (_dischargeSeconds / 3600.0);
                return $"Session ({upStr}): {_dischargedWh:0.1} Wh used  •  Avg Draw: {avgW:0.1}W";
            }
            if (_chargeSeconds > 10 && _chargedWh > 0.01)
            {
                double avgW = _chargedWh / (_chargeSeconds / 3600.0);
                return $"Session ({upStr}): +{_chargedWh:0.1} Wh charged  •  Avg Rate: +{avgW:0.1}W";
            }
            return $"Session ({upStr}): AC Bypass Active (0.0 Wh cycled)";
        }

        public static string GetMenuStatusSummary()
        {
            return $"{GetSparklineSummaryLine1()}  |  {GetSparklineSummaryLine2()}";
        }
    }

    // =========================================================================
    // FEATURE 6: Convertible Posture OSD Pill V2 (PostureOsdForm)
    // Draggable, pinnable, non-activating touch bar that pops up when folding into
    // Tablet/Tent mode (or on demand) with 1-tap controls for Touch/Pen, Rotate,
    // Mode, 1Z/512Z, OSK, Screen Snip, Volume -/+, Brightness -/+, Pin, and Close
    // =========================================================================
    public class PostureOsdForm : Form
    {
        private static PostureOsdForm? _instance;
        private readonly System.Windows.Forms.Timer _hideTimer;
        private readonly Label _titleLabel;
        private readonly RButton _btnTouch;
        private readonly RButton _btnRotate;
        private readonly RButton _btnMode;
        private readonly RButton _btnMiniled;
        private readonly RButton _btnOsk;
        private readonly RButton _btnSnip;
        private readonly RButton _btnVolDown;
        private readonly RButton _btnVolUp;
        private readonly RButton _btnBrightDown;
        private readonly RButton _btnBrightUp;
        private readonly RButton _btnPin;
        private readonly RButton _btnClose;

        private bool _isPinned;
        private bool _dragging;
        private Point _dragStartPoint;
        private Point _dragFormOrigin;

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        private const int SW_SHOWNOACTIVATE = 4;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                const int WS_EX_NOACTIVATE = 0x08000000;
                const int WS_EX_TOOLWINDOW = 0x00000080;
                const int WS_EX_TOPMOST = 0x00000008;
                cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
                return cp;
            }
        }

        public static void ShowPostureBar(string postureName = "")
        {
            if (Program.settingsForm == null || Program.settingsForm.IsDisposed || !Program.settingsForm.IsHandleCreated) return;
            if (Program.settingsForm.InvokeRequired)
            {
                Program.settingsForm.BeginInvoke(() => ShowPostureBar(postureName));
                return;
            }

            if (_instance == null || _instance.IsDisposed)
            {
                _instance = new PostureOsdForm();
            }
            _instance.PresentBar(postureName);
        }

        public static void TogglePostureBar(string postureName = "")
        {
            if (Program.settingsForm == null || Program.settingsForm.IsDisposed || !Program.settingsForm.IsHandleCreated) return;
            if (Program.settingsForm.InvokeRequired)
            {
                Program.settingsForm.BeginInvoke(() => TogglePostureBar(postureName));
                return;
            }

            if (_instance != null && !_instance.IsDisposed && _instance.Visible)
            {
                _instance._hideTimer.Stop();
                _instance.Hide();
                return;
            }
            ShowPostureBar(postureName);
        }

        private PostureOsdForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(24, 26, 32);
            ForeColor = Color.White;
            Size = new Size(880, 54);
            Padding = new Padding(10, 6, 10, 6);

            _isPinned = AppConfig.Is("posture_osd_pinned");

            _hideTimer = new System.Windows.Forms.Timer { Interval = 7000 };
            _hideTimer.Tick += (s, e) =>
            {
                if (_isPinned) return;
                _hideTimer.Stop();
                Hide();
            };

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 13,
                RowCount = 1,
                BackColor = Color.Transparent,
                Margin = new Padding(0)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); // Title (Drag Handle)
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F)); // Touch+Pen
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F)); // Rotate
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F)); // Mode
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F)); // Mini-LED
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58F)); // OSK
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54F)); // Snip
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42F)); // Vol-
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42F)); // Vol+
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42F)); // Bright-
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42F)); // Bright+
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40F)); // Pin
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36F)); // Close

            _titleLabel = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font(RForm.CurrentFontFamily, 9.0f, FontStyle.Bold),
                ForeColor = Color.FromArgb(80, 210, 255),
                Margin = new Padding(4, 0, 8, 0),
                Cursor = Cursors.SizeAll,
                Text = "⠿ Posture"
            };

            void AttachDrag(Control ctrl)
            {
                ctrl.MouseDown += (s, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        _dragging = true;
                        _dragStartPoint = Cursor.Position;
                        _dragFormOrigin = Location;
                        ResetAutoHide();
                    }
                };
                ctrl.MouseMove += (s, e) =>
                {
                    if (_dragging)
                    {
                        Point cur = Cursor.Position;
                        Location = new Point(_dragFormOrigin.X + (cur.X - _dragStartPoint.X), _dragFormOrigin.Y + (cur.Y - _dragStartPoint.Y));
                    }
                };
                ctrl.MouseUp += (s, e) =>
                {
                    if (_dragging)
                    {
                        _dragging = false;
                        AppConfig.Set("posture_osd_x", Left);
                        AppConfig.Set("posture_osd_y", Top);
                        ResetAutoHide();
                    }
                };
            }

            AttachDrag(this);
            AttachDrag(layout);
            AttachDrag(_titleLabel);

            RButton MakeBtn(string text, EventHandler onClick)
            {
                var btn = new RButton
                {
                    Text = text,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(2, 2, 2, 2),
                    Secondary = true,
                    BorderRadius = 8,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(38, 42, 50),
                    ForeColor = Color.White,
                    BorderColor = Color.FromArgb(58, 174, 239),
                    Font = new Font(RForm.CurrentFontFamily, 8.2f, FontStyle.Bold)
                };
                btn.FlatAppearance.BorderSize = 0;
                btn.Click += (s, e) =>
                {
                    ResetAutoHide();
                    onClick(s, e);
                    RefreshButtonStates();
                };
                return btn;
            }

            _btnTouch = MakeBtn("Touch + Pen", (s, e) =>
            {
                var cur = TouchscreenHelper.GetMode();
                var next = cur == TouchPenMode.PenOnly ? TouchPenMode.TouchAndPen : TouchPenMode.PenOnly;
                TouchscreenHelper.SetMode(next);
                Program.settingsForm?.SyncTouchPenMode(next);
            });

            _btnRotate = MakeBtn("Rotate", (s, e) =>
            {
                AutoRotationControl.Toggle();
                Program.settingsForm?.VisualiseRotation();
            });

            _btnMode = MakeBtn("Mode", (s, e) =>
            {
                int cur = Modes.GetCurrent();
                int next = cur == AsusACPI.PerformanceSilent ? AsusACPI.PerformanceBalanced : AsusACPI.PerformanceSilent;
                Program.modeControl?.SetPerformanceMode(next);
            });

            _btnMiniled = MakeBtn("Mini-LED", (s, e) =>
            {
                if (ScreenControl.IsMiniledSupported())
                {
                    int cur = AppConfig.Get("miniled", 1);
                    int next = cur == 1 ? 0 : 1;
                    AppConfig.Set("miniled", next);
                    ScreenControl.SetMiniled(next);
                    ScreenControl.InitScreen();
                }
                else
                {
                    var laptopScreen = ScreenNative.FindLaptopScreen();
                    int curHz = ScreenNative.GetRefreshRate(laptopScreen);
                    int targetHz = curHz > ScreenControl.MIN_RATE ? ScreenControl.MIN_RATE : ScreenControl.MAX_REFRESH;
                    ScreenControl.SetAutoRefresh(0);
                    ScreenControl.SetScreen(frequency: targetHz);
                }
            });

            _btnOsk = MakeBtn("🎹 OSK", (s, e) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = "tabtip.exe", UseShellExecute = true });
                }
                catch
                {
                    try { Process.Start(new ProcessStartInfo { FileName = "osk.exe", UseShellExecute = true }); } catch { }
                }
            });

            _btnSnip = MakeBtn("✂️ Snip", (s, e) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = "ms-screenclip:", UseShellExecute = true });
                }
                catch { }
            });

            _btnVolDown = MakeBtn("🔊-", (s, e) => KeyboardHook.KeyPress(Keys.VolumeDown));
            _btnVolUp = MakeBtn("🔊+", (s, e) => KeyboardHook.KeyPress(Keys.VolumeUp));

            _btnBrightDown = MakeBtn("☀️-", (s, e) =>
            {
                int b = ScreenBrightness.Adjust(-10);
                Program.settingsForm?.UpdateBrightnessSlider(b);
            });

            _btnBrightUp = MakeBtn("☀️+", (s, e) =>
            {
                int b = ScreenBrightness.Adjust(10);
                Program.settingsForm?.UpdateBrightnessSlider(b);
            });

            _btnPin = MakeBtn("📌", (s, e) =>
            {
                _isPinned = !_isPinned;
                AppConfig.Set("posture_osd_pinned", _isPinned ? 1 : 0);
                if (_isPinned) _hideTimer.Stop();
                else ResetAutoHide();
            });

            _btnClose = MakeBtn("✕", (s, e) =>
            {
                _hideTimer.Stop();
                Hide();
            });
            _btnClose.BorderColor = Color.FromArgb(120, 120, 130);

            layout.Controls.Add(_titleLabel, 0, 0);
            layout.Controls.Add(_btnTouch, 1, 0);
            layout.Controls.Add(_btnRotate, 2, 0);
            layout.Controls.Add(_btnMode, 3, 0);
            layout.Controls.Add(_btnMiniled, 4, 0);
            layout.Controls.Add(_btnOsk, 5, 0);
            layout.Controls.Add(_btnSnip, 6, 0);
            layout.Controls.Add(_btnVolDown, 7, 0);
            layout.Controls.Add(_btnVolUp, 8, 0);
            layout.Controls.Add(_btnBrightDown, 9, 0);
            layout.Controls.Add(_btnBrightUp, 10, 0);
            layout.Controls.Add(_btnPin, 11, 0);
            layout.Controls.Add(_btnClose, 12, 0);

            Controls.Add(layout);
        }

        private void ResetAutoHide()
        {
            _hideTimer.Stop();
            if (!_isPinned) _hideTimer.Start();
        }

        public void PresentBar(string postureName)
        {
            if (string.IsNullOrEmpty(postureName))
            {
                postureName = InputDispatcher.tabletMode ? "Tablet" : (InputDispatcher.tentMode ? "Tent" : "Convertible");
            }
            _titleLabel.Text = $"⠿ {postureName}";
            RefreshButtonStates();

            Rectangle workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            int savedX = AppConfig.Get("posture_osd_x", -9999);
            int savedY = AppConfig.Get("posture_osd_y", -9999);
            if (savedX != -9999 && savedY != -9999)
            {
                Left = Math.Clamp(savedX, workArea.Left + 4, Math.Max(workArea.Left + 4, workArea.Right - Width - 4));
                Top = Math.Clamp(savedY, workArea.Top + 4, Math.Max(workArea.Top + 4, workArea.Bottom - Height - 4));
            }
            else
            {
                Left = workArea.Left + (workArea.Width - Width) / 2;
                Top = workArea.Top + 18;
            }

            ShowWindow(Handle, SW_SHOWNOACTIVATE);
            Invalidate();
            ResetAutoHide();
        }

        private void RefreshButtonStates()
        {
            var touch = TouchscreenHelper.GetMode();
            _btnTouch.Text = touch == TouchPenMode.PenOnly ? "✍️ Pen Only" : "👆 Touch+Pen";
            _btnTouch.Activated = touch == TouchPenMode.PenOnly;

            bool rot = AutoRotationControl.IsEnabled();
            _btnRotate.Text = rot ? "🔓 Rotate On" : "🔒 Rotate Lock";
            _btnRotate.Activated = rot;

            int mode = Modes.GetCurrent();
            _btnMode.Text = mode == AsusACPI.PerformanceSilent ? "🍃 Silent" : $"⚡ {Modes.GetCurrentName()}";
            _btnMode.Activated = mode == AsusACPI.PerformanceSilent;

            if (ScreenControl.IsMiniledSupported())
            {
                int mled = AppConfig.Get("miniled", 1);
                _btnMiniled.Text = mled == 1 ? "🔆 512-Zone" : "🔅 1-Zone";
                _btnMiniled.Activated = mled == 1;
            }
            else
            {
                var laptopScreen = ScreenNative.FindLaptopScreen();
                int curHz = ScreenNative.GetRefreshRate(laptopScreen);
                int maxHz = AppConfig.Get("max_frequency", 180);
                bool highHz = curHz > ScreenControl.MIN_RATE;
                _btnMiniled.Text = highHz ? $"🚀 {(curHz > 0 ? curHz : maxHz)}Hz" : $"🔋 {ScreenControl.MIN_RATE}Hz";
                _btnMiniled.Activated = highHz;
            }

            _btnPin.Activated = _isPinned;
            _btnPin.BorderColor = _isPinned ? Color.FromArgb(255, 190, 40) : Color.FromArgb(58, 174, 239);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(1, 1, Width - 3, Height - 3);
            using var pen = new Pen(Color.FromArgb(58, 174, 239), 1.8f);
            using var path = RComboBox.RoundedRect(rect, 12, 12);
            e.Graphics.DrawPath(pen, path);
        }
    }

    public class MainSparklinePanel : Panel
    {
        // 0 = CPU & GPU Temps, 1 = Battery Wattage, 2 = Session Battery Estimator & Stats, 3 = Unified RAM & VRAM Bar
        private int _displayMode = 0;

        public MainSparklinePanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 38;
            Dock = DockStyle.Top;
            Margin = new Padding(6, 2, 6, 4);
            Cursor = Cursors.Hand;

            MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    AppConfig.Set("show_main_sparkline", 0);
                    Program.settingsForm?.SetMainSparklineVisible(false);
                    Program.settingsForm?.SetContextMenu();
                    return;
                }
                if (e.Button == MouseButtons.Left)
                {
                    _displayMode = (_displayMode + 1) % 4;
                    Invalidate();
                }
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle rect = new Rectangle(1, 1, Width - 3, Height - 3);
            if (rect.Width <= 10 || rect.Height <= 6) return;

            int radius = Math.Min(RForm.CurrentButtonRadius, 8);
            Color topBg = Color.FromArgb(255,
                Math.Min(255, RForm.buttonSecond.R + 6),
                Math.Min(255, RForm.buttonSecond.G + 6),
                Math.Min(255, RForm.buttonSecond.B + 8));
            using (var bgBrush = new LinearGradientBrush(rect, topBg, RForm.buttonSecond, LinearGradientMode.Vertical))
            using (var borderPen = new Pen(RForm.borderMain, 1f))
            using (var path = RComboBox.RoundedRect(rect, radius, radius))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            // Mode Indicator Pills (top-right corner)
            int pillRight = Width - 10;
            for (int m = 3; m >= 0; m--)
            {
                bool activePill = (m == _displayMode);
                int pw = activePill ? 10 : 5;
                using var pBrush = new SolidBrush(activePill ? RForm.colorStandard : Color.FromArgb(80, RForm.foreMain));
                g.FillRectangle(pBrush, pillRight - pw, 6, pw, 3);
                pillRight -= (pw + 3);
            }

            if (_displayMode == 2)
            {
                using var f1 = ControlHelper.GetCachedFont(RForm.CurrentFontFamily, 7.8f, FontStyle.Bold, GraphicsUnit.Point);
                using var f2 = ControlHelper.GetCachedFont(RForm.CurrentFontFamily, 7.4f, FontStyle.Regular, GraphicsUnit.Point);
                using var b1 = new SolidBrush(RForm.foreMain);
                using var b2 = new SolidBrush(Color.FromArgb(190, RForm.foreMain));
                g.DrawString(BatterySessionTracker.GetSparklineSummaryLine1(), f1, b1, new PointF(8f, 3f));
                g.DrawString(BatterySessionTracker.GetSparklineSummaryLine2(), f2, b2, new PointF(8f, 19f));
                return;
            }

            if (_displayMode == 3)
            {
                int ramUsedMb = HardwareControl.ramUsedMb ?? 0;
                int ramPct = HardwareControl.ramUsage ?? 0;
                int vramUsedMb = HardwareControl.vramUsedMb ?? 0;
                int vramPct = HardwareControl.vramUsage ?? 0;
                int vramTotalMb = (vramUsedMb > 0 && vramPct > 0) ? (int)Math.Round(vramUsedMb * 100.0 / vramPct) : 0;

                string ramStr = ramUsedMb > 0 ? $"RAM: {ramUsedMb / 1024.0:F1} GB ({ramPct}%)" : "RAM: --";
                string vramStr = vramTotalMb > 0
                    ? $"VRAM: {vramUsedMb / 1024.0:F1} / {vramTotalMb / 1024.0:F1} GB"
                    : (Program.acpi != null && AppConfig.IsZ13() ? $"UMA Target: {AppConfig.Get("vram_target_gb", 0)} GB" : "");
                string header = string.IsNullOrEmpty(vramStr) ? ramStr : $"{ramStr}   •   {vramStr}";

                using var fMem = ControlHelper.GetCachedFont(RForm.CurrentFontFamily, 7.8f, FontStyle.Bold, GraphicsUnit.Point);
                using var bMem = new SolidBrush(RForm.foreMain);
                g.DrawString(header, fMem, bMem, new PointF(8f, 3f));

                int barX = 8;
                int barY = 22;
                int barW = Width - 18;
                int barH = 9;
                using var trackBrush = new SolidBrush(RForm.chartGrid);
                g.FillRectangle(trackBrush, barX, barY, barW, barH);

                float ramRatio = Math.Clamp(ramPct / 100f, 0f, 1f);
                int ramFillW = (int)Math.Round(barW * ramRatio);
                if (ramFillW > 1)
                {
                    Color cRam = ramPct >= 85 ? RForm.colorTurbo : (ramPct >= 70 ? RForm.colorCustom : RForm.colorStandard);
                    using var ramBrush = new LinearGradientBrush(new Rectangle(barX, barY, Math.Max(2, ramFillW), barH),
                        Color.FromArgb(230, cRam), Color.FromArgb(170, cRam), LinearGradientMode.Horizontal);
                    g.FillRectangle(ramBrush, barX, barY, ramFillW, barH);
                }

                if (vramTotalMb > 0 && vramUsedMb > 0)
                {
                    float vramRatio = Math.Clamp((float)vramUsedMb / vramTotalMb, 0f, 1f);
                    int vramFillW = (int)Math.Round(barW * vramRatio);
                    if (vramFillW > 1)
                    {
                        using var vramBrush = new SolidBrush(Color.FromArgb(220, RForm.colorEco));
                        g.FillRectangle(vramBrush, barX, barY + barH - 3, vramFillW, 3);
                    }
                }
                return;
            }

            FlowFeaturesHelper.GetHistorySnapshot(out float[] cpu, out float[] gpu, out float[] bat, out int count);

            string summary;
            if (_displayMode == 0)
            {
                int cT = (int)Math.Round(HardwareControl.cpuTemp ?? 0);
                int gT = (int)Math.Round(HardwareControl.gpuTemp ?? 0);
                summary = $"Live Temps (60s)  •  CPU: {(cT > 0 ? cT + "°C" : "--")}   GPU: {(gT > 0 ? gT + "°C" : "--")}";
            }
            else
            {
                decimal rate = HardwareControl.batteryRate ?? 0m;
                summary = $"Power Draw (60s)  •  {(rate >= 0 ? "+" : "")}{rate:0.0}W";
            }

            using var font = ControlHelper.GetCachedFont(RForm.CurrentFontFamily, 8f, FontStyle.Regular, GraphicsUnit.Point);
            using var textBrush = new SolidBrush(RForm.foreMain);
            g.DrawString(summary, font, textBrush, new PointF(8f, 3f));

            if (count < 2) return;

            int chartLeft = 8;
            int chartRight = Width - 12;
            int chartW = chartRight - chartLeft;
            int chartTop = 18;
            int chartBottom = Height - 5;
            int chartH = Math.Max(4, chartBottom - chartTop);

            if (_displayMode == 0)
            {
                DrawLineSeries(g, gpu, count, 35f, 95f, chartLeft, chartTop, chartW, chartH, Color.FromArgb(225, 6, 180, 138), fillArea: true);
                DrawLineSeries(g, cpu, count, 35f, 95f, chartLeft, chartTop, chartW, chartH, Color.FromArgb(235, 58, 174, 239), fillArea: true);
            }
            else
            {
                DrawLineSeries(g, bat, count, 0f, 65f, chartLeft, chartTop, chartW, chartH, Color.FromArgb(235, 255, 170, 30), fillArea: true);
            }
        }

        private static void DrawLineSeries(Graphics g, float[] data, int count, float minVal, float maxVal, int left, int top, int width, int height, Color color, bool fillArea = false)
        {
            PointF[] pts = new PointF[count];
            float range = Math.Max(1f, maxVal - minVal);
            for (int i = 0; i < count; i++)
            {
                float x = left + (width * (i / (float)Math.Max(1, FlowFeaturesHelper.HistoryLength - 1)));
                float norm = Math.Clamp((data[i] - minVal) / range, 0f, 1f);
                float y = top + height - (norm * height);
                pts[i] = new PointF(x, y);
            }

            if (fillArea && count >= 2)
            {
                PointF[] poly = new PointF[count + 2];
                Array.Copy(pts, 0, poly, 0, count);
                poly[count] = new PointF(pts[count - 1].X, top + height);
                poly[count + 1] = new PointF(pts[0].X, top + height);
                using var areaBrush = new LinearGradientBrush(
                    new Rectangle(left, top - 1, Math.Max(2, width), height + 2),
                    Color.FromArgb(52, color),
                    Color.FromArgb(4, color),
                    LinearGradientMode.Vertical);
                g.FillPolygon(areaBrush, poly);
            }

            using var pen = new Pen(color, 1.6f);
            g.DrawLines(pen, pts);

            // Live endpoint dot
            PointF lastPt = pts[count - 1];
            using var dotBrush = new SolidBrush(color);
            g.FillEllipse(dotBrush, lastPt.X - 2.2f, lastPt.Y - 2.2f, 4.4f, 4.4f);
        }
    }

    // =========================================================================
    // FEATURE 7: Per-App Custom Performance & Fan Profile Rules Manager
    // Assign specific .exe files to Indie Silent (35W), Creator Balanced (512Z),
    // AAA Turbo (512Z + 165Hz), or Desktop Ignore
    // =========================================================================
    public class AppProfileRulesForm : RForm
    {
        private static AppProfileRulesForm? _instance;
        private readonly ListBox _listRules;
        private readonly TextBox _txtApp;
        private readonly RComboBox _comboTier;

        private static (string key, string label)[] GetProfileTiers()
        {
            bool hasMiniled = ScreenControl.IsMiniledSupported();
            int maxHz = AppConfig.Get("max_frequency", 165);
            return new[]
            {
                ("silent_35w", "🍃 Indie / 2D Game  ➔  Silent + 35W CPU Cap (0 RPM Quiet)"),
                ("balanced_512z", hasMiniled
                    ? "🎨 Creative / Studio  ➔  Balanced + 512-Zone Mini-LED"
                    : $"🎨 Creative / Studio  ➔  Balanced + {maxHz}Hz + Overdrive"),
                ("turbo_512z", hasMiniled
                    ? $"🚀 Heavy AAA Game  ➔  Turbo + 512-Zone + {maxHz}Hz Overdrive"
                    : $"🚀 Heavy AAA Game  ➔  Turbo + {maxHz}Hz + Overdrive"),
                ("ignore", "🚫 Exclude / Ignore  ➔  Keep Current Desktop Profile")
            };
        }

        public static void ShowManager(Form? owner = null)
        {
            if (_instance != null && !_instance.IsDisposed)
            {
                _instance.BringToFront();
                _instance.Focus();
                return;
            }
            _instance = new AppProfileRulesForm();
            if (owner != null) _instance.Show(owner);
            else _instance.Show();
        }

        public AppProfileRulesForm()
        {
            Text = "Per-App Custom Performance & Fan Profiles";
            Size = new Size(560, 420);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Padding = new Padding(14);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var lblDesc = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 8),
                Text = "Assign specific game or application executables (.exe) to automatic thermal, power, and Mini-LED profiles.\nBuilt-in Indie games (Hades, Balatro, Hollow Knight, Celeste, Stardew Valley, etc.) automatically use Silent 35W."
            };

            _listRules = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 0, 0, 10)
            };

            var rowInput = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 6)
            };
            rowInput.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rowInput.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            rowInput.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var lblExe = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Text = "App / Game (.exe):",
                Margin = new Padding(0, 0, 8, 0)
            };

            _txtApp = new TextBox
            {
                Dock = DockStyle.Fill,
                PlaceholderText = "e.g. Cyberpunk2077, Balatro, blender"
            };

            var btnBrowse = new RButton
            {
                Text = "Browse .exe...",
                AutoSize = true,
                Secondary = true,
                BorderRadius = CurrentButtonRadius,
                Padding = new Padding(8, 2, 8, 2),
                Margin = new Padding(8, 0, 0, 0)
            };
            btnBrowse.Click += (s, e) =>
            {
                using var ofd = new OpenFileDialog
                {
                    Filter = "Executable Files (*.exe)|*.exe",
                    Title = "Select Game or Application Executable"
                };
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    _txtApp.Text = Path.GetFileNameWithoutExtension(ofd.FileName);
                }
            };

            rowInput.Controls.Add(lblExe, 0, 0);
            rowInput.Controls.Add(_txtApp, 1, 0);
            rowInput.Controls.Add(btnBrowse, 2, 0);

            var rowTier = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 10)
            };
            rowTier.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rowTier.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            var lblTier = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Text = "Target Profile:",
                Margin = new Padding(0, 0, 8, 0)
            };

            _comboTier = new RComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            var tiers = GetProfileTiers();
            foreach (var (_, label) in tiers) _comboTier.Items.Add(label);
            _comboTier.SelectedIndex = 0;

            rowTier.Controls.Add(lblTier, 0, 0);
            rowTier.Controls.Add(_comboTier, 1, 0);

            var rowButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Margin = new Padding(0)
            };

            var btnClose = new RButton
            {
                Text = "Close",
                Width = 90,
                Height = 30,
                Secondary = true,
                BorderRadius = CurrentButtonRadius,
                Margin = new Padding(6, 0, 0, 0)
            };
            btnClose.Click += (s, e) => Close();

            var btnRemove = new RButton
            {
                Text = "Remove Selected",
                Width = 135,
                Height = 30,
                Secondary = true,
                BorderRadius = CurrentButtonRadius,
                Margin = new Padding(6, 0, 0, 0)
            };
            btnRemove.Click += (s, e) =>
            {
                if (_listRules.SelectedItem is string item)
                {
                    int sep = item.IndexOf("  ➔  ", StringComparison.Ordinal);
                    if (sep > 0)
                    {
                        string proc = item.Substring(0, sep).Trim();
                        GameWatcher.RemoveCustomAppRule(proc);
                        RefreshList();
                    }
                }
            };

            var btnAdd = new RButton
            {
                Text = "Add / Save Rule",
                Width = 135,
                Height = 30,
                Secondary = false,
                BorderRadius = CurrentButtonRadius,
                Margin = new Padding(0)
            };
            btnAdd.Click += (s, e) =>
            {
                string proc = Path.GetFileNameWithoutExtension(_txtApp.Text.Trim());
                if (string.IsNullOrEmpty(proc)) return;
                var tiers = GetProfileTiers();
                int idx = Math.Clamp(_comboTier.SelectedIndex, 0, tiers.Length - 1);
                GameWatcher.SetCustomAppRule(proc, tiers[idx].key);
                _txtApp.Clear();
                RefreshList();
            };

            rowButtons.Controls.Add(btnClose);
            rowButtons.Controls.Add(btnRemove);
            rowButtons.Controls.Add(btnAdd);

            root.Controls.Add(lblDesc, 0, 0);
            root.Controls.Add(_listRules, 0, 1);
            root.Controls.Add(rowInput, 0, 2);
            root.Controls.Add(rowTier, 0, 3);
            root.Controls.Add(rowButtons, 0, 4);

            Controls.Add(root);
            InitTheme(true);
            _listRules.BackColor = buttonMain;
            _listRules.ForeColor = foreMain;
            _txtApp.BackColor = buttonMain;
            _txtApp.ForeColor = foreMain;

            RefreshList();
        }

        private void RefreshList()
        {
            _listRules.Items.Clear();
            bool hasMiniled = ScreenControl.IsMiniledSupported();
            int maxHz = AppConfig.Get("max_frequency", 165);
            var rules = GameWatcher.GetCustomAppRules();
            foreach (var kv in rules)
            {
                string friendly = kv.Value switch
                {
                    "silent_35w" => "🍃 Silent + 35W CPU Cap (0 RPM Quiet)",
                    "balanced_512z" => hasMiniled ? "🎨 Balanced + 512-Zone Mini-LED" : $"🎨 Balanced + {maxHz}Hz + Overdrive",
                    "turbo_512z" => hasMiniled ? $"🚀 Turbo + 512-Zone + {maxHz}Hz" : $"🚀 Turbo + {maxHz}Hz + Overdrive",
                    "ignore" => "🚫 Excluded (Keep Desktop Profile)",
                    _ => kv.Value
                };
                _listRules.Items.Add($"{kv.Key}  ➔  {friendly}");
            }
            if (_listRules.Items.Count == 0)
            {
                _listRules.Items.Add("(No custom .exe rules added yet — built-in Indie & AAA detection is active)");
            }
        }
    }
}
