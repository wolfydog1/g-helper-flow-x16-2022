using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace GHelper.UI
{
    public class RTrackBar : TrackBar
    {
        private const int WM_PAINT = 0x000F;

        private const int TBM_GETCHANNELRECT = 0x041A;
        private const int TBM_GETTHUMBRECT = 0x0419;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        public RTrackBar()
        {
            DoubleBuffered = true;
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Announce($"{AccessibleName}, slider, {Value}");
        }

        protected override void OnValueChanged(EventArgs e)
        {
            base.OnValueChanged(e);
            if (Focused) Announce(Value.ToString());
        }

        private void Announce(string text)
        {
            try
            {
                AccessibilityObject.RaiseAutomationNotification(
                    System.Windows.Forms.Automation.AutomationNotificationKind.Other,
                    System.Windows.Forms.Automation.AutomationNotificationProcessing.MostRecent,
                    text);
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);

            if (m.Msg == WM_PAINT)
            {
                PaintChannel();
            }
        }

        private void PaintChannel()
        {
            RECT channelRect = new();
            SendMessage(Handle, TBM_GETCHANNELRECT, 0, ref channelRect);

            RECT thumbRect = new();
            SendMessage(Handle, TBM_GETTHUMBRECT, 0, ref thumbRect);

            using var g = Graphics.FromHwnd(Handle);
            
            int channelHeight = channelRect.Bottom - channelRect.Top;
            int channelCenter = channelRect.Top + channelHeight / 2;
            
            // Draw unfilled track (dim)
            using var emptyBrush = new SolidBrush(RForm.chartGrid);
            int channelWidth = channelRect.Right - channelRect.Left;
            g.FillRectangle(emptyBrush, channelRect.Left, channelRect.Top, channelWidth, channelHeight);
            
            // Draw filled track with gradient (from left to thumb)
            if (thumbRect.Left > channelRect.Left)
            {
                using var gradBrush = new LinearGradientBrush(
                    new Point(channelRect.Left, channelCenter - channelHeight / 2),
                    new Point(thumbRect.Left, channelCenter + channelHeight / 2),
                    RForm.borderMain,
                    Color.FromArgb(180, RForm.borderMain.R, RForm.borderMain.G, RForm.borderMain.B));
                g.FillRectangle(gradBrush, channelRect.Left, channelRect.Top,
                    thumbRect.Left - channelRect.Left, channelHeight);
            }

            // Draw unfilled track (right side, after thumb)
            if (thumbRect.Right < channelRect.Right)
            {
                g.FillRectangle(emptyBrush,
                    thumbRect.Right, channelRect.Top,
                    channelRect.Right - thumbRect.Right, channelHeight);
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, ref RECT lParam);
    }
}