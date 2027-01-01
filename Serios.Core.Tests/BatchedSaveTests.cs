using Xunit;

namespace Serios.Core.Tests
{
    /// <summary>
    /// Saving in batches: runs of inserts, updates and deletes that go to the database as one command. The
    /// contexts here are set to batch explicitly; the rest of the suite saves one row per command unless
    /// SERIOS_TEST_BATCHSIZE says otherwise. The seeded customers are 1 Ann, 2 Bob and 3 Cy.
    /// </summary>
    public class BatchedSaveTests
    {
        private static TestContext Batched(Db db, int size = 25)
        {
            var dc = db.NewContext();
            dc.BatchSize = size;
            return dc;
        }

        private static string[] Names(Db db)
        {
            using var dc = db.NewContext();
            return dc.GetTable<Customer>().OrderBy(c => c.CustomerId).Select(c => c.Name).ToArray();
        }

        [Fact]
        public void BatchSize_BelowOne_IsRefused()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Throws<ArgumentOutOfRangeException>(() => dc.BatchSize = 0);
            dc.BatchSize = 1;
            Assert.Equal(1, dc.BatchSize);
        }

        [Fact]
        public void Insert_ManyRows_EachGetsItsOwnKey()
        {
            using var db = new Db();
            using var dc = Batched(db);
            var rows = Enumerable.Range(0, 10).Select(i => new Customer { Name = "New" + i, Active = true }).ToList();

            foreach (var row in rows)
                dc.InsertOnSubmit(row);
            dc.SubmitChanges();

            Assert.Equal(Enumerable.Range(4, 10), rows.Select(r => r.CustomerId));

            // The key each entity holds is the key of its own row.
            using var read = db.NewContext();
            foreach (var row in rows)
                Assert.Equal(row.Name, read.Find<Customer>(row.CustomerId)!.Name);
        }

        [Fact]
        public void Insert_IsSentAsOneCommand_WithItsParametersRenamed()
        {
            using var db = new Db();
            using var dc = Batched(db);
            var log = new StringWriter();
            dc.Log = log;

            for (int i = 0; i < 10; i++)
                dc.InsertOnSubmit(new Customer { Name = "New" + i, Active = true });
            dc.SubmitChanges();

            var text = log.ToString();
            Assert.Contains("@Name_b0", text);
            Assert.Contains("@Name_b9", text);
        }

        [Fact]
        public void Insert_InChunksOfTheBatchSize()
        {
            using var db = new Db();
            using var dc = Batched(db, size: 3);
            var rows = Enumerable.Range(0, 10).Select(i => new Customer { Name = "New" + i, Active = true }).ToList();

            foreach (var row in rows)
                dc.InsertOnSubmit(row);
            dc.SubmitChanges();

            Assert.Equal(Enumerable.Range(4, 10), rows.Select(r => r.CustomerId));
            Assert.Equal(13, Names(db).Length);
        }

        [Fact]
        public void Insert_MoreParametersThanOneCommandMayCarry_IsSplit()
        {
            using var db = new Db();
            using var dc = Batched(db, size: 5000);
            var rows = Enumerable.Range(0, 600).Select(i => new Customer { Name = "Bulk" + i, Active = true }).ToList();

            foreach (var row in rows)
                dc.InsertOnSubmit(row);
            dc.SubmitChanges();

            Assert.Equal(600, rows.Select(r => r.CustomerId).Distinct().Count());
            Assert.Equal(603, Names(db).Length);
        }

        [Fact]
        public void BatchSizeOne_SavesTheSameRows()
        {
            using var batched = new Db();
            using var single = new Db();

            foreach (var (db, size) in new[] { (batched, 25), (single, 1) })
            {
                using var dc = Batched(db, size);
                for (int i = 0; i < 6; i++)
                    dc.InsertOnSubmit(new Customer { Name = "Same" + i, Active = i % 2 == 0, Rank = i });
                dc.Find<Customer>(1)!.Name = "Changed";
                dc.DeleteOnSubmit(dc.Find<Customer>(2)!);
                dc.SubmitChanges();
            }

            Assert.Equal(Names(single), Names(batched));
        }

