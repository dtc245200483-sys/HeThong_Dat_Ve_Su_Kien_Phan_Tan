namespace Ticket.Shared.Messaging;

public static class PhoneNumberValidator
{
    public const string ErrorMessage =
        "Số điện thoại Việt Nam phải gồm 10–11 chữ số (bắt đầu bằng 0 hoặc +84).";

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

        var hasLeadingPlus = trimmed[0] == '+';
        Span<char> digits = stackalloc char[20];
        var digitCount = 0;

        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if (ch is >= '0' and <= '9')
            {
                digits[digitCount++] = ch;
                continue;
            }

            if (ch == '+' && i == 0)
            {
                continue;
            }

            if (ch is '-' or '(' or ')' or '.' or ' ')
            {
                continue;
            }

            return false;
        }

        var span = digits[..digitCount];
        if (hasLeadingPlus)
        {
            // +84 followed by 9 or 10 local digits (equivalent to 10-11 VN digits with leading 0)
            return span.StartsWith("84") && (span.Length is 11 or 12);
        }

        return span.StartsWith("0") && (span.Length is 10 or 11);
    }
}
