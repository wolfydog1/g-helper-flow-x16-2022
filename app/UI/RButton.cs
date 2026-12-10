using System.Drawing.Drawing2D;

namespace GHelper.UI
{
    public class RButton : Button
    {

        // Design tokens
        private const float HoverShiftAmount = 0.055f;
        private const float ActiveTopLighten = 0.18f;
        private const float RestTopLighten = 0.12f;
        private const int ActiveBgTopAlpha = 46;
        private const float ActiveBgEndFraction = 0.42f;

        private int borderSize = 5;
        private bool _isHovered = false;
        private bool _isPressed = false;
        private float _hoverAlpha = 0f; // Smooth hover transition (0-1)
        private readonly System.Windows.Forms.Timer _hoverAnimTimer = new() { Interval = 16 }; // ~60fps
        private float _hoverAnimTarget = 0f;

        private int borderRadius = 8;
        public int BorderRadius
        {
            get { return borderRadius; }
            set
            {
                borderRadius = value;
            }
        }

        private Color borderColor = Color.Transparent;
        public Color BorderColor
        {
            get { return borderColor; }
            set
            {
                if (borderColor != value)
                {
                    borderColor = value;
                    Invalidate();
                }
            }
        }


        private bool activated = false;
        public bool Activated
        {
            get { return activated; }
            set
            {
                if (activated != value)
                {
                    activated = value;
                    Invalidate();
                }
                AccessibleDescription = activated ? "Active" : null;
            }
        }

        private bool secondary = false;
        public bool Secondary
        {
            get { return secondary; }
            set
            {
                if (secondary != value)
                {
                    secondary = value;
                    Invalidate();
                }
            }
        }

        public bool Borderless { get; set; } = false;

        protected override bool ShowFocusCues => false;

