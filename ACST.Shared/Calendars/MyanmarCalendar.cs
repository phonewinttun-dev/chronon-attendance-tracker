using System.Globalization;

namespace ACST.Shared.Calendars;

public enum MyanmarMoonPhase
{
    None = 0,
    Waxing = 1,
    FullMoon = 2,
    Waning = 3,
    NewMoon = 4
}

public sealed record MyanmarHolidayInfo(
    DateOnly Date,
    string NameEn,
    string NameMm,
    bool IsPublicHoliday = true);

public sealed record MyanmarDateInfo(
    int MyanmarYear,
    int MonthNumber,
    string MonthNameEn,
    string MonthNameMm,
    bool IsWatatYear,
    bool IsSecondWaso,
    MyanmarMoonPhase MoonPhase,
    int FortnightDay,
    bool IsSabbath,
    bool IsSabbathEve,
    string ShortLabelMm,
    string ShortLabelEn,
    IReadOnlyList<MyanmarHolidayInfo> Holidays);

public static class MyanmarCalendar
{
    // Standard 3rd Myanmar Era (ME >= 1312, Gregorian ~1950-2100+) astronomical constants (Yan Naing Aye mmcal)
    private const double SolarYear = 1577917828.0 / 4320000.0;
    private const double LunarMonth = 1577917828.0 / 53433336.0;
    private const double MyanmarEpoch = 1954168.050623;
    private const double ThingyanDuration = 2.169918982;

    private static readonly string[] MonthNamesEn =
    [
        "First Waso",
        "Tagu",
        "Kasone",
        "Nayon",
        "Waso",
        "Wagaung",
        "Tawthalin",
        "Thadingyut",
        "Tazaungmone",
        "Nadaw",
        "Pyatho",
        "Tabodwe",
        "Tabaung"
    ];

    private static readonly string[] MonthNamesMm =
    [
        "ပထမဝါဆို",
        "တန်ခူး",
        "ကဆုန်",
        "နယုန်",
        "ဝါဆို",
        "ဝါခေါင်",
        "တော်သလင်း",
        "သီတင်းကျွတ်",
        "တန်ဆောင်မုန်း",
        "နတ်တော်",
        "ပြာသို",
        "တပို့တွဲ",
        "တပေါင်း"
    ];

    #region Public API

    public static MyanmarDateInfo FromGregorian(DateOnly date)
    {
        var julianDay = ToJulianDay(date);
        var (myanmarYear, yearType, monthNumber, moonPhase, fortnightDay, monthLength, isLateMonth) = FromJulianDay(julianDay);

        var isWatatYear = yearType > 0;
        var isSecondWaso = isWatatYear && monthNumber == 4;

        var monthNameEn = monthNumber switch
        {
            4 when isWatatYear => "Second Waso",
            1 when isLateMonth => "Late Tagu",
            2 when isLateMonth => "Late Kasone",
            _ => MonthNamesEn[monthNumber]
        };

        var monthNameMm = monthNumber switch
        {
            4 when isWatatYear => "ဒုတိယဝါဆို",
            1 when isLateMonth => "နှောင်းတန်ခူး",
            2 when isLateMonth => "နှောင်းကဆုန်",
            _ => MonthNamesMm[monthNumber]
        };

        var isSabbath = moonPhase is MyanmarMoonPhase.FullMoon or MyanmarMoonPhase.NewMoon
            || (moonPhase is MyanmarMoonPhase.Waxing or MyanmarMoonPhase.Waning && fortnightDay == 8);

        var waningEveDay = monthLength - 16;
        var isSabbathEve = (moonPhase == MyanmarMoonPhase.Waxing && fortnightDay is 7 or 14)
            || (moonPhase == MyanmarMoonPhase.Waning && (fortnightDay == 7 || fortnightDay == waningEveDay));

        var shortLabelMm = BuildShortLabelMm(monthNameMm, moonPhase, fortnightDay);
        var shortLabelEn = BuildShortLabelEn(monthNameEn, moonPhase, fortnightDay);
        var holidays = ComputeHolidays(date, julianDay, myanmarYear, monthNumber, moonPhase, fortnightDay);

        return new MyanmarDateInfo(
            MyanmarYear: myanmarYear,
            MonthNumber: monthNumber,
            MonthNameEn: monthNameEn,
            MonthNameMm: monthNameMm,
            IsWatatYear: isWatatYear,
            IsSecondWaso: isSecondWaso,
            MoonPhase: moonPhase,
            FortnightDay: fortnightDay,
            IsSabbath: isSabbath,
            IsSabbathEve: isSabbathEve,
            ShortLabelMm: shortLabelMm,
            ShortLabelEn: shortLabelEn,
            Holidays: holidays);
    }

