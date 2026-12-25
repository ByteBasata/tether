using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tether.Core.Media;

namespace Tether.App.Media;

/// <summary>
/// Draws the QR code the PC shows for the tablet: the camera of the tablet
/// scans it and the link opens in the Tether app on the tablet.
/// </summary>
/// <remarks>
/// The code is built by <see cref="QrCode"/> in the core - the app only
/// turns the modules into pixels.
/// </remarks>
internal static class QrCodeImage
{
    /// <summary>
    /// Builds the picture of the code that carries the given text.
    /// </summary>
    /// <param name="text">The text the code carries, for example the address of the PC.</param>
    /// <param name="pixelsPerModule">How many pixels one module becomes.</param>
    /// <returns>The picture, or <c>null</c> when the text does not fit into a code.</returns>
    public static ImageSource? Create(string text, int pixelsPerModule = 6)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        try
        {
            bool[,] picture = QrCode.Render(text, pixelsPerModule);
            int size = picture.GetLength(0);
            var bitmap = new WriteableBitmap(size, size, size, size, PixelFormats.Bgra32, null);
            var pixels = new byte[size * size * 4];

            for (int row = 0; row < size; row++)
            {
                for (int column = 0; column < size; column++)
                {
                    int offset = ((size - 1 - row) * size + column) * 4;
                    byte value = picture[row, column] ? (byte)0 : (byte)255;
                    pixels[offset] = value;
                    pixels[offset + 1] = value;
                    pixels[offset + 2] = value;
                    pixels[offset + 3] = (byte)255;
                }
            }

            bitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
            bitmap.Freeze();
            return bitmap;
        }
        catch (ArgumentException)
        {
            // The text is too long for a code of this build.
            return null;
        }
    }
}
