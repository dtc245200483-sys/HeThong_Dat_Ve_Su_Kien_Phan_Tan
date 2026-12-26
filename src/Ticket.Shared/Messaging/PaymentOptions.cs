namespace Ticket.Shared.Messaging;

public class PaymentOptions
{
    public const string SectionName = "Payment";

    /// <summary>
    /// Số phút giữ vé khi đơn ở trạng thái AwaitingPayment (mặc định 5 phút).
    /// </summary>
    public int HoldMinutes { get; set; } = 5;

    /// <summary>
    /// Bật nút giả lập thanh toán cho môi trường demo / local.
    /// </summary>
    public bool AllowMockPayment { get; set; }

    /// <summary>
    /// Mã BIN ngân hàng theo chuẩn NAPAS 247 (mặc định MB Bank: 970422).
    /// </summary>
    public string BankBin { get; set; } = "970422";

    public string BankShortName { get; set; } = "MB Bank";

    public string AccountNumber { get; set; } = "08889992026";

    public string AccountName { get; set; } = "TICKNODE EVENT DEMO";

    /// <summary>
    /// Secret xác thực header X-Webhook-Secret cho webhook thanh toán.
    /// </summary>
    public string WebhookSecret { get; set; } = string.Empty;
}
