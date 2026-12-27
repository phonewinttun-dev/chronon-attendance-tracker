using ACST.Shared.Calendars;
using Xunit;

namespace ACST.Domain.Tests.Shared;

public sealed class MyanmarCalendarTests
{
    [Theory]
    [Trait("Category", "positive")]
    [InlineData(2026, 1, 1, "New Year's Day", "နှစ်သစ်ကူးနေ့")]
    [InlineData(2027, 1, 4, "Independence Day", "လွတ်လပ်ရေးနေ့")]
    [InlineData(2026, 2, 12, "Union Day", "ပြည်ထောင်စုနေ့")]
    [InlineData(2026, 3, 2, "Peasants' Day", "တောင်သူလယ်သမားနေ့")]
    [InlineData(2026, 3, 27, "Armed Forces Day", "တပ်မတော်နေ့")]
    [InlineData(2026, 5, 1, "Labour Day", "အလုပ်သမားနေ့")]
    [InlineData(2026, 7, 19, "Martyrs' Day", "အာဇာနည်နေ့")]
    [InlineData(2026, 12, 25, "Christmas Day", "ခရစ္စမတ်နေ့")]
    public void FromGregorian_FixedPublicHolidays_ReturnsExpectedHolidayNames(
        int year,
        int month,
        int day,
        string expectedNameEn,
        string expectedNameMm)
    {
        // Arrange
        var date = new DateOnly(year, month, day);

        // Act
        var info = MyanmarCalendar.FromGregorian(date);

        // Assert
        Assert.True(MyanmarCalendar.IsPublicHoliday(date));
        Assert.Contains(info.Holidays, holiday => holiday.NameEn == expectedNameEn && holiday.NameMm == expectedNameMm && holiday.IsPublicHoliday);
    }

    [Theory]
    [Trait("Category", "positive")]
    [InlineData(2020, 4, 12, "Thingyan Eve")]
    [InlineData(2020, 4, 13, "Thingyan Akya")]
    [InlineData(2020, 4, 14, "Thingyan Akyat")]
    [InlineData(2020, 4, 15, "Thingyan Akyat")]
    [InlineData(2020, 4, 16, "Thingyan Atat")]
    [InlineData(2020, 4, 17, "Myanmar New Year")]
    [InlineData(2025, 4, 13, "Thingyan Eve")]
    [InlineData(2025, 4, 14, "Thingyan Akya")]
    [InlineData(2025, 4, 15, "Thingyan Akyat")]
    [InlineData(2025, 4, 16, "Thingyan Atat")]
    [InlineData(2025, 4, 17, "Myanmar New Year")]
    [InlineData(2026, 4, 13, "Thingyan Eve")]
    [InlineData(2026, 4, 14, "Thingyan Akya")]
    [InlineData(2026, 4, 15, "Thingyan Akyat")]
    [InlineData(2026, 4, 16, "Thingyan Atat")]
    [InlineData(2026, 4, 17, "Myanmar New Year")]
    [InlineData(2027, 4, 13, "Thingyan Eve")]
    [InlineData(2027, 4, 14, "Thingyan Akya")]
    [InlineData(2027, 4, 15, "Thingyan Akyat")]
    [InlineData(2027, 4, 16, "Thingyan Atat")]
    [InlineData(2027, 4, 17, "Myanmar New Year")]
    [InlineData(2028, 4, 13, "Thingyan Eve")]
    [InlineData(2028, 4, 14, "Thingyan Akya")]
    [InlineData(2028, 4, 15, "Thingyan Akyat")]
    [InlineData(2028, 4, 16, "Thingyan Atat")]
    [InlineData(2028, 4, 17, "Myanmar New Year")]
    public void FromGregorian_ThingyanAndMyanmarNewYear_ReturnsExpectedDates(
        int year,
        int month,
        int day,
        string expectedHolidayName)
    {
        // Arrange
        var date = new DateOnly(year, month, day);

        // Act
        var holidays = MyanmarCalendar.GetHolidaysForDate(date);

        // Assert
        Assert.Contains(holidays, holiday => holiday.NameEn == expectedHolidayName && holiday.IsPublicHoliday);
    }