        [Fact]
        public void Insert_ParentsAndChildren_GetTheirForeignKeys()
        {
            using var db = new Db();
            using var dc = Batched(db);
            var teams = new List<Team>();

            for (int t = 1; t <= 3; t++)
            {
                var team = new Team { Name = "T" + t };
                team.Players.Add(new Player { Name = "P" + t + "a" });
                team.Players.Add(new Player { Name = "P" + t + "b" });
                teams.Add(team);
                dc.InsertOnSubmit(team);
            }

            dc.SubmitChanges();

            using var read = db.NewContext();
            foreach (var team in teams)
            {
                Assert.True(team.TeamId > 0);
                Assert.Equal(2, read.GetTable<Player>().Count(p => p.TeamId == team.TeamId));
                Assert.All(team.Players, p => Assert.Equal(team.TeamId, p.TeamId));
            }
        }

        [Fact]
        public void Insert_RowsOfOneTable_ThatPointAtEachOther_AreInsertedInOrder()
        {
            using var db = new Db();
            using var dc = Batched(db);

            var root = new Node { Name = "root" };
            var child = new Node { Name = "child", Parent = root };
            var grandchild = new Node { Name = "grandchild", Parent = child };
            var sibling = new Node { Name = "sibling", Parent = root };

            foreach (var node in new[] { root, child, grandchild, sibling })
                dc.InsertOnSubmit(node);
            dc.SubmitChanges();

            using var read = db.NewContext();
            int IdOf(string name) => read.GetTable<Node>().Single(n => n.Name == name).NodeId;
            int? ParentOf(string name) => read.GetTable<Node>().Single(n => n.Name == name).ParentId;

            Assert.Null(ParentOf("root"));
            Assert.Equal(IdOf("root"), ParentOf("child"));
            Assert.Equal(IdOf("child"), ParentOf("grandchild"));
            Assert.Equal(IdOf("root"), ParentOf("sibling"));
        }

        [Fact]
        public void Update_ManyRows_AreAllWritten()
        {
            using var db = new Db();
            using var dc = Batched(db);
            var log = new StringWriter();

            foreach (var customer in dc.GetTable<Customer>().ToList())
                customer.Name = customer.Name.ToUpperInvariant();

            dc.Log = log;
            dc.SubmitChanges();

            Assert.Equal(new[] { "ANN", "BOB", "CY" }, Names(db));
            Assert.Contains("@Name_b2", log.ToString());
        }

        [Fact]
        public void Delete_ManyRows_AreAllRemoved()
        {
            using var db = new Db();
            using var dc = Batched(db);

            foreach (var customer in dc.GetTable<Customer>().Where(c => c.Region == "East").ToList())
                dc.DeleteOnSubmit(customer);
            dc.SubmitChanges();

            Assert.Equal(new[] { "Bob" }, Names(db));
        }

        [Fact]
        public void Save_OfInsertsUpdatesAndDeletes_TogetherWorks()
        {
            using var db = new Db();
            using var dc = Batched(db);

            for (int i = 0; i < 3; i++)
                dc.InsertOnSubmit(new Customer { Name = "New" + i, Active = true });
            dc.Find<Customer>(1)!.Name = "A";
            dc.Find<Customer>(3)!.Name = "C";
            dc.DeleteOnSubmit(dc.Find<Customer>(2)!);
            dc.SubmitChanges();

            Assert.Equal(new[] { "A", "C", "New0", "New1", "New2" }, Names(db));
        }

        [Fact]
        public void Update_Conflict_IsReportedForTheRightRow_AndNothingIsSaved()
        {
            using var db = new Db();
            using var a = Batched(db);
            using var b = db.NewContext();
            var a1 = a.Find<Customer>(1)!;
            var a2 = a.Find<Customer>(2)!;
            var a3 = a.Find<Customer>(3)!;

            b.Find<Customer>(2)!.Name = "Bobby";
            b.SubmitChanges();

            a1.Name = "A1";
            a2.Name = "A2";
            a3.Name = "A3";
            var ex = Assert.Throws<ChangeConflictException>(() => a.SubmitChanges(ConflictMode.ContinueOnConflict));

            Assert.StartsWith("1 of 3 updates failed.", ex.Message);
            Assert.Same(a2, Assert.Single(a.ChangeConflicts).Object);
            Assert.Equal(new[] { "Ann", "Bobby", "Cy" }, Names(db));
        }