        public RButton()
        {
            DoubleBuffered = true;
            UseMnemonic = false;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColorChanged += (s, e) => UpdateHoverColor();
            UpdateHoverColor();
            
            _hoverAnimTimer.Tick += (s, e) =>
            {
                float diff = _hoverAnimTarget - _hoverAlpha;
                if (Math.Abs(diff) < 0.01f)
                {
                    _hoverAlpha = _hoverAnimTarget;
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
            _isHovered = true;
            _hoverAnimTarget = 1f;
            _hoverAnimTimer.Start();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _isHovered = false;
            _isPressed = false;
            _hoverAnimTarget = 0f;
            _hoverAnimTimer.Start();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left) _isPressed = true;
            base.OnMouseDown(mevent);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            _isPressed = false;
            base.OnMouseUp(mevent);
            Invalidate();
        }

        private void UpdateHoverColor()
        {
            int lum = (BackColor.R * 30 + BackColor.G * 59 + BackColor.B * 11) / 100;
            Color target = lum > 128 ? Color.Black : Color.White;
            FlatAppearance.MouseOverBackColor = Shift(BackColor, target, HoverShiftAmount);
            FlatAppearance.MouseDownBackColor = Shift(BackColor, target, HoverShiftAmount * 2f);
        }

        private static Color Shift(Color from, Color target, float amount)
        {
            return Color.FromArgb(from.A,
                (int)(from.R + (target.R - from.R) * amount),
                (int)(from.G + (target.G - from.G) * amount),
                (int)(from.B + (target.B - from.B) * amount));
        }

        private GraphicsPath GetFigurePath(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            float curveSize = radius * 2F;

            path.StartFigure();
            path.AddArc(rect.X, rect.Y, curveSize, curveSize, 180, 90);
            path.AddArc(rect.Right - curveSize, rect.Y, curveSize, curveSize, 270, 90);
            path.AddArc(rect.Right - curveSize, rect.Bottom - curveSize, curveSize, curveSize, 0, 90);
            path.AddArc(rect.X, rect.Bottom - curveSize, curveSize, curveSize, 90, 90);
            path.CloseFigure();
            return path;
        }


        private Size _lastRegionSize = Size.Empty;
        private int _lastRegionRadius = -1;

        protected override void OnPaint(PaintEventArgs pevent)
        {
            base.OnPaint(pevent);

            float ratio = pevent.Graphics.DpiX / 192.0f;
            bool isCompactTextButton = Image is null;
            int effectiveBorderSize = (isCompactTextButton && Height <= (int)(48 * (pevent.Graphics.DpiX / 96.0f))) ? 3 : borderSize;
            int effectiveBorderRadius = (isCompactTextButton && Height <= (int)(48 * (pevent.Graphics.DpiX / 96.0f))) ? Math.Min(borderRadius, 5) : borderRadius;

            int border = Math.Max(1, (int)Math.Round((ratio * effectiveBorderSize - 1) / 2) * 2 + 1);
            int radius = Math.Max(2, (int)Math.Round(ratio * effectiveBorderRadius, MidpointRounding.AwayFromZero));

            Rectangle rectSurface = ClientRectangle;
            int totalRadius = radius + border;

            if (isCompactTextButton)
            {
                Color baseBg = BackColor.A == 255 ? BackColor : (secondary ? RForm.buttonSecond : RForm.buttonMain);
                if (baseBg.A < 255) baseBg = Color.FromArgb(255, 36, 36, 36);
                // Use smooth hover alpha for gradual transition
                float hoverAmount = _isPressed ? HoverShiftAmount * 2f : (_isHovered ? HoverShiftAmount * _hoverAlpha : 0f);
                Color fill = !Enabled ? baseBg
                           : hoverAmount > 0 ? Shift(baseBg, Color.White, hoverAmount)
                           : baseBg;
                Color parentBg = (Parent != null && Parent.BackColor.A == 255) ? Parent.BackColor : RForm.formBack;
                if (parentBg.A < 255) parentBg = Color.FromArgb(255, 28, 28, 28);
                using (var parentBrush = new SolidBrush(parentBg))
                {
                    pevent.Graphics.FillRectangle(parentBrush, rectSurface);
                }
                using var surfaceBrush = new SolidBrush(fill);
                pevent.Graphics.FillRectangle(surfaceBrush, rectSurface);
            }

            Color ClearParentColor = (Parent != null && Parent.BackColor.A == 255) ? Parent.BackColor : RForm.formBack;
            if (ClearParentColor.A < 255) ClearParentColor = Color.FromArgb(255, 28, 28, 28);
            using (GraphicsPath pathSurface = GetFigurePath(rectSurface, totalRadius))
            using (Pen penSurface = new Pen(ClearParentColor, border))
            {
                pevent.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                if (_lastRegionSize != rectSurface.Size || _lastRegionRadius != totalRadius)
                {
                    var oldRegion = Region;
                    Region = new Region(pathSurface);
                    oldRegion?.Dispose();
                    _lastRegionSize = rectSurface.Size;
                    _lastRegionRadius = totalRadius;
                }
                pevent.Graphics.DrawPath(penSurface, pathSurface);

                bool drawActive = Enabled && !Borderless && activated && borderColor.A > 0;
                bool drawRest = Enabled && !Borderless && !activated && FlatAppearance.BorderColor.A > 0 && !RForm.flatTheme;

                if (drawActive)
                {
                    Rectangle borderRect = new Rectangle(border, border, rectSurface.Width - 2 * border, rectSurface.Height - 2 * border);

                    Color bgTop = Color.FromArgb(ActiveBgTopAlpha, borderColor);
                    Color bgTransparent = Color.FromArgb(0, borderColor);
                    float bgEndPos = ActiveBgEndFraction;

                    using (GraphicsPath bgPath = GetFigurePath(borderRect, radius))
                    using (LinearGradientBrush bgBrush = new LinearGradientBrush(
                        ControlHelper.DarkMode ? new PointF(0, borderRect.Y) : new PointF(0, borderRect.Bottom),
                        ControlHelper.DarkMode ? new PointF(0, borderRect.Bottom) : new PointF(0, borderRect.Y),
                        bgTop, bgTransparent))
                    {
                        bgBrush.InterpolationColors = new ColorBlend
                        {
                            Colors = new[] { bgTop, bgTransparent, bgTransparent },
                            Positions = new[] { 0f, bgEndPos, 1f }
                        };
                        if (!RForm.flatTheme)
                            pevent.Graphics.FillPath(bgBrush, bgPath);
                    }

                    ControlHelper.DrawGradientBorder(pevent.Graphics, borderRect, borderColor, radius, border, PenAlignment.Outset, RForm.flatTheme ? 0f : ActiveTopLighten);
                }
                else if (drawRest)
                {
                    int inset = border / 2 + 1;
                    Rectangle borderRect = new Rectangle(inset, inset, rectSurface.Width - 2 * inset, rectSurface.Height - 2 * inset);
                    ControlHelper.DrawGradientBorder(pevent.Graphics, borderRect, FlatAppearance.BorderColor, radius + border - inset, 1f, PenAlignment.Inset, RestTopLighten);
                }
            }

            if (isCompactTextButton && !string.IsNullOrEmpty(Text))
            {
                int padX = border + Math.Max(4, (int)Math.Round(6 * ratio));
                int rightReserve = (this is RColorButton rcb) ? rcb.GetSwatchReservedWidth() : 0;
                int availWidth = Math.Max(4, rectSurface.Width - (rightReserve > 0 ? (padX + rightReserve) : (2 * padX)));
                Rectangle textRect = new Rectangle(padX, border, availWidth, Math.Max(4, rectSurface.Height - 2 * border));
                TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

                Font drawFont = Font;
                float curSize = drawFont.Size;
                while (curSize > 4.5f)
                {
                    Size measured = TextRenderer.MeasureText(pevent.Graphics, Text, drawFont, new Size(int.MaxValue, int.MaxValue), flags);
                    if (measured.Width <= textRect.Width)
                        break;
                    curSize -= 0.4f;
                    drawFont = ControlHelper.GetCachedFont(drawFont.Name, curSize, drawFont.Style, drawFont.Unit);
                }

                Color fg = (ForeColor.A == 255 && ForeColor != SystemColors.ControlText) ? ForeColor : RForm.foreMain;
                if (fg.A < 255) fg = Color.White;
                Color textColor = Enabled ? fg : Color.Gray;
                TextRenderer.DrawText(pevent.Graphics, Text, drawFont, textRect, textColor, flags);
            }
            else if (!Enabled && ForeColor != SystemColors.ControlText)
            {
                var rect = pevent.ClipRectangle;
                if (Image is not null)
                {
                    rect.Y += Image.Height;
                    rect.Height -= Image.Height;
                }
                else
                {
                    using (var brush = new SolidBrush(Parent?.BackColor ?? BackColor))
                        pevent.Graphics.FillRectangle(brush, rect);
                    using (var brush = new SolidBrush(BackColor))
                        pevent.Graphics.FillRectangle(brush, rect);
                }
                TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(pevent.Graphics, Text, Font, rect, Color.Gray, flags);
            }

            if (!Enabled && !Borderless && activated && borderColor.A > 0)
            {
                Rectangle borderRect = new Rectangle(border, border, rectSurface.Width - 2 * border, rectSurface.Height - 2 * border);
                ControlHelper.DrawGradientBorder(pevent.Graphics, borderRect, borderColor, radius, border, PenAlignment.Outset, RForm.flatTheme ? 0f : ActiveTopLighten);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hoverAnimTimer?.Dispose();
            }
            base.Dispose(disposing);
        }

    }
}
