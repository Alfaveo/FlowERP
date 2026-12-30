namespace FlowERP;

using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

public static class PaymentQr
{
    public sealed class Payment
    {
        public string Iban = "";
        public string Bic = "";
        public string Beneficiary = "";
        public decimal Amount;
        public string Currency = "CZK";
        public DateTime? DueDate;
        public string VariableSymbol = "";
        public string Message = "";
    }

    public enum Kind { None, Spayd, Epc }

    public static Kind KindFor(string currency) => string.Equals(currency, "EUR", StringComparison.OrdinalIgnoreCase) ? Kind.Epc : Kind.Spayd;

    public static string ImageDataUri(string payload)
    {
        using var data = new QRCoder.QRCodeGenerator().CreateQrCode(payload ?? "", QRCoder.QRCodeGenerator.ECCLevel.M, forceUtf8: true);
        return "data:image/png;base64," + Convert.ToBase64String(new QRCoder.PngByteQRCode(data).GetGraphic(4));
    }

    public static string Payload(Payment p)
    {
        if (p == null || string.IsNullOrWhiteSpace(p.Iban) || p.Amount <= 0m)
            return null;
        return KindFor(p.Currency) == Kind.Epc ? Epc(p) : Spayd(p);
    }

    public static string Spayd(Payment p)
    {
        var sb = new StringBuilder("SPD*1.0*ACC:");
        sb.Append(CleanIban(p.Iban));
        if (!string.IsNullOrWhiteSpace(p.Bic)) sb.Append('+').Append(p.Bic.Trim().ToUpperInvariant());
        sb.Append("*AM:").Append(p.Amount.ToString("0.00", CultureInfo.InvariantCulture));
        sb.Append("*CC:").Append((p.Currency ?? "CZK").Trim().ToUpperInvariant());
        if (p.DueDate != null && p.DueDate.Value.Year >= 2000) sb.Append("*DT:").Append(p.DueDate.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        var vs = VariableSymbolOf(p.VariableSymbol);
        if (vs.Length > 0) sb.Append("*X-VS:").Append(vs);
        var msg = SpaydText(p.Message, 60);
        if (msg.Length > 0) sb.Append("*MSG:").Append(msg);
        var rn = SpaydText(p.Beneficiary, 35);
        if (rn.Length > 0) sb.Append("*RN:").Append(rn);
        return sb.ToString();
    }

    public static string Epc(Payment p)
    {
        var lines = new[]
        {
            "BCD", "002", "1", "SCT",
            (p.Bic ?? "").Trim().ToUpperInvariant(),
            Fold(p.Beneficiary, 70),
            CleanIban(p.Iban),
            "EUR" + p.Amount.ToString("0.00", CultureInfo.InvariantCulture),
            "",
            "",
            Fold(p.Message, 140),
        };
        return string.Join("\n", lines);
    }

    public static string VariableSymbolOf(string number)
    {
        var digits = new string((number ?? "").Where(char.IsDigit).ToArray());
        return digits.Length > 10 ? digits.Substring(digits.Length - 10) : digits;
    }

    public static string CzechIban(string prefix, string number, string bankCode)
    {
        var acc = (number ?? "").Trim();
        var pre = (prefix ?? "").Trim();
        if (acc.Contains('-')) { var parts = acc.Split('-'); pre = parts[0]; acc = parts[1]; }
        if (acc.Contains('/')) { var parts = acc.Split('/'); acc = parts[0]; if (string.IsNullOrWhiteSpace(bankCode)) bankCode = parts[1]; }
        var bank = (bankCode ?? "").Trim();
        if (acc.Length == 0 || bank.Length != 4 || !acc.All(char.IsDigit) || !bank.All(char.IsDigit) || (pre.Length > 0 && !pre.All(char.IsDigit)) || acc.Length > 10 || pre.Length > 6)
            return "";
        var bban = bank + pre.PadLeft(6, '0') + acc.PadLeft(10, '0');
        return "CZ" + CheckDigits("CZ", bban) + bban;
    }

    public static string CheckDigits(string country, string bban)
    {
        var rearranged = bban + country + "00";
        var numeric = new StringBuilder();
        foreach (var c in rearranged.ToUpperInvariant())
            numeric.Append(char.IsLetter(c) ? (c - 'A' + 10).ToString(CultureInfo.InvariantCulture) : c.ToString());
        var mod = (int)(BigInteger.Parse(numeric.ToString(), CultureInfo.InvariantCulture) % 97);
        return (98 - mod).ToString("00", CultureInfo.InvariantCulture);
    }

    public static bool IsValidIban(string iban)
    {
        var s = CleanIban(iban);
        if (s.Length < 15 || s.Length > 34 || !s.All(char.IsLetterOrDigit)) return false;
        var rearranged = s.Substring(4) + s.Substring(0, 4);
        var numeric = new StringBuilder();
        foreach (var c in rearranged)
            numeric.Append(char.IsLetter(c) ? (c - 'A' + 10).ToString(CultureInfo.InvariantCulture) : c.ToString());
        return BigInteger.Parse(numeric.ToString(), CultureInfo.InvariantCulture) % 97 == 1;
    }

    public static string CleanIban(string iban) => new string((iban ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    private static string SpaydText(string text, int max) => Fold(text, max).Replace("*", " ");

    public static string Fold(string text, int max)
    {
        var s = (text ?? "").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(c < 128 && !char.IsControl(c) ? c : ' ');
        }
        var r = sb.ToString().Trim();
        return r.Length > max ? r.Substring(0, max) : r;
    }
}