        [Fact]
        public void Update_Conflict_FailingOnTheFirst_StopsThere()
        {
            using var db = new Db();
            using var a = Batched(db);
            using var b = db.NewContext();
            var a1 = a.Find<Customer>(1)!;
            var a2 = a.Find<Customer>(2)!;
            var a3 = a.Find<Customer>(3)!;

            b.Find<Customer>(1)!.Name = "Anne";
            b.Find<Customer>(2)!.Name = "Bobby";
            b.SubmitChanges();

            a1.Name = "A1";
            a2.Name = "A2";
            a3.Name = "A3";
            var ex = Assert.Throws<ChangeConflictException>(() => a.SubmitChanges());

            Assert.StartsWith(ChangeConflictException.StandardMessage, ex.Message);
            Assert.Same(a1, Assert.Single(a.ChangeConflicts).Object);
            Assert.Equal(new[] { "Anne", "Bobby", "Cy" }, Names(db));
        }

        [Fact]
        public void Delete_OfARowAlreadyGone_IsNotAConflict()
        {
            using var db = new Db();
            using var a = Batched(db);
            using var b = db.NewContext();
            var a1 = a.Find<Customer>(1)!;
            var a2 = a.Find<Customer>(2)!;

            b.DeleteOnSubmit(b.Find<Customer>(2)!);
            b.SubmitChanges();

            a.DeleteOnSubmit(a1);
            a.DeleteOnSubmit(a2);
            a.SubmitChanges();

            Assert.Equal(new[] { "Cy" }, Names(db));
        }

        [Fact]
        public void Delete_OfARowChangedSinceItWasLoaded_IsAConflict()
        {
            using var db = new Db();
            using var a = Batched(db);
            using var b = db.NewContext();
            var a1 = a.Find<Customer>(1)!;
            var a2 = a.Find<Customer>(2)!;

            b.Find<Customer>(2)!.Name = "Bobby";
            b.SubmitChanges();

            a.DeleteOnSubmit(a1);
            a.DeleteOnSubmit(a2);

            Assert.Throws<ChangeConflictException>(() => a.SubmitChanges());
            Assert.Equal(new[] { "Ann", "Bobby", "Cy" }, Names(db));
        }

        [Fact]
        public void Failure_InTheMiddleOfABatch_RollsBackAndPutsTheKeysBack()
        {
            using var db = new Db();
            using var dc = Batched(db);
            var first = new Team { Name = "Greens" };
            var second = new Team { Name = "Reds" };
            var bad = new Team { Name = null! };          // NOT NULL violation

            dc.InsertOnSubmit(first);
            dc.InsertOnSubmit(second);
            dc.InsertOnSubmit(bad);

            Assert.ThrowsAny<Exception>(() => dc.SubmitChanges());

            Assert.Equal(0, first.TeamId);
            Assert.Equal(0, second.TeamId);
            using var read = db.NewContext();
            Assert.Equal(1, read.GetTable<Team>().Count());
        }

        [Fact]
        public void Entities_WithColumnsTheDatabaseGenerates_AreSavedTheOrdinaryWay()
        {
            using var db = new Db();
            using var dc = Batched(db);
            var widgets = Enumerable.Range(0, 3).Select(i => new Widget { Name = "W" + i }).ToList();

            foreach (var widget in widgets)
                dc.InsertOnSubmit(widget);
            dc.SubmitChanges();

            foreach (var widget in widgets)
                widget.Name += "!";
            dc.SubmitChanges();

            // The trigger bumped each row's version once; the value was read back.
            Assert.All(widgets, w => Assert.Equal(2, w.Version));
        }

        [Fact]
        public void OnValidate_IsRaisedOncePerEntity()
        {
            using var db = new Db();
            using var dc = Batched(db);
            var customers = dc.GetTable<HookedCustomer>().OrderBy(c => c.CustomerId).ToList();

            foreach (var customer in customers)
                customer.Name += "!";
            dc.SubmitChanges();

            Assert.All(customers, c => Assert.Equal(new[] { ChangeAction.Update }, c.Validated));
        }
    }
}
