using System.Drawing.Drawing2D;

namespace Scope;

internal static class Theme
{
    internal static readonly Color Base = Color.FromArgb(10, 17, 27);
    internal static readonly Color Panel = Color.FromArgb(19, 31, 46);
    internal static readonly Color Grid = Color.FromArgb(45, 62, 81);
    internal static readonly Color Muted = Color.FromArgb(165, 187, 210);
    internal static readonly Color Mint = Color.FromArgb(102, 245, 196);
    internal static readonly Color Blue = Color.FromArgb(106, 179, 255);
}

internal sealed class Plot : Control
{
    readonly bool fft;
    double[] data = [];
    string axis = "", info = "";

    internal Plot(bool frequency)
    {
        fft = frequency;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Panel;
        Dock = DockStyle.Fill;
        Margin = new(0, 4, 0, 6);
    }

    internal void ShowValues(double[] array, string caption, string end)
    {
        data = array;
        info = caption;
        axis = end;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float scale = DeviceDpi / 96f;
        float w = Width / scale, h = Height / scale;
        if (w < 180 || h < 100) return;
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = new Font("Segoe UI", 14, FontStyle.Regular, GraphicsUnit.Pixel);
        using var title = new Font("Segoe UI", 16, FontStyle.Bold, GraphicsUnit.Pixel);
        using var muted = new SolidBrush(Theme.Muted);
        using var grid = new Pen(Theme.Grid);
        using var accent = new SolidBrush(fft ? Theme.Blue : Theme.Mint);
        g.DrawString(fft ? "FFT spectrum   /   counts" : "ADC waveform   /   counts",
            title, accent, 18, 10);
        if (data.Length == 0) return;
        void Right(string text, float x, float y) =>
            g.DrawString(text, font, muted, x - g.MeasureString(text, font).Width, y);
        Right(info, w - 22, 12);
        const float left = 75, top = 48;
        float dx = w - left - 25, dy = h - top - 35;
        double max = data.Max(), min = fft ? 0 : data.Min();
        double pad = Math.Max(1, (max - min) * .08);
        double lo = fft ? 0 : Math.Floor(min - pad), hi = Math.Ceiling(max + pad);
        float Y(double value) => top + dy * (float)((hi - value) / (hi - lo));
        for (int i = 0; i <= 4; i++)
        {
            float x = left + dx * i / 4, y = top + dy * i / 4;
            g.DrawLine(grid, x, top, x, top + dy);
            g.DrawLine(grid, left, y, left + dx, y);
            Right($"{hi - (hi - lo) * i / 4:0.#}", left - 8, y - 9);
        }
        g.DrawString("0", font, muted, left - 4, h - 27);
        Right(axis, left + dx, h - 27);
        var points = new PointF[data.Length];
        for (int i = 0; i < data.Length; i++)
            points[i] = new(left + dx * i / (data.Length - 1), Y(data[i]));
        using var line = new Pen(accent, 1.45f);
        g.DrawLines(line, points);
        if (fft && max > 0)
        {
            var peak = points[Array.IndexOf(data, max)];
            g.FillEllipse(accent, peak.X - 4, peak.Y - 4, 8, 8);
        }
    }
}
