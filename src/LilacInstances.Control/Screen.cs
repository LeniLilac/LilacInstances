using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using LilacInstances.Core;

namespace LilacInstances.Control;

/// <summary>
/// Captures this session's screen. Agents work in "view" pixels: large desktops are scaled down to a size AI models
/// see without resizing it again themselves, which would shift every coordinate they read off the picture.
/// </summary>
internal sealed class Screen
{
    private const int MaxEdge = 1568;
    private const double MaxPixels = 1_150_000;
    private const int LargePng = 900_000;

    private readonly Rectangle bounds = new(
        Native.GetSystemMetrics(76), Native.GetSystemMetrics(77), Native.GetSystemMetrics(78), Native.GetSystemMetrics(79));
    private readonly double scale;

    public Screen()
    {
        scale = Math.Min(1, Math.Min((double)MaxEdge / Math.Max(bounds.Width, bounds.Height), Math.Sqrt(MaxPixels / ((double)bounds.Width * bounds.Height))));
        ViewSize = new Size((int)(bounds.Width * scale), (int)(bounds.Height * scale));
    }

    public Size ViewSize { get; }

    public Point ToReal(int x, int y)
    {
        if (x < 0 || y < 0 || x >= ViewSize.Width || y >= ViewSize.Height)
            throw new ArgumentException($"{x},{y} is outside the {ViewSize.Width}x{ViewSize.Height} screenshot.");
        return new Point(bounds.X + (int)((x + 0.5) / scale), bounds.Y + (int)((y + 0.5) / scale));
    }