    public static IReadOnlyList<MyanmarHolidayInfo> GetHolidaysForDate(DateOnly date) =>
        FromGregorian(date).Holidays;

    public static bool IsPublicHoliday(DateOnly date) =>
        FromGregorian(date).Holidays.Any(holiday => holiday.IsPublicHoliday);

    public static HashSet<DateOnly> GetPublicHolidaysInRange(DateOnly startDate, DateOnly endDate)
    {
        var holidays = new HashSet<DateOnly>();
        if (startDate > endDate)
        {
            return holidays;
        }

        for (var current = startDate; current <= endDate; current = current.AddDays(1))
        {
            if (IsPublicHoliday(current))
            {
                holidays.Add(current);
            }
        }

        return holidays;
    }

    public static string ToMyanmarDigits(int value)
    {
        var ascii = value.ToString(CultureInfo.InvariantCulture);
        Span<char> buffer = stackalloc char[ascii.Length];
        for (var index = 0; index < ascii.Length; index++)
        {
            var ch = ascii[index];
            buffer[index] = ch is >= '0' and <= '9' ? (char)('၀' + (ch - '0')) : ch;
        }

        return new string(buffer);
    }

    #endregion

    #region Holidays Computation

    private static List<MyanmarHolidayInfo> ComputeHolidays(
        DateOnly date,
        int julianDay,
        int myanmarYear,
        int monthNumber,
        MyanmarMoonPhase moonPhase,
        int fortnightDay)
    {
        var holidays = new List<MyanmarHolidayInfo>(2);

        // Fixed Gregorian Myanmar Public Holidays
        switch (date.Month, date.Day)
        {
            case (1, 1):
                holidays.Add(new MyanmarHolidayInfo(date, "New Year's Day", "နှစ်သစ်ကူးနေ့"));
                break;
            case (1, 4):
                holidays.Add(new MyanmarHolidayInfo(date, "Independence Day", "လွတ်လပ်ရေးနေ့"));
                break;
            case (2, 12):
                holidays.Add(new MyanmarHolidayInfo(date, "Union Day", "ပြည်ထောင်စုနေ့"));
                break;
            case (3, 2):
                holidays.Add(new MyanmarHolidayInfo(date, "Peasants' Day", "တောင်သူလယ်သမားနေ့"));
                break;
            case (3, 27):
                holidays.Add(new MyanmarHolidayInfo(date, "Armed Forces Day", "တပ်မတော်နေ့"));
                break;
            case (5, 1):
                holidays.Add(new MyanmarHolidayInfo(date, "Labour Day", "အလုပ်သမားနေ့"));
                break;
            case (7, 19):
                holidays.Add(new MyanmarHolidayInfo(date, "Martyrs' Day", "အာဇာနည်နေ့"));
                break;
            case (12, 25):
                holidays.Add(new MyanmarHolidayInfo(date, "Christmas Day", "ခရစ္စမတ်နေ့"));
                break;
        }

        // Thingyan & Myanmar New Year (solar calculation for the Gregorian year's April transition)
        if (date.Month == 4)
        {
            var aprilMyanmarYear = date.Year - 638;
            var atatExact = SolarYear * aprilMyanmarYear + MyanmarEpoch;
            var akyaExact = atatExact - ThingyanDuration;
            var atatDay = (int)Math.Round(atatExact, MidpointRounding.AwayFromZero);
            var akyaDay = (int)Math.Round(akyaExact, MidpointRounding.AwayFromZero);

            if (julianDay == akyaDay - 1)
            {
                holidays.Add(new MyanmarHolidayInfo(date, "Thingyan Eve", "သင်္ကြန်အကြိုနေ့"));
            }
            else if (julianDay == akyaDay)
            {
                holidays.Add(new MyanmarHolidayInfo(date, "Thingyan Akya", "သင်္ကြန်အကျနေ့"));
            }
            else if (julianDay > akyaDay && julianDay < atatDay)
            {
                holidays.Add(new MyanmarHolidayInfo(date, "Thingyan Akyat", "သင်္ကြန်အကြတ်နေ့"));
            }
            else if (julianDay == atatDay)
            {
                holidays.Add(new MyanmarHolidayInfo(date, "Thingyan Atat", "သင်္ကြန်အတက်နေ့"));
            }
            else if (julianDay == atatDay + 1)
            {
                holidays.Add(new MyanmarHolidayInfo(date, "Myanmar New Year", "မြန်မာနှစ်ဆန်းတစ်ရက်နေ့"));
            }
        }

        // Lunar Myanmar Public Holidays
        switch (monthNumber, moonPhase, fortnightDay)
        {
            case (12, MyanmarMoonPhase.FullMoon, _):
                holidays.Add(new MyanmarHolidayInfo(date, "Full Moon of Tabaung", "တပေါင်းလပြည့်နေ့"));
                break;
            case (2, MyanmarMoonPhase.FullMoon, _):
                holidays.Add(new MyanmarHolidayInfo(date, "Full Moon of Kasone", "ကဆုန်လပြည့် ဗုဒ္ဓနေ့"));
                break;
            case (4, MyanmarMoonPhase.FullMoon, _):
                holidays.Add(new MyanmarHolidayInfo(date, "Full Moon of Waso", "ဝါဆိုလပြည့် ဓမ္မစကြာနေ့"));
                break;
            case (7, MyanmarMoonPhase.Waxing, 14):
                holidays.Add(new MyanmarHolidayInfo(date, "Thadingyut Eve", "သီတင်းကျွတ်အကြိုနေ့"));
                break;
            case (7, MyanmarMoonPhase.FullMoon, _):
                holidays.Add(new MyanmarHolidayInfo(date, "Full Moon of Thadingyut", "သီတင်းကျွတ်လပြည့်နေ့"));
                break;
            case (7, MyanmarMoonPhase.Waning, 1):
                holidays.Add(new MyanmarHolidayInfo(date, "Thadingyut Holiday", "သီတင်းကျွတ်လပြည့်ကျော် ၁ ရက်"));
                break;
            case (8, MyanmarMoonPhase.Waxing, 14):
                holidays.Add(new MyanmarHolidayInfo(date, "Tazaungdaing Eve", "တန်ဆောင်တိုင်အကြိုနေ့"));
                break;
            case (8, MyanmarMoonPhase.FullMoon, _):
                holidays.Add(new MyanmarHolidayInfo(date, "Full Moon of Tazaungmone", "တန်ဆောင်မုန်းလပြည့်နေ့"));
                break;
            case (8, MyanmarMoonPhase.Waning, 10):
                holidays.Add(new MyanmarHolidayInfo(date, "National Day", "အမျိုးသားအောင်ပွဲနေ့"));
                break;
            case (10, MyanmarMoonPhase.Waxing, 1):
                holidays.Add(new MyanmarHolidayInfo(date, "Kayin New Year", "ကရင်နှစ်သစ်ကူးနေ့"));
                break;
        }

        _ = myanmarYear;
        return holidays;
    }

