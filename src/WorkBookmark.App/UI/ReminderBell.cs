using System.Drawing.Drawing2D;

namespace WorkBookmark.App.UI;

internal static class ReminderBell
{
    // Draw the same silhouette on both surfaces, independently of the installed emoji fonts.
    internal static void Draw(Graphics graphics, Rectangle bounds)
    {
        int size = Math.Min(bounds.Width, bounds.Height);
        if (size <= 0) return;
        var state = graphics.Save();
        try
        {
            graphics.TranslateTransform(bounds.Left + (bounds.Width - size) / 2f, bounds.Top + (bounds.Height - size) / 2f);
            graphics.ScaleTransform(size / 20f, size / 20f);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var ink = new SolidBrush(SystemInformation.HighContrast ? Color.Black : UiStyle.Accent);
            using var bell = new GraphicsPath();
            bell.AddBezier(2, 14, 2, 13, 4, 12, 4, 9);
            bell.AddBezier(4, 9, 4, 5, 6, 3, 10, 3);
            bell.AddBezier(10, 3, 14, 3, 16, 5, 16, 9);
            bell.AddBezier(16, 9, 16, 12, 18, 13, 18, 14);
            bell.AddArc(16, 13, 2, 2, 0, 90);
            bell.AddArc(2, 13, 2, 2, 90, 90);
            bell.CloseFigure();
            graphics.FillEllipse(ink, 8.5f, 1, 3, 4);
            graphics.FillPath(ink, bell);
            graphics.FillPie(ink, 7, 13, 6, 6, 0, 180);
        }
        finally { graphics.Restore(state); }
    }
}
