using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZG.Mcp.Revit.UI
{
    internal static class RibbonIcons
    {
        public static ImageSource CreateStatusIcon(bool running, int size)
        {
            Color fill = running ? Color.FromRgb(22, 163, 74) : Color.FromRgb(100, 116, 139);
            Color stroke = running ? Color.FromRgb(21, 128, 61) : Color.FromRgb(71, 85, 105);
            return RenderBadge(size, fill, stroke, running ? "ON" : "OFF");
        }

        public static ImageSource CreateCopyIcon(int size)
        {
            return RenderBadge(size, Color.FromRgb(37, 99, 235), Color.FromRgb(29, 78, 216), "CFG");
        }

        public static ImageSource CreateLogIcon(int size)
        {
            return RenderBadge(size, Color.FromRgb(30, 41, 59), Color.FromRgb(15, 23, 42), "LOG");
        }

        private static ImageSource RenderBadge(int size, Color fill, Color stroke, string label)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                double pad = size * 0.08;
                double radius = size * 0.22;
                var rect = new Rect(pad, pad, size - pad * 2, size - pad * 2);

                var fillBrush = new SolidColorBrush(fill);
                var strokePen = new Pen(new SolidColorBrush(stroke), size >= 32 ? 1.5 : 1.0);
                dc.DrawRoundedRectangle(fillBrush, strokePen, rect, radius, radius);

                // Inner dot or glyph
                if (size >= 24)
                {
                    var ft = new FormattedText(
                        label,
                        System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                        size * 0.30,
                        Brushes.White,
                        1.0);
                    double tx = (size - ft.Width) / 2.0;
                    double ty = (size - ft.Height) / 2.0;
                    dc.DrawText(ft, new Point(tx, ty));
                }
                else
                {
                    double r = size * 0.20;
                    dc.DrawEllipse(Brushes.White, null, new Point(size / 2.0, size / 2.0), r, r);
                }
            }

            var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            bmp.Freeze();
            return bmp;
        }
    }
}
