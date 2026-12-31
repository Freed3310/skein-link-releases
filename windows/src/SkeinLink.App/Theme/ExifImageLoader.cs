using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SkeinLink.App.Theme;

public static class ExifImageLoader
{
    public static async Task<ImageSource?> DecodeWithExifAsync(byte[] data, uint maxPixelSize = 320)
    {
        if (data.Length == 0) return null;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(data.AsBuffer());
            stream.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(stream);
            ushort orientation = 1;
            try
            {
                var props = await decoder.BitmapProperties.GetPropertiesAsync(["System.Photo.Orientation"]);
                if (props.TryGetValue("System.Photo.Orientation", out var prop) && prop.Value is ushort o)
                    orientation = o;
            }
            catch
            {
            }

            uint orientedW = decoder.OrientedPixelWidth;
            uint orientedH = decoder.OrientedPixelHeight;
            bool sameOrientation = orientation == 1 && orientedW == decoder.PixelWidth && orientedH == decoder.PixelHeight;

            if (sameOrientation)
            {
                stream.Seek(0);
                var directBmp = new BitmapImage();
                if (maxPixelSize > 0) directBmp.DecodePixelWidth = (int)maxPixelSize;
                await directBmp.SetSourceAsync(stream);
                return directBmp;
            }

            double scale = maxPixelSize > 0 && Math.Max(orientedW, orientedH) > maxPixelSize
                ? (double)maxPixelSize / Math.Max(orientedW, orientedH)
                : 1.0;

            uint scaledW = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale));
            uint scaledH = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale));
            var transform = new BitmapTransform
            {
                ScaledWidth = scaledW,
                ScaledHeight = scaledH,
                InterpolationMode = BitmapInterpolationMode.Linear
            };

            var pixelProvider = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage);
            byte[] pixels = pixelProvider.DetachPixelData();

            bool swapped = orientedW != decoder.PixelWidth;
            uint outW = swapped ? scaledH : scaledW;
            uint outH = swapped ? scaledW : scaledH;

            using var outStream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.BmpEncoderId, outStream);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                outW,
                outH,
                96,
                96,
                pixels);
            await encoder.FlushAsync();
            outStream.Seek(0);

            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(outStream);
            return bmp;
        }
        catch
        {
            try
            {
                var bmp = new BitmapImage();
                if (maxPixelSize > 0) bmp.DecodePixelWidth = (int)maxPixelSize;
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(data.AsBuffer());
                stream.Seek(0);
                await bmp.SetSourceAsync(stream);
                return bmp;
            }
            catch
            {
                return null;
            }
        }
    }
}