    #endregion

    #region Core Astronomical Math

    private static int ToJulianDay(DateOnly date)
    {
        var a = (14 - date.Month) / 12;
        var y = date.Year + 4800 - a;
        var m = date.Month + 12 * a - 3;
        return date.Day + (153 * m + 2) / 5 + 365 * y + y / 4 - y / 100 + y / 400 - 32045;
    }

    private static (int Watat, int FullMoonJulianDay) CheckWatat(int myanmarYear)
    {
        const int numberOfMonths = 8;
        const double watatOffset = -0.5;

        var adjustThreshold = (SolarYear / 12.0 - LunarMonth) * (12 - numberOfMonths);
        var excessDays = (SolarYear * (myanmarYear + 3739)) % LunarMonth;
        if (excessDays < adjustThreshold)
        {
            excessDays += LunarMonth;
        }

        var fullMoonJd = (int)Math.Round(
            SolarYear * myanmarYear + MyanmarEpoch - excessDays + 4.5 * LunarMonth + watatOffset,
            MidpointRounding.AwayFromZero);

        var watatThreshold = LunarMonth - (SolarYear / 12.0 - LunarMonth) * numberOfMonths;
        var watat = excessDays >= watatThreshold ? 1 : 0;

        // Published 3rd-era exceptions (ME >= 1312)
        if (myanmarYear == 1377)
        {
            fullMoonJd += 1;
        }

        if (myanmarYear == 1344)
        {
            watat = 0;
        }
        else if (myanmarYear == 1345)
        {
            watat = 1;
        }

        return (watat, fullMoonJd);
    }

