using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZG.Mcp.Revit.UI
{
    internal static class RibbonIcons
    {
        /// <summary>
        /// Renders the ZG MCP ribbon button icon with a top-right status dot (green = running, grey = stopped).
        /// </summary>
        public static ImageSource CreateZgMcpIcon(bool running, int size)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                double pad = size * 0.08;
                double radius = size * 0.22;
                var rect = new Rect(pad, pad, size - pad * 2, size - pad * 2);

                var bgBrush = new SolidColorBrush(Color.FromRgb(30, 41, 59));
                var borderPen = new Pen(new SolidColorBrush(Color.FromRgb(15, 23, 42)), size >= 32 ? 1.2 : 0.8);
                dc.DrawRoundedRectangle(bgBrush, borderPen, rect, radius, radius);

                // Bold "ZG" emblem centered slightly lower-left so the status dot sits cleanly in top-right.
                var ft = new FormattedText(
                    "ZG",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    size >= 32 ? size * 0.38 : size * 0.42,
                    Brushes.White,
                    1.0);
                double tx = (size - ft.Width) / 2.0 - size * 0.04;
                double ty = (size - ft.Height) / 2.0 + size * 0.04;
                dc.DrawText(ft, new Point(tx, ty));

                // Status dot: green when running, grey when stopped.
                Color dotColor = running ? Color.FromRgb(34, 197, 94) : Color.FromRgb(148, 163, 184);
                double dotRadius = size >= 32 ? size * 0.16 : size * 0.19;
                double cx = size - pad - dotRadius * 0.95;
                double cy = pad + dotRadius * 0.95;
                var ringPen = new Pen(Brushes.White, size >= 32 ? 1.5 : 1.0);
                dc.DrawEllipse(new SolidColorBrush(dotColor), ringPen, new Point(cx, cy), dotRadius, dotRadius);
            }

            var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            bmp.Freeze();
            return bmp;
        }
    }
}
