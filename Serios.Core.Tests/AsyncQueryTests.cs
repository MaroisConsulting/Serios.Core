using Xunit;

namespace Serios.Core.Tests
{
    /// <summary>
    /// The async query operators. Each one is checked against the answer its synchronous twin gives. The
    /// SQLite provider completes "async" calls synchronously, so these tests prove the results are right
    /// and cancellation is honoured, not that the thread is free while the database works.
    /// The seeded customers are 1 Ann (East, active), 2 Bob (West, inactive) and 3 Cy (East, active).
    /// </summary>
    public class AsyncQueryTests
    {
        [Fact]
        public async Task ToListAsync_ReturnsTheRowsOfToList()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var query = dc.GetTable<Customer>().Where(c => c.Active).OrderBy(c => c.CustomerId);

            var asyncRows = await query.ToListAsync();

            Assert.Equal(query.ToList().Select(c => c.CustomerId), asyncRows.Select(c => c.CustomerId));
            Assert.Equal(new[] { "Ann", "Cy" }, asyncRows.Select(c => c.Name));
        }

        [Fact]
        public async Task ToListAsync_TracksTheEntities()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var rows = await dc.GetTable<Customer>().OrderBy(c => c.CustomerId).ToListAsync();

            Assert.Same(rows[0], dc.Find<Customer>(1));
        }

        [Fact]
        public async Task ToListAsync_Projection()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var rows = await dc.GetTable<Customer>().OrderBy(c => c.CustomerId).Select(c => new { c.Name, c.Region }).ToListAsync();

            Assert.Equal(3, rows.Count);
            Assert.Equal("Bob", rows[1].Name);
            Assert.Equal("West", rows[1].Region);
        }

        [Fact]
        public async Task ToListAsync_ProjectionOfTwoEntities_TracksThem()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var query = from s in dc.GetTable<Staff>()
                        join d in dc.GetTable<Dept>() on s.DeptId equals d.DeptId
                        where s.Name == "Kim"
                        select new { s, d };

            var rows = await query.ToListAsync();

            var row = Assert.Single(rows);
            Assert.Same(row.d, dc.Find<Dept>(1));
        }

        [Fact]
        public async Task ToArrayAsync_ReturnsTheRows()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var names = await dc.GetTable<Customer>().OrderBy(c => c.CustomerId).Select(c => c.Name).ToArrayAsync();

            Assert.Equal(new[] { "Ann", "Bob", "Cy" }, names);
        }

        [Fact]
        public async Task ToListAsync_ArrayContains_BecomesInList()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var ids = new[] { 1, 3 };

            var names = await dc.GetTable<Customer>().Where(c => ids.Contains(c.CustomerId)).OrderBy(c => c.CustomerId).Select(c => c.Name).ToListAsync();

            Assert.Equal(new[] { "Ann", "Cy" }, names);
        }

        [Fact]
        public async Task First_And_Single()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Equal("Ann", (await customers.OrderBy(c => c.CustomerId).FirstAsync()).Name);
            Assert.Equal("Bob", (await customers.OrderBy(c => c.CustomerId).FirstAsync(c => c.Region == "West")).Name);
            Assert.Equal("Bob", (await customers.SingleAsync(c => c.Region == "West")).Name);
            Assert.Equal("Ann", (await customers.OrderBy(c => c.CustomerId).FirstOrDefaultAsync())!.Name);
            Assert.Equal("Cy", (await customers.SingleOrDefaultAsync(c => c.Name == "Cy"))!.Name);
        }

        [Fact]
        public async Task OrDefault_OnNoRows_ReturnsNull()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Null(await customers.FirstOrDefaultAsync(c => c.Name == "Nobody"));
            Assert.Null(await customers.SingleOrDefaultAsync(c => c.Name == "Nobody"));
        }

        [Fact]
        public async Task First_And_Single_OnNoRows_Throw()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            await Assert.ThrowsAsync<InvalidOperationException>(() => customers.FirstAsync(c => c.Name == "Nobody"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => customers.SingleAsync(c => c.Name == "Nobody"));
        }

        [Fact]
        public async Task Single_OnManyRows_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            await Assert.ThrowsAsync<InvalidOperationException>(() => dc.GetTable<Customer>().SingleAsync(c => c.Region == "East"));
        }

        [Fact]
        public async Task Single_ByKey_ReturnsTheTrackedInstance()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var ann = dc.Find<Customer>(1);

            var again = await dc.GetTable<Customer>().SingleAsync(c => c.CustomerId == 1);

            Assert.Same(ann, again);
        }

        [Fact]
        public async Task Count_And_LongCount()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Equal(3, await customers.CountAsync());
            Assert.Equal(2, await customers.CountAsync(c => c.Active));
            Assert.Equal(3L, await customers.LongCountAsync());
            Assert.Equal(1L, await customers.LongCountAsync(c => c.Region == "West"));
        }

        [Fact]
        public async Task Any_All_Contains()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.True(await customers.AnyAsync());
            Assert.True(await customers.AnyAsync(c => c.Region == "West"));
            Assert.False(await customers.AnyAsync(c => c.Region == "North"));

            Assert.True(await customers.AllAsync(c => c.CustomerId > 0));
            Assert.False(await customers.AllAsync(c => c.Active));

            Assert.True(await customers.Select(c => c.Name).ContainsAsync("Ann"));
            Assert.False(await customers.Select(c => c.Name).ContainsAsync("Zed"));
        }

        [Fact]
        public async Task Sum_Average_Min_Max()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Equal(6, await customers.SumAsync(c => c.CustomerId));
            Assert.Equal(2.0, await customers.AverageAsync(c => c.CustomerId));
            Assert.Equal(1, await customers.MinAsync(c => c.CustomerId));
            Assert.Equal(3, await customers.MaxAsync(c => c.CustomerId));
            Assert.Equal(3, await customers.Select(c => c.CustomerId).MaxAsync());
        }

        [Fact]
        public async Task AsyncResults_MatchTheSyncOnes()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Equal(customers.Count(c => c.Active), await customers.CountAsync(c => c.Active));
            Assert.Equal(customers.Any(c => c.Rank == null), await customers.AnyAsync(c => c.Rank == null));
            Assert.Equal(customers.Sum(c => c.CustomerId), await customers.SumAsync(c => c.CustomerId));
        }

        [Fact]
        public async Task FindAsync_LoadsAndTracks()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var bob = await dc.FindAsync<Customer>(2);

            Assert.Equal("Bob", bob!.Name);
            Assert.Same(bob, dc.Find<Customer>(2));
        }

        [Fact]
        public async Task FindAsync_TrackedRow_ReturnsTheSameInstance()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var ann = dc.Find<Customer>(1);

            Assert.Same(ann, await dc.FindAsync<Customer>(1));
        }

        [Fact]
        public async Task FindAsync_MissingRow_ReturnsNull()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Null(await dc.FindAsync<Customer>(999));
        }

        [Fact]
        public async Task WhereAsync_ReturnsTheMatchingRows()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var rows = await dc.WhereAsync<Customer>(c => c.Region == "East");

            Assert.Equal(new[] { 1, 3 }, rows.Select(c => c.CustomerId).OrderBy(i => i));
        }

        [Fact]
        public async Task ExecuteQueryAsync_Entities()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var rows = await dc.ExecuteQueryAsync<Customer>("SELECT * FROM Customer WHERE Region = {0} ORDER BY CustomerId", "East");

            Assert.Equal(new[] { "Ann", "Cy" }, rows.Select(c => c.Name));
        }

        [Fact]
        public async Task ExecuteQueryAsync_Scalars()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var names = await dc.ExecuteQueryAsync<string>("SELECT Name FROM Customer WHERE Active = {0} ORDER BY CustomerId", true);

            Assert.Equal(new[] { "Ann", "Cy" }, names);
        }

        [Fact]
        public async Task CancelledToken_ThrowsBeforeTheQueryRuns()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var customers = dc.GetTable<Customer>();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => customers.ToListAsync(cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => customers.CountAsync(cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => customers.FirstAsync(cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dc.FindAsync<Customer>(new object[] { 2 }, cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dc.ExecuteQueryAsync<string>("SELECT Name FROM Customer", new object?[0], cts.Token));
        }

        [Fact]
        public async Task NonSeriosQueryable_Throws()
        {
            var list = new List<int> { 1, 2, 3 }.AsQueryable();

            await Assert.ThrowsAsync<InvalidOperationException>(() => list.ToListAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => list.CountAsync());
        }

        [Fact]
        public async Task ConnectionIsReleased_AfterAsyncQueries()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            await dc.GetTable<Customer>().ToListAsync();
            await dc.GetTable<Customer>().CountAsync();

            // A synchronous query still works after async ones: nothing is left open or leased.
            Assert.Equal(3, dc.GetTable<Customer>().Count());
        }
    }
}
