/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace PaiMengLauncher.Services.Background;

/// <summary>
/// Builds a small, blurred copy of the wallpaper for the in-app frosted backdrop.
/// This intentionally does not depend on Windows "Transparency effects": AcrylicBrush
/// falls back to an opaque colour on systems where that visual effect is disabled.
/// </summary>
internal static class AcrylicBackdropBlur
{
    // A frosted backdrop has no useful high-frequency detail. Keep the buffer small
    // so that blurring is fast and cheap even for 2K/4K wallpapers and animations.
    private const int MaxEdge = 512;

    public static async Task<WriteableBitmap> CreateAsync(WriteableBitmap source)
    {
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("The wallpaper bitmap has no pixels.");

        var pixels = new byte[checked(width * height * 4)];
        using (var stream = source.PixelBuffer.AsStream())
            stream.ReadExactly(pixels, 0, pixels.Length);

        var prepared = await Task.Run(() =>
        {
            using var image = Image.LoadPixelData<Bgra32>(pixels, width, height);
            return Blur(image);
        });
        return CreateBitmap(prepared);
    }

    public static async Task<WriteableBitmap> CreateFromFileAsync(string path)
    {
        var prepared = await Task.Run(() =>
        {
            using var stream = File.OpenRead(path);
            using var image = Image.Load<Bgra32>(new DecoderOptions { MaxFrames = 1 }, stream);
            image.Mutate(context => context.AutoOrient());
            return Blur(image);
        });
        return CreateBitmap(prepared);
    }

    private static PreparedBitmap Blur(Image<Bgra32> image)
    {
        var longest = Math.Max(image.Width, image.Height);
        var scale = Math.Min(1d, MaxEdge / (double)longest);
        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));

        if (width != image.Width || height != image.Height)
            image.Mutate(context => context.Resize(width, height));

        // ImageSharp uses sigma in pixels. A sigma proportional to the backing
        // resolution produces the same softness regardless of wallpaper aspect.
        var sigma = MathF.Max(7f, MathF.Min(width, height) * 0.05f);
        image.Mutate(context => context.GaussianBlur(sigma));

        var pixels = new byte[checked(width * height * 4)];
        image.CopyPixelDataTo(pixels);
        return new PreparedBitmap(width, height, pixels);
    }

    private static WriteableBitmap CreateBitmap(PreparedBitmap prepared)
    {
        var bitmap = new WriteableBitmap(prepared.Width, prepared.Height);
        using (var stream = bitmap.PixelBuffer.AsStream())
            stream.Write(prepared.Pixels, 0, prepared.Pixels.Length);
        bitmap.Invalidate();
        return bitmap;
    }

    private sealed record PreparedBitmap(int Width, int Height, byte[] Pixels);
}
