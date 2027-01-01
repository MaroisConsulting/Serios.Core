using Xunit;

namespace Serios.Core.Tests.SqlServer
{
    /// <summary>Saving in batches on a real SQL Server, where batching is on by default.</summary>
    public class SqlServerBatchTests
    {
        private static Customer NewCustomer(string name, string tag) => new Customer { Name = name, Region = tag, Active = true };

        [SqlServerFact]
        public void BatchSize_DefaultsTo100()
        {
            using var dc = SqlServerDb.NewContext();

            Assert.Equal(100, dc.BatchSize);
        }

        [SqlServerFact]
        public void Insert_250Rows_InBatches_GetTheirOwnKeys_WhileATriggerFiresForEachRow()
        {
            var tag = SqlServerDb.NewTag();
            using var dc = SqlServerDb.NewContext();
            var rows = Enumerable.Range(0, 250).Select(i => NewCustomer("Bulk" + i, tag)).ToList();

            foreach (var row in rows)
                dc.InsertOnSubmit(row);
            dc.SubmitChanges();

            Assert.Equal(250, rows.Select(r => r.CustomerId).Distinct().Count());
            Assert.All(rows, r => Assert.True(r.CustomerId > 0 && r.CustomerId < 1000));   // not the audit table's identity

            using var read = SqlServerDb.NewContext();
            foreach (var row in rows.Take(5).Concat(rows.Skip(120).Take(5)).Concat(rows.TakeLast(5)))
                Assert.Equal(row.Name, read.Find<Customer>(row.CustomerId)!.Name);

            // The trigger fired once for each of the rows.
            Assert.Equal(250, SqlServerDb.Scalar<int>("SELECT COUNT(*) FROM AuditLog WHERE CustomerName LIKE 'Bulk%'"));
        }

        [SqlServerFact]
        public void Insert_MoreParametersThanSqlServerAllows_IsSplitIntoSeveralCommands()
        {
            var tag = SqlServerDb.NewTag();
            using var dc = SqlServerDb.NewContext();
            dc.BatchSize = 10000;          // 4 parameters per row: well over 2100 in one command

            for (int i = 0; i < 1200; i++)
                dc.InsertOnSubmit(NewCustomer("Big" + i, tag));
            dc.SubmitChanges();

            Assert.Equal(1200, SqlServerDb.Scalar<int>($"SELECT COUNT(*) FROM Customer WHERE Region = '{tag}'"));
        }

        [SqlServerFact]
        public void Update_AndDelete_InBatches_AreAllApplied()
        {
            var tag = SqlServerDb.NewTag();
            using (var dc = SqlServerDb.NewContext())
            {
                for (int i = 0; i < 150; i++)
                    dc.InsertOnSubmit(NewCustomer("Old" + i, tag));
                dc.SubmitChanges();
            }

            using (var dc = SqlServerDb.NewContext())
            {
                var rows = dc.GetTable<Customer>().Where(c => c.Region == tag).OrderBy(c => c.CustomerId).ToList();

                foreach (var row in rows.Take(100))
                    row.Name = "New" + row.Name.Substring(3);
                foreach (var row in rows.Skip(100))
                    dc.DeleteOnSubmit(row);
                dc.SubmitChanges();
            }

            Assert.Equal(100, SqlServerDb.Scalar<int>($"SELECT COUNT(*) FROM Customer WHERE Region = '{tag}' AND Name LIKE 'New%'"));
            Assert.Equal(100, SqlServerDb.Scalar<int>($"SELECT COUNT(*) FROM Customer WHERE Region = '{tag}'"));
        }

        [SqlServerFact]
        public void Update_Conflict_InABatch_NamesTheRow_AndRollsTheWholeSaveBack()
        {
            var tag = SqlServerDb.NewTag();
            using (var dc = SqlServerDb.NewContext())
            {
                for (int i = 0; i < 5; i++)
                    dc.InsertOnSubmit(NewCustomer("Row" + i, tag));
                dc.SubmitChanges();
            }

            using var a = SqlServerDb.NewContext();
            using var b = SqlServerDb.NewContext();
            var mine = a.GetTable<Customer>().Where(c => c.Region == tag).OrderBy(c => c.CustomerId).ToList();

            var theirs = b.Find<Customer>(mine[3].CustomerId)!;
            theirs.Name = "Theirs";
            b.SubmitChanges();

            foreach (var row in mine)
                row.Name += "-mine";

            var ex = Assert.Throws<ChangeConflictException>(() => a.SubmitChanges(ConflictMode.ContinueOnConflict));

            Assert.StartsWith("1 of 5 updates failed.", ex.Message);
            Assert.Same(mine[3], Assert.Single(a.ChangeConflicts).Object);
            Assert.Equal(0, SqlServerDb.Scalar<int>($"SELECT COUNT(*) FROM Customer WHERE Region = '{tag}' AND Name LIKE '%-mine'"));
        }

        [SqlServerFact]
        public void Failure_InABatch_RollsEverythingBack()
        {
            var tag = SqlServerDb.NewTag();
            using var dc = SqlServerDb.NewContext();

            for (int i = 0; i < 5; i++)
                dc.InsertOnSubmit(NewCustomer("Fine" + i, tag));
            dc.InsertOnSubmit(new Customer { Name = new string('x', 500), Region = tag, Active = true });   // too long for NVARCHAR(100)

            Assert.ThrowsAny<Exception>(() => dc.SubmitChanges());

            Assert.Equal(0, SqlServerDb.Scalar<int>($"SELECT COUNT(*) FROM Customer WHERE Region = '{tag}'"));
        }
    }
}
