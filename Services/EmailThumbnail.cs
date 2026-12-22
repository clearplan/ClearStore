using SkiaSharp;

namespace ClearStore.Services
{
    /// <summary>Shrinks a stored product photo to a small JPEG suitable for attaching inline to an email.</summary>
    public static class EmailThumbnail
    {
        /// <summary>Longest side of the file. Shown at half this size so it stays sharp on high-resolution screens.</summary>
        private const int MaxPixels = 240;

        /// <returns>The thumbnail and its display size, or null if the image can't be read (the email then goes without it).</returns>
        public static (byte[] Jpeg, int Width, int Height)? Create(byte[]? source)
        {
            if (source == null || source.Length == 0) return null;
            using var original = SKBitmap.Decode(source);
            if (original == null) return null;

            var scale = Math.Min(1f, (float)MaxPixels / Math.Max(original.Width, original.Height));
            var width = Math.Max(1, (int)Math.Round(original.Width * scale));
            var height = Math.Max(1, (int)Math.Round(original.Height * scale));

            using var surface = SKSurface.Create(new SKImageInfo(width, height));
            surface.Canvas.Clear(SKColors.White);   // JPEG has no transparency
            using var image = SKImage.FromBitmap(original);
            surface.Canvas.DrawImage(image, SKRect.Create(width, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
            using var snapshot = surface.Snapshot();
            using var data = snapshot.Encode(SKEncodedImageFormat.Jpeg, 85);
            return (data.ToArray(), Math.Max(1, width / 2), Math.Max(1, height / 2));
        }
    }
}
