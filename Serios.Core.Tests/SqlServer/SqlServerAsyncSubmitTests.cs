using System.Transactions;
using Xunit;

namespace Serios.Core.Tests.SqlServer
{
    /// <summary>SubmitChangesAsync on a real SQL Server.</summary>
    public class SqlServerAsyncSubmitTests
    {
        private static Customer NewCustomer(string name, string tag) => new Customer { Name = name, Region = tag, Active = true };

        [SqlServerFact]
        public async Task Save_250Rows_InBatches_GetsKeys_AndMatchesWhatIsStored()
        {
            var tag = SqlServerDb.NewTag();
            using var dc = SqlServerDb.NewContext();
            var rows = Enumerable.Range(0, 250).Select(i => NewCustomer("Row" + i, tag)).ToList();

            foreach (var row in rows)
                dc.InsertOnSubmit(row);
            await dc.SubmitChangesAsync();

            Assert.Equal(250, rows.Select(r => r.CustomerId).Distinct().Count());

            using var read = SqlServerDb.NewContext();
            Assert.Equal(250, await read.GetTable<Customer>().CountAsync(c => c.Region == tag));
            foreach (var row in rows.Take(3).Concat(rows.TakeLast(3)))
                Assert.Equal(row.Name, (await read.FindAsync<Customer>(row.CustomerId))!.Name);
        }

        [SqlServerFact]
        public async Task Save_DoesNotBlockTheCallingThread()
        {
            using var dc = SqlServerDb.NewContext();
            dc.InsertOnSubmit(new SlowItem { Name = "Slow" });

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var pending = dc.SubmitChangesAsync();
            var handedBack = watch.Elapsed;

            Assert.False(pending.IsCompleted);
            Assert.True(handedBack < TimeSpan.FromSeconds(1), "The call took " + handedBack + " to return its task.");

            await pending;
            Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(1800));
        }

        [SqlServerFact]
        public async Task Cancelling_WhileTheDatabaseWorks_RollsTheSaveBack()
        {
            var tag = SqlServerDb.NewTag();
            using var dc = SqlServerDb.NewContext();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

            dc.InsertOnSubmit(NewCustomer("Before", tag));
            dc.InsertOnSubmit(new SlowItem { Name = "Slow" });       // the trigger keeps the statement busy for 2 seconds

            var ex = await Record.ExceptionAsync(() => dc.SubmitChangesAsync(cts.Token));

            Assert.True(ex is OperationCanceledException || ex is Microsoft.Data.SqlClient.SqlException, "Unexpected: " + ex);
            Assert.Equal(0, SqlServerDb.Scalar<int>($"SELECT COUNT(*) FROM Customer WHERE Region = '{tag}'"));
        }

        [SqlServerFact]
        public async Task Conflict_InABatch_NamesTheRow_AndSavesNothing()
        {
            var tag = SqlServerDb.NewTag();
            using (var seed = SqlServerDb.NewContext())
            {
                for (int i = 0; i < 5; i++)
                    seed.InsertOnSubmit(NewCustomer("Row" + i, tag));
                await seed.SubmitChangesAsync();
            }

            using var a = SqlServerDb.NewContext();
            using var b = SqlServerDb.NewContext();
            var mine = await a.GetTable<Customer>().Where(c => c.Region == tag).OrderBy(c => c.CustomerId).ToListAsync();

            (await b.FindAsync<Customer>(mine[3].CustomerId))!.Name = "Theirs";
            await b.SubmitChangesAsync();

            foreach (var row in mine)
                row.Name += "-mine";

            var ex = await Assert.ThrowsAsync<ChangeConflictException>(() => a.SubmitChangesAsync(ConflictMode.ContinueOnConflict));

            Assert.StartsWith("1 of 5 updates failed.", ex.Message);
            Assert.Same(mine[3], Assert.Single(a.ChangeConflicts).Object);
            Assert.Equal(0, SqlServerDb.Scalar<int>($"SELECT COUNT(*) FROM Customer WHERE Region = '{tag}' AND Name LIKE '%-mine'"));
        }

        [SqlServerFact]
        public async Task InsideATransactionScope_TheSaveRollsBackWithIt()
        {
            var tag = SqlServerDb.NewTag();

            using (var scope = new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
            {
                using var dc = SqlServerDb.NewContext();
                dc.InsertOnSubmit(NewCustomer("One", tag));
                dc.InsertOnSubmit(NewCustomer("Two", tag));
                await dc.SubmitChangesAsync();

                Assert.Equal(2, await dc.GetTable<Customer>().CountAsync(c => c.Region == tag));
                // Left without Complete().
            }

            Assert.Equal(0, SqlServerDb.Scalar<int>($"SELECT COUNT(*) FROM Customer WHERE Region = '{tag}'"));
        }

        [SqlServerFact]
        public async Task InsideATransactionScope_TheSaveCommitsWithIt()
        {
            var tag = SqlServerDb.NewTag();

            using (var scope = new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
            {
                using var dc = SqlServerDb.NewContext();
                dc.InsertOnSubmit(NewCustomer("One", tag));
                await dc.SubmitChangesAsync();
                scope.Complete();
            }

            Assert.Equal(1, SqlServerDb.Scalar<int>($"SELECT COUNT(*) FROM Customer WHERE Region = '{tag}'"));
        }
    }
}
