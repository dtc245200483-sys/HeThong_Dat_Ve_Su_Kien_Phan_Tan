namespace Ticket.Shared.Messaging;

public class PaymentOptions
{
    public const string SectionName = "Payment";

    /// <summary>
    /// Số phút giữ chỗ (giữ tương thích cấu hình cũ, không còn dùng trong luồng ví).
    /// </summary>
    public int HoldMinutes { get; set; } = 5;

    /// <summary>
    /// Bật chế độ nạp tiền demo ("Giả lập đã chuyển khoản") cho môi trường dev / demo.
    /// </summary>
    public bool AllowMockPayment { get; set; }

    /// <summary>
    /// Mã BIN ngân hàng mặc định (VietinBank: 970415) dùng để sinh mã VietQR nạp tiền.
    /// </summary>
    public string BankBin { get; set; } = "970415";

    public string BankShortName { get; set; } = "VietinBank";

    public string AccountNumber { get; set; } = "106882793586";

    public string AccountName { get; set; } = "TICKNODE";

    public string WebhookSecret { get; set; } = string.Empty;
}
