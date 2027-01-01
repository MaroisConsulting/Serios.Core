using Xunit;

namespace Serios.Core.Tests
{
    /// <summary>
    /// SubmitChangesAsync: the same saves as SubmitChanges, with one row per command (batch size 1) and in
    /// batches (25). The seeded customers are 1 Ann, 2 Bob and 3 Cy.
    /// </summary>
    public class AsyncSubmitTests
    {
        private static TestContext Context(Db db, int batchSize)
        {
            var dc = db.NewContext();
            dc.BatchSize = batchSize;
            return dc;
        }

        private static string[] Names(Db db)
        {
            using var dc = db.NewContext();
            return dc.GetTable<Customer>().OrderBy(c => c.CustomerId).Select(c => c.Name).ToArray();
        }

        [Theory]
        [InlineData(1)]
        [InlineData(25)]
        public async Task Insert_Update_Delete_RoundTrip(int batchSize)
        {
            using var db = new Db();
            using var dc = Context(db, batchSize);
            var added = Enumerable.Range(0, 5).Select(i => new Customer { Name = "New" + i, Active = true }).ToList();

            foreach (var customer in added)
                dc.InsertOnSubmit(customer);
            dc.Find<Customer>(1)!.Name = "Annie";
            dc.DeleteOnSubmit(dc.Find<Customer>(2)!);

            await dc.SubmitChangesAsync();

            Assert.Equal(Enumerable.Range(4, 5), added.Select(c => c.CustomerId));
            Assert.Equal(new[] { "Annie", "Cy", "New0", "New1", "New2", "New3", "New4" }, Names(db));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(25)]
        public async Task ParentsAndChildren_GetTheirForeignKeys(int batchSize)
        {
            using var db = new Db();
            using var dc = Context(db, batchSize);
            var teams = new List<Team>();

            for (int t = 1; t <= 3; t++)
            {
                var team = new Team { Name = "T" + t };
                team.Players.Add(new Player { Name = "P" + t + "a" });
                team.Players.Add(new Player { Name = "P" + t + "b" });
                teams.Add(team);
                dc.InsertOnSubmit(team);
            }

            await dc.SubmitChangesAsync();

            using var read = db.NewContext();
            foreach (var team in teams)
                Assert.Equal(2, read.GetTable<Player>().Count(p => p.TeamId == team.TeamId));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(25)]
        public async Task Conflict_ContinuingOnConflict_ReportsEachRow_AndSavesNothing(int batchSize)
        {
            using var db = new Db();
            using var a = Context(db, batchSize);
            using var b = db.NewContext();
            var a1 = a.Find<Customer>(1)!;
            var a2 = a.Find<Customer>(2)!;
            var a3 = a.Find<Customer>(3)!;

            b.Find<Customer>(2)!.Name = "Bobby";
            b.SubmitChanges();

            a1.Name = "A1";
            a2.Name = "A2";
            a3.Name = "A3";
            var ex = await Assert.ThrowsAsync<ChangeConflictException>(() => a.SubmitChangesAsync(ConflictMode.ContinueOnConflict));

            Assert.StartsWith("1 of 3 updates failed.", ex.Message);
            Assert.Same(a2, Assert.Single(a.ChangeConflicts).Object);
            Assert.Equal(new[] { "Ann", "Bobby", "Cy" }, Names(db));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(25)]
        public async Task Conflict_FailingOnTheFirst_StopsThere(int batchSize)
        {
            using var db = new Db();
            using var a = Context(db, batchSize);
            using var b = db.NewContext();
            var a1 = a.Find<Customer>(1)!;
            var a2 = a.Find<Customer>(2)!;

            b.Find<Customer>(1)!.Name = "Anne";
            b.SubmitChanges();

            a1.Name = "A1";
            a2.Name = "A2";
            var ex = await Assert.ThrowsAsync<ChangeConflictException>(() => a.SubmitChangesAsync());

            Assert.StartsWith(ChangeConflictException.StandardMessage, ex.Message);
            Assert.Same(a1, Assert.Single(a.ChangeConflicts).Object);
            Assert.Equal(new[] { "Anne", "Bob", "Cy" }, Names(db));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(25)]
        public async Task Delete_OfARowAlreadyGone_IsNotAConflict(int batchSize)
        {
            using var db = new Db();
            using var a = Context(db, batchSize);
            using var b = db.NewContext();
            var a1 = a.Find<Customer>(1)!;
            var a2 = a.Find<Customer>(2)!;

            b.DeleteOnSubmit(b.Find<Customer>(2)!);
            b.SubmitChanges();

            a.DeleteOnSubmit(a1);
            a.DeleteOnSubmit(a2);
            await a.SubmitChangesAsync();

            Assert.Equal(new[] { "Cy" }, Names(db));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(25)]
        public async Task Failure_RollsBackAndPutsTheKeysBack(int batchSize)
        {
            using var db = new Db();
            using var dc = Context(db, batchSize);
            var first = new Team { Name = "Greens" };
            var second = new Team { Name = "Reds" };

            dc.InsertOnSubmit(first);
            dc.InsertOnSubmit(second);
            dc.InsertOnSubmit(new Team { Name = null! });        // NOT NULL violation

            await Assert.ThrowsAnyAsync<Exception>(() => dc.SubmitChangesAsync());

            Assert.Equal(0, first.TeamId);
            Assert.Equal(0, second.TeamId);
            using var read = db.NewContext();
            Assert.Equal(1, read.GetTable<Team>().Count());
        }

