using QRCoder;
using ZXing;
using ZXing.Common;

namespace RetroHub.App;

internal static partial class PairingQr
{
    public static byte[] Render(string text) => PngByteQRCodeHelper.GetQRCode(text, QRCodeGenerator.ECCLevel.M, 6);

    public static string Decode(byte[] pixels, int width, int height)
    {
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions { TryHarder = true, PossibleFormats = [BarcodeFormat.QR_CODE] }
        };
        var found = reader.Decode(new RGBLuminanceSource(pixels, width, height, RGBLuminanceSource.BitmapFormat.RGBA32));
        return found?.Text ?? throw new IOException("No QR code found. Photograph the whole code clearly, or import its image.");
    }
}
