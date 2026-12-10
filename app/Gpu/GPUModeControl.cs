using GHelper.Display;
using GHelper.Gpu.NVidia;
using GHelper.Helpers;
using GHelper.USB;
using System.Diagnostics;

namespace GHelper.Gpu
{
    public class GPUModeControl
    {
        SettingsForm settings;

        public static int gpuMode;
        public static bool? gpuExists = null;

        static bool nvRestartPending;


        public GPUModeControl(SettingsForm settingsForm)
        {
            settings = settingsForm;
        }

        public void InitGPUMode()
        {
            if (AppConfig.NoGpu())
            {
                settings.HideGPUModes(false);
                return;
            }

            int eco = Program.acpi.DeviceGet(AsusACPI.GPUEco);
            int mux = Program.acpi.DeviceGet(AsusACPI.GPUMux);

            Logger.WriteLine("Eco flag : " + eco);
            Logger.WriteLine("Mux flag : " + mux);

            if (eco == 1 && HardwareControl.GpuControl?.IsValid == true)
            {
                Logger.WriteLine("Eco half-state");
                if (AppConfig.IsEcoBootFix())
                {
                    HardwareControl.DisposeGpuControl();
                    Task.Run(() => Program.acpi.DeviceSet(AsusACPI.GPUEco, eco, "GPUEco Force Fix"));
                }
            }

            settings.VisualiseGPUButtons(eco >= 0, mux >= 0);

            if (mux == 0)
            {
                gpuMode = AsusACPI.GPUModeUltimate;
            }
            else
            {
                if (eco == 1)
                    gpuMode = AsusACPI.GPUModeEco;
                else
                    gpuMode = AsusACPI.GPUModeStandard;

                // GPU mode not supported
                if (eco < 0 && mux < 0)
                {
                    if (gpuExists is null)
                        gpuExists = !AppConfig.IsAMDiGPU() && Program.acpi.GetFan(AsusFan.GPU) >= 0;
                    settings.HideGPUModes((bool)gpuExists);
                }
            }

            AppConfig.Set("gpu_mode", gpuMode);
            settings.VisualiseGPUMode(gpuMode);

            Aura.CustomRGB.ApplyGPUColor(gpuMode);

            CheckGpuError();

        }



        public void SetGPUMode(int GPUMode, int auto = 0)
        {

            int CurrentGPU = AppConfig.Get("gpu_mode");
            AppConfig.Set("gpu_auto", auto);

            if (CurrentGPU == GPUMode)
            {
                settings.VisualiseGPUMode();
                return;
            }

            var restart = false;
            var changed = false;

            int status;

            if (CurrentGPU == AsusACPI.GPUModeUltimate)
            {
                DialogResult dialogResult = settings.ShowMessage(Properties.Strings.AlertUltimateOff, Properties.Strings.AlertUltimateTitle, MessageBoxButtons.YesNo);
                if (dialogResult == DialogResult.Yes)
                {
                    status = Program.acpi.DeviceSet(AsusACPI.GPUMux, 1, "GPUMux");
                    restart = true;
                    changed = true;
                }
            }
            else if (GPUMode == AsusACPI.GPUModeUltimate)
            {
                if (Program.acpi.DeviceGet(AsusACPI.GPUMux) < 0)
                {
                    Logger.WriteLine("Mux not supported");
                    settings.VisualiseGPUMode();
                    return;
                }

                DialogResult dialogResult = settings.ShowMessage(Properties.Strings.AlertUltimateOn, Properties.Strings.AlertUltimateTitle, MessageBoxButtons.YesNo);
                if (dialogResult == DialogResult.Yes)
                {
                    Program.acpi.SetGPUEco(0);
                    Thread.Sleep(500);

                    int eco = Program.acpi.DeviceGet(AsusACPI.GPUEco);
                    Logger.WriteLine("Eco flag : " + eco);
                    if (eco == 1)
                    {
                        settings.VisualiseGPUMode();
                        return;
                    }

                    status = Program.acpi.DeviceSet(AsusACPI.GPUMux, 0, "GPUMux");
                    restart = true;
                    changed = true;
                }

            }
            else if (GPUMode == AsusACPI.GPUModeEco)
            {
                settings.VisualiseGPUMode(GPUMode);
                SetGPUEco(1);
                changed = true;
            }
            else if (GPUMode == AsusACPI.GPUModeStandard)
            {
                settings.VisualiseGPUMode(GPUMode);
                SetGPUEco(0);
                changed = true;
            }

            if (changed)
            {
                AppConfig.Set("gpu_mode", GPUMode);
            }

            if (restart)
            {
                settings.VisualiseGPUMode();
                Process.Start(new ProcessStartInfo("shutdown", "/r /t 1") { CreateNoWindow = true, UseShellExecute = false });
            }

        }