    private static (int YearType, int FirstTaguJd) CheckMyanmarYear(int myanmarYear)
    {
        var (watat, fullMoonJd) = CheckWatat(myanmarYear);
        var yearType = watat;
        var yearDelta = 0;
        int prevFullMoonJd;

        while (true)
        {
            yearDelta++;
            var (prevWatat, prevFm) = CheckWatat(myanmarYear - yearDelta);
            prevFullMoonJd = prevFm;
            if (prevWatat > 0 || yearDelta >= 3)
            {
                break;
            }
        }

        if (yearType > 0)
        {
            var dayDiff = (fullMoonJd - prevFullMoonJd) % 354;
            yearType = (dayDiff / 31) + 1;
        }

        var firstTaguJd = prevFullMoonJd + 354 * yearDelta - 102;
        return (yearType, firstTaguJd);
    }

    private static (int MyanmarYear, int YearType, int MonthNumber, MyanmarMoonPhase MoonPhase, int FortnightDay, int MonthLength, bool IsLateMonth) FromJulianDay(int julianDay)
    {
        var myanmarYear = (int)Math.Floor((julianDay - 0.5 - MyanmarEpoch) / SolarYear);
        var (yearType, firstTaguJd) = CheckMyanmarYear(myanmarYear);

        var dayOfYear = julianDay - firstTaguJd + 1;
        var bigWatatFlag = yearType / 2;
        var commonYearFlag = yearType == 0 ? 1 : 0;
        var myanmarYearLength = 354 + (1 - commonYearFlag) * 30 + bigWatatFlag;

        var monthType = (int)Math.Floor((double)(dayOfYear - 1) / myanmarYearLength);
        dayOfYear -= monthType * myanmarYearLength;

        var a = (int)Math.Floor((dayOfYear + 423) / 512.0);
        var monthNumber = (int)Math.Floor((dayOfYear - bigWatatFlag * a + commonYearFlag * a * 30 + 29.26) / 29.544);
        var e = (int)Math.Floor((monthNumber + 12) / 16.0);
        var f = (int)Math.Floor((monthNumber + 11) / 16.0);

        var monthDay = dayOfYear - (int)Math.Floor(29.544 * monthNumber - 29.26) - bigWatatFlag * e + commonYearFlag * f * 30;
        monthNumber += f * 3 - e * 4;

        var monthLength = 30 - (monthNumber % 2);
        if (monthNumber == 3)
        {
            monthLength += bigWatatFlag;
        }

        var rawMoonPhase = (monthDay + 1) / 16 + monthDay / 16 + monthDay / monthLength;
        var moonPhase = rawMoonPhase switch
        {
            0 => MyanmarMoonPhase.Waxing,
            1 => MyanmarMoonPhase.FullMoon,
            2 => MyanmarMoonPhase.Waning,
            _ => MyanmarMoonPhase.NewMoon
        };

        var fortnightDay = monthDay - 15 * (monthDay / 16);
        return (myanmarYear, yearType, monthNumber, moonPhase, fortnightDay, monthLength, monthType > 0);
    }

    private static string BuildShortLabelMm(string monthNameMm, MyanmarMoonPhase moonPhase, int fortnightDay) =>
        moonPhase switch
        {
            MyanmarMoonPhase.FullMoon => $"{monthNameMm} လပြည့်",
            MyanmarMoonPhase.NewMoon => $"{monthNameMm} လကွယ်",
            MyanmarMoonPhase.Waxing => $"{monthNameMm} ဆန်း {ToMyanmarDigits(fortnightDay)}",
            MyanmarMoonPhase.Waning => $"{monthNameMm} ဆုတ် {ToMyanmarDigits(fortnightDay)}",
            _ => monthNameMm
        };

    private static string BuildShortLabelEn(string monthNameEn, MyanmarMoonPhase moonPhase, int fortnightDay) =>
        moonPhase switch
        {
            MyanmarMoonPhase.FullMoon => $"{monthNameEn} Full Moon",
            MyanmarMoonPhase.NewMoon => $"{monthNameEn} New Moon",
            MyanmarMoonPhase.Waxing => $"{monthNameEn} Wax {fortnightDay.ToString(CultureInfo.InvariantCulture)}",
            MyanmarMoonPhase.Waning => $"{monthNameEn} Wan {fortnightDay.ToString(CultureInfo.InvariantCulture)}",
            _ => monthNameEn
        };

    #endregion
}
