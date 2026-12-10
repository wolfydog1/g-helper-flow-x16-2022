using System.Drawing.Drawing2D;

namespace GHelper.UI
{
    public class RCheckBox : CheckBox
    {
        private int borderRadius = 5;
        public int BorderRadius
        {
            get => borderRadius;
            set => borderRadius = value;
        }

        // Smooth hover animation
        private float _hoverAlpha = 0f;
        private float _hoverTarget = 0f;
        private readonly System.Windows.Forms.Timer _hoverAnimTimer = new() { Interval = 16 }; // ~60fps

        public RCheckBox()
        {
            DoubleBuffered = true;
            UseMnemonic = false;

            _hoverAnimTimer.Tick += (s, e) =>
            {
                float diff = _hoverTarget - _hoverAlpha;
                if (Math.Abs(diff) < 0.01f)
                {
                    _hoverAlpha = _hoverTarget;
                    _hoverAnimTimer.Stop();
                }
                else
                {
                    _hoverAlpha += diff * 0.25f;
                }
                Invalidate();
            };
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hoverTarget = 1f;
            _hoverAnimTimer.Start();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverTarget = 0f;
            _hoverAnimTimer.Start();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            base.OnPaint(pevent);

            if (Parent is not Panel parentPn || !parentPn.Name.Contains("Header") || FlatAppearance.BorderColor.A == 0 || RForm.flatTheme) return;

            float ratio = pevent.Graphics.DpiX / 192.0f;
            int radius = (int)Math.Round(ratio * borderRadius, MidpointRounding.AwayFromZero);

            Rectangle borderRect = new Rectangle(0, 0, ClientRectangle.Width - 1, ClientRectangle.Height - 1);
            Color sideColor = FlatAppearance.BorderColor.A > 0 ? FlatAppearance.BorderColor : RForm.borderSecond;

            pevent.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using GraphicsPath roundedPath = RComboBox.RoundedRect(borderRect, radius, radius);
            using GraphicsPath cutoutPath = new GraphicsPath();
            using Brush parentBrush = new SolidBrush(Parent.BackColor);
            {
                cutoutPath.AddRectangle(ClientRectangle);
                cutoutPath.AddPath(roundedPath, false);
                cutoutPath.FillMode = FillMode.Alternate;
                pevent.Graphics.FillPath(parentBrush, cutoutPath);
            }

            // Subtle hover highlight
            if (_hoverAlpha > 0.01f)
            {
                int highlightAlpha = (int)(_hoverAlpha * 25); // Subtle white overlay
                using var hoverBrush = new SolidBrush(Color.FromArgb(highlightAlpha, 255, 255, 255));
                pevent.Graphics.FillPath(hoverBrush, roundedPath);
            }

            ControlHelper.DrawGradientBorder(pevent.Graphics, borderRect, sideColor, radius, 1f, PenAlignment.Center);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _hoverAnimTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}