using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using QRCoder;

namespace Ticket.Shared.Messaging;

public static class QrCodeHelper
{
    private const string SafeAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    public static string GenerateTopUpCode() =>
        "NAP" + GenerateRandomChars(6);

    public static string GenerateTicketCode() =>
        "TK-" + GenerateRandomChars(10);

    /// <summary>
    /// Tạo chuỗi QR theo chuẩn EMVCo NAPAS 247 (VietQR chuyển khoản nhanh 24/7).
    /// </summary>
    public static string BuildVietQrPayload(
        string bankBin,
        string accountNumber,
        decimal amount,
        string transferContent)
    {
        var cleanBin = string.IsNullOrWhiteSpace(bankBin) ? "970415" : bankBin.Trim();
        var cleanAcc = string.IsNullOrWhiteSpace(accountNumber) ? "106882793586" : accountNumber.Trim();
        var cleanContent = string.IsNullOrWhiteSpace(transferContent)
            ? "TICKNODE"
            : new string(transferContent.Trim().Where(char.IsLetterOrDigit).Take(25).ToArray());

        var beneficiaryInfo = Tlv("00", cleanBin) + Tlv("01", cleanAcc);
        var merchantAccount = Tlv("00", "A000000727") + Tlv("01", beneficiaryInfo) + Tlv("02", "QRIBFTTA");

        var sb = new StringBuilder();
        sb.Append(Tlv("00", "01"));
        sb.Append(Tlv("01", "12"));
        sb.Append(Tlv("38", merchantAccount));
        sb.Append(Tlv("53", "704"));

        if (amount > 0)
        {
            var roundedAmount = Math.Round(amount, 0, MidpointRounding.AwayFromZero);
            sb.Append(Tlv("54", roundedAmount.ToString("0", CultureInfo.InvariantCulture)));
        }

        sb.Append(Tlv("58", "VN"));
        sb.Append(Tlv("62", Tlv("08", cleanContent)));
        sb.Append("6304");

        var withoutCrc = sb.ToString();
        var crc = ComputeCrc16Ccitt(withoutCrc);
        return withoutCrc + crc;
    }

    /// <summary>
    /// Kết xuất chuỗi nội dung QR thành Data URI SVG sắc nét (không phụ thuộc Internet hay GDI+).
    /// </summary>
    public static string BuildQrSvgDataUri(string payload, int pixelsPerModule = 6)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return string.Empty;
        }

        using var generator = new QRCodeGenerator();
        using var qrData = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var svgQr = new SvgQRCode(qrData);
        var svgText = svgQr.GetGraphic(pixelsPerModule);
        var bytes = Encoding.UTF8.GetBytes(svgText);
        return $"data:image/svg+xml;base64,{Convert.ToBase64String(bytes)}";
    }

    private static string GenerateRandomChars(int length)
    {
        Span<char> buffer = stackalloc char[length];
        for (var i = 0; i < length; i++)
        {
            buffer[i] = SafeAlphabet[RandomNumberGenerator.GetInt32(SafeAlphabet.Length)];
        }

        return new string(buffer);
    }

    private static string Tlv(string tag, string value)
    {
        var len = Encoding.UTF8.GetByteCount(value);
        return $"{tag}{len:00}{value}";
    }

    private static string ComputeCrc16Ccitt(string input)
    {
        ushort crc = 0xFFFF;
        var bytes = Encoding.ASCII.GetBytes(input);
        foreach (var b in bytes)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ 0x1021)
                    : (ushort)(crc << 1);
            }
        }

        return crc.ToString("X4", CultureInfo.InvariantCulture);
    }
}