    [Theory]
    [Trait("Category", "critical-path")]
    [InlineData(2025, 3, 13, "Full Moon of Tabaung")]
    [InlineData(2025, 5, 11, "Full Moon of Kasone")]
    [InlineData(2025, 7, 9, "Full Moon of Waso")]
    [InlineData(2025, 10, 6, "Full Moon of Thadingyut")]
    [InlineData(2025, 11, 4, "Full Moon of Tazaungmone")]
    [InlineData(2025, 11, 14, "National Day")]
    [InlineData(2025, 12, 19, "Kayin New Year")]
    [InlineData(2026, 3, 2, "Full Moon of Tabaung")]
    [InlineData(2026, 4, 30, "Full Moon of Kasone")]
    [InlineData(2026, 7, 29, "Full Moon of Waso")]
    [InlineData(2026, 10, 25, "Thadingyut Eve")]
    [InlineData(2026, 10, 26, "Full Moon of Thadingyut")]
    [InlineData(2026, 10, 27, "Thadingyut Holiday")]
    [InlineData(2026, 11, 23, "Tazaungdaing Eve")]
    [InlineData(2026, 11, 24, "Full Moon of Tazaungmone")]
    [InlineData(2026, 12, 4, "National Day")]
    [InlineData(2027, 1, 8, "Kayin New Year")]
    [InlineData(2027, 3, 22, "Full Moon of Tabaung")]
    [InlineData(2027, 12, 28, "Kayin New Year")]
    public void FromGregorian_LunarPublicHolidays_ReturnsExpectedDatesAcrossNormalAndWatatYears(
        int year,
        int month,
        int day,
        string expectedHolidayName)
    {
        // Arrange
        var date = new DateOnly(year, month, day);

        // Act
        var holidays = MyanmarCalendar.GetHolidaysForDate(date);

        // Assert
        Assert.Contains(holidays, holiday => holiday.NameEn == expectedHolidayName && holiday.IsPublicHoliday);
    }

    [Fact]
    [Trait("Category", "positive")]
    public void FromGregorian_WatatYear2026_IdentifiesSecondWasoCorrectly()
    {
        // Arrange
        var date = new DateOnly(2026, 7, 29);

        // Act
        var info = MyanmarCalendar.FromGregorian(date);

        // Assert
        Assert.Equal(1388, info.MyanmarYear);
        Assert.True(info.IsWatatYear);
        Assert.True(info.IsSecondWaso);
        Assert.Equal("Second Waso", info.MonthNameEn);
        Assert.Equal("ဒုတိယဝါဆို", info.MonthNameMm);
        Assert.Equal(MyanmarMoonPhase.FullMoon, info.MoonPhase);
        Assert.Equal("ဒုတိယဝါဆို လပြည့်", info.ShortLabelMm);
        Assert.Equal("Second Waso Full Moon", info.ShortLabelEn);
        Assert.True(info.IsSabbath);
    }

    [Fact]
    [Trait("Category", "positive")]
    public void FromGregorian_SabbathAndSabbathEve_SetsFlagsAccurately()
    {
        // Arrange: Thadingyut 2026 (Full Moon is 2026-10-26 -> Waxing 14 is Oct 25, Waxing 8 is Oct 19, Waxing 7 is Oct 18, Waning 8 is Nov 3)
        var waxing7 = new DateOnly(2026, 10, 18);
        var waxing8 = new DateOnly(2026, 10, 19);
        var waxing14 = new DateOnly(2026, 10, 25);
        var fullMoon = new DateOnly(2026, 10, 26);
        var waning8 = new DateOnly(2026, 11, 3);

        // Act
        var infoWax7 = MyanmarCalendar.FromGregorian(waxing7);
        var infoWax8 = MyanmarCalendar.FromGregorian(waxing8);
        var infoWax14 = MyanmarCalendar.FromGregorian(waxing14);
        var infoFull = MyanmarCalendar.FromGregorian(fullMoon);
        var infoWan8 = MyanmarCalendar.FromGregorian(waning8);

        // Assert
        Assert.True(infoWax7.IsSabbathEve);
        Assert.False(infoWax7.IsSabbath);
        Assert.True(infoWax8.IsSabbath);
        Assert.True(infoWax14.IsSabbathEve);
        Assert.True(infoFull.IsSabbath);
        Assert.True(infoWan8.IsSabbath);
    }

    [Fact]
    [Trait("Category", "boundary")]
    public void GetPublicHolidaysInRange_ValidAndReversedRange_ReturnsExpectedSet()
    {
        // Arrange
        var start = new DateOnly(2026, 12, 1);
        var end = new DateOnly(2027, 1, 31);

        // Act
        var holidays = MyanmarCalendar.GetPublicHolidaysInRange(start, end);
        var reversed = MyanmarCalendar.GetPublicHolidaysInRange(end, start);

        // Assert
        Assert.Empty(reversed);
        Assert.Contains(new DateOnly(2026, 12, 4), holidays);
        Assert.Contains(new DateOnly(2026, 12, 25), holidays);
        Assert.Contains(new DateOnly(2027, 1, 1), holidays);
        Assert.Contains(new DateOnly(2027, 1, 4), holidays);
        Assert.Contains(new DateOnly(2027, 1, 8), holidays);
        Assert.DoesNotContain(new DateOnly(2027, 1, 5), holidays);
    }

    [Theory]
    [Trait("Category", "positive")]
    [InlineData(1, "၁")]
    [InlineData(15, "၁၅")]
    [InlineData(1388, "၁၃၈၈")]
    public void ToMyanmarDigits_ConvertsDigitsCorrectly(int input, string expected)
    {
        // Arrange & Act
        var actual = MyanmarCalendar.ToMyanmarDigits(input);

        // Assert
        Assert.Equal(expected, actual);
    }
}
