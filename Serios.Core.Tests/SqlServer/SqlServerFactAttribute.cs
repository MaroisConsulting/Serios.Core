using Xunit;

namespace Serios.Core.Tests.SqlServer
{
    /// <summary>
    /// A test that needs a real SQL Server. It is skipped, with the reason, when none can be reached, so
    /// a machine or a build agent without LocalDB still gets a green run.
    /// </summary>
    public sealed class SqlServerFactAttribute : FactAttribute
    {
        public SqlServerFactAttribute()
        {
            if (SqlServerDb.UnavailableReason is { } reason)
                Skip = reason;
        }
    }
}
