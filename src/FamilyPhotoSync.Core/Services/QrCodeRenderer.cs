using QRCoder;

namespace FamilyPhotoSync.Core.Services;

/// <summary>Renders the onboarding payload as a PNG QR code (spec §2.2).</summary>
public interface IQrCodeRenderer
{
    byte[] RenderPng(string payload, int pixelsPerModule = 8);
}

public sealed class QrCodeRenderer : IQrCodeRenderer
{
    public byte[] RenderPng(string payload, int pixelsPerModule = 8)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);

        var png = new PngByteQRCode(data);
        return png.GetGraphic(Math.Clamp(pixelsPerModule, 2, 20));
    }
}
