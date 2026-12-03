using SkiaSharp;
using System.Buffers.Binary;
using UglyToad.PdfPig;

namespace InvoiceDesk.Features.Invoices;

public record DocumentInfo(string ContentType, string Extension, int Pages = 0, int Width = 0, int Height = 0);

public static class DocumentValidator
{
    public const long MaxPixels = 20_000_000;
    public static DocumentInfo Validate(byte[] bytes, string filename, string contentType, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(filename).ToLowerInvariant();
        if (extension == ".pdf" && contentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (bytes.Length < 8 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8)) throw new InvoiceException("This file does not have a valid PDF signature.");
            try
            {
                using var pdf = PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = false });
                if (pdf.NumberOfPages is < 1 or > 10) throw new InvoiceException("Use a PDF with 1–10 pages.");
                foreach (var page in pdf.GetPages()) { ct.ThrowIfCancellationRequested(); _ = page.Width; }
                return new("application/pdf", ".pdf", pdf.NumberOfPages);
            }
            catch (Exception ex) when (ex is not InvoiceException and not OutOfMemoryException and not OperationCanceledException)
            { throw new InvoiceException("The PDF is malformed, encrypted, or cannot be read safely. Use an unencrypted PDF."); }
        }
        var png = extension == ".png" && contentType.Equals("image/png", StringComparison.OrdinalIgnoreCase);
        var jpeg = extension is ".jpg" or ".jpeg" && contentType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase);
        if (!png && !jpeg) throw new InvoiceException("Use PDF, PNG or JPEG with a matching file extension and content type.");
        if (png ? bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                : bytes.Length < 3 || !bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 255, 216, 255 }))
            throw new InvoiceException("The image signature does not match its declared type.");
        if (png) ValidatePngChunks(bytes);
        if (jpeg && (bytes.Length < 4 || bytes[^2] != 255 || bytes[^1] != 217))
            throw new InvoiceException("The JPEG is incomplete; its end marker is missing.");
        try
        {
            using var stream = new SKMemoryStream(bytes);
            using var codec = SKCodec.Create(stream);
            if (codec is null || codec.EncodedFormat != (png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg))
                throw new InvoiceException("The image could not be read safely.");
            var info = codec.Info;
            // Inspect dimensions before allocating decoded pixels, then require a full successful decode.
            if (info.Width <= 0 || info.Height <= 0 || info.Width > 12000 || info.Height > 12000 || (long)info.Width * info.Height > MaxPixels)
                throw new InvoiceException("Images must fit within 20 megapixels and 12,000 pixels per side.");
            if (codec.FrameCount > 1) throw new InvoiceException("Use a single-frame PNG or JPEG. Animated images are not supported.");
            using var bitmap = new SKBitmap(new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            ct.ThrowIfCancellationRequested();
            if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
                throw new InvoiceException("The image is malformed or incomplete.");
            ct.ThrowIfCancellationRequested();
            return new(png ? "image/png" : "image/jpeg", png ? ".png" : ".jpg", Width: info.Width, Height: info.Height);
        }
        catch (Exception ex) when (ex is not InvoiceException and not OutOfMemoryException and not OperationCanceledException)
        { throw new InvoiceException("The image is malformed or cannot be decoded safely."); }
    }
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(value =>
    {
        var crc = (uint)value;
        for (var bit = 0; bit < 8; bit++) crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320u;
        return crc;
    }).ToArray();

    private static void ValidatePngChunks(ReadOnlySpan<byte> bytes)
    {
        var offset = 8;
        while (bytes.Length - offset >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset, 4));
            if (length > bytes.Length - offset - 12) break;
            var size = (int)length; var type = bytes.Slice(offset + 4, 4);
            if (type.SequenceEqual("acTL"u8)) throw new InvoiceException("Use a single-frame PNG or JPEG. Animated images are not supported.");
            var crc = uint.MaxValue;
            foreach (var b in bytes.Slice(offset + 4, size + 4)) crc = (crc >> 8) ^ CrcTable[(crc ^ b) & 255];
            if (~crc != BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset + 8 + size, 4))) break;
            offset += size + 12;
            if (type.SequenceEqual("IEND"u8) && size == 0 && offset == bytes.Length) return;
        }
        throw new InvoiceException("The PNG is malformed or incomplete.");
    }

}
