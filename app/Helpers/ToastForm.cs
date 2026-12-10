using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace GHelper.Helpers
{

    static class Drawing
    {

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int diameter = radius * 2;
            Size size = new Size(diameter, diameter);
            Rectangle arc = new Rectangle(bounds.Location, size);
            GraphicsPath path = new GraphicsPath();

            if (radius == 0)
            {
                path.AddRectangle(bounds);
                return path;
            }

            path.AddArc(arc, 180, 90);
            arc.X = bounds.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = bounds.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = bounds.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRoundedRectangle(this Graphics graphics, Brush brush, Rectangle bounds, int cornerRadius)
        {
            using (GraphicsPath path = RoundedRect(bounds, cornerRadius))
            {
                graphics.FillPath(brush, path);
            }
        }

        public static void DrawRoundedRectangle(this Graphics graphics, Pen pen, Rectangle bounds, int cornerRadius)
        {
            using (GraphicsPath path = RoundedRect(bounds, cornerRadius))
            {
                graphics.DrawPath(pen, path);
            }
        }
    }

    public enum ToastIcon
    {
        BrightnessUp,
        BrightnessDown,
        BacklightUp,
        BacklightDown,
        Touchpad,
        Microphone,
        MicrophoneMute,
        FnLock,
        Battery,
        Charger,
        Controller
    }

    public class ToastForm : OSDNativeForm
    {

        protected static string toastText = "Balanced";
        protected static ToastIcon? toastIcon = null;

        protected static System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        // Smooth fade animation
        private static System.Windows.Forms.Timer? _fadeTimer;
        private static byte _fadeAlpha = 0; // 0-255, matches OSDNativeForm's byte alpha
        private static byte _fadeTarget = 0;
        private static readonly Font _toastFont = new Font("Segoe UI", 36f, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly SolidBrush _toastBrush = new(Color.FromArgb(150, Color.Black));
        private static readonly SolidBrush _toastTextBrush = new(Color.White);
        private static readonly StringFormat _toastFormat = new StringFormat
        {
            LineAlignment = StringAlignment.Center,
            Alignment = StringAlignment.Center
        };

        public ToastForm()
        {
            timer.Tick += timer_Tick;
            timer.Enabled = false;
            timer.Interval = 2000;

            // Initialize fade timer
            _fadeTimer = new System.Windows.Forms.Timer { Interval = 16 }; // ~60fps
            _fadeTimer.Tick += FadeTimer_Tick;
        }

        private static void FadeTimer_Tick(object? sender, EventArgs e)
        {
            int diff = _fadeTarget - _fadeAlpha;
            if (Math.Abs(diff) < 3)
            {
                _fadeAlpha = _fadeTarget;
                _fadeTimer!.Stop();
            }
            else
            {
                _fadeAlpha += (byte)Math.Max(1, diff / 4); // Smooth easing
            }

            // Update the base class alpha field via reflection
            // OSDNativeForm stores alpha in a private field '_alpha'
            try
            {
                var field = typeof(OSDNativeForm).GetField("_alpha", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (field != null)
                {
                    field.SetValue(null, _fadeAlpha);
                }
            }
            catch { }

            // Force repaint via the instance
            if (currentInstance != null && currentInstance.Handle != nint.Zero)
            {
                currentInstance.Invalidate();
            }
        }

        private static ToastForm? currentInstance;

        private static void StartFadeIn()
        {
            _fadeTarget = 255;
            _fadeTimer!.Start();
        }

        private static void StartFadeOut()
        {
            _fadeTarget = 0;
            _fadeTimer!.Start();
        }

        protected override void PerformPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            
            // Apply fade alpha to the background brush
            int bgAlpha = (int)(_toastBrush.Color.A * _fadeAlpha / 255f);
            using var fadedBrush = new SolidBrush(Color.FromArgb(bgAlpha, Color.Black));
            e.Graphics.FillRoundedRectangle(fadedBrush, Bound, 10);

            using Bitmap? icon = toastIcon switch
            {
                ToastIcon.BrightnessUp   => Properties.Resources.brightness_up,
                ToastIcon.BrightnessDown => Properties.Resources.brightness_down,
                ToastIcon.BacklightUp    => Properties.Resources.backlight_up,
                ToastIcon.BacklightDown  => Properties.Resources.backlight_down,
                ToastIcon.Microphone     => Properties.Resources.icons8_microphone_96,
                ToastIcon.MicrophoneMute => Properties.Resources.icons8_mute_unmute_96,
                ToastIcon.Touchpad       => Properties.Resources.icons8_touchpad_96,
                ToastIcon.FnLock         => Properties.Resources.icons8_function,
                ToastIcon.Battery        => Properties.Resources.icons8_charged_battery_96,
                ToastIcon.Charger        => Properties.Resources.icons8_charging_battery_96,
                ToastIcon.Controller     => Properties.Resources.icons8_controller_96,
                _                        => null
            };

            int shiftX = 0;

            if (icon is not null)
            {
                e.Graphics.DrawImage(icon, 18, 18, 64, 64);
                shiftX = 40;
            }

            // Apply fade alpha to text
            int textAlpha = (int)(_toastTextBrush.Color.A * _fadeAlpha / 255f);
            using var fadedTextBrush = new SolidBrush(Color.FromArgb(textAlpha, Color.White));
            e.Graphics.DrawString(toastText, _toastFont, fadedTextBrush,
                new PointF(Bound.Width / 2 + shiftX, Bound.Height / 2), _toastFormat);
        }

        public static void ReadText(string text)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo();
            startInfo.FileName = "PowerShell.exe";
            startInfo.Arguments = $"-NoProfile -Command \"Add-Type -AssemblyName System.Speech; (New-Object System.Speech.Synthesis.SpeechSynthesizer).Speak('{text.Replace("'", "''").Replace("\"", "")}')\"";
            startInfo.CreateNoWindow = true;
            startInfo.UseShellExecute = false;
            Process.Start(startInfo);
        }


        public void RunToast(string text, ToastIcon? icon = null)
        {
            currentInstance = this;

            if (AppConfig.Is("disable_osd")) return;
            if (Program.settingsForm is null || Program.settingsForm.IsDisposed || !Program.settingsForm.IsHandleCreated) return;

            // BeginInvoke (not Invoke) so background callers never block/deadlock on the UI thread
            Program.settingsForm.BeginInvoke(delegate
            {
                timer.Stop();

                toastText = text;
                toastIcon = icon;

                nint dpiContext = User32.SetThreadDpiAwarenessContext(User32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

                Screen screen1 = Screen.FromHandle(Handle);

                Width = Math.Max(300, 100 + toastText.Length * 22);
                Height = 100;
                X = (screen1.Bounds.Width - Width) / 2;
                Y = screen1.Bounds.Height - 300 - Height;

                // Ensure layered window style for alpha blending
                Show();
                User32.SetThreadDpiAwarenessContext(dpiContext);

                // Start fade in from 0 to full opacity
                _fadeAlpha = 0;
                StartFadeIn();

                // After fade in completes, start the dismiss timer
                timer.Start();

                Program.settingsForm.AccessibilityObject.RaiseAutomationNotification(
                    System.Windows.Forms.Automation.AutomationNotificationKind.ActionCompleted,
                    System.Windows.Forms.Automation.AutomationNotificationProcessing.MostRecent,
                    text);

            });

        }

        private void timer_Tick(object? sender, EventArgs e)
        {
            timer.Stop();
            // Fade out, then hide after animation completes
            StartFadeOut();
            // Schedule hide after fade out duration using settingsForm's timer
            System.Threading.Thread.Sleep(300);
            if (Handle != nint.Zero)
            {
                Hide();
            }
        }

    }
}