    public Bitmap Grab()
    {
        Bitmap bitmap = new(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        try
        {
            using Graphics graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            return bitmap;
        }
        catch (Win32Exception error)
        {
            bitmap.Dispose();
            throw new InvalidOperationException("The instance's screen can't be captured right now. Open its window and keep it un-minimized.", error);
        }
    }

    /// <summary>The whole screen, or a region enlarged up to 3x. The grid is labelled in view pixels either way.</summary>
    public ControlImage View(Bitmap frame, string label, Rectangle? region, bool grid)
    {
        Rectangle area = Clip(region);
        double zoom = region is null ? 1 : Math.Max(1, Math.Min(3, Math.Min((double)ViewSize.Width / area.Width, (double)ViewSize.Height / area.Height)));
        using Bitmap view = new((int)(area.Width * zoom), (int)(area.Height * zoom), PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(view))
        {
            Draw(graphics, frame, new Rectangle(Point.Empty, view.Size), area);
            if (grid) DrawGrid(graphics, area, zoom);
        }
        return new ControlImage(region is null ? label : $"{label} (region {area.X} {area.Y} {area.Width} {area.Height})", Encode(view));
    }

    public ControlImage Sheet(IReadOnlyList<(Bitmap Frame, string Label)> frames, string label)
    {
        const int gap = 6, bar = 24;
        int columns = frames.Count <= 4 ? 2 : 3, rows = (frames.Count + columns - 1) / columns;
        int width = (MaxEdge / columns) - gap - 4, height = width * ViewSize.Height / ViewSize.Width;
        using Bitmap sheet = new((columns * (width + gap)) + gap, (rows * (height + bar + gap)) + gap, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(sheet))
        using (Font font = new("Segoe UI", 11, FontStyle.Bold))
        {
            graphics.Clear(Color.FromArgb(20, 20, 24));
            for (int index = 0; index < frames.Count; index++)
            {
                int x = gap + (index % columns * (width + gap)), y = gap + (index / columns * (height + bar + gap));
                graphics.DrawString($"{index + 1}. {frames[index].Label}", font, Brushes.Gold, x, y);
                Draw(graphics, frames[index].Frame, new Rectangle(x, y + bar, width, height), new Rectangle(Point.Empty, ViewSize));
            }
        }
        return new ControlImage(label, Encode(sheet));
    }

    /// <summary>A small grey copy, enough to tell whether the picture changed.</summary>
    public byte[] Sample(Bitmap frame, Rectangle? region)
    {
        Rectangle area = Clip(region);
        int width = Math.Min(320, area.Width), height = Math.Max(1, area.Height * width / area.Width);
        using Bitmap small = new(width, height, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(small)) Draw(graphics, frame, new Rectangle(0, 0, width, height), area, InterpolationMode.Bilinear);
        BitmapData data = small.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            byte[] row = new byte[data.Stride], sample = new byte[width * height];
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + (y * data.Stride), row, 0, row.Length);
                for (int x = 0; x < width; x++) sample[(y * width) + x] = (byte)(((row[x * 3] * 29) + (row[(x * 3) + 1] * 150) + (row[(x * 3) + 2] * 77)) >> 8);
            }
            return sample;
        }
        finally { small.UnlockBits(data); }
    }

    /// <summary>Share of the picture that visibly differs, 0 to 1.</summary>
    public static double Difference(byte[] first, byte[] second) =>
        first.Length != second.Length ? 1 : first.Where((value, index) => Math.Abs(value - second[index]) > 24).Count() / (double)first.Length;

    private Rectangle Clip(Rectangle? region)
    {
        Rectangle whole = new(Point.Empty, ViewSize);
        if (region is not { } wanted) return whole;
        Rectangle area = Rectangle.Intersect(whole, wanted);
        return area is { Width: >= 4, Height: >= 4 } ? area : throw new ArgumentException($"The region is outside the {ViewSize.Width}x{ViewSize.Height} screenshot.");
    }

    private void Draw(Graphics graphics, Bitmap frame, Rectangle target, Rectangle viewArea, InterpolationMode mode = InterpolationMode.HighQualityBicubic)
    {
        graphics.InterpolationMode = mode;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.DrawImage(frame, target, (float)(viewArea.X / scale), (float)(viewArea.Y / scale), (float)(viewArea.Width / scale), (float)(viewArea.Height / scale), GraphicsUnit.Pixel);
    }

    private static void DrawGrid(Graphics graphics, Rectangle area, double zoom)
    {
        int step = area.Width > 700 ? 100 : area.Width > 250 ? 50 : 20;
        using Pen pen = new(Color.FromArgb(110, 255, 0, 255));
        using Font font = new("Segoe UI", 8);
        using SolidBrush back = new(Color.FromArgb(170, 0, 0, 0));
        int firstX = (area.X + step - 1) / step * step, firstY = (area.Y + step - 1) / step * step;
        for (int x = firstX; x < area.Right; x += step) graphics.DrawLine(pen, At(x - area.X), 0, At(x - area.X), At(area.Height));
        for (int y = firstY; y < area.Bottom; y += step) graphics.DrawLine(pen, 0, At(y - area.Y), At(area.Width), At(y - area.Y));
        for (int y = firstY; y < area.Bottom; y += step)
        {
            for (int x = firstX; x < area.Right; x += step)
            {
                string text = $"{x},{y}";
                SizeF size = graphics.MeasureString(text, font);
                graphics.FillRectangle(back, At(x - area.X) + 1, At(y - area.Y) + 1, size.Width, size.Height);
                graphics.DrawString(text, font, Brushes.Yellow, At(x - area.X) + 1, At(y - area.Y) + 1);
            }
        }

        float At(int distance) => (float)(distance * zoom);
    }

    private static byte[] Encode(Bitmap image)
    {
        using MemoryStream png = new();
        image.Save(png, ImageFormat.Png);
        if (png.Length <= LargePng) return png.ToArray();
        using MemoryStream jpeg = new();
        using EncoderParameters quality = new(1);
        quality.Param[0] = new EncoderParameter(Encoder.Quality, 90L);
        image.Save(jpeg, ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid), quality);
        return jpeg.ToArray();
    }
}
