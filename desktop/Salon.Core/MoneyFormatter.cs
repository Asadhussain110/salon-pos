using System.Globalization;
namespace Salon.Core;
public static class MoneyFormatter
{
    public static string Format(decimal amount)
    {
        var rounded = BillMath.Round2(amount);
        var absolute = Math.Abs(rounded);
        var whole = decimal.Truncate(absolute);
        var fraction = (int)((absolute - whole) * 100m);
        var text = Group(whole.ToString("0", CultureInfo.InvariantCulture));
        if (fraction != 0) text += "." + fraction.ToString("00", CultureInfo.InvariantCulture);
        return rounded < 0m ? "-" + text : text;
    }
    private static string Group(string digits)
    {
        var groups = new List<string>();
        for (int end = digits.Length, take = 3; end > 0; take = 2)
        {
            var start = Math.Max(0, end - take);
            groups.Insert(0, digits[start..end]);
            end = start;
        }
        return string.Join(',', groups);
    }
}
