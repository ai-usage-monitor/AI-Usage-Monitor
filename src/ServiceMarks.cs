using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace UsageMonitor;

/// <summary>
/// The services' own drawn marks (cloud, open book, two birds, astronaut) and how their names move with them: service-marks.js of
/// the 3D office. A sheet has 16 cells of 54 px a row; cells 0-149 are 6 s at 25 a second, cell 150 is the resting pose.
/// </summary>
internal static class ServiceMarks
{
    internal const int Fps = 25, Rest = 150, Cell = 54, Columns = 16;
    /// <summary>The letter moves count in these units: the font size is 78 of them.</summary>
    internal const float Em = 78;
    private const double Loop = 6;

    // Where the loop starts (the pose it rests in again) and the room between the letters of the name.
    private static (double Start, float Gap) Of(ServiceKind kind) => kind switch
    {
        ServiceKind.Claude => (3.6, 13), ServiceKind.Codex => (2.9, 5), ServiceKind.Gemini => (0, 3), _ => (0, 2)
    };
    internal static int Home(ServiceKind kind) => (int)Math.Round(Of(kind).Start * Fps, MidpointRounding.AwayFromZero);
    internal static float Gap(ServiceKind kind) => Of(kind).Gap;

    /// <summary>One mark's place in its loop. It starts at its home pose; work over, it plays on to that pose and rests.</summary>
    internal struct Clock
    {
        private bool moving;
        private double since;

        internal int Advance(double time, ServiceKind kind)
        {
            if (!moving)
            {
                moving = true;
                since = time;
            }
            since = Math.Min(since, time);
            return (Home(kind) + (int)((time - since) * Fps + 1e-6)) % Rest;
        }

        internal int Stop() { moving = false; return Rest; }
    }

    /// <summary>A letter's shape (2x2), shift from its resting place and added weight in units of <see cref="Em"/>, and opacity.</summary>
    internal readonly record struct Pose(float A, float B, float C, float D, float X, float Y, float Weight, float Opacity);

    // [start, seconds] of the pages baked into the book; page n turns letter n % 5.
    private static readonly (double Start, double Seconds)[] Pages =
    [
        .. Enumerable.Range(0, 5).Select(i => (.05 + i * .14, .72)), (1.65, 1.15),
        .. Enumerable.Range(0, 8).Select(i => (2.98 + i * .15, .72)), (4.84, 1.1)
    ];
    private static readonly double[] Puffs = [0, 2.5, 4.6, 1.2, 3.6, 5.6];

    internal static Pose Letter(ServiceKind kind, int index, int frame)
    {
        if (frame >= Rest) return new(1, 0, 0, 1, 0, 0, 0, 1);
        double t = frame / (double)Fps;
        static double Part(double x) => x - Math.Floor(x);
        static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * x * (x * (x * 6 - 15) + 10); }
        double Wave(double turns, double shift) => Math.Sin(Math.Tau * t * turns / Loop + shift);
        switch (kind)
        {
            case ServiceKind.Claude: // each letter drifts up and down while the puff is a ball, and swells softly while it is a cloud
            {
                double u = Part(t / Loop), a = Puffs[index % Puffs.Length], d = Math.Abs(index - 2.5) * .012;
                double open = Smooth((u - .24 - d) / .26) * (1 - Smooth((u - .8 + d) / .17)), burst = Smooth((u - .27 - d) / .17) * (1 - Smooth((u - .46 - d) / .17));
                double w = (1 + Wave(3, a)) / 2, k = .07 * w + open * (.1 + .8 * w) * (1 - .75 * burst) + .95 * burst, j = Wave(6, a * 1.7) * open, z = .94 + .4 * k;
                double ball = 1 - Smooth((u - .2) / .2) * (1 - Smooth((u - .82) / .15)), drift = ball * (Wave(2, .6) * 3 + Wave(3, index * 2.4) * 8);
                return new((float)(z + .04 * j), 0, 0, (float)(z - .04 * j), 0, (float)(-3 + 9 * k + drift), (float)(.1 + 3 * k), 1);
            }
            case ServiceKind.Gemini: // letters hop in turn, like the two birds
            {
                double air = Math.Clamp((Part(t / 1.2 + (index % 2 == 1 ? .5 : 0)) - .05) / .43, 0, 1);
                return new(1, 0, 0, 1, 0, (float)(-88 * air * (1 - air)), 0, 1);
            }
            case ServiceKind.Codex: // one page, one letter
            {
                double q = 0;
                for (int n = 0; n < Pages.Length; n++)
                {
                    double v = (t - Pages[n].Start) / Pages[n].Seconds;
                    if (n % 5 == index && v > 0 && v < 1) q = Smooth(v);
                }
                double c = Math.Cos(Math.PI * q), s = Math.Sin(Math.PI * q);
                return new((float)Math.Max(.05, Math.Abs(c)), (float)((c < 0 ? .2 : -.2) * s), 0, (float)(1 + .1 * s),
                    (float)((q - .5) * s * 10), (float)(-9 * s), 0, (float)(1 - .44 * s));
            }
            default: // drifts, never tilts
            {
                double a = index * 2.4;
                return new(1, 0, 0, 1, (float)(Wave(1, a) * 1.2), (float)(Wave(2, .6) * 4 + Wave(2, a) * 8), 0, 1);
            }
        }
    }

    /// <summary>The sheet, opened into a bitmap of its own that draws fast; the caller keeps and disposes it.</summary>
    internal static Bitmap Sheet(ServiceKind kind)
    {
        using var stream = typeof(ServiceMarks).Assembly.GetManifestResourceStream("Mark-" + kind.ToString().ToLowerInvariant() + ".png")!;
        using var image = new Bitmap(stream);
        var sheet = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(sheet);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(image, new Rectangle(0, 0, image.Width, image.Height), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
        return sheet;
    }
}
