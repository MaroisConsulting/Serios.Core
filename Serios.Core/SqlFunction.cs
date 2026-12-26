namespace Serios.Core
{
    /// <summary>
    /// The database functions the LINQ translator uses, for
    /// <c>DataContext.FormatFunction</c> to write in the database's own
    /// syntax. Positions in "arguments" below are the order the arguments
    /// are passed in.
    /// </summary>
    public enum SqlFunction
    {
        /// <summary>String concatenation of every argument (string.Concat, +).</summary>
        Concat,

        /// <summary>The length of a string (string.Length).</summary>
        Length,

        /// <summary>A string in upper case (ToUpper).</summary>
        ToUpper,

        /// <summary>A string in lower case (ToLower).</summary>
        ToLower,

        /// <summary>A string without leading and trailing spaces (Trim()).</summary>
        Trim,

        /// <summary>A string without leading spaces (TrimStart()).</summary>
        TrimStart,

        /// <summary>A string without trailing spaces (TrimEnd()).</summary>
        TrimEnd,

        /// <summary>Part of a string: arguments are the string, the 0-based start, and optionally the length (Substring).</summary>
        Substring,

        /// <summary>The 0-based position of the second argument in the first, or -1 (IndexOf).</summary>
        IndexOf,

        /// <summary>The first argument with every occurrence of the second replaced by the third (Replace).</summary>
        Replace,

        /// <summary>The year of a date (DateTime.Year).</summary>
        Year,

        /// <summary>The month of a date (DateTime.Month).</summary>
        Month,

        /// <summary>The day of the month of a date (DateTime.Day).</summary>
        Day,

        /// <summary>The hour of a date (DateTime.Hour).</summary>
        Hour,

        /// <summary>The minute of a date (DateTime.Minute).</summary>
        Minute,

        /// <summary>The second of a date (DateTime.Second).</summary>
        Second,

        /// <summary>The millisecond of a date (DateTime.Millisecond).</summary>
        Millisecond,

        /// <summary>The day of the year of a date (DateTime.DayOfYear).</summary>
        DayOfYear,

        /// <summary>A date without its time of day (DateTime.Date).</summary>
        Date,

        /// <summary>The first argument (a date) plus the second, in years (AddYears).</summary>
        AddYears,

        /// <summary>The first argument (a date) plus the second, in months (AddMonths).</summary>
        AddMonths,

        /// <summary>The first argument (a date) plus the second, in days (AddDays).</summary>
        AddDays,

        /// <summary>The first argument (a date) plus the second, in hours (AddHours).</summary>
        AddHours,

        /// <summary>The first argument (a date) plus the second, in minutes (AddMinutes).</summary>
        AddMinutes,

        /// <summary>The first argument (a date) plus the second, in seconds (AddSeconds).</summary>
        AddSeconds,

        /// <summary>The absolute value (Math.Abs).</summary>
        Abs,

        /// <summary>The first argument rounded to the second's number of decimals (Math.Round).</summary>
        Round,

        /// <summary>The largest integer not above the value (Math.Floor).</summary>
        Floor,

        /// <summary>The smallest integer not below the value (Math.Ceiling).</summary>
        Ceiling,

        /// <summary>The square root (Math.Sqrt).</summary>
        Sqrt,

        /// <summary>The first argument raised to the second (Math.Pow).</summary>
        Power,

        /// <summary>-1, 0 or 1 for the sign of the value (Math.Sign).</summary>
        Sign,

        /// <summary>The database server's current local date and time (DateTime.Now). No arguments.</summary>
        Now,

        /// <summary>The database server's current UTC date and time (DateTime.UtcNow). No arguments.</summary>
        UtcNow,

        /// <summary>The database server's current date, at midnight (DateTime.Today). No arguments.</summary>
        Today,

        /// <summary>The day of the week, 0 for Sunday to 6 for Saturday (DayOfWeek).</summary>
        DayOfWeek,

        /// <summary>The time of day of a date (TimeOfDay).</summary>
        TimeOfDay,

        /// <summary>The first argument with the second's number of milliseconds added (AddMilliseconds).</summary>
        AddMilliseconds,

        /// <summary>The number of year boundaries crossed from the first date to the second (SqlMethods.DateDiffYear).</summary>
        DateDiffYear,

        /// <summary>The number of month boundaries crossed from the first date to the second (SqlMethods.DateDiffMonth).</summary>
        DateDiffMonth,

        /// <summary>The number of day boundaries crossed from the first date to the second (SqlMethods.DateDiffDay).</summary>
        DateDiffDay,

        /// <summary>The number of hour boundaries crossed from the first date to the second (SqlMethods.DateDiffHour).</summary>
        DateDiffHour,

        /// <summary>The number of minute boundaries crossed from the first date to the second (SqlMethods.DateDiffMinute).</summary>
        DateDiffMinute,

        /// <summary>The number of second boundaries crossed from the first date to the second (SqlMethods.DateDiffSecond).</summary>
        DateDiffSecond,

        /// <summary>The number of millisecond boundaries crossed from the first date to the second (SqlMethods.DateDiffMillisecond).</summary>
        DateDiffMillisecond,

        /// <summary>The number of microsecond boundaries crossed from the first date to the second (SqlMethods.DateDiffMicrosecond).</summary>
        DateDiffMicrosecond,

        /// <summary>The number of nanoseconds from the first date to the second (SqlMethods.DateDiffNanosecond).</summary>
        DateDiffNanosecond,

        /// <summary>
        /// The exact time from the second date to the first, in whole
        /// milliseconds, as an integer (the first date minus the second: a
        /// TimeSpan, whose Days, TotalHours and so on are worked out from it).
        /// </summary>
        DateTimeDifference,

        /// <summary>The position of the last occurrence of the second argument in the first, from 0, or -1 (LastIndexOf).</summary>
        LastIndexOf,

        /// <summary>The position of the second argument in the first, searching from the position the third gives, from 0, or -1 (IndexOf(value, startIndex)).</summary>
        IndexOfFrom,

        /// <summary>The first argument padded on the left with the third (a one-character string) to the length the second gives (PadLeft).</summary>
        PadLeft,

        /// <summary>The first argument padded on the right with the third (a one-character string) to the length the second gives (PadRight).</summary>
        PadRight,

        /// <summary>The first argument with the third inserted at the position the second gives (Insert).</summary>
        Insert,

        /// <summary>The first argument without the characters from the position the second gives - all of them, or as many as a third argument gives (Remove).</summary>
        Remove,

        /// <summary>A value as text (ToString(), Convert.ToString).</summary>
        ToText,

        /// <summary>The first argument converted to the SQL Server type the second names, e.g. INT or FLOAT (Convert.ToInt32 and the like).</summary>
        Cast,

        /// <summary>The natural logarithm (Math.Log).</summary>
        Log,

        /// <summary>The base-10 logarithm (Math.Log10).</summary>
        Log10,

        /// <summary>e raised to the value (Math.Exp).</summary>
        Exp,

        /// <summary>The value without its fractional part (Math.Truncate).</summary>
        Truncate,

        /// <summary>The sine (Math.Sin).</summary>
        Sin,

        /// <summary>The cosine (Math.Cos).</summary>
        Cos,

        /// <summary>The tangent (Math.Tan).</summary>
        Tan,

        /// <summary>The arcsine (Math.Asin).</summary>
        Asin,

        /// <summary>The arccosine (Math.Acos).</summary>
        Acos,

        /// <summary>The arctangent (Math.Atan).</summary>
        Atan,

        /// <summary>The angle whose tangent is the first argument divided by the second (Math.Atan2).</summary>
        Atan2,
    }
}
