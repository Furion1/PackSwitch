using System.Windows;
using System.Windows.Media;

namespace PackSwitch;

/// <summary>Small drawn flags: Windows has no flag emoji.</summary>
public static class Flags
{
    const double W = 24, H = 16;

    static Brush B(string color) { var b = (Brush)new BrushConverter().ConvertFromString(color)!; b.Freeze(); return b; }

    static void Rows(DrawingContext dc, params string[] c) { for (var i = 0; i < c.Length; i++) dc.DrawRectangle(B(c[i]), null, new Rect(0, i * H / c.Length, W, H / c.Length)); }
    static void Columns(DrawingContext dc, params string[] c) { for (var i = 0; i < c.Length; i++) dc.DrawRectangle(B(c[i]), null, new Rect(i * W / c.Length, 0, W / c.Length, H)); }

    static void Shape(DrawingContext dc, string color, params Point[] p)
    {
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(p[0], true, true); c.PolyLineTo(p[1..], false, false); }
        dc.DrawGeometry(B(color), null, g);
    }

    static void Star(DrawingContext dc, string color, double x, double y, double r, double turn = 0) =>
        Shape(dc, color, Enumerable.Range(0, 10).Select(i =>
        {
            double a = turn - Math.PI / 2 + i * Math.PI / 5, k = i % 2 == 0 ? r : r * 0.382;
            return new Point(x + Math.Cos(a) * k, y + Math.Sin(a) * k);
        }).ToArray());

    static void Cross(DrawingContext dc, string color, double x, double size)
    {
        dc.DrawRectangle(B(color), null, new Rect(x - size / 2, 0, size, H));
        dc.DrawRectangle(B(color), null, new Rect(0, (H - size) / 2, W, size));
    }

    public static ImageSource? Of(string code)
    {
        var group = new DrawingGroup { ClipGeometry = new RectangleGeometry(new Rect(0, 0, W, H), 3, 3) };
        using (var dc = group.Open())
            switch (code)
            {
                case "en":
                    Rows(dc, "#012169");
                    foreach (var (color, size) in new[] { ("#FFFFFF", 3.4), ("#C8102E", 1.3) })
                    {
                        dc.DrawLine(new Pen(B(color), size), new Point(0, 0), new Point(W, H));
                        dc.DrawLine(new Pen(B(color), size), new Point(W, 0), new Point(0, H));
                    }
                    Cross(dc, "#FFFFFF", W / 2, 5.2);
                    Cross(dc, "#C8102E", W / 2, 3);
                    break;
                case "fr": Columns(dc, "#0055A4", "#FFFFFF", "#EF4135"); break;
                case "es": Rows(dc, "#AA151B", "#F1BF00", "#F1BF00", "#AA151B"); break;
                case "de": Rows(dc, "#000000", "#DD0000", "#FFCE00"); break;
                case "pt":
                    Rows(dc, "#009C3B");
                    Shape(dc, "#FFDF00", new(12, 1.6), new(22, 8), new(12, 14.4), new(2, 8));
                    dc.DrawEllipse(B("#002776"), null, new Point(12, 8), 3.6, 3.6);
                    dc.DrawLine(new Pen(B("#FFFFFF"), 0.8), new Point(8.6, 7.3), new Point(15.4, 8.9));
                    break;
                case "it": Columns(dc, "#009246", "#FFFFFF", "#CE2B37"); break;
                case "nl": Rows(dc, "#AE1C28", "#FFFFFF", "#21468B"); break;
                case "sv": Rows(dc, "#006AA7"); Cross(dc, "#FECC00", 9, 3.2); break;
                case "pl": Rows(dc, "#FFFFFF", "#DC143C"); break;
                case "cs": Rows(dc, "#FFFFFF", "#D7141A"); Shape(dc, "#11457E", new(0, 0), new(12, 8), new(0, 16)); break;
                case "ro": Columns(dc, "#002B7F", "#FCD116", "#CE1126"); break;
                case "hu": Rows(dc, "#CE2939", "#FFFFFF", "#477050"); break;
                case "tr":
                    Rows(dc, "#E30A17");
                    dc.DrawEllipse(B("#FFFFFF"), null, new Point(9, 8), 4, 4);
                    dc.DrawEllipse(B("#E30A17"), null, new Point(10, 8), 3.2, 3.2);
                    Star(dc, "#FFFFFF", 14.4, 8, 2.1, -Math.PI / 2);
                    break;
                case "ru": Rows(dc, "#FFFFFF", "#0039A6", "#D52B1E"); break;
                case "zh":
                    Rows(dc, "#DE2910");
                    Star(dc, "#FFDE00", 5, 5.2, 2.9);
                    foreach (var (x, y) in new[] { (9.6, 1.9), (11.2, 3.9), (11.2, 6.4), (9.6, 8.3) }) Star(dc, "#FFDE00", x, y, 1.05);
                    break;
                case "ja": Rows(dc, "#FFFFFF"); dc.DrawEllipse(B("#BC002D"), null, new Point(12, 8), 4.6, 4.6); break;
                default: return null;
            }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
