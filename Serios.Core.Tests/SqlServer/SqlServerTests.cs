using System.Transactions;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Serios.Core.Tests.SqlServer
{
    /// <summary>
    /// What SQLite cannot show: the behaviour of the library on a real SQL Server. Each test tags the rows it
    /// creates with a value of its own, so the tests can run side by side in one database.
    /// </summary>
    public class SqlServerTests
    {
        private static Customer NewCustomer(string name, string tag) => new Customer { Name = name, Region = tag, Active = true };

        private static int NewMeeting(string name, string startsOn) =>
            SqlServerDb.Scalar<int>($"INSERT INTO Meeting (Name, StartsOn) OUTPUT INSERTED.MeetingId VALUES ('{name}', '{startsOn}')");

        // ---- saving ---------------------------------------------------------------------

        [SqlServerFact]
        public void Insert_ReadsBackTheIdentity_WhenATriggerInsertsAnotherIdentityRow()
        {
            var tag = SqlServerDb.NewTag();
            using var dc = SqlServerDb.NewContext();
            var customer = NewCustomer("Dee", tag);

            dc.InsertOnSubmit(customer);
            dc.SubmitChanges();

            // The audit trigger inserts into a table whose identity starts at 1000; @@IDENTITY would return that one.
            var stored = SqlServerDb.Scalar<int>($"SELECT CustomerId FROM Customer WHERE Region = '{tag}'");
            Assert.Equal(stored, customer.CustomerId);
            Assert.True(customer.CustomerId < 1000);
            Assert.Equal(1, SqlServerDb.Scalar<int>("SELECT COUNT(*) FROM AuditLog WHERE CustomerName = 'Dee' AND AuditId >= 1000"));
        }

        [SqlServerFact]
        public void Insert_SeveralRows_GetDistinctKeys()
        {
            var tag = SqlServerDb.NewTag();
            using var dc = SqlServerDb.NewContext();
            var rows = Enumerable.Range(0, 5).Select(i => NewCustomer("Row" + i, tag)).ToList();

            foreach (var row in rows)
                dc.InsertOnSubmit(row);
            dc.SubmitChanges();

            Assert.Equal(5, rows.Select(r => r.CustomerId).Distinct().Count());
            Assert.All(rows, r => Assert.True(r.CustomerId > 0));
        }

        [SqlServerFact]
        public void Update_And_Delete_RoundTrip()
        {
            var tag = SqlServerDb.NewTag();
            int id;
            using (var dc = SqlServerDb.NewContext())
            {
                var customer = NewCustomer("Eve", tag);
                dc.InsertOnSubmit(customer);
                dc.SubmitChanges();
                id = customer.CustomerId;

                customer.Name = "Eva";
                customer.Rank = 9;
                dc.SubmitChanges();
            }

            using (var dc = SqlServerDb.NewContext())
            {
                var loaded = dc.Find<Customer>(id)!;
                Assert.Equal("Eva", loaded.Name);
                Assert.Equal(9, loaded.Rank);

                dc.DeleteOnSubmit(loaded);
                dc.SubmitChanges();
            }

            using (var dc = SqlServerDb.NewContext())
                Assert.Null(dc.Find<Customer>(id));
        }

        [SqlServerFact]
        public void Decimal_RoundTripsWithItsScale()
        {
            using var dc = SqlServerDb.NewContext();
            var order = new OrderHeader { Total = 1234.56m };

            dc.InsertOnSubmit(order);
            dc.SubmitChanges();

            using var again = SqlServerDb.NewContext();
            Assert.Equal(1234.56m, again.Find<OrderHeader>(order.OrderId)!.Total);
        }

        // ---- the datetime trap ----------------------------------------------------------

        [SqlServerFact]
        public void DateTime_WithoutATypeName_GivesAFalseConflict_AndTheMessageSaysWhy()
        {
            var id = NewMeeting("Fragile", "2026-03-15 10:30:00.003");
            using var dc = SqlServerDb.NewContext();
            var meeting = dc.Find<Meeting>(id)!;

            meeting.Name = "Renamed";
            var ex = Assert.Throws<ChangeConflictException>(() => dc.SubmitChanges());

            Assert.Contains("Meeting.StartsOn", ex.Message);
            Assert.Contains("[Column(TypeName = \"datetime\")]", ex.Message);
        }

        [SqlServerFact]
        public void DateTime_DeclaredAsDatetime_SavesWithoutAConflict()
        {
            var id = NewMeeting("Sturdy", "2026-03-15 10:30:00.003");
            using (var dc = SqlServerDb.NewContext())
            {
                dc.Find<LegacyMeeting>(id)!.Name = "Renamed";
                dc.SubmitChanges();
            }

            Assert.Equal("Renamed", SqlServerDb.Scalar<string>($"SELECT Name FROM Meeting WHERE MeetingId = {id}"));
        }

        // ---- translation ----------------------------------------------------------------

        [SqlServerFact]
        public void Paging_UsesOffsetAndFetch()
        {
            var tag = SqlServerDb.NewTag();
            using (var dc = SqlServerDb.NewContext())
            {
                for (int i = 0; i < 10; i++)
                    dc.InsertOnSubmit(NewCustomer("P" + i, tag));
                dc.SubmitChanges();
            }

            using var read = SqlServerDb.NewContext();
            var ordered = read.GetTable<Customer>().Where(c => c.Region == tag).OrderBy(c => c.CustomerId);

            Assert.Equal(new[] { "P3", "P4", "P5", "P6" }, ordered.Skip(3).Take(4).Select(c => c.Name).ToList());
            Assert.Equal(new[] { "P0", "P1" }, ordered.Take(2).Select(c => c.Name).ToList());
            Assert.Equal(new[] { "P8", "P9" }, ordered.Skip(8).Select(c => c.Name).ToList());
        }

        [SqlServerFact]
        public void InList_OfAThousandValues_Runs_AndMoreIsRefused()
        {
            var tag = SqlServerDb.NewTag();
            using (var dc = SqlServerDb.NewContext())
            {
                dc.InsertOnSubmit(NewCustomer("n5", tag));
                dc.InsertOnSubmit(NewCustomer("n999", tag));
                dc.InsertOnSubmit(NewCustomer("other", tag));
                dc.SubmitChanges();
            }

            using var read = SqlServerDb.NewContext();
            var thousand = Enumerable.Range(0, 1000).Select(i => "n" + i).ToArray();
            var tooMany = Enumerable.Range(0, 1001).Select(i => "n" + i).ToArray();

            var names = read.GetTable<Customer>().Where(c => c.Region == tag && thousand.Contains(c.Name)).OrderBy(c => c.Name).Select(c => c.Name).ToList();

            Assert.Equal(new[] { "n5", "n999" }, names);
            Assert.Throws<NotSupportedException>(() => read.GetTable<Customer>().Where(c => tooMany.Contains(c.Name)).ToList());
        }

        [SqlServerFact]
        public void StringAndDateFunctions_TranslateToSqlServer()
        {
            var id = NewMeeting("Launch", "2026-03-15 10:30:00");
            using var dc = SqlServerDb.NewContext();
            var meetings = dc.GetTable<Meeting>().Where(m => m.MeetingId == id);

            Assert.Single(meetings.Where(m => m.StartsOn.Year == 2026 && m.StartsOn.Month == 3 && m.StartsOn.Day == 15));
            Assert.Single(meetings.Where(m => m.StartsOn.Hour == 10 && m.StartsOn.Minute == 30));
            Assert.Single(meetings.Where(m => m.Name.Length == 6 && m.Name.Substring(0, 3) == "Lau"));
            Assert.Single(meetings.Where(m => m.Name.IndexOf("nch") == 3));
            Assert.Single(meetings.Where(m => m.Name.StartsWith("La") && m.Name.EndsWith("ch") && m.Name.Contains("un")));
            Assert.Equal("Launch!", meetings.Select(m => m.Name + "!").Single());
        }

        // ---- async, for real ------------------------------------------------------------

        [SqlServerFact]
        public async Task Async_Queries_MatchTheSyncOnes()
        {
            var tag = SqlServerDb.NewTag();
            using (var dc = SqlServerDb.NewContext())
            {
                for (int i = 1; i <= 4; i++)
                    dc.InsertOnSubmit(NewCustomer("A" + i, tag));
                dc.SubmitChanges();
            }

            using var read = SqlServerDb.NewContext();
            var mine = read.GetTable<Customer>().Where(c => c.Region == tag);

            Assert.Equal(mine.OrderBy(c => c.CustomerId).Select(c => c.Name).ToList(),
                         (await mine.OrderBy(c => c.CustomerId).ToListAsync()).Select(c => c.Name));
            Assert.Equal(4, await mine.CountAsync());
            Assert.True(await mine.AnyAsync(c => c.Name == "A3"));
            Assert.False(await mine.AllAsync(c => c.Name == "A3"));
            Assert.Equal("A1", (await mine.OrderBy(c => c.CustomerId).FirstAsync()).Name);
            Assert.Equal(mine.Max(c => c.CustomerId), await mine.MaxAsync(c => c.CustomerId));
            Assert.Equal(mine.Sum(c => c.CustomerId), await mine.SumAsync(c => c.CustomerId));

            var first = mine.OrderBy(c => c.CustomerId).First();
            Assert.Same(first, await read.FindAsync<Customer>(first.CustomerId));
            Assert.Null(await read.FindAsync<Customer>(int.MaxValue));
        }

        [SqlServerFact]
        public async Task Async_Decimal_Aggregates()
        {
            var tag = SqlServerDb.NewTag();
            using (var dc = SqlServerDb.NewContext())
            {
                var customer = NewCustomer("Payer", tag);
                dc.InsertOnSubmit(customer);
                dc.SubmitChanges();
                dc.InsertOnSubmit(new OrderHeader { CustomerId = customer.CustomerId, Total = 10.25m });
                dc.InsertOnSubmit(new OrderHeader { CustomerId = customer.CustomerId, Total = 4.50m });
                dc.SubmitChanges();
            }

            using var read = SqlServerDb.NewContext();
            var id = read.GetTable<Customer>().Single(c => c.Region == tag).CustomerId;
            var orders = read.GetTable<OrderHeader>().Where(o => o.CustomerId == id);

            Assert.Equal(14.75m, await orders.SumAsync(o => o.Total));
            Assert.Equal(7.375m, await orders.AverageAsync(o => o.Total));
        }

        [SqlServerFact]
        public async Task Async_DoesNotBlockTheCallingThread()
        {
            using var dc = SqlServerDb.NewContext();

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var pending = dc.ExecuteQueryAsync<int>("WAITFOR DELAY '00:00:02'; SELECT 1");
            var handedBack = watch.Elapsed;

            Assert.False(pending.IsCompleted);
            Assert.True(handedBack < TimeSpan.FromSeconds(1), "The call took " + handedBack + " to return its task.");

            Assert.Equal(new[] { 1 }, await pending);
            Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(1800));
        }

        [SqlServerFact]
        public async Task Async_Cancellation_StopsTheQuery_AndTheContextStaysUsable()
        {
            using var dc = SqlServerDb.NewContext();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var ex = await Record.ExceptionAsync(() => dc.ExecuteQueryAsync<int>("WAITFOR DELAY '00:00:10'; SELECT 1", new object?[0], cts.Token));

            Assert.True(ex is OperationCanceledException || ex is SqlException, "Unexpected: " + ex);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));

            Assert.True(await dc.GetTable<Customer>().AnyAsync());
        }

        [SqlServerFact]
        public async Task Async_InsideATransactionScope_SeesTheScopesWork_AndRollsBackWithIt()
        {
            var tag = SqlServerDb.NewTag();

            using (var scope = new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
            {
                using var dc = SqlServerDb.NewContext();
                dc.InsertOnSubmit(NewCustomer("Scoped", tag));
                dc.SubmitChanges();

                Assert.Equal(1, await dc.GetTable<Customer>().CountAsync(c => c.Region == tag));
                // The scope is left without Complete().
            }

            using var after = SqlServerDb.NewContext();
            Assert.Equal(0, await after.GetTable<Customer>().CountAsync(c => c.Region == tag));
        }
    }
}
