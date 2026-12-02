using QRCoder;

namespace Seatline.Api.Tickets;

/// <summary>Draws a ticket code as a QR image (error correction level M). Stateless; registered as a singleton.</summary>
public sealed class QrImages
{
    private const int PixelsPerModule = 10;

    public byte[] Png(string payload)
    {
        using var data = Encode(payload);
        using var png = new PngByteQRCode(data);
        return png.GetGraphic(PixelsPerModule);
    }

    public string Svg(string payload)
    {
        using var data = Encode(payload);
        using var svg = new SvgQRCode(data);
        return svg.GetGraphic(PixelsPerModule);
    }

    private static QRCodeData Encode(string payload) =>
        QRCodeGenerator.GenerateQrCode(payload, QRCodeGenerator.ECCLevel.M);
}