        [Theory]
        [InlineData(1)]
        [InlineData(25)]
        public async Task ColumnsTheDatabaseGenerates_AreReadBack(int batchSize)
        {
            using var db = new Db();
            using var dc = Context(db, batchSize);
            var widgets = Enumerable.Range(0, 3).Select(i => new Widget { Name = "W" + i }).ToList();

            foreach (var widget in widgets)
                dc.InsertOnSubmit(widget);
            await dc.SubmitChangesAsync();

            foreach (var widget in widgets)
                widget.Name += "!";
            await dc.SubmitChangesAsync();

            Assert.All(widgets, w => Assert.Equal(2, w.Version));
        }

        [Fact]
        public async Task CancelledBeforeItStarts_ThrowsAndLeavesTheChangesPending()
        {
            using var db = new Db();
            using var dc = Context(db, 25);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            dc.InsertOnSubmit(new Customer { Name = "Late", Active = true });

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dc.SubmitChangesAsync(cts.Token));
            Assert.Equal(3, Names(db).Length);

            dc.SubmitChanges();
            Assert.Equal(new[] { "Ann", "Bob", "Cy", "Late" }, Names(db));
        }

        [Fact]
        public async Task NothingToSave_CompletesAtOnce()
        {
            using var db = new Db();
            using var dc = Context(db, 25);

            await dc.SubmitChangesAsync();

            Assert.Equal(3, Names(db).Length);
        }

        [Fact]
        public async Task SyncAndAsync_CanBeMixedOnOneContext()
        {
            using var db = new Db();
            using var dc = Context(db, 25);

            dc.InsertOnSubmit(new Customer { Name = "One", Active = true });
            await dc.SubmitChangesAsync();
            dc.InsertOnSubmit(new Customer { Name = "Two", Active = true });
            dc.SubmitChanges();
            dc.Find<Customer>(1)!.Name = "Uno";
            await dc.SubmitChangesAsync();

            Assert.Equal(new[] { "Uno", "Bob", "Cy", "One", "Two" }, Names(db));
        }

        [Fact]
        public async Task OnValidate_IsRaisedOncePerEntity()
        {
            using var db = new Db();
            using var dc = Context(db, 25);
            var customers = await dc.GetTable<HookedCustomer>().OrderBy(c => c.CustomerId).ToListAsync();

            foreach (var customer in customers)
                customer.Name += "!";
            await dc.SubmitChangesAsync();

            Assert.All(customers, c => Assert.Equal(new[] { ChangeAction.Update }, c.Validated));
        }
    }
}