        public void SetGPUEco(int eco)
        {

            settings.LockGPUModes();

            Task.Run(async () =>
            {

                int status = 1;

                Program.modeControl.WaitForApply();

                if (eco == 1)
                {
                    HardwareControl.KillGPUApps();
                    HardwareControl.DisposeGpuControl();
                    if (AppConfig.IsNVPlatform()) NvidiaGpuControl.StopNVService();
                }

                Logger.WriteLine($"Running eco command {eco}");
                int targetBrightness = ScreenBrightness.Get();
                if (targetBrightness <= 0) targetBrightness = AppConfig.Get("screen_brightness", -1);
                if (targetBrightness <= 0) targetBrightness = 100;
                Logger.WriteLine($"GPU Mode change: preserving brightness {targetBrightness}%");
                PreserveBrightnessGuard(targetBrightness);

                try
                {

                    status = Program.acpi.SetGPUEco(eco);
                    await Task.Delay(TimeSpan.FromMilliseconds(AppConfig.Get("refresh_delay", 500)));

                    settings.Invoke(delegate
                    {
                        InitGPUMode();
                        ScreenControl.AutoScreen();
                    });

                    if (eco == 0)
                    {
                        if (AppConfig.IsNVPlatform() || nvRestartPending)
                        {
                            settings.LockGPUModes(Properties.Strings.RestartingNVServices);
                            await Task.Delay(TimeSpan.FromMilliseconds(AppConfig.Get("nv_delay", 5000)));
                            if (AppConfig.IsNVPlatform()) NvidiaGpuControl.RestartNVService();
                            else NvidiaGpuControl.RestartNvContainer();
                            nvRestartPending = false;
                            settings.Invoke(delegate { InitGPUMode(); });
                            await Task.Delay(TimeSpan.FromMilliseconds(1000));
                        }

                        await HardwareControl.RecreateGpuControlWithRetry(3, 2);
                        if (HardwareControl.GpuControl is null) await HardwareControl.RecreateGpuControlWithRetry(3, 5);
                        CheckGpuError();
                        CheckStandardHalfState();
                    }

                    if (AppConfig.IsModeReapply())
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(1000));
                        Program.modeControl.AutoPerformance();
                    } else
                    {
                        Program.modeControl.SetGPUClocks(false);
                    }
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("Error setting GPU Eco: " + ex.Message);
                }

            });


        }

        private static void PreserveBrightnessGuard(int targetBrightness)
        {
            if (targetBrightness <= 0) return;
            Task.Run(async () =>
            {
                // Windows display driver, ACPI backlight, and Nvidia services re-enumerate displays over 1-8 seconds.
                // Guard brightness periodically over 10 seconds to restore user preference if the driver resets it.
                for (int i = 1; i <= 8; i++)
                {
                    await Task.Delay(1200);
                    try
                    {
                        int current = ScreenBrightness.Get();
                        if (current >= 0 && current != targetBrightness)
                        {
                            Logger.WriteLine($"GPU Mode change: Restoring brightness drift ({current}% -> {targetBrightness}%) [step {i}/8]");
                            ScreenBrightness.Set(targetBrightness);
                            if (Program.settingsForm != null && !Program.settingsForm.IsDisposed && Program.settingsForm.IsHandleCreated)
                            {
                                Program.settingsForm.BeginInvoke(() =>
                                {
                                    Program.settingsForm.UpdateBrightnessSlider(targetBrightness);
                                });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.WriteLine("PreserveBrightnessGuard error: " + ex.Message);
                    }
                }
            });
        }

        public static bool IsPlugged() =>
            Program.currentSource == Program.PowerSource.Barrel ||
            (Program.currentSource == Program.PowerSource.USBC && !AppConfig.Is("optimized_usbc"));

        public static bool suspended = false;

        public bool AutoGPUMode(bool optimized = false, int delay = 0)
        {

            bool GpuAuto = AppConfig.Is("gpu_auto");
            bool ForceGPU = AppConfig.IsForceSetGPUMode() && !GpuAuto;

            int GpuMode = AppConfig.Get("gpu_mode");

            if (!GpuAuto && !ForceGPU) return false;

            if (suspended)
            {
                Logger.WriteLine("Skipping GPU Mode switch: Suspend");
                return false;
            }

            int eco = Program.acpi.DeviceGet(AsusACPI.GPUEco);
            int mux = Program.acpi.DeviceGet(AsusACPI.GPUMux);

            if (mux == 0)
            {
                if (optimized) SetGPUMode(AsusACPI.GPUModeStandard, 1);
                return false;
            }
            else
            {

                if (eco == 1)
                    if ((GpuAuto && IsPlugged()) || (ForceGPU && GpuMode == AsusACPI.GPUModeStandard))
                    {
                        if (delay > 0) Thread.Sleep(delay);
                        SetGPUEco(0);
                        return true;
                    }
                if (eco == 0)
                    if ((GpuAuto && !IsPlugged()) || (ForceGPU && GpuMode == AsusACPI.GPUModeEco))
                    {

                        if (Program.acpi.IsXGConnected()) return false;
                        if (HardwareControl.IsUsedGPU())
                        {
                            DialogResult dialogResult = settings.ShowMessage(Properties.Strings.AlertDGPU, Properties.Strings.AlertDGPUTitle, MessageBoxButtons.YesNo);
                            if (dialogResult == DialogResult.No) return false;
                        }
                        else if (GpuAuto && Program.acpi.IsExternalDisplayConnected())
                        {
                            DialogResult dialogResult = settings.ShowMessage(Properties.Strings.AlertExternalDisplay, Properties.Strings.AlertDGPUTitle, MessageBoxButtons.YesNo);
                            if (dialogResult == DialogResult.No) return false;
                        }

                        if (delay > 0) Thread.Sleep(delay);
                        SetGPUEco(1);
                        return true;
                    }
            }

            return false;

        }


        public void SafelyUndockXGM(bool silent = false)
        {
            Task.Run(async () =>
            {
                settings.LockGPUModes();
                try
                {
                    Logger.WriteLine("XGM Safety Interlock: Initiating safe undock sequence...");
                    Program.toast?.RunToast("Safely Parking ROG XG Mobile PCIe Link...");

                    // 1. Terminate any lingering GPU applications to ensure VRAM is released cleanly
                    HardwareControl.KillGPUApps();
                    XGM.Reset();
                    await Task.Delay(100);
                    XGM.NotifyShutdown();
                    HardwareControl.DisposeGpuControl();
                    XGM.InvalidateCache();
                    await Task.Delay(500);

                    // 2. Command ASUS ACPI to disconnect PCIe bus
                    Program.acpi.DeviceSet(AsusACPI.GPUXG, 0, "GPU XGM");
                    Logger.WriteLine("XGM Safety Interlock: PCIe bus disconnected via ACPI");

                    // 3. Allow bus negotiation and driver teardown
                    await Task.Delay(TimeSpan.FromSeconds(12));

                    // 4. Reinitialize internal laptop graphics control
                    HardwareControl.RecreateGpuControl();
                    Battery.BatteryControl.OnXgmDisconnected();

                    // 5. Signal user that physical detachment is safe
                    Logger.WriteLine("XGM Safety Interlock: Safe to unlatch");
                    Program.toast?.RunToast("SAFE TO UNLATCH: XG Mobile PCIe bus parked. Unlock cable latch now.");
                    try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("XGM Safety Interlock error: " + ex.Message);
                }
                finally
                {
                    if (settings.IsHandleCreated && !settings.IsDisposed)
                    {
                        settings.BeginInvoke(delegate
                        {
                            InitGPUMode();
                        });
                    }
                }
            });
        }

        public void ToggleXGM(bool silent = false)
        {
            if (Program.acpi.DeviceGet(AsusACPI.GPUXG) == 1)
            {
                if (silent)
                {
                    SafelyUndockXGM(true);
                    return;
                }
                DialogResult dialogResult = settings.ShowMessage("Are you ready to safely undock your ROG XG Mobile? Active GPU applications will be closed and the PCIe connection will be parked.", "ROG XG Mobile Safety Interlock", MessageBoxButtons.YesNo);
                if (dialogResult == DialogResult.Yes)
                {
                    SafelyUndockXGM(false);
                }
                return;
            }

            Task.Run(async () =>
            {
                settings.LockGPUModes();
                try
                {
                    // If in Eco mode, wake up graphics subsystem first so the PCIe link can handshake
                    if (Program.acpi.DeviceGet(AsusACPI.GPUEco) == 1)
                    {
                        Logger.WriteLine("Exiting Eco mode before activating XGM");
                        SetGPUEco(0);
                        await Task.Delay(1000);
                    }

                    HardwareControl.DisposeGpuControl();
                    XGM.InvalidateCache();
                    if (AppConfig.Is("xgm_special"))
                        Program.acpi.DeviceSet(AsusACPI.GPUXG, 0x101, "GPU XGM");
                    else
                        Program.acpi.DeviceSet(AsusACPI.GPUXG, 1, "GPU XGM");

                    XGM.Init();

                    await Task.Delay(TimeSpan.FromSeconds(15));
                    await HardwareControl.RecreateGpuControlWithRetry(6, 5);

                    XGM.Init();

                    if (AppConfig.IsApplyFans() || XGM.IsIndependentFanEnabled())
                    {
                        byte[] xgmCurve = AppConfig.GetFanConfig(AsusFan.XGM);
                        if (AsusACPI.IsInvalidCurve(xgmCurve)) xgmCurve = AppConfig.GetDefaultCurve(AsusFan.XGM);
                        XGM.SetFan(xgmCurve);
                    }
                    else
                    {
                        XGM.Reset();
                    }

                    Battery.BatteryControl.OnXgmConnected();
                    Program.toast?.RunToast("XG Mobile Activated");
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("XGM Activate error: " + ex.Message);
                }
                finally
                {
                    if (settings.IsHandleCreated && !settings.IsDisposed)
                    {
                        settings.BeginInvoke(delegate
                        {
                            InitGPUMode();
                        });
                    }
                }
            });
        }

        public void KillGPUApps()
        {
            if (HardwareControl.GpuControl is not null)
            {
                HardwareControl.GpuControl.KillGPUApps();
            }
        }

        public void CaptureNvBootState()
        {
            nvRestartPending = Program.acpi.IsNVidiaGPU() && Program.acpi.DeviceGet(AsusACPI.GPUEco) == 1;
        }

        public void CheckStandardHalfState()
        {
            if (gpuMode != AsusACPI.GPUModeStandard || HardwareControl.GpuControl is not null) return;

            Logger.WriteLine("Standard half-state");
            if (!AppConfig.IsStandardForceFix()) return;

            Task.Run(async () =>
            {
                Program.acpi.DeviceSet(AsusACPI.GPUEco, 0, "GPUStandard Force Fix");
                await Task.Delay(TimeSpan.FromMilliseconds(AppConfig.Get("nv_delay", 5000)));
                HardwareControl.RecreateGpuControl();
            });
        }

        public void StandardModeFix()
        {
            if (!AppConfig.IsStandardModeFix()) return;
            if (Program.acpi.DeviceGet(AsusACPI.GPUMux) == 0) return; // Ultimate mode

            Logger.WriteLine("Forcing Standard Mode on shutdown");
            Program.acpi.SetGPUEco(0);
        }

        public static string? gpuError = null;

        public static void CheckGpuError() => Task.Run(() =>
        {
            string? error = DeviceHelper.GetGpuError();
            if (gpuError == error) return;
            gpuError = error;
            if (error != null) Logger.WriteLine(error);
            Program.settingsForm.VisualiseGPUMode();
        });

    }
}
