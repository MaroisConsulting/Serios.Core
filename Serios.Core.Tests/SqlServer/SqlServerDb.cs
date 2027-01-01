using System.Data;
using Microsoft.Data.SqlClient;

namespace Serios.Core.Tests.SqlServer
{
    /// <summary>
    /// A real SQL Server database for the integration tests: one database per test run, created on first use
    /// and dropped when the test process exits. By default it is created on LocalDB, which ships with Visual
    /// Studio; set the environment variable SERIOS_TEST_SQLSERVER to the connection string of another server
    /// (no database named in it) to use that instead.
    /// </summary>
    internal static class SqlServerDb
    {
        private const string LocalDb = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Encrypt=false;Connect Timeout=30";

        private static readonly string ServerConnectionString =
            Environment.GetEnvironmentVariable("SERIOS_TEST_SQLSERVER") is { Length: > 0 } fromEnvironment ? fromEnvironment : LocalDb;

        private static readonly Lazy<string?> Unavailable = new(Probe);
        private static readonly Lazy<string> Database = new(CreateDatabase);

        /// <summary>Why the tests cannot run, or null if a server answered.</summary>
        public static string? UnavailableReason => Unavailable.Value;

        /// <summary>The connection string of the test database (created on first use).</summary>
        public static string ConnectionString => Database.Value;

        /// <summary>A new context on the test database; it owns its connection.</summary>
        public static DataContext NewContext() => new DataContext(ConnectionString);

        /// <summary>Runs a statement that returns nothing, on the test database.</summary>
        public static void Execute(string sql)
        {
            using var connection = new SqlConnection(ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        /// <summary>Runs a statement and returns the first column of its first row, on the test database.</summary>
        public static T Scalar<T>(string sql)
        {
            using var connection = new SqlConnection(ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return (T)Convert.ChangeType(command.ExecuteScalar()!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>A value no other test uses, to tag the rows a test creates.</summary>
        public static string NewTag() => Guid.NewGuid().ToString("N");

        private static string? Probe()
        {
            try
            {
                using var connection = new SqlConnection(ServerConnectionString);
                connection.Open();
                return null;
            }
            catch (Exception ex)
            {
                return "No SQL Server is reachable (" + ex.GetType().Name + ": " + FirstLine(ex.Message) +
                       "). Install LocalDB with Visual Studio, or set SERIOS_TEST_SQLSERVER.";
            }
        }

        private static string FirstLine(string text)
        {
            int end = text.IndexOfAny(new[] { '\r', '\n' });
            return end < 0 ? text : text.Substring(0, end);
        }

        private static string CreateDatabase()
        {
            var name = "SeriosTests_" + Guid.NewGuid().ToString("N");

            using (var server = new SqlConnection(ServerConnectionString))
            {
                server.Open();
                Run(server, "CREATE DATABASE [" + name + "]");
            }

            var builder = new SqlConnectionStringBuilder(ServerConnectionString) { InitialCatalog = name };
            var connectionString = builder.ConnectionString;

            using (var connection = new SqlConnection(connectionString))
            {
                connection.Open();
                foreach (var statement in Schema)
                    Run(connection, statement);
            }

            AppDomain.CurrentDomain.ProcessExit += (_, _) => Drop(name);
            return connectionString;
        }

        private static void Drop(string name)
        {
            try
            {
                SqlConnection.ClearAllPools();
                using var server = new SqlConnection(ServerConnectionString);
                server.Open();
                Run(server, "ALTER DATABASE [" + name + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + name + "]");
            }
            catch
            {
                // A database left behind is only untidy: its name starts with SeriosTests_.
            }
        }

        private static void Run(SqlConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        /// <summary>One batch per entry: a trigger has to be the only statement of its batch.</summary>
        private static readonly string[] Schema =
        {
            "CREATE TABLE Customer (CustomerId INT IDENTITY(1,1) PRIMARY KEY, Name NVARCHAR(100) NOT NULL, Region NVARCHAR(50) NULL, Active BIT NOT NULL, [Rank] INT NULL)",
            "CREATE TABLE AuditLog (AuditId INT IDENTITY(1000,1) PRIMARY KEY, CustomerName NVARCHAR(100) NOT NULL)",
            @"CREATE TRIGGER Customer_Audit ON Customer AFTER INSERT AS
              INSERT INTO AuditLog (CustomerName) SELECT Name FROM inserted",
            "CREATE TABLE OrderHeader (OrderId INT IDENTITY(1,1) PRIMARY KEY, CustomerId INT NULL REFERENCES Customer (CustomerId), Total DECIMAL(18,2) NOT NULL)",
            "CREATE TABLE Meeting (MeetingId INT IDENTITY(1,1) PRIMARY KEY, Name NVARCHAR(100) NOT NULL, StartsOn DATETIME NOT NULL)",
            "CREATE TABLE SlowItem (SlowId INT IDENTITY(1,1) PRIMARY KEY, Name NVARCHAR(50) NOT NULL)",
            @"CREATE TRIGGER SlowItem_Wait ON SlowItem AFTER INSERT AS
              WAITFOR DELAY '00:00:02'",
            "INSERT INTO Customer (Name, Region, Active, [Rank]) VALUES ('Ann','East',1,1),('Bob','West',0,NULL),('Cy','East',1,3)",
        };
    }
}
