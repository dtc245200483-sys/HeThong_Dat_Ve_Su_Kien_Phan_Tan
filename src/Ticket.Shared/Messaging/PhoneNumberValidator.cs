namespace Ticket.Shared.Messaging;

public static class PhoneNumberValidator
{
    public const string ErrorMessage =
        "Số điện thoại không hợp lệ (chỉ dùng chữ số, khoảng trắng, +, -, dấu ngoặc; gồm 7–15 chữ số).";

    public static bool IsValidOptional(string? phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber))
        {
            return true;
        }

        var trimmed = phoneNumber.Trim();
        if (trimmed.Length > 20)
        {
            return false;
        }

        var digitCount = 0;
        foreach (var ch in trimmed)
        {
            if (ch is >= '0' and <= '9')
            {
                digitCount++;
                continue;
            }

            if (ch is '+' or '-' or '(' or ')' or '.' or ' ')
            {
                continue;
            }

            return false;
        }

        return digitCount is >= 7 and <= 15;
    }
}
