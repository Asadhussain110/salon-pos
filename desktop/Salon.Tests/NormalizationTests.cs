using Npgsql;
using Salon.Core;

namespace Salon.Tests;

[Collection("Salon harness")]
public class NormalizationTests
{
    [Theory(DisplayName = "BIL-07: D8 Pakistani phone forms have one canonical identity")]
    [InlineData("+92 321-1234567")]
    [InlineData("0321 1234567")]
    [InlineData("3211234567")]
    [InlineData("923211234567")]
    [InlineData("00923211234567")]
    public void BIL_07_Pakistani_forms(string input)
    {
        var phone = Normalization.Phone(input);
        Assert.Equal("03211234567", phone.Digits);
        Assert.Equal("923211234567", phone.WhatsAppNumber);
    }

    [Theory(DisplayName = "BIL-07: non-Pakistani numbers stay digits only and SQL-compatible")]
    [InlineData("+1 (not here)", false)] // formatting outside D8 is rejected, not silently stripped
    [InlineData("+1 202-555-0123", true)]
    [InlineData("0044 20 7946 0958", true)]
    public void BIL_07_International_numbers(string input, bool valid)
    {
        if (!valid)
        {
            Assert.Throws<NormalizationException>(() => Normalization.Phone(input));
            return;
        }
        var phone = Normalization.Phone(input);
        Assert.InRange(phone.Digits.Length, 10, 15);
        Assert.False(phone.IsPakistani);
        Assert.Equal(phone.Digits, phone.WhatsAppNumber);
    }

    [Theory(DisplayName = "BIL-07: D8 rejects malformed, too short, long and alphabetic phone input")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("0312abc4567")]
    [InlineData("+92-300-123456789012")]
    [InlineData("03-21--1234567x")]
    [InlineData("+9203211234567")]
    [InlineData("009203211234567")]
    [InlineData("00012025550123")]
    public void BIL_07_Invalid_phone(string? input) =>
        Assert.Throws<NormalizationException>(() => Normalization.Phone(input));

    [Fact(DisplayName = "BIL-07/BIL-12: wa.me uses country code without zero and URL-encoded text")]
    public void BIL_07_WhatsApp_link()
    {
        var link = Normalization.WhatsAppUrl("0321 1234567", "Bill D1-1 Rs 1,000 & thank you/100%");
        Assert.Equal("https://wa.me/923211234567?text=Bill%20D1-1%20Rs%201%2C000%20%26%20thank%20you%2F100%25", link);
    }

    [Fact(DisplayName = "STF-01/SEC-05: CNIC stores 13 digits and displays only its last four")]
    public void STF_01_Cnic()
    {
        Assert.Equal("4210112345671", Normalization.Cnic("42101-1234567-1"));
        Assert.Equal("4210112345671", Normalization.Cnic("4210112345671"));
        Assert.Equal("*********5671", Normalization.MaskCnic("42101-1234567-1"));
        Assert.Throws<NormalizationException>(() => Normalization.Cnic("42101-123456-1"));
        Assert.Throws<NormalizationException>(() => Normalization.Cnic("4210a12345671"));
    }

    [Fact(DisplayName = "BIL-07: every D8 Pakistani form is the same customer in the real SQL phone constraint")]
    public void BIL_07_SQL_phone_identity_and_non_PK_constraint()
    {
        TestDb.InTx((conn, tx) =>
        {
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            foreach (var raw in new[] { "+92 321-1234567", "0321 1234567", "3211234567", "923211234567", "00923211234567" })
            {
                using var cmd = new NpgsqlCommand("insert into public.customers (phone,full_name,device_id) values (@p,'D8 test',@d) on conflict (phone) do nothing returning id", conn, tx);
                cmd.Parameters.AddWithValue("p", Normalization.Phone(raw).Digits);
                cmd.Parameters.AddWithValue("d", Guid.Parse(TestDb.DeviceD1));
                var id = cmd.ExecuteScalar();
                if (raw != "0321 1234567") Assert.Null(id); // seeded Imran owns this canonical phone
            }
            using var international = new NpgsqlCommand("insert into public.customers (phone,full_name) values ('12025550123','International')", conn, tx);
            Assert.Equal(1, international.ExecuteNonQuery());
            using var malformed = new NpgsqlCommand("insert into public.customers (phone,full_name) values ('12345','Invalid')", conn, tx);
            var error = Assert.Throws<PostgresException>(() => malformed.ExecuteNonQuery());
            Assert.Equal("23514", error.SqlState);
        });
    }
}
