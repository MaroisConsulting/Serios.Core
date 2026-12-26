using Xunit;

namespace Serios.Core.Tests
{
    /// <summary>
    /// array.Contains(x) inside a query. Compiled with C# 14, the compiler binds it to
    /// MemoryExtensions.Contains(span, x) and wraps the array in an op_Implicit call, so the translator has
    /// to turn that back into an IN list. These tests cover the shapes of array a query can contain.
    /// The seeded customers are 1 Ann (East, active), 2 Bob (West, inactive) and 3 Cy (East, active).
    /// </summary>
    public class ContainsTests
    {
        private static string[] Names(IQueryable<Customer> query) =>
            query.OrderBy(c => c.CustomerId).Select(c => c.Name).ToArray();

        [Fact]
        public void Array_CapturedVariable_BecomesInList()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var ids = new[] { 1, 3 };

            Assert.Equal(new[] { "Ann", "Cy" }, Names(dc.GetTable<Customer>().Where(c => ids.Contains(c.CustomerId))));
        }

        [Fact]
        public void Array_InlineLiteral_BecomesInList()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Equal(new[] { "Ann", "Cy" }, Names(dc.GetTable<Customer>().Where(c => new[] { 1, 3 }.Contains(c.CustomerId))));
        }

        [Fact]
        public void Array_Negated_BecomesNotIn()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var ids = new[] { 1, 3 };

            Assert.Equal(new[] { "Bob" }, Names(dc.GetTable<Customer>().Where(c => !ids.Contains(c.CustomerId))));
        }

        [Fact]
        public void Array_Empty_MatchesNothing_AndNegatedMatchesEverything()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var none = new int[0];

            Assert.Empty(Names(dc.GetTable<Customer>().Where(c => none.Contains(c.CustomerId))));
            Assert.Equal(new[] { "Ann", "Bob", "Cy" }, Names(dc.GetTable<Customer>().Where(c => !none.Contains(c.CustomerId))));
        }

        [Fact]
        public void Array_OfStrings_ComparesTextColumns()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var regions = new string?[] { "West" };

            Assert.Equal(new[] { "Bob" }, Names(dc.GetTable<Customer>().Where(c => regions.Contains(c.Region))));
        }

        [Fact]
        public void Array_CombinedWithOtherConditions()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var ids = new[] { 1, 2 };

            Assert.Equal(new[] { "Ann" }, Names(dc.GetTable<Customer>().Where(c => ids.Contains(c.CustomerId) && c.Active)));
        }

        [Fact]
        public void Array_ExplicitEnumerableContains_StillWorks()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var ids = new[] { 1, 3 };

            Assert.Equal(new[] { "Ann", "Cy" }, Names(dc.GetTable<Customer>().Where(c => Enumerable.Contains(ids, c.CustomerId))));
        }

        [Fact]
        public void Array_InsideASubquery()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var playerIds = new[] { 1 };

            var teams = dc.GetTable<Team>().Where(t => t.Players.Any(p => playerIds.Contains(p.PlayerId))).Select(t => t.Name).ToArray();

            Assert.Equal(new[] { "Blues" }, teams);
        }

        [Fact]
        public void Array_AsACompiledQueryArgument()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var byIds = CompiledQuery.Compile((TestContext ctx, int[] ids) => ctx.GetTable<Customer>().Where(c => ids.Contains(c.CustomerId)));

            Assert.Equal(new[] { "Ann", "Cy" }, byIds(dc, new[] { 1, 3 }).ToList().Select(c => c.Name).OrderBy(n => n).ToArray());
            Assert.Equal(new[] { "Bob" }, byIds(dc, new[] { 2 }).ToList().Select(c => c.Name).ToArray());
        }
    }
}
