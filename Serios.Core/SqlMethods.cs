namespace Serios.Core
{
    /// <summary>
    /// SQL operators that have no .NET equivalent, for use inside a LINQ
    /// query on a <see cref="DataContext"/> table - the counterpart of LINQ
    /// to SQL's System.Data.Linq.SqlClient.SqlMethods. Like only means
    /// something when translated to SQL, and throws when called directly;
    /// the DateDiff methods also work outside a query, counting the way SQL
    /// Server does.
    /// </summary>
    public static class SqlMethods
    {
        /// <summary>
        /// SQL's LIKE: <c>Where(x =&gt; SqlMethods.Like(x.Code, "A_1%"))</c>.
        /// <c>%</c> matches any run of characters, <c>_</c> any one character.
        /// </summary>
        /// <param name="matchExpression">The string tested.</param>
        /// <param name="pattern">The LIKE pattern.</param>
        /// <returns>Never returns; the call is translated to SQL.</returns>
        /// <exception cref="NotSupportedException">Always, when called outside a query.</exception>
        public static bool Like(string? matchExpression, string pattern) =>
            throw new NotSupportedException("SqlMethods.Like can only be used inside a query, where it is translated to SQL.");

        /// <summary>
        /// SQL's LIKE with an escape character, for matching a literal
        /// <c>%</c> or <c>_</c>: <c>SqlMethods.Like(x.Code, "100!%", '!')</c>.
        /// </summary>
        /// <param name="matchExpression">The string tested.</param>
        /// <param name="pattern">The LIKE pattern.</param>
        /// <param name="escapeCharacter">The character that makes the next one literal.</param>
        /// <returns>Never returns; the call is translated to SQL.</returns>
        /// <exception cref="NotSupportedException">Always, when called outside a query.</exception>
        public static bool Like(string? matchExpression, string pattern, char escapeCharacter) =>
            throw new NotSupportedException("SqlMethods.Like can only be used inside a query, where it is translated to SQL.");

        /// <summary>
        /// The number of year boundaries crossed from <paramref name="startDate"/> to
        /// <paramref name="endDate"/>, as SQL Server's <c>DATEDIFF(year, start, end)</c>
        /// counts them. Inside a query it is translated to that.
        /// </summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffYear(DateTime startDate, DateTime endDate) => DateDiff(TimeUnit.Year, startDate, endDate);

        /// <summary>The same as <see cref="DateDiffYear(DateTime, DateTime)"/>; null if either date is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffYear(DateTime? startDate, DateTime? endDate) =>
            startDate is DateTime start && endDate is DateTime end ? DateDiff(TimeUnit.Year, start, end) : null;

        /// <summary>The same as <see cref="DateDiffYear(DateTime, DateTime)"/>, for two moments compared in UTC.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffYear(DateTimeOffset startDate, DateTimeOffset endDate) =>
            DateDiff(TimeUnit.Year, startDate.UtcDateTime, endDate.UtcDateTime);

        /// <summary>The same as <see cref="DateDiffYear(DateTimeOffset, DateTimeOffset)"/>; null if either is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffYear(DateTimeOffset? startDate, DateTimeOffset? endDate) =>
            startDate is DateTimeOffset start && endDate is DateTimeOffset end ? DateDiff(TimeUnit.Year, start.UtcDateTime, end.UtcDateTime) : null;

        /// <summary>
        /// The number of month boundaries crossed from <paramref name="startDate"/> to
        /// <paramref name="endDate"/>, as SQL Server's <c>DATEDIFF(month, start, end)</c>
        /// counts them. Inside a query it is translated to that.
        /// </summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffMonth(DateTime startDate, DateTime endDate) => DateDiff(TimeUnit.Month, startDate, endDate);

        /// <summary>The same as <see cref="DateDiffMonth(DateTime, DateTime)"/>; null if either date is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffMonth(DateTime? startDate, DateTime? endDate) =>
            startDate is DateTime start && endDate is DateTime end ? DateDiff(TimeUnit.Month, start, end) : null;

        /// <summary>The same as <see cref="DateDiffMonth(DateTime, DateTime)"/>, for two moments compared in UTC.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffMonth(DateTimeOffset startDate, DateTimeOffset endDate) =>
            DateDiff(TimeUnit.Month, startDate.UtcDateTime, endDate.UtcDateTime);

        /// <summary>The same as <see cref="DateDiffMonth(DateTimeOffset, DateTimeOffset)"/>; null if either is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffMonth(DateTimeOffset? startDate, DateTimeOffset? endDate) =>
            startDate is DateTimeOffset start && endDate is DateTimeOffset end ? DateDiff(TimeUnit.Month, start.UtcDateTime, end.UtcDateTime) : null;

        /// <summary>
        /// The number of day boundaries crossed from <paramref name="startDate"/> to
        /// <paramref name="endDate"/>, as SQL Server's <c>DATEDIFF(day, start, end)</c>
        /// counts them. Inside a query it is translated to that.
        /// </summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffDay(DateTime startDate, DateTime endDate) => DateDiff(TimeUnit.Day, startDate, endDate);

        /// <summary>The same as <see cref="DateDiffDay(DateTime, DateTime)"/>; null if either date is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffDay(DateTime? startDate, DateTime? endDate) =>
            startDate is DateTime start && endDate is DateTime end ? DateDiff(TimeUnit.Day, start, end) : null;

        /// <summary>The same as <see cref="DateDiffDay(DateTime, DateTime)"/>, for two moments compared in UTC.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffDay(DateTimeOffset startDate, DateTimeOffset endDate) =>
            DateDiff(TimeUnit.Day, startDate.UtcDateTime, endDate.UtcDateTime);

        /// <summary>The same as <see cref="DateDiffDay(DateTimeOffset, DateTimeOffset)"/>; null if either is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffDay(DateTimeOffset? startDate, DateTimeOffset? endDate) =>
            startDate is DateTimeOffset start && endDate is DateTimeOffset end ? DateDiff(TimeUnit.Day, start.UtcDateTime, end.UtcDateTime) : null;

        /// <summary>
        /// The number of hour boundaries crossed from <paramref name="startDate"/> to
        /// <paramref name="endDate"/>, as SQL Server's <c>DATEDIFF(hour, start, end)</c>
        /// counts them. Inside a query it is translated to that.
        /// </summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffHour(DateTime startDate, DateTime endDate) => DateDiff(TimeUnit.Hour, startDate, endDate);

        /// <summary>The same as <see cref="DateDiffHour(DateTime, DateTime)"/>; null if either date is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffHour(DateTime? startDate, DateTime? endDate) =>
            startDate is DateTime start && endDate is DateTime end ? DateDiff(TimeUnit.Hour, start, end) : null;

        /// <summary>The same as <see cref="DateDiffHour(DateTime, DateTime)"/>, for two moments compared in UTC.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffHour(DateTimeOffset startDate, DateTimeOffset endDate) =>
            DateDiff(TimeUnit.Hour, startDate.UtcDateTime, endDate.UtcDateTime);

        /// <summary>The same as <see cref="DateDiffHour(DateTimeOffset, DateTimeOffset)"/>; null if either is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffHour(DateTimeOffset? startDate, DateTimeOffset? endDate) =>
            startDate is DateTimeOffset start && endDate is DateTimeOffset end ? DateDiff(TimeUnit.Hour, start.UtcDateTime, end.UtcDateTime) : null;

        /// <summary>
        /// The number of minute boundaries crossed from <paramref name="startDate"/> to
        /// <paramref name="endDate"/>, as SQL Server's <c>DATEDIFF(minute, start, end)</c>
        /// counts them. Inside a query it is translated to that.
        /// </summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffMinute(DateTime startDate, DateTime endDate) => DateDiff(TimeUnit.Minute, startDate, endDate);

        /// <summary>The same as <see cref="DateDiffMinute(DateTime, DateTime)"/>; null if either date is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffMinute(DateTime? startDate, DateTime? endDate) =>
            startDate is DateTime start && endDate is DateTime end ? DateDiff(TimeUnit.Minute, start, end) : null;

        /// <summary>The same as <see cref="DateDiffMinute(DateTime, DateTime)"/>, for two moments compared in UTC.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffMinute(DateTimeOffset startDate, DateTimeOffset endDate) =>
            DateDiff(TimeUnit.Minute, startDate.UtcDateTime, endDate.UtcDateTime);

        /// <summary>The same as <see cref="DateDiffMinute(DateTimeOffset, DateTimeOffset)"/>; null if either is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffMinute(DateTimeOffset? startDate, DateTimeOffset? endDate) =>
            startDate is DateTimeOffset start && endDate is DateTimeOffset end ? DateDiff(TimeUnit.Minute, start.UtcDateTime, end.UtcDateTime) : null;

        /// <summary>
        /// The number of second boundaries crossed from <paramref name="startDate"/> to
        /// <paramref name="endDate"/>, as SQL Server's <c>DATEDIFF(second, start, end)</c>
        /// counts them. Inside a query it is translated to that.
        /// </summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffSecond(DateTime startDate, DateTime endDate) => DateDiff(TimeUnit.Second, startDate, endDate);

        /// <summary>The same as <see cref="DateDiffSecond(DateTime, DateTime)"/>; null if either date is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffSecond(DateTime? startDate, DateTime? endDate) =>
            startDate is DateTime start && endDate is DateTime end ? DateDiff(TimeUnit.Second, start, end) : null;

        /// <summary>The same as <see cref="DateDiffSecond(DateTime, DateTime)"/>, for two moments compared in UTC.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffSecond(DateTimeOffset startDate, DateTimeOffset endDate) =>
            DateDiff(TimeUnit.Second, startDate.UtcDateTime, endDate.UtcDateTime);

        /// <summary>The same as <see cref="DateDiffSecond(DateTimeOffset, DateTimeOffset)"/>; null if either is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffSecond(DateTimeOffset? startDate, DateTimeOffset? endDate) =>
            startDate is DateTimeOffset start && endDate is DateTimeOffset end ? DateDiff(TimeUnit.Second, start.UtcDateTime, end.UtcDateTime) : null;

        /// <summary>
        /// The number of millisecond boundaries crossed from <paramref name="startDate"/> to
        /// <paramref name="endDate"/>, as SQL Server's <c>DATEDIFF(millisecond, start, end)</c>
        /// counts them. Inside a query it is translated to that.
        /// </summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffMillisecond(DateTime startDate, DateTime endDate) => DateDiff(TimeUnit.Millisecond, startDate, endDate);

        /// <summary>The same as <see cref="DateDiffMillisecond(DateTime, DateTime)"/>; null if either date is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffMillisecond(DateTime? startDate, DateTime? endDate) =>
            startDate is DateTime start && endDate is DateTime end ? DateDiff(TimeUnit.Millisecond, start, end) : null;

        /// <summary>The same as <see cref="DateDiffMillisecond(DateTime, DateTime)"/>, for two moments compared in UTC.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffMillisecond(DateTimeOffset startDate, DateTimeOffset endDate) =>
            DateDiff(TimeUnit.Millisecond, startDate.UtcDateTime, endDate.UtcDateTime);

        /// <summary>The same as <see cref="DateDiffMillisecond(DateTimeOffset, DateTimeOffset)"/>; null if either is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffMillisecond(DateTimeOffset? startDate, DateTimeOffset? endDate) =>
            startDate is DateTimeOffset start && endDate is DateTimeOffset end ? DateDiff(TimeUnit.Millisecond, start.UtcDateTime, end.UtcDateTime) : null;

        /// <summary>
        /// The number of microsecond boundaries crossed from <paramref name="startDate"/> to
        /// <paramref name="endDate"/>, as SQL Server's <c>DATEDIFF(microsecond, start, end)</c>
        /// counts them. Inside a query it is translated to that.
        /// </summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffMicrosecond(DateTime startDate, DateTime endDate) => DateDiff(TimeUnit.Microsecond, startDate, endDate);

        /// <summary>The same as <see cref="DateDiffMicrosecond(DateTime, DateTime)"/>; null if either date is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffMicrosecond(DateTime? startDate, DateTime? endDate) =>
            startDate is DateTime start && endDate is DateTime end ? DateDiff(TimeUnit.Microsecond, start, end) : null;

        /// <summary>The same as <see cref="DateDiffMicrosecond(DateTime, DateTime)"/>, for two moments compared in UTC.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffMicrosecond(DateTimeOffset startDate, DateTimeOffset endDate) =>
            DateDiff(TimeUnit.Microsecond, startDate.UtcDateTime, endDate.UtcDateTime);

        /// <summary>The same as <see cref="DateDiffMicrosecond(DateTimeOffset, DateTimeOffset)"/>; null if either is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffMicrosecond(DateTimeOffset? startDate, DateTimeOffset? endDate) =>
            startDate is DateTimeOffset start && endDate is DateTimeOffset end ? DateDiff(TimeUnit.Microsecond, start.UtcDateTime, end.UtcDateTime) : null;

        /// <summary>
        /// The number of nanosecond boundaries crossed from <paramref name="startDate"/> to
        /// <paramref name="endDate"/>, as SQL Server's <c>DATEDIFF(nanosecond, start, end)</c>
        /// counts them. Inside a query it is translated to that.
        /// </summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffNanosecond(DateTime startDate, DateTime endDate) => DateDiff(TimeUnit.Nanosecond, startDate, endDate);

        /// <summary>The same as <see cref="DateDiffNanosecond(DateTime, DateTime)"/>; null if either date is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffNanosecond(DateTime? startDate, DateTime? endDate) =>
            startDate is DateTime start && endDate is DateTime end ? DateDiff(TimeUnit.Nanosecond, start, end) : null;

        /// <summary>The same as <see cref="DateDiffNanosecond(DateTime, DateTime)"/>, for two moments compared in UTC.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int DateDiffNanosecond(DateTimeOffset startDate, DateTimeOffset endDate) =>
            DateDiff(TimeUnit.Nanosecond, startDate.UtcDateTime, endDate.UtcDateTime);

        /// <summary>The same as <see cref="DateDiffNanosecond(DateTimeOffset, DateTimeOffset)"/>; null if either is null.</summary>
        /// <param name="startDate">The start.</param>
        /// <param name="endDate">The end.</param>
        public static int? DateDiffNanosecond(DateTimeOffset? startDate, DateTimeOffset? endDate) =>
            startDate is DateTimeOffset start && endDate is DateTimeOffset end ? DateDiff(TimeUnit.Nanosecond, start.UtcDateTime, end.UtcDateTime) : null;

        /// <summary>The units the DateDiff methods count.</summary>
        private enum TimeUnit
        {
            /// <summary>Years.</summary>
            Year,

            /// <summary>Months.</summary>
            Month,

            /// <summary>Days.</summary>
            Day,

            /// <summary>Hours.</summary>
            Hour,

            /// <summary>Minutes.</summary>
            Minute,

            /// <summary>Seconds.</summary>
            Second,

            /// <summary>Milliseconds.</summary>
            Millisecond,

            /// <summary>Microseconds.</summary>
            Microsecond,

            /// <summary>Nanoseconds.</summary>
            Nanosecond,
        }

        /// <summary>Counts the boundaries of a unit crossed from one date to another, as DATEDIFF does.</summary>
        /// <param name="unit">The unit.</param>
        /// <param name="start">The start.</param>
        /// <param name="end">The end.</param>
        /// <exception cref="OverflowException">The count does not fit in an int.</exception>
        private static int DateDiff(TimeUnit unit, DateTime start, DateTime end)
        {
            long Boundaries(long ticksPerUnit) => end.Ticks / ticksPerUnit - start.Ticks / ticksPerUnit;

            long count = unit switch
            {
                TimeUnit.Year => end.Year - start.Year,
                TimeUnit.Month => (end.Year - start.Year) * 12L + end.Month - start.Month,
                TimeUnit.Day => Boundaries(TimeSpan.TicksPerDay),
                TimeUnit.Hour => Boundaries(TimeSpan.TicksPerHour),
                TimeUnit.Minute => Boundaries(TimeSpan.TicksPerMinute),
                TimeUnit.Second => Boundaries(TimeSpan.TicksPerSecond),
                TimeUnit.Millisecond => Boundaries(TimeSpan.TicksPerMillisecond),
                TimeUnit.Microsecond => Boundaries(10),
                _ => checked((end.Ticks - start.Ticks) * 100),
            };

            return checked((int)count);
        }
    }
}
