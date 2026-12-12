using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ForHonorQuickActions
{
internal static class EdgeFadeAppearance
{
    internal static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(2 * radius, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static Bitmap FeatheredLogo(Icon icon)
    {
        using (var artwork = typeof(EdgeFadeAppearance).Assembly.GetManifestResourceStream("ForHonorQuickActions.Logo.png"))
        using (var source = artwork == null ? icon.ToBitmap() : new Bitmap(artwork))
        {
            var bitmap = new Bitmap(source);
            var radius = (Math.Min(bitmap.Width, bitmap.Height) - 1) / 2.0;
            for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
            {
                var dx = x + 0.5 - bitmap.Width / 2.0;
                var dy = y + 0.5 - bitmap.Height / 2.0;
                var distance = Math.Sqrt(dx * dx + dy * dy) / radius;
                if (distance <= 0.76) continue;

                var color = bitmap.GetPixel(x, y);
                var coverage = Math.Max(0, (1 - distance) / 0.24);
                bitmap.SetPixel(x, y, Color.FromArgb((int)Math.Round(color.A * coverage), color));
            }
            return bitmap;
        }
    }
}

internal sealed class AnimatedButton : Button
{
    private const double HoverMilliseconds = 201;
    private readonly Timer animationTimer = new Timer { Interval = 15 };
    private readonly Stopwatch animationClock = new Stopwatch();
    private double hoverAmount, animationStart, animationTarget;
    private bool pointerInside;
    private bool mousePressed;
    private Color borderHover;

    internal bool TitleBarButton { get; set; }

    public AnimatedButton()
    {
        FlatStyle = FlatStyle.Flat;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        animationTimer.Tick += delegate { AdvanceAnimation(); };
    }

    public void SetColors(Color normal, Color hover)
    {
        BackColor = normal;
        borderHover = hover;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs args)
    {
        base.OnMouseEnter(args);
        pointerInside = true;
        AnimateHover(1);
    }

    protected override void OnMouseLeave(EventArgs args)
    {
        base.OnMouseLeave(args);
        pointerInside = false;
        AnimateHover(0);
    }

    protected override void OnMouseDown(MouseEventArgs args)
    {
        base.OnMouseDown(args);
        mousePressed = args.Button == MouseButtons.Left;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs args)
    {
        mousePressed = false;
        Invalidate();
        base.OnMouseUp(args);
    }

    protected override void OnMouseCaptureChanged(EventArgs args)
    {
        mousePressed = false;
        Invalidate();
        base.OnMouseCaptureChanged(args);
    }

    protected override void OnEnabledChanged(EventArgs args)
    {
        base.OnEnabledChanged(args);
        if (!Enabled)
        {
            mousePressed = false;
            AnimateHover(0);
        }
    }

    protected override void OnVisibleChanged(EventArgs args)
    {
        base.OnVisibleChanged(args);
        if (!Visible)
        {
            pointerInside = mousePressed = false;
            AnimateHover(0);
        }
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        var background = BackColor;
        for (Control parent = Parent; parent != null; parent = parent.Parent)
        {
            if (parent.BackColor.A != 255) continue;
            background = parent.BackColor;
            break;
        }

        args.Graphics.Clear(background);
        var inset = TitleBarButton ? 4 : 0.5f;
        var bounds = new RectangleF(inset, inset, Width - 2 * inset, Height - 2 * inset);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var focused = Focused && ShowFocusCues;
        var emphasis = focused ? 1 : hoverAmount;
        var pressed = Enabled && mousePressed && pointerInside;
        var normal = TitleBarButton ? background : BackColor;
        var fill = !Enabled ? Blend(normal, background, 0.6) :
            TitleBarButton ? Blend(normal, Color.White, pressed ? 0.13 : 0.08 * emphasis) :
            pressed ? Blend(normal, Color.Black, 0.11) : normal;
        var edge = Blend(fill, Color.White, 0.07);
        var hoverEdge = Blend(borderHover, Color.White, 0.26);
        using (var path = EdgeFadeAppearance.RoundedRectangle(bounds, TitleBarButton ? 6 : 12))
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(focused ? Color.FromArgb(229, 242, 255) :
            Blend(edge, hoverEdge, Enabled ? emphasis : 0)))
        {
            args.Graphics.FillPath(brush, path);
            if (!TitleBarButton || focused) args.Graphics.DrawPath(pen, path);
        }

        var textColor = Enabled ? (TitleBarButton ? Blend(ForeColor, Color.White, emphasis) : ForeColor) :
            Blend(ForeColor, background, 0.55);
        var leftAligned = TextAlign == ContentAlignment.MiddleLeft;
        var textBounds = leftAligned ? Rectangle.Inflate(ClientRectangle, -10, 0) : ClientRectangle;
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | (leftAligned ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(args.Graphics, Text, Font, textBounds, textColor, flags);
    }

    private void AnimateHover(double target)
    {
        if (Disposing || IsDisposed) return;
        animationTarget = target;
        if (!Visible || !Enabled || !SystemInformation.UIEffectsEnabled || SystemInformation.HighContrast)
        {
            hoverAmount = target;
            animationTimer.Stop();
            Invalidate();
            return;
        }

        animationStart = hoverAmount;
        animationClock.Restart();
        animationTimer.Start();
    }

    private void AdvanceAnimation()
    {
        var time = Math.Min(1, animationClock.Elapsed.TotalMilliseconds / HoverMilliseconds);
        var easeOut = 1 - (1 - time) * (1 - time);
        hoverAmount = animationStart + (animationTarget - animationStart) * easeOut;
        if (time == 1) animationTimer.Stop();
        Invalidate();
    }

    private static Color Blend(Color from, Color to, double amount)
    {
        return Color.FromArgb(
            (int)Math.Round(from.R + (to.R - from.R) * amount),
            (int)Math.Round(from.G + (to.G - from.G) * amount),
            (int)Math.Round(from.B + (to.B - from.B) * amount));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) animationTimer.Dispose();
        base.Dispose(disposing);
    }
}
}